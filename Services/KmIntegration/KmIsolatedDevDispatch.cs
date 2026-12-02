using System.Net;
using System.Net.Sockets;
using System.Security.Claims;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using SIT.DepartmentSystem.Web.Data;

namespace SIT.DepartmentSystem.Web.Services.KmIntegration;

public static class KmIsolatedDevHttpClient
{
    public const string ClientName = "KmIsolatedDev";

    public static SocketsHttpHandler CreateHandler(KmIsolatedDevOptions? options)
    {
        var handler = new SocketsHttpHandler
        {
            UseProxy = false,
            ConnectTimeout = TimeSpan.FromSeconds(10)
        };

        if (options is not null &&
            Uri.TryCreate(options.BaseUrl, UriKind.Absolute, out var baseUri) &&
            baseUri.Scheme == Uri.UriSchemeHttps &&
            !string.IsNullOrWhiteSpace(options.ConnectHostOverride) &&
            IPAddress.TryParse(options.ConnectHostOverride.Trim(), out var overrideIp))
        {
            var expectedHost = baseUri.Host;
            var expectedPort = baseUri.Port;
            handler.ConnectCallback = async (context, cancellationToken) =>
            {
                var socket = new Socket(overrideIp.AddressFamily, SocketType.Stream, ProtocolType.Tcp)
                {
                    NoDelay = true
                };
                try
                {
                    if (string.Equals(context.DnsEndPoint.Host, expectedHost, StringComparison.OrdinalIgnoreCase) &&
                        context.DnsEndPoint.Port == expectedPort)
                    {
                        await socket.ConnectAsync(new IPEndPoint(overrideIp, expectedPort), cancellationToken);
                    }
                    else
                    {
                        socket.Dispose();
                        socket = new Socket(SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
                        await socket.ConnectAsync(context.DnsEndPoint.Host, context.DnsEndPoint.Port, cancellationToken);
                    }
                    return new NetworkStream(socket, ownsSocket: true);
                }
                catch
                {
                    socket.Dispose();
                    throw;
                }
            };
        }

        return handler;
    }
}

public sealed class KmIsolatedDevOptions
{
    public const string SectionName = "KmIsolatedDev";

    public bool Enabled { get; set; }
    public bool BlockNonSyntheticDispatch { get; set; }
    public string? BaseUrl { get; set; }
    public string? ConnectHostOverride { get; set; }
    public string? Authority { get; set; }
    public string? ClientId { get; set; }
    public string? TokenEndpoint { get; set; }
    public string? Audience { get; set; }
    public string? Scope { get; set; }
    public string? DeletionScope { get; set; }
    public string? ClientSecretFile { get; set; }
    public KmIsolatedSyntheticFilterOptions SyntheticFilter { get; set; } = new();

    public bool IsM2MConfigured =>
        !string.IsNullOrWhiteSpace(Authority) &&
        !string.IsNullOrWhiteSpace(ClientId) &&
        !string.IsNullOrWhiteSpace(TokenEndpoint) &&
        !string.IsNullOrWhiteSpace(Audience) &&
        !string.IsNullOrWhiteSpace(Scope) &&
        !string.IsNullOrWhiteSpace(ClientSecretFile);

    public KmIntegrationM2MOptions ToM2MOptions(string? scopeOverride = null) => new()
    {
        Authority = Authority,
        ClientId = ClientId,
        TokenEndpoint = TokenEndpoint,
        Audience = Audience,
        Scope = scopeOverride ?? Scope,
        ClientSecretFile = ClientSecretFile
    };
}

/// <summary>
/// Dual-factor synthetic resource authorization for isolated KM DEV.
/// Never authorizes a resource by filename or equipment name prefix alone:
/// every document must be explicitly listed in AllowedDocumentIds AND match FileNamePrefixes (when filename is present),
/// and every equipment must be explicitly listed in AllowedEquipmentIds AND match EquipmentIdPrefixes.
/// </summary>
public sealed class KmIsolatedSyntheticFilterOptions
{
    public const int MinimumPrefixLength = 4;

    public string[] FileNamePrefixes { get; set; } = [];
    public string[] EquipmentIdPrefixes { get; set; } = [];
    public Guid[] AllowedDocumentIds { get; set; } = [];
    public string[] AllowedEquipmentIds { get; set; } = [];

    public bool HasValidRule()
    {
        var filePrefixes = FileNamePrefixes ?? [];
        var equipmentPrefixes = EquipmentIdPrefixes ?? [];
        var docIds = AllowedDocumentIds ?? [];
        var eqIds = AllowedEquipmentIds ?? [];

        if (filePrefixes.Any(x => !IsValidPrefix(x)) ||
            equipmentPrefixes.Any(x => !IsValidPrefix(x)) ||
            docIds.Any(x => x == Guid.Empty) ||
            eqIds.Any(string.IsNullOrWhiteSpace))
            return false;

        // Require explicit authorized IDs paired with synthetic prefixes (fail-closed against prefix-only configs).
        var hasValidDocumentRule = docIds.Length > 0 && filePrefixes.Length > 0;
        var hasValidEquipmentRule = eqIds.Length > 0 && equipmentPrefixes.Length > 0 &&
            eqIds.All(id => equipmentPrefixes.Any(p =>
                id.Trim().StartsWith(p.Trim(), StringComparison.OrdinalIgnoreCase)));

        return hasValidDocumentRule || hasValidEquipmentRule;
    }

    public bool MatchesDocument(Guid? documentId, string? fileName, bool requireFileNamePrefix = true)
    {
        if (documentId is not { } id || id == Guid.Empty)
            return false;
        if (!(AllowedDocumentIds ?? []).Contains(id))
            return false;
        if (!requireFileNamePrefix)
            return true;

        var trimmed = Path.GetFileName(fileName?.Trim());
        if (string.IsNullOrWhiteSpace(trimmed))
            return false;

        return (FileNamePrefixes ?? []).Any(prefix =>
            IsValidPrefix(prefix) &&
            trimmed.StartsWith(prefix.Trim(), StringComparison.OrdinalIgnoreCase));
    }

    public bool MatchesEquipment(string? equipmentId)
    {
        var trimmed = equipmentId?.Trim();
        if (string.IsNullOrWhiteSpace(trimmed))
            return false;

        var idAllowed = (AllowedEquipmentIds ?? []).Any(id =>
            string.Equals(id?.Trim(), trimmed, StringComparison.OrdinalIgnoreCase));
        if (!idAllowed)
            return false;

        return (EquipmentIdPrefixes ?? []).Any(prefix =>
            IsValidPrefix(prefix) &&
            trimmed.StartsWith(prefix.Trim(), StringComparison.OrdinalIgnoreCase));
    }

    private static bool IsValidPrefix(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return false;
        var trimmed = value.Trim();
        return trimmed.Length >= MinimumPrefixLength &&
            !trimmed.Contains('*') && !trimmed.Contains('?');
    }
}

public interface IKmIsolatedDevAccessTokenProvider : IKmIntegrationAccessTokenProvider;

public interface IKmIsolatedDevDeletionAccessTokenProvider : IKmDeletionAccessTokenProvider;

public sealed class UnavailableKmIsolatedDevAccessTokenProvider
    : IKmIsolatedDevAccessTokenProvider, IKmIsolatedDevDeletionAccessTokenProvider
{
    public Task<string> GetAccessTokenAsync(CancellationToken cancellationToken) =>
        throw new InvalidOperationException("Isolated KM DEV Client Credentials are unavailable.");
}

public sealed class ClientCredentialsKmIsolatedDevAccessTokenProvider(
    IHttpClientFactory clients,
    IOptions<KmIsolatedDevOptions> isolated,
    TimeProvider clock) : IKmIsolatedDevAccessTokenProvider
{
    private readonly ClientCredentialsKmIntegrationAccessTokenProvider inner =
        new(clients, Options.Create(isolated.Value.ToM2MOptions()), clock);

    public Task<string> GetAccessTokenAsync(CancellationToken cancellationToken)
    {
        if (!isolated.Value.Enabled)
            throw new KmIntegrationTokenException("Isolated KM DEV dispatch is disabled.");
        return inner.GetAccessTokenAsync(cancellationToken);
    }
}

public sealed class ClientCredentialsKmIsolatedDevDeletionAccessTokenProvider(
    IHttpClientFactory clients,
    IOptions<KmIsolatedDevOptions> isolated,
    TimeProvider clock) : IKmIsolatedDevDeletionAccessTokenProvider
{
    private readonly ClientCredentialsKmIntegrationAccessTokenProvider inner =
        new(clients, Options.Create(isolated.Value.ToM2MOptions(isolated.Value.DeletionScope)), clock);

    public Task<string> GetAccessTokenAsync(CancellationToken cancellationToken)
    {
        if (!isolated.Value.Enabled || string.IsNullOrWhiteSpace(isolated.Value.DeletionScope))
            throw new KmIntegrationTokenException("Isolated KM DEV deletion dispatch is disabled.");
        return inner.GetAccessTokenAsync(cancellationToken);
    }
}

public enum KmIsolatedDevTargetKind
{
    Primary,
    IsolatedDev,
    Blocked
}

public sealed record KmIsolatedDevRouteDecision(
    KmIsolatedDevTargetKind Kind,
    Uri? BaseUri,
    IKmIntegrationAccessTokenProvider? IngestionTokenProvider,
    IKmDeletionAccessTokenProvider? DeletionTokenProvider,
    HttpClient? HttpClient,
    string? ErrorCode,
    string? ErrorMessage)
{
    public static KmIsolatedDevRouteDecision Primary() =>
        new(KmIsolatedDevTargetKind.Primary, null, null, null, null, null, null);

    public static KmIsolatedDevRouteDecision IsolatedIngestion(
        Uri baseUri, IKmIntegrationAccessTokenProvider tokens, HttpClient? httpClient = null) =>
        new(KmIsolatedDevTargetKind.IsolatedDev, baseUri, tokens, null, httpClient, null, null);

    public static KmIsolatedDevRouteDecision IsolatedDeletion(
        Uri baseUri, IKmDeletionAccessTokenProvider tokens, HttpClient? httpClient = null) =>
        new(KmIsolatedDevTargetKind.IsolatedDev, baseUri, null, tokens, httpClient, null, null);

    public static KmIsolatedDevRouteDecision Blocked(string errorCode, string errorMessage) =>
        new(KmIsolatedDevTargetKind.Blocked, null, null, null, null, errorCode, errorMessage);
}

public sealed class KmIsolatedDevDispatchRouter(
    IOptions<KmIsolatedDevOptions> isolated,
    IOptions<KmIntegrationOptions> primaryIntegration,
    IOptions<KmIntegrationM2MOptions> primaryM2M,
    IKmIsolatedDevAccessTokenProvider ingestionTokens,
    IKmIsolatedDevDeletionAccessTokenProvider deletionTokens,
    IHttpClientFactory? httpClientFactory = null)
{
    public KmIsolatedDevRouteDecision ResolveIngestion(KmIngestionRequest request) =>
        Resolve(isSynthetic: request is not null &&
            (isolated.Value.SyntheticFilter ?? new()).MatchesDocument(
                request.DocumentId, request.Document?.FileName, requireFileNamePrefix: true),
            isDeletion: false);

    public KmIsolatedDevRouteDecision ResolveDocumentLibrary(DocumentLibraryIngestionRequest request) =>
        Resolve(isSynthetic: request is not null &&
            (isolated.Value.SyntheticFilter ?? new()).MatchesDocument(
                request.DocumentFileId, request.File?.OriginalFileName, requireFileNamePrefix: true),
            isDeletion: false);

    public KmIsolatedDevRouteDecision ResolveDocumentJobV2(KmV2DocumentJobRequest request)
    {
        var filter = isolated.Value.SyntheticFilter ?? new();
        var synthetic = false;
        if (request is not null)
        {
            var docMatch = filter.MatchesDocument(
                request.Document?.Id, request.Document?.OriginalFileName, requireFileNamePrefix: true);
            synthetic = !string.IsNullOrWhiteSpace(request.Source?.EquipmentId)
                ? docMatch && filter.MatchesEquipment(request.Source.EquipmentId)
                : docMatch;
        }
        return Resolve(synthetic, isDeletion: false);
    }

    public KmIsolatedDevRouteDecision ResolveMetadataChange(KmMetadataChangeRequest request)
    {
        var filter = isolated.Value.SyntheticFilter ?? new();
        var hasDisplayName = !string.IsNullOrWhiteSpace(request?.Attributes?.DisplayName);
        var synthetic = request is not null &&
            (filter.MatchesDocument(request.DocumentId, request.Attributes?.DisplayName,
                requireFileNamePrefix: hasDisplayName) ||
             filter.MatchesDocument(request.SourceEntityId, request.Attributes?.DisplayName,
                requireFileNamePrefix: hasDisplayName));
        return Resolve(synthetic, isDeletion: false);
    }

    public KmIsolatedDevRouteDecision ResolveEquipmentAggregate(
        EquipmentAggregateAnalysisRequestContract request)
    {
        var filter = isolated.Value.SyntheticFilter ?? new();
        var synthetic = request is not null &&
            filter.MatchesEquipment(request.ApparatusId) &&
            request.Documents is { Count: > 0 } &&
            request.Documents.All(d => filter.MatchesDocument(d.FileId, d.FileName, requireFileNamePrefix: true));
        return Resolve(synthetic, isDeletion: false);
    }

    public KmIsolatedDevRouteDecision ResolveDeletionV1(KmDeletionRequest request)
    {
        var filter = isolated.Value.SyntheticFilter ?? new();
        var documentId = request?.Resource?.DocumentFileId ?? request?.Resource?.DocumentId;
        var synthetic = documentId is { } id &&
            filter.MatchesDocument(id, null, requireFileNamePrefix: false);
        return Resolve(synthetic, isDeletion: true);
    }

    public KmIsolatedDevRouteDecision ResolveDeletionV2(KmDocumentDeletionV2Request request)
    {
        var filter = isolated.Value.SyntheticFilter ?? new();
        var synthetic = false;
        if (request?.Resource is { } resource)
        {
            var docAllowed = filter.MatchesDocument(resource.DocumentId, null, requireFileNamePrefix: false);
            synthetic = !string.IsNullOrWhiteSpace(resource.EquipmentId)
                ? docAllowed && filter.MatchesEquipment(resource.EquipmentId)
                : docAllowed;
        }
        return Resolve(synthetic, isDeletion: true);
    }

    private KmIsolatedDevRouteDecision Resolve(bool isSynthetic, bool isDeletion)
    {
        var options = isolated.Value;
        if (!options.Enabled)
            return KmIsolatedDevRouteDecision.Primary();

        if (!TryValidateConfiguration(options, out var baseUri, out var errorCode, out var errorMessage))
            return KmIsolatedDevRouteDecision.Blocked(errorCode!, errorMessage!);

        if (!isSynthetic)
        {
            return options.BlockNonSyntheticDispatch
                ? KmIsolatedDevRouteDecision.Blocked(
                    "ISOLATED_DEV_SYNTHETIC_ONLY",
                    "Isolated KM DEV dispatch only permits explicitly authorized synthetic test data.")
                : KmIsolatedDevRouteDecision.Primary();
        }

        var isolatedHttp = httpClientFactory?.CreateClient(KmIsolatedDevHttpClient.ClientName);
        if (isDeletion)
        {
            if (string.IsNullOrWhiteSpace(options.DeletionScope))
                return KmIsolatedDevRouteDecision.Blocked(
                    "ISOLATED_DEV_DELETION_SCOPE_MISSING",
                    "Isolated KM DEV deletion scope is not configured.");
            return KmIsolatedDevRouteDecision.IsolatedDeletion(baseUri!, deletionTokens, isolatedHttp);
        }

        return KmIsolatedDevRouteDecision.IsolatedIngestion(baseUri!, ingestionTokens, isolatedHttp);
    }

    public bool TryValidateConfiguration(
        KmIsolatedDevOptions options,
        out Uri? baseUri,
        out string? errorCode,
        out string? errorMessage)
    {
        baseUri = null;
        errorCode = null;
        errorMessage = null;

        if (!TryParseRootHttpsUri(options.BaseUrl, out baseUri))
        {
            errorCode = "ISOLATED_DEV_BASE_URL_INVALID";
            errorMessage = "Isolated KM DEV BaseUrl must be a root HTTPS URI.";
            return false;
        }

        if (!string.IsNullOrWhiteSpace(options.ConnectHostOverride) &&
            !IPAddress.TryParse(options.ConnectHostOverride.Trim(), out _))
        {
            errorCode = "ISOLATED_DEV_CONNECT_HOST_INVALID";
            errorMessage = "Isolated KM DEV ConnectHostOverride must be a valid IP address.";
            return false;
        }

        if (TryParseRootHttpsUri(primaryIntegration.Value.BaseUrl, out var primaryBaseUri) &&
            Uri.Compare(baseUri, primaryBaseUri,
                UriComponents.SchemeAndServer, UriFormat.SafeUnescaped,
                StringComparison.OrdinalIgnoreCase) == 0)
        {
            errorCode = "ISOLATED_DEV_BASE_URL_CONFLICT";
            errorMessage = "Isolated KM DEV BaseUrl must not match the primary KM BaseUrl.";
            return false;
        }

        if (!string.Equals(options.ClientId, KmIntegrationAuthorization.IsolatedCsitToKmClientId,
                StringComparison.Ordinal) ||
            !string.Equals(options.Audience, KmIntegrationAuthorization.IsolatedKmAudience,
                StringComparison.Ordinal))
        {
            errorCode = "ISOLATED_DEV_IDENTITY_INVALID";
            errorMessage = "Isolated KM DEV ClientId or Audience does not match the isolated contract.";
            return false;
        }

        if (!options.IsM2MConfigured ||
            !Uri.TryCreate(options.Authority, UriKind.Absolute, out var authority) ||
            authority.Scheme != Uri.UriSchemeHttps ||
            !Uri.TryCreate(options.TokenEndpoint, UriKind.Absolute, out var tokenEndpoint) ||
            tokenEndpoint.Scheme != Uri.UriSchemeHttps ||
            !string.Equals(tokenEndpoint.Host, authority.Host, StringComparison.OrdinalIgnoreCase) ||
            tokenEndpoint.Port != authority.Port ||
            !Path.IsPathFullyQualified(options.ClientSecretFile!))
        {
            errorCode = "ISOLATED_DEV_M2M_INCOMPLETE";
            errorMessage = "Isolated KM DEV M2M configuration is incomplete or invalid.";
            return false;
        }

        if (!string.IsNullOrWhiteSpace(primaryM2M.Value.ClientSecretFile) &&
            Path.IsPathFullyQualified(primaryM2M.Value.ClientSecretFile))
        {
            var isolatedSecretPath = Path.GetFullPath(options.ClientSecretFile!);
            var primarySecretPath = Path.GetFullPath(primaryM2M.Value.ClientSecretFile);
            if (string.Equals(isolatedSecretPath, primarySecretPath, StringComparison.OrdinalIgnoreCase))
            {
                errorCode = "ISOLATED_DEV_SECRET_SHARING_FORBIDDEN";
                errorMessage = "Isolated KM DEV must not share a client secret file with primary KM.";
                return false;
            }
        }

        if (options.SyntheticFilter is null || !options.SyntheticFilter.HasValidRule())
        {
            errorCode = "ISOLATED_DEV_SYNTHETIC_FILTER_REQUIRED";
            errorMessage = "Isolated KM DEV requires explicit authorized synthetic resource IDs paired with synthetic prefixes.";
            return false;
        }

        return true;
    }

    private static bool TryParseRootHttpsUri(string? value, out Uri? uri)
    {
        if (!Uri.TryCreate(value, UriKind.Absolute, out uri) ||
            uri.Scheme != Uri.UriSchemeHttps ||
            uri.AbsolutePath != "/" ||
            !string.IsNullOrEmpty(uri.Query) ||
            !string.IsNullOrEmpty(uri.Fragment))
        {
            uri = null;
            return false;
        }
        return true;
    }
}

/// <summary>
/// Inbound resource-level isolation guard for km-csit-integration-dev-iso.
/// Legacy km-csit-integration-dev callers pass through unchanged; isolated callers
/// are restricted strictly to explicitly authorized synthetic documents and equipment.
/// </summary>
public sealed class KmIsolatedDevResourceGuard(
    IOptions<KmIsolatedDevOptions> isolated,
    IOptions<KmIntegrationAuthOptions> auth,
    KmIsolatedDevDispatchRouter router,
    IDbContextFactory<AppDbContext>? dbFactory = null)
{
    public static bool IsIsolatedCaller(ClaimsPrincipal? user) =>
        string.Equals(user?.FindFirst("client_id")?.Value,
            KmIntegrationAuthorization.IsolatedDevKmClientId,
            StringComparison.Ordinal);

    private bool TryGetAuthorizedFilter(ClaimsPrincipal? user, out KmIsolatedSyntheticFilterOptions? filter)
    {
        filter = null;
        if (!IsIsolatedCaller(user))
            return true;

        var iso = isolated.Value;
        if (!iso.Enabled || !auth.Value.AllowIsolatedClient ||
            !router.TryValidateConfiguration(iso, out _, out _, out _))
            return false;

        filter = iso.SyntheticFilter;
        return filter is not null && filter.HasValidRule();
    }

    public bool CanAccessDocument(ClaimsPrincipal? user, Guid documentId, string? fileName,
        string? equipmentId = null, Guid? alternateDocumentId = null)
    {
        if (!TryGetAuthorizedFilter(user, out var filter)) return false;
        if (filter is null) return true; // Legacy caller

        var docMatched = filter.MatchesDocument(documentId, fileName, requireFileNamePrefix: true) ||
            (alternateDocumentId is { } alt && alt != Guid.Empty &&
             filter.MatchesDocument(alt, fileName, requireFileNamePrefix: true));
        if (!docMatched) return false;

        return string.IsNullOrWhiteSpace(equipmentId) || filter.MatchesEquipment(equipmentId);
    }

    public async Task<bool> CanAccessV2DocumentCallbackAsync(ClaimsPrincipal? user,
        Guid eventId, Guid csitJobId, Guid documentId, string? sourceType, Guid sourceEntityId,
        CancellationToken cancellationToken)
    {
        if (!TryGetAuthorizedFilter(user, out var filter)) return false;
        if (filter is null) return true;
        if (dbFactory is null) return false;

        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        var outbox = await db.KmIntegrationOutbox.AsNoTracking()
            .SingleOrDefaultAsync(x =>
                (csitJobId != Guid.Empty && x.Id == csitJobId) ||
                (eventId != Guid.Empty && x.EventId == eventId),
                cancellationToken);
        if (outbox is null || outbox.DocumentId != documentId) return false;
        if (!filter.MatchesDocument(documentId, outbox.FileName, requireFileNamePrefix: true))
            return false;

        if (string.Equals(sourceType, KmAnalysisSourceTypes.EquipmentAttachment, StringComparison.Ordinal))
        {
            var apparatusId = await db.ApparatusFiles.AsNoTracking()
                .Where(x => x.Id == sourceEntityId)
                .Select(x => x.ApparatusId)
                .SingleOrDefaultAsync(cancellationToken);
            if (!filter.MatchesEquipment(apparatusId)) return false;
        }
        return true;
    }

    public async Task<bool> CanAccessMetadataChangeCallbackAsync(ClaimsPrincipal? user,
        Guid changeId, CancellationToken cancellationToken)
    {
        if (!TryGetAuthorizedFilter(user, out var filter)) return false;
        if (filter is null) return true;
        if (dbFactory is null || changeId == Guid.Empty) return false;

        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        var change = await db.KmMetadataChanges.AsNoTracking()
            .SingleOrDefaultAsync(x => x.ChangeId == changeId, cancellationToken);
        if (change is null) return false;
        if (!filter.MatchesDocument(change.DocumentId, null, requireFileNamePrefix: false))
            return false;

        if (string.Equals(change.SourceType, KmAnalysisSourceTypes.EquipmentAttachment, StringComparison.Ordinal))
        {
            var file = await db.ApparatusFiles.AsNoTracking()
                .Where(x => x.Id == change.SourceEntityId)
                .Select(x => new { x.ApparatusId, Name = x.OriginalFileName ?? x.FileName })
                .SingleOrDefaultAsync(cancellationToken);
            if (file is null || !filter.MatchesEquipment(file.ApparatusId) ||
                !filter.MatchesDocument(change.DocumentId, file.Name, requireFileNamePrefix: true))
                return false;
        }
        return true;
    }

    public async Task<bool> CanAccessEquipmentAggregateCallbackAsync(ClaimsPrincipal? user,
        EquipmentAggregateAnalysisCallback? callback, CancellationToken cancellationToken)
    {
        if (!TryGetAuthorizedFilter(user, out var filter)) return false;
        if (filter is null) return true;
        if (callback is null || dbFactory is null || !filter.MatchesEquipment(callback.ApparatusId))
            return false;

        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        var req = await db.EquipmentAggregateAnalysisRequests.AsNoTracking()
            .SingleOrDefaultAsync(x => x.Id == callback.RequestId, cancellationToken);
        if (req is null || !filter.MatchesEquipment(req.ApparatusId)) return false;

        var docs = JsonSerializer.Deserialize<List<EquipmentAggregateSourceDocument>>(
            req.SourceDocumentsJson, new JsonSerializerOptions(JsonSerializerDefaults.Web));
        return docs is { Count: > 0 } &&
            docs.All(d => filter.MatchesDocument(d.FileId, d.FileName, requireFileNamePrefix: true));
    }

    public async Task<bool> CanAccessV1DeletionCallbackAsync(ClaimsPrincipal? user,
        KmDeletionCallback? callback, CancellationToken cancellationToken)
    {
        if (!TryGetAuthorizedFilter(user, out var filter)) return false;
        if (filter is null) return true;
        if (callback?.Resource is null) return false;

        var docId = callback.Resource.DocumentFileId ?? callback.Resource.DocumentId;
        if (!filter.MatchesDocument(docId, null, requireFileNamePrefix: false))
            return false;

        if (dbFactory is null) return true;
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        if (callback.Resource.SourceType == "DocumentLibraryFile" && callback.Resource.DocumentFileId is { } dfId)
        {
            var name = await db.DocumentLibraryFiles.AsNoTracking()
                .Where(x => x.Id == dfId)
                .Select(x => x.OriginalFileName)
                .SingleOrDefaultAsync(cancellationToken);
            return name is null || filter.MatchesDocument(dfId, name, requireFileNamePrefix: true);
        }
        return true;
    }

    public bool CanAccessV2DeletionCallback(ClaimsPrincipal? user, KmDocumentDeletionV2Callback? callback)
    {
        if (!TryGetAuthorizedFilter(user, out var filter)) return false;
        if (filter is null) return true;
        if (callback?.Resource is null) return false;

        var docAllowed = filter.MatchesDocument(callback.Resource.DocumentId, null, requireFileNamePrefix: false);
        if (!docAllowed) return false;
        return string.IsNullOrWhiteSpace(callback.Resource.EquipmentId) ||
            filter.MatchesEquipment(callback.Resource.EquipmentId);
    }
}
