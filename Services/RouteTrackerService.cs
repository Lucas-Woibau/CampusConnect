using System.Data;
using System.Globalization;
using CampusConnect.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.Options;

namespace CampusConnect.Services;

public sealed class RouteTrackerService
{
    private readonly ApplicationDbContext _db;
    private readonly TransportSettings _settings;
    private readonly TimeProvider _timeProvider;
    private readonly TimeZoneInfo _timeZone;
    private readonly IPushNotificationQueue? _pushQueue;

    public RouteTrackerService(
        ApplicationDbContext db,
        IOptions<TransportSettings> options,
        TimeProvider timeProvider,
        IPushNotificationQueue? pushQueue = null)
    {
        _db = db;
        _settings = options.Value;
        _timeProvider = timeProvider;
        _timeZone = _settings.ResolveTimeZone();
        _pushQueue = pushQueue;
    }

    public (DateTime NowUtc, DateTime NowLocal, DateOnly Today) GetClock()
    {
        var nowUtc = _timeProvider.GetUtcNow().UtcDateTime;
        if (nowUtc.Kind != DateTimeKind.Utc)
        {
            nowUtc = DateTime.SpecifyKind(nowUtc, DateTimeKind.Utc);
        }

        var nowLocal = TimeZoneInfo.ConvertTimeFromUtc(nowUtc, _timeZone);
        return (nowUtc, nowLocal, DateOnly.FromDateTime(nowLocal));
    }

    public async Task<RouteTrackerStateDto> GetStateAsync(
        string userId,
        bool canOperate,
        bool isAdmin,
        CancellationToken ct = default)
    {
        var (_, nowLocal, today) = GetClock();
        var definitions = _settings.GetEffectiveReturnRoutes();

        var user = await _db.Users
            .AsNoTracking()
            .FirstOrDefaultAsync(u => u.Id == userId, ct);

        var userRouteRaw = user?.Rota?.Trim();
        var matchedUserRoute = string.IsNullOrEmpty(userRouteRaw)
            ? null
            : definitions.FirstOrDefault(r => string.Equals(r.RouteName, userRouteRaw, StringComparison.OrdinalIgnoreCase))?.RouteName;

        var defaultRouteName = matchedUserRoute ?? (definitions.Count > 0 ? definitions[0].RouteName : "");

        var runs = await _db.DailyRouteRuns
            .AsNoTracking()
            .Include(r => r.DriverUser)
            .Include(r => r.StopEvents)
            .Where(r => r.TripDate == today)
            .ToListAsync(ct);

        List<DailyTripEntry>? returnEntries = null;
        if (canOperate)
        {
            returnEntries = await _db.DailyTripEntries
                .AsNoTracking()
                .Include(e => e.User)
                .Where(e => e.TripDate == today && e.Mode != TripMode.OutboundOnly)
                .ToListAsync(ct);
        }

        var activeRouteOwnedElsewhere = canOperate && !isAdmin
            ? runs.FirstOrDefault(r =>
            {
                if (r.DriverUserId != userId) return false;
                var def = definitions.FirstOrDefault(d => string.Equals(d.RouteName, r.RouteName, StringComparison.OrdinalIgnoreCase));
                return def != null && r.CurrentStopIndex < def.Stops.Count - 1;
            })?.RouteName
            : null;

        var routeDtos = new List<RouteRunItemDto>(definitions.Count);
        foreach (var def in definitions)
        {
            var run = runs.FirstOrDefault(r => string.Equals(r.RouteName, def.RouteName, StringComparison.OrdinalIgnoreCase));
            routeDtos.Add(BuildRouteItemDto(
                def,
                run,
                userId,
                canOperate,
                isAdmin,
                activeRouteOwnedElsewhere,
                returnEntries));
        }

        var serverNowOffset = new DateTimeOffset(nowLocal, _timeZone.GetUtcOffset(nowLocal));

        return new RouteTrackerStateDto
        {
            Date = today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            DateLabel = today.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture),
            ServerNowLocal = serverNowOffset.ToString("yyyy-MM-ddTHH:mm:sszzz", CultureInfo.InvariantCulture),
            DefaultRouteName = defaultRouteName,
            UserRouteName = matchedUserRoute ?? (string.IsNullOrEmpty(userRouteRaw) ? null : userRouteRaw),
            CanOperate = canOperate,
            IsAdmin = isAdmin,
            Routes = routeDtos
        };
    }

    public async Task<(int StatusCode, RouteActionResponse? Success, RouteTrackerErrorResponse? Error)> ClaimAsync(
        string userId,
        bool isAdmin,
        string? routeNameInput,
        CancellationToken ct = default)
    {
        var def = FindRoute(routeNameInput);
        if (def is null)
        {
            return InvalidRoute();
        }

        var (nowUtc, _, today) = GetClock();
        var isRelational = _db.Database.IsRelational();
        await using var tx = isRelational
            ? await _db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct)
            : null;

        DailyRouteRun? existingRun;
        List<DailyRouteRun> todayRuns;
        if (isRelational)
        {
            todayRuns = await _db.DailyRouteRuns
                .FromSqlInterpolated(
                    $"SELECT Id, TripDate, RouteName, DriverUserId, CurrentStopIndex, ClaimedAtUtc, LastUpdatedAtUtc FROM DailyRouteRuns WHERE TripDate = {today} FOR UPDATE")
                .ToListAsync(ct);

            existingRun = todayRuns.FirstOrDefault(r =>
                string.Equals(r.RouteName, def.RouteName, StringComparison.OrdinalIgnoreCase));
        }
        else
        {
            todayRuns = await _db.DailyRouteRuns
                .Where(r => r.TripDate == today)
                .ToListAsync(ct);
            existingRun = todayRuns.FirstOrDefault(r =>
                string.Equals(r.RouteName, def.RouteName, StringComparison.OrdinalIgnoreCase));
        }

        if (existingRun is not null && def.Stops.Count > 0 && existingRun.CurrentStopIndex >= def.Stops.Count - 1)
        {
            if (tx is not null) await tx.RollbackAsync(ct);
            var completedState = await GetStateAsync(userId, canOperate: true, isAdmin, ct);
            return (409, null, new RouteTrackerErrorResponse
            {
                Code = "route_already_completed",
                Message = "Esta rota já foi concluída hoje.",
                State = completedState
            });
        }

        if (existingRun?.DriverUserId is not null)
        {
            if (existingRun.DriverUserId == userId)
            {
                if (tx is not null) await tx.CommitAsync(ct);
                var sameState = await GetStateAsync(userId, canOperate: true, isAdmin, ct);
                return (200, new RouteActionResponse
                {
                    Changed = false,
                    Message = "Você já está conduzindo esta rota.",
                    State = sameState
                }, null);
            }

            var ownerName = await ResolveDriverNameAsync(existingRun.DriverUserId, ct);
            if (tx is not null) await tx.RollbackAsync(ct);
            var claimedState = await GetStateAsync(userId, canOperate: true, isAdmin, ct);
            return (409, null, new RouteTrackerErrorResponse
            {
                Code = "route_already_claimed",
                Message = $"Esta rota já está em andamento com {ownerName}.",
                State = claimedState
            });
        }

        if (!isAdmin)
        {
            var definitions = _settings.GetEffectiveReturnRoutes();
            var activeOther = todayRuns.FirstOrDefault(r =>
            {
                if (r.DriverUserId != userId) return false;
                if (string.Equals(r.RouteName, def.RouteName, StringComparison.OrdinalIgnoreCase)) return false;
                var otherDef = definitions.FirstOrDefault(d => string.Equals(d.RouteName, r.RouteName, StringComparison.OrdinalIgnoreCase));
                return otherDef != null && r.CurrentStopIndex < otherDef.Stops.Count - 1;
            });

            if (activeOther is not null)
            {
                if (tx is not null) await tx.RollbackAsync(ct);
                var otherState = await GetStateAsync(userId, canOperate: true, isAdmin, ct);
                return (409, null, new RouteTrackerErrorResponse
                {
                    Code = "driver_already_has_active_route",
                    Message = $"Você já está conduzindo a rota {activeOther.RouteName} hoje. Libere ou conclua antes de assumir outra.",
                    State = otherState
                });
            }
        }

        if (existingRun is null)
        {
            var newRun = new DailyRouteRun
            {
                TripDate = today,
                RouteName = def.RouteName,
                DriverUserId = userId,
                CurrentStopIndex = -1,
                ClaimedAtUtc = nowUtc,
                LastUpdatedAtUtc = nowUtc
            };
            _db.DailyRouteRuns.Add(newRun);

            try
            {
                await _db.SaveChangesAsync(ct);
            }
            catch (DbUpdateException)
            {
                _db.Entry(newRun).State = EntityState.Detached;
                if (tx is not null) await tx.RollbackAsync(ct);

                var racedRun = await _db.DailyRouteRuns
                    .AsNoTracking()
                    .Include(r => r.DriverUser)
                    .FirstOrDefaultAsync(r => r.TripDate == today && r.RouteName == def.RouteName, ct);

                var latestState = await GetStateAsync(userId, canOperate: true, isAdmin, ct);
                if (racedRun?.DriverUserId == userId)
                {
                    return (200, new RouteActionResponse
                    {
                        Changed = false,
                        Message = "Você já está conduzindo esta rota.",
                        State = latestState
                    }, null);
                }

                var racedOwner = racedRun?.DriverUser is not null
                    ? FormatDriverName(racedRun.DriverUser)
                    : await ResolveDriverNameAsync(racedRun?.DriverUserId, ct);

                return (409, null, new RouteTrackerErrorResponse
                {
                    Code = "route_already_claimed",
                    Message = $"Esta rota já está em andamento com {racedOwner}.",
                    State = latestState
                });
            }
        }
        else
        {
            existingRun.DriverUserId = userId;
            existingRun.ClaimedAtUtc = nowUtc;
            existingRun.LastUpdatedAtUtc = nowUtc;
            await _db.SaveChangesAsync(ct);
        }

        if (tx is not null) await tx.CommitAsync(ct);

        var state = await GetStateAsync(userId, canOperate: true, isAdmin, ct);
        return (200, new RouteActionResponse
        {
            Changed = true,
            Message = "Rota assumida para hoje.",
            State = state
        }, null);
    }

    public async Task<(int StatusCode, RouteActionResponse? Success, RouteTrackerErrorResponse? Error)> AdvanceAsync(
        string userId,
        bool isAdmin,
        string? routeNameInput,
        int? expectedStopIndex,
        CancellationToken ct = default)
    {
        var def = FindRoute(routeNameInput);
        if (def is null)
        {
            return InvalidRoute();
        }

        var (nowUtc, _, today) = GetClock();
        var isRelational = _db.Database.IsRelational();
        await using var tx = isRelational
            ? await _db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct)
            : null;

        var run = await LoadRunForUpdateAsync(today, def.RouteName, isRelational, ct);

        if (run is null || run.DriverUserId is null)
        {
            if (tx is not null) await tx.RollbackAsync(ct);
            var state = await GetStateAsync(userId, canOperate: true, isAdmin, ct);
            return (409, null, new RouteTrackerErrorResponse
            {
                Code = "route_not_claimed",
                Message = "Assuma a rota antes de marcar as paradas.",
                State = state
            });
        }

        if (run.DriverUserId != userId)
        {
            var ownerName = await ResolveDriverNameAsync(run.DriverUserId, ct);
            if (tx is not null) await tx.RollbackAsync(ct);
            var state = await GetStateAsync(userId, canOperate: true, isAdmin, ct);
            return (403, null, new RouteTrackerErrorResponse
            {
                Code = "route_owned_by_another_driver",
                Message = $"Esta rota está sendo conduzida por {ownerName}.",
                State = state
            });
        }

        if (run.CurrentStopIndex >= def.Stops.Count - 1)
        {
            if (tx is not null) await tx.RollbackAsync(ct);
            var state = await GetStateAsync(userId, canOperate: true, isAdmin, ct);
            return (409, null, new RouteTrackerErrorResponse
            {
                Code = "route_already_completed",
                Message = "Todas as paradas desta rota já foram concluídas.",
                State = state
            });
        }

        var nextIndex = run.CurrentStopIndex + 1;
        if (expectedStopIndex.HasValue && expectedStopIndex.Value != nextIndex)
        {
            if (tx is not null) await tx.RollbackAsync(ct);
            var state = await GetStateAsync(userId, canOperate: true, isAdmin, ct);
            return (409, null, new RouteTrackerErrorResponse
            {
                Code = "stop_state_changed",
                Message = "O andamento da rota mudou. Confira a parada atual antes de marcar.",
                State = state
            });
        }

        var nextStop = def.Stops[nextIndex];
        _db.DailyRouteStopEvents.Add(new DailyRouteStopEvent
        {
            DailyRouteRunId = run.Id,
            StopIndex = nextIndex,
            StopName = nextStop.Name,
            DepartedAtUtc = nowUtc,
            MarkedByUserId = userId
        });

        run.CurrentStopIndex = nextIndex;
        run.LastUpdatedAtUtc = nowUtc;
        await _db.SaveChangesAsync(ct);

        if (tx is not null) await tx.CommitAsync(ct);

        var localTime = FormatLocalTime(nowUtc);
        var isCompleted = nextIndex >= def.Stops.Count - 1;
        var nextStopName = isCompleted ? null : def.Stops[nextIndex + 1].Name;
        _pushQueue?.TryEnqueue(new RoutePushJob(
            today,
            def.RouteName,
            nextStop.Name,
            nextStopName,
            localTime,
            isCompleted));

        var updatedState = await GetStateAsync(userId, canOperate: true, isAdmin, ct);
        return (200, new RouteActionResponse
        {
            Changed = true,
            Message = $"Saída de {nextStop.Name} registrada às {localTime}.",
            State = updatedState
        }, null);
    }

    public async Task<(int StatusCode, RouteActionResponse? Success, RouteTrackerErrorResponse? Error)> UndoAsync(
        string userId,
        bool isAdmin,
        string? routeNameInput,
        CancellationToken ct = default)
    {
        var def = FindRoute(routeNameInput);
        if (def is null)
        {
            return InvalidRoute();
        }

        var (nowUtc, _, today) = GetClock();
        var isRelational = _db.Database.IsRelational();
        await using var tx = isRelational
            ? await _db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct)
            : null;

        var run = await LoadRunForUpdateAsync(today, def.RouteName, isRelational, ct);

        if (run is null || run.DriverUserId is null)
        {
            if (tx is not null) await tx.RollbackAsync(ct);
            var state = await GetStateAsync(userId, canOperate: true, isAdmin, ct);
            return (409, null, new RouteTrackerErrorResponse
            {
                Code = "route_not_claimed",
                Message = "Assuma a rota antes de marcar as paradas.",
                State = state
            });
        }

        if (run.DriverUserId != userId)
        {
            var ownerName = await ResolveDriverNameAsync(run.DriverUserId, ct);
            if (tx is not null) await tx.RollbackAsync(ct);
            var state = await GetStateAsync(userId, canOperate: true, isAdmin, ct);
            return (403, null, new RouteTrackerErrorResponse
            {
                Code = "route_owned_by_another_driver",
                Message = $"Esta rota está sendo conduzida por {ownerName}.",
                State = state
            });
        }

        if (run.CurrentStopIndex < 0)
        {
            if (tx is not null) await tx.RollbackAsync(ct);
            var state = await GetStateAsync(userId, canOperate: true, isAdmin, ct);
            return (409, null, new RouteTrackerErrorResponse
            {
                Code = "nothing_to_undo",
                Message = "Nenhuma parada foi marcada ainda.",
                State = state
            });
        }

        var currentIndex = run.CurrentStopIndex;
        var stopEvent = await _db.DailyRouteStopEvents
            .FirstOrDefaultAsync(e => e.DailyRouteRunId == run.Id && e.StopIndex == currentIndex, ct);

        var undoneStopName = stopEvent?.StopName ?? def.Stops[currentIndex].Name;
        if (stopEvent is not null)
        {
            _db.DailyRouteStopEvents.Remove(stopEvent);
        }

        run.CurrentStopIndex = currentIndex - 1;
        run.LastUpdatedAtUtc = nowUtc;
        await _db.SaveChangesAsync(ct);

        if (tx is not null) await tx.CommitAsync(ct);

        var updatedState = await GetStateAsync(userId, canOperate: true, isAdmin, ct);
        return (200, new RouteActionResponse
        {
            Changed = true,
            Message = $"Marcação de {undoneStopName} desfeita.",
            State = updatedState
        }, null);
    }

    public async Task<(int StatusCode, RouteActionResponse? Success, RouteTrackerErrorResponse? Error)> ReleaseAsync(
        string userId,
        bool isAdmin,
        string? routeNameInput,
        CancellationToken ct = default)
    {
        var def = FindRoute(routeNameInput);
        if (def is null)
        {
            return InvalidRoute();
        }

        var (nowUtc, _, today) = GetClock();
        var isRelational = _db.Database.IsRelational();
        await using var tx = isRelational
            ? await _db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct)
            : null;

        var run = await LoadRunForUpdateAsync(today, def.RouteName, isRelational, ct);

        if (run is null || run.DriverUserId is null)
        {
            if (tx is not null) await tx.CommitAsync(ct);
            var state = await GetStateAsync(userId, canOperate: true, isAdmin, ct);
            return (200, new RouteActionResponse
            {
                Changed = false,
                Message = "Esta rota já está livre.",
                State = state
            }, null);
        }

        if (run.DriverUserId != userId && !isAdmin)
        {
            var ownerName = await ResolveDriverNameAsync(run.DriverUserId, ct);
            if (tx is not null) await tx.RollbackAsync(ct);
            var state = await GetStateAsync(userId, canOperate: true, isAdmin, ct);
            return (403, null, new RouteTrackerErrorResponse
            {
                Code = "route_owned_by_another_driver",
                Message = $"Somente {ownerName} ou um administrador pode liberar esta rota.",
                State = state
            });
        }

        run.DriverUserId = null;
        run.LastUpdatedAtUtc = nowUtc;
        await _db.SaveChangesAsync(ct);

        if (tx is not null) await tx.CommitAsync(ct);

        var updatedState = await GetStateAsync(userId, canOperate: true, isAdmin, ct);
        return (200, new RouteActionResponse
        {
            Changed = true,
            Message = "Rota liberada.",
            State = updatedState
        }, null);
    }

    private RouteDefinitionSetting? FindRoute(string? routeNameInput)
    {
        var normalized = routeNameInput?.Trim();
        if (string.IsNullOrEmpty(normalized))
        {
            return null;
        }

        return _settings.GetEffectiveReturnRoutes()
            .FirstOrDefault(r => string.Equals(r.RouteName, normalized, StringComparison.OrdinalIgnoreCase));
    }

    private async Task<DailyRouteRun?> LoadRunForUpdateAsync(
        DateOnly tripDate,
        string routeName,
        bool isRelational,
        CancellationToken ct)
    {
        if (isRelational)
        {
            return await _db.DailyRouteRuns
                .FromSqlInterpolated(
                    $"SELECT Id, TripDate, RouteName, DriverUserId, CurrentStopIndex, ClaimedAtUtc, LastUpdatedAtUtc FROM DailyRouteRuns WHERE TripDate = {tripDate} AND RouteName = {routeName} FOR UPDATE")
                .FirstOrDefaultAsync(ct);
        }

        return await _db.DailyRouteRuns
            .FirstOrDefaultAsync(r => r.TripDate == tripDate && r.RouteName == routeName, ct);
    }

    private async Task<string> ResolveDriverNameAsync(string? driverUserId, CancellationToken ct)
    {
        if (string.IsNullOrEmpty(driverUserId))
        {
            return "outro motorista";
        }

        var driver = await _db.Users
            .AsNoTracking()
            .FirstOrDefaultAsync(u => u.Id == driverUserId, ct);

        return driver is null ? "outro motorista" : FormatDriverName(driver);
    }

    private static string FormatDriverName(ApplicationUser user)
    {
        var fullName = $"{user.Nome} {user.Sobrenome}".Trim();
        return string.IsNullOrWhiteSpace(fullName)
            ? (user.Email ?? user.UserName ?? "Motorista")
            : fullName;
    }

    private RouteRunItemDto BuildRouteItemDto(
        RouteDefinitionSetting def,
        DailyRouteRun? run,
        string userId,
        bool canOperate,
        bool isAdmin,
        string? activeRouteOwnedElsewhere,
        List<DailyTripEntry>? returnEntries)
    {
        var stops = def.Stops;
        var currentStopIndex = run?.CurrentStopIndex ?? -1;
        if (currentStopIndex >= stops.Count)
        {
            currentStopIndex = stops.Count - 1;
        }

        var hasDriver = run?.DriverUserId is not null;
        var isCompleted = currentStopIndex >= stops.Count - 1;
        var driverName = hasDriver && run!.DriverUser is not null
            ? FormatDriverName(run.DriverUser)
            : null;

        string status;
        if (isCompleted)
        {
            status = "completed";
        }
        else if (hasDriver)
        {
            status = currentStopIndex < 0 ? "claimed_waiting" : "in_progress";
        }
        else
        {
            status = currentStopIndex < 0 ? "not_started" : "paused_unassigned";
        }

        var eventsByIndex = run?.StopEvents.ToDictionary(e => e.StopIndex)
            ?? new Dictionary<int, DailyRouteStopEvent>();

        string? currentDepartedTime = null;
        if (currentStopIndex >= 0 && eventsByIndex.TryGetValue(currentStopIndex, out var currentEvent))
        {
            currentDepartedTime = FormatLocalTime(currentEvent.DepartedAtUtc);
        }
        else if (currentStopIndex >= 0 && run is not null)
        {
            currentDepartedTime = FormatLocalTime(run.LastUpdatedAtUtc);
        }

        var summaryText = status switch
        {
            "not_started" => "Volta ainda não iniciada.",
            "claimed_waiting" => $"Motorista {driverName ?? "Motorista"} assumiu a rota. Aguardando saída de {stops[0].Name}.",
            "in_progress" => $"Saiu de {stops[currentStopIndex].Name} às {currentDepartedTime}. Indo para {stops[currentStopIndex + 1].Name}.",
            "paused_unassigned" => $"Saiu de {stops[currentStopIndex].Name} às {currentDepartedTime}. Aguardando motorista retomar para {stops[currentStopIndex + 1].Name}.",
            "completed" => $"Saiu de {stops[^1].Name} às {currentDepartedTime}. Retorno concluído (a caminho da Pecuária).",
            _ => "Volta ainda não iniciada."
        };

        var isOwned = hasDriver && run!.DriverUserId == userId;
        var hasOtherActiveRoute = !isAdmin && activeRouteOwnedElsewhere is not null
            && !string.Equals(activeRouteOwnedElsewhere, def.RouteName, StringComparison.OrdinalIgnoreCase);

        var stopDtos = new List<RouteStopStateDto>(stops.Count);
        for (int i = 0; i < stops.Count; i++)
        {
            var stop = stops[i];
            string stopState;
            string? departedTime = null;

            if (i <= currentStopIndex)
            {
                stopState = "departed";
                departedTime = eventsByIndex.TryGetValue(i, out var ev)
                    ? FormatLocalTime(ev.DepartedAtUtc)
                    : (run is not null ? FormatLocalTime(run.LastUpdatedAtUtc) : null);
            }
            else if (!isCompleted && i == currentStopIndex + 1)
            {
                stopState = "next";
            }
            else
            {
                stopState = "pending";
            }

            int? confirmedCount = null;
            if (canOperate && returnEntries is not null && !string.IsNullOrWhiteSpace(stop.Instituicao))
            {
                var inst = stop.Instituicao.Trim();
                confirmedCount = returnEntries.Count(e =>
                    string.Equals(e.User?.Rota?.Trim(), def.RouteName, StringComparison.OrdinalIgnoreCase) &&
                    string.Equals(e.User?.Instituicao?.Trim(), inst, StringComparison.OrdinalIgnoreCase));
            }

            stopDtos.Add(new RouteStopStateDto
            {
                Index = i,
                Name = stop.Name,
                State = stopState,
                DepartedTime = departedTime,
                ConfirmedReturnCount = confirmedCount
            });
        }

        return new RouteRunItemDto
        {
            RouteName = def.RouteName,
            OrderPendingConfirmation = def.OrderPendingConfirmation,
            Status = status,
            SummaryText = summaryText,
            DriverName = driverName,
            IsOwnedByCurrentUser = isOwned,
            CanClaim = canOperate && !hasDriver && !isCompleted && !hasOtherActiveRoute,
            CanAdvance = canOperate && isOwned && !isCompleted,
            CanUndo = canOperate && isOwned && currentStopIndex >= 0,
            CanRelease = canOperate && hasDriver && (isOwned || isAdmin),
            CurrentStopIndex = currentStopIndex,
            NextStopIndex = isCompleted ? null : currentStopIndex + 1,
            NextStopName = isCompleted ? null : stops[currentStopIndex + 1].Name,
            LastUpdatedTime = run is not null ? FormatLocalTime(run.LastUpdatedAtUtc) : null,
            Stops = stopDtos
        };
    }

    private string FormatLocalTime(DateTime utc)
    {
        var normalized = utc.Kind == DateTimeKind.Utc ? utc : DateTime.SpecifyKind(utc, DateTimeKind.Utc);
        var local = TimeZoneInfo.ConvertTimeFromUtc(normalized, _timeZone);
        return local.ToString("HH:mm", CultureInfo.InvariantCulture);
    }

    private static (int StatusCode, RouteActionResponse? Success, RouteTrackerErrorResponse? Error) InvalidRoute() =>
        (400, null, new RouteTrackerErrorResponse
        {
            Code = "invalid_route",
            Message = "Rota inválida."
        });
}
