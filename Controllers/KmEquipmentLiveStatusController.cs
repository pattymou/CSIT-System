using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using SIT.DepartmentSystem.Web.Services.KmIntegration;

namespace SIT.DepartmentSystem.Web.Controllers;

[ApiController]
[Route("api/integrations/km/v2/equipment")]
[Authorize(Policy = KmIntegrationAuthorization.DocumentReadPolicy)]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class KmEquipmentLiveStatusController(
    KmEquipmentLiveStatusService service,
    KmEquipmentSearchService search) : ControllerBase
{
    [HttpGet("search")]
    public async Task<IActionResult> Search([FromQuery] Guid subject, [FromQuery] string? q,
        [FromQuery] int page = 1, [FromQuery] int pageSize = 20,
        CancellationToken cancellationToken = default)
    {
        Response.Headers.CacheControl = "no-store";
        var term = q?.Trim();
        if (subject == Guid.Empty || term is null || term.Length is < 2 or > 100 ||
            page is < 1 or > 100 || pageSize is < 1 or > 50)
            return BadRequest(new { error = "invalid_request" });
        var (outcome, result) = await search.SearchAsync(subject, term, page, pageSize,
            cancellationToken);
        return outcome switch
        {
            KmAuthorityLookupOutcome.Denied => StatusCode(StatusCodes.Status403Forbidden,
                new { error = "km_access_denied" }),
            KmAuthorityLookupOutcome.Unavailable => StatusCode(StatusCodes.Status503ServiceUnavailable,
                new { error = "authority_unavailable", status = "unable_to_confirm" }),
            _ => Ok(result)
        };
    }

    [HttpGet("{equipmentId}/live-status")]
    public async Task<IActionResult> Get(string equipmentId, [FromQuery] Guid subject,
        CancellationToken cancellationToken)
    {
        Response.Headers.CacheControl = "no-store";
        if (subject == Guid.Empty || string.IsNullOrWhiteSpace(equipmentId) || equipmentId.Length > 100)
            return BadRequest(new { error = "invalid_request" });
        var (outcome, equipment) = await service.GetAsync(subject, equipmentId, cancellationToken);
        return outcome switch
        {
            KmAuthorityLookupOutcome.Denied => StatusCode(StatusCodes.Status403Forbidden,
                new { error = "km_access_denied" }),
            KmAuthorityLookupOutcome.Unavailable => StatusCode(StatusCodes.Status503ServiceUnavailable,
                new { error = "authority_unavailable", status = "unable_to_confirm" }),
            _ when equipment is null => NotFound(new { error = "equipment_not_found" }),
            _ when equipment is KmEquipmentLiveStatusInternal internalStatus => Ok(internalStatus),
            _ => Ok(equipment)
        };
    }
}
