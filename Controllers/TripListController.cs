using CampusConnect.Models;
using CampusConnect.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;

namespace CampusConnect.Controllers;

[Authorize]
public sealed class TripListController : Controller
{
    private readonly UserManager<ApplicationUser> _userManager;
    private readonly TripListService _tripListService;

    public TripListController(
        UserManager<ApplicationUser> userManager,
        TripListService tripListService)
    {
        _userManager = userManager;
        _tripListService = tripListService;
    }

    [HttpGet("/TripList/State")]
    public async Task<IActionResult> State(string? date, CancellationToken ct)
    {
        var userId = _userManager.GetUserId(User);
        if (string.IsNullOrEmpty(userId))
        {
            return Unauthorized();
        }

        var (_, _, today, tomorrow) = _tripListService.GetClock();
        var targetDate = today;
        if (!string.IsNullOrWhiteSpace(date))
        {
            if (!TripListService.TryParseDate(date, out targetDate) || (targetDate != today && targetDate != tomorrow))
            {
                return BadRequest(new ApiErrorResponse
                {
                    Code = "invalid_date",
                    Message = "Data inválida. Selecione hoje ou amanhã."
                });
            }
        }

        var state = await _tripListService.GetStateAsync(userId, User.IsInRole("admin"), targetDate, ct);
        return Ok(state);
    }

    [HttpPost("/TripList/Confirm")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Confirm([FromBody] ConfirmTripRequest? request, CancellationToken ct)
    {
        var userId = _userManager.GetUserId(User);
        if (string.IsNullOrEmpty(userId))
        {
            return Unauthorized();
        }

        if (User.IsInRole("motorista") && !User.IsInRole("admin"))
        {
            return DriverCannotJoinPassengerList();
        }

        if (request is null || !TripListService.TryParseDate(request.Date, out var tripDate))
        {
            return BadRequest(new ApiErrorResponse
            {
                Code = "invalid_date",
                Message = "Data inválida."
            });
        }

        if (!TripListService.TryParseMode(request.Mode, out var mode))
        {
            return BadRequest(new ApiErrorResponse
            {
                Code = "invalid_mode",
                Message = "Trajeto inválido."
            });
        }

        var (status, success, error) = await _tripListService.ConfirmAsync(
            userId,
            User.IsInRole("admin"),
            tripDate,
            mode,
            ct);

        return status == 200 ? Ok(success) : StatusCode(status, error);
    }

    [HttpPost("/TripList/Remove")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Remove([FromBody] RemoveTripRequest? request, CancellationToken ct)
    {
        var userId = _userManager.GetUserId(User);
        if (string.IsNullOrEmpty(userId))
        {
            return Unauthorized();
        }

        if (User.IsInRole("motorista") && !User.IsInRole("admin"))
        {
            return DriverCannotJoinPassengerList();
        }

        if (request is null || !TripListService.TryParseDate(request.Date, out var tripDate))
        {
            return BadRequest(new ApiErrorResponse
            {
                Code = "invalid_date",
                Message = "Data inválida."
            });
        }

        var (status, success, error) = await _tripListService.RemoveAsync(
            userId,
            User.IsInRole("admin"),
            tripDate,
            ct);

        return status == 200 ? Ok(success) : StatusCode(status, error);
    }

    private IActionResult DriverCannotJoinPassengerList() =>
        StatusCode(403, new ApiErrorResponse
        {
            Code = "driver_cannot_join_passenger_list",
            Message = "Motoristas não participam da lista de passageiros."
        });
}
