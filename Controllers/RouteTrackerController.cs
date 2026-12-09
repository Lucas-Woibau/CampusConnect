using System.Text.Encodings.Web;
using System.Text.Json;
using CampusConnect.Models;
using CampusConnect.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;

namespace CampusConnect.Controllers;

[Authorize]
public sealed class RouteTrackerController : Controller
{
    private static readonly JsonSerializerOptions SafeJsonOptions = new(JsonSerializerDefaults.Web)
    {
        Encoder = JavaScriptEncoder.Default
    };

    private readonly UserManager<ApplicationUser> _userManager;
    private readonly RouteTrackerService _routeTrackerService;
    private readonly TripListService _tripListService;

    public RouteTrackerController(
        UserManager<ApplicationUser> userManager,
        RouteTrackerService routeTrackerService,
        TripListService tripListService)
    {
        _userManager = userManager;
        _routeTrackerService = routeTrackerService;
        _tripListService = tripListService;
    }

    [HttpGet("/Motorista/Rotas")]
    [Authorize(Roles = "admin,motorista")]
    public async Task<IActionResult> Index(CancellationToken ct)
    {
        var userId = _userManager.GetUserId(User);
        if (string.IsNullOrEmpty(userId))
        {
            return Challenge();
        }

        var isAdmin = User.IsInRole("admin");
        var state = await _routeTrackerService.GetStateAsync(userId, canOperate: true, isAdmin, ct);
        var (_, _, today, _) = _tripListService.GetClock();
        var tripSummaryState = await _tripListService.GetStateAsync(userId, isAdmin, today, ct);

        return View(new RouteTrackerPageViewModel
        {
            InitialStateJson = JsonSerializer.Serialize(state, SafeJsonOptions),
            TripSummaryInitialStateJson = JsonSerializer.Serialize(tripSummaryState, SafeJsonOptions)
        });
    }

    [HttpGet("/RouteTracker/State")]
    public async Task<IActionResult> State(CancellationToken ct)
    {
        var userId = _userManager.GetUserId(User);
        if (string.IsNullOrEmpty(userId))
        {
            return Unauthorized();
        }

        var isAdmin = User.IsInRole("admin");
        var canOperate = isAdmin || User.IsInRole("motorista");
        var state = await _routeTrackerService.GetStateAsync(userId, canOperate, isAdmin, ct);
        return Ok(state);
    }

    [HttpPost("/RouteTracker/Claim")]
    [Authorize(Roles = "admin,motorista")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Claim([FromBody] RouteClaimRequest? request, CancellationToken ct)
    {
        var userId = _userManager.GetUserId(User);
        if (string.IsNullOrEmpty(userId))
        {
            return Unauthorized();
        }

        var (status, success, error) = await _routeTrackerService.ClaimAsync(
            userId,
            User.IsInRole("admin"),
            request?.RouteName,
            ct);

        return status == 200 ? Ok(success) : StatusCode(status, error);
    }

    [HttpPost("/RouteTracker/Advance")]
    [Authorize(Roles = "admin,motorista")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Advance([FromBody] RouteAdvanceRequest? request, CancellationToken ct)
    {
        var userId = _userManager.GetUserId(User);
        if (string.IsNullOrEmpty(userId))
        {
            return Unauthorized();
        }

        var (status, success, error) = await _routeTrackerService.AdvanceAsync(
            userId,
            User.IsInRole("admin"),
            request?.RouteName,
            request?.ExpectedStopIndex,
            ct);

        return status == 200 ? Ok(success) : StatusCode(status, error);
    }

    [HttpPost("/RouteTracker/Undo")]
    [Authorize(Roles = "admin,motorista")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Undo([FromBody] RouteUndoRequest? request, CancellationToken ct)
    {
        var userId = _userManager.GetUserId(User);
        if (string.IsNullOrEmpty(userId))
        {
            return Unauthorized();
        }

        var (status, success, error) = await _routeTrackerService.UndoAsync(
            userId,
            User.IsInRole("admin"),
            request?.RouteName,
            ct);

        return status == 200 ? Ok(success) : StatusCode(status, error);
    }

    [HttpPost("/RouteTracker/Release")]
    [Authorize(Roles = "admin,motorista")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Release([FromBody] RouteReleaseRequest? request, CancellationToken ct)
    {
        var userId = _userManager.GetUserId(User);
        if (string.IsNullOrEmpty(userId))
        {
            return Unauthorized();
        }

        var (status, success, error) = await _routeTrackerService.ReleaseAsync(
            userId,
            User.IsInRole("admin"),
            request?.RouteName,
            ct);

        return status == 200 ? Ok(success) : StatusCode(status, error);
    }
}
