using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using SIT.DepartmentSystem.Web.Services;
using SIT.DepartmentSystem.Web.Services.KmIntegration;

namespace SIT.DepartmentSystem.Web.Controllers;

[ApiController]
[Route("api/administration/km-access/documents")]
[Authorize(Policy = SystemAuthorization.Policies.Administration)]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class KmDocumentAccessAdminController(
    KmDocumentAccessPolicyService policyService) : ControllerBase
{
    [HttpGet("{documentId:guid}")]
    public async Task<IActionResult> GetPolicy(
        Guid documentId,
        [FromQuery] int? version = null,
        [FromQuery] string? sourceType = null,
        CancellationToken cancellationToken = default)
    {
        Response.Headers.CacheControl = "no-store";
        try
        {
            var resolved = await policyService.ResolveAsync(documentId, version, sourceType, cancellationToken);
            return resolved is null ? NotFound() : Ok(resolved.Policy);
        }
        catch (ArgumentException ex)
        {
            return BadRequest(new { error = ex.Message });
        }
    }

    [HttpPut("{documentId:guid}/policy")]
    [BusinessWrite]
    public async Task<IActionResult> UpdatePolicy(
        Guid documentId,
        [FromBody] KmDocumentAccessPolicyUpdateRequest request,
        CancellationToken cancellationToken = default)
    {
        Response.Headers.CacheControl = "no-store";
        try
        {
            var result = await policyService.UpdatePolicyAsync(User, documentId, request, cancellationToken);
            return Ok(result);
        }
        catch (ArgumentException ex) { return BadRequest(new { error = ex.Message }); }
        catch (KeyNotFoundException) { return NotFound(); }
        catch (InvalidOperationException ex) { return Conflict(new { error = ex.Message }); }
    }

    [HttpPost("{documentId:guid}/revoke")]
    [BusinessWrite]
    public async Task<IActionResult> RevokePolicy(
        Guid documentId,
        [FromBody] KmDocumentAccessPolicyRevokeRequest request,
        CancellationToken cancellationToken = default)
    {
        Response.Headers.CacheControl = "no-store";
        try
        {
            var result = await policyService.RevokePolicyAsync(User, documentId, request, cancellationToken);
            return Ok(result);
        }
        catch (ArgumentException ex) { return BadRequest(new { error = ex.Message }); }
        catch (KeyNotFoundException) { return NotFound(); }
        catch (InvalidOperationException ex) { return Conflict(new { error = ex.Message }); }
    }
}
