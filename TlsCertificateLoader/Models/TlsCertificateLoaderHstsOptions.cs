using System;
using Microsoft.AspNetCore.HttpsPolicy;

namespace TlsCertificateLoader.Models;

/// <summary>
/// TlsCertificateLoader middleware for Certbot HSTS options.
/// </summary>
public sealed class TlsCertificateLoaderHstsOptions : HstsOptions
{
    /// <summary>
    /// Gets or sets a value indicating whether to enable or disable HSTS (Strict-Transport-Security header). Defaults to <see langword="true"/>.
    /// </summary>
    public bool HstsEnabled { get; set; } = true;

    /// <summary>
    /// Gets or sets the max-age parameter of the Strict-Transport-Security header. Defaults to 2 years.
    /// </summary>
    public new TimeSpan MaxAge { get; set; } = TimeSpan.FromDays(365 * 2);

    /// <summary>
    /// <inheritdoc cref="HstsOptions.IncludeSubDomains"/>
    /// </summary>
    public new bool IncludeSubDomains { get; set; }

    /// <summary>
    /// <inheritdoc cref="HstsOptions.Preload"/> Defaults to <see langword="true"/>.
    /// </summary>
    public new bool Preload { get; set; } = true;
}
