using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using SIT.DepartmentSystem.Web.Data;
using SIT.DepartmentSystem.Web.Entities;

namespace SIT.DepartmentSystem.Web.Services.KmIntegration;

public sealed class KmIdentityAuthorityUnavailableException(string message) : Exception(message);

public enum SharedIdentityLookupOutcome
{
    Active,
    InactiveOrNotFound,
    Unavailable
}

public sealed record SharedIdentitySubjectSnapshot(
    SharedIdentityLookupOutcome Outcome,
    string? Account,
    string? Department,
    string? CsitRole,
    bool IsAccountActive,
    long? SecurityVersion,
    long? AuthorizationVersion,
    bool CsitAccessActive = true,
    string? KmAccessStatus = null,
    string? KmRole = null,
    long? KmAuthorizationVersion = null);

public interface ISharedIdentityAccessLookup
{
    Task<SharedIdentitySubjectSnapshot> GetSubjectAsync(Guid subject, CancellationToken cancellationToken = default);
}

public sealed class SharedIdentityAccessLookup(
    HttpClient httpClient,
    IConfiguration configuration) : ISharedIdentityAccessLookup
{
    public async Task<SharedIdentitySubjectSnapshot> GetSubjectAsync(
        Guid subject,
        CancellationToken cancellationToken = default)
    {
        var clientId = configuration["SharedIdentity:ClientId"];
        var clientSecret = configuration["SharedIdentity:ClientSecret"];
        var authority = configuration["SharedIdentity:Authority"];
        if (string.IsNullOrWhiteSpace(clientId) || string.IsNullOrWhiteSpace(clientSecret) ||
            string.IsNullOrWhiteSpace(authority))
        {
            return new(SharedIdentityLookupOutcome.Unavailable, null, null, null, false, null, null);
        }

        using var request = new HttpRequestMessage(HttpMethod.Get,
            $"{authority.TrimEnd('/')}/internal/csit/session-status/{subject:D}");
        request.Headers.Authorization = new AuthenticationHeaderValue("Basic",
            Convert.ToBase64String(Encoding.UTF8.GetBytes($"{clientId}:{clientSecret}")));

        SharedIdentitySessionState? state;
        try
        {
            using var response = await httpClient.SendAsync(request, cancellationToken);
            if (response.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Gone or
                HttpStatusCode.Forbidden or HttpStatusCode.Unauthorized)
            {
                return new(SharedIdentityLookupOutcome.InactiveOrNotFound, null, null, null, false, null, null);
            }
            if (!response.IsSuccessStatusCode)
            {
                return new(SharedIdentityLookupOutcome.Unavailable, null, null, null, false, null, null);
            }
            state = await response.Content.ReadFromJsonAsync<SharedIdentitySessionState>(cancellationToken);
            if (state is null || string.IsNullOrWhiteSpace(state.Account) ||
                string.IsNullOrWhiteSpace(state.Department) ||
                string.IsNullOrWhiteSpace(state.CsitRoles))
            {
                return new(SharedIdentityLookupOutcome.Unavailable, null, null, null, false, null, null);
            }
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException)
        {
            if (cancellationToken.IsCancellationRequested) throw;
            return new(SharedIdentityLookupOutcome.Unavailable, null, null, null, false, null, null);
        }

        return new(
            SharedIdentityLookupOutcome.Active,
            state.Account.Trim().ToLowerInvariant(),
            state.Department.Trim(),
            state.CsitRoles.Trim(),
            true,
            state.SecurityVersion,
            state.AuthorizationVersion);
    }
}

public sealed class KmIdentityAccessService(
    IDbContextFactory<AppDbContext> dbFactory,
    ISharedIdentityAccessLookup identityLookup,
    TimeProvider? clock = null,
    IKmAuthorityAccessLookup? kmAuthority = null)
{
    private readonly TimeProvider time = clock ?? TimeProvider.System;

    public async Task<KmIdentityAccessStatusResponse?> GetAccessStatusAsync(
        Guid subject,
        CancellationToken cancellationToken = default)
    {
        if (subject == Guid.Empty) return null;

        SharedIdentitySubjectSnapshot live;
        var km = kmAuthority is null ? null : await kmAuthority.GetAsync(subject, cancellationToken);
        if (km?.Outcome == KmAuthorityLookupOutcome.Unavailable)
            throw new KmIdentityAuthorityUnavailableException("KM identity authority is unavailable.");
        if (km?.Status is { KmAccessStatus: not null } status &&
            !string.Equals(status.KmAccessStatus, "NotConfigured", StringComparison.Ordinal))
        {
            live = new SharedIdentitySubjectSnapshot(
                status.IsActive ? SharedIdentityLookupOutcome.Active : SharedIdentityLookupOutcome.InactiveOrNotFound,
                status.Account, status.Department,
                status.CsitAccessActive ? status.CsitRoles : status.IdentityCategory,
                status.IsActive, status.SecurityVersion,
                status.CsitAccessActive ? status.CsitAuthorizationVersion : status.KmAuthorizationVersion,
                status.CsitAccessActive, status.KmAccessStatus, status.KmRole,
                status.KmAuthorizationVersion);
        }
        else live = await identityLookup.GetSubjectAsync(subject, cancellationToken);
        if (live.Outcome == SharedIdentityLookupOutcome.Unavailable)
        {
            throw new KmIdentityAuthorityUnavailableException(
                "Shared Identity authority is currently unavailable for verification.");
        }

        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        var localUser = await db.Users.AsNoTracking()
            .SingleOrDefaultAsync(x => x.IdentityUserId == subject, cancellationToken);
        var now = time.GetUtcNow();

        if (live.Outcome == SharedIdentityLookupOutcome.InactiveOrNotFound)
        {
            if (localUser is null && string.IsNullOrWhiteSpace(live.Account)) return null;
            return new KmIdentityAccessStatusResponse(
                KmDocumentAccessPolicySchema.CurrentVersion,
                "CSIT",
                subject,
                (live.Account ?? localUser!.Account).Trim().ToLowerInvariant(),
                KmDocumentAccessEvaluator.NormalizeDepartment(live.Department ?? localUser?.Department),
                AccessScope: null,
                IsCsitInternal: false,
                IsAdmin: false,
                IsTeamLeader: false,
                IsActive: false,
                SecurityVersion: live.SecurityVersion,
                AuthorizationVersion: live.AuthorizationVersion,
                CheckedAtUtc: now,
                KmIdentityAccessEnforcementRules.Default,
                live.KmAccessStatus, live.KmRole, live.KmAuthorizationVersion,
                live.CsitAccessActive);
        }

        var account = live.Account?.Trim().ToLowerInvariant();
        if (string.IsNullOrWhiteSpace(account)) return null;

        var department = KmDocumentAccessEvaluator.NormalizeDepartment(live.Department);

        var (accessScope, isAdmin) = ResolveRoleScope(live.CsitRole);
        isAdmin &= live.CsitAccessActive;
        var isCsitInternal = string.Equals(accessScope, SystemAuthorization.AccessScopes.CsitStaff,
            StringComparison.Ordinal);

        var isTeamLeader = live.CsitAccessActive && await (
            from routing in db.TeamRoutings.AsNoTracking()
            join team in db.SystemOptions.AsNoTracking()
                on routing.TeamOptionId equals team.Id
            where routing.IsEnabled && team.IsEnabled &&
                  team.Category == SystemOptionCategories.Team &&
                  routing.LeaderAccount.ToLower() == account
            select routing.Id).AnyAsync(cancellationToken);

        return new KmIdentityAccessStatusResponse(
            KmDocumentAccessPolicySchema.CurrentVersion,
            "CSIT",
            subject,
            account,
            department,
            accessScope,
            isCsitInternal,
            isAdmin,
            isTeamLeader,
            IsActive: live.IsAccountActive && !string.IsNullOrWhiteSpace(department) && !string.IsNullOrWhiteSpace(accessScope),
            live.SecurityVersion,
            live.AuthorizationVersion,
            now,
            KmIdentityAccessEnforcementRules.Default,
            live.KmAccessStatus, live.KmRole, live.KmAuthorizationVersion,
            live.CsitAccessActive);
    }

    private static (string? AccessScope, bool IsAdmin) ResolveRoleScope(string? csitRole)
    {
        if (!string.IsNullOrWhiteSpace(csitRole))
        {
            var tokens = csitRole.Split(' ',
                StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            if (tokens.Contains("Admin"))
                return (SystemAuthorization.AccessScopes.CsitStaff, true);
            if (tokens.Contains("CsitStaff"))
                return (SystemAuthorization.AccessScopes.CsitStaff, false);
            if (tokens.Contains("RdApplicant"))
                return (SystemAuthorization.AccessScopes.RdApplicant, false);
            return (null, false);
        }

        return (null, false);
    }
}
