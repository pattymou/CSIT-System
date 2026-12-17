using System.Security.Claims;
using Microsoft.EntityFrameworkCore;
using SIT.DepartmentSystem.Web.Data;
using SIT.DepartmentSystem.Web.Entities;
using SIT.DepartmentSystem.Web.Models.Api;
using SIT.DepartmentSystem.Web.Services;
using SIT.DepartmentSystem.Web.Services.Implementations;

namespace ApprovalFramework.Tests;

public sealed class ReservationExternalVisibilityTests
{
    [Fact]
    public async Task ExternalOverviewAndEnvironmentOptionsExcludeHiddenEquipment()
    {
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString("N")).Options;
        await using var db = new AppDbContext(options);
        var team = new SystemOption { Id = Guid.NewGuid(), Category = SystemOptionCategories.Team,
            Name = "Team", Value = "T", IsEnabled = true };
        var group = new EquipmentGroup { Id = Guid.NewGuid(), Code = "G", Name = "Group",
            OwnerTeamOptionId = team.Id, OwnerTeamOption = team };
        var hidden = new Apparatus { Id = "HIDDEN", Name = "Hidden", ModuleCode = "equipment",
            IsVisibleToExternalUsers = false };
        var visible = new Apparatus { Id = "VISIBLE", Name = "Visible", ModuleCode = "equipment",
            IsVisibleToExternalUsers = true };
        group.Devices.Add(new EquipmentGroupDevice { Id = Guid.NewGuid(), ApparatusId = hidden.Id,
            Apparatus = hidden, EquipmentGroupId = group.Id, EquipmentGroup = group });
        var now = DateTime.UtcNow;
        var hiddenReservation = ReservationFor(hidden, now);
        var visibleReservation = ReservationFor(visible, now);
        db.SystemOptions.Add(team);
        db.EquipmentGroups.Add(group);
        db.Apparatuses.AddRange(hidden, visible);
        db.Reservations.AddRange(hiddenReservation, visibleReservation);
        await db.SaveChangesAsync();

        var service = new ReservationService(db, null!, null!, null!, null!, null!);
        var external = Principal(SystemAuthorization.AccessScopes.RdApplicant);
        var staff = Principal(SystemAuthorization.AccessScopes.CsitStaff);
        Assert.Empty(await service.GetEnvironmentGroupsAsync(external));
        Assert.Null(await service.GetEnvironmentGroupAsync(group.Id, external));
        Assert.Single(await service.GetEnvironmentGroupsAsync(staff));
        await Assert.ThrowsAsync<KeyNotFoundException>(() => service.GetEnvironmentGroupCalendarAsync(
            group.Id, now.AddDays(-1), now.AddDays(2), external));
        Assert.Single(await service.GetEnvironmentGroupCalendarAsync(
            group.Id, now.AddDays(-1), now.AddDays(2), staff));
        var query = new ReservationOverviewQuery { From = now.AddDays(-1), To = now.AddDays(2) };
        var externalOverview = await service.GetOverviewAsync(query, external);
        Assert.Equal(1, externalOverview.TotalCount);
        Assert.Equal(visibleReservation.Id, Assert.Single(externalOverview.Items).ReservationId);
        Assert.Equal(2, (await service.GetOverviewAsync(query, staff)).TotalCount);
    }

    private static ClaimsPrincipal Principal(string scope) => new(new ClaimsIdentity(
        [new Claim(SystemAuthorization.AccessScopeClaim, scope)], "test"));

    private static Reservation ReservationFor(Apparatus apparatus, DateTime now)
    {
        var reservation = new Reservation
        {
            Id = Guid.NewGuid(), ReservationNo = Guid.NewGuid().ToString("N"),
            ApplicantAccount = "applicant", ApplicantName = "Applicant",
            ApplicantDepartment = "RD", ApplicantExtension = "100", Purpose = "Test",
            ProductModelName = "Product", Customer = "Customer", ProjectSubPu = "Project",
            ApplicantAgentName = "Agent", ApplicantAgentExtension = "101",
            ApplicantAgentEmail = "agent@example.test", StartTime = now,
            EndTime = now.AddDays(1), CreatedAt = now
        };
        reservation.Items.Add(new ReservationItem { Id = Guid.NewGuid(),
            ReservationId = reservation.Id, Reservation = reservation,
            ApparatusId = apparatus.Id, Apparatus = apparatus, ApparatusName = apparatus.Name });
        reservation.Submit(now);
        return reservation;
    }
}
