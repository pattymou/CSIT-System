using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using SIT.DepartmentSystem.Web.Data;
using SIT.DepartmentSystem.Web.Entities;
using SIT.DepartmentSystem.Web.Models;
using SIT.DepartmentSystem.Web.Services.KmIntegration;

namespace ApprovalFramework.Tests;

public sealed class KmEquipmentLiveStatusTests
{
    private readonly Guid subject = Guid.NewGuid();

    [Fact]
    public async Task ApprovedFutureReservationIsNotCurrentUse_BorrowedIs_AndResponseHasOnlyApprovedFields()
    {
        var factory = new Factory();
        var now = DateTime.UtcNow;
        await using (var db = factory.CreateDbContext())
        {
            var equipment = new Apparatus
            {
                Id = "EQ-001", Name = "Spectrum Analyzer", Model = "X1",
                ModuleCode = "equipment", CustodianAccount = "keeper"
            };
            db.Apparatuses.Add(equipment);
            db.Users.Add(new AppUser { Id = Guid.NewGuid(), Account = "keeper", DisplayName = "設備保管人" });
            var reservation = new Reservation
            {
                Id = Guid.NewGuid(), ApplicantAccount = "borrower", ApplicantName = "Borrower",
                ApplicantDepartment = "RD-A", Purpose = "Test", ProductModelName = "Product",
                Customer = "Customer", ProjectSubPu = "Project", ApplicantExtension = "100",
                ApplicantAgentName = "Agent", ApplicantAgentExtension = "101",
                ApplicantAgentEmail = "agent@example.test", StartTime = now.AddDays(1),
                EndTime = now.AddDays(2)
            };
            var item = new ReservationItem
            {
                Id = Guid.NewGuid(), ReservationId = reservation.Id, ApparatusId = equipment.Id,
                Reservation = reservation, Apparatus = equipment
            };
            reservation.Items.Add(item);
            reservation.Submit(now);
            reservation.Approve("keeper", now);
            db.Reservations.Add(reservation);
            await db.SaveChangesAsync();
        }

        var service = new KmEquipmentLiveStatusService(factory, new StubAuthority(subject, true));
        var (_, approved) = await service.GetAsync(subject, "EQ-001", CancellationToken.None);
        Assert.NotNull(approved);
        Assert.False(approved.IsInUse);
        var fields = JsonSerializer.SerializeToElement(approved).EnumerateObject()
            .Select(x => x.Name).ToHashSet(StringComparer.Ordinal);
        Assert.True(fields.SetEquals(new[]
        {
            "EquipmentId", "EquipmentName", "Model", "IsInUse", "Custodian", "CheckedAtUtc"
        }));

        await using (var db = factory.CreateDbContext())
        {
            var reservation = await db.Reservations.SingleAsync();
            reservation.Checkout("keeper", now);
            await db.SaveChangesAsync();
        }
        var (_, borrowed) = await service.GetAsync(subject, "EQ-001", CancellationToken.None);
        Assert.True(borrowed!.IsInUse);
    }

    [Fact]
    public async Task RevokedOrUnavailableAuthorityReturnsNoEquipment()
    {
        var factory = new Factory();
        foreach (var outcome in new[] { KmAuthorityLookupOutcome.Denied, KmAuthorityLookupOutcome.Unavailable })
        {
            var service = new KmEquipmentLiveStatusService(factory, new StubAuthority(subject, false, outcome));
            var result = await service.GetAsync(subject, "EQ-001", CancellationToken.None);
            Assert.Equal(outcome, result.Outcome);
            Assert.Null(result.Equipment);
        }
    }

    private sealed class StubAuthority(Guid expected, bool active,
        KmAuthorityLookupOutcome outcome = KmAuthorityLookupOutcome.Active) : IKmAuthorityAccessLookup
    {
        public Task<KmAuthorityLookup> GetAsync(Guid subject, CancellationToken cancellationToken) =>
            Task.FromResult(new KmAuthorityLookup(active && subject == expected
                ? KmAuthorityLookupOutcome.Active : outcome, null));
    }

    private sealed class Factory : IDbContextFactory<AppDbContext>
    {
        private readonly DbContextOptions<AppDbContext> options =
            new DbContextOptionsBuilder<AppDbContext>()
                .UseInMemoryDatabase(Guid.NewGuid().ToString("N")).Options;
        public AppDbContext CreateDbContext() => new(options);
    }
}
