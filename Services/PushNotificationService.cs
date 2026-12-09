using System.Net;
using System.Text;
using System.Text.Json;
using CampusConnect.Models;
using Lib.Net.Http.WebPush;
using Lib.Net.Http.WebPush.Authentication;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using PushSubscriptionEntity = CampusConnect.Models.PushSubscription;
using WebPushSubscription = Lib.Net.Http.WebPush.PushSubscription;

namespace CampusConnect.Services;

public enum PushSendOutcome
{
    Sent,
    Gone,
    Failed
}

public interface IWebPushTransport
{
    Task<PushSendOutcome> SendAsync(PushSubscriptionEntity subscription, string payloadJson, CancellationToken ct);
}

public sealed class LibWebPushTransport : IWebPushTransport
{
    private readonly IHttpClientFactory _httpClientFactory;
    private readonly PushSettings _settings;
    private readonly ILogger<LibWebPushTransport> _logger;

    public LibWebPushTransport(
        IHttpClientFactory httpClientFactory,
        IOptions<PushSettings> options,
        ILogger<LibWebPushTransport> logger)
    {
        _httpClientFactory = httpClientFactory;
        _settings = options.Value;
        _logger = logger;
    }

    public async Task<PushSendOutcome> SendAsync(
        PushSubscriptionEntity subscription,
        string payloadJson,
        CancellationToken ct)
    {
        try
        {
            var httpClient = _httpClientFactory.CreateClient("WebPush");
            var client = new PushServiceClient(httpClient)
            {
                DefaultAuthentication = new VapidAuthentication(_settings.PublicKey, _settings.PrivateKey)
                {
                    Subject = _settings.Subject
                }
            };

            var webPushSub = new WebPushSubscription
            {
                Endpoint = subscription.Endpoint,
                Keys = new Dictionary<string, string>
                {
                    ["p256dh"] = subscription.P256dh,
                    ["auth"] = subscription.Auth
                }
            };

            var message = new PushMessage(payloadJson)
            {
                TimeToLive = 3600
            };

            await client.RequestPushMessageDeliveryAsync(webPushSub, message, ct);
            return PushSendOutcome.Sent;
        }
        catch (PushServiceClientException ex) when (ex.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Gone)
        {
            return PushSendOutcome.Gone;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Falha ao enviar push para inscrição {SubscriptionId}.", subscription.Id);
            return PushSendOutcome.Failed;
        }
    }
}

public sealed class PushNotificationService
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    private readonly ApplicationDbContext _db;
    private readonly PushSettings _settings;
    private readonly IWebPushTransport _transport;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<PushNotificationService> _logger;

    public PushNotificationService(
        ApplicationDbContext db,
        IOptions<PushSettings> options,
        IWebPushTransport transport,
        TimeProvider timeProvider,
        ILogger<PushNotificationService> logger)
    {
        _db = db;
        _settings = options.Value;
        _transport = transport;
        _timeProvider = timeProvider;
        _logger = logger;
    }

    public async Task<PushStatusResponse> GetStatusAsync(string userId, CancellationToken ct = default)
    {
        var count = await _db.PushSubscriptions
            .AsNoTracking()
            .CountAsync(s => s.UserId == userId, ct);

        return new PushStatusResponse
        {
            Enabled = _settings.IsConfigured,
            VapidPublicKey = _settings.IsConfigured ? _settings.PublicKey : string.Empty,
            ActiveDeviceCount = count
        };
    }

    public async Task<(int StatusCode, PushSubscriptionActionResponse? Success, ApiErrorResponse? Error)> SubscribeAsync(
        string userId,
        PushSubscribeRequest? request,
        string? userAgent,
        CancellationToken ct = default)
    {
        if (!_settings.IsConfigured)
        {
            return (StatusCodes.Status503ServiceUnavailable, null, new ApiErrorResponse
            {
                Code = "push_disabled",
                Message = "Notificações push não estão configuradas no servidor."
            });
        }

        if (!PushSubscriptionValidator.ValidateEndpoint(request?.Endpoint, _settings, out var endpoint, out var endpointErr))
        {
            return (StatusCodes.Status400BadRequest, null, new ApiErrorResponse
            {
                Code = "invalid_endpoint",
                Message = endpointErr ?? "Endpoint inválido."
            });
        }

        if (!PushSubscriptionValidator.ValidateKeys(request?.Keys?.P256dh, request?.Keys?.Auth, out var p256dh, out var auth, out var keysErr))
        {
            return (StatusCodes.Status400BadRequest, null, new ApiErrorResponse
            {
                Code = "invalid_keys",
                Message = keysErr ?? "Chaves inválidas."
            });
        }

        var nowUtc = _timeProvider.GetUtcNow().UtcDateTime;
        var hash = PushSubscriptionValidator.ComputeEndpointHash(endpoint);
        var truncatedUa = string.IsNullOrWhiteSpace(userAgent)
            ? null
            : (userAgent.Trim().Length > 255 ? userAgent.Trim()[..255] : userAgent.Trim());

        var existing = await _db.PushSubscriptions
            .FirstOrDefaultAsync(s => s.EndpointHash == hash, ct);

        if (existing is not null)
        {
            existing.UserId = userId;
            existing.Endpoint = endpoint;
            existing.P256dh = p256dh;
            existing.Auth = auth;
            existing.UserAgent = truncatedUa;
            existing.LastUpdatedAtUtc = nowUtc;
        }
        else
        {
            var maxSubs = Math.Max(1, _settings.MaxSubscriptionsPerUser);
            var userSubs = await _db.PushSubscriptions
                .Where(s => s.UserId == userId)
                .OrderBy(s => s.LastUpdatedAtUtc)
                .ThenBy(s => s.Id)
                .ToListAsync(ct);

            while (userSubs.Count >= maxSubs)
            {
                var oldest = userSubs[0];
                _db.PushSubscriptions.Remove(oldest);
                userSubs.RemoveAt(0);
            }

            _db.PushSubscriptions.Add(new PushSubscriptionEntity
            {
                UserId = userId,
                Endpoint = endpoint,
                EndpointHash = hash,
                P256dh = p256dh,
                Auth = auth,
                UserAgent = truncatedUa,
                CreatedAtUtc = nowUtc,
                LastUpdatedAtUtc = nowUtc
            });
        }

        await _db.SaveChangesAsync(ct);

        var activeCount = await _db.PushSubscriptions
            .AsNoTracking()
            .CountAsync(s => s.UserId == userId, ct);

        return (StatusCodes.Status200OK, new PushSubscriptionActionResponse
        {
            Subscribed = true,
            ActiveDeviceCount = activeCount,
            Message = "Alertas da volta ativados neste aparelho."
        }, null);
    }

    public async Task<(int StatusCode, PushSubscriptionActionResponse? Success, ApiErrorResponse? Error)> UnsubscribeAsync(
        string userId,
        PushUnsubscribeRequest? request,
        CancellationToken ct = default)
    {
        if (!PushSubscriptionValidator.ValidateEndpoint(request?.Endpoint, _settings, out var endpoint, out var endpointErr))
        {
            return (StatusCodes.Status400BadRequest, null, new ApiErrorResponse
            {
                Code = "invalid_endpoint",
                Message = endpointErr ?? "Endpoint inválido."
            });
        }

        var hash = PushSubscriptionValidator.ComputeEndpointHash(endpoint);
        var existing = await _db.PushSubscriptions
            .FirstOrDefaultAsync(s => s.EndpointHash == hash && s.UserId == userId, ct);

        if (existing is not null)
        {
            _db.PushSubscriptions.Remove(existing);
            await _db.SaveChangesAsync(ct);
        }

        var activeCount = await _db.PushSubscriptions
            .AsNoTracking()
            .CountAsync(s => s.UserId == userId, ct);

        return (StatusCodes.Status200OK, new PushSubscriptionActionResponse
        {
            Subscribed = false,
            ActiveDeviceCount = activeCount,
            Message = "Alertas da volta desativados neste aparelho."
        }, null);
    }

    public async Task SendRouteAdvanceAsync(RoutePushJob job, CancellationToken ct = default)
    {
        if (!_settings.IsConfigured)
        {
            return;
        }

        var normalizedRoute = job.RouteName.Trim();

        var returnUserIds = await _db.DailyTripEntries
            .AsNoTracking()
            .Where(e => e.TripDate == job.TripDate && e.Mode != TripMode.OutboundOnly)
            .Select(e => e.UserId)
            .Distinct()
            .ToListAsync(ct);

        if (returnUserIds.Count == 0)
        {
            return;
        }

        var candidateSubs = await _db.PushSubscriptions
            .Include(s => s.User)
            .Where(s => returnUserIds.Contains(s.UserId))
            .ToListAsync(ct);

        var targets = candidateSubs
            .Where(s => s.User is not null &&
                        string.Equals(s.User.Rota?.Trim(), normalizedRoute, StringComparison.OrdinalIgnoreCase))
            .ToList();

        if (targets.Count == 0)
        {
            return;
        }

        var body = job.Completed
            ? $"Saiu de {job.StopName} às {job.DepartedAtLocalTime}. Retorno concluído."
            : $"Saiu de {job.StopName} às {job.DepartedAtLocalTime}. Próxima parada: {job.NextStopName}.";

        var payloadJson = JsonSerializer.Serialize(new
        {
            title = "Campus Connect · Volta",
            body,
            url = "/",
            tag = $"campusconnect-route-{Slugify(normalizedRoute)}",
            routeName = normalizedRoute,
            stopName = job.StopName,
            completed = job.Completed
        }, JsonOptions);

        var expired = new List<PushSubscriptionEntity>();
        foreach (var sub in targets)
        {
            var outcome = await _transport.SendAsync(sub, payloadJson, ct);
            if (outcome == PushSendOutcome.Gone)
            {
                expired.Add(sub);
            }
        }

        if (expired.Count > 0)
        {
            _db.PushSubscriptions.RemoveRange(expired);
            await _db.SaveChangesAsync(ct);
            _logger.LogInformation("Removidas {Count} inscrições push expiradas (404/410).", expired.Count);
        }
    }

    private static string Slugify(string value)
    {
        var sb = new StringBuilder(value.Length);
        var lastDash = false;
        foreach (var ch in value.ToLowerInvariant())
        {
            if (char.IsLetterOrDigit(ch))
            {
                sb.Append(ch);
                lastDash = false;
            }
            else if (!lastDash && sb.Length > 0)
            {
                sb.Append('-');
                lastDash = true;
            }
        }
        return sb.ToString().Trim('-');
    }
}
