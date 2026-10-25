using FridgeFork.Domain.Common;
using Microsoft.AspNetCore.Identity;

namespace FridgeFork.Infrastructure.Persistence;

/// <summary>
/// The Identity user. Identity stays out of Domain: domain entities hold only a <c>UserId</c>.
/// Roles ("User", "Admin") are Identity roles.
/// </summary>
public class ApplicationUser : IdentityUser<Guid>
{
    public string? DisplayName { get; set; }

    /// <summary>The remembered UI language; null until the user picks one.</summary>
    public Language? PreferredLanguage { get; set; }

    public DateTime CreatedAt { get; set; }
}
