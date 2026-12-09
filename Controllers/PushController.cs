using CampusConnect.Models;
using CampusConnect.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace CampusConnect.Controllers;

[Authorize]
[Route("[controller]/[action]")]
public sealed class PushController : Controller
{
    private readonly UserManager<ApplicationUser> _userManager;
    private readonly PushNotificationService _pushService;

    public PushController(
        UserManager<ApplicationUser> userManager,
        PushNotificationService pushService)
    {
        _userManager = userManager;
        _pushService = pushService;
    }

    [HttpGet]
    public async Task<IActionResult> Status(CancellationToken ct)
    {
        var userId = _userManager.GetUserId(User);
        if (string.IsNullOrEmpty(userId))
        {
            return Unauthorized();
        }

        var status = await _pushService.GetStatusAsync(userId, ct);
        return Ok(status);
    }

    [HttpPost]
    [EnableRateLimiting("push-manage")]
    public async Task<IActionResult> Subscribe([FromBody] PushSubscribeRequest? request, CancellationToken ct)
    {
        var userId = _userManager.GetUserId(User);
        if (string.IsNullOrEmpty(userId))
        {
            return Unauthorized();
        }

        var userAgent = Request.Headers.UserAgent.ToString();
        var (status, success, error) = await _pushService.SubscribeAsync(userId, request, userAgent, ct);
        return status == StatusCodes.Status200OK ? Ok(success) : StatusCode(status, error);
    }

    [HttpPost]
    [EnableRateLimiting("push-manage")]
    public async Task<IActionResult> Unsubscribe([FromBody] PushUnsubscribeRequest? request, CancellationToken ct)
    {
        var userId = _userManager.GetUserId(User);
        if (string.IsNullOrEmpty(userId))
        {
            return Unauthorized();
        }

        var (status, success, error) = await _pushService.UnsubscribeAsync(userId, request, ct);
        return status == StatusCodes.Status200OK ? Ok(success) : StatusCode(status, error);
    }
}
