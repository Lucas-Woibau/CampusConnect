using System.Reflection;
using CampusConnect.Controllers;
using CampusConnect.Models;
using CampusConnect.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit;

namespace CampusConnect.Tests;

public class RouteTrackerTests
{
    private static ApplicationDbContext CreateDb()
    {
        var options = new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString("N"))
            .Options;
        return new ApplicationDbContext(options);
    }

    private static RouteTrackerService CreateService(
        ApplicationDbContext db,
        FakeTimeProvider clock,
        TransportSettings? settings = null)
    {
        return new RouteTrackerService(db, Options.Create(settings ?? new TransportSettings()), clock);
    }

    private static TripListService CreateTripService(
        ApplicationDbContext db,
        FakeTimeProvider clock,
        TransportSettings? settings = null)
    {
        return new TripListService(db, Options.Create(settings ?? new TransportSettings()), clock);
    }

    private static async Task<ApplicationUser> AddUserAsync(
        ApplicationDbContext db,
        string id,
        string nome,
        string sobrenome,
        string rota = "AV.28",
        string instituicao = "IFF CENTRO")
    {
        var user = new ApplicationUser
        {
            Id = id,
            UserName = $"{id}@test.local",
            Email = $"{id}@test.local",
            Nome = nome,
            Sobrenome = sobrenome,
            Rota = rota,
            Instituicao = instituicao,
            Cidade = "ITAOCARA"
        };
        db.Users.Add(user);
        await db.SaveChangesAsync();
        return user;
    }

    // 1. Seed de papel motorista
    [Fact]
    public async Task DatabaseInitializer_SeedsMotoristaRole_WithoutDuplicatingExistingRoles()
    {
        using var db = CreateDb();
        using var roleStore = new RoleStore<IdentityRole>(db);
        using var roleManager = new RoleManager<IdentityRole>(
            roleStore,
            new[] { new RoleValidator<IdentityRole>() },
            new UpperInvariantLookupNormalizer(),
            new IdentityErrorDescriber(),
            NullLogger<RoleManager<IdentityRole>>.Instance);

        using var userStore = new UserStore<ApplicationUser>(db);
        using var userManager = new UserManager<ApplicationUser>(
            userStore,
            Options.Create(new IdentityOptions()),
            new PasswordHasher<ApplicationUser>(),
            Array.Empty<IUserValidator<ApplicationUser>>(),
            Array.Empty<IPasswordValidator<ApplicationUser>>(),
            new UpperInvariantLookupNormalizer(),
            new IdentityErrorDescriber(),
            null!,
            NullLogger<UserManager<ApplicationUser>>.Instance);

        await DatabaseInitializer.SeedDataAscync(userManager, roleManager);
        await DatabaseInitializer.SeedDataAscync(userManager, roleManager);

        var roleNames = await db.Roles.Select(r => r.Name).ToListAsync();
        Assert.Equal(1, roleNames.Count(n => n == "admin"));
        Assert.Equal(1, roleNames.Count(n => n == "aluno"));
        Assert.Equal(1, roleNames.Count(n => n == "motorista"));
    }

    // 2. Assumir rota livre e trava contra outro motorista
    [Fact]
    public async Task Claim_LocksRouteForDriver_AndReturns409ToSecondDriver()
    {
        using var db = CreateDb();
        var clock = new FakeTimeProvider(DateTimeOffset.UtcNow);
        clock.SetLocalSaoPaulo(2026, 12, 8, 21, 30, 0);
        var service = CreateService(db, clock);

        await AddUserAsync(db, "m1", "Carlos", "Silva");
        await AddUserAsync(db, "m2", "João", "Lima");

        var (st1, ok1, _) = await service.ClaimAsync("m1", isAdmin: false, "AV.28");
        Assert.Equal(200, st1);
        Assert.True(ok1!.Changed);
        Assert.Equal("Rota assumida para hoje.", ok1.Message);

        // Idempotente para o próprio dono
        var (stSame, okSame, _) = await service.ClaimAsync("m1", isAdmin: false, "AV.28");
        Assert.Equal(200, stSame);
        Assert.False(okSame!.Changed);
        Assert.Equal("Você já está conduzindo esta rota.", okSame.Message);

        // Bloqueado para outro motorista
        var (st2, _, err2) = await service.ClaimAsync("m2", isAdmin: false, "AV.28");
        Assert.Equal(409, st2);
        Assert.Equal("route_already_claimed", err2!.Code);
        Assert.Contains("Carlos Silva", err2.Message);
    }

    // 3. Motorista limitado a 1 rota ativa por vez
    [Fact]
    public async Task Claim_LimitsDriverToOneActiveRoute_UntilReleasedOrCompleted()
    {
        using var db = CreateDb();
        var clock = new FakeTimeProvider(DateTimeOffset.UtcNow);
        clock.SetLocalSaoPaulo(2026, 12, 8, 21, 30, 0);
        var service = CreateService(db, clock);

        await AddUserAsync(db, "m1", "Carlos", "Silva");

        var (st1, _, _) = await service.ClaimAsync("m1", isAdmin: false, "AV.28");
        Assert.Equal(200, st1);

        var (stBlocked, _, errBlocked) = await service.ClaimAsync("m1", isAdmin: false, "PORTELA");
        Assert.Equal(409, stBlocked);
        Assert.Equal("driver_already_has_active_route", errBlocked!.Code);

        // Após liberar AV.28, consegue assumir PORTELA
        var (stRel, _, _) = await service.ReleaseAsync("m1", isAdmin: false, "AV.28");
        Assert.Equal(200, stRel);

        var (st2, ok2, _) = await service.ClaimAsync("m1", isAdmin: false, "PORTELA");
        Assert.Equal(200, st2);
        Assert.True(ok2!.Changed);
    }

    // 4. Isolamento de escrita entre motoristas
    [Fact]
    public async Task WriteOperations_ByAnotherDriver_Return403RouteOwnedByAnotherDriver()
    {
        using var db = CreateDb();
        var clock = new FakeTimeProvider(DateTimeOffset.UtcNow);
        clock.SetLocalSaoPaulo(2026, 12, 8, 21, 30, 0);
        var service = CreateService(db, clock);

        await AddUserAsync(db, "m1", "Carlos", "Silva");
        await AddUserAsync(db, "m2", "João", "Lima");

        await service.ClaimAsync("m1", isAdmin: false, "AV.28");
        await service.AdvanceAsync("m1", isAdmin: false, "AV.28", 0);

        var (stAdv, _, errAdv) = await service.AdvanceAsync("m2", isAdmin: false, "AV.28", 1);
        Assert.Equal(403, stAdv);
        Assert.Equal("route_owned_by_another_driver", errAdv!.Code);

        var (stUndo, _, errUndo) = await service.UndoAsync("m2", isAdmin: false, "AV.28");
        Assert.Equal(403, stUndo);
        Assert.Equal("route_owned_by_another_driver", errUndo!.Code);

        var (stRel, _, errRel) = await service.ReleaseAsync("m2", isAdmin: false, "AV.28");
        Assert.Equal(403, stRel);
        Assert.Equal("route_owned_by_another_driver", errRel!.Code);
    }

    // 5. Fluxo completo de 1 toque + proteção contra clique duplo
    [Fact]
    public async Task Advance_FullFlowAndDoubleTapProtection_WorksCorrectly()
    {
        using var db = CreateDb();
        var clock = new FakeTimeProvider(DateTimeOffset.UtcNow);
        clock.SetLocalSaoPaulo(2026, 12, 8, 21, 30, 0);
        var service = CreateService(db, clock);

        await AddUserAsync(db, "m1", "Carlos", "Silva");
        await service.ClaimAsync("m1", isAdmin: false, "AV.28");

        // AV.28 tem 5 paradas (0..4)
        for (int i = 0; i < 5; i++)
        {
            clock.SetLocalSaoPaulo(2026, 12, 8, 21, 30 + i, 0);
            var (st, ok, _) = await service.AdvanceAsync("m1", isAdmin: false, "AV.28", expectedStopIndex: i);
            Assert.Equal(200, st);

            if (i == 0)
            {
                // Simula clique duplo enviando expectedStopIndex: 0 novamente
                var (stDup, _, errDup) = await service.AdvanceAsync("m1", isAdmin: false, "AV.28", expectedStopIndex: 0);
                Assert.Equal(409, stDup);
                Assert.Equal("stop_state_changed", errDup!.Code);
                Assert.Equal(1, errDup.State!.Routes.First(r => r.RouteName == "AV.28").NextStopIndex);
            }
            Assert.NotNull(ok);
        }

        var state = await service.GetStateAsync("m1", canOperate: true, isAdmin: false);
        var av28 = state.Routes.First(r => r.RouteName == "AV.28");
        Assert.Equal("completed", av28.Status);
        Assert.Equal(5, await db.DailyRouteStopEvents.CountAsync());

        // Tentar avançar após concluída
        var (stDone, _, errDone) = await service.AdvanceAsync("m1", isAdmin: false, "AV.28", expectedStopIndex: null);
        Assert.Equal(409, stDone);
        Assert.Equal("route_already_completed", errDone!.Code);
    }

    // 6. Desfazer 1 etapa (Undo)
    [Fact]
    public async Task Undo_RemovesOnlyLastStopEvent_AndReturns409WhenEmpty()
    {
        using var db = CreateDb();
        var clock = new FakeTimeProvider(DateTimeOffset.UtcNow);
        clock.SetLocalSaoPaulo(2026, 12, 8, 21, 30, 0);
        var service = CreateService(db, clock);

        await AddUserAsync(db, "m1", "Carlos", "Silva");
        await service.ClaimAsync("m1", isAdmin: false, "AV.28");

        var (stEmpty, _, errEmpty) = await service.UndoAsync("m1", isAdmin: false, "AV.28");
        Assert.Equal(409, stEmpty);
        Assert.Equal("nothing_to_undo", errEmpty!.Code);

        await service.AdvanceAsync("m1", isAdmin: false, "AV.28", 0);
        clock.SetLocalSaoPaulo(2026, 12, 8, 21, 35, 0);
        await service.AdvanceAsync("m1", isAdmin: false, "AV.28", 1);

        var (stUndo, okUndo, _) = await service.UndoAsync("m1", isAdmin: false, "AV.28");
        Assert.Equal(200, stUndo);
        Assert.Equal("Marcação de IFF CENTRO desfeita.", okUndo!.Message);

        var av28 = okUndo.State.Routes.First(r => r.RouteName == "AV.28");
        Assert.Equal(0, av28.CurrentStopIndex);
        Assert.Equal(1, av28.NextStopIndex);
        Assert.Equal("21:30", av28.Stops[0].DepartedTime);
        Assert.Single(await db.DailyRouteStopEvents.ToListAsync());
    }

    // 7. Liberar rota no meio do trajeto e retomar por outro motorista
    [Fact]
    public async Task Release_PreservesRecordedStops_AndAllowsNextDriverToResume()
    {
        using var db = CreateDb();
        var clock = new FakeTimeProvider(DateTimeOffset.UtcNow);
        clock.SetLocalSaoPaulo(2026, 12, 8, 21, 30, 0);
        var service = CreateService(db, clock);

        await AddUserAsync(db, "m1", "Carlos", "Silva");
        await AddUserAsync(db, "m2", "João", "Lima");
        await AddUserAsync(db, "adm", "Admin", "Supremo");

        await service.ClaimAsync("m1", isAdmin: false, "AV.28");
        await service.AdvanceAsync("m1", isAdmin: false, "AV.28", 0);
        clock.SetLocalSaoPaulo(2026, 12, 8, 21, 34, 0);
        await service.AdvanceAsync("m1", isAdmin: false, "AV.28", 1);

        // Admin libera rota de m1
        var (stRel, okRel, _) = await service.ReleaseAsync("adm", isAdmin: true, "AV.28");
        Assert.Equal(200, stRel);
        Assert.True(okRel!.Changed);

        var paused = okRel.State.Routes.First(r => r.RouteName == "AV.28");
        Assert.Equal("paused_unassigned", paused.Status);
        Assert.Equal(2, paused.NextStopIndex);

        // Motorista B assume e retoma da 3ª parada (index 2)
        await service.ClaimAsync("m2", isAdmin: false, "AV.28");
        var resumedState = await service.GetStateAsync("m2", canOperate: true, isAdmin: false);
        var av28 = resumedState.Routes.First(r => r.RouteName == "AV.28");
        Assert.Equal(2, av28.NextStopIndex);
        Assert.Equal("UNIVERSO", av28.NextStopName);
        Assert.Equal("21:30", av28.Stops[0].DepartedTime);
        Assert.Equal("21:34", av28.Stops[1].DepartedTime);
    }

    // 8. Visão do aluno e rota padrão + contagens
    [Fact]
    public async Task GetState_ResolvesDefaultRouteAndHidesCountsFromStudent()
    {
        using var db = CreateDb();
        var clock = new FakeTimeProvider(DateTimeOffset.UtcNow);
        clock.SetLocalSaoPaulo(2026, 12, 8, 14, 0, 0);
        var routeService = CreateService(db, clock);
        var tripService = CreateTripService(db, clock);
        var today = new DateOnly(2026, 12, 8);

        await AddUserAsync(db, "a1", "Ana", "Aluna", rota: "AV.28", instituicao: "IFF CENTRO");
        await AddUserAsync(db, "a2", "Bia", "Aluna", rota: "AV.28", instituicao: "IFF CENTRO");
        await AddUserAsync(db, "a3", "Caio", "Aluno", rota: "AV.28", instituicao: "IFF CENTRO");
        await AddUserAsync(db, "sem", "Sem", "Rota", rota: "ROTA_INEXISTENTE", instituicao: "UENF");

        await tripService.ConfirmAsync("a1", false, today, TripMode.RoundTrip);
        await tripService.ConfirmAsync("a2", false, today, TripMode.ReturnOnly);
        await tripService.ConfirmAsync("a3", false, today, TripMode.OutboundOnly); // excluído da volta

        var studentState = await routeService.GetStateAsync("a1", canOperate: false, isAdmin: false);
        Assert.Equal("AV.28", studentState.DefaultRouteName);
        Assert.All(studentState.Routes.SelectMany(r => r.Stops), s => Assert.Null(s.ConfirmedReturnCount));

        var fallbackState = await routeService.GetStateAsync("sem", canOperate: false, isAdmin: false);
        Assert.Equal("UFF, FMC, ISECENSA, IPE, UNIFLU1, UENF", fallbackState.DefaultRouteName);

        var driverState = await routeService.GetStateAsync("a1", canOperate: true, isAdmin: false);
        var av28 = driverState.Routes.First(r => r.RouteName == "AV.28");
        Assert.Null(av28.Stops[0].ConfirmedReturnCount); // Cidade das Crianças (sem instituição)
        Assert.Equal(2, av28.Stops[1].ConfirmedReturnCount); // IFF CENTRO: a1 + a2
        Assert.Equal(0, av28.Stops[2].ConfirmedReturnCount); // UNIVERSO
    }

    // 9. Auditoria de atributos de segurança por reflexão
    [Fact]
    public void SecurityAttributes_MatchAuthorizationMatrix()
    {
        // UsersController
        var usersClassAuth = typeof(UsersController).GetCustomAttribute<AuthorizeAttribute>();
        Assert.NotNull(usersClassAuth);
        Assert.Null(usersClassAuth!.Roles);

        foreach (var adminOnly in new[] { nameof(UsersController.Index), nameof(UsersController.EditRole), nameof(UsersController.DeleteAccount), nameof(UsersController.FullReport) })
        {
            var attr = typeof(UsersController).GetMethod(adminOnly)!.GetCustomAttribute<AuthorizeAttribute>();
            Assert.NotNull(attr);
            Assert.Equal("admin", attr!.Roles);
        }

        foreach (var driverOrAdmin in new[] { nameof(UsersController.Call), nameof(UsersController.CallData), nameof(UsersController.ToggleCheck), nameof(UsersController.SetTripVehicle) })
        {
            var attr = typeof(UsersController).GetMethod(driverOrAdmin)!.GetCustomAttribute<AuthorizeAttribute>();
            Assert.NotNull(attr);
            Assert.Equal("admin,motorista", attr!.Roles);
        }

        // ReportController
        var reportClassAuth = typeof(ReportController).GetCustomAttribute<AuthorizeAttribute>();
        Assert.NotNull(reportClassAuth);
        Assert.Null(reportClassAuth!.Roles);

        Assert.Equal("admin,motorista",
            typeof(ReportController).GetMethod(nameof(ReportController.CallPdf))!
                .GetCustomAttribute<AuthorizeAttribute>()!.Roles);
        Assert.Equal("admin",
            typeof(ReportController).GetMethod(nameof(ReportController.GenerateReportFull))!
                .GetCustomAttribute<AuthorizeAttribute>()!.Roles);

        // RouteTrackerController
        foreach (var action in new[] { nameof(RouteTrackerController.Claim), nameof(RouteTrackerController.Advance), nameof(RouteTrackerController.Undo), nameof(RouteTrackerController.Release) })
        {
            var method = typeof(RouteTrackerController).GetMethod(action)!;
            var auth = method.GetCustomAttribute<AuthorizeAttribute>();
            Assert.NotNull(auth);
            Assert.Equal("admin,motorista", auth!.Roles);
            Assert.NotNull(method.GetCustomAttribute<ValidateAntiForgeryTokenAttribute>());
        }
    }

    // 10. Validação de TransportSettings.ReturnRoutes
    [Fact]
    public void TransportSettings_ValidatesReturnRoutesAndProvidesDefaults()
    {
        var defaults = new TransportSettings();
        defaults.ValidateAndThrow();
        var effective = defaults.GetEffectiveReturnRoutes();
        Assert.Equal(3, effective.Count);

        var emptyStops = new TransportSettings
        {
            ReturnRoutes = [new RouteDefinitionSetting { RouteName = "R1", Stops = [] }]
        };
        Assert.Throws<InvalidOperationException>(() => emptyStops.ValidateAndThrow());

        var duplicateNames = new TransportSettings
        {
            ReturnRoutes =
            [
                new RouteDefinitionSetting { RouteName = "AV.28", Stops = [new RouteStopSetting { Name = "P1" }] },
                new RouteDefinitionSetting { RouteName = "av.28", Stops = [new RouteStopSetting { Name = "P2" }] }
            ]
        };
        Assert.Throws<InvalidOperationException>(() => duplicateNames.ValidateAndThrow());
    }
}
