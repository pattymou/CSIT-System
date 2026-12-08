using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using SIT.DepartmentSystem.Web.Services.KmIntegration;

namespace SIT.DepartmentSystem.Web.Controllers;

[ApiController]
[Route("api/integrations/km/v2/equipment")]
[Authorize(Policy = KmIntegrationAuthorization.DocumentReadPolicy)]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class KmEquipmentLiveStatusController(
    KmEquipmentLiveStatusService service) : ControllerBase
{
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
            _ => Ok(equipment)
        };
    }
}
