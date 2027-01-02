using System.Security.Claims;
using System.Security.Cryptography;
using System.Text.Json;
using FridgeFork.Application.Abstractions.Auth;
using Microsoft.Extensions.Logging;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;

namespace FridgeFork.Infrastructure.Auth.External;

/// <summary>
/// Sign in with Apple for the web (<c>Auth:External:Apple</c>). On only when all four values are set. There is no client
/// secret to configure: it is a short-lived JWT signed with the private key.
/// </summary>
public sealed class AppleProviderOptions
{
    /// <summary>The Services ID (e.g. <c>com.fridgefork.web</c>), not the App ID.</summary>
    public string? ClientId { get; set; }

    /// <summary>The 10-character team ID.</summary>
    public string? TeamId { get; set; }

    /// <summary>The ID of the Sign in with Apple key.</summary>
    public string? KeyId { get; set; }

    /// <summary>The text of the key's <c>.p8</c> file, with real line breaks or the two characters <c>\n</c>. A secret.</summary>
    public string? PrivateKey { get; set; }

    public bool IsConfigured =>
        !string.IsNullOrWhiteSpace(ClientId)
        && !string.IsNullOrWhiteSpace(TeamId)
        && !string.IsNullOrWhiteSpace(KeyId)
        && !string.IsNullOrWhiteSpace(PrivateKey);

    /// <summary>The key as PEM text with real line breaks.</summary>
    public string PrivateKeyPem() => (PrivateKey ?? string.Empty)
        .Replace("\\r", string.Empty, StringComparison.Ordinal)
        .Replace("\\n", "\n", StringComparison.Ordinal)
        .Trim();

    /// <summary>
    /// Null when the key can sign Apple's client secrets (an EC P-256 private key in PEM), else what is wrong. The message
    /// never holds the key, nor the parser's own message.
    /// </summary>
    public string? FindKeyProblem()
    {
        try
        {
            using var key = AppleClientSecret.ReadKey(PrivateKeyPem());
            if (key.KeySize != 256)
            {
                return "Auth:External:Apple:PrivateKey is not a P-256 key: use the .p8 file of a Sign in with Apple key.";
            }

            // Importing also accepts a public key; signing needs the private one.
            _ = key.SignData([0], HashAlgorithmName.SHA256);
            return null;
        }
        catch (Exception ex) when (ex is CryptographicException or ArgumentException or FormatException)
        {
            return "Auth:External:Apple:PrivateKey cannot be read: set the whole text of the .p8 file, BEGIN and END lines included, "
                + "with real line breaks or \\n.";
        }
    }

    /// <summary>Keeps the key out of logs.</summary>
    public override string ToString() => $"AppleProviderOptions {{ IsConfigured = {IsConfigured} }}";
}

/// <summary>Apple's client secret: an ES256 JWT signed with the Sign in with Apple key.</summary>
internal static class AppleClientSecret
{
    public const string Audience = "https://appleid.apple.com";

    /// <summary>A fresh secret for one server-to-server call.</summary>
    public static string Create(AppleProviderOptions options, DateTimeOffset now)
    {
        using var key = ReadKey(options.PrivateKeyPem());
        return new JsonWebTokenHandler().CreateToken(new SecurityTokenDescriptor
        {
            Issuer = options.TeamId,
            Audience = Audience,
            Subject = new ClaimsIdentity([new Claim(JwtRegisteredClaimNames.Sub, options.ClientId!)]),
            IssuedAt = now.UtcDateTime,
            NotBefore = now.UtcDateTime,
            Expires = now.UtcDateTime.AddMinutes(5),
            SigningCredentials = new SigningCredentials(new ECDsaSecurityKey(key) { KeyId = options.KeyId }, SecurityAlgorithms.EcdsaSha256)
            {
                // No cached signature provider: it would keep using the key after it is disposed.
                CryptoProviderFactory = new CryptoProviderFactory { CacheSignatureProviders = false },
            },
        });
    }

    public static ECDsa ReadKey(string pem)
    {
        var key = ECDsa.Create();
        try
        {
            key.ImportFromPem(pem);
            return key;
        }
        catch
        {
            key.Dispose();
            throw;
        }
    }
}

/// <summary>
/// The name Apple's page posts next to the code, only the first time a person uses the app:
/// <c>user={"name":{"firstName":"..","lastName":".."},"email":".."}</c>. It is the browser's word, not signed by Apple, so only
/// the name is read (it prefills the sign-up form); the e-mail always comes from the ID token.
/// </summary>
internal static class ApplePostedUser
{
    public const string FormField = "user";

    private sealed record Posted(PostedName? Name);

    private sealed record PostedName(string? FirstName, string? LastName);

    public static string? NameIn(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return null;
        }

        try
        {
            var name = JsonSerializer.Deserialize<Posted>(json, JsonSerializerOptions.Web)?.Name;
            var full = string.Join(' ', new[] { name?.FirstName, name?.LastName }.Where(p => !string.IsNullOrWhiteSpace(p)).Select(p => p!.Trim()));
            return full.Length == 0 ? null : full;
        }
        catch (JsonException)
        {
            return null;
        }
    }
}

/// <summary>
/// <see cref="IExternalTokenRevocation"/> over Apple's <c>POST /auth/revoke</c>, with a fresh client secret per call and a
/// short timeout (set on the client). Logs the status code at most: never the token, the secret or the key.
/// </summary>
public sealed partial class AppleTokenRevocation(
    HttpClient http,
    ExternalAuthOptions options,
    TimeProvider timeProvider,
    ILogger<AppleTokenRevocation> logger) : IExternalTokenRevocation
{
    public static readonly Uri Endpoint = new("https://appleid.apple.com/auth/revoke");

    public static readonly TimeSpan Timeout = TimeSpan.FromSeconds(5);

    public async Task<bool> RevokeAsync(ExternalProvider provider, string refreshToken, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrEmpty(refreshToken);
        if (provider != ExternalProvider.Apple || !options.Apple.IsConfigured)
        {
            LogNotConfigured(logger, provider);
            return false;
        }

        using var form = new FormUrlEncodedContent(new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["client_id"] = options.Apple.ClientId!,
            ["client_secret"] = AppleClientSecret.Create(options.Apple, timeProvider.GetUtcNow()),
            ["token"] = refreshToken,
            ["token_type_hint"] = "refresh_token",
        });
        using var response = await http.PostAsync(Endpoint, form, cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            LogRefused(logger, (int)response.StatusCode);
            return false;
        }

        return true;
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Apple refused to revoke a sign-in (HTTP {StatusCode}); the token stays stored if the account still exists")]
    private static partial void LogRefused(ILogger logger, int statusCode);

    [LoggerMessage(Level = LogLevel.Warning, Message = "A {Provider} sign-in was not revoked at the provider: the provider is not switched on")]
    private static partial void LogNotConfigured(ILogger logger, ExternalProvider provider);
}
