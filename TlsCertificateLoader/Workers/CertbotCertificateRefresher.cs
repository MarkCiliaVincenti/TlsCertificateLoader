using System;
using System.Collections.Generic;
using TlsCertificateLoader.Models;

namespace TlsCertificateLoader.Workers;

internal interface ICertbotCertificateRefresher
{
    public TlsCertificateLoader TlsCertificateLoader { get; }
}

internal sealed class CertbotCertificateRefresher : ICertbotCertificateRefresher, IDisposable
{
    private readonly List<CertificateWatch> _watches = [];

    public CertbotCertificateRefresher(Certificate defaultCertificate, IEnumerable<Certificate>? additionalCertificates = null)
    {
        TlsCertificateLoader = new(defaultCertificate.FullChainPemFilePath, defaultCertificate.PrivateKeyPemFilePath, defaultCertificate.Password);
        try
        {
            _watches.Add(new CertificateWatch(defaultCertificate, TlsCertificateLoader.RefreshDefaultCertificates));
            if (additionalCertificates != null)
            {
                foreach (var cert in additionalCertificates)
                {
                    TlsCertificateLoader.AddAdditionalCertificates(cert.Hostname, cert.FullChainPemFilePath, cert.PrivateKeyPemFilePath, cert.Password);
                    _watches.Add(new CertificateWatch(cert, () => TlsCertificateLoader.RefreshAdditionalCertificates(cert.Hostname)));
                }
            }
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    public CertbotCertificateRefresher(string defaultHostname, string wwwHostname, string certbotCertificatesPath)
        : this(
            new Certificate(defaultHostname, certbotCertificatesPath),
            [new Certificate(wwwHostname, certbotCertificatesPath)])
    {
    }

    public TlsCertificateLoader TlsCertificateLoader { get; private set; }

    public void Dispose()
    {
        foreach (var watch in _watches)
        {
            watch.Dispose();
        }

        _watches.Clear();
    }
}
