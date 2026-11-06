using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using FridgeFork.Application.Abstractions.Auditing;
using FridgeFork.Application.Abstractions.Auth;
using FridgeFork.Application.Abstractions.Notifications;
using FridgeFork.Application.Abstractions.Persistence;
using FridgeFork.Application.Common;
using FridgeFork.Application.Users.Registration;
using FridgeFork.Domain.Common;

namespace FridgeFork.Application.Users.Auth;

/// <summary>
/// The SMS 2FA switch, bound from <c>TwoFactor:Sms</c> by the API (default off). While off, the SMS endpoints answer 404
/// and the SMS handlers refuse to run. Hidden from the web app: nothing in <c>GET /me</c> mentions SMS.
/// </summary>
public sealed record TwoFactorSmsOptions
{
    public const string SectionName = "TwoFactor:Sms";

    /// <summary>SMS enrolment and SMS sign-in codes are available.</summary>
    public bool Enabled { get; init; }
}

/// <summary>The SMS send limits (each send costs money and can be abused to spam a number).</summary>
public static class SmsTwoFactorPolicy
{
    /// <summary>Digits in an SMS code: 6.</summary>
    public const int CodeLength = 6;

    /// <summary>How long a texted code works: 5 minutes (as long as a sign-in challenge lives).</summary>
    public static readonly TimeSpan CodeLifetime = TimeSpan.FromMinutes(5);

    /// <summary>Wrong guesses one texted code survives: 5. After that it is discarded and a new one must be sent.</summary>
    public const int MaxCodeAttempts = 5;

    /// <summary>The shortest wait between two sends for the same challenge or enrolment: 30 seconds.</summary>
    public static readonly TimeSpan MinInterval = TimeSpan.FromSeconds(30);

    /// <summary>Sends per sign-in challenge: 3 (the challenge itself lives 5 minutes).</summary>
    public const int MaxSendsPerChallenge = 3;

    /// <summary>How long a challenge's sends are remembered: 15 minutes (longer than any challenge lives).</summary>
    public static readonly TimeSpan ChallengeWindow = TimeSpan.FromMinutes(15);

    /// <summary>Enrolment sends per account: 3 in 15 minutes.</summary>
    public const int MaxEnrolmentSends = 3;

    /// <summary>The enrolment window: 15 minutes.</summary>
    public static readonly TimeSpan EnrolmentWindow = TimeSpan.FromMinutes(15);

    /// <summary>All SMS sends per account (sign-in and enrolment): 10 an hour.</summary>
    public const int MaxSendsPerAccount = 10;

    /// <summary>The per-account window: 1 hour.</summary>
    public static readonly TimeSpan AccountWindow = TimeSpan.FromHours(1);
}

/// <summary>
/// In-memory SMS send counters (singleton; the deployment runs one replica). Each key (a challenge, an enrolment, an
/// account) allows a number of sends in a window that opens at its first send, at least a minimum interval apart.
/// </summary>
public sealed class SmsSendThrottle(TimeProvider timeProvider)
{
    private readonly Lock _gate = new();
    private readonly Dictionary<string, Entry> _entries = new(StringComparer.Ordinal);

    /// <summary>Takes a send for <paramref name="key"/>: null when allowed, otherwise how long to wait.</summary>
    public TimeSpan? TryAcquire(string key, int maxSends, TimeSpan window, TimeSpan minInterval)
    {
        ArgumentException.ThrowIfNullOrEmpty(key);
        var now = timeProvider.GetUtcNow();
        lock (_gate)
        {
            foreach (var stale in _entries.Where(e => now - e.Value.First >= e.Value.Window).Select(e => e.Key).ToList())
            {
                _entries.Remove(stale);
            }

            if (!_entries.TryGetValue(key, out var entry))
            {
                _entries[key] = new Entry(1, now, now, window);
                return null;
            }

            if (now - entry.Last < minInterval)
            {
                return minInterval - (now - entry.Last);
            }

            if (entry.Count >= maxSends)
            {
                return entry.First + entry.Window - now;
            }

            _entries[key] = entry with { Count = entry.Count + 1, Last = now };
            return null;
        }
    }

    private sealed record Entry(int Count, DateTimeOffset First, DateTimeOffset Last, TimeSpan Window);
}

/// <summary>Too many SMS codes were asked for. Maps to 429 <c>sms-send-limit</c> with <c>Retry-After</c>.</summary>
public sealed class SmsSendLimitException : Exception
{
    public SmsSendLimitException(TimeSpan retryAfter)
        : base("Too many SMS codes were requested.")
    {
        RetryAfter = retryAfter;
    }

    public SmsSendLimitException()
        : this(SmsTwoFactorPolicy.MinInterval)
    {
    }

    public SmsSendLimitException(string message)
        : base(message)
    {
        RetryAfter = SmsTwoFactorPolicy.MinInterval;
    }

    public SmsSendLimitException(string message, Exception innerException)
        : base(message, innerException)
    {
        RetryAfter = SmsTwoFactorPolicy.MinInterval;
    }

    /// <summary>How long to wait before asking again.</summary>
    public TimeSpan RetryAfter { get; }
}

/// <summary>An SMS code is on its way.</summary>
/// <param name="PhoneHint">The number it went to, masked except the last 2 digits (e.g. <c>+**********67</c>).</param>
/// <param name="CodeLength">Digits in the code (6).</param>
/// <param name="ResendAfterSeconds">Seconds before another code may be asked for (30).</param>
public sealed record SmsCodeSentResponse(string PhoneHint, int CodeLength, int ResendAfterSeconds);

/// <summary>The steps every SMS send shares: the switch, the limits, the message, the send and the audit row.</summary>
public sealed class SmsCodeDispatcher(
    IUserAccounts accounts,
    ISmsSender sms,
    SmsSendThrottle throttle,
    TwoFactorSmsOptions options,
    IAuditLogWriter audit,
    ICurrentUser caller)
{
    /// <summary>Throws <see cref="EntityNotFoundException"/> (404) while SMS 2FA is switched off.</summary>
    public void RequireEnabled()
    {
        if (!options.Enabled)
        {
            throw new EntityNotFoundException("Feature", "sms-two-factor");
        }
    }

    /// <summary>
    /// Takes a send from the per-<paramref name="scopeKey"/> limit and the per-account limit (429 <c>sms-send-limit</c> when
    /// either is used up), then generates, sends and audits the code. No phone number: 409 <c>phone-number-missing</c>.
    /// </summary>
    public async Task<SmsCodeSentResponse> SendAsync(
        UserAccount user,
        SmsCodePurpose purpose,
        string scopeKey,
        int maxScopeSends,
        TimeSpan scopeWindow,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(user);
        var wait = throttle.TryAcquire(scopeKey, maxScopeSends, scopeWindow, SmsTwoFactorPolicy.MinInterval)
            ?? throttle.TryAcquire("account:" + user.Id.ToString("N"), SmsTwoFactorPolicy.MaxSendsPerAccount, SmsTwoFactorPolicy.AccountWindow, TimeSpan.Zero);
        if (wait is { } retryAfter)
        {
            throw new SmsSendLimitException(retryAfter);
        }

        var code = await accounts.GenerateSmsCodeAsync(user.Id, purpose, cancellationToken)
            ?? throw new StateConflictException(AccountProblemCodes.PhoneNumberMissing, "The account has no phone number.");

        await sms.SendAsync(code.PhoneNumber, SmsMessages.Code(user.PreferredLanguage ?? LanguageCodes.Default, code.Code), cancellationToken);
        await audit.WriteAsync(
            new AuditEntry(
                user.Id,
                AuditActions.TwoFactorSmsSent,
                "User",
                user.Id.ToString(),
                caller.IpAddress,
                JsonSerializer.Serialize(new Dictionary<string, object?>(StringComparer.Ordinal)
                {
                    ["purpose"] = purpose == SmsCodePurpose.Enrolment ? "enrolment" : "sign-in",
                })),
            cancellationToken);

        return new SmsCodeSentResponse(SmsMessages.PhoneHint(code.PhoneNumber), SmsTwoFactorPolicy.CodeLength, (int)SmsTwoFactorPolicy.MinInterval.TotalSeconds);
    }

    /// <summary>A throttle key for an opaque token (its SHA-256, so the token itself is never kept).</summary>
    public static string KeyFor(string prefix, string token)
    {
        ArgumentNullException.ThrowIfNull(token);
        return prefix + ":" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token)));
    }
}

/// <summary>The text of an SMS code message, and the masked number shown to the user.</summary>
public static class SmsMessages
{
    /// <summary>One short SMS in the account's language.</summary>
    public static string Code(Language language, string code) => language switch
    {
        Language.En => $"Your FridgeFork code is {code}. Do not share it with anyone.",
        Language.Fi => $"FridgeFork-koodisi on {code}. Älä kerro sitä kenellekään.",
        _ => $"Вашият код за FridgeFork е {code}. Не го споделяйте с никого.",
    };

    /// <summary>"+359881234567" → "+**********67".</summary>
    public static string PhoneHint(string phone)
    {
        ArgumentNullException.ThrowIfNull(phone);
        var digits = phone.Count(char.IsAsciiDigit);
        var shown = Math.Min(2, digits);
        var builder = new StringBuilder(phone.Length);
        if (phone.StartsWith('+'))
        {
            builder.Append('+');
        }

        builder.Append('*', digits - shown);
        builder.Append(phone.Where(char.IsAsciiDigit).TakeLast(shown).ToArray());
        return builder.ToString();
    }
}

/// <summary>
/// Use case: send the SMS code of a sign-in (<c>POST /api/v1/auth/login/2fa/sms/send</c>) for an account whose 2FA method
/// is SMS. Needs the <c>challenge.token</c> of <c>POST /auth/login</c> (or of a Google / Facebook sign-in). At most 3 sends
/// per challenge, 30 s apart, and 10 an hour per account (429 <c>sms-send-limit</c>). The code goes to
/// <c>POST /auth/login/2fa</c>. Invalid or expired challenge, or an account without SMS 2FA: <see cref="AuthFailure.InvalidChallenge"/>.
/// Admin and SuperAdmin: 403 <c>two-factor-sms-not-allowed-for-role</c>. While locked out: <see cref="AuthFailure.LockedOut"/>
/// (no SMS). Audits <c>auth.2fa-sms-sent</c>.
/// </summary>
public sealed class SendLoginSmsCodeHandler(
    IUserAccounts accounts,
    IChallengeTokens challenges,
    SmsCodeDispatcher dispatcher,
    TimeProvider timeProvider)
{
    public async Task<AuthResult<SmsCodeSentResponse>> HandleAsync(ChallengeRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        dispatcher.RequireEnabled();

        var userId = challenges.Validate(request.ChallengeToken, ChallengePurpose.TwoFactor);
        var user = userId is null ? null : await accounts.FindByIdAsync(userId.Value, cancellationToken);
        if (user is null || !user.TwoFactorEnabled)
        {
            return AuthResult<SmsCodeSentResponse>.Fail(AuthFailure.InvalidChallenge);
        }

        if (Roles.AtLeast(user.Roles, RoleLevel.Admin))
        {
            throw new ActionForbiddenException(ForbiddenCodes.TwoFactorSmsNotAllowedForRole, "Admin accounts use an authenticator app.");
        }

        if (!user.UsesSmsTwoFactor)
        {
            return AuthResult<SmsCodeSentResponse>.Fail(AuthFailure.InvalidChallenge);
        }

        if (user.LockoutEnd is { } end && end > timeProvider.GetUtcNow())
        {
            return AuthResult<SmsCodeSentResponse>.Fail(AuthFailure.LockedOut, end);
        }

        var sent = await dispatcher.SendAsync(
            user,
            SmsCodePurpose.SignIn,
            SmsCodeDispatcher.KeyFor("challenge", request.ChallengeToken),
            SmsTwoFactorPolicy.MaxSendsPerChallenge,
            SmsTwoFactorPolicy.ChallengeWindow,
            cancellationToken);
        return AuthResult<SmsCodeSentResponse>.Ok(sent);
    }
}
