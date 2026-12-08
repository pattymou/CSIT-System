using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using SIT.DepartmentSystem.Web.Services.KmIntegration;

namespace SIT.DepartmentSystem.Web.Controllers;

[ApiController]
[Route("api/integrations/km/v2")]
[Authorize(Policy = KmIntegrationAuthorization.DocumentReadPolicy)]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class KmDocumentAccessController(
    KmDocumentAccessPolicyService policyService,
    KmIdentityAccessService identityService,
    KmIsolatedDevResourceGuard? isolatedGuard = null,
    IKmAuthorityAccessLookup? kmAuthority = null) : ControllerBase
{
    [HttpGet("identities/{subject:guid}/km-access-status")]
    public async Task<IActionResult> GetKmAccessStatus(Guid subject,
        CancellationToken cancellationToken = default)
    {
        Response.Headers.CacheControl = "no-store";
        if (subject == Guid.Empty) return NotFound();
        if (kmAuthority is null)
            return StatusCode(StatusCodes.Status503ServiceUnavailable,
                new { error = "identity_authority_unavailable" });
        var result = await kmAuthority.GetAsync(subject, cancellationToken);
        if (result.Outcome == KmAuthorityLookupOutcome.Unavailable)
            return StatusCode(StatusCodes.Status503ServiceUnavailable,
                new { error = "identity_authority_unavailable" });
        return result.Status is null ? NotFound() : Ok(result.Status);
    }

    [HttpGet("documents/{documentId:guid}/access-policy")]
    public async Task<IActionResult> GetDocumentAccessPolicy(
        Guid documentId,
        [FromQuery] int? version = null,
        [FromQuery] string? sourceType = null,
        CancellationToken cancellationToken = default)
    {
        Response.Headers.CacheControl = "no-store";
        if (documentId == Guid.Empty) return NotFound();
        KmResolvedDocumentAccessPolicy? resolved;
        try
        {
            resolved = await policyService.ResolveAsync(documentId, version, sourceType, cancellationToken);
        }
        catch (ArgumentException ex)
        {
            return BadRequest(new { error = ex.Message });
        }

        if (resolved is null) return NotFound();

        if (isolatedGuard is not null &&
            !isolatedGuard.CanAccessDocument(
                User,
                resolved.Policy.DocumentId,
                resolved.FileName,
                resolved.EquipmentId,
                resolved.AlternateDocumentId))
        {
            return StatusCode(StatusCodes.Status403Forbidden, new { error = "isolated_resource_forbidden" });
        }

        return Ok(resolved.Policy);
    }

    [HttpGet("identities/{subject:guid}/access-status")]
    public async Task<IActionResult> GetIdentityAccessStatus(
        Guid subject,
        CancellationToken cancellationToken = default)
    {
        Response.Headers.CacheControl = "no-store";
        if (subject == Guid.Empty) return NotFound();

        try
        {
            var status = await identityService.GetAccessStatusAsync(subject, cancellationToken);
            return status is null ? NotFound() : Ok(status);
        }
        catch (KmIdentityAuthorityUnavailableException)
        {
            return StatusCode(StatusCodes.Status503ServiceUnavailable,
                new { error = "identity_authority_unavailable" });
        }
    }
}
