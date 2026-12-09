using System.Security.Claims;
using System.Text.Json;
using CampusConnect.Controllers;
using CampusConnect.Models;
using CampusConnect.Services;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit;

using SignInResult = Microsoft.AspNetCore.Identity.SignInResult;

namespace CampusConnect.Tests;

public class DriverExperienceTests
{
    private static readonly JsonSerializerOptions WebJsonOptions = new(JsonSerializerDefaults.Web);

    private sealed class FakeSignInManager : SignInManager<ApplicationUser>
    {
        private readonly bool _signedIn;
        private readonly SignInResult _passwordSignInResult;

        public FakeSignInManager(
            UserManager<ApplicationUser> userManager,
            IHttpContextAccessor contextAccessor,
            bool signedIn = false,
            SignInResult? passwordSignInResult = null)
            : base(
                userManager,
                contextAccessor,
                new UserClaimsPrincipalFactory<ApplicationUser>(userManager, Microsoft.Extensions.Options.Options.Create(new IdentityOptions())),
                Microsoft.Extensions.Options.Options.Create(new IdentityOptions()),
                NullLogger<SignInManager<ApplicationUser>>.Instance,
                new AuthenticationSchemeProvider(Microsoft.Extensions.Options.Options.Create(new AuthenticationOptions())),
                new DefaultUserConfirmation<ApplicationUser>())
        {
            _signedIn = signedIn;
            _passwordSignInResult = passwordSignInResult ?? SignInResult.Success;
        }

        public override bool IsSignedIn(ClaimsPrincipal principal) => _signedIn;

        public override Task<SignInResult> PasswordSignInAsync(
            string userName,
            string password,
            bool isPersistent,
            bool lockoutOnFailure)
            => Task.FromResult(_passwordSignInResult);
    }

    private static ApplicationDbContext CreateDb()
    {
        var options = new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString("N"))
            .Options;
        return new ApplicationDbContext(options);
    }

    private static (UserManager<ApplicationUser> UserManager, RoleManager<IdentityRole> RoleManager) CreateManagers(
        ApplicationDbContext db)
    {
        var roleStore = new RoleStore<IdentityRole>(db);
        var roleManager = new RoleManager<IdentityRole>(
            roleStore,
            [new RoleValidator<IdentityRole>()],
            new UpperInvariantLookupNormalizer(),
            new IdentityErrorDescriber(),
            NullLogger<RoleManager<IdentityRole>>.Instance);

        var userStore = new UserStore<ApplicationUser>(db);
        var userManager = new UserManager<ApplicationUser>(
            userStore,
            Options.Create(new IdentityOptions()),
            new PasswordHasher<ApplicationUser>(),
            [new UserValidator<ApplicationUser>()],
            [new PasswordValidator<ApplicationUser>()],
            new UpperInvariantLookupNormalizer(),
            new IdentityErrorDescriber(),
            null!,
            NullLogger<UserManager<ApplicationUser>>.Instance);

        return (userManager, roleManager);
    }

    private static async Task<ApplicationUser> SeedUserWithRolesAsync(
        UserManager<ApplicationUser> userManager,
        RoleManager<IdentityRole> roleManager,
        string id,
        string rota,
        string instituicao,
        params string[] roles)
    {
        foreach (var role in roles)
        {
            if (!await roleManager.RoleExistsAsync(role))
            {
                await roleManager.CreateAsync(new IdentityRole(role));
            }
        }

        var user = new ApplicationUser
        {
            Id = id,
            UserName = $"{id}@test.local",
            Email = $"{id}@test.local",
            Nome = id,
            Sobrenome = "Teste",
            Cidade = "ITAOCARA",
            Rota = rota,
            Instituicao = instituicao
        };

        var create = await userManager.CreateAsync(user);
        Assert.True(create.Succeeded);

        if (roles.Length > 0)
        {
            var addRoles = await userManager.AddToRolesAsync(user, roles);
            Assert.True(addRoles.Succeeded);
        }

        return user;
    }

    private static ControllerContext BuildContext(string userId, params string[] roles)
    {
        var claims = new List<Claim> { new(ClaimTypes.NameIdentifier, userId) };
        claims.AddRange(roles.Select(r => new Claim(ClaimTypes.Role, r)));
        return new ControllerContext
        {
            HttpContext = new DefaultHttpContext
            {
                User = new ClaimsPrincipal(new ClaimsIdentity(claims, "Test"))
            }
        };
    }

    private static (TripListService TripService, RouteTrackerService RouteService, FakeTimeProvider Clock) CreateServices(
        ApplicationDbContext db)
    {
        var clock = new FakeTimeProvider(DateTimeOffset.UtcNow);
        clock.SetLocalSaoPaulo(2026, 12, 9, 14, 0, 0);
        var settings = Options.Create(new TransportSettings());
        return (new TripListService(db, settings, clock), new RouteTrackerService(db, settings, clock), clock);
    }

    [Fact]
    public async Task HomeController_Index_RedirectsMotoristaOnly_AndKeepsAdminAndAluno()
    {
        using var db = CreateDb();
        var (userManager, roleManager) = CreateManagers(db);
        var (tripService, routeService, _) = CreateServices(db);

        var motorista = await SeedUserWithRolesAsync(userManager, roleManager, "driver-1", "AV.28", "UENF", "motorista");
        var adminDriver = await SeedUserWithRolesAsync(userManager, roleManager, "admin-1", "AV.28", "UENF", "admin", "motorista");
        var aluno = await SeedUserWithRolesAsync(userManager, roleManager, "aluno-1", "AV.28", "UENF", "aluno");

        var controller = new HomeController(
            NullLogger<HomeController>.Instance,
            userManager,
            tripService,
            routeService);

        controller.ControllerContext = BuildContext(motorista.Id, "motorista");
        var driverResult = await controller.Index(null, CancellationToken.None);
        var redirect = Assert.IsType<RedirectResult>(driverResult);
        Assert.Equal("/Motorista/Rotas", redirect.Url);

        controller.ControllerContext = BuildContext(adminDriver.Id, "admin", "motorista");
        var adminResult = await controller.Index(null, CancellationToken.None);
        Assert.IsType<ViewResult>(adminResult);

        controller.ControllerContext = BuildContext(aluno.Id, "aluno");
        var alunoResult = await controller.Index(null, CancellationToken.None);
        Assert.IsType<ViewResult>(alunoResult);
    }

    [Fact]
    public async Task AccountController_Login_GetAndPost_RedirectMotoristaOnlyToRoutes()
    {
        using var db = CreateDb();
        var (userManager, roleManager) = CreateManagers(db);
        var motorista = await SeedUserWithRolesAsync(userManager, roleManager, "driver-login", "AV.28", "UENF", "motorista");
        var adminDriver = await SeedUserWithRolesAsync(userManager, roleManager, "admin-login", "AV.28", "UENF", "admin", "motorista");
        var settings = Options.Create(new TransportSettings());

        // GET Login já logado como motorista -> /Motorista/Rotas
        var signedInContext = BuildContext(motorista.Id, "motorista");
        var signedInAccessor = new HttpContextAccessor { HttpContext = signedInContext.HttpContext };
        var getDriverController = new AccountController(
            userManager,
            new FakeSignInManager(userManager, signedInAccessor, signedIn: true),
            settings)
        {
            ControllerContext = signedInContext
        };
        var getDriverResult = getDriverController.Login();
        var getDriverRedirect = Assert.IsType<RedirectResult>(getDriverResult);
        Assert.Equal("/Motorista/Rotas", getDriverRedirect.Url);

        // GET Login já logado como admin+motorista -> Home/Index
        var signedInAdminContext = BuildContext(adminDriver.Id, "admin", "motorista");
        var signedInAdminAccessor = new HttpContextAccessor { HttpContext = signedInAdminContext.HttpContext };
        var getAdminController = new AccountController(
            userManager,
            new FakeSignInManager(userManager, signedInAdminAccessor, signedIn: true),
            settings)
        {
            ControllerContext = signedInAdminContext
        };
        var getAdminResult = getAdminController.Login();
        var getAdminRedirect = Assert.IsType<RedirectToActionResult>(getAdminResult);
        Assert.Equal("Index", getAdminRedirect.ActionName);
        Assert.Equal("Home", getAdminRedirect.ControllerName);

        // POST Login bem-sucedido como motorista -> /Motorista/Rotas
        var anonAccessor = new HttpContextAccessor { HttpContext = new DefaultHttpContext() };
        var postController = new AccountController(
            userManager,
            new FakeSignInManager(userManager, anonAccessor, signedIn: false, SignInResult.Success),
            settings)
        {
            ControllerContext = new ControllerContext { HttpContext = anonAccessor.HttpContext }
        };

        var postDriverResult = await postController.Login(new LoginDto
        {
            Email = motorista.Email!,
            Senha = "Password123!"
        });
        var postDriverRedirect = Assert.IsType<RedirectResult>(postDriverResult);
        Assert.Equal("/Motorista/Rotas", postDriverRedirect.Url);

        // POST Login bem-sucedido como admin+motorista -> Home/Index
        var postAdminResult = await postController.Login(new LoginDto
        {
            Email = adminDriver.Email!,
            Senha = "Password123!"
        });
        var postAdminRedirect = Assert.IsType<RedirectToActionResult>(postAdminResult);
        Assert.Equal("Index", postAdminRedirect.ActionName);
        Assert.Equal("Home", postAdminRedirect.ControllerName);
    }

    [Fact]
    public async Task TripListController_BlocksMotoristaOnConfirmAndRemove_AllowsState_AndAllowsAdmin()
    {
        using var db = CreateDb();
        var (userManager, roleManager) = CreateManagers(db);
        var (tripService, _, _) = CreateServices(db);
        var (_, _, today, _) = tripService.GetClock();
        var todayStr = today.ToString("yyyy-MM-dd");

        var motorista = await SeedUserWithRolesAsync(userManager, roleManager, "driver-trip", "AV.28", "UENF", "motorista");
        var adminDriver = await SeedUserWithRolesAsync(userManager, roleManager, "admin-trip", "AV.28", "UENF", "admin", "motorista");

        var controller = new TripListController(userManager, tripService)
        {
            ControllerContext = BuildContext(motorista.Id, "motorista")
        };

        var confirmBlocked = await controller.Confirm(
            new ConfirmTripRequest { Date = todayStr, Mode = "round_trip" },
            CancellationToken.None);
        var confirmObj = Assert.IsType<ObjectResult>(confirmBlocked);
        Assert.Equal(403, confirmObj.StatusCode);
        var confirmErr = Assert.IsType<ApiErrorResponse>(confirmObj.Value);
        Assert.Equal("driver_cannot_join_passenger_list", confirmErr.Code);
        Assert.Equal("Motoristas não participam da lista de passageiros.", confirmErr.Message);

        var removeBlocked = await controller.Remove(
            new RemoveTripRequest { Date = todayStr },
            CancellationToken.None);
        var removeObj = Assert.IsType<ObjectResult>(removeBlocked);
        Assert.Equal(403, removeObj.StatusCode);
        var removeErr = Assert.IsType<ApiErrorResponse>(removeObj.Value);
        Assert.Equal("driver_cannot_join_passenger_list", removeErr.Code);
        Assert.Equal("Motoristas não participam da lista de passageiros.", removeErr.Message);

        var stateResult = await controller.State(null, CancellationToken.None);
        var stateOk = Assert.IsType<OkObjectResult>(stateResult);
        Assert.IsType<TripListStateDto>(stateOk.Value);

        controller.ControllerContext = BuildContext(adminDriver.Id, "admin", "motorista");
        var adminConfirm = await controller.Confirm(
            new ConfirmTripRequest { Date = todayStr, Mode = "round_trip" },
            CancellationToken.None);
        Assert.IsType<OkObjectResult>(adminConfirm);
    }

    [Fact]
    public async Task RouteTrackerController_Index_PopulatesTripSummaryInitialStateJson()
    {
        using var db = CreateDb();
        var (userManager, roleManager) = CreateManagers(db);
        var (tripService, routeService, _) = CreateServices(db);
        var (_, _, today, _) = tripService.GetClock();

        var motorista = await SeedUserWithRolesAsync(userManager, roleManager, "driver-rt", "AV.28", "UENF", "motorista");
        var aluno = await SeedUserWithRolesAsync(userManager, roleManager, "aluno-rt", "AV.28", "IFF CENTRO", "aluno");
        var (status, _, _) = await tripService.ConfirmAsync(aluno.Id, isAdmin: false, today, TripMode.RoundTrip, CancellationToken.None);
        Assert.Equal(200, status);

        var controller = new RouteTrackerController(userManager, routeService, tripService)
        {
            ControllerContext = BuildContext(motorista.Id, "motorista")
        };

        var result = await controller.Index(CancellationToken.None);
        var view = Assert.IsType<ViewResult>(result);
        var model = Assert.IsType<RouteTrackerPageViewModel>(view.Model);

        Assert.False(string.IsNullOrWhiteSpace(model.InitialStateJson));
        Assert.False(string.IsNullOrWhiteSpace(model.TripSummaryInitialStateJson));

        var summaryState = JsonSerializer.Deserialize<TripListStateDto>(model.TripSummaryInitialStateJson, WebJsonOptions);
        Assert.NotNull(summaryState);
        Assert.Equal(today.ToString("yyyy-MM-dd"), summaryState!.SelectedDate);
        Assert.True(summaryState.IsToday);
        Assert.Equal(1, summaryState.Summary.TotalDistinct);
        Assert.Contains(summaryState.Institutions, i => i.Name == "IFF CENTRO" && i.Count == 1);
    }
}
