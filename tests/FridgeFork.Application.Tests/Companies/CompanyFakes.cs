using FridgeFork.Application.Abstractions.Admin;
using FridgeFork.Application.Abstractions.Companies;
using FridgeFork.Application.Tests.ShoppingList;
using FridgeFork.Domain.Common;

namespace FridgeFork.Application.Tests.Companies;

/// <summary>Ids and builders shared by the company unit tests.</summary>
internal static class CompanyTestData
{
    public static readonly Guid OrgId = Guid.Parse("c0c0c0c0-0000-4000-8000-000000000001");
    public static readonly Guid OtherOrgId = Guid.Parse("c0c0c0c0-0000-4000-8000-000000000002");
    public static readonly Guid CompanyAdminId = Guid.Parse("c0c0c0c0-0000-4000-8000-0000000000a1");
    public static readonly Guid MemberId = Guid.Parse("c0c0c0c0-0000-4000-8000-0000000000b1");
    public static readonly Guid OutsiderId = Guid.Parse("c0c0c0c0-0000-4000-8000-0000000000c1");

    /// <summary>A signed-in caller whose token carries the stored roles of <paramref name="level"/> plus CompanyAdmin.</summary>
    public static TestCaller CompanyAdminCaller(Guid? id = null, RoleLevel level = RoleLevel.Premium) =>
        new(id ?? CompanyAdminId, [.. Roles.StoredRolesFor(level), Roles.CompanyAdmin]);

    public static ManagedUser User(
        Guid id,
        RoleLevel level = RoleLevel.User,
        bool companyAdmin = false,
        Guid? organizationId = null,
        DateTime? proExpiresAt = null,
        DateTime? deletedAt = null) => new(
            id,
            $"{id:N}@example.test",
            "Member",
            companyAdmin ? [.. Roles.StoredRolesFor(level), Roles.CompanyAdmin] : Roles.StoredRolesFor(level),
            proExpiresAt,
            TwoFactorEnabled: false,
            CreatedAt: new DateTime(2026, 11, 1, 0, 0, 0, DateTimeKind.Utc),
            LockoutEnd: null,
            DeletedAt: deletedAt,
            OrganizationId: organizationId,
            OrganizationName: organizationId is null ? null : "E2E Company");
}

/// <summary>An in-memory <see cref="ICompanyDirectory"/>: the context of the company admin and the members of each organization.</summary>
internal sealed class FakeCompanyDirectory : ICompanyDirectory
{
    /// <summary>Company admin context per user id; a missing key means "no longer a company admin in the database".</summary>
    public Dictionary<Guid, CompanyAdminContext> Contexts { get; } = [];

    public HashSet<(Guid Organization, Guid User)> Members { get; } = [];

    public Dictionary<Guid, CompanyMembership> Memberships { get; } = [];

    /// <summary>Pairs (viewer, author) that share an organization.</summary>
    public HashSet<(Guid Viewer, Guid Author)> Sharing { get; } = [];

    public static FakeCompanyDirectory ForActiveCompany()
    {
        var directory = new FakeCompanyDirectory();
        directory.Contexts[CompanyTestData.CompanyAdminId] = new CompanyAdminContext(CompanyTestData.OrgId, "E2E Company", OrganizationActive: true);
        directory.Members.Add((CompanyTestData.OrgId, CompanyTestData.CompanyAdminId));
        directory.Members.Add((CompanyTestData.OrgId, CompanyTestData.MemberId));
        return directory;
    }

    public Task<CompanyAdminContext?> GetCompanyAdminContextAsync(Guid userId, CancellationToken cancellationToken) =>
        Task.FromResult(Contexts.TryGetValue(userId, out var context) ? context : null);

    public Task<CompanyMembership?> OrganizationOfAsync(Guid userId, CancellationToken cancellationToken) =>
        Task.FromResult(Memberships.TryGetValue(userId, out var membership) ? membership : null);

    public Task<bool> ShareOrganizationAsync(Guid viewerId, Guid authorId, CancellationToken cancellationToken) =>
        Task.FromResult(Sharing.Contains((viewerId, authorId)));

    public Task<bool> IsMemberAsync(Guid organizationId, Guid userId, CancellationToken cancellationToken) =>
        Task.FromResult(Members.Contains((organizationId, userId)));
}

/// <summary>A user-management port over a list of accounts; remembers the last role change and soft-delete.</summary>
internal sealed class FakeUserDirectory(params ManagedUser[] users) : IUserAdministration
{
    private readonly Dictionary<Guid, ManagedUser> _users = users.ToDictionary(u => u.Id);

    public (Guid UserId, RoleLevel Level, DateTime? ProExpiresAt)? LastRole { get; private set; }

    public Task<ManagedUser?> FindAsync(Guid userId, CancellationToken cancellationToken) =>
        Task.FromResult(_users.TryGetValue(userId, out var user) ? user : null);

    public Task<ManagedUser?> SetRoleAsync(Guid userId, RoleLevel level, DateTime? proExpiresAt, bool clearPlanRequest, CancellationToken cancellationToken)
    {
        LastRole = (userId, level, proExpiresAt);
        if (!_users.TryGetValue(userId, out var user))
        {
            return Task.FromResult<ManagedUser?>(null);
        }

        // Mirror the real store: only the ladder roles change, CompanyAdmin stays.
        var roles = Roles.StoredRolesFor(level).Concat(user.IsCompanyAdmin ? [Roles.CompanyAdmin] : []).ToList();
        var updated = user with { StoredRoles = roles, ProExpiresAt = proExpiresAt };
        _users[userId] = updated;
        return Task.FromResult<ManagedUser?>(updated);
    }

    public Task<ManagedUserPage> ListAsync(ManagedUserQuery query, CancellationToken cancellationToken) => throw new NotSupportedException();

    public Task<CreateUserResult> CreateAsync(NewManagedUser user, CancellationToken cancellationToken) => throw new NotSupportedException();

    public Task<ManagedUser?> SoftDeleteAsync(Guid userId, Guid deletedBy, DateTime nowUtc, CancellationToken cancellationToken) => throw new NotSupportedException();

    public Task<ManagedUser?> RestoreAsync(Guid userId, CancellationToken cancellationToken) => throw new NotSupportedException();

    public Task<EraseUserResult> EraseAsync(Guid userId, CancellationToken cancellationToken) => throw new NotSupportedException();
}
