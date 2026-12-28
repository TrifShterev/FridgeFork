using FridgeFork.Infrastructure.Auth;
using Microsoft.AspNetCore.HttpOverrides;

namespace FridgeFork.Api.Http;

/// <summary>The <c>ForwardedHeaders</c> configuration section. Off by default; see <see cref="TrustedProxies"/>.</summary>
internal sealed class TrustedProxyOptions
{
    public const string SectionName = "ForwardedHeaders";

    /// <summary>Read the client's IP and scheme from the forwarded headers. True only behind the trusted proxies.</summary>
    public bool Enabled { get; set; }

    /// <summary>
    /// The number of proxies in front of the API: 2 = Cloudflare and the Container Apps ingress. No more entries of
    /// <c>X-Forwarded-For</c> are read, because everything further left was written by the caller.
    /// </summary>
    public int ForwardLimit { get; set; } = 2;

    /// <summary>
    /// Trusted networks in CIDR notation, by group (<c>Ingress</c>, <c>Cloudflare</c>). Configuration merges arrays by index;
    /// a blank entry is ignored, so an environment can switch a default off.
    /// </summary>
    public Dictionary<string, string[]> KnownNetworks { get; set; } = [];
}

/// <summary>
/// The real client IP (<c>Connection.RemoteIpAddress</c>: rate limits, session and audit rows) and scheme (external
/// sign-in redirect URIs, HSTS) behind Cloudflare → Container Apps ingress → Kestrel.
/// <para>
/// Every proxy appends the address it was called from, so <c>X-Forwarded-For</c> arrives as "client, Cloudflare edge". The
/// framework's middleware walks it from right to left for as long as the current address is trusted: ingress → Cloudflare edge
/// → client. Somebody who calls the ingress directly with a made-up header stops the walk at their own address, which the
/// ingress wrote. A caller outside the trusted networks changes nothing.
/// </para>
/// <para>
/// The limit of two entries matters: a Cloudflare Worker calls from an address inside Cloudflare's ranges, so without it the
/// walk would go on into the part of the header that the Worker's owner wrote. <c>CF-Connecting-IP</c> is not used: a Worker
/// that calls the ingress directly can set it freely. Such a Worker can also pass a made-up client address here, because its
/// request looks like the Cloudflare edge; only authenticating Cloudflare at the ingress closes that.
/// </para>
/// <para>
/// <c>X-Forwarded-Host</c> is never read. The framework's own <c>ASPNETCORE_FORWARDEDHEADERS_ENABLED</c> must stay unset: it
/// trusts every caller.
/// </para>
/// </summary>
internal static partial class TrustedProxies
{
    /// <summary>
    /// Adds the forwarded-headers middleware when <c>ForwardedHeaders:Enabled</c> is true, otherwise nothing. Settings are read
    /// here, while the pipeline is built, so test hosts can override them. Must come first in the pipeline.
    /// </summary>
    public static WebApplication UseTrustedProxies(this WebApplication app)
    {
        var options = app.Configuration.GetSection(TrustedProxyOptions.SectionName).Get<TrustedProxyOptions>() ?? new TrustedProxyOptions();
        if (options.Enabled)
        {
            // Our own instance: the shared ForwardedHeadersOptions trust loopback and read one entry by default.
            var forwarded = Create(options);
            app.UseForwardedHeaders(forwarded);
            LogEnabled(app.Logger, forwarded.KnownIPNetworks.Count, options.ForwardLimit);
        }
        else if (!app.Environment.IsDevelopment() && !app.Environment.IsEnvironment("Testing") && !AuthStartupCheck.IsOpenApiGeneration)
        {
            LogDisabled(app.Logger);
        }

        return app;
    }

    /// <summary>The middleware options. Throws when no network is trusted (the middleware would then trust every caller).</summary>
    internal static ForwardedHeadersOptions Create(TrustedProxyOptions options)
    {
        if (options.ForwardLimit < 1)
        {
            throw new InvalidOperationException("ForwardedHeaders:ForwardLimit must be at least 1.");
        }

        var forwarded = new ForwardedHeadersOptions
        {
            ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto,
            ForwardLimit = options.ForwardLimit,
        };
        forwarded.KnownProxies.Clear();
        forwarded.KnownIPNetworks.Clear();
        foreach (var (group, networks) in options.KnownNetworks)
        {
            foreach (var network in networks.Where(n => !string.IsNullOrWhiteSpace(n)))
            {
                forwarded.KnownIPNetworks.Add(System.Net.IPNetwork.TryParse(network.Trim(), out var parsed)
                    ? parsed
                    : throw new InvalidOperationException($"ForwardedHeaders:KnownNetworks:{group} contains '{network}', which is not a network in CIDR notation."));
            }
        }

        return forwarded.KnownIPNetworks.Count > 0
            ? forwarded
            : throw new InvalidOperationException("ForwardedHeaders:Enabled needs at least one network in ForwardedHeaders:KnownNetworks.");
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Forwarded headers are read from {NetworkCount} trusted networks, at most {ForwardLimit} proxies")]
    private static partial void LogEnabled(ILogger logger, int networkCount, int forwardLimit);

    [LoggerMessage(Level = LogLevel.Warning, Message = "ForwardedHeaders:Enabled is false: behind a proxy every visitor shares one client IP and one set of rate limits")]
    private static partial void LogDisabled(ILogger logger);
}
