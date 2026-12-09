using System.Reflection;
using System.Security.Claims;
using System.Text;
using CampusConnect.Controllers;
using CampusConnect.Models;
using CampusConnect.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit;

namespace CampusConnect.Tests;

public class SecurityHardeningTests
{
    private sealed class FakeTempDataProvider : ITempDataProvider
    {
        public IDictionary<string, object> LoadTempData(HttpContext context) => new Dictionary<string, object>();
        public void SaveTempData(HttpContext context, IDictionary<string, object> values) { }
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

    private static ControllerContext BuildUserContext(string userId, string role)
    {
        var httpContext = new DefaultHttpContext
        {
            User = new ClaimsPrincipal(new ClaimsIdentity(
            [
                new Claim(ClaimTypes.NameIdentifier, userId),
                new Claim(ClaimTypes.Role, role)
            ], "Test"))
        };
        return new ControllerContext { HttpContext = httpContext };
    }

    [Fact]
    public void AuthAndAdminEndpoints_HaveExpectedHttpMethods_RateLimits_AndNoResetPasswordPost()
    {
        var logoutMethod = typeof(AccountController).GetMethod(nameof(AccountController.Logout));
        Assert.NotNull(logoutMethod);
        Assert.NotNull(logoutMethod!.GetCustomAttribute<HttpPostAttribute>());

        var deleteMethod = typeof(UsersController).GetMethod(nameof(UsersController.DeleteAccount));
        Assert.NotNull(deleteMethod);
        Assert.NotNull(deleteMethod!.GetCustomAttribute<HttpPostAttribute>());
        var deleteAuth = deleteMethod.GetCustomAttribute<AuthorizeAttribute>();
        Assert.NotNull(deleteAuth);
        Assert.Equal("admin", deleteAuth!.Roles);

        var resetPasswordPosts = typeof(AccountController)
            .GetMethods()
            .Where(m => m.Name == "ResetPassword" && m.GetCustomAttribute<HttpPostAttribute>() != null)
            .ToList();
        Assert.Empty(resetPasswordPosts);

        var loginPost = typeof(AccountController)
            .GetMethods()
            .Single(m => m.Name == nameof(AccountController.Login) && m.GetCustomAttribute<HttpPostAttribute>() != null);
        Assert.Equal("auth-login", loginPost.GetCustomAttribute<EnableRateLimitingAttribute>()?.PolicyName);

        var registerPost = typeof(AccountController)
            .GetMethods()
            .Single(m => m.Name == nameof(AccountController.Register) && m.GetCustomAttribute<HttpPostAttribute>() != null);
        Assert.Equal("auth-register", registerPost.GetCustomAttribute<EnableRateLimitingAttribute>()?.PolicyName);

        var passwordPost = typeof(AccountController)
            .GetMethods()
            .Single(m => m.Name == nameof(AccountController.Password) && m.GetCustomAttribute<HttpPostAttribute>() != null);
        Assert.Equal("auth-password", passwordPost.GetCustomAttribute<EnableRateLimitingAttribute>()?.PolicyName);

        var callPdf = typeof(ReportController).GetMethod(nameof(ReportController.CallPdf))!;
        Assert.Equal("pdf-export", callPdf.GetCustomAttribute<EnableRateLimitingAttribute>()?.PolicyName);

        var fullReport = typeof(ReportController).GetMethod(nameof(ReportController.GenerateReportFull))!;
        Assert.Equal("pdf-export", fullReport.GetCustomAttribute<EnableRateLimitingAttribute>()?.PolicyName);
        Assert.DoesNotContain(fullReport.GetParameters(), p => p.Name == "attendanceList");
    }

    [Fact]
    public async Task UsersController_EditRole_BlocksDemotingLastAdmin_AndUpdatesSecurityStamp()
    {
        using var db = CreateDb();
        var (userManager, roleManager) = CreateManagers(db);
        foreach (var r in new[] { "admin", "aluno", "motorista" })
            await roleManager.CreateAsync(new IdentityRole(r));

        var admin1 = new ApplicationUser { UserName = "a1@test.local", Email = "a1@test.local", Nome = "Admin", Sobrenome = "Um" };
        var admin2 = new ApplicationUser { UserName = "a2@test.local", Email = "a2@test.local", Nome = "Admin", Sobrenome = "Dois" };
        Assert.True((await userManager.CreateAsync(admin1, "Senha@1234!")).Succeeded);
        Assert.True((await userManager.CreateAsync(admin2, "Senha@1234!")).Succeeded);
        Assert.True((await userManager.AddToRoleAsync(admin1, "admin")).Succeeded);
        Assert.True((await userManager.AddToRoleAsync(admin2, "admin")).Succeeded);

        var tripService = new TripListService(db, Options.Create(new TransportSettings()), new FakeTimeProvider(DateTimeOffset.UtcNow));
        var controller = new UsersController(userManager, roleManager, tripService)
        {
            ControllerContext = BuildUserContext(admin1.Id, "admin"),
            TempData = new TempDataDictionary(new DefaultHttpContext(), new FakeTempDataProvider())
        };

        var stampBefore = admin2.SecurityStamp;
        await controller.EditRole(admin2.Id, "aluno");

        Assert.True(await userManager.IsInRoleAsync(admin2, "aluno"));
        Assert.False(await userManager.IsInRoleAsync(admin2, "admin"));
        Assert.NotEqual(stampBefore, admin2.SecurityStamp);

        // Agora admin1 é o único admin; nem outro admin (simulado no contexto) pode rebaixar o último admin
        controller.ControllerContext = BuildUserContext(admin2.Id, "admin");
        await controller.EditRole(admin1.Id, "aluno");

        Assert.True(await userManager.IsInRoleAsync(admin1, "admin"));
        Assert.Equal("Não é possível remover ou rebaixar o único administrador ativo.", controller.TempData["ErrorMessage"]);
    }

    [Fact]
    public async Task UsersController_DeleteAccount_BlocksDeletingLastAdmin()
    {
        using var db = CreateDb();
        var (userManager, roleManager) = CreateManagers(db);
        foreach (var r in new[] { "admin", "aluno", "motorista" })
            await roleManager.CreateAsync(new IdentityRole(r));

        var admin1 = new ApplicationUser { UserName = "a1@test.local", Email = "a1@test.local", Nome = "Admin", Sobrenome = "Um" };
        var aluno = new ApplicationUser { UserName = "u1@test.local", Email = "u1@test.local", Nome = "Aluno", Sobrenome = "Um" };
        Assert.True((await userManager.CreateAsync(admin1, "Senha@1234!")).Succeeded);
        Assert.True((await userManager.CreateAsync(aluno, "Senha@1234!")).Succeeded);
        Assert.True((await userManager.AddToRoleAsync(admin1, "admin")).Succeeded);
        Assert.True((await userManager.AddToRoleAsync(aluno, "aluno")).Succeeded);

        var tripService = new TripListService(db, Options.Create(new TransportSettings()), new FakeTimeProvider(DateTimeOffset.UtcNow));
        var controller = new UsersController(userManager, roleManager, tripService)
        {
            ControllerContext = BuildUserContext(aluno.Id, "admin"),
            TempData = new TempDataDictionary(new DefaultHttpContext(), new FakeTempDataProvider())
        };

        await controller.DeleteAccount(admin1.Id);

        Assert.NotNull(await userManager.FindByIdAsync(admin1.Id));
        Assert.Equal("Não é possível remover ou rebaixar o único administrador ativo.", controller.TempData["ErrorMessage"]);
    }

    [Fact]
    public async Task RouteTracker_ClaimAsync_Returns409_WhenRouteAlreadyCompleted()
    {
        using var db = CreateDb();
        var clock = new FakeTimeProvider(DateTimeOffset.UtcNow);
        clock.SetLocalSaoPaulo(2026, 12, 8, 21, 45, 0);
        var settings = new TransportSettings();
        var service = new RouteTrackerService(db, Options.Create(settings), clock);

        db.Users.AddRange(
            new ApplicationUser { Id = "m1", UserName = "m1@t.local", Email = "m1@t.local", Nome = "Motorista", Sobrenome = "Um", Rota = "AV.28" },
            new ApplicationUser { Id = "m2", UserName = "m2@t.local", Email = "m2@t.local", Nome = "Motorista", Sobrenome = "Dois", Rota = "AV.28" }
        );
        await db.SaveChangesAsync();

        var av28Stops = settings.GetEffectiveReturnRoutes().Single(r => r.RouteName == "AV.28").Stops.Count;
        await service.ClaimAsync("m1", isAdmin: false, "AV.28");
        for (int i = 0; i < av28Stops; i++)
        {
            var (st, _, _) = await service.AdvanceAsync("m1", isAdmin: false, "AV.28", i);
            Assert.Equal(200, st);
        }

        // Mesmo após liberar, a rota já foi concluída hoje e não pode ser assumida novamente
        await service.ReleaseAsync("m1", isAdmin: false, "AV.28");
        var (claimStatus, _, claimError) = await service.ClaimAsync("m2", isAdmin: false, "AV.28");

        Assert.Equal(409, claimStatus);
        Assert.NotNull(claimError);
        Assert.Equal("route_already_completed", claimError!.Code);
    }

    [Fact]
    public async Task AccountController_Profile_RequiresCurrentPasswordToChangeEmail_AndValidatesAllowlist()
    {
        var settings = new TransportSettings();
        Assert.True(CampusOptions.IsValidCidade("ITAOCARA"));
        Assert.False(CampusOptions.IsValidCidade("OUTRA_CIDADE"));
        Assert.True(CampusOptions.IsValidRota("AV.28", settings));
        Assert.False(CampusOptions.IsValidRota("ROTA_INEXISTENTE", settings));

        using var db = CreateDb();
        var (userManager, _) = CreateManagers(db);
        var user = new ApplicationUser
        {
            UserName = "aluno@test.local",
            Email = "aluno@test.local",
            Nome = "Maria",
            Sobrenome = "Silva",
            PhoneNumber = "(22) 99999-9999",
            Cidade = "ITAOCARA",
            Rota = "AV.28",
            Instituicao = "IFF CENTRO",
            Curso = "ADS",
            Matricula = "123",
            Periodo = "1/8"
        };
        Assert.True((await userManager.CreateAsync(user, "Senha@1234!")).Succeeded);

        var controller = new AccountController(userManager, null!, Options.Create(settings))
        {
            ControllerContext = BuildUserContext(user.Id, "aluno"),
            TempData = new TempDataDictionary(new DefaultHttpContext(), new FakeTempDataProvider())
        };

        var dto = new ProfileDto
        {
            Nome = "Maria",
            Sobrenome = "Silva",
            Email = "novo@test.local",
            Telefone = "(22) 99999-9999",
            Cidade = "ITAOCARA",
            Rota = "AV.28",
            Instituicao = "IFF CENTRO",
            Curso = "ADS",
            Matricula = "123",
            Periodo = "1/8",
            SenhaAtual = ""
        };

        await controller.Profile(dto);
        Assert.Equal("aluno@test.local", (await userManager.FindByIdAsync(user.Id))!.Email);
        Assert.Equal("Para alterar o e-mail, informe sua senha atual corretamente.", controller.TempData["ErrorMessage"]);

        dto.SenhaAtual = "Senha@1234!";
        await controller.Profile(dto);
        Assert.Equal("novo@test.local", (await userManager.FindByIdAsync(user.Id))!.Email);
        Assert.Equal("Perfil atualizado com sucesso", controller.TempData["SuccessMessage"]);
    }

    [Fact]
    public async Task DatabaseInitializer_DoesNotCreateHardcodedAdmin_AndDoesNotOverwriteExistingAdmin()
    {
        using var db = CreateDb();
        var (userManager, roleManager) = CreateManagers(db);

        var emptyConfig = new ConfigurationBuilder().Build();
        await DatabaseInitializer.SeedDataAscync(userManager, roleManager, emptyConfig);
        Assert.Empty(await db.Users.ToListAsync());

        var seedConfig = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["SeedAdmin:Email"] = "coord@campus.local",
                ["SeedAdmin:Password"] = "Admin@1234!"
            })
            .Build();

        await DatabaseInitializer.SeedDataAscync(userManager, roleManager, seedConfig);
        var admins = await userManager.GetUsersInRoleAsync("admin");
        Assert.Single(admins);
        Assert.Equal("coord@campus.local", admins[0].Email);

        var secondConfig = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["SeedAdmin:Email"] = "outro@campus.local",
                ["SeedAdmin:Password"] = "Admin@5678!"
            })
            .Build();

        await DatabaseInitializer.SeedDataAscync(userManager, roleManager, secondConfig);
        admins = await userManager.GetUsersInRoleAsync("admin");
        Assert.Single(admins);
        Assert.Null(await userManager.FindByEmailAsync("outro@campus.local"));
    }

    [Fact]
    public async Task ReportController_GenerateReportFull_ReadsDirectlyFromDatabase()
    {
        using var db = CreateDb();
        db.Users.AddRange(
            new ApplicationUser { Id = "u1", UserName = "u1@t.local", Email = "u1@t.local", Nome = "Ana", Sobrenome = "Lima", Cidade = "ITAOCARA", Rota = "AV.28", Instituicao = "IFF CENTRO" },
            new ApplicationUser { Id = "u2", UserName = "u2@t.local", Email = "u2@t.local", Nome = "Bruno", Sobrenome = "Reis", Cidade = "CAMBUCI", Rota = "AV.28", Instituicao = "UFF" }
        );
        await db.SaveChangesAsync();

        var tripService = new TripListService(db, Options.Create(new TransportSettings()), new FakeTimeProvider(DateTimeOffset.UtcNow));
        var controller = new ReportController(tripService, db)
        {
            ControllerContext = BuildUserContext("admin1", "admin")
        };

        var result = await controller.GenerateReportFull(
            instituicao: null,
            cidade: "ITAOCARA",
            rota: null,
            new SelectedFields { Nome = true, Cidade = true },
            CancellationToken.None);

        var fileResult = Assert.IsType<FileContentResult>(result);
        Assert.Equal("application/pdf", fileResult.ContentType);
        Assert.StartsWith("%PDF-", Encoding.ASCII.GetString(fileResult.FileContents, 0, 5));
    }
}
