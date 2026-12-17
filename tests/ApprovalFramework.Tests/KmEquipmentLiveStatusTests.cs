using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using SIT.DepartmentSystem.Web.Controllers;
using SIT.DepartmentSystem.Web.Data;
using SIT.DepartmentSystem.Web.Entities;
using SIT.DepartmentSystem.Web.Models;
using SIT.DepartmentSystem.Web.Services.KmIntegration;

namespace ApprovalFramework.Tests;

public sealed class KmEquipmentLiveStatusTests
{
    private readonly Guid subject = Guid.NewGuid();

    [Fact]
    public async Task BorrowedEndTimeIsOnlyReturnedToCsitStaff_AndOtherStatesStayUnused()
    {
        var factory = new Factory();
        var now = DateTime.UtcNow;
        await using (var db = factory.CreateDbContext())
        {
            var equipment = new Apparatus
            {
                Id = "EQ-001", Name = "Spectrum Analyzer", Model = "X1",
                ModuleCode = "equipment", CustodianAccount = "keeper", IsVisibleToExternalUsers = true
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

        var staffAuthority = new StubAuthority(subject, true, "CsitStaff");
        var service = new KmEquipmentLiveStatusService(factory, staffAuthority);
        var (_, approved) = await service.GetAsync(subject, "EQ-001", CancellationToken.None);
        var approvedInternal = Assert.IsType<KmEquipmentLiveStatusInternal>(approved);
        Assert.False(approved.IsInUse);
        Assert.Null(approvedInternal.BorrowedUntilUtc);
        var fields = JsonSerializer.SerializeToElement((object)approved).EnumerateObject()
            .Select(x => x.Name).ToHashSet(StringComparer.Ordinal);
        Assert.True(fields.SetEquals(new[]
        {
            "EquipmentId", "EquipmentName", "Model", "IsInUse", "Custodian", "CheckedAtUtc",
            "BorrowedUntilUtc"
        }));

        await using (var db = factory.CreateDbContext())
        {
            var reservation = await db.Reservations.SingleAsync();
            reservation.Checkout("keeper", now);
            await db.SaveChangesAsync();
        }
        var (_, borrowed) = await service.GetAsync(subject, "EQ-001", CancellationToken.None);
        Assert.True(borrowed!.IsInUse);
        Assert.Equal(new DateTimeOffset(now.AddDays(2)),
            Assert.IsType<KmEquipmentLiveStatusInternal>(borrowed).BorrowedUntilUtc);

        var rdAuthority = new StubAuthority(subject, true, "RdApplicant");
        var rdController = NewController(factory, rdAuthority);
        var rdResponse = Assert.IsType<OkObjectResult>(await rdController.Get("EQ-001", subject,
            CancellationToken.None));
        var rdFields = JsonSerializer.SerializeToElement(rdResponse.Value!).EnumerateObject()
            .Select(x => x.Name).ToHashSet(StringComparer.Ordinal);
        Assert.True(rdFields.SetEquals(new[]
        {
            "EquipmentId", "EquipmentName", "Model", "IsInUse", "Custodian", "CheckedAtUtc"
        }));

        await using (var db = factory.CreateDbContext())
        {
            var reservation = await db.Reservations.SingleAsync();
            reservation.StartTime = now.AddDays(-2);
            reservation.EndTime = now.AddDays(-1);
            await db.SaveChangesAsync();
        }
        var (_, overdue) = await service.GetAsync(subject, "EQ-001", CancellationToken.None);
        Assert.True(overdue!.IsInUse);
        Assert.Equal(new DateTimeOffset(now.AddDays(-1)),
            Assert.IsType<KmEquipmentLiveStatusInternal>(overdue).BorrowedUntilUtc);

        await using (var db = factory.CreateDbContext())
        {
            var reservation = await db.Reservations.SingleAsync();
            reservation.EndTime = reservation.StartTime;
            await db.SaveChangesAsync();
        }
        var (_, unknownEnd) = await service.GetAsync(subject, "EQ-001", CancellationToken.None);
        Assert.True(unknownEnd!.IsInUse);
        Assert.Null(Assert.IsType<KmEquipmentLiveStatusInternal>(unknownEnd).BorrowedUntilUtc);

        await using (var db = factory.CreateDbContext())
        {
            var reservation = await db.Reservations.SingleAsync();
            reservation.Return("keeper", now);
            await db.SaveChangesAsync();
        }
        var (_, returned) = await service.GetAsync(subject, "EQ-001", CancellationToken.None);
        Assert.False(returned!.IsInUse);
        Assert.Null(Assert.IsType<KmEquipmentLiveStatusInternal>(returned).BorrowedUntilUtc);
    }

    [Fact]
    public async Task RevokedOrUnavailableAuthorityReturnsNoEquipment()
    {
        var factory = new Factory();
        foreach (var outcome in new[] { KmAuthorityLookupOutcome.Denied, KmAuthorityLookupOutcome.Unavailable })
        {
            var service = new KmEquipmentLiveStatusService(factory,
                new StubAuthority(subject, false, outcome: outcome));
            var result = await service.GetAsync(subject, "EQ-001", CancellationToken.None);
            Assert.Equal(outcome, result.Outcome);
            Assert.Null(result.Equipment);
        }
    }

    [Fact]
    public async Task HiddenEquipmentIsAbsentForExternalAuthority_ButVisibleToStaff()
    {
        var factory = new Factory();
        await using (var db = factory.CreateDbContext())
        {
            db.Apparatuses.Add(new Apparatus { Id = "HIDDEN", Name = "Hidden Meter",
                ModuleCode = "equipment", CustodianAccount = "keeper", IsVisibleToExternalUsers = false });
            db.Users.Add(new AppUser { Id = Guid.NewGuid(), Account = "keeper", DisplayName = "Keeper" });
            await db.SaveChangesAsync();
        }
        var external = new StubAuthority(subject, true, "RdApplicant");
        Assert.Null((await new KmEquipmentLiveStatusService(factory, external)
            .GetAsync(subject, "HIDDEN", CancellationToken.None)).Equipment);
        Assert.Empty((await new KmEquipmentSearchService(factory, external)
            .SearchAsync(subject, "Hidden", 1, 20, CancellationToken.None)).Page!.Items);
        var staff = new StubAuthority(subject, true, "CsitStaff");
        Assert.NotNull((await new KmEquipmentLiveStatusService(factory, staff)
            .GetAsync(subject, "HIDDEN", CancellationToken.None)).Equipment);
    }

    private static KmEquipmentLiveStatusController NewController(Factory factory,
        IKmAuthorityAccessLookup authority) => new(
        new KmEquipmentLiveStatusService(factory, authority),
        new KmEquipmentSearchService(factory, authority))
    {
        ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() }
    };

    private sealed class StubAuthority(Guid expected, bool active, string category = "CsitStaff",
        KmAuthorityLookupOutcome outcome = KmAuthorityLookupOutcome.Active) : IKmAuthorityAccessLookup
    {
        public Task<KmAuthorityLookup> GetAsync(Guid subject, CancellationToken cancellationToken) =>
            Task.FromResult(new KmAuthorityLookup(active && subject == expected
                ? KmAuthorityLookupOutcome.Active : outcome,
                new KmAuthorityAccessStatus(expected, true, category, "DEV", 1, 1)));
    }

    private sealed class Factory : IDbContextFactory<AppDbContext>
    {
        private readonly DbContextOptions<AppDbContext> options =
            new DbContextOptionsBuilder<AppDbContext>()
                .UseInMemoryDatabase(Guid.NewGuid().ToString("N")).Options;
        public AppDbContext CreateDbContext() => new(options);
    }
}

public sealed class KmEquipmentSearchTests
{
    private readonly Guid subject = Guid.NewGuid();

    [Theory]
    [InlineData("x", 1, 20)]
    [InlineData("spectrum", 101, 20)]
    [InlineData("spectrum", 1, 51)]
    public async Task SearchRejectsInvalidQueryOrUnboundedPage(string query, int page, int pageSize)
    {
        var factory = new Factory();
        var authority = new StubAuthority(subject, KmAuthorityLookupOutcome.Active);
        var controller = new KmEquipmentLiveStatusController(
            new KmEquipmentLiveStatusService(factory, authority),
            new KmEquipmentSearchService(factory, authority))
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() }
        };
        Assert.IsType<BadRequestObjectResult>(await controller.Search(subject, query, page,
            pageSize));
    }

    [Fact]
    public async Task SearchMatchesNameOrModel_ExcludesOtherModules_AndLimitsPages()
    {
        var factory = new Factory();
        await using (var db = factory.CreateDbContext())
        {
            db.Apparatuses.AddRange(
                new Apparatus { Id = "EQ-1", Name = "Spectrum Analyzer", Model = "S1", ModuleCode = "equipment" },
                new Apparatus { Id = "EQ-2", Name = "Signal Meter", Model = "Spectrum X", ModuleCode = "equipment" },
                new Apparatus { Id = "EQ-3", Name = "Spectrum Probe", Model = "P1", ModuleCode = "equipment" },
                new Apparatus { Id = "OTHER", Name = "Spectrum Internal", ModuleCode = "other" });
            await db.SaveChangesAsync();
        }

        var service = new KmEquipmentSearchService(factory, new StubAuthority(subject,
            KmAuthorityLookupOutcome.Active));
        var (outcome, first) = await service.SearchAsync(subject, "SPECTRUM", 1, 2,
            CancellationToken.None);
        Assert.Equal(KmAuthorityLookupOutcome.Active, outcome);
        Assert.NotNull(first);
        Assert.Equal(2, first.Items.Count);
        Assert.True(first.HasMore);
        Assert.All(first.Items, x => Assert.StartsWith("EQ-", x.EquipmentId));
        var fields = JsonSerializer.SerializeToElement(first.Items[0]).EnumerateObject()
            .Select(x => x.Name).ToHashSet(StringComparer.Ordinal);
        Assert.True(fields.SetEquals(new[]
        {
            "EquipmentId", "EquipmentName", "Model", "CheckedAtUtc"
        }));

        var (_, second) = await service.SearchAsync(subject, "spectrum", 2, 2,
            CancellationToken.None);
        Assert.Single(second!.Items);
        Assert.False(second.HasMore);
    }

    [Theory]
    [InlineData(KmAuthorityLookupOutcome.Denied)]
    [InlineData(KmAuthorityLookupOutcome.Unavailable)]
    public async Task NonActiveAuthorityReturnsNoResults(KmAuthorityLookupOutcome outcome)
    {
        var service = new KmEquipmentSearchService(new Factory(), new StubAuthority(subject, outcome));
        var (actual, page) = await service.SearchAsync(subject, "spectrum", 1, 20,
            CancellationToken.None);
        Assert.Equal(outcome, actual);
        Assert.Null(page);
    }

    private sealed class StubAuthority(Guid expected, KmAuthorityLookupOutcome outcome,
        string category = "CsitStaff")
        : IKmAuthorityAccessLookup
    {
        public Task<KmAuthorityLookup> GetAsync(Guid actual, CancellationToken cancellationToken) =>
            Task.FromResult(new KmAuthorityLookup(actual == expected ? outcome :
                KmAuthorityLookupOutcome.Denied,
                new KmAuthorityAccessStatus(expected, true, category, "DEV", 1, 1)));
    }

    private sealed class Factory : IDbContextFactory<AppDbContext>
    {
        private readonly DbContextOptions<AppDbContext> options =
            new DbContextOptionsBuilder<AppDbContext>()
                .UseInMemoryDatabase(Guid.NewGuid().ToString("N")).Options;
        public AppDbContext CreateDbContext() => new(options);
    }
}
