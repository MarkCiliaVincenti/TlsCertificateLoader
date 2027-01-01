using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.Extensions.Logging;
using TlsCertificateLoader.Extensions;
using TlsCertificateLoader.Models;
using Xunit;

namespace TlsCertificateLoader.Tests;

public sealed class CertbotCertificateRefresherTests : IDisposable
{
    private const string DefaultHost = "default.example.test";
    private const string OtherHost = "other.example.test";
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("certbot-test-");
    private readonly CancellationTokenSource _deadline = new(TimeSpan.FromSeconds(30));

    [Fact]
    public async Task RepeatedRenewalsIncludeCertificateOnlyChanges()
    {
        using var key = RSA.Create(2048);
        var original = Publish(DefaultHost, key, 1);
        await using var app = await StartAsync();
        Assert.Equal(original, await ReadLeafAsync(app, DefaultHost));

        var renewed = Publish(DefaultHost, key, 2, reuseKey: true);
        Assert.NotEqual(original, renewed);
        await WaitForLeafAsync(app, DefaultHost, renewed);

        using var replacementKey = RSA.Create(2048);
        var replacement = Publish(DefaultHost, replacementKey, 3);
        await WaitForLeafAsync(app, DefaultHost, replacement);
    }

    [Fact]
    public async Task IncompletePairKeepsLastGoodCertificateAndRecovers()
    {
        using var key = RSA.Create(2048);
        var original = Publish(DefaultHost, key, 1);
        await using var app = await StartAsync();
        using var next = RSA.Create(2048);
        var directory = Path.Combine(_root.FullName, "live", DefaultHost);
        await File.WriteAllTextAsync(Path.Combine(directory, "fullchain.pem"), "incomplete", _deadline.Token);
        await ExpectUnchangedAsync(app, original);
        using var leaf = Issue(DefaultHost, next);
        await File.WriteAllTextAsync(Path.Combine(directory, "fullchain.pem"), leaf.ExportCertificatePem(), _deadline.Token);
        await ExpectUnchangedAsync(app, original);
        await File.WriteAllTextAsync(Path.Combine(directory, "privkey.pem"), next.ExportPkcs8PrivateKeyPem(), _deadline.Token);
        await WaitForLeafAsync(app, DefaultHost, leaf.RawData);
    }

    [Fact]
    public async Task AdditionalHostAndDefaultRotateIndependently()
    {
        using var key = RSA.Create(2048);
        var original = Publish(DefaultHost, key, 1);
        using var other = RSA.Create(2048);
        var initialOther = Publish(OtherHost, other, 1);
        await using var app = await StartAsync(new Certificate(OtherHost, _root.FullName));
        Assert.Equal(initialOther, await ReadLeafAsync(app, OtherHost));
        var renewed = Publish(OtherHost, other, 2, reuseKey: true);
        await WaitForLeafAsync(app, OtherHost, renewed);
        Assert.Equal(original, await ReadLeafAsync(app, DefaultHost));
        var primary = Publish(DefaultHost, key, 2, reuseKey: true);
        await WaitForLeafAsync(app, DefaultHost, primary);
        Assert.Equal(renewed, await ReadLeafAsync(app, OtherHost));
    }

    public void Dispose()
    {
        _deadline.Dispose();
        _root.Delete(true);
    }

    private static X509Certificate2 Issue(string hostname, RSA key)
    {
        var request = new CertificateRequest($"CN={hostname}", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        var san = new SubjectAlternativeNameBuilder();
        san.AddDnsName(hostname);
        request.CertificateExtensions.Add(san.Build());
        var now = DateTimeOffset.UtcNow;
        return request.CreateSelfSigned(now.AddMinutes(-5), now.AddDays(1));
    }

    private static void Replace(string target, string live)
    {
        var staging = live + ".new";
        if (OperatingSystem.IsWindows())
        {
            // Developer Mode is not required for these tests.
            File.Copy(target, staging);
        }
        else
        {
            File.CreateSymbolicLink(staging, target);
        }

        File.Move(staging, live, true);
    }

    private byte[] Publish(string host, RSA key, int number, bool reuseKey = false)
    {
        var archive = _root.CreateSubdirectory(Path.Combine("archive", host));
        var live = _root.CreateSubdirectory(Path.Combine("live", host));
        using var leaf = Issue(host, key);
        var chain = Path.Combine(archive.FullName, $"fullchain{number}.pem");
        var privateKey = Path.Combine(archive.FullName, $"privkey{number}.pem");
        File.WriteAllText(chain, leaf.ExportCertificatePem());
        if (!reuseKey)
        {
            File.WriteAllText(privateKey, key.ExportPkcs8PrivateKeyPem());
            Replace(privateKey, Path.Combine(live.FullName, "privkey.pem"));
        }

        Replace(chain, Path.Combine(live.FullName, "fullchain.pem"));
        return leaf.RawData;
    }

    private async Task<WebApplication> StartAsync(Certificate? additional = null)
    {
        var builder = WebApplication.CreateBuilder();
        builder.Logging.ClearProviders();
        builder.Services.AddTlsCertificateLoader(new Certificate(DefaultHost, _root.FullName), additional is { } other ? [other] : null);
        builder.WebHost.UseTlsCertificateLoader(options =>
        {
            options.IPAddress = IPAddress.Loopback;
            options.HttpsPort = 0;
            options.HttpProtocols = HttpProtocols.Http1;
            options.ListenOnUnencryptedHttp = false;
        });
        var app = builder.Build();
        try
        {
            await app.StartAsync(_deadline.Token);
            return app;
        }
        catch
        {
            await app.DisposeAsync();
            throw;
        }
    }

    private async Task<byte[]> ReadLeafAsync(WebApplication app, string host)
    {
        var address = new Uri(app.Urls.Single());
        using var client = new TcpClient();
        await client.ConnectAsync(IPAddress.Loopback, address.Port, _deadline.Token);
        using var stream = new SslStream(client.GetStream());
        await stream.AuthenticateAsClientAsync(
            new SslClientAuthenticationOptions
            {
                TargetHost = host,
                AllowTlsResume = false,
                RemoteCertificateValidationCallback = (_, _, _, errors) =>
                    errors is SslPolicyErrors.None or SslPolicyErrors.RemoteCertificateChainErrors,
            },
            _deadline.Token);
        return stream.RemoteCertificate!.GetRawCertData();
    }

    private async Task WaitForLeafAsync(WebApplication app, string host, byte[] expected)
    {
        var deadline = DateTime.UtcNow.AddSeconds(8);
        do
        {
            var leaf = await ReadLeafAsync(app, host);
            if (expected.AsSpan().SequenceEqual(leaf))
            {
                return;
            }

            await Task.Delay(100, _deadline.Token);
        }
        while (DateTime.UtcNow < deadline);

        Assert.Fail("New TLS handshakes did not receive the renewed leaf.");
    }

    private async Task ExpectUnchangedAsync(WebApplication app, byte[] expected)
    {
        // Span the debounce and first retry, checking new connections throughout.
        for (var i = 0; i < 9; i++)
        {
            await Task.Delay(100, _deadline.Token);
            Assert.Equal(expected, await ReadLeafAsync(app, DefaultHost));
        }
    }
}
