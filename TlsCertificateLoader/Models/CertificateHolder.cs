using System;
using System.Net.Security;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using TlsCertificateLoader.Extensions;

namespace TlsCertificateLoader.Models;

internal sealed class CertificateHolder
{
    private volatile Bundle _current;

    internal CertificateHolder(string fullChainPemFilePath, string privateKeyPemFilePath, string? password)
    {
        ArgumentNullException.ThrowIfNull(fullChainPemFilePath);
        ArgumentNullException.ThrowIfNull(privateKeyPemFilePath);

        FullChainPemFilePath = fullChainPemFilePath;
        PrivateKeyPemFilePath = privateKeyPemFilePath;
        Password = password;

        _current = LoadCertificates();
    }

    internal X509Certificate2 X509Certificate2 => _current.Leaf;
    internal SslStreamCertificateContext SslStreamCertificateContext => _current.Context;
    internal string FullChainPemFilePath { get; set; }
    internal string PrivateKeyPemFilePath { get; set; }
    internal string? Password { get; set; }

    internal void RefreshCertificates()
    {
        // Publish the leaf and its chain together, only after both files load successfully.
        _current = LoadCertificates();
    }

    private Bundle LoadCertificates()
    {
        var certificates = new X509Certificate2Collection();
        try
        {
            certificates.ImportFullChainFromPemFiles(FullChainPemFilePath, PrivateKeyPemFilePath, Password);
            if (OperatingSystem.IsWindows())
            {
                // Schannel needs a key container. Import without PersistKeySet so Windows
                // removes the temporary key when the certificate is released.
                using var ephemeral = certificates[0];
                var pfx = ephemeral.Export(X509ContentType.Pkcs12);
                try
                {
                    certificates[0] = new X509Certificate2(pfx);
                }
                finally
                {
                    CryptographicOperations.ZeroMemory(pfx);
                }
            }

            var leaf = certificates[0];
            return new Bundle(leaf, SslStreamCertificateContext.Create(leaf, certificates, offline: true));
        }
        catch
        {
            foreach (var certificate in certificates)
            {
                certificate.Dispose();
            }

            throw;
        }
    }

    private sealed record Bundle(X509Certificate2 Leaf, SslStreamCertificateContext Context);
}
