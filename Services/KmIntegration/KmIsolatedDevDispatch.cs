using Microsoft.Extensions.Options;

namespace SIT.DepartmentSystem.Web.Services.KmIntegration;

public sealed class KmIsolatedDevOptions
{
    public const string SectionName = "KmIsolatedDev";

    public bool Enabled { get; set; }
    public bool BlockNonSyntheticDispatch { get; set; }
    public string? BaseUrl { get; set; }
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

        return filePrefixes.Length > 0 || equipmentPrefixes.Length > 0 ||
            docIds.Length > 0 || eqIds.Length > 0;
    }

    public bool MatchesDocument(Guid? documentId, string? fileName)
    {
        if (documentId is { } id && id != Guid.Empty &&
            (AllowedDocumentIds ?? []).Contains(id))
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

        if ((AllowedEquipmentIds ?? []).Any(id =>
                string.Equals(id?.Trim(), trimmed, StringComparison.OrdinalIgnoreCase)))
            return true;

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
    string? ErrorCode,
    string? ErrorMessage)
{
    public static KmIsolatedDevRouteDecision Primary() =>
        new(KmIsolatedDevTargetKind.Primary, null, null, null, null, null);

    public static KmIsolatedDevRouteDecision IsolatedIngestion(
        Uri baseUri, IKmIntegrationAccessTokenProvider tokens) =>
        new(KmIsolatedDevTargetKind.IsolatedDev, baseUri, tokens, null, null, null);

    public static KmIsolatedDevRouteDecision IsolatedDeletion(
        Uri baseUri, IKmDeletionAccessTokenProvider tokens) =>
        new(KmIsolatedDevTargetKind.IsolatedDev, baseUri, null, tokens, null, null);

    public static KmIsolatedDevRouteDecision Blocked(string errorCode, string errorMessage) =>
        new(KmIsolatedDevTargetKind.Blocked, null, null, null, errorCode, errorMessage);
}

public sealed class KmIsolatedDevDispatchRouter(
    IOptions<KmIsolatedDevOptions> isolated,
    IOptions<KmIntegrationOptions> primaryIntegration,
    IOptions<KmIntegrationM2MOptions> primaryM2M,
    IKmIsolatedDevAccessTokenProvider ingestionTokens,
    IKmIsolatedDevDeletionAccessTokenProvider deletionTokens)
{
    public KmIsolatedDevRouteDecision ResolveIngestion(KmIngestionRequest request) =>
        Resolve(isSynthetic: request is not null &&
            (isolated.Value.SyntheticFilter ?? new()).MatchesDocument(
                request.DocumentId, request.Document?.FileName),
            isDeletion: false);

    public KmIsolatedDevRouteDecision ResolveDocumentLibrary(DocumentLibraryIngestionRequest request) =>
        Resolve(isSynthetic: request is not null &&
            (isolated.Value.SyntheticFilter ?? new()).MatchesDocument(
                request.DocumentFileId, request.File?.OriginalFileName),
            isDeletion: false);

    public KmIsolatedDevRouteDecision ResolveDocumentJobV2(KmV2DocumentJobRequest request)
    {
        var filter = isolated.Value.SyntheticFilter ?? new();
        var synthetic = false;
        if (request is not null)
        {
            var docMatch = filter.MatchesDocument(request.Document?.Id, request.Document?.OriginalFileName);
            synthetic = !string.IsNullOrWhiteSpace(request.Source?.EquipmentId)
                ? docMatch && filter.MatchesEquipment(request.Source.EquipmentId)
                : docMatch;
        }
        return Resolve(synthetic, isDeletion: false);
    }

    public KmIsolatedDevRouteDecision ResolveMetadataChange(KmMetadataChangeRequest request)
    {
        var filter = isolated.Value.SyntheticFilter ?? new();
        var synthetic = request is not null &&
            (filter.MatchesDocument(request.DocumentId, request.Attributes?.DisplayName) ||
             filter.MatchesDocument(request.SourceEntityId, null));
        return Resolve(synthetic, isDeletion: false);
    }

    public KmIsolatedDevRouteDecision ResolveEquipmentAggregate(
        EquipmentAggregateAnalysisRequestContract request)
    {
        var filter = isolated.Value.SyntheticFilter ?? new();
        var synthetic = request is not null &&
            filter.MatchesEquipment(request.ApparatusId) &&
            request.Documents is { Count: > 0 } &&
            request.Documents.All(d => filter.MatchesDocument(d.FileId, d.FileName));
        return Resolve(synthetic, isDeletion: false);
    }

    public KmIsolatedDevRouteDecision ResolveDeletionV1(KmDeletionRequest request)
    {
        var filter = isolated.Value.SyntheticFilter ?? new();
        var documentId = request?.Resource?.DocumentFileId ?? request?.Resource?.DocumentId;
        var synthetic = documentId is { } id && filter.MatchesDocument(id, null);
        return Resolve(synthetic, isDeletion: true);
    }

    public KmIsolatedDevRouteDecision ResolveDeletionV2(KmDocumentDeletionV2Request request)
    {
        var filter = isolated.Value.SyntheticFilter ?? new();
        var synthetic = false;
        if (request?.Resource is { } resource)
        {
            if (!string.IsNullOrWhiteSpace(resource.EquipmentId))
            {
                var docFilterEnforced = (filter.AllowedDocumentIds ?? []).Length > 0;
                synthetic = filter.MatchesEquipment(resource.EquipmentId) &&
                    (!docFilterEnforced || filter.MatchesDocument(resource.DocumentId, null));
            }
            else
            {
                synthetic = filter.MatchesDocument(resource.DocumentId, null);
            }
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
                    "Isolated KM DEV dispatch only permits explicitly identified synthetic test data.")
                : KmIsolatedDevRouteDecision.Primary();
        }

        if (isDeletion)
        {
            if (string.IsNullOrWhiteSpace(options.DeletionScope))
                return KmIsolatedDevRouteDecision.Blocked(
                    "ISOLATED_DEV_DELETION_SCOPE_MISSING",
                    "Isolated KM DEV deletion scope is not configured.");
            return KmIsolatedDevRouteDecision.IsolatedDeletion(baseUri!, deletionTokens);
        }

        return KmIsolatedDevRouteDecision.IsolatedIngestion(baseUri!, ingestionTokens);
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
            errorMessage = "Isolated KM DEV requires at least one valid synthetic data filter rule.";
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
