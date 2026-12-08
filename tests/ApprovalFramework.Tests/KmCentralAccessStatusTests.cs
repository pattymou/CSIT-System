using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using System.Net;
using System.Text.Json;
using SIT.DepartmentSystem.Web.Data;
using SIT.DepartmentSystem.Web.Services.KmIntegration;

namespace ApprovalFramework.Tests;

public sealed class KmCentralAccessStatusTests
{
    [Fact]
    public async Task AuthorityHttpFailureAndStaleTimestampFailClosed()
    {
        var subject = Guid.NewGuid();
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["SharedIdentity:Authority"] = "https://identity.example.test/",
            ["SharedIdentity:ClientId"] = "csit-dev",
            ["SharedIdentity:ClientSecret"] = "test-only-secret"
        }).Build();
        var denied = new KmAuthorityAccessLookup(new HttpClient(new Handler(HttpStatusCode.Unauthorized)), config);
        Assert.Equal(KmAuthorityLookupOutcome.Unavailable,
            (await denied.GetAsync(subject, CancellationToken.None)).Outcome);

        var stale = new KmAuthorityAccessStatus(subject, true, "RdApplicant", "RD-A", 2, 3,
            "rd_a", "Active", "User", false, 1, DateTimeOffset.UtcNow.AddMinutes(-5));
        var staleLookup = new KmAuthorityAccessLookup(new HttpClient(new Handler(HttpStatusCode.OK,
            JsonSerializer.Serialize(stale))), config);
        Assert.Equal(KmAuthorityLookupOutcome.Unavailable,
            (await staleLookup.GetAsync(subject, CancellationToken.None)).Outcome);
    }

    [Fact]
    public async Task KmOnlyRdIdentityCanBeVerifiedWithoutCsitBusinessAccess()
    {
        var subject = Guid.NewGuid();
        var status = new KmAuthorityAccessStatus(subject, true, "RdApplicant", "RD-B", 8, 4,
            "synth_user_rdb_eng", "Active", "User", false, 3, DateTimeOffset.UtcNow);
        var service = new KmIdentityAccessService(new Factory(),
            new LegacyLookup(SharedIdentityLookupOutcome.InactiveOrNotFound),
            kmAuthority: new CentralLookup(status));

        var actual = await service.GetAccessStatusAsync(subject);
        Assert.NotNull(actual);
        Assert.True(actual.IsActive);
        Assert.Equal("RD-B", actual.Department);
        Assert.Equal("RdApplicant", actual.AccessScope);
        Assert.False(actual.CsitAccessActive);
        Assert.False(actual.IsAdmin);
        Assert.False(actual.IsTeamLeader);
        Assert.Equal(4, actual.AuthorizationVersion);
        Assert.Equal(4, actual.KmAuthorizationVersion);
    }

    [Fact]
    public async Task ExplicitKmRevocationCannotFallBackToActiveCsitIdentity()
    {
        var subject = Guid.NewGuid();
        var status = new KmAuthorityAccessStatus(subject, false, "CsitStaff", "DA40", 9, 5,
            "csit_staff", "Disabled", null, true, 3, DateTimeOffset.UtcNow);
        var service = new KmIdentityAccessService(new Factory(),
            new LegacyLookup(SharedIdentityLookupOutcome.Active),
            kmAuthority: new CentralLookup(status));

        var actual = await service.GetAccessStatusAsync(subject);
        Assert.NotNull(actual);
        Assert.False(actual.IsActive);
        Assert.Equal("Disabled", actual.KmAccessStatus);
    }

    private sealed class CentralLookup(KmAuthorityAccessStatus status) : IKmAuthorityAccessLookup
    {
        public Task<KmAuthorityLookup> GetAsync(Guid subject, CancellationToken cancellationToken) =>
            Task.FromResult(new KmAuthorityLookup(status.IsActive
                ? KmAuthorityLookupOutcome.Active : KmAuthorityLookupOutcome.Denied, status));
    }

    private sealed class LegacyLookup(SharedIdentityLookupOutcome outcome) : ISharedIdentityAccessLookup
    {
        public Task<SharedIdentitySubjectSnapshot> GetSubjectAsync(Guid subject,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(new SharedIdentitySubjectSnapshot(outcome, "csit_staff", "DA40",
                "CsitStaff", outcome == SharedIdentityLookupOutcome.Active, 9, 3));
    }

    private sealed class Factory : IDbContextFactory<AppDbContext>
    {
        private readonly DbContextOptions<AppDbContext> options =
            new DbContextOptionsBuilder<AppDbContext>()
                .UseInMemoryDatabase(Guid.NewGuid().ToString("N")).Options;
        public AppDbContext CreateDbContext() => new(options);
    }

    private sealed class Handler(HttpStatusCode status, string? body = null) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,
            CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(status)
            {
                Content = new StringContent(body ?? "{}", System.Text.Encoding.UTF8, "application/json")
            });
    }
}
