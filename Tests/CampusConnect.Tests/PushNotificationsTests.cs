using System.Reflection;
using System.Security.Claims;
using System.Text.Json;
using CampusConnect.Controllers;
using CampusConnect.Models;
using CampusConnect.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit;

namespace CampusConnect.Tests;

public class PushNotificationsTests
{
    private sealed class FakeWebPushTransport : IWebPushTransport
    {
        private readonly Func<PushSubscription, string, PushSendOutcome> _handler;
        public List<(string UserId, string Endpoint, string PayloadJson)> Sent { get; } = [];

        public FakeWebPushTransport(Func<PushSubscription, string, PushSendOutcome>? handler = null)
        {
            _handler = handler ?? ((_, _) => PushSendOutcome.Sent);
        }

        public Task<PushSendOutcome> SendAsync(PushSubscription subscription, string payloadJson, CancellationToken ct)
        {
            var outcome = _handler(subscription, payloadJson);
            if (outcome == PushSendOutcome.Sent)
            {
                Sent.Add((subscription.UserId, subscription.Endpoint, payloadJson));
            }
            return Task.FromResult(outcome);
        }
    }

    private static ApplicationDbContext CreateDb()
    {
        var options = new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString("N"))
            .Options;
        return new ApplicationDbContext(options);
    }

    private static PushSettings CreateConfiguredSettings(int maxPerUser = 5) => new()
    {
        Subject = "mailto:admin@campusconnect.local",
        PublicKey = "BEl62iUYgUivxIkv69yViEuiBIa-Ib9-SkvMeAtA3LFgDzkrxZJjSgSnfckjBJuBkr3qBUYIHBQFLXYp5Nksh8",
        PrivateKey = "fake-private-key-for-unit-tests",
        MaxSubscriptionsPerUser = maxPerUser
    };

    private static string ValidP256dh()
    {
        var bytes = new byte[65];
        bytes[0] = 0x04;
        for (int i = 1; i < bytes.Length; i++) bytes[i] = (byte)i;
        return Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
    }

    private static string ValidAuth()
    {
        var bytes = Enumerable.Range(1, 16).Select(i => (byte)i).ToArray();
        return Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
    }

    [Fact]
    public async Task SendRouteAdvanceAsync_FiltersStrictlyByReturnConfirmationAndSameRoute()
    {
        using var db = CreateDb();
        var today = new DateOnly(2026, 12, 8);
        const string uffRoute = "UFF, FMC, ISECENSA, IPE, UNIFLU1, UENF";
        const string av28Route = "AV.28";

        db.Users.AddRange(
            new ApplicationUser { Id = "u-round", UserName = "u1@t", Email = "u1@t", Nome = "Ana", Sobrenome = "A", Rota = uffRoute },
            new ApplicationUser { Id = "u-retonly", UserName = "u2@t", Email = "u2@t", Nome = "Bia", Sobrenome = "B", Rota = "  uff, fmc, isecensa, ipe, uniflu1, uenf " },
            new ApplicationUser { Id = "u-outonly", UserName = "u3@t", Email = "u3@t", Nome = "Caio", Sobrenome = "C", Rota = uffRoute },
            new ApplicationUser { Id = "u-noconf", UserName = "u4@t", Email = "u4@t", Nome = "Dani", Sobrenome = "D", Rota = uffRoute },
            new ApplicationUser { Id = "u-universo", UserName = "u5@t", Email = "u5@t", Nome = "Edu", Sobrenome = "E", Rota = av28Route, Instituicao = "UNIVERSO" }
        );

        db.DailyTripEntries.AddRange(
            new DailyTripEntry { UserId = "u-round", TripDate = today, Mode = TripMode.RoundTrip },
            new DailyTripEntry { UserId = "u-retonly", TripDate = today, Mode = TripMode.ReturnOnly },
            new DailyTripEntry { UserId = "u-outonly", TripDate = today, Mode = TripMode.OutboundOnly },
            new DailyTripEntry { UserId = "u-universo", TripDate = today, Mode = TripMode.RoundTrip }
        );

        var now = DateTime.UtcNow;
        foreach (var uid in new[] { "u-round", "u-retonly", "u-outonly", "u-noconf", "u-universo" })
        {
            var ep = $"https://fcm.googleapis.com/fcm/send/{uid}";
            db.PushSubscriptions.Add(new PushSubscription
            {
                UserId = uid,
                Endpoint = ep,
                EndpointHash = PushSubscriptionValidator.ComputeEndpointHash(ep),
                P256dh = ValidP256dh(),
                Auth = ValidAuth(),
                CreatedAtUtc = now,
                LastUpdatedAtUtc = now
            });
        }
        await db.SaveChangesAsync();

        var transport = new FakeWebPushTransport();
        var service = new PushNotificationService(
            db,
            Options.Create(CreateConfiguredSettings()),
            transport,
            TimeProvider.System,
            NullLogger<PushNotificationService>.Instance);

        await service.SendRouteAdvanceAsync(new RoutePushJob(
            today,
            uffRoute,
            "UENF",
            "IPE",
            "21:35",
            Completed: false));

        var sentUserIds = transport.Sent.Select(s => s.UserId).OrderBy(x => x).ToList();
        Assert.Equal(new[] { "u-retonly", "u-round" }, sentUserIds);

        using var doc = JsonDocument.Parse(transport.Sent[0].PayloadJson);
        Assert.Equal("Campus Connect · Volta", doc.RootElement.GetProperty("title").GetString());
        Assert.Contains("Saiu de UENF às 21:35", doc.RootElement.GetProperty("body").GetString());
        Assert.Contains("Próxima parada: IPE", doc.RootElement.GetProperty("body").GetString());
        Assert.False(doc.RootElement.GetProperty("completed").GetBoolean());
    }

    [Theory]
    [InlineData("http://fcm.googleapis.com/fcm/send/abc", false)]
    [InlineData("https://127.0.0.1/push", false)]
    [InlineData("https://169.254.169.254/latest/meta-data", false)]
    [InlineData("https://fcm.googleapis.com:8443/fcm/send/abc", false)]
    [InlineData("https://user:pass@fcm.googleapis.com/fcm/send/abc", false)]
    [InlineData("https://evil.example/push", false)]
    [InlineData("https://fcm.googleapis.com/fcm/send/abc", true)]
    [InlineData("https://web.push.apple.com/QHS...", true)]
    [InlineData("https://updates.push.services.mozilla.com/wpush/v2/abc", true)]
    public void PushSubscriptionValidator_EnforcesAntiSsrfAllowlist(string endpoint, bool expectedValid)
    {
        var settings = CreateConfiguredSettings();
        var valid = PushSubscriptionValidator.ValidateEndpoint(endpoint, settings, out _, out _);
        Assert.Equal(expectedValid, valid);
    }

    [Fact]
    public void PushSubscriptionValidator_ValidatesP256dhAndAuthKeys()
    {
        Assert.True(PushSubscriptionValidator.ValidateKeys(ValidP256dh(), ValidAuth(), out _, out _, out _));
        Assert.False(PushSubscriptionValidator.ValidateKeys("invalid", ValidAuth(), out _, out _, out _));
        Assert.False(PushSubscriptionValidator.ValidateKeys(ValidP256dh(), "short", out _, out _, out _));

        // 65 bytes mas sem prefixo 0x04
        var badPrefix = new byte[65];
        badPrefix[0] = 0x02;
        var badKey = Convert.ToBase64String(badPrefix).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        Assert.False(PushSubscriptionValidator.ValidateKeys(badKey, ValidAuth(), out _, out _, out _));
    }

    [Fact]
    public async Task SendRouteAdvanceAsync_Removes410GoneSubscription_WithoutStoppingOthers()
    {
        using var db = CreateDb();
        var today = new DateOnly(2026, 12, 8);

        db.Users.AddRange(
            new ApplicationUser { Id = "u1", UserName = "u1@t", Email = "u1@t", Nome = "Ana", Sobrenome = "A", Rota = "AV.28" },
            new ApplicationUser { Id = "u2", UserName = "u2@t", Email = "u2@t", Nome = "Bia", Sobrenome = "B", Rota = "AV.28" }
        );
        db.DailyTripEntries.AddRange(
            new DailyTripEntry { UserId = "u1", TripDate = today, Mode = TripMode.ReturnOnly },
            new DailyTripEntry { UserId = "u2", TripDate = today, Mode = TripMode.RoundTrip }
        );

        var ep1 = "https://fcm.googleapis.com/fcm/send/expired";
        var ep2 = "https://fcm.googleapis.com/fcm/send/active";
        var now = DateTime.UtcNow;
        db.PushSubscriptions.AddRange(
            new PushSubscription { UserId = "u1", Endpoint = ep1, EndpointHash = PushSubscriptionValidator.ComputeEndpointHash(ep1), P256dh = ValidP256dh(), Auth = ValidAuth(), CreatedAtUtc = now, LastUpdatedAtUtc = now },
            new PushSubscription { UserId = "u2", Endpoint = ep2, EndpointHash = PushSubscriptionValidator.ComputeEndpointHash(ep2), P256dh = ValidP256dh(), Auth = ValidAuth(), CreatedAtUtc = now, LastUpdatedAtUtc = now }
        );
        await db.SaveChangesAsync();

        var transport = new FakeWebPushTransport((sub, _) =>
            sub.UserId == "u1" ? PushSendOutcome.Gone : PushSendOutcome.Sent);

        var service = new PushNotificationService(
            db,
            Options.Create(CreateConfiguredSettings()),
            transport,
            TimeProvider.System,
            NullLogger<PushNotificationService>.Instance);

        await service.SendRouteAdvanceAsync(new RoutePushJob(today, "AV.28", "UNIFLU2", null, "22:05", Completed: true));

        Assert.Single(transport.Sent);
        Assert.Equal("u2", transport.Sent[0].UserId);
        Assert.Single(await db.PushSubscriptions.ToListAsync());
        Assert.Equal("u2", (await db.PushSubscriptions.SingleAsync()).UserId);
    }

    [Fact]
    public async Task SubscribeAsync_UpsertsExistingEndpoint_AndEnforcesMaxPerUser()
    {
        using var db = CreateDb();
        var clock = new FakeTimeProvider(DateTimeOffset.UtcNow);
        clock.SetLocalSaoPaulo(2026, 12, 8, 21, 0, 0);
        var transport = new FakeWebPushTransport();
        var service = new PushNotificationService(
            db,
            Options.Create(CreateConfiguredSettings(maxPerUser: 2)),
            transport,
            clock,
            NullLogger<PushNotificationService>.Instance);

        var p256dh = ValidP256dh();
        var auth = ValidAuth();

        var (st1, res1, _) = await service.SubscribeAsync("u1", new PushSubscribeRequest
        {
            Endpoint = "https://fcm.googleapis.com/fcm/send/ep1",
            Keys = new PushSubscriptionKeysRequest { P256dh = p256dh, Auth = auth }
        }, "Agent1");
        Assert.Equal(200, st1);
        Assert.Equal(1, res1!.ActiveDeviceCount);

        clock.SetLocalSaoPaulo(2026, 12, 8, 21, 1, 0);
        await service.SubscribeAsync("u1", new PushSubscribeRequest
        {
            Endpoint = "https://fcm.googleapis.com/fcm/send/ep2",
            Keys = new PushSubscriptionKeysRequest { P256dh = p256dh, Auth = auth }
        }, "Agent2");

        clock.SetLocalSaoPaulo(2026, 12, 8, 21, 2, 0);
        var (st3, res3, _) = await service.SubscribeAsync("u1", new PushSubscribeRequest
        {
            Endpoint = "https://fcm.googleapis.com/fcm/send/ep3",
            Keys = new PushSubscriptionKeysRequest { P256dh = p256dh, Auth = auth }
        }, "Agent3");
        Assert.Equal(200, st3);
        Assert.Equal(2, res3!.ActiveDeviceCount);
        Assert.DoesNotContain(await db.PushSubscriptions.ToListAsync(), s => s.Endpoint.EndsWith("/ep1"));

        // Upsert no mesmo endpoint para outro usuário transfere sem duplicar
        var (st4, res4, _) = await service.SubscribeAsync("u2", new PushSubscribeRequest
        {
            Endpoint = "https://fcm.googleapis.com/fcm/send/ep2",
            Keys = new PushSubscriptionKeysRequest { P256dh = p256dh, Auth = auth }
        }, "Agent4");
        Assert.Equal(200, st4);
        Assert.Equal(1, res4!.ActiveDeviceCount);
        Assert.Equal(2, await db.PushSubscriptions.CountAsync());
    }

    [Fact]
    public async Task AdvanceAsync_EnqueuesPushJob_AndDoesNotFailWhenProviderFails()
    {
        using var db = CreateDb();
        var clock = new FakeTimeProvider(DateTimeOffset.UtcNow);
        clock.SetLocalSaoPaulo(2026, 12, 8, 21, 35, 0);

        db.Users.Add(new ApplicationUser { Id = "drv", UserName = "drv@t", Email = "drv@t", Nome = "Carlos", Sobrenome = "M", Rota = "AV.28" });
        await db.SaveChangesAsync();

        var queue = new PushNotificationQueue();
        var routeService = new RouteTrackerService(db, Options.Create(new TransportSettings()), clock, queue);

        await routeService.ClaimAsync("drv", isAdmin: false, "AV.28");
        var (status, ok, err) = await routeService.AdvanceAsync("drv", isAdmin: false, "AV.28", expectedStopIndex: 0);

        Assert.Equal(200, status);
        Assert.Null(err);
        Assert.True(ok!.Changed);

        // Verifica que o job foi enfileirado e falha no transport não afeta o AdvanceAsync
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(1));
        RoutePushJob? dequeued = null;
        await foreach (var job in queue.ReadAllAsync(cts.Token))
        {
            dequeued = job;
            break;
        }

        Assert.NotNull(dequeued);
        Assert.Equal("AV.28", dequeued!.RouteName);
        Assert.Equal("Cidade das Crianças", dequeued.StopName);
        Assert.Equal("IFF CENTRO", dequeued.NextStopName);
        Assert.False(dequeued.Completed);

        var failingTransport = new FakeWebPushTransport((_, _) => PushSendOutcome.Failed);
        var pushService = new PushNotificationService(
            db,
            Options.Create(CreateConfiguredSettings()),
            failingTransport,
            clock,
            NullLogger<PushNotificationService>.Instance);

        await pushService.SendRouteAdvanceAsync(dequeued);
    }

    [Fact]
    public void PushController_HasExpectedAuthorizationAndRateLimitAttributes()
    {
        var auth = typeof(PushController).GetCustomAttribute<AuthorizeAttribute>();
        Assert.NotNull(auth);

        var statusMethod = typeof(PushController).GetMethod(nameof(PushController.Status))!;
        Assert.NotNull(statusMethod.GetCustomAttribute<HttpGetAttribute>());

        var subMethod = typeof(PushController).GetMethod(nameof(PushController.Subscribe))!;
        Assert.NotNull(subMethod.GetCustomAttribute<HttpPostAttribute>());
        Assert.Equal("push-manage", subMethod.GetCustomAttribute<EnableRateLimitingAttribute>()?.PolicyName);

        var unsubMethod = typeof(PushController).GetMethod(nameof(PushController.Unsubscribe))!;
        Assert.NotNull(unsubMethod.GetCustomAttribute<HttpPostAttribute>());
        Assert.Equal("push-manage", unsubMethod.GetCustomAttribute<EnableRateLimitingAttribute>()?.PolicyName);
    }
}
