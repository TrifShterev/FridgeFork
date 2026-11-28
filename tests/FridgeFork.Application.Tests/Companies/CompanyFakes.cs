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

    /// <summary>What <see cref="CreateAsync"/> answers; null means "created" (an account built from the request).</summary>
    public CreateUserResult? CreateResult { get; set; }

    public List<NewManagedUser> CreateCalls { get; } = [];

    public Task<CreateUserResult> CreateAsync(NewManagedUser user, CancellationToken cancellationToken)
    {
        CreateCalls.Add(user);
        var created = new ManagedUser(
            Guid.NewGuid(),
            user.Email,
            user.DisplayName,
            user.CompanyAdmin ? [.. Roles.StoredRolesFor(user.Level), Roles.CompanyAdmin] : Roles.StoredRolesFor(user.Level),
            user.ProExpiresAt,
            TwoFactorEnabled: false,
            CreatedAt: new DateTime(2026, 11, 28, 0, 0, 0, DateTimeKind.Utc),
            LockoutEnd: null,
            OrganizationId: user.OrganizationId,
            OrganizationName: "E2E Company");
        return Task.FromResult(CreateResult ?? CreateUserResult.Created(created));
    }

    public Task<ManagedUser?> SoftDeleteAsync(Guid userId, Guid deletedBy, DateTime nowUtc, CancellationToken cancellationToken) => throw new NotSupportedException();

    public Task<ManagedUser?> RestoreAsync(Guid userId, CancellationToken cancellationToken) => throw new NotSupportedException();

    public Task<EraseUserResult> EraseAsync(Guid userId, CancellationToken cancellationToken) => throw new NotSupportedException();
}

/// <summary>An <see cref="ICompanyAdminRoles"/> over a dictionary of quotas; records every limit it is asked to store.</summary>
internal sealed class FakeCompanyAdminRoles : ICompanyAdminRoles
{
    public Dictionary<Guid, CompanyUserQuota> Quotas { get; } = [];

    public List<(Guid UserId, int Limit)> SetLimitCalls { get; } = [];

    public Task<ManagedUser?> SetCompanyAdminAsync(Guid userId, bool isCompanyAdmin, CancellationToken cancellationToken) => throw new NotSupportedException();

    public Task<int?> SetCompanyUserLimitAsync(Guid userId, int limit, CancellationToken cancellationToken)
    {
        SetLimitCalls.Add((userId, limit));
        if (!Quotas.TryGetValue(userId, out var before))
        {
            return Task.FromResult<int?>(null);
        }

        Quotas[userId] = before with { Limit = limit };
        return Task.FromResult<int?>(before.Limit);
    }

    public Task<IReadOnlyDictionary<Guid, CompanyUserQuota>> GetCompanyUserQuotasAsync(IEnumerable<Guid> companyAdminIds, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyDictionary<Guid, CompanyUserQuota>>(
            companyAdminIds.Where(Quotas.ContainsKey).Distinct().ToDictionary(id => id, id => Quotas[id]));
}

/// <summary>Collects the audit rows the handler writes.</summary>
internal sealed class RecordingAuditLog : FridgeFork.Application.Abstractions.Auditing.IAuditLogWriter
{
    public List<FridgeFork.Application.Abstractions.Auditing.AuditEntry> Entries { get; } = [];

    public Task WriteAsync(FridgeFork.Application.Abstractions.Auditing.AuditEntry entry, CancellationToken cancellationToken)
    {
        Entries.Add(entry);
        return Task.CompletedTask;
    }
}

/// <summary>An <see cref="IOrganizationStore"/> that only serves <c>GetAsync</c> (what the company-admin handlers read).</summary>
internal sealed class FakeOrganizationStore(params OrganizationDetail[] organizations) : IOrganizationStore
{
    private readonly Dictionary<Guid, OrganizationDetail> _organizations = organizations.ToDictionary(o => o.Id);

    public static OrganizationDetail Detail(Guid id, params CompanyAdminRecord[] admins) => new(
        id,
        "E2E Company",
        "REG-1",
        "REG1",
        null,
        new DateTime(2026, 11, 1, 0, 0, 0, DateTimeKind.Utc),
        null,
        new DateTime(2026, 11, 1, 0, 0, 0, DateTimeKind.Utc),
        null,
        null,
        MemberCount: 3,
        DeletedMemberCount: 0,
        admins);

    public Task<OrganizationDetail?> GetAsync(Guid organizationId, CancellationToken cancellationToken) =>
        Task.FromResult(_organizations.TryGetValue(organizationId, out var found) ? found : null);

    public Task<OrganizationPage> ListAsync(OrganizationQuery query, CancellationToken cancellationToken) => throw new NotSupportedException();

    public Task<OrganizationWriteOutcome> CreateAsync(NewOrganization organization, CancellationToken cancellationToken) => throw new NotSupportedException();

    public Task<OrganizationWriteOutcome> UpdateAsync(OrganizationUpdate update, CancellationToken cancellationToken) => throw new NotSupportedException();

    public Task<OrganizationWriteOutcome> SetActiveAsync(Guid organizationId, bool active, Guid actorId, DateTime nowUtc, CancellationToken cancellationToken) => throw new NotSupportedException();

    public Task<OrganizationWriteOutcome> DeleteIfEmptyAsync(Guid organizationId, CancellationToken cancellationToken) => throw new NotSupportedException();
}
