using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using SIT.DepartmentSystem.Web.Data;
using SIT.DepartmentSystem.Web.Entities;

namespace SIT.DepartmentSystem.Web.Services.KmIntegration;

public record KmEquipmentLiveStatus(
    string EquipmentId, string EquipmentName, string? Model,
    bool IsInUse, string Custodian, DateTimeOffset CheckedAtUtc);

public sealed record KmEquipmentLiveStatusInternal(
    string EquipmentId, string EquipmentName, string? Model,
    bool IsInUse, string Custodian, DateTimeOffset CheckedAtUtc,
    DateTimeOffset? BorrowedUntilUtc)
    : KmEquipmentLiveStatus(EquipmentId, EquipmentName, Model, IsInUse, Custodian, CheckedAtUtc);

public sealed record KmEquipmentSearchItem(
    string EquipmentId, string EquipmentName, string? Model, DateTimeOffset CheckedAtUtc);

public sealed record KmEquipmentSearchPage(
    IReadOnlyList<KmEquipmentSearchItem> Items, int Page, int PageSize, bool HasMore);

public sealed record KmAuthorityAccessStatus(
    Guid Subject, bool IsActive, string? IdentityCategory,
    string? Department, long SecurityVersion, long? KmAuthorizationVersion,
    string? Account = null, string? KmAccessStatus = null, string? KmRole = null,
    bool CsitAccessActive = false, long? CsitAuthorizationVersion = null,
    DateTimeOffset? CheckedAtUtc = null, string? CsitRoles = null);

public enum KmAuthorityLookupOutcome { Active, Denied, Unavailable }
public sealed record KmAuthorityLookup(KmAuthorityLookupOutcome Outcome, KmAuthorityAccessStatus? Status);

public interface IKmAuthorityAccessLookup
{
    Task<KmAuthorityLookup> GetAsync(Guid subject, CancellationToken cancellationToken);
}

public sealed class KmAuthorityAccessLookup(HttpClient http, IConfiguration configuration)
    : IKmAuthorityAccessLookup
{
    public async Task<KmAuthorityLookup> GetAsync(Guid subject, CancellationToken cancellationToken)
    {
        var clientId = configuration["SharedIdentity:ClientId"];
        var secret = configuration["SharedIdentity:ClientSecret"];
        var authority = configuration["SharedIdentity:Authority"];
        if (string.IsNullOrWhiteSpace(clientId) || string.IsNullOrWhiteSpace(secret) ||
            string.IsNullOrWhiteSpace(authority))
            return new(KmAuthorityLookupOutcome.Unavailable, null);

        using var request = new HttpRequestMessage(HttpMethod.Get,
            $"{authority.TrimEnd('/')}/internal/km/access-status/{subject:D}");
        request.Headers.Authorization = new AuthenticationHeaderValue("Basic",
            Convert.ToBase64String(Encoding.UTF8.GetBytes($"{clientId}:{secret}")));
        request.Headers.CacheControl = new CacheControlHeaderValue { NoStore = true };
        try
        {
            using var response = await http.SendAsync(request, cancellationToken);
            if (response.StatusCode == HttpStatusCode.NotFound)
                return new(KmAuthorityLookupOutcome.Denied, null);
            if (!response.IsSuccessStatusCode)
                return new(KmAuthorityLookupOutcome.Unavailable, null);
            var status = await response.Content.ReadFromJsonAsync<KmAuthorityAccessStatus>(cancellationToken);
            if (status is null || status.Subject != subject ||
                status.KmAccessStatus is not ("Active" or "Disabled" or "Pending" or "NotConfigured") ||
                status.CheckedAtUtc is null ||
                Math.Abs((DateTimeOffset.UtcNow - status.CheckedAtUtc.Value).TotalSeconds) > 60 ||
                string.IsNullOrWhiteSpace(status.Account) ||
                string.IsNullOrWhiteSpace(status.Department))
                return new(KmAuthorityLookupOutcome.Unavailable, null);
            if (
                !status.IsActive || status.KmAuthorizationVersion is null ||
                status.IdentityCategory is not ("CsitStaff" or "RdApplicant") ||
                status.KmRole is not ("User" or "Admin"))
                return new(KmAuthorityLookupOutcome.Denied, status);
            return new(KmAuthorityLookupOutcome.Active, status);
        }
        catch (Exception exception) when (exception is HttpRequestException or TaskCanceledException or JsonException)
        {
            if (cancellationToken.IsCancellationRequested) throw;
            return new(KmAuthorityLookupOutcome.Unavailable, null);
        }
    }
}

public sealed class KmEquipmentLiveStatusService(
    IDbContextFactory<AppDbContext> dbFactory,
    IKmAuthorityAccessLookup authority,
    TimeProvider? clock = null)
{
    private readonly TimeProvider time = clock ?? TimeProvider.System;

    public async Task<(KmAuthorityLookupOutcome Outcome, KmEquipmentLiveStatus? Equipment)> GetAsync(
        Guid subject, string equipmentId, CancellationToken cancellationToken)
    {
        if (subject == Guid.Empty || string.IsNullOrWhiteSpace(equipmentId))
            return (KmAuthorityLookupOutcome.Denied, null);
        var identity = await authority.GetAsync(subject, cancellationToken);
        if (identity.Outcome != KmAuthorityLookupOutcome.Active)
            return (identity.Outcome, null);
        var identityCategory = identity.Status?.IdentityCategory;
        if (identityCategory is not ("CsitStaff" or "RdApplicant"))
            return (KmAuthorityLookupOutcome.Unavailable, null);

        try
        {
            await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
            // Select only allowed equipment columns. Reservation rows never leave CSIT.
            var equipment = await db.Apparatuses.AsNoTracking()
                .Where(x => x.Id == equipmentId && x.ModuleCode == "equipment"
                    && (identityCategory != "RdApplicant" || x.IsVisibleToExternalUsers))
                .Select(x => new { x.Id, x.Name, x.Model, x.CustodianAccount })
                .SingleOrDefaultAsync(cancellationToken);
            if (equipment is null) return (KmAuthorityLookupOutcome.Active, null);
            if (string.IsNullOrWhiteSpace(equipment.CustodianAccount))
                return (KmAuthorityLookupOutcome.Unavailable, null);

            var custodian = await db.Users.AsNoTracking()
                .Where(x => x.Account.ToLower() == equipment.CustodianAccount.ToLower())
                .Select(x => x.DisplayName).SingleOrDefaultAsync(cancellationToken);
            if (string.IsNullOrWhiteSpace(custodian))
                return (KmAuthorityLookupOutcome.Unavailable, null);

            if (identityCategory == "RdApplicant")
            {
                var isInUse = await db.ReservationItems.AsNoTracking().AnyAsync(x =>
                    x.ApparatusId == equipment.Id && x.Reservation.Status == ReservationStatus.Borrowed,
                    cancellationToken);
                return (KmAuthorityLookupOutcome.Active,
                    new KmEquipmentLiveStatus(equipment.Id, equipment.Name, equipment.Model,
                        isInUse, custodian, time.GetUtcNow()));
            }

            // A borrowed record remains current until returned, including after its planned end.
            // If more than one borrowed record exists, no single end time is authoritative.
            var borrowed = await db.ReservationItems.AsNoTracking()
                .Where(x => x.ApparatusId == equipment.Id &&
                    x.Reservation.Status == ReservationStatus.Borrowed)
                .Select(x => new { x.Reservation.StartTime, x.Reservation.EndTime })
                .Take(2).ToListAsync(cancellationToken);
            DateTimeOffset? borrowedUntilUtc = borrowed.Count == 1 &&
                borrowed[0].EndTime.Kind == DateTimeKind.Utc &&
                borrowed[0].EndTime > borrowed[0].StartTime
                ? new DateTimeOffset(borrowed[0].EndTime)
                : null;
            return (KmAuthorityLookupOutcome.Active,
                new KmEquipmentLiveStatusInternal(equipment.Id, equipment.Name, equipment.Model,
                    borrowed.Count != 0, custodian, time.GetUtcNow(), borrowedUntilUtc));
        }
        catch (Exception) when (!cancellationToken.IsCancellationRequested)
        {
            return (KmAuthorityLookupOutcome.Unavailable, null);
        }
    }
}

public sealed class KmEquipmentSearchService(
    IDbContextFactory<AppDbContext> dbFactory,
    IKmAuthorityAccessLookup authority,
    TimeProvider? clock = null)
{
    private readonly TimeProvider time = clock ?? TimeProvider.System;

    public async Task<(KmAuthorityLookupOutcome Outcome, KmEquipmentSearchPage? Page)> SearchAsync(
        Guid subject, string query, int page, int pageSize, CancellationToken cancellationToken)
    {
        var identity = await authority.GetAsync(subject, cancellationToken);
        if (identity.Outcome != KmAuthorityLookupOutcome.Active)
            return (identity.Outcome, null);
        if (identity.Status?.IdentityCategory is not ("CsitStaff" or "RdApplicant"))
            return (KmAuthorityLookupOutcome.Unavailable, null);
        var isExternal = identity.Status.IdentityCategory == "RdApplicant";

        try
        {
            await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
            var term = query.Trim().ToLowerInvariant();
            var rows = await db.Apparatuses.AsNoTracking()
                .Where(x => x.ModuleCode == "equipment" &&
                    (!isExternal || x.IsVisibleToExternalUsers) &&
                    (x.Name.ToLower().Contains(term) ||
                     (x.Model != null && x.Model.ToLower().Contains(term))))
                .OrderBy(x => x.Name).ThenBy(x => x.Id)
                .Skip((page - 1) * pageSize).Take(pageSize + 1)
                .Select(x => new { x.Id, x.Name, x.Model })
                .ToListAsync(cancellationToken);
            var checkedAt = time.GetUtcNow();
            var items = rows.Take(pageSize)
                .Select(x => new KmEquipmentSearchItem(x.Id, x.Name, x.Model, checkedAt))
                .ToArray();
            return (KmAuthorityLookupOutcome.Active,
                new KmEquipmentSearchPage(items, page, pageSize, rows.Count > pageSize));
        }
        catch (Exception) when (!cancellationToken.IsCancellationRequested)
        {
            return (KmAuthorityLookupOutcome.Unavailable, null);
        }
    }
}
