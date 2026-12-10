using Microsoft.Extensions.Configuration;
using Npgsql;

namespace SIT.DepartmentSystem.Web.Services;

/// <summary>Fail-closed contract for a future Production OIDC release.</summary>
public static class ProductionIdentityConfiguration
{
    public const string PublicOrigin = "https://csit-prod.duckdns.org/";
    public const string Issuer = "https://csit-identity-prod.duckdns.org/";
    private const string ProductionRoot = @"C:\ProgramData\CSIT-PROD";

    public static void Validate(IConfiguration configuration)
    {
        if (!string.Equals(configuration["Production:PublicOrigin"], PublicOrigin,
                StringComparison.Ordinal) ||
            !string.Equals(configuration["AllowedHosts"], "csit-prod.duckdns.org",
                StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(configuration["SharedIdentity:Authority"], Issuer,
                StringComparison.Ordinal) ||
            !string.Equals(configuration["SharedIdentity:ClientId"], "csit-prod",
                StringComparison.Ordinal) ||
            (configuration["SharedIdentity:ClientSecret"]?.Length ?? 0) < 32 ||
            !string.Equals(configuration["SharedIdentity:ProvisioningClientId"],
                "csit-provisioning-prod", StringComparison.Ordinal) ||
            (configuration["SharedIdentity:ProvisioningClientSecret"]?.Length ?? 0) < 32)
            throw new InvalidOperationException("Production OIDC origin, issuer, host or client is incomplete.");

        RequirePrivateDirectory(configuration["Production:DataProtectionKeysDirectory"]);
        RequirePrivateDirectory(configuration["SharedIdentity:SessionDirectory"]);
        var database = configuration.GetConnectionString("Postgres");
        if (string.IsNullOrWhiteSpace(database))
            throw new InvalidOperationException("Production database connection is missing.");
        var connection = new NpgsqlConnectionStringBuilder(database);
        if (connection.Database != "sit_department_system" ||
            string.IsNullOrWhiteSpace(connection.Username) ||
            string.IsNullOrWhiteSpace(connection.Password) ||
            connection.Username.Contains("dev", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Production requires the formal database and runtime account.");
        foreach (var key in new[] { "DocumentStorage:RootPath", "DocumentStaging:RootPath",
                     "RawData:NasRootPath" })
        {
            var path = configuration[key];
            if (string.IsNullOrWhiteSpace(path) ||
                path.Contains("DEV", StringComparison.OrdinalIgnoreCase) ||
                path.Contains("REPLACE", StringComparison.OrdinalIgnoreCase) ||
                !Path.IsPathFullyQualified(path) ||
                key == "DocumentStaging:RootPath" && !Path.GetFullPath(path).StartsWith(
                    ProductionRoot + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) ||
                key != "DocumentStaging:RootPath" && !path.StartsWith(@"\\", StringComparison.Ordinal))
                throw new InvalidOperationException("Production storage cannot use a DEV path.");
        }

        if (!string.Equals(configuration["KmIntegrationAuth:Audience"],
                "csit.integration.prod", StringComparison.Ordinal) ||
            !string.Equals(configuration["KmIntegrationAuth:ClientId"],
                "km-csit-integration-prod", StringComparison.Ordinal) ||
            configuration.GetValue<bool>("KmIntegrationAuth:AllowIsolatedClient") ||
            configuration.GetValue<bool>("KmIsolatedDev:Enabled") ||
            configuration.GetValue<bool>("DevSeed:Enabled"))
            throw new InvalidOperationException("Production cannot accept DEV integration identity or seed settings.");

        var dispatchApproved = configuration.GetValue<bool>("Production:KmDispatchApproved");
        if (!dispatchApproved && (configuration.GetValue<bool>("KmIntegration:Enabled") ||
            configuration.GetValue<bool>("KmIntegration:VendorEnabled") ||
            configuration.GetValue<bool>("KmIntegration:EquipmentEnabled") ||
            configuration.GetValue<bool>("KmDeletion:Enabled") ||
            configuration.GetValue<bool>("KmDeletion:VendorEnabled") ||
            configuration.GetValue<bool>("KmDeletion:EquipmentEnabled")))
            throw new InvalidOperationException("Production KM dispatch is not approved.");
        var kmBase = configuration["KmIntegration:BaseUrl"];
        if (!string.IsNullOrWhiteSpace(kmBase) &&
            !string.Equals(kmBase, "https://km-prod-da40.duckdns.org:3040/", StringComparison.Ordinal))
            throw new InvalidOperationException("Production KM destination must be the approved Production origin.");
        var serviceBase = configuration["KmIntegration:ServiceBaseUrl"];
        if (!string.IsNullOrWhiteSpace(serviceBase) &&
            !string.Equals(serviceBase, PublicOrigin, StringComparison.Ordinal))
            throw new InvalidOperationException("Production CSIT service origin is invalid.");
        if (dispatchApproved && (string.IsNullOrWhiteSpace(kmBase) ||
            !configuration.GetValue<bool>("KmIntegration:Enabled")))
            throw new InvalidOperationException("Approved KM dispatch requires a Production destination.");
        var m2mClient = configuration["KmIntegrationM2M:ClientId"];
        var m2mTokenEndpoint = configuration["KmIntegrationM2M:TokenEndpoint"];
        var m2mAudience = configuration["KmIntegrationM2M:Audience"];
        var m2mSecretFile = configuration["KmIntegrationM2M:ClientSecretFile"];
        if (new[] { m2mClient, m2mTokenEndpoint, m2mAudience, m2mSecretFile }
                .Any(value => !string.IsNullOrWhiteSpace(value)) &&
            (!string.Equals(m2mClient, "csit-km-ingestion-prod", StringComparison.Ordinal) ||
             !string.Equals(configuration["KmIntegrationM2M:TokenEndpoint"],
                 Issuer + "connect/token", StringComparison.Ordinal) ||
             !string.Equals(configuration["KmIntegrationM2M:Audience"],
                 "km.integration.prod", StringComparison.Ordinal) ||
             string.IsNullOrWhiteSpace(m2mSecretFile) ||
             !Path.IsPathFullyQualified(m2mSecretFile) ||
             !Path.GetFullPath(m2mSecretFile).StartsWith(
                 @"C:\ProgramData\CSIT-PROD\secrets\", StringComparison.OrdinalIgnoreCase)))
            throw new InvalidOperationException("Production KM M2M configuration is invalid.");
        if (dispatchApproved && (configuration["KmIntegrationM2M:Scope"] != "km.ingestion.submit" ||
            string.IsNullOrWhiteSpace(m2mSecretFile) || !File.Exists(m2mSecretFile)))
            throw new InvalidOperationException("Production KM dispatch requires approved M2M credentials.");
    }

    public static void ValidateStateDirectories(IConfiguration configuration)
    {
        foreach (var key in new[] { "Production:DataProtectionKeysDirectory",
                     "SharedIdentity:SessionDirectory" })
        {
            var path = configuration[key];
            RequirePrivateDirectory(path);
            if (!Directory.Exists(path))
                throw new InvalidOperationException("The private Production state directory is unavailable.");
        }
        foreach (var key in new[] { "DocumentStorage:RootPath", "DocumentStaging:RootPath",
                     "RawData:NasRootPath" })
            if (!Directory.Exists(configuration[key]))
                throw new InvalidOperationException("Production storage is unavailable.");
    }

    private static void RequirePrivateDirectory(string? path)
    {
        if (string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path))
            throw new InvalidOperationException("A private Production state directory is required.");
        var full = Path.GetFullPath(path);
        if (!full.StartsWith(ProductionRoot + Path.DirectorySeparatorChar,
                StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("The private Production state directory is outside CSIT-PROD.");
    }
}
