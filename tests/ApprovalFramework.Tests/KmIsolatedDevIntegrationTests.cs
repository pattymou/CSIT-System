using System.Net;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Options;
using SIT.DepartmentSystem.Web.Entities;
using SIT.DepartmentSystem.Web.Services.KmIntegration;

namespace ApprovalFramework.Tests;

public sealed class KmIsolatedDevIntegrationTests
{
    private const string PrimaryBaseUrl = "https://km-dev-da40.duckdns.org:3030";
    private const string IsolatedBaseUrl = "https://km-dev-da40.duckdns.org:28443";
    private const string Authority = "https://csit-identity-dev.duckdns.org:7443/";
    private const string TokenEndpoint = "https://csit-identity-dev.duckdns.org:7443/connect/token";
    private static readonly string PrimarySecretPath = Path.Combine(Path.GetTempPath(), "csit-primary-da40.secret");
    private static readonly string IsolatedSecretPath = Path.Combine(Path.GetTempPath(), "csit-isolated-dev-iso.secret");

    [Fact]
    public async Task CallbackAuthorizationRejectsIsolatedClientByDefaultFailClosed()
    {
        var handler = new KmServicePrincipalHandler(Options.Create(new KmIntegrationAuthOptions
        {
            ClientId = KmIntegrationAuthorization.LegacyDevKmClientId,
            IsolatedClientId = KmIntegrationAuthorization.IsolatedDevKmClientId,
            AllowIsolatedClient = false,
            Audience = KmIntegrationAuthorization.Audience
        }));

        var isolatedPrincipal = ServicePrincipal(
            KmIntegrationAuthorization.IsolatedDevKmClientId,
            KmIntegrationAuthorization.Audience,
            KmIntegrationAuthorization.DocumentReadScope);

        var denied = new AuthorizationHandlerContext(
            [new KmServicePrincipalRequirement(KmIntegrationAuthorization.DocumentReadScope)],
            isolatedPrincipal, null);
        await handler.HandleAsync(denied);
        Assert.False(denied.HasSucceeded);

        var legacyPrincipal = ServicePrincipal(
            KmIntegrationAuthorization.LegacyDevKmClientId,
            KmIntegrationAuthorization.Audience,
            KmIntegrationAuthorization.DocumentReadScope);
        var allowed = new AuthorizationHandlerContext(
            [new KmServicePrincipalRequirement(KmIntegrationAuthorization.DocumentReadScope)],
            legacyPrincipal, null);
        await handler.HandleAsync(allowed);
        Assert.True(allowed.HasSucceeded);
    }

    [Theory]
    [InlineData(KmIntegrationAuthorization.DocumentReadScope)]
    [InlineData(KmIntegrationAuthorization.StatusWriteScope)]
    [InlineData(KmIntegrationAuthorization.AnalysisStatusWriteScope)]
    [InlineData(KmIntegrationAuthorization.DeletionStatusWriteScope)]
    public async Task CallbackAuthorizationAcceptsIsolatedClientForExactScopeWhenExplicitlyEnabled(string scope)
    {
        var handler = new KmServicePrincipalHandler(Options.Create(new KmIntegrationAuthOptions
        {
            ClientId = KmIntegrationAuthorization.LegacyDevKmClientId,
            IsolatedClientId = KmIntegrationAuthorization.IsolatedDevKmClientId,
            AllowIsolatedClient = true,
            Audience = KmIntegrationAuthorization.Audience
        }));

        var valid = new AuthorizationHandlerContext(
            [new KmServicePrincipalRequirement(scope)],
            ServicePrincipal(KmIntegrationAuthorization.IsolatedDevKmClientId,
                KmIntegrationAuthorization.Audience, scope),
            null);
        await handler.HandleAsync(valid);
        Assert.True(valid.HasSucceeded);

        var wrongAudience = new AuthorizationHandlerContext(
            [new KmServicePrincipalRequirement(scope)],
            ServicePrincipal(KmIntegrationAuthorization.IsolatedDevKmClientId,
                KmIntegrationAuthorization.IsolatedKmAudience, scope),
            null);
        await handler.HandleAsync(wrongAudience);
        Assert.False(wrongAudience.HasSucceeded);

        var mismatchedSubject = new ClaimsPrincipal(new ClaimsIdentity([
            new Claim("client_id", KmIntegrationAuthorization.IsolatedDevKmClientId),
            new Claim("sub", KmIntegrationAuthorization.LegacyDevKmClientId),
            new Claim("aud", KmIntegrationAuthorization.Audience),
            new Claim("principal_type", "service"),
            new Claim("scope", scope)
        ], KmIntegrationAuthorization.Scheme));
        var wrongSubject = new AuthorizationHandlerContext(
            [new KmServicePrincipalRequirement(scope)], mismatchedSubject, null);
        await handler.HandleAsync(wrongSubject);
        Assert.False(wrongSubject.HasSucceeded);
    }

    [Fact]
    public async Task CallbackAuthorizationRejectsUnrecognizedIsolatedClientId()
    {
        var handler = new KmServicePrincipalHandler(Options.Create(new KmIntegrationAuthOptions
        {
            ClientId = KmIntegrationAuthorization.LegacyDevKmClientId,
            IsolatedClientId = "km-csit-integration-prod",
            AllowIsolatedClient = true,
            Audience = KmIntegrationAuthorization.Audience
        }));

        var principal = ServicePrincipal("km-csit-integration-prod",
            KmIntegrationAuthorization.Audience,
            KmIntegrationAuthorization.DocumentReadScope);
        var context = new AuthorizationHandlerContext(
            [new KmServicePrincipalRequirement(KmIntegrationAuthorization.DocumentReadScope)],
            principal, null);
        await handler.HandleAsync(context);
        Assert.False(context.HasSucceeded);
    }

    [Fact]
    public async Task IsolatedRouterDisabledByDefaultKeepsExistingPrimaryBehavior()
    {
        var isolated = ValidIsolatedOptions();
        isolated.Enabled = false;
        var router = CreateRouter(isolated);

        var seenUris = new List<Uri>();
        var seenTokens = new List<string>();
        var client = CreateIntegrationClient(router, (req, _) =>
        {
            seenUris.Add(req.RequestUri!);
            seenTokens.Add(req.Headers.Authorization!.Parameter!);
            return Task.FromResult(AcceptedV1(req));
        });

        var result = await client.SubmitAsync(TestReportRequest("SYNTH-KM-ISO-report.pdf"), default);
        Assert.True(result.Accepted);
        Assert.Single(seenUris);
        Assert.Equal(new Uri(new Uri(PrimaryBaseUrl), KmIntegrationClient.IngestionPath), seenUris[0]);
        Assert.Equal("primary-token", seenTokens[0]);
    }

    [Fact]
    public async Task IsolatedRouterFailsClosedOnUnsafeConfiguration()
    {
        var sharedUrl = ValidIsolatedOptions();
        sharedUrl.BaseUrl = PrimaryBaseUrl;
        Assert.Equal("ISOLATED_DEV_BASE_URL_CONFLICT",
            CreateRouter(sharedUrl).ResolveIngestion(TestReportRequest("SYNTH-KM-ISO-a.pdf")).ErrorCode);

        var sharedSecret = ValidIsolatedOptions();
        sharedSecret.ClientSecretFile = PrimarySecretPath;
        Assert.Equal("ISOLATED_DEV_SECRET_SHARING_FORBIDDEN",
            CreateRouter(sharedSecret).ResolveIngestion(TestReportRequest("SYNTH-KM-ISO-a.pdf")).ErrorCode);

        var wrongAudience = ValidIsolatedOptions();
        wrongAudience.Audience = "km.integration.dev";
        Assert.Equal("ISOLATED_DEV_IDENTITY_INVALID",
            CreateRouter(wrongAudience).ResolveIngestion(TestReportRequest("SYNTH-KM-ISO-a.pdf")).ErrorCode);

        var wrongClient = ValidIsolatedOptions();
        wrongClient.ClientId = "csit-km-ingestion-dev";
        Assert.Equal("ISOLATED_DEV_IDENTITY_INVALID",
            CreateRouter(wrongClient).ResolveIngestion(TestReportRequest("SYNTH-KM-ISO-a.pdf")).ErrorCode);

        var emptyFilter = ValidIsolatedOptions();
        emptyFilter.SyntheticFilter = new KmIsolatedSyntheticFilterOptions();
        Assert.Equal("ISOLATED_DEV_SYNTHETIC_FILTER_REQUIRED",
            CreateRouter(emptyFilter).ResolveIngestion(TestReportRequest("SYNTH-KM-ISO-a.pdf")).ErrorCode);

        var wildcardFilter = ValidIsolatedOptions();
        wildcardFilter.SyntheticFilter = new KmIsolatedSyntheticFilterOptions
        {
            FileNamePrefixes = ["SYNTH-*"]
        };
        Assert.Equal("ISOLATED_DEV_SYNTHETIC_FILTER_REQUIRED",
            CreateRouter(wildcardFilter).ResolveIngestion(TestReportRequest("SYNTH-KM-ISO-a.pdf")).ErrorCode);

        var httpCalls = 0;
        var client = CreateIntegrationClient(CreateRouter(sharedSecret), (_, _) =>
        {
            httpCalls++;
            throw new InvalidOperationException("HTTP must not be invoked when isolated config fails closed.");
        });
        var failed = await client.SubmitAsync(TestReportRequest("SYNTH-KM-ISO-a.pdf"), default);
        Assert.False(failed.Accepted);
        Assert.False(failed.Retryable);
        Assert.Equal("ISOLATED_DEV_SECRET_SHARING_FORBIDDEN", failed.ErrorCode);
        Assert.Equal(0, httpCalls);
    }

    [Fact]
    public async Task IsolatedRouterRoutesOnlySyntheticDataToIsolatedKmAndProtectsRealData()
    {
        var isolated = ValidIsolatedOptions();
        var router = CreateRouter(isolated);

        var calls = new List<(Uri Uri, string Token)>();
        var client = CreateIntegrationClient(router, (req, _) =>
        {
            calls.Add((req.RequestUri!, req.Headers.Authorization!.Parameter!));
            return Task.FromResult(AcceptedV2(req));
        });

        var syntheticEquipmentJob = EquipmentV2Request("SYNTH-EQ-001", "SYNTH-KM-ISO-manual.pdf");
        Assert.True((await client.SubmitDocumentJobAsync(syntheticEquipmentJob, default)).Accepted);
        Assert.Equal(new Uri(new Uri(IsolatedBaseUrl), KmIntegrationClient.DocumentJobV2Path), calls[^1].Uri);
        Assert.Equal("isolated-token", calls[^1].Token);

        // Real equipment with synthetic filename must NOT be routed to isolated KM DEV.
        var mixedRealEquipment = EquipmentV2Request("A202611160609515326246", "SYNTH-KM-ISO-manual.pdf");
        Assert.True((await client.SubmitDocumentJobAsync(mixedRealEquipment, default)).Accepted);
        Assert.Equal(new Uri(new Uri(PrimaryBaseUrl), KmIntegrationClient.DocumentJobV2Path), calls[^1].Uri);
        Assert.Equal("primary-token", calls[^1].Token);

        // Synthetic equipment with real filename must NOT be routed to isolated KM DEV.
        var mixedRealFile = EquipmentV2Request("SYNTH-EQ-001", "real-production-datasheet.pdf");
        Assert.True((await client.SubmitDocumentJobAsync(mixedRealFile, default)).Accepted);
        Assert.Equal(new Uri(new Uri(PrimaryBaseUrl), KmIntegrationClient.DocumentJobV2Path), calls[^1].Uri);
        Assert.Equal("primary-token", calls[^1].Token);

        // Strict synthetic-only mode blocks non-synthetic records fail-closed before HTTP.
        var strictOptions = ValidIsolatedOptions();
        strictOptions.BlockNonSyntheticDispatch = true;
        var strictHttpCalls = 0;
        var strictClient = CreateIntegrationClient(CreateRouter(strictOptions), (_, _) =>
        {
            strictHttpCalls++;
            throw new InvalidOperationException("Non-synthetic request must be blocked.");
        });
        var blocked = await strictClient.SubmitDocumentJobAsync(mixedRealEquipment, default);
        Assert.False(blocked.Accepted);
        Assert.Equal("ISOLATED_DEV_SYNTHETIC_ONLY", blocked.ErrorCode);
        Assert.Equal(0, strictHttpCalls);
    }

    [Fact]
    public async Task IsolatedRouterSupportsEquipmentAggregateAndDeletionV2ForSyntheticOnly()
    {
        var isolated = ValidIsolatedOptions();
        isolated.BlockNonSyntheticDispatch = true;
        var router = CreateRouter(isolated);

        var aggregateReq = new EquipmentAggregateAnalysisRequestContract(
            "1.0", Guid.NewGuid(), "CSIT", "equipment", "SYNTH-EQ-009",
            new string('a', 64), "1.0",
            [new EquipmentAggregateSourceDocument(Guid.NewGuid(), 1, new string('b', 64),
                "km-job-1", Guid.NewGuid(), "SYNTH-KM-ISO-spec.pdf", DateTime.UtcNow)],
            DateTimeOffset.UtcNow);
        var aggregateDecision = router.ResolveEquipmentAggregate(aggregateReq);
        Assert.Equal(KmIsolatedDevTargetKind.IsolatedDev, aggregateDecision.Kind);
        Assert.Equal(new Uri(IsolatedBaseUrl), aggregateDecision.BaseUri);

        var mixedAggregateReq = aggregateReq with
        {
            Documents =
            [
                aggregateReq.Documents[0],
                new EquipmentAggregateSourceDocument(Guid.NewGuid(), 1, new string('c', 64),
                    "km-job-2", Guid.NewGuid(), "real-manual.pdf", DateTime.UtcNow)
            ]
        };
        var mixedDecision = router.ResolveEquipmentAggregate(mixedAggregateReq);
        Assert.Equal(KmIsolatedDevTargetKind.Blocked, mixedDecision.Kind);
        Assert.Equal("ISOLATED_DEV_SYNTHETIC_ONLY", mixedDecision.ErrorCode);

        Uri? deletionUri = null;
        string? deletionToken = null;
        var deletionClient = new KmDocumentDeletionV2Client(
            new HttpClient(new StubHandler((req, _) =>
            {
                deletionUri = req.RequestUri;
                deletionToken = req.Headers.Authorization!.Parameter;
                var body = JsonDocument.Parse(req.Content!.ReadAsStringAsync().GetAwaiter().GetResult());
                var deletionRequestId = body.RootElement.GetProperty("deletionRequestId").GetGuid();
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.Accepted)
                {
                    Content = new StringContent(JsonSerializer.Serialize(new
                    {
                        deletionRequestId,
                        kmDeletionJobId = "KM-DEL-ISO-1",
                        status = "Accepted"
                    }), Encoding.UTF8, "application/json")
                });
            })),
            Options.Create(PrimaryIntegrationOptions()),
            Options.Create(new KmDeletionOptions { Enabled = true, EquipmentEnabled = true, Scope = "km.ingestion.submit" }),
            new StubDeletionToken("primary-del-token"),
            router);

        var docId = Guid.NewGuid();
        var syntheticDeletion = new KmDocumentDeletionV2Request(
            "2.0", "CSIT", "DocumentDeletionRequested", Guid.NewGuid(), DateTimeOffset.UtcNow,
            KmDocumentDeletionReasonCodes.SourceDeleted,
            new KmDocumentDeletionV2Resource(
                KmDocumentDeletionV2SourceTypes.EquipmentAttachment, docId, docId, 1,
                new string('d', 64), null, null, null, "SYNTH-EQ-009", Guid.NewGuid(), "DocumentVersion"));
        var delResult = await deletionClient.SubmitAsync(syntheticDeletion, default);
        Assert.True(delResult.Accepted);
        Assert.Equal(new Uri(new Uri(IsolatedBaseUrl), KmDocumentDeletionV2Client.Path), deletionUri);
        Assert.Equal("isolated-del-token", deletionToken);

        var realDeletion = syntheticDeletion with
        {
            DeletionRequestId = Guid.NewGuid(),
            Resource = syntheticDeletion.Resource with { EquipmentId = "A202611160609515326246" }
        };
        var blockedDel = await deletionClient.SubmitAsync(realDeletion, default);
        Assert.False(blockedDel.Accepted);
        Assert.Equal("ISOLATED_DEV_SYNTHETIC_ONLY", blockedDel.ErrorCode);
    }

    [Fact]
    public void DevelopmentConfigDefaultsKeepIsolatedDevFailClosedAndPreserveDa40Settings()
    {
        var root = FindRepoRoot();
        var config = new ConfigurationBuilder()
            .SetBasePath(root)
            .AddJsonFile("appsettings.Development.json", optional: false)
            .Build();

        var integration = config.GetSection(KmIntegrationOptions.SectionName).Get<KmIntegrationOptions>()!;
        var auth = config.GetSection(KmIntegrationAuthOptions.SectionName).Get<KmIntegrationAuthOptions>()!;
        var isolated = config.GetSection(KmIsolatedDevOptions.SectionName).Get<KmIsolatedDevOptions>()!;

        Assert.Equal(PrimaryBaseUrl, integration.BaseUrl);
        Assert.Equal(KmIntegrationAuthorization.LegacyDevKmClientId, auth.ClientId);
        Assert.Equal(KmIntegrationAuthorization.IsolatedDevKmClientId, auth.IsolatedClientId);
        Assert.False(auth.AllowIsolatedClient);
        Assert.Equal(KmIntegrationAuthorization.Audience, auth.Audience);

        Assert.False(isolated.Enabled);
        Assert.Equal(IsolatedBaseUrl, isolated.BaseUrl);
        Assert.Equal(KmIntegrationAuthorization.IsolatedCsitToKmClientId, isolated.ClientId);
        Assert.Equal(KmIntegrationAuthorization.IsolatedKmAudience, isolated.Audience);
        Assert.Null(isolated.ClientSecretFile);
        Assert.True(isolated.SyntheticFilter.HasValidRule());
    }

    private static ClaimsPrincipal ServicePrincipal(string clientId, string audience, string scope) =>
        new(new ClaimsIdentity([
            new Claim("client_id", clientId),
            new Claim("sub", clientId),
            new Claim("aud", audience),
            new Claim("principal_type", "service"),
            new Claim("scope", scope)
        ], KmIntegrationAuthorization.Scheme));

    private static KmIntegrationOptions PrimaryIntegrationOptions() => new()
    {
        Enabled = true,
        VendorEnabled = true,
        EquipmentEnabled = true,
        BaseUrl = PrimaryBaseUrl,
        ServiceBaseUrl = "https://csit-dev-da40.duckdns.org:7444",
        TimeoutSeconds = 15
    };

    private static KmIntegrationM2MOptions PrimaryM2MOptions() => new()
    {
        Authority = Authority,
        ClientId = "csit-km-ingestion-dev",
        TokenEndpoint = TokenEndpoint,
        Audience = "km.integration.dev",
        Scope = "km.ingestion.submit",
        ClientSecretFile = PrimarySecretPath
    };

    private static KmIsolatedDevOptions ValidIsolatedOptions() => new()
    {
        Enabled = true,
        BlockNonSyntheticDispatch = false,
        BaseUrl = IsolatedBaseUrl,
        Authority = Authority,
        ClientId = KmIntegrationAuthorization.IsolatedCsitToKmClientId,
        TokenEndpoint = TokenEndpoint,
        Audience = KmIntegrationAuthorization.IsolatedKmAudience,
        Scope = "km.ingestion.submit",
        DeletionScope = "km.ingestion.submit",
        ClientSecretFile = IsolatedSecretPath,
        SyntheticFilter = new KmIsolatedSyntheticFilterOptions
        {
            FileNamePrefixes = ["SYNTH-KM-ISO-"],
            EquipmentIdPrefixes = ["SYNTH-EQ-"]
        }
    };

    private static KmIsolatedDevDispatchRouter CreateRouter(KmIsolatedDevOptions isolated) =>
        new(Options.Create(isolated),
            Options.Create(PrimaryIntegrationOptions()),
            Options.Create(PrimaryM2MOptions()),
            new StubIsolatedToken("isolated-token"),
            new StubIsolatedDeletionToken("isolated-del-token"));

    private static KmIntegrationClient CreateIntegrationClient(
        KmIsolatedDevDispatchRouter router,
        Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> handler) =>
        new(new HttpClient(new StubHandler(handler)),
            Options.Create(PrimaryIntegrationOptions()),
            new StubToken("primary-token"),
            router);

    private static KmIngestionRequest TestReportRequest(string fileName) =>
        new(Guid.NewGuid(), "TestReportCommitted", "CSIT", Guid.NewGuid(), 1,
            new KmReference(Guid.NewGuid(), "P-SYNTH", "Synthetic"),
            new KmReference(Guid.NewGuid(), "C-SYNTH", "Case"),
            new KmReference(Guid.NewGuid(), "T-SYNTH", "Task"),
            new KmDocumentMetadata(fileName, "application/pdf", 128), DateTime.UtcNow);

    private static KmV2DocumentJobRequest EquipmentV2Request(string equipmentId, string fileName)
    {
        var docId = Guid.NewGuid();
        return new KmV2DocumentJobRequest(
            "2.0", Guid.NewGuid(), Guid.NewGuid(), KmIntegrationEventTypes.EquipmentAttachmentArchived,
            "CSIT",
            new KmV2DocumentJobSource(KmAnalysisSourceTypes.EquipmentAttachment, docId, "equipment",
                null, null, null, equipmentId),
            new KmV2Document(docId, 1, fileName, "application/pdf", 128, new string('e', 64),
                $"https://csit-dev-da40.duckdns.org:7444/api/integrations/km/v1/equipment-documents/{docId:D}/content",
                DateTime.UtcNow, new KmV2DocumentApproval(KmV2ApprovalModes.Approved, docId, DateTime.UtcNow)),
            new KmV2DocumentClassification(null, null, null),
            null, DateTime.UtcNow);
    }

    private static HttpResponseMessage AcceptedV1(HttpRequestMessage request)
    {
        var payload = JsonDocument.Parse(request.Content!.ReadAsStringAsync().GetAwaiter().GetResult());
        return new HttpResponseMessage(HttpStatusCode.Accepted)
        {
            Content = new StringContent(JsonSerializer.Serialize(new
            {
                jobId = "km-job-v1",
                sourceSystem = "CSIT",
                documentId = payload.RootElement.GetProperty("documentId").GetGuid(),
                version = payload.RootElement.GetProperty("version").GetInt32(),
                status = "Accepted"
            }), Encoding.UTF8, "application/json")
        };
    }

    private static HttpResponseMessage AcceptedV2(HttpRequestMessage request)
    {
        var payload = JsonDocument.Parse(request.Content!.ReadAsStringAsync().GetAwaiter().GetResult());
        return new HttpResponseMessage(HttpStatusCode.Accepted)
        {
            Content = new StringContent(JsonSerializer.Serialize(new
            {
                eventId = payload.RootElement.GetProperty("eventId").GetGuid(),
                csitJobId = payload.RootElement.GetProperty("csitJobId").GetGuid(),
                kmJobId = "km-job-v2",
                status = "Accepted"
            }), Encoding.UTF8, "application/json")
        };
    }

    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "appsettings.Development.json")))
            dir = dir.Parent;
        return dir?.FullName ?? throw new DirectoryNotFoundException("Repository root not found.");
    }

    private sealed class StubHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> fn)
        : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,
            CancellationToken cancellationToken) => fn(request, cancellationToken);
    }

    private sealed class StubToken(string value) : IKmIntegrationAccessTokenProvider
    {
        public Task<string> GetAccessTokenAsync(CancellationToken cancellationToken) => Task.FromResult(value);
    }

    private sealed class StubDeletionToken(string value) : IKmDeletionAccessTokenProvider
    {
        public Task<string> GetAccessTokenAsync(CancellationToken cancellationToken) => Task.FromResult(value);
    }

    private sealed class StubIsolatedToken(string value) : IKmIsolatedDevAccessTokenProvider
    {
        public Task<string> GetAccessTokenAsync(CancellationToken cancellationToken) => Task.FromResult(value);
    }

    private sealed class StubIsolatedDeletionToken(string value) : IKmIsolatedDevDeletionAccessTokenProvider
    {
        public Task<string> GetAccessTokenAsync(CancellationToken cancellationToken) => Task.FromResult(value);
    }
}
