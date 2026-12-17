using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using SIT.DepartmentSystem.Web.Entities;
using SIT.DepartmentSystem.Web.Models.Api;
using SIT.DepartmentSystem.Web.Services;
using SIT.DepartmentSystem.Web.Services.Interfaces;

namespace SIT.DepartmentSystem.Web.Controllers;

[ApiController]
[Route("api/reservations")]
[Authorize]
public class ReservationsController : ControllerBase
{
    private readonly IReservationService _reservationService;
    private readonly IApparatusService _apparatusService;
    private readonly IEnvironmentAvailabilityService _environmentAvailabilityService;

    public ReservationsController(
        IReservationService reservationService,
        IApparatusService apparatusService,
        IEnvironmentAvailabilityService environmentAvailabilityService)
    {
        _reservationService = reservationService;
        _apparatusService = apparatusService;
        _environmentAvailabilityService = environmentAvailabilityService;
    }

    [HttpPut("{id:guid}")]
    [BusinessWrite]
    [Authorize(Policy = SystemAuthorization.Policies.ReservationUser)]
    public async Task<IActionResult> Update(
        Guid id,
        [FromBody] UpdateReservationRequest request,
        CancellationToken cancellationToken)
    {
        try
        {
            return Ok(await _reservationService.UpdateAsync(id, User, request, cancellationToken));
        }
        catch (Exception ex) when (IsExpected(ex))
        {
            return ToErrorResult(ex);
        }
    }

    [HttpGet("apparatus")]
    [Authorize(Policy = SystemAuthorization.Policies.ReservationUser)]
    public async Task<IActionResult> GetBookableApparatus(
        [FromQuery] string? keyword,
        CancellationToken cancellationToken)
    {
        var items = await _apparatusService.GetListAsync(
            ApparatusReservationRules.EquipmentModuleCode,
            keyword,
            kind: null);
        var isExternal = User.HasClaim(SystemAuthorization.AccessScopeClaim, SystemAuthorization.AccessScopes.RdApplicant);
        return Ok(items.Where(x => ApparatusReservationRules.IsBookable(x.ModuleCode, x.ReservationStatus)
            && (!isExternal || x.IsVisibleToExternalUsers)));
    }

    [HttpGet("environment-options")]
    [Authorize(Policy = SystemAuthorization.Policies.ReservationUser)]
    public async Task<IActionResult> GetEnvironmentOptions(CancellationToken cancellationToken) =>
        Ok(await _reservationService.GetEnvironmentOptionsAsync(User, cancellationToken));

    [HttpGet("environment-group-teams")]
    [Authorize(Policy = SystemAuthorization.Policies.ReservationUser)]
    public async Task<IActionResult> GetEnvironmentGroupTeams(CancellationToken cancellationToken) =>
        Ok(await _reservationService.GetEnvironmentGroupTeamsAsync(User, cancellationToken));

    [HttpGet("environment-groups")]
    [Authorize(Policy = SystemAuthorization.Policies.ReservationUser)]
    public async Task<IActionResult> GetEnvironmentGroups(
        [FromQuery] Guid? teamOptionId,
        CancellationToken cancellationToken) =>
        Ok(await _reservationService.GetEnvironmentGroupsAsync(User, teamOptionId, cancellationToken));

    [HttpGet("environment-groups/{groupId:guid}")]
    [Authorize(Policy = SystemAuthorization.Policies.ReservationUser)]
    public async Task<IActionResult> GetEnvironmentGroup(Guid groupId, CancellationToken cancellationToken)
    {
        var result = await _reservationService.GetEnvironmentGroupAsync(groupId, User, cancellationToken);
        return result is null ? NotFound() : Ok(result);
    }

    [HttpGet("environment-groups/{groupId:guid}/calendar")]
    [Authorize(Policy = SystemAuthorization.Policies.ReservationUser)]
    public async Task<IActionResult> GetEnvironmentGroupCalendar(
        Guid groupId,
        [FromQuery] DateTime start,
        [FromQuery] DateTime end,
        [FromQuery] bool includeHistory,
        CancellationToken cancellationToken)
    {
        try
        {
            return Ok(await _reservationService.GetEnvironmentGroupCalendarAsync(
                groupId, start, end, User, includeHistory, cancellationToken));
        }
        catch (Exception ex) when (IsExpected(ex))
        {
            return ToErrorResult(ex);
        }
    }

    [HttpGet("environment-groups/{groupId:guid}/availability")]
    [Authorize(Policy = SystemAuthorization.Policies.ReservationUser)]
    public async Task<IActionResult> GetEnvironmentGroupAvailability(
        Guid groupId,
        [FromQuery] DateTime start,
        [FromQuery] DateTime end,
        [FromQuery] Guid? excludeReservationId,
        CancellationToken cancellationToken)
    {
        try
        {
            if (end > start && end - start > TimeSpan.FromDays(93))
                throw new ArgumentException("Availability range cannot exceed 93 days.");

            if (await _reservationService.GetEnvironmentGroupAsync(groupId, User, cancellationToken) is null)
                return NotFound();
            return Ok(await _environmentAvailabilityService.GetAvailabilityAsync(
                groupId, start, end, excludeReservationId, cancellationToken));
        }
        catch (Exception ex) when (IsExpected(ex))
        {
            return ToErrorResult(ex);
        }
    }

    [HttpGet("application-options")]
    [Authorize(Policy = SystemAuthorization.Policies.ReservationUser)]
    public async Task<IActionResult> GetApplicationOptions(CancellationToken cancellationToken) =>
        Ok(await _reservationService.GetApplicationOptionsAsync(User, cancellationToken));

    [HttpPost]
    [BusinessWrite]
    [Authorize(Policy = SystemAuthorization.Policies.ReservationUser)]
    public async Task<IActionResult> Create(
        [FromBody] CreateReservationRequest request,
        CancellationToken cancellationToken)
    {
        try
        {
            var result = await _reservationService.CreateAsync(User, request, cancellationToken);
            return CreatedAtAction(nameof(Get), new { id = result.Id }, result);
        }
        catch (Exception ex) when (IsExpected(ex))
        {
            return ToErrorResult(ex);
        }
    }

    [HttpGet]
    [Authorize(Policy = SystemAuthorization.Policies.ReservationUser)]
    public async Task<IActionResult> List(
        [FromQuery] ReservationStatus? status,
        [FromQuery] bool active,
        CancellationToken cancellationToken)
    {
        try
        {
            return Ok(await _reservationService.GetListAsync(User, status, active, cancellationToken));
        }
        catch (Exception ex) when (IsExpected(ex))
        {
            return ToErrorResult(ex);
        }
    }

    [HttpGet("review")]
    [Authorize(Policy = SystemAuthorization.Policies.CsitStaff)]
    public async Task<IActionResult> ReviewQueue(
        [FromQuery] ReservationReviewScope scope = ReservationReviewScope.Custodian,
        [FromQuery] Guid? teamOptionId = null,
        [FromQuery] bool includeHistory = false,
        CancellationToken cancellationToken = default)
    {
        try { return Ok(await _reservationService.GetReviewQueueAsync(User, scope, teamOptionId, includeHistory, cancellationToken)); }
        catch (Exception ex) when (IsExpected(ex)) { return ToErrorResult(ex); }
    }

    [HttpGet("review/{id:guid}")]
    [Authorize(Policy = SystemAuthorization.Policies.CsitStaff)]
    public async Task<IActionResult> ReviewDetail(
        Guid id,
        [FromQuery] ReservationReviewScope scope = ReservationReviewScope.Custodian,
        CancellationToken cancellationToken = default)
    {
        try
        {
            var result = await _reservationService.GetReviewDetailAsync(id, User, scope, cancellationToken);
            return result is null ? NotFound() : Ok(result);
        }
        catch (Exception ex) when (IsExpected(ex)) { return ToErrorResult(ex); }
    }

    [HttpGet("overview")]
    [Authorize(Policy = SystemAuthorization.Policies.ReservationUser)]
    public async Task<IActionResult> Overview([FromQuery] ReservationOverviewQuery query, CancellationToken cancellationToken)
    {
        try { return Ok(await _reservationService.GetOverviewAsync(query, User, cancellationToken)); }
        catch (Exception ex) when (IsExpected(ex)) { return ToErrorResult(ex); }
    }

    [HttpGet("policy-settings")]
    [Authorize(Policy = SystemAuthorization.Policies.ReservationUser)]
    public async Task<IActionResult> PolicySettings(CancellationToken cancellationToken) =>
        Ok(await _reservationService.GetPolicySettingsAsync(cancellationToken));

    [HttpGet("extensions/pending")]
    [Authorize(Policy = SystemAuthorization.Policies.CsitStaff)]
    public async Task<IActionResult> PendingExtensions(
        [FromQuery] ReservationExtensionReviewScope scope = ReservationExtensionReviewScope.Custodian,
        [FromQuery] Guid? teamOptionId = null,
        CancellationToken cancellationToken = default)
    {
        try { return Ok(await _reservationService.GetPendingExtensionsAsync(User, scope, teamOptionId, cancellationToken)); }
        catch (Exception ex) when (IsExpected(ex)) { return ToErrorResult(ex); }
    }

    [HttpGet("overdue")]
    [Authorize(Policy = SystemAuthorization.Policies.CsitStaff)]
    public async Task<IActionResult> Overdue(
        [FromQuery] ReservationReviewScope scope = ReservationReviewScope.Custodian,
        [FromQuery] Guid? teamOptionId = null,
        CancellationToken cancellationToken = default)
    {
        try { return Ok(await _reservationService.GetOverdueAsync(User, scope, teamOptionId, cancellationToken)); }
        catch (Exception ex) when (IsExpected(ex)) { return ToErrorResult(ex); }
    }

    [HttpGet("{id:guid}")]
    [Authorize(Policy = SystemAuthorization.Policies.ReservationUser)]
    public async Task<IActionResult> Get(Guid id, CancellationToken cancellationToken)
    {
        try
        {
            var result = await _reservationService.GetByIdAsync(id, User, cancellationToken);
            return result is null ? NotFound() : Ok(result);
        }
        catch (Exception ex) when (IsExpected(ex))
        {
            return ToErrorResult(ex);
        }
    }

    [HttpPost("{id:guid}/submit")]
    [BusinessWrite]
    [Authorize(Policy = SystemAuthorization.Policies.ReservationUser)]
    public Task<IActionResult> Submit(Guid id, CancellationToken cancellationToken) =>
        RunTransitionAsync(() => _reservationService.SubmitAsync(id, User, cancellationToken));

    [HttpPost("{id:guid}/approve")]
    [BusinessWrite]
    [Authorize(Policy = SystemAuthorization.Policies.CsitStaff)]
    public Task<IActionResult> Approve(Guid id, CancellationToken cancellationToken) =>
        RunTransitionAsync(() => _reservationService.ApproveAsync(id, User, cancellationToken));

    [HttpPost("{id:guid}/reject")]
    [BusinessWrite]
    [Authorize(Policy = SystemAuthorization.Policies.CsitStaff)]
    public Task<IActionResult> Reject(
        Guid id,
        [FromBody] ReservationTransitionRequest request,
        CancellationToken cancellationToken) =>
        RunTransitionAsync(() => _reservationService.RejectAsync(id, User, request.Reason, cancellationToken));

    [HttpPost("{id:guid}/cancel")]
    [BusinessWrite]
    [Authorize(Policy = SystemAuthorization.Policies.ReservationUser)]
    public Task<IActionResult> Cancel(
        Guid id,
        [FromBody] ReservationTransitionRequest request,
        CancellationToken cancellationToken) =>
        RunTransitionAsync(() => _reservationService.CancelAsync(id, User, request.Reason, cancellationToken));

    [HttpPost("{id:guid}/checkout")]
    [BusinessWrite]
    [Authorize(Policy = SystemAuthorization.Policies.CsitStaff)]
    public Task<IActionResult> Checkout(Guid id, CancellationToken cancellationToken) =>
        RunTransitionAsync(() => _reservationService.CheckoutAsync(id, User, cancellationToken));

    [HttpPost("{id:guid}/return")]
    [BusinessWrite]
    [Authorize(Policy = SystemAuthorization.Policies.CsitStaff)]
    public Task<IActionResult> Return(Guid id, CancellationToken cancellationToken) =>
        RunTransitionAsync(() => _reservationService.ReturnAsync(id, User, cancellationToken));

    [HttpPost("{id:guid}/extensions")]
    [BusinessWrite]
    [Authorize(Policy = SystemAuthorization.Policies.ReservationUser)]
    public async Task<IActionResult> RequestExtension(
        Guid id, [FromBody] ReservationExtensionCreateRequest request, CancellationToken cancellationToken)
    {
        try { return Ok(await _reservationService.RequestExtensionAsync(id, User, request, cancellationToken)); }
        catch (Exception ex) when (IsExpected(ex)) { return ToErrorResult(ex); }
    }

    [HttpPost("extensions/{extensionId:guid}/approve")]
    [BusinessWrite]
    [Authorize(Policy = SystemAuthorization.Policies.CsitStaff)]
    public async Task<IActionResult> ApproveExtension(Guid extensionId, CancellationToken cancellationToken)
    {
        try { return Ok(await _reservationService.ApproveExtensionAsync(extensionId, User, cancellationToken)); }
        catch (Exception ex) when (IsExpected(ex)) { return ToErrorResult(ex); }
    }

    [HttpPost("extensions/{extensionId:guid}/reject")]
    [BusinessWrite]
    [Authorize(Policy = SystemAuthorization.Policies.CsitStaff)]
    public async Task<IActionResult> RejectExtension(
        Guid extensionId, [FromBody] ReservationExtensionReviewRequest request, CancellationToken cancellationToken)
    {
        try { return Ok(await _reservationService.RejectExtensionAsync(extensionId, User, request.Reason, cancellationToken)); }
        catch (Exception ex) when (IsExpected(ex)) { return ToErrorResult(ex); }
    }

    [HttpPost("extensions/{extensionId:guid}/cancel")]
    [BusinessWrite]
    [Authorize(Policy = SystemAuthorization.Policies.ReservationUser)]
    public async Task<IActionResult> CancelExtension(Guid extensionId, CancellationToken cancellationToken)
    {
        try { return Ok(await _reservationService.CancelExtensionAsync(extensionId, User, cancellationToken)); }
        catch (Exception ex) when (IsExpected(ex)) { return ToErrorResult(ex); }
    }

    private async Task<IActionResult> RunTransitionAsync(Func<Task<ReservationDetailDto>> action)
    {
        try
        {
            return Ok(await action());
        }
        catch (Exception ex) when (IsExpected(ex))
        {
            return ToErrorResult(ex);
        }
    }

    private IActionResult ToErrorResult(Exception exception) => exception switch
    {
        KeyNotFoundException => NotFound(new { error = exception.Message }),
        UnauthorizedAccessException => StatusCode(StatusCodes.Status403Forbidden, new { error = exception.Message }),
        InvalidOperationException => Conflict(new { error = exception.Message }),
        ArgumentException => BadRequest(new { error = exception.Message }),
        _ => StatusCode(StatusCodes.Status500InternalServerError)
    };

    private static bool IsExpected(Exception exception) =>
        exception is KeyNotFoundException
            or UnauthorizedAccessException
            or InvalidOperationException
            or ArgumentException;
}
