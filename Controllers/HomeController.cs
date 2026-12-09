using System.Diagnostics;
using System.Text.Encodings.Web;
using System.Text.Json;
using CampusConnect.Models;
using CampusConnect.Services;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;

namespace CampusConnect.Controllers
{
    public class HomeController : Controller
    {
        private static readonly JsonSerializerOptions SafeJsonOptions = new(JsonSerializerDefaults.Web)
        {
            Encoder = JavaScriptEncoder.Default
        };

        private readonly ILogger<HomeController> _logger;
        private readonly UserManager<ApplicationUser> _userManager;
        private readonly TripListService _tripListService;
        private readonly RouteTrackerService _routeTrackerService;

        public HomeController(
            ILogger<HomeController> logger,
            UserManager<ApplicationUser> userManager,
            TripListService tripListService,
            RouteTrackerService routeTrackerService)
        {
            _logger = logger;
            _userManager = userManager;
            _tripListService = tripListService;
            _routeTrackerService = routeTrackerService;
        }

        public async Task<IActionResult> Index(string? date, CancellationToken ct)
        {
            if (User.Identity?.IsAuthenticated != true)
            {
                return View(new HomeTripPageViewModel
                {
                    IsAuthenticated = false,
                    InitialStateJson = "{}"
                });
            }

            var userId = _userManager.GetUserId(User);
            if (string.IsNullOrEmpty(userId))
            {
                return View(new HomeTripPageViewModel
                {
                    IsAuthenticated = false,
                    InitialStateJson = "{}"
                });
            }

            if (User.IsInRole("motorista") && !User.IsInRole("admin"))
            {
                return Redirect("/Motorista/Rotas");
            }

            var (_, _, today, tomorrow) = _tripListService.GetClock();
            var targetDate = today;
            if (!string.IsNullOrWhiteSpace(date) && TripListService.TryParseDate(date, out var parsed)
                && (parsed == today || parsed == tomorrow))
            {
                targetDate = parsed;
            }

            var isAdmin = User.IsInRole("admin");
            var canOperateRoutes = isAdmin || User.IsInRole("motorista");
            var state = await _tripListService.GetStateAsync(userId, isAdmin, targetDate, ct);
            var routeState = await _routeTrackerService.GetStateAsync(userId, canOperateRoutes, isAdmin, ct);

            return View(new HomeTripPageViewModel
            {
                IsAuthenticated = true,
                InitialStateJson = JsonSerializer.Serialize(state, SafeJsonOptions),
                CanOperateRoutes = canOperateRoutes,
                RouteTrackerInitialStateJson = JsonSerializer.Serialize(routeState, SafeJsonOptions)
            });
        }

        public IActionResult Privacy()
        {
            return View();
        }

        [ResponseCache(Duration = 0, Location = ResponseCacheLocation.None, NoStore = true)]
        public IActionResult Error()
        {
            return View(new ErrorViewModel { RequestId = Activity.Current?.Id ?? HttpContext.TraceIdentifier });
        }
    }
}
