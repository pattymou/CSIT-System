using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Options;

namespace SIT.DepartmentSystem.Web.Services.KmIntegration;

public interface IKmIntegrationClient
{
    Task<KmDeliveryResult> SubmitAsync(KmIngestionRequest request, CancellationToken cancellationToken);
    Task<KmDeliveryResult> SubmitDocumentLibraryAsync(
        DocumentLibraryIngestionRequest request,
        CancellationToken cancellationToken) =>
        Task.FromResult(KmDeliveryResult.Failure(false, "UNSUPPORTED", "Document library delivery is unavailable."));
    Task<KmDeliveryResult> SubmitDocumentJobAsync(
        KmV2DocumentJobRequest request,
        CancellationToken cancellationToken) =>
        Task.FromResult(KmDeliveryResult.Failure(false, "UNSUPPORTED",
            "KM v2 document delivery is unavailable."));
    Task<KmDeliveryResult> SubmitSingleDocumentJobAsync(
        KmV2DocumentJobRequest request,
        CancellationToken cancellationToken) =>
        SubmitDocumentJobAsync(request, cancellationToken);
    Task<KmMetadataChangeDeliveryResult> SubmitMetadataChangeAsync(
        KmMetadataChangeRequest request, CancellationToken cancellationToken) =>
        Task.FromResult(KmMetadataChangeDeliveryResult.Failure(false, "UNSUPPORTED",
            "KM metadata change delivery is unavailable."));
    Task<KmDeliveryResult> SubmitEquipmentAggregateAnalysisAsync(
        EquipmentAggregateAnalysisRequestContract request, CancellationToken cancellationToken) =>
        Task.FromResult(KmDeliveryResult.Failure(false, "UNSUPPORTED",
            "KM equipment aggregate analysis delivery is unavailable."));
}

public interface IKmIntegrationAccessTokenProvider
{
    Task<string> GetAccessTokenAsync(CancellationToken cancellationToken);
}

// Replaced by the service-to-service Client Credentials foundation when it is delivered.
public sealed class UnavailableKmIntegrationAccessTokenProvider : IKmIntegrationAccessTokenProvider
{
    public Task<string> GetAccessTokenAsync(CancellationToken cancellationToken) =>
        throw new InvalidOperationException("KM Client Credentials foundation is not configured.");
}

public sealed class KmIntegrationClient(
    HttpClient http,
    IOptions<KmIntegrationOptions> configured,
    IKmIntegrationAccessTokenProvider tokens,
    KmIsolatedDevDispatchRouter? isolatedDev = null) : IKmIntegrationClient
{
    public const string IngestionPath = "/api/integrations/csit/v1/ingestion-jobs";
    public const string DocumentLibraryIngestionPath = "/api/integrations/csit/v1/document-library/jobs";
    public const string DocumentJobV2Path = "/api/integrations/csit/v2/document-jobs";
    public const string MetadataChangeV2Path = "/api/integrations/csit/v2/document-metadata-changes";
    public const string EquipmentAggregateAnalysisPath =
        "/api/integrations/csit/v1/equipment-aggregate-analyses";

    public async Task<KmDeliveryResult> SubmitAsync(KmIngestionRequest request, CancellationToken cancellationToken)
    {
        var options = configured.Value;
        if (!options.Enabled)
            return KmDeliveryResult.Failure(false, "DISABLED", "KM integration is disabled.");
        var route = isolatedDev?.ResolveIngestion(request) ?? KmIsolatedDevRouteDecision.Primary();
        if (route.Kind == KmIsolatedDevTargetKind.Blocked)
            return KmDeliveryResult.Failure(false, route.ErrorCode!, route.ErrorMessage!);
        Uri? baseUri;
        IKmIntegrationAccessTokenProvider tokenProvider;
        HttpClient targetHttp;
        if (route.Kind == KmIsolatedDevTargetKind.IsolatedDev)
        {
            if (options.TimeoutSeconds <= 0)
                return KmDeliveryResult.Failure(false, "CONFIGURATION", "KM integration configuration is incomplete.");
            baseUri = route.BaseUri;
            tokenProvider = route.IngestionTokenProvider!;
            targetHttp = route.HttpClient ?? http;
        }
        else
        {
            if (!Uri.TryCreate(options.BaseUrl, UriKind.Absolute, out baseUri) ||
                baseUri.Scheme != Uri.UriSchemeHttps || baseUri.AbsolutePath != "/" ||
                !string.IsNullOrEmpty(baseUri.Query) ||
                !string.IsNullOrEmpty(baseUri.Fragment) || options.TimeoutSeconds <= 0)
                return KmDeliveryResult.Failure(false, "CONFIGURATION", "KM integration configuration is incomplete.");
            tokenProvider = tokens;
            targetHttp = http;
        }

        string accessToken;
        try { accessToken = await tokenProvider.GetAccessTokenAsync(cancellationToken); }
        catch (Exception) when (!cancellationToken.IsCancellationRequested)
        {
            return KmDeliveryResult.Failure(false, "AUTH_NOT_CONFIGURED", "KM Client Credentials is unavailable.");
        }
        if (string.IsNullOrWhiteSpace(accessToken))
            return KmDeliveryResult.Failure(false, "AUTH_NOT_CONFIGURED", "KM Client Credentials is unavailable.");

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(options.TimeoutSeconds));
        using var message = new HttpRequestMessage(HttpMethod.Post, new Uri(baseUri!, IngestionPath))
        {
            Content = JsonContent.Create(request)
        };
        message.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        message.Headers.Add("Idempotency-Key", request.EventId.ToString("D"));
        try
        {
            using var response = await targetHttp.SendAsync(message, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
            if (response.StatusCode == HttpStatusCode.Accepted)
            {
                KmIngestionResponse? payload;
                try { payload = await response.Content.ReadFromJsonAsync<KmIngestionResponse>(timeout.Token); }
                catch (Exception) when (!cancellationToken.IsCancellationRequested)
                {
                    return KmDeliveryResult.Failure(false, "INVALID_RESPONSE", "KM 202 response is invalid.");
                }
                if (payload is null || string.IsNullOrWhiteSpace(payload.JobId) ||
                    string.IsNullOrWhiteSpace(payload.Status) || payload.SourceSystem != request.SourceSystem ||
                    payload.DocumentId != request.DocumentId || payload.Version != request.Version)
                    return KmDeliveryResult.Failure(false, "INVALID_RESPONSE", "KM 202 response does not match the event.");
                return KmDeliveryResult.Success(payload.JobId);
            }
            var retryable = (int)response.StatusCode >= 500 ||
                response.StatusCode is HttpStatusCode.TooManyRequests or HttpStatusCode.RequestTimeout;
            return KmDeliveryResult.Failure(retryable, "HTTP_" + (int)response.StatusCode,
                retryable ? "KM is temporarily unavailable." : "KM rejected the ingestion request.");
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return KmDeliveryResult.Failure(true, "TIMEOUT", "KM ingestion request timed out.");
        }
        catch (HttpRequestException)
        {
            return KmDeliveryResult.Failure(true, "CONNECTION", "KM ingestion connection failed.");
        }
    }

    public async Task<KmDeliveryResult> SubmitDocumentLibraryAsync(
        DocumentLibraryIngestionRequest request,
        CancellationToken cancellationToken)
    {
        var options = configured.Value;
        if (!options.Enabled)
            return KmDeliveryResult.Failure(false, "DISABLED", "KM integration is disabled.");
        if (!TryResolveTarget(options, isolatedDev?.ResolveDocumentLibrary(request),
                out var baseUri, out var tokenProvider, out var targetHttp, out var failure))
            return failure!;

        string accessToken;
        try { accessToken = await tokenProvider!.GetAccessTokenAsync(cancellationToken); }
        catch (Exception) when (!cancellationToken.IsCancellationRequested)
        {
            return KmDeliveryResult.Failure(false, "AUTH_NOT_CONFIGURED", "KM Client Credentials is unavailable.");
        }
        if (string.IsNullOrWhiteSpace(accessToken))
            return KmDeliveryResult.Failure(false, "AUTH_NOT_CONFIGURED", "KM Client Credentials is unavailable.");

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(options.TimeoutSeconds));
        using var message = new HttpRequestMessage(HttpMethod.Post,
            new Uri(baseUri!, DocumentLibraryIngestionPath))
        {
            Content = JsonContent.Create(request)
        };
        message.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        message.Headers.Add("Idempotency-Key", request.CsitJobId.ToString("D"));
        try
        {
            using var response = await targetHttp!.SendAsync(message, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
            if (response.StatusCode == HttpStatusCode.Accepted)
            {
                DocumentLibraryIngestionResponse? payload;
                try
                {
                    payload = await response.Content.ReadFromJsonAsync<DocumentLibraryIngestionResponse>(timeout.Token);
                }
                catch (Exception) when (!cancellationToken.IsCancellationRequested)
                {
                    return KmDeliveryResult.Failure(false, "INVALID_RESPONSE", "KM 202 response is invalid.");
                }
                if (payload is null || payload.CsitJobId != request.CsitJobId ||
                    string.IsNullOrWhiteSpace(payload.KmJobId) || payload.Status != "Accepted")
                    return KmDeliveryResult.Failure(false, "INVALID_RESPONSE",
                        "KM 202 response does not match the document library job.");
                return KmDeliveryResult.Success(payload.KmJobId);
            }
            var retryable = (int)response.StatusCode >= 500 ||
                response.StatusCode is HttpStatusCode.TooManyRequests or HttpStatusCode.RequestTimeout;
            return KmDeliveryResult.Failure(retryable, "HTTP_" + (int)response.StatusCode,
                retryable ? "KM is temporarily unavailable." : "KM rejected the document library job.");
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return KmDeliveryResult.Failure(true, "TIMEOUT", "KM document library request timed out.");
        }
        catch (HttpRequestException)
        {
            return KmDeliveryResult.Failure(true, "CONNECTION", "KM document library connection failed.");
        }
    }

    public async Task<KmDeliveryResult> SubmitDocumentJobAsync(
        KmV2DocumentJobRequest request,
        CancellationToken cancellationToken)
        => await SubmitDocumentJobCoreAsync(request, cancellationToken, requireEnabled: true);

    public async Task<KmDeliveryResult> SubmitSingleDocumentJobAsync(
        KmV2DocumentJobRequest request,
        CancellationToken cancellationToken)
        => await SubmitDocumentJobCoreAsync(request, cancellationToken, requireEnabled: false);

    private async Task<KmDeliveryResult> SubmitDocumentJobCoreAsync(
        KmV2DocumentJobRequest request,
        CancellationToken cancellationToken,
        bool requireEnabled)
    {
        var options = configured.Value;
        if (requireEnabled && !options.Enabled)
            return KmDeliveryResult.Failure(false, "DISABLED", "KM integration is disabled.");
        if (!TryResolveTarget(options, isolatedDev?.ResolveDocumentJobV2(request),
                out var baseUri, out var tokenProvider, out var targetHttp, out var failure))
            return failure!;

        string accessToken;
        try { accessToken = await tokenProvider!.GetAccessTokenAsync(cancellationToken); }
        catch (Exception) when (!cancellationToken.IsCancellationRequested)
        {
            return KmDeliveryResult.Failure(false, "AUTH_NOT_CONFIGURED", "KM Client Credentials is unavailable.");
        }
        if (string.IsNullOrWhiteSpace(accessToken))
            return KmDeliveryResult.Failure(false, "AUTH_NOT_CONFIGURED", "KM Client Credentials is unavailable.");

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(options.TimeoutSeconds));
        using var message = new HttpRequestMessage(HttpMethod.Post,
            new Uri(baseUri!, DocumentJobV2Path))
        {
            Content = JsonContent.Create(request)
        };
        message.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        message.Headers.Add("Idempotency-Key", request.EventId.ToString("D"));
        try
        {
            using var response = await targetHttp!.SendAsync(message,
                HttpCompletionOption.ResponseHeadersRead, timeout.Token);
            if (response.StatusCode == HttpStatusCode.Accepted)
            {
                KmV2DocumentJobAcceptedResponse? payload;
                try
                {
                    payload = await response.Content.ReadFromJsonAsync<KmV2DocumentJobAcceptedResponse>(
                        timeout.Token);
                }
                catch (Exception) when (!cancellationToken.IsCancellationRequested)
                {
                    return KmDeliveryResult.Failure(false, "INVALID_RESPONSE", "KM 202 response is invalid.");
                }
                if (payload is null || payload.EventId != request.EventId ||
                    payload.CsitJobId != request.CsitJobId ||
                    string.IsNullOrWhiteSpace(payload.KmJobId) || payload.Status != "Accepted")
                    return KmDeliveryResult.Failure(false, "INVALID_RESPONSE",
                        "KM 202 response does not match the document job.");
                return KmDeliveryResult.Success(payload.KmJobId);
            }
            var retryable = (int)response.StatusCode >= 500 ||
                response.StatusCode is HttpStatusCode.TooManyRequests or HttpStatusCode.RequestTimeout;
            var safeReason = retryable ? null : await ReadSafeRejectionReasonAsync(
                response.Content, timeout.Token);
            var messageText = retryable
                ? "KM is temporarily unavailable."
                : $"KM rejected the document job (HTTP {(int)response.StatusCode})" +
                  (string.IsNullOrWhiteSpace(safeReason) ? "." : $": {safeReason}");
            return KmDeliveryResult.Failure(retryable, "HTTP_" + (int)response.StatusCode,
                messageText);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return KmDeliveryResult.Failure(true, "TIMEOUT", "KM document job request timed out.");
        }
        catch (HttpRequestException)
        {
            return KmDeliveryResult.Failure(true, "CONNECTION", "KM document job connection failed.");
        }
    }

    private static async Task<string?> ReadSafeRejectionReasonAsync(
        HttpContent content, CancellationToken cancellationToken)
    {
        string body;
        try { body = await content.ReadAsStringAsync(cancellationToken); }
        catch (Exception) when (!cancellationToken.IsCancellationRequested) { return null; }
        if (string.IsNullOrWhiteSpace(body)) return null;
        body = body.Length > 16_384 ? body[..16_384] : body;
        var values = new List<string>();
        try
        {
            using var json = JsonDocument.Parse(body);
            CollectSafeReasons(json.RootElement, values);
        }
        catch (JsonException)
        {
            if (!body.TrimStart().StartsWith('<')) values.Add(body);
        }
        var reason = string.Join("; ", values.Where(x => !string.IsNullOrWhiteSpace(x))
            .Select(x => x.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).Take(4));
        if (string.IsNullOrWhiteSpace(reason)) return null;
        reason = Regex.Replace(reason, @"(?i)bearer\s+\S+", "Bearer [redacted]");
        reason = Regex.Replace(reason,
            @"(?i)(authorization|token|secret|password|client_secret)\s*[:=]\s*[^,;\s]+",
            "$1=[redacted]");
        reason = new string(reason.Where(c => !char.IsControl(c)).Take(360).ToArray());
        return string.IsNullOrWhiteSpace(reason) ? null : reason;
    }

    private static void CollectSafeReasons(JsonElement value, List<string> values)
    {
        if (values.Count >= 4) return;
        if (value.ValueKind == JsonValueKind.String)
        {
            values.Add(value.GetString() ?? string.Empty);
            return;
        }
        if (value.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in value.EnumerateArray()) CollectSafeReasons(item, values);
            return;
        }
        if (value.ValueKind != JsonValueKind.Object) return;
        foreach (var property in value.EnumerateObject().Where(x =>
                     x.NameEquals("detail") || x.NameEquals("message") || x.NameEquals("msg") ||
                     x.NameEquals("error") || x.NameEquals("errors") || x.NameEquals("title") ||
                     x.NameEquals("code") || x.NameEquals("field") || x.NameEquals("type") ||
                     x.NameEquals("expected")))
            CollectSafeReasons(property.Value, values);
    }

    public async Task<KmDeliveryResult> SubmitEquipmentAggregateAnalysisAsync(
        EquipmentAggregateAnalysisRequestContract request, CancellationToken cancellationToken)
    {
        var options = configured.Value;
        if (!options.Enabled)
            return KmDeliveryResult.Failure(false, "DISABLED", "KM integration is disabled.");
        if (!TryResolveTarget(options, isolatedDev?.ResolveEquipmentAggregate(request),
                out var baseUri, out var tokenProvider, out var targetHttp, out var failure))
            return failure!;
        string accessToken;
        try { accessToken = await tokenProvider!.GetAccessTokenAsync(cancellationToken); }
        catch (Exception) when (!cancellationToken.IsCancellationRequested)
        {
            return KmDeliveryResult.Failure(false, "AUTH_NOT_CONFIGURED",
                "KM Client Credentials is unavailable.");
        }
        if (string.IsNullOrWhiteSpace(accessToken))
            return KmDeliveryResult.Failure(false, "AUTH_NOT_CONFIGURED",
                "KM Client Credentials is unavailable.");

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(options.TimeoutSeconds));
        using var message = new HttpRequestMessage(HttpMethod.Post,
            new Uri(baseUri!, EquipmentAggregateAnalysisPath)) { Content = JsonContent.Create(request) };
        message.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        message.Headers.Add("Idempotency-Key", request.RequestId.ToString("D"));
        try
        {
            using var response = await targetHttp!.SendAsync(message, HttpCompletionOption.ResponseHeadersRead,
                timeout.Token);
            if (response.StatusCode == HttpStatusCode.Accepted)
            {
                EquipmentAggregateAnalysisAccepted? payload;
                try
                {
                    payload = await response.Content.ReadFromJsonAsync<EquipmentAggregateAnalysisAccepted>(
                        timeout.Token);
                }
                catch (Exception) when (!cancellationToken.IsCancellationRequested)
                {
                    return KmDeliveryResult.Failure(false, "INVALID_RESPONSE",
                        "KM aggregate analysis 202 response is invalid.");
                }
                if (payload is null || payload.RequestId != request.RequestId ||
                    string.IsNullOrWhiteSpace(payload.KmJobId) || payload.Status != "Accepted")
                    return KmDeliveryResult.Failure(false, "INVALID_RESPONSE",
                        "KM aggregate analysis 202 response does not match the request.");
                return KmDeliveryResult.Success(payload.KmJobId);
            }

            var safeReason = await ReadSafeRejectionReasonAsync(response.Content, timeout.Token);
            if (response.StatusCode == HttpStatusCode.ServiceUnavailable &&
                safeReason?.Contains("aggregate analysis disabled", StringComparison.OrdinalIgnoreCase) == true)
                return KmDeliveryResult.Failure(true, "KM_FEATURE_DISABLED",
                    "KM equipment aggregate analysis is temporarily disabled.");
            var retryable = (int)response.StatusCode >= 500 ||
                response.StatusCode is HttpStatusCode.TooManyRequests or HttpStatusCode.RequestTimeout;
            return KmDeliveryResult.Failure(retryable, "HTTP_" + (int)response.StatusCode,
                retryable ? "KM is temporarily unavailable." :
                $"KM rejected the aggregate analysis request (HTTP {(int)response.StatusCode}).");
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return KmDeliveryResult.Failure(true, "TIMEOUT",
                "KM aggregate analysis request timed out.");
        }
        catch (HttpRequestException)
        {
            return KmDeliveryResult.Failure(true, "CONNECTION",
                "KM aggregate analysis connection failed.");
        }
    }

    public async Task<KmMetadataChangeDeliveryResult> SubmitMetadataChangeAsync(
        KmMetadataChangeRequest request, CancellationToken cancellationToken)
    {
        var options = configured.Value;
        if (!options.Enabled)
            return KmMetadataChangeDeliveryResult.Failure(false, "DISABLED", "KM integration is disabled.");
        if (!TryResolveTarget(options, isolatedDev?.ResolveMetadataChange(request),
                out var baseUri, out var tokenProvider, out var targetHttp, out var failure))
            return KmMetadataChangeDeliveryResult.Failure(
                false, failure!.ErrorCode!, failure.ErrorMessage!);
        string accessToken;
        try { accessToken = await tokenProvider!.GetAccessTokenAsync(cancellationToken); }
        catch (Exception) when (!cancellationToken.IsCancellationRequested)
        {
            return KmMetadataChangeDeliveryResult.Failure(false, "AUTH_NOT_CONFIGURED",
                "KM Client Credentials is unavailable.");
        }
        if (string.IsNullOrWhiteSpace(accessToken))
            return KmMetadataChangeDeliveryResult.Failure(false, "AUTH_NOT_CONFIGURED",
                "KM Client Credentials is unavailable.");

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(options.TimeoutSeconds));
        using var message = new HttpRequestMessage(HttpMethod.Post,
            new Uri(baseUri!, MetadataChangeV2Path)) { Content = JsonContent.Create(request) };
        message.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        message.Headers.Add("Idempotency-Key", request.ChangeId.ToString("D"));
        try
        {
            using var response = await targetHttp!.SendAsync(message, HttpCompletionOption.ResponseHeadersRead,
                timeout.Token);
            if (response.StatusCode == HttpStatusCode.Accepted)
            {
                KmMetadataChangeAccepted? payload;
                try { payload = await response.Content.ReadFromJsonAsync<KmMetadataChangeAccepted>(timeout.Token); }
                catch (Exception) when (!cancellationToken.IsCancellationRequested)
                {
                    return KmMetadataChangeDeliveryResult.Failure(false, "INVALID_RESPONSE",
                        "KM 202 response is invalid.");
                }
                if (payload is null || payload.ChangeId != request.ChangeId ||
                    string.IsNullOrWhiteSpace(payload.KmChangeJobId) || payload.Status != "Accepted")
                    return KmMetadataChangeDeliveryResult.Failure(false, "INVALID_RESPONSE",
                        "KM 202 response does not match the metadata change.");
                return KmMetadataChangeDeliveryResult.Success(payload.KmChangeJobId);
            }
            var retryable = (int)response.StatusCode >= 500 ||
                response.StatusCode is HttpStatusCode.TooManyRequests or HttpStatusCode.RequestTimeout;
            return KmMetadataChangeDeliveryResult.Failure(retryable, "HTTP_" + (int)response.StatusCode,
                retryable ? "KM is temporarily unavailable." : "KM rejected the metadata change.");
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return KmMetadataChangeDeliveryResult.Failure(true, "TIMEOUT",
                "KM metadata change request timed out.");
        }
        catch (HttpRequestException)
        {
            return KmMetadataChangeDeliveryResult.Failure(true, "CONNECTION",
                "KM metadata change connection failed.");
        }
    }

    private bool TryResolveTarget(
        KmIntegrationOptions options,
        KmIsolatedDevRouteDecision? route,
        out Uri? baseUri,
        out IKmIntegrationAccessTokenProvider? tokenProvider,
        out HttpClient? targetHttp,
        out KmDeliveryResult? failure)
    {
        var decision = route ?? KmIsolatedDevRouteDecision.Primary();
        if (decision.Kind == KmIsolatedDevTargetKind.Blocked)
        {
            baseUri = null;
            tokenProvider = null;
            targetHttp = null;
            failure = KmDeliveryResult.Failure(false, decision.ErrorCode!, decision.ErrorMessage!);
            return false;
        }
        if (decision.Kind == KmIsolatedDevTargetKind.IsolatedDev)
        {
            if (options.TimeoutSeconds <= 0)
            {
                baseUri = null;
                tokenProvider = null;
                targetHttp = null;
                failure = KmDeliveryResult.Failure(false, "CONFIGURATION",
                    "KM integration configuration is incomplete.");
                return false;
            }
            baseUri = decision.BaseUri;
            tokenProvider = decision.IngestionTokenProvider;
            targetHttp = decision.HttpClient ?? http;
            failure = null;
            return true;
        }
        if (!TryGetBaseUri(options, out baseUri))
        {
            tokenProvider = null;
            targetHttp = null;
            failure = KmDeliveryResult.Failure(false, "CONFIGURATION",
                "KM integration configuration is incomplete.");
            return false;
        }
        tokenProvider = tokens;
        targetHttp = http;
        failure = null;
        return true;
    }

    private static bool TryGetBaseUri(KmIntegrationOptions options, out Uri? baseUri)
    {
        if (!Uri.TryCreate(options.BaseUrl, UriKind.Absolute, out baseUri) ||
            baseUri.Scheme != Uri.UriSchemeHttps || baseUri.AbsolutePath != "/" ||
            !string.IsNullOrEmpty(baseUri.Query) || !string.IsNullOrEmpty(baseUri.Fragment) ||
            options.TimeoutSeconds <= 0)
        {
            baseUri = null;
            return false;
        }
        return true;
    }
}
