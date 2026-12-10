using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.AspNetCore.Authorization;
using System.Security.Claims;
using SIT.DepartmentSystem.Web.Services;
using SIT.DepartmentSystem.Web.Services.KmIntegration;

namespace ApprovalFramework.Tests;

public sealed class ProductionIdentityConfigurationTests
{
    [Fact]
    public void ApprovedPausedContract_AcceptsDistinctProductionOrigins()
        => ProductionIdentityConfiguration.Validate(Configuration());

    [Theory]
    [InlineData("SharedIdentity:Authority", "https://csit-identity-dev.duckdns.org:7443/")]
    [InlineData("KmIntegrationAuth:Audience", "csit.integration.dev")]
    [InlineData("KmIntegrationAuth:ClientId", "km-csit-integration-dev")]
    [InlineData("KmIntegration:BaseUrl", "https://km-dev-da40.duckdns.org:3030/")]
    [InlineData("KmIntegration:Enabled", "true")]
    [InlineData("KmDeletion:Enabled", "true")]
    [InlineData("KmIsolatedDev:Enabled", "true")]
    [InlineData("KmIntegrationM2M:TokenEndpoint", "https://csit-identity-dev.duckdns.org:7443/connect/token")]
    [InlineData("SharedIdentity:SessionDirectory", @"C:\ProgramData\CSIT-DEV\state")]
    public void UnsafeContract_FailsClosed(string key, string value)
        => Assert.Throws<InvalidOperationException>(() =>
            ProductionIdentityConfiguration.Validate(Configuration(key, value)));

    [Fact]
    public void MissingPrivateDirectories_FailAtStartup()
        => Assert.Throws<InvalidOperationException>(() =>
            ProductionIdentityConfiguration.ValidateStateDirectories(Configuration()));

    [Fact]
    public async Task ProductionServicePrincipal_RequiresProductionClientAndAudience()
    {
        var requirement = new KmServicePrincipalRequirement(
            KmIntegrationAuthorization.DocumentReadScope);
        var handler = new KmServicePrincipalHandler(Options.Create(new KmIntegrationAuthOptions
        {
            ClientId = "km-csit-integration-prod", Audience = "csit.integration.prod"
        }), new ProductionEnvironment());
        async Task<bool> Accepted(string client, string audience)
        {
            var principal = new ClaimsPrincipal(new ClaimsIdentity([
                new Claim("client_id", client), new Claim("sub", client),
                new Claim("aud", audience), new Claim("principal_type", "service"),
                new Claim("scope", KmIntegrationAuthorization.DocumentReadScope)
            ], KmIntegrationAuthorization.Scheme));
            var context = new AuthorizationHandlerContext([requirement], principal, null);
            await handler.HandleAsync(context);
            return context.HasSucceeded;
        }
        Assert.True(await Accepted("km-csit-integration-prod", "csit.integration.prod"));
        Assert.False(await Accepted("km-csit-integration-dev", "csit.integration.prod"));
        Assert.False(await Accepted("km-csit-integration-prod", "csit.integration.dev"));
    }

    [Fact]
    public async Task ControlledSingleDispatch_RejectsProductionBeforeClaiming()
    {
        var worker = new KmSyncWorker(null!, null!, Options.Create(new KmIntegrationOptions()),
            NullLogger<KmSyncWorker>.Instance, hostEnvironment: new ProductionEnvironment());
        var exception = await Assert.ThrowsAsync<KmSingleDispatchException>(() =>
            worker.ProcessSingleVerificationAttachmentAsync(Guid.NewGuid(), Guid.NewGuid()));
        Assert.Equal("Environment", exception.Stage);
    }

    private static IConfiguration Configuration(string? overrideKey = null, string? overrideValue = null)
    {
        var values = new Dictionary<string, string?>
        {
            ["Production:PublicOrigin"] = ProductionIdentityConfiguration.PublicOrigin,
            ["AllowedHosts"] = "csit-prod.duckdns.org",
            ["SharedIdentity:Authority"] = ProductionIdentityConfiguration.Issuer,
            ["SharedIdentity:ClientId"] = "csit-prod",
            ["SharedIdentity:ClientSecret"] = new string('x', 48),
            ["SharedIdentity:ProvisioningClientId"] = "csit-provisioning-prod",
            ["SharedIdentity:ProvisioningClientSecret"] = new string('y', 48),
            ["ConnectionStrings:Postgres"] = "Host=localhost;Database=sit_department_system;Username=csit_prod;Password=test-only",
            ["DocumentStorage:RootPath"] = @"\\TEST-NAS\CSIT\documents",
            ["DocumentStaging:RootPath"] = @"C:\ProgramData\CSIT-PROD\staging",
            ["RawData:NasRootPath"] = @"\\TEST-NAS\CSIT\raw",
            ["Production:DataProtectionKeysDirectory"] = @"C:\ProgramData\CSIT-PROD\keys-missing-test",
            ["SharedIdentity:SessionDirectory"] = @"C:\ProgramData\CSIT-PROD\sessions-missing-test",
            ["KmIntegrationAuth:Audience"] = "csit.integration.prod",
            ["KmIntegrationAuth:ClientId"] = "km-csit-integration-prod",
            ["KmIntegration:Enabled"] = "false",
            ["KmDeletion:Enabled"] = "false"
        };
        if (overrideKey is not null) values[overrideKey] = overrideValue;
        return new ConfigurationBuilder().AddInMemoryCollection(values).Build();
    }

    private sealed class ProductionEnvironment : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = "Production";
        public string ApplicationName { get; set; } = "CSIT";
        public string ContentRootPath { get; set; } = Path.GetTempPath();
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }
}
