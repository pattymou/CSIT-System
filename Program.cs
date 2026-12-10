using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;
using SIT.DepartmentSystem.Web.Components;
using SIT.DepartmentSystem.Web.Data;
using SIT.DepartmentSystem.Web.Services;
using SIT.DepartmentSystem.Web.Services.Implementations;
using SIT.DepartmentSystem.Web.Services.Interfaces;
using SIT.DepartmentSystem.Web.Services.Approval;
using SIT.DepartmentSystem.Web.Models.Config;
using Microsoft.AspNetCore.Authentication;
using SIT.DepartmentSystem.Web.Services.KmIntegration;
using OpenIddict.Validation.AspNetCore;
using SIT.DepartmentSystem.Web.Services.ValidationRequests;
using System.Net;
using System.Security.Cryptography.X509Certificates;
using SIT.DepartmentSystem.Web.Services.LoadTesting;

var builder = WebApplication.CreateBuilder(args);
if (builder.Environment.IsProduction())
{
    var privateConfiguration = Environment.GetEnvironmentVariable("CSIT_PROD_CONFIG_FILE");
    if (!string.Equals(privateConfiguration,
            @"C:\ProgramData\CSIT-PROD\config\production.json", StringComparison.OrdinalIgnoreCase) ||
        !File.Exists(privateConfiguration))
        throw new InvalidOperationException("The private CSIT Production configuration is unavailable.");
    builder.Configuration.AddJsonFile(privateConfiguration, optional: false, reloadOnChange: false);
}
var verifyKmM2MToken = args.Contains("--verify-km-m2m-token", StringComparer.Ordinal);
var dispatchKmOutboxEvent = args.Contains("--dispatch-km-outbox-event", StringComparer.Ordinal);
var requeueKmOutboxEvent = args.Contains("--requeue-km-outbox-event", StringComparer.Ordinal);
var recoverEquipmentFileDeletion = args.Contains(
    "--recover-equipment-file-deletion", StringComparer.Ordinal);
var requestedOutboxId = Guid.Empty;
var requestedEventId = Guid.Empty;
var requestedEquipmentDeletionJobId = Guid.Empty;
if ((dispatchKmOutboxEvent || requeueKmOutboxEvent) &&
    (args.Length != 3 || !Guid.TryParse(args[1], out requestedOutboxId) ||
     !Guid.TryParse(args[2], out requestedEventId)))
    throw new InvalidOperationException("The DEV KM outbox command requires exactly an OutboxId and EventId.");
if (recoverEquipmentFileDeletion &&
    (args.Length != 2 || !Guid.TryParse(args[1], out requestedEquipmentDeletionJobId)))
    throw new InvalidOperationException(
        "The DEV equipment deletion recovery command requires exactly one Job ID.");
if (verifyKmM2MToken)
    builder.Logging.ClearProviders();
var loadTestMode = builder.Environment.IsEnvironment("LoadTest");
if (loadTestMode) LoadTestSafety.ValidateBeforeServices(builder);
var devRuntimeSecretsFile = Environment.GetEnvironmentVariable("CSIT_DEV_RUNTIME_SECRETS_FILE");
if (!string.IsNullOrWhiteSpace(devRuntimeSecretsFile))
{
    if (!builder.Environment.IsDevelopment())
        throw new InvalidOperationException("The DEV runtime secret source requires Development.");
    var secretsRoot = Path.GetFullPath(Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "CSIT-DEV", "secrets")) +
        Path.DirectorySeparatorChar;
    var secretsPath = Path.GetFullPath(devRuntimeSecretsFile);
    if (!secretsPath.StartsWith(secretsRoot, StringComparison.OrdinalIgnoreCase))
        throw new InvalidOperationException("The DEV runtime secret source is outside its restricted directory.");
    builder.Configuration.AddJsonFile(secretsPath, optional: false, reloadOnChange: false);
}
if (builder.Environment.IsDevelopment())
{
    var serviceIngressThumbprint = Environment.GetEnvironmentVariable(
        DevKmServiceIngress.CertificateThumbprintVariable);
    if (!string.IsNullOrWhiteSpace(serviceIngressThumbprint))
    {
        var serviceIngressCertificate = DevKmServiceIngress.LoadCertificate(serviceIngressThumbprint);
        X509Certificate2? localCertificate = null;
        var localThumbprint = Environment.GetEnvironmentVariable("CSIT_DEV_LOCAL_CERT_THUMBPRINT");
        if (!string.IsNullOrWhiteSpace(localThumbprint))
        {
            using var certificateStore = new X509Store(StoreName.My, StoreLocation.LocalMachine);
            certificateStore.Open(OpenFlags.ReadOnly);
            localCertificate = certificateStore.Certificates
                .Find(X509FindType.FindByThumbprint, localThumbprint, validOnly: false)
                .OfType<X509Certificate2>()
                .SingleOrDefault();
            if (localCertificate is null || !localCertificate.HasPrivateKey ||
                DateTimeOffset.UtcNow < localCertificate.NotBefore ||
                DateTimeOffset.UtcNow >= localCertificate.NotAfter ||
                !string.Equals(localCertificate.Subject, "CN=localhost", StringComparison.OrdinalIgnoreCase) ||
                !localCertificate.MatchesHostname("localhost", allowWildcards: false, allowCommonName: true))
                throw new InvalidOperationException("CSIT DEV localhost TLS certificate is unavailable or invalid.");
        }
        builder.WebHost.ConfigureKestrel(options =>
        {
            options.ListenLocalhost(7296, listen =>
            {
                if (localCertificate is null) listen.UseHttps();
                else listen.UseHttps(localCertificate);
            });
            options.ListenAnyIP(DevKmServiceIngress.Port,
                listen => listen.UseHttps(serviceIngressCertificate));
        });
    }
}
builder.Logging.AddFilter("Microsoft.AspNetCore.Authentication.OpenIdConnect", LogLevel.None);
builder.Logging.AddFilter("Microsoft.AspNetCore.Hosting.Diagnostics", LogLevel.Warning);
builder.Logging.AddFilter("Microsoft.EntityFrameworkCore.Database.Command", LogLevel.Warning);
builder.Logging.AddFilter("System.Net.Http.HttpClient.SharedIdentitySessionValidator", LogLevel.None);
if (builder.Environment.IsDevelopment() || builder.Environment.IsProduction() &&
    string.Equals(builder.Configuration["AuthenticationMode"], "Oidc", StringComparison.Ordinal))
{
    builder.Services.Configure<ForwardedHeadersOptions>(options =>
    {
        options.ForwardedHeaders = ForwardedHeaders.XForwardedHost | ForwardedHeaders.XForwardedProto;
        options.ForwardLimit = 1;
        options.KnownIPNetworks.Clear();
        options.KnownProxies.Clear();
        options.KnownProxies.Add(IPAddress.Loopback);
        options.KnownProxies.Add(IPAddress.IPv6Loopback);
        options.AllowedHosts.Add(builder.Environment.IsProduction()
            ? "csit-prod.duckdns.org" : DevKmServiceIngress.Hostname);
    });
}

builder.Services.AddRazorComponents()
    .AddInteractiveServerComponents();

builder.Services.AddControllers();

/* Swagger */
builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen();

builder.Services.AddCascadingAuthenticationState();
builder.Services.AddHttpContextAccessor();

var authenticationMode = builder.Configuration["AuthenticationMode"] ?? "Legacy";
if (authenticationMode is not ("Legacy" or "Oidc"))
    throw new InvalidOperationException("AuthenticationMode must be Legacy or Oidc.");
var useSharedIdentity = authenticationMode == "Oidc";
if (builder.Environment.IsProduction() && !useSharedIdentity)
    throw new InvalidOperationException("The candidate CSIT Production release requires OIDC.");
if (useSharedIdentity && !builder.Environment.IsDevelopment() && !builder.Environment.IsProduction())
    throw new InvalidOperationException("Shared Identity OIDC requires Development or Production.");
if (useSharedIdentity && builder.Environment.IsProduction())
{
    builder.WebHost.UseUrls("http://127.0.0.1:5010");
    ProductionIdentityConfiguration.Validate(builder.Configuration);
    ProductionIdentityConfiguration.ValidateStateDirectories(builder.Configuration);
    builder.Services.AddDataProtection()
        .SetApplicationName("CSIT.Production.Oidc")
        .PersistKeysToFileSystem(new DirectoryInfo(
            builder.Configuration["Production:DataProtectionKeysDirectory"]!))
        .ProtectKeysWithDpapi(protectToLocalMachine: true);
}

var authentication = builder.Services
    .AddAuthentication(loadTestMode
        ? LoadTestAuthenticationDefaults.Scheme
        : CookieAuthenticationDefaults.AuthenticationScheme)
    .AddCookie(options =>
    {
        options.LoginPath = "/signin";
        options.LogoutPath = "/auth/logout";
        options.AccessDeniedPath = useSharedIdentity ? "/access-denied" : "/signin";
        options.Cookie.Name = useSharedIdentity
            ? builder.Environment.IsProduction() ? "CSIT.Prod.Oidc" : "CSIT.Dev.Oidc"
            : "CSIT.Legacy";
        options.Cookie.HttpOnly = true;
        options.Cookie.SecurePolicy = CookieSecurePolicy.Always;
        options.Cookie.SameSite = SameSiteMode.Lax;
        options.ExpireTimeSpan = TimeSpan.FromHours(8);
        options.SlidingExpiration = false;
        if (useSharedIdentity) options.EventsType = typeof(SharedIdentityCookieEvents);
    });
if (loadTestMode)
    authentication.AddScheme<AuthenticationSchemeOptions, LoadTestAuthenticationHandler>(
        LoadTestAuthenticationDefaults.Scheme, _ => { });
if (useSharedIdentity)
{
    var serviceAuthority = builder.Configuration["SharedIdentity:Authority"];
    if (!Uri.TryCreate(serviceAuthority, UriKind.Absolute, out var serviceIssuer) ||
        serviceIssuer.Scheme != Uri.UriSchemeHttps)
        throw new InvalidOperationException("Shared Identity service authority is incomplete.");
    builder.Services.AddOpenIddict().AddValidation(options =>
    {
        options.SetIssuer(serviceIssuer);
        options.AddAudiences(builder.Configuration["KmIntegrationAuth:Audience"] ??
            KmIntegrationAuthorization.Audience);
        options.UseSystemNetHttp();
        options.UseAspNetCore();
    });
    authentication.AddPolicyScheme(KmIntegrationAuthorization.Scheme, null, options =>
        options.ForwardDefault = OpenIddictValidationAspNetCoreDefaults.AuthenticationScheme);
}
else
    authentication.AddScheme<AuthenticationSchemeOptions, DisabledKmIntegrationAuthenticationHandler>(
        KmIntegrationAuthorization.Scheme, _ => { });
if (useSharedIdentity)
{
    var authority = builder.Configuration["SharedIdentity:Authority"];
    var clientId = builder.Configuration["SharedIdentity:ClientId"];
    var clientSecret = builder.Configuration["SharedIdentity:ClientSecret"];
    if (string.IsNullOrWhiteSpace(authority) || !Uri.TryCreate(authority, UriKind.Absolute, out var authorityUri) ||
        authorityUri.Scheme != Uri.UriSchemeHttps || string.IsNullOrWhiteSpace(clientId) ||
        string.IsNullOrWhiteSpace(clientSecret))
        throw new InvalidOperationException("Shared Identity configuration is incomplete.");
    builder.Services.AddScoped<SharedIdentityClaimsAdapter>();
    builder.Services.AddScoped<SharedIdentityCookieEvents>();
    builder.Services.AddSingleton<CsitOidcSessionStore>();
    builder.Services.AddHttpClient<SharedIdentitySessionValidator>(http => http.Timeout = TimeSpan.FromSeconds(5));
    authentication.AddOpenIdConnect("oidc", options =>
    {
        SharedIdentityOidcConfiguration.Apply(options, authority, clientId, clientSecret);
    });
}

builder.Services.AddAuthorization(options =>
{
    options.AddPolicy(KmIntegrationAuthorization.Policy, policy =>
        policy.AddAuthenticationSchemes(KmIntegrationAuthorization.Scheme)
            .RequireAuthenticatedUser());
    options.AddPolicy(KmIntegrationAuthorization.DocumentReadPolicy, policy =>
        policy.AddAuthenticationSchemes(KmIntegrationAuthorization.Scheme)
            .RequireAuthenticatedUser().AddRequirements(
                new KmServicePrincipalRequirement(KmIntegrationAuthorization.DocumentReadScope)));
    options.AddPolicy(KmIntegrationAuthorization.StatusWritePolicy, policy =>
        policy.AddAuthenticationSchemes(KmIntegrationAuthorization.Scheme)
            .RequireAuthenticatedUser().AddRequirements(
                new KmServicePrincipalRequirement(KmIntegrationAuthorization.StatusWriteScope)));
    options.AddPolicy(KmIntegrationAuthorization.AnalysisStatusWritePolicy, policy =>
        policy.AddAuthenticationSchemes(KmIntegrationAuthorization.Scheme)
            .RequireAuthenticatedUser().AddRequirements(
                new KmServicePrincipalRequirement(KmIntegrationAuthorization.AnalysisStatusWriteScope)));
    options.AddPolicy(KmIntegrationAuthorization.DeletionStatusWritePolicy, policy =>
        policy.AddAuthenticationSchemes(KmIntegrationAuthorization.Scheme)
            .RequireAuthenticatedUser().AddRequirements(
                new KmServicePrincipalRequirement(
                    KmIntegrationAuthorization.DeletionStatusWriteScope)));
    options.AddPolicy(SystemAuthorization.Policies.RdApplicant, policy =>
        policy.RequireAuthenticatedUser()
            .RequireClaim(SystemAuthorization.AccessScopeClaim, SystemAuthorization.AccessScopes.RdApplicant));
    options.AddPolicy(SystemAuthorization.Policies.CsitStaff, policy =>
        policy.RequireAuthenticatedUser()
            .RequireClaim(SystemAuthorization.AccessScopeClaim, SystemAuthorization.AccessScopes.CsitStaff));
    options.AddPolicy(SystemAuthorization.Policies.ReservationUser, policy =>
        policy.RequireAuthenticatedUser().RequireAssertion(context =>
            context.User.HasClaim(SystemAuthorization.AccessScopeClaim, SystemAuthorization.AccessScopes.RdApplicant)
            || context.User.HasClaim(SystemAuthorization.AccessScopeClaim, SystemAuthorization.AccessScopes.CsitStaff)));
    options.AddPolicy(SystemAuthorization.Policies.Administration, policy =>
        policy.RequireAuthenticatedUser()
            .AddRequirements(new AdministrationAccessRequirement()));
    options.AddPolicy(SystemAuthorization.Policies.AdminOnly, policy =>
        policy.RequireAuthenticatedUser().RequireRole("Admin"));
    options.AddPolicy(SystemAuthorization.Policies.KmQueueRead, policy =>
        policy.RequireAuthenticatedUser().AddRequirements(new KmQueueReadRequirement()));
    options.AddPolicy(SystemAuthorization.Policies.BusinessWrite, policy =>
        policy.RequireAuthenticatedUser()
            .AddRequirements(new BusinessWriteRequirement()));
});
builder.Services.Configure<KmIntegrationOptions>(builder.Configuration.GetSection(KmIntegrationOptions.SectionName));
builder.Services.Configure<KmDeletionOptions>(builder.Configuration.GetSection(KmDeletionOptions.SectionName));
builder.Services.Configure<KmIntegrationAuthOptions>(builder.Configuration.GetSection(KmIntegrationAuthOptions.SectionName));
builder.Services.Configure<KmIntegrationM2MOptions>(builder.Configuration.GetSection(KmIntegrationM2MOptions.SectionName));
builder.Services.Configure<KmIsolatedDevOptions>(builder.Configuration.GetSection(KmIsolatedDevOptions.SectionName));
builder.Services.Configure<EquipmentAggregateAnalysisOptions>(builder.Configuration.GetSection(EquipmentAggregateAnalysisOptions.SectionName));
builder.Services.PostConfigure<KmIntegrationM2MOptions>(options =>
    options.Authority = builder.Configuration["SharedIdentity:Authority"]);
builder.Services.PostConfigure<KmIsolatedDevOptions>(options =>
    options.Authority = builder.Configuration["SharedIdentity:Authority"]);
builder.Services.AddSingleton<IAuthorizationHandler, KmServicePrincipalHandler>();
var m2mConfiguration = builder.Configuration.GetSection(KmIntegrationM2MOptions.SectionName)
    .Get<KmIntegrationM2MOptions>();
if (m2mConfiguration is not null)
    m2mConfiguration.Authority = builder.Configuration["SharedIdentity:Authority"];
var isolatedDevConfiguration = builder.Configuration.GetSection(KmIsolatedDevOptions.SectionName)
    .Get<KmIsolatedDevOptions>();
if (isolatedDevConfiguration is not null)
    isolatedDevConfiguration.Authority = builder.Configuration["SharedIdentity:Authority"];
builder.Services.AddSingleton(TimeProvider.System);
if (useSharedIdentity && (m2mConfiguration?.IsConfigured == true ||
    isolatedDevConfiguration is { Enabled: true, IsM2MConfigured: true }))
{
    builder.Services.AddHttpClient(ClientCredentialsKmIntegrationAccessTokenProvider.HttpClientName,
            http => http.Timeout = TimeSpan.FromSeconds(15))
        .RedactLoggedHeaders(_ => true);
}
if (useSharedIdentity && m2mConfiguration?.IsConfigured == true)
{
    builder.Services.AddSingleton<IKmIntegrationAccessTokenProvider,
        ClientCredentialsKmIntegrationAccessTokenProvider>();
}
else
    builder.Services.AddSingleton<IKmIntegrationAccessTokenProvider,
        UnavailableKmIntegrationAccessTokenProvider>();
if (useSharedIdentity && isolatedDevConfiguration is { Enabled: true, IsM2MConfigured: true })
{
    builder.Services.AddSingleton<IKmIsolatedDevAccessTokenProvider,
        ClientCredentialsKmIsolatedDevAccessTokenProvider>();
    builder.Services.AddSingleton<IKmIsolatedDevDeletionAccessTokenProvider,
        ClientCredentialsKmIsolatedDevDeletionAccessTokenProvider>();
}
else
{
    builder.Services.AddSingleton<IKmIsolatedDevAccessTokenProvider,
        UnavailableKmIsolatedDevAccessTokenProvider>();
    builder.Services.AddSingleton<IKmIsolatedDevDeletionAccessTokenProvider,
        UnavailableKmIsolatedDevAccessTokenProvider>();
}
if (useSharedIdentity)
{
    builder.Services.AddHttpClient(KmIsolatedDevHttpClient.ClientName, http =>
        {
            http.DefaultRequestVersion = HttpVersion.Version20;
            http.DefaultVersionPolicy = HttpVersionPolicy.RequestVersionOrLower;
        })
        .ConfigurePrimaryHttpMessageHandler(provider =>
            KmIsolatedDevHttpClient.CreateHandler(
                provider.GetRequiredService<Microsoft.Extensions.Options.IOptions<KmIsolatedDevOptions>>().Value));
}
builder.Services.AddSingleton<KmIsolatedDevDispatchRouter>();
builder.Services.AddSingleton<KmIsolatedDevResourceGuard>();
builder.Services.AddHttpClient<IKmIntegrationClient, KmIntegrationClient>();
builder.Services.AddSingleton<IKmDeletionAccessTokenProvider, KmDeletionAccessTokenProvider>();
builder.Services.AddHttpClient<IKmDeletionClient, KmDeletionClient>();
builder.Services.AddHttpClient<IKmDocumentDeletionV2Client, KmDocumentDeletionV2Client>();
builder.Services.AddScoped<KmDeletionCallbackService>();
builder.Services.AddScoped<KmDocumentDeletionV2CallbackService>();
builder.Services.AddScoped<EquipmentFileDeletionService>();
builder.Services.AddScoped<VendorFileDeletionService>();
builder.Services.AddScoped<EquipmentDeletionService>();
builder.Services.AddScoped<DocumentLibraryDeletionAuthorizationService>();
builder.Services.AddScoped<DocumentLibraryFileDeletionService>();
builder.Services.AddScoped<KmDeletionDispatchService>();
builder.Services.AddScoped<EquipmentFileDeletionManualRecoveryService>();
builder.Services.AddHostedService<KmDeletionBackgroundService>();
builder.Services.AddScoped<VerificationCaseDeletionPreparationService>();
builder.Services.AddScoped<VerificationCaseDeletionConfirmationService>();
builder.Services.AddScoped<VerificationCaseLocalCleanupService>();
builder.Services.AddScoped<KmSyncWorker>();
builder.Services.AddScoped<KmManualRetryService>();
builder.Services.AddScoped<KmManualReanalysisService>();
builder.Services.AddScoped<KmSyncDiagnostics>();
builder.Services.AddScoped<KmQueueQueryService>();
builder.Services.AddScoped<KmAnalysisCallbackService>();
builder.Services.AddScoped<KmAnalysisQueryService>();
builder.Services.AddScoped<EquipmentAggregateAnalysisService>();
builder.Services.AddScoped<KmMetadataChangeQueueService>();
builder.Services.AddScoped<KmMetadataChangeCallbackService>();
builder.Services.AddScoped<KmMetadataChangeWorker>();
builder.Services.AddScoped<KmDocumentAccessPolicyService>();
builder.Services.AddHttpClient<ISharedIdentityAccessLookup, SharedIdentityAccessLookup>(http =>
    http.Timeout = TimeSpan.FromSeconds(5));
builder.Services.AddScoped<KmIdentityAccessService>();
builder.Services.AddHttpClient<IKmAuthorityAccessLookup, KmAuthorityAccessLookup>(http =>
    http.Timeout = TimeSpan.FromSeconds(5));
builder.Services.AddScoped<KmEquipmentLiveStatusService>();
builder.Services.AddScoped<KmEquipmentSearchService>();
builder.Services.AddHostedService<KmSyncBackgroundService>();
builder.Services.AddHostedService<KmMetadataChangeBackgroundService>();
builder.Services.AddScoped<DocumentLibraryArchiveWorker>();
builder.Services.AddHostedService<DocumentLibraryArchiveBackgroundService>();

builder.Services.AddDbContextFactory<AppDbContext>(options =>
    options.UseNpgsql(builder.Configuration.GetConnectionString("Postgres")));

builder.Services.AddScoped<IModuleService, ModuleService>();
builder.Services.AddScoped<IModuleRecordService, ModuleRecordService>();
builder.Services.AddScoped<IModuleRecordCreationService, ModuleRecordCreationService>();
builder.Services.AddScoped<IVerificationApplicationService, VerificationApplicationService>();
builder.Services.AddScoped<VerificationWorkItemProvisioner>();
builder.Services.AddScoped<IVerificationWorkManagementService, VerificationWorkManagementService>();
builder.Services.AddScoped<IVerificationApplicationFileService, VerificationApplicationFileService>();
builder.Services.AddScoped<IReservationService, ReservationService>();
builder.Services.AddScoped<IReservationPolicyService, ReservationPolicyService>();
builder.Services.AddScoped<IApparatusAvailabilityService, ApparatusAvailabilityService>();
builder.Services.AddScoped<IApparatusResourceCapabilityService, ApparatusResourceCapabilityService>();
builder.Services.AddScoped<IResourceSchedulerService, ResourceSchedulerService>();
builder.Services.AddScoped<ReservationApiClient>();
builder.Services.AddScoped<BrowserApiClient>();
builder.Services.AddScoped<ITestCatalogService, TestCatalogService>();
builder.Services.AddScoped<IEnvironmentGroupDeviceService, EnvironmentGroupDeviceService>();
builder.Services.AddScoped<IEnvironmentReadinessService, EnvironmentReadinessService>();
builder.Services.AddScoped<IEnvironmentAvailabilityService, EnvironmentAvailabilityService>();
builder.Services.AddScoped<IPlannedTestItemService, PlannedTestItemService>();
builder.Services.AddScoped<IModuleCaseService, ModuleCaseService>();
builder.Services.AddScoped<IModuleTaskService, ModuleTaskService>();
builder.Services.AddScoped<AssignableEngineerDirectory>();
builder.Services.AddScoped<IAssignableEngineerDirectory>(provider => provider.GetRequiredService<AssignableEngineerDirectory>());
builder.Services.AddScoped<LabOwnerDirectory>();
builder.Services.AddScoped<IMenuManagementService, MenuManagementService>();
builder.Services.AddScoped<IValidationRequestConfigurationService, ValidationRequestConfigurationService>();
builder.Services.AddScoped<IValidationRequestApplicationOptionSource, ValidationRequestApplicationOptionSource>();
builder.Services.AddScoped<IApprovalCommitHandlerRegistry, ApprovalCommitHandlerRegistry>();
builder.Services.AddScoped<IApprovalStagingRootResolver, ApprovalStagingRootResolver>();
builder.Services.AddScoped<IApprovalStagingStorage, ApprovalStagingStorage>();
builder.Services.AddScoped<ApprovalEnableGuard>();
builder.Services.AddScoped<ApprovalSourceResolver>();
builder.Services.AddScoped<ApprovalMenuResolver>();
builder.Services.AddScoped<ApprovalPolicyResolver>();
builder.Services.AddScoped<ApprovalReviewerScopeResolver>();
builder.Services.AddScoped<ApprovalSubmissionService>();
builder.Services.AddScoped<MySubmissionWorkspaceService>();
builder.Services.AddScoped<MySubmissionQueryService>();
builder.Services.AddScoped<ApprovalContextUploads>();
builder.Services.AddScoped<VendorApprovalSourceResolver>();
builder.Services.AddScoped<VendorApprovalUploadService>();
builder.Services.AddScoped<IThreeLevelFormalUploadService>(provider =>
    provider.GetRequiredService<ICaseFileService>());
builder.Services.AddScoped<ThreeLevelApprovalUploadService>();
builder.Services.AddScoped<AssetApprovalUploadService>();
builder.Services.AddScoped<DocumentLibraryApprovalUploadService>();
builder.Services.AddScoped<IApprovalCommitHandler>(provider =>
    new ThreeLevelUploadApprovalCommitHandler("certification",
        provider.GetRequiredService<ApprovalSourceResolver>(),
        provider.GetRequiredService<IApprovalStagingStorage>(),
        provider.GetRequiredService<IThreeLevelFormalUploadService>(),
        provider.GetRequiredService<IDbContextFactory<AppDbContext>>(),
        provider.GetRequiredService<AppDbContext>()));
builder.Services.AddScoped<IApprovalCommitHandler>(provider =>
    new ThreeLevelUploadApprovalCommitHandler("verification",
        provider.GetRequiredService<ApprovalSourceResolver>(),
        provider.GetRequiredService<IApprovalStagingStorage>(),
        provider.GetRequiredService<IThreeLevelFormalUploadService>(),
        provider.GetRequiredService<IDbContextFactory<AppDbContext>>(),
        provider.GetRequiredService<AppDbContext>()));
foreach (var assetModuleCode in new[] { "equipment", "goods" })
{
    var code = assetModuleCode;
    builder.Services.AddScoped<IApprovalCommitHandler>(provider =>
        new AssetUploadApprovalCommitHandler(code,
            provider.GetRequiredService<ApprovalSourceResolver>(),
            provider.GetRequiredService<IApprovalStagingStorage>(),
            provider.GetRequiredService<IAssetFormalUploadService>(),
            provider.GetRequiredService<IDbContextFactory<AppDbContext>>()));
}
builder.Services.AddScoped<IApprovalCommitHandler, VendorUploadApprovalCommitHandler>();
builder.Services.AddScoped<IApprovalCommitHandler, DocumentLibraryUploadApprovalCommitHandler>();
builder.Services.AddScoped<ApprovalCommitWorker>();
builder.Services.AddHostedService<ApprovalCommitBackgroundService>();
builder.Services.AddScoped<IAuthorizationHandler, AdministrationAccessHandler>();
builder.Services.AddScoped<IAuthorizationHandler, KmQueueReadHandler>();
builder.Services.AddSingleton<IAuthorizationHandler, BusinessWriteHandler>();
builder.Services.AddScoped<IBusinessWriteAuthorizationGuard, BusinessWriteAuthorizationGuard>();
builder.Services.AddScoped<ProvisioningActorResolver>();
builder.Services.AddScoped<InternalAccountCreationService>();
builder.Services.AddScoped<SharedIdentityProvisioningClient>();
builder.Services.AddHttpClient(nameof(SharedIdentityProvisioningClient), (services, http) =>
{
    var configuration = services.GetRequiredService<IConfiguration>();
    var authority = configuration["SharedIdentity:Authority"];
    if (!Uri.TryCreate(authority, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps)
        throw new InvalidOperationException("Shared Identity provisioning authority must be HTTPS.");
    http.BaseAddress = uri;
    http.Timeout = TimeSpan.FromSeconds(15);
});
builder.Services.AddScoped<AdAuthenticationService>();

builder.Services.Configure<UploadSettings>(
    builder.Configuration.GetSection("UploadSettings"));

builder.Services.Configure<ApparatusSettings>(
    builder.Configuration.GetSection("Apparatus"));

builder.Services.AddScoped<ManagedAssetFileStorage>();
builder.Services.AddScoped<IApparatusService, ApparatusService>();
builder.Services.AddScoped<VendorService>();
builder.Services.AddScoped<IVendorService>(provider => provider.GetRequiredService<VendorService>());
builder.Services.AddScoped<IVendorFormalUploadService>(provider => provider.GetRequiredService<VendorService>());
builder.Services.AddScoped<IAssetFormalUploadService>(provider =>
    provider.GetRequiredService<IApparatusService>());
builder.Services.AddScoped<ICaseFileService, CaseFileService>();
builder.Services.AddScoped<IVerificationCaseDeletionPreviewService, VerificationCaseDeletionPreviewService>();

builder.Services.Configure<RawDataSettings>(
    builder.Configuration.GetSection("RawData"));
builder.Services.Configure<ApprovalStagingCleanupOptions>(
    builder.Configuration.GetSection("ApprovalStagingCleanup"));

builder.Services.AddScoped<IRawDataExportService, RawDataExportService>();
builder.Services.AddScoped<ISystemOptionService, SystemOptionService>();
builder.Services.Configure<DocumentStorageOptions>(
    builder.Configuration.GetSection(DocumentStorageOptions.SectionName));
builder.Services.Configure<DocumentStagingOptions>(
    builder.Configuration.GetSection(DocumentStagingOptions.SectionName));
builder.Services.Configure<VerificationDraftCleanupOptions>(
    builder.Configuration.GetSection(VerificationDraftCleanupOptions.SectionName));
builder.Services.AddSingleton<IVerificationDraftFileSystem, VerificationDraftFileSystem>();
builder.Services.AddSingleton<VerificationDraftCleanupJournal>();
builder.Services.AddScoped<VerificationDraftCleanupWorker>();
builder.Services.AddHostedService<VerificationDraftCleanupBackgroundService>();
builder.Services.AddSingleton<VerificationAttachmentArchiveJournal>();
builder.Services.AddSingleton<VerificationAttachmentArchiveProcessor>();
builder.Services.AddHostedService<VerificationAttachmentArchiveBackgroundService>();
builder.Services.AddScoped<DocumentLibraryService>();
builder.Services.AddScoped<IDocumentLibraryService>(provider =>
    provider.GetRequiredService<DocumentLibraryService>());
builder.Services.AddScoped<IDocumentLibraryFormalUploadService>(provider =>
    provider.GetRequiredService<DocumentLibraryService>());

builder.Services.AddScoped(sp =>
{
    var navigationManager = sp.GetRequiredService<NavigationManager>();
    return new HttpClient
    {
        BaseAddress = new Uri(navigationManager.BaseUri)
    };
});

/*
 * 這段重複了，可以刪掉
 * 前面已經有 AddAuthentication / AddAuthorization
 */
// builder.Services.AddAuthentication();
// builder.Services.AddAuthorization();

var app = builder.Build();
if (!string.IsNullOrWhiteSpace(devRuntimeSecretsFile))
{
    DevFormalStorageGuard.ValidateConfiguration(app.Configuration, requireAccessible: true);
    await using var storageScope = app.Services.CreateAsyncScope();
    var storageDb = storageScope.ServiceProvider.GetRequiredService<AppDbContext>();
    await DevFormalStorageGuard.ValidateDatabaseAsync(storageDb,
        app.Configuration.GetValue<bool>(DevFormalStorageGuard.BusinessHierarchyKey),
        requireAccessible: true);
}
if (loadTestMode)
    await LoadTestSafety.ValidateDatabaseAsync(app.Services, app.Configuration);
if (verifyKmM2MToken)
{
    if (!app.Environment.IsDevelopment())
        throw new InvalidOperationException("The KM verification command is DEV only.");
    var exitCode = await DevKmM2MTokenVerification.RunAsync(app.Services, Console.Out,
        CancellationToken.None);
    await app.DisposeAsync();
    Environment.ExitCode = exitCode;
    return;
}
if (dispatchKmOutboxEvent)
{
    if (!app.Environment.IsDevelopment())
        throw new InvalidOperationException("The controlled KM dispatch command is DEV only.");
    var exitCode = await DevKmOutboxDispatch.RunAsync(app.Services, Console.Out,
        requestedOutboxId, requestedEventId, CancellationToken.None);
    await app.DisposeAsync();
    Environment.ExitCode = exitCode;
    return;
}
if (requeueKmOutboxEvent)
{
    if (!app.Environment.IsDevelopment())
        throw new InvalidOperationException("The controlled KM retry command is DEV only.");
    var exitCode = await DevKmOutboxDispatch.RequeueAsync(app.Services, Console.Out,
        requestedOutboxId, requestedEventId, CancellationToken.None);
    await app.DisposeAsync();
    Environment.ExitCode = exitCode;
    return;
}
if (recoverEquipmentFileDeletion)
{
    if (!app.Environment.IsDevelopment())
        throw new InvalidOperationException("The equipment deletion recovery command is DEV only.");
    var actor = Environment.GetEnvironmentVariable(
        "CSIT_DEV_EQUIPMENT_DELETION_RECOVERY_ACTOR") ?? string.Empty;
    var reason = Environment.GetEnvironmentVariable(
        "CSIT_DEV_EQUIPMENT_DELETION_RECOVERY_REASON") ?? string.Empty;
    var exitCode = await DevEquipmentFileDeletionRecovery.RunAsync(app.Services, Console.Out,
        requestedEquipmentDeletionJobId, actor, reason, CancellationToken.None);
    await app.DisposeAsync();
    Environment.ExitCode = exitCode;
    return;
}
if (app.Environment.IsDevelopment() || useSharedIdentity && app.Environment.IsProduction())
    app.UseForwardedHeaders();

if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/Error");
    app.UseHsts();
}

if (app.Environment.IsDevelopment())
{
    app.UseWhen(DevPublicWebIngress.IsPublicRequest,
        branch => branch.UseExceptionHandler(error => error.Run(async context =>
        {
            context.Response.StatusCode = StatusCodes.Status500InternalServerError;
            await context.Response.WriteAsync("Server error.");
        })));
    app.Use(async (context, next) =>
    {
        if (DevPublicWebIngress.IsPublicRequest(context))
            context.Response.Headers.CacheControl = "no-store";
        if (!DevPublicWebIngress.IsAllowed(context))
        {
            context.Response.StatusCode = StatusCodes.Status404NotFound;
            return;
        }
        if (!DevKmServiceIngress.IsAllowed(context))
        {
            context.Response.StatusCode = StatusCodes.Status404NotFound;
            return;
        }
        await next();
    });
}

/* Swagger */
app.UseSwagger();
app.UseSwaggerUI(options =>
{
    options.SwaggerEndpoint("/swagger/v1/swagger.json", "CSIT Department System API v1");
    options.RoutePrefix = "swagger";
});

app.UseHttpsRedirection();
app.UseStaticFiles();

app.Use(async (context, next) =>
{
    if (!loadTestMode && context.Request.Path.StartsWithSegments("/api/load-test-control"))
    {
        context.Response.StatusCode = StatusCodes.Status404NotFound;
        return;
    }
    if (context.Request.Path.StartsWithSegments("/administration/accounts"))
    {
        context.Response.Headers.CacheControl = "no-store, no-cache, max-age=0";
        context.Response.Headers.Pragma = "no-cache";
        context.Response.Headers.Expires = "0";
    }
    await next();
});

if (useSharedIdentity)
{
    app.Use(async (context, next) =>
    {
        var callback = context.Request.Path.Equals("/signin-oidc", StringComparison.OrdinalIgnoreCase);
        var landing = context.Request.Method == "GET" &&
            (context.Request.Path.Equals("/home", StringComparison.OrdinalIgnoreCase) ||
             context.Request.Path.Equals("/rd", StringComparison.OrdinalIgnoreCase));
        if (callback)
            OidcDiagnostics.Write(context, "CallbackIngress", state:
                OidcDiagnostics.HasState(context.Request), correlation:
                OidcDiagnostics.HasCorrelation(context.Request), nonce:
                OidcDiagnostics.HasNonce(context.Request));
        await next();
        if (landing)
            OidcDiagnostics.Write(context, "ProtectedPage", context.User.Identity?.IsAuthenticated == true
                ? "Authenticated" : "Unauthenticated",
                flow: context.Items[OidcDiagnostics.RequestFlowKey] as string ?? "Unknown",
                status: context.Response.StatusCode);
    });
}
app.UseMiddleware<KmQueueRequestDiagnostics>();
app.UseAuthentication();
app.UseAuthorization();

/* 這行一定要補 */
app.UseAntiforgery();

app.MapControllers();

app.MapRazorComponents<App>()
    .AddInteractiveServerRenderMode();

app.Run();
