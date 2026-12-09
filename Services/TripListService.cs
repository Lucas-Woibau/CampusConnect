using System.Globalization;
using System.Text;
using CampusConnect.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace CampusConnect.Services;

public sealed class TripListService
{
    private static readonly CultureInfo PtBr = CultureInfo.GetCultureInfo("pt-BR");
    private static readonly StringComparer PtBrComparer = StringComparer.Create(PtBr, ignoreCase: true);

    private static readonly string[] DefaultInstituicoes =
    [
        "UENF", "UNIVERSO", "IFF CENTRO", "IFF GUARUS",
        "UFF", "UCAM(CÂNDIDO MENDES)", "UNIFLU1", "UNIFLU2",
        "IPE", "ISECENSA", "FMC", "ESTÁCIO"
    ];
    private static readonly string[] DefaultCidades = ["ITAOCARA", "CAMBUCI", "PORTELA"];
    private static readonly string[] DefaultRotas = ["UFF, FMC, ISECENSA, IPE, UNIFLU1, UENF", "AV.28", "PORTELA"];

    private readonly ApplicationDbContext _db;
    private readonly TransportSettings _settings;
    private readonly TimeProvider _timeProvider;
    private readonly TimeZoneInfo _timeZone;

    public TripListService(
        ApplicationDbContext db,
        IOptions<TransportSettings> options,
        TimeProvider timeProvider)
    {
        _db = db;
        _settings = options.Value;
        _timeProvider = timeProvider;
        _timeZone = _settings.ResolveTimeZone();
    }

    public (DateTime NowUtc, DateTime NowLocal, DateOnly Today, DateOnly Tomorrow) GetClock()
    {
        var nowUtc = _timeProvider.GetUtcNow().UtcDateTime;
        if (nowUtc.Kind != DateTimeKind.Utc)
        {
            nowUtc = DateTime.SpecifyKind(nowUtc, DateTimeKind.Utc);
        }

        var nowLocal = TimeZoneInfo.ConvertTimeFromUtc(nowUtc, _timeZone);
        var today = DateOnly.FromDateTime(nowLocal);
        return (nowUtc, nowLocal, today, today.AddDays(1));
    }

    public string GetPhase(DateOnly tripDate, DateTime nowLocal)
    {
        var outboundCutoff = tripDate.ToDateTime(_settings.ParseOutboundCutoffTime());
        if (nowLocal < outboundCutoff)
        {
            return "open";
        }

        var returnCutoff = tripDate.ToDateTime(_settings.ParseReturnCutoffTime());
        if (nowLocal < returnCutoff)
        {
            return "return_only";
        }

        return "closed";
    }

    public static bool TryParseDate(string? dateStr, out DateOnly date) =>
        DateOnly.TryParseExact(dateStr?.Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out date);

    public static bool TryParseMode(string? modeStr, out TripMode mode)
    {
        switch (modeStr?.Trim().ToLowerInvariant())
        {
            case "round_trip":
                mode = TripMode.RoundTrip;
                return true;
            case "outbound_only":
                mode = TripMode.OutboundOnly;
                return true;
            case "return_only":
                mode = TripMode.ReturnOnly;
                return true;
            default:
                mode = default;
                return false;
        }
    }

    public static bool TryParseVehicleSelection(string? code, out bool isAuto, out TripVehicleType vehicleType)
    {
        switch (code?.Trim().ToLowerInvariant())
        {
            case "auto":
                isAuto = true;
                vehicleType = TripVehicleType.None;
                return true;
            case "none":
                isAuto = false;
                vehicleType = TripVehicleType.None;
                return true;
            case "van":
                isAuto = false;
                vehicleType = TripVehicleType.Van;
                return true;
            case "microbus":
                isAuto = false;
                vehicleType = TripVehicleType.Microbus;
                return true;
            case "bus":
                isAuto = false;
                vehicleType = TripVehicleType.Bus;
                return true;
            default:
                isAuto = false;
                vehicleType = TripVehicleType.None;
                return false;
        }
    }

    public TripVehicleType SuggestVehicle(int peakCount)
    {
        if (peakCount <= 0) return TripVehicleType.None;
        if (peakCount <= _settings.VanMaxSeats) return TripVehicleType.Van;
        if (peakCount <= _settings.MicrobusMaxSeats) return TripVehicleType.Microbus;
        return TripVehicleType.Bus;
    }

    public async Task<TripListStateDto> GetStateAsync(
        string userId,
        bool isAdmin,
        DateOnly tripDate,
        CancellationToken ct = default)
    {
        var (nowUtc, nowLocal, today, tomorrow) = GetClock();
        var phase = GetPhase(tripDate, nowLocal);
        var todayPhase = GetPhase(today, nowLocal);

        var entries = await _db.DailyTripEntries
            .AsNoTracking()
            .Include(e => e.User)
            .Where(e => e.TripDate == tripDate)
            .ToListAsync(ct);

        var summary = await BuildSummaryWithAutoLockAsync(tripDate, phase, entries, ct);
        var myDbEntry = entries.FirstOrDefault(e => e.UserId == userId);

        var myEntry = myDbEntry is null ? null : MapMyEntry(myDbEntry);
        var noTripToday = phase == "return_only" && summary.VehicleCapacity <= 0;
        var returnFull = phase == "return_only" && summary.VehicleCapacity > 0 && summary.ReturnRemainingSeats == 0;

        var canSelectRoundTrip = phase == "open";
        var canSelectOutboundOnly = phase == "open";
        var canSelectReturnOnly = phase == "open"
            || (phase == "return_only" && !noTripToday && !returnFull && (myDbEntry == null || myDbEntry.Mode == TripMode.ReturnOnly));
        var canRemoveEntry = myDbEntry != null
            && (phase == "open" || (phase == "return_only" && myDbEntry.Mode == TripMode.ReturnOnly));

        return new TripListStateDto
        {
            ServerNowLocal = nowLocal.ToString("yyyy-MM-ddTHH:mm:ss", CultureInfo.InvariantCulture),
            TimeZone = _settings.TimeZoneId,
            TodayDate = today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            TomorrowDate = tomorrow.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            DefaultDate = today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            SelectedDate = tripDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            SelectedDateLabel = FormatLongDatePtBr(tripDate),
            SelectedDateShort = tripDate.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture),
            IsToday = tripDate == today,
            IsTomorrow = tripDate == tomorrow,
            Phase = phase,
            TodayPhase = todayPhase,
            DepartureTime = _settings.DepartureTime,
            OutboundCutoffTime = _settings.OutboundCutoffTime,
            ReturnDepartureTime = _settings.ReturnDepartureTime,
            ReturnCutoffTime = _settings.ReturnCutoffTime,
            IsAdmin = isAdmin,
            CanSelectRoundTrip = canSelectRoundTrip,
            CanSelectOutboundOnly = canSelectOutboundOnly,
            CanSelectReturnOnly = canSelectReturnOnly,
            CanRemoveEntry = canRemoveEntry,
            ReturnFull = returnFull,
            NoTripToday = noTripToday,
            MyEntry = myEntry,
            Summary = summary,
            Institutions = BuildInstitutionCounts(entries)
        };
    }

    public async Task<(int StatusCode, ConfirmTripResponse? Success, ApiErrorResponse? Error)> ConfirmAsync(
        string userId,
        bool isAdmin,
        DateOnly tripDate,
        TripMode mode,
        CancellationToken ct = default)
    {
        var (nowUtc, nowLocal, today, tomorrow) = GetClock();
        if (tripDate != today && tripDate != tomorrow)
        {
            return (400, null, new ApiErrorResponse
            {
                Code = "invalid_date",
                Message = "Só é possível confirmar para hoje ou amanhã."
            });
        }

        var phase = GetPhase(tripDate, nowLocal);
        if (phase == "closed")
        {
            var state = await GetStateAsync(userId, isAdmin, tripDate, ct);
            return (409, null, new ApiErrorResponse
            {
                Code = "return_cutoff_passed",
                Message = $"A lista de hoje encerrou às {_settings.ReturnCutoffTime}.",
                State = state
            });
        }

        if (phase == "open")
        {
            return await ConfirmOpenPhaseAsync(userId, isAdmin, tripDate, mode, nowUtc, ct);
        }

        // Fase return_only (16:00..21:59)
        if (mode != TripMode.ReturnOnly)
        {
            var state = await GetStateAsync(userId, isAdmin, tripDate, ct);
            return (409, null, new ApiErrorResponse
            {
                Code = "outbound_cutoff_passed",
                Message = $"A ida encerrou às {_settings.OutboundCutoffTime}. Apenas Só volta está disponível até as {_settings.ReturnCutoffTime}.",
                State = state
            });
        }

        return await ConfirmReturnOnlyAfterOutboundCutoffAsync(userId, isAdmin, tripDate, nowUtc, ct);
    }

    private async Task<(int StatusCode, ConfirmTripResponse? Success, ApiErrorResponse? Error)> ConfirmOpenPhaseAsync(
        string userId,
        bool isAdmin,
        DateOnly tripDate,
        TripMode mode,
        DateTime nowUtc,
        CancellationToken ct)
    {
        var existing = await _db.DailyTripEntries
            .FirstOrDefaultAsync(e => e.UserId == userId && e.TripDate == tripDate, ct);

        if (existing is null)
        {
            var entry = new DailyTripEntry
            {
                UserId = userId,
                TripDate = tripDate,
                Mode = mode,
                AddedAfterOutboundCutoff = false,
                ConfirmedAtUtc = nowUtc,
                UpdatedAtUtc = null
            };
            _db.DailyTripEntries.Add(entry);

            try
            {
                await _db.SaveChangesAsync(ct);
                var state = await GetStateAsync(userId, isAdmin, tripDate, ct);
                return (200, new ConfirmTripResponse
                {
                    Action = "created",
                    Message = "Seu nome entrou na lista.",
                    State = state
                }, null);
            }
            catch (DbUpdateException)
            {
                _db.Entry(entry).State = EntityState.Detached;
                existing = await _db.DailyTripEntries
                    .FirstOrDefaultAsync(e => e.UserId == userId && e.TripDate == tripDate, ct);
                if (existing is null)
                {
                    throw;
                }
            }
        }

        if (existing.Mode == mode)
        {
            var state = await GetStateAsync(userId, isAdmin, tripDate, ct);
            return (200, new ConfirmTripResponse
            {
                Action = "unchanged",
                Message = "Trajeto mantido.",
                State = state
            }, null);
        }

        existing.Mode = mode;
        existing.UpdatedAtUtc = nowUtc;
        existing.AddedAfterOutboundCutoff = false;
        if (mode == TripMode.OutboundOnly)
        {
            existing.ReturnChecked = false;
            existing.ReturnCheckedAtUtc = null;
        }
        else if (mode == TripMode.ReturnOnly)
        {
            existing.OutboundChecked = false;
            existing.OutboundCheckedAtUtc = null;
        }

        await _db.SaveChangesAsync(ct);
        var updatedState = await GetStateAsync(userId, isAdmin, tripDate, ct);
        return (200, new ConfirmTripResponse
        {
            Action = "updated",
            Message = "Trajeto atualizado.",
            State = updatedState
        }, null);
    }

    private async Task<(int StatusCode, ConfirmTripResponse? Success, ApiErrorResponse? Error)> ConfirmReturnOnlyAfterOutboundCutoffAsync(
        string userId,
        bool isAdmin,
        DateOnly tripDate,
        DateTime nowUtc,
        CancellationToken ct)
    {
        // Garante linha congelada antes de abrir a trava transacional.
        var entriesSnapshot = await _db.DailyTripEntries
            .AsNoTracking()
            .Where(e => e.TripDate == tripDate)
            .ToListAsync(ct);
        await EnsureLockedTripAsync(tripDate, entriesSnapshot, nowUtc, ct);

        var isRelational = _db.Database.IsRelational();
        await using var tx = isRelational ? await _db.Database.BeginTransactionAsync(ct) : null;

        DailyTrip lockedTrip;
        if (isRelational)
        {
            var lockedRows = await _db.DailyTrips
                .FromSqlInterpolated(
                    $"SELECT TripDate, VehicleType, SeatCapacity, IsManualOverride, LockedAtUtc, UpdatedByUserId FROM DailyTrips WHERE TripDate = {tripDate} FOR UPDATE")
                .ToListAsync(ct);
            lockedTrip = lockedRows.Single();
        }
        else
        {
            lockedTrip = await _db.DailyTrips.FirstAsync(t => t.TripDate == tripDate, ct);
        }

        var existing = await _db.DailyTripEntries
            .FirstOrDefaultAsync(e => e.UserId == userId && e.TripDate == tripDate, ct);

        if (existing is not null)
        {
            if (existing.Mode == TripMode.ReturnOnly)
            {
                if (tx is not null) await tx.CommitAsync(ct);
                var unchangedState = await GetStateAsync(userId, isAdmin, tripDate, ct);
                return (200, new ConfirmTripResponse
                {
                    Action = "unchanged",
                    Message = "Trajeto mantido.",
                    State = unchangedState
                }, null);
            }

            if (tx is not null) await tx.RollbackAsync(ct);
            var lockedState = await GetStateAsync(userId, isAdmin, tripDate, ct);
            return (409, null, new ApiErrorResponse
            {
                Code = "outbound_entry_locked",
                Message = $"A ida já saiu às {_settings.OutboundCutoffTime}. Para alterar seu trajeto, avise o motorista.",
                State = lockedState
            });
        }

        if (lockedTrip.SeatCapacity <= 0)
        {
            if (tx is not null) await tx.RollbackAsync(ct);
            var noTripState = await GetStateAsync(userId, isAdmin, tripDate, ct);
            return (409, null, new ApiErrorResponse
            {
                Code = "no_trip_today",
                Message = "Não há veículo definido para a viagem de hoje.",
                State = noTripState
            });
        }

        var currentReturnCount = await _db.DailyTripEntries
            .CountAsync(e => e.TripDate == tripDate && (e.Mode == TripMode.RoundTrip || e.Mode == TripMode.ReturnOnly), ct);

        if (currentReturnCount >= lockedTrip.SeatCapacity)
        {
            if (tx is not null) await tx.RollbackAsync(ct);
            var fullState = await GetStateAsync(userId, isAdmin, tripDate, ct);
            return (409, null, new ApiErrorResponse
            {
                Code = "return_full",
                Message = $"A volta de hoje está lotada ({currentReturnCount}/{lockedTrip.SeatCapacity} lugares).",
                State = fullState
            });
        }

        var newEntry = new DailyTripEntry
        {
            UserId = userId,
            TripDate = tripDate,
            Mode = TripMode.ReturnOnly,
            AddedAfterOutboundCutoff = true,
            ConfirmedAtUtc = nowUtc,
            UpdatedAtUtc = null
        };
        _db.DailyTripEntries.Add(newEntry);
        await _db.SaveChangesAsync(ct);

        if (tx is not null) await tx.CommitAsync(ct);

        var createdState = await GetStateAsync(userId, isAdmin, tripDate, ct);
        return (200, new ConfirmTripResponse
        {
            Action = "created",
            Message = "Seu nome entrou na lista de volta.",
            State = createdState
        }, null);
    }

    public async Task<(int StatusCode, RemoveTripResponse? Success, ApiErrorResponse? Error)> RemoveAsync(
        string userId,
        bool isAdmin,
        DateOnly tripDate,
        CancellationToken ct = default)
    {
        var (nowUtc, nowLocal, today, tomorrow) = GetClock();
        if (tripDate != today && tripDate != tomorrow)
        {
            return (400, null, new ApiErrorResponse
            {
                Code = "invalid_date",
                Message = "Só é possível remover confirmação para hoje ou amanhã."
            });
        }

        var phase = GetPhase(tripDate, nowLocal);
        if (phase == "closed")
        {
            var closedState = await GetStateAsync(userId, isAdmin, tripDate, ct);
            return (409, null, new ApiErrorResponse
            {
                Code = "return_cutoff_passed",
                Message = $"A lista de hoje encerrou às {_settings.ReturnCutoffTime}.",
                State = closedState
            });
        }

        var existing = await _db.DailyTripEntries
            .FirstOrDefaultAsync(e => e.UserId == userId && e.TripDate == tripDate, ct);

        if (existing is null)
        {
            var emptyState = await GetStateAsync(userId, isAdmin, tripDate, ct);
            return (200, new RemoveTripResponse
            {
                Removed = false,
                Message = "Seu nome já não estava na lista.",
                State = emptyState
            }, null);
        }

        if (phase == "return_only" && existing.Mode != TripMode.ReturnOnly)
        {
            var lockedState = await GetStateAsync(userId, isAdmin, tripDate, ct);
            return (409, null, new ApiErrorResponse
            {
                Code = "outbound_entry_locked",
                Message = $"A ida já saiu às {_settings.OutboundCutoffTime}. Para cancelar a volta, avise o motorista.",
                State = lockedState
            });
        }

        if (phase == "return_only")
        {
            var currentEntries = await _db.DailyTripEntries
                .AsNoTracking()
                .Where(e => e.TripDate == tripDate)
                .ToListAsync(ct);
            await EnsureLockedTripAsync(tripDate, currentEntries, nowUtc, ct);
        }

        _db.DailyTripEntries.Remove(existing);
        await _db.SaveChangesAsync(ct);

        var state = await GetStateAsync(userId, isAdmin, tripDate, ct);
        return (200, new RemoveTripResponse
        {
            Removed = true,
            Message = "Seu nome foi removido da lista.",
            State = state
        }, null);
    }

    public async Task<CallDataDto> GetCallDataAsync(
        DateOnly tripDate,
        string? instituicao,
        string? cidade,
        string? rota,
        CancellationToken ct = default)
    {
        var (_, nowLocal, _, _) = GetClock();
        var phase = GetPhase(tripDate, nowLocal);

        var entries = await _db.DailyTripEntries
            .AsNoTracking()
            .Include(e => e.User)
            .Where(e => e.TripDate == tripDate)
            .ToListAsync(ct);

        var summary = await BuildSummaryWithAutoLockAsync(tripDate, phase, entries, ct);
        return BuildCallDataFromEntries(tripDate, phase, summary, entries, instituicao, cidade, rota);
    }

    public async Task<(int StatusCode, ToggleCheckResponse? Success, ApiErrorResponse? Error)> ToggleCheckAsync(
        ToggleCheckRequest request,
        CancellationToken ct = default)
    {
        var leg = request.Leg?.Trim().ToLowerInvariant();
        if (leg != "outbound" && leg != "return")
        {
            return (400, null, new ApiErrorResponse
            {
                Code = "invalid_leg",
                Message = "Trecho inválido para conferência."
            });
        }

        var entry = await _db.DailyTripEntries
            .FirstOrDefaultAsync(e => e.Id == request.EntryId, ct);
        if (entry is null)
        {
            return (404, null, new ApiErrorResponse
            {
                Code = "entry_not_found",
                Message = "Inscrição não encontrada."
            });
        }

        if (leg == "outbound" && entry.Mode == TripMode.ReturnOnly)
        {
            return (400, null, new ApiErrorResponse
            {
                Code = "invalid_leg",
                Message = "Inscrição Só volta não possui conferência de ida."
            });
        }

        if (leg == "return" && entry.Mode == TripMode.OutboundOnly)
        {
            return (400, null, new ApiErrorResponse
            {
                Code = "invalid_leg",
                Message = "Inscrição Só ida não possui conferência de volta."
            });
        }

        var (nowUtc, _, _, _) = GetClock();
        if (leg == "outbound")
        {
            entry.OutboundChecked = request.Checked;
            entry.OutboundCheckedAtUtc = request.Checked ? nowUtc : null;
        }
        else
        {
            entry.ReturnChecked = request.Checked;
            entry.ReturnCheckedAtUtc = request.Checked ? nowUtc : null;
        }

        await _db.SaveChangesAsync(ct);

        var callData = await GetCallDataAsync(
            entry.TripDate,
            request.Instituicao,
            request.Cidade,
            request.Rota,
            ct);

        return (200, new ToggleCheckResponse
        {
            EntryId = entry.Id,
            Leg = leg,
            Checked = request.Checked,
            TripSummary = callData.TripSummary,
            FilteredCounts = callData.FilteredCounts
        }, null);
    }

    public async Task<(int StatusCode, SetTripVehicleResponse? Success, ApiErrorResponse? Error)> SetTripVehicleAsync(
        string adminUserId,
        SetTripVehicleRequest request,
        CancellationToken ct = default)
    {
        if (!TryParseDate(request.Date, out var tripDate))
        {
            return (400, null, new ApiErrorResponse
            {
                Code = "invalid_date",
                Message = "Data inválida."
            });
        }

        if (!TryParseVehicleSelection(request.VehicleCode, out var isAuto, out var vehicleType))
        {
            return (400, null, new ApiErrorResponse
            {
                Code = "invalid_vehicle",
                Message = "Veículo inválido."
            });
        }

        var (nowUtc, nowLocal, _, _) = GetClock();
        var phase = GetPhase(tripDate, nowLocal);

        var existingTrip = await _db.DailyTrips.FirstOrDefaultAsync(t => t.TripDate == tripDate, ct);

        if (isAuto)
        {
            if (phase == "open")
            {
                if (existingTrip is not null)
                {
                    _db.DailyTrips.Remove(existingTrip);
                    await _db.SaveChangesAsync(ct);
                }
            }
            else
            {
                var entries = await _db.DailyTripEntries
                    .AsNoTracking()
                    .Where(e => e.TripDate == tripDate)
                    .ToListAsync(ct);
                var counts = CountEntries(entries);
                var suggested = SuggestVehicle(counts.PeakCount);
                var capacity = _settings.GetSeatCapacity(suggested);

                if (existingTrip is null)
                {
                    _db.DailyTrips.Add(new DailyTrip
                    {
                        TripDate = tripDate,
                        VehicleType = suggested,
                        SeatCapacity = capacity,
                        IsManualOverride = false,
                        LockedAtUtc = nowUtc,
                        UpdatedByUserId = adminUserId
                    });
                }
                else
                {
                    existingTrip.VehicleType = suggested;
                    existingTrip.SeatCapacity = capacity;
                    existingTrip.IsManualOverride = false;
                    existingTrip.LockedAtUtc = nowUtc;
                    existingTrip.UpdatedByUserId = adminUserId;
                }

                await _db.SaveChangesAsync(ct);
            }
        }
        else
        {
            var capacity = _settings.GetSeatCapacity(vehicleType);
            if (existingTrip is null)
            {
                _db.DailyTrips.Add(new DailyTrip
                {
                    TripDate = tripDate,
                    VehicleType = vehicleType,
                    SeatCapacity = capacity,
                    IsManualOverride = true,
                    LockedAtUtc = nowUtc,
                    UpdatedByUserId = adminUserId
                });
            }
            else
            {
                existingTrip.VehicleType = vehicleType;
                existingTrip.SeatCapacity = capacity;
                existingTrip.IsManualOverride = true;
                existingTrip.LockedAtUtc = nowUtc;
                existingTrip.UpdatedByUserId = adminUserId;
            }

            await _db.SaveChangesAsync(ct);
        }

        var callData = await GetCallDataAsync(
            tripDate,
            request.Instituicao,
            request.Cidade,
            request.Rota,
            ct);

        return (200, new SetTripVehicleResponse
        {
            Message = "Veículo da viagem atualizado.",
            CallData = callData
        }, null);
    }

    public async Task<(List<string> Instituicoes, List<string> Cidades, List<string> Rotas)> GetFilterOptionsAsync(
        CancellationToken ct = default)
    {
        var userValues = await _db.Users
            .AsNoTracking()
            .Select(u => new { u.Instituicao, u.Cidade, u.Rota })
            .ToListAsync(ct);

        var instituicoes = MergeDistinct(DefaultInstituicoes, userValues.Select(u => u.Instituicao));
        var cidades = MergeDistinct(DefaultCidades, userValues.Select(u => u.Cidade));
        var rotas = MergeDistinct(DefaultRotas, userValues.Select(u => u.Rota));

        return (instituicoes, cidades, rotas);
    }

    private async Task<TripSummaryDto> BuildSummaryWithAutoLockAsync(
        DateOnly tripDate,
        string phase,
        List<DailyTripEntry> entries,
        CancellationToken ct)
    {
        var counts = CountEntries(entries);
        var suggested = SuggestVehicle(counts.PeakCount);

        TripVehicleType effectiveVehicle;
        int vehicleCapacity;
        string vehicleSource;

        if (phase == "open")
        {
            var existingTrip = await _db.DailyTrips
                .AsNoTracking()
                .FirstOrDefaultAsync(t => t.TripDate == tripDate, ct);

            if (existingTrip is not null && existingTrip.IsManualOverride)
            {
                effectiveVehicle = existingTrip.VehicleType;
                vehicleCapacity = existingTrip.SeatCapacity;
                vehicleSource = "manual";
            }
            else
            {
                effectiveVehicle = suggested;
                vehicleCapacity = _settings.GetSeatCapacity(suggested);
                vehicleSource = "suggested";
            }
        }
        else
        {
            var (nowUtc, _, _, _) = GetClock();
            var lockedTrip = await EnsureLockedTripAsync(tripDate, entries, nowUtc, ct);
            effectiveVehicle = lockedTrip.VehicleType;
            vehicleCapacity = lockedTrip.SeatCapacity;
            vehicleSource = lockedTrip.IsManualOverride ? "manual" : "auto_locked";
        }

        var returnRemainingSeats = vehicleCapacity > 0
            ? Math.Max(0, vehicleCapacity - counts.ReturnCount)
            : 0;
        var returnOverCapacityBy = vehicleCapacity > 0
            ? Math.Max(0, counts.ReturnCount - vehicleCapacity)
            : 0;

        return new TripSummaryDto
        {
            TotalDistinct = counts.TotalDistinct,
            OutboundCount = counts.OutboundCount,
            ReturnCount = counts.ReturnCount,
            RoundTripCount = counts.RoundTripCount,
            OutboundOnlyCount = counts.OutboundOnlyCount,
            ReturnOnlyCount = counts.ReturnOnlyCount,
            PeakCount = counts.PeakCount,
            VehicleCode = VehicleToCode(effectiveVehicle),
            VehicleLabel = VehicleToLabel(effectiveVehicle, vehicleSource != "suggested"),
            SuggestedVehicleCode = VehicleToCode(suggested),
            SuggestedVehicleLabel = VehicleToLabel(suggested, afterOutboundCutoff: false),
            VehicleCapacity = vehicleCapacity,
            VehicleSource = vehicleSource,
            ReturnRemainingSeats = returnRemainingSeats,
            ReturnOverCapacityBy = returnOverCapacityBy,
            VanMaxSeats = _settings.VanMaxSeats,
            MicrobusMaxSeats = _settings.MicrobusMaxSeats,
            BusMaxSeats = _settings.BusMaxSeats,
            OutboundCheckedCount = counts.OutboundCheckedCount,
            ReturnCheckedCount = counts.ReturnCheckedCount,
            ReturnOnlyCheckedCount = counts.ReturnOnlyCheckedCount
        };
    }

    private async Task<DailyTrip> EnsureLockedTripAsync(
        DateOnly tripDate,
        List<DailyTripEntry> entries,
        DateTime nowUtc,
        CancellationToken ct)
    {
        var existing = await _db.DailyTrips
            .AsNoTracking()
            .FirstOrDefaultAsync(t => t.TripDate == tripDate, ct);
        if (existing is not null)
        {
            return existing;
        }

        var counts = CountEntries(entries);
        var suggested = SuggestVehicle(counts.PeakCount);
        var newTrip = new DailyTrip
        {
            TripDate = tripDate,
            VehicleType = suggested,
            SeatCapacity = _settings.GetSeatCapacity(suggested),
            IsManualOverride = false,
            LockedAtUtc = nowUtc,
            UpdatedByUserId = null
        };

        _db.DailyTrips.Add(newTrip);
        try
        {
            await _db.SaveChangesAsync(ct);
            // Evita manter entidade rastreada sem necessidade em leituras posteriores.
            _db.Entry(newTrip).State = EntityState.Detached;
            return newTrip;
        }
        catch (DbUpdateException)
        {
            _db.Entry(newTrip).State = EntityState.Detached;
            return await _db.DailyTrips
                .AsNoTracking()
                .FirstAsync(t => t.TripDate == tripDate, ct);
        }
    }

    private CallDataDto BuildCallDataFromEntries(
        DateOnly tripDate,
        string phase,
        TripSummaryDto summary,
        List<DailyTripEntry> entries,
        string? instituicao,
        string? cidade,
        string? rota)
    {
        var instFilter = instituicao?.Trim() ?? "";
        var cidFilter = cidade?.Trim() ?? "";
        var rotaFilter = rota?.Trim() ?? "";

        var activeParts = new List<string>(3);
        if (!string.IsNullOrEmpty(instFilter)) activeParts.Add($"Instituição: {instFilter}");
        if (!string.IsNullOrEmpty(cidFilter)) activeParts.Add($"Cidade: {cidFilter}");
        if (!string.IsNullOrEmpty(rotaFilter)) activeParts.Add($"Rota: {rotaFilter}");

        var filtered = entries.Where(e =>
            (string.IsNullOrEmpty(instFilter) || PtBrComparer.Equals(e.User?.Instituicao?.Trim() ?? "", instFilter)) &&
            (string.IsNullOrEmpty(cidFilter) || PtBrComparer.Equals(e.User?.Cidade?.Trim() ?? "", cidFilter)) &&
            (string.IsNullOrEmpty(rotaFilter) || PtBrComparer.Equals(e.User?.Rota?.Trim() ?? "", rotaFilter)))
            .Select(MapCallItem)
            .OrderBy(i => i.FullName, PtBrComparer)
            .ThenBy(i => i.EntryId)
            .ToList();

        var returnOnlyItems = filtered.Where(i => i.Mode == "return_only").ToList();
        var otherItems = filtered.Where(i => i.Mode != "return_only").ToList();

        var filteredCounts = new FilteredCountsDto
        {
            TotalVisible = filtered.Count,
            ReturnOnlyVisible = returnOnlyItems.Count,
            ReturnOnlyCheckedVisible = returnOnlyItems.Count(i => i.ReturnChecked),
            OthersVisible = otherItems.Count
        };

        var filtersDto = new CallFiltersDto
        {
            Instituicao = instFilter,
            Cidade = cidFilter,
            Rota = rotaFilter,
            ActiveCount = activeParts.Count,
            Description = activeParts.Count == 0 ? "nenhum" : string.Join(", ", activeParts)
        };

        var dateLabel = tripDate.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture);
        var whatsappText = BuildWhatsappText(dateLabel, filtersDto.Description, summary, filteredCounts.TotalVisible, returnOnlyItems, otherItems);

        return new CallDataDto
        {
            Date = tripDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            DateLabel = dateLabel,
            Phase = phase,
            DepartureTime = _settings.DepartureTime,
            OutboundCutoffTime = _settings.OutboundCutoffTime,
            ReturnDepartureTime = _settings.ReturnDepartureTime,
            ReturnCutoffTime = _settings.ReturnCutoffTime,
            Filters = filtersDto,
            TripSummary = summary,
            FilteredCounts = filteredCounts,
            ReturnOnlyItems = returnOnlyItems,
            OtherItems = otherItems,
            WhatsappText = whatsappText
        };
    }

    private string BuildWhatsappText(
        string dateLabel,
        string filtersDescription,
        TripSummaryDto summary,
        int totalVisible,
        List<CallEntryItemDto> returnOnlyItems,
        List<CallEntryItemDto> otherItems)
    {
        var vehicleLine = summary.VehicleSource == "suggested"
            ? $"Veículo sugerido para a viagem: {summary.VehicleLabel}"
            : summary.VehicleCapacity > 0
                ? $"Veículo da viagem: {summary.VehicleLabel} ({summary.ReturnCount}/{summary.VehicleCapacity} na volta)"
                : "Veículo da viagem: Sem veículo definido";

        var roundTripItems = otherItems.Where(i => i.Mode == "round_trip").ToList();
        var outboundOnlyItems = otherItems.Where(i => i.Mode == "outbound_only").ToList();

        var sb = new StringBuilder();
        sb.Append("Transporte universitário | ").Append(dateLabel).Append('\n');
        sb.Append("Saída: ").Append(_settings.DepartureTime).Append(" | Retorno: ~").Append(_settings.ReturnDepartureTime).Append('\n');
        sb.Append("Filtros: ").Append(filtersDescription).Append('\n');
        sb.Append("Confirmados nesta lista: ").Append(totalVisible).Append('\n');
        sb.Append("Ida na viagem: ").Append(summary.OutboundCount).Append(" | Volta na viagem: ").Append(summary.ReturnCount).Append('\n');
        sb.Append(vehicleLine).Append("\n\n");

        sb.Append("Só volta (sem carteirinha na ida)").Append('\n');
        AppendWhatsappGroup(sb, returnOnlyItems, includeLateSuffix: true);
        sb.Append('\n');

        sb.Append("Ida e volta").Append('\n');
        AppendWhatsappGroup(sb, roundTripItems, includeLateSuffix: false);
        sb.Append('\n');

        sb.Append("Só ida").Append('\n');
        AppendWhatsappGroup(sb, outboundOnlyItems, includeLateSuffix: false);

        return sb.ToString().TrimEnd('\n');
    }

    private void AppendWhatsappGroup(StringBuilder sb, List<CallEntryItemDto> items, bool includeLateSuffix)
    {
        if (items.Count == 0)
        {
            sb.Append("Nenhum").Append('\n');
            return;
        }

        foreach (var item in items)
        {
            sb.Append(item.FullName).Append(" - ").Append(item.Instituicao);
            if (includeLateSuffix && item.AddedAfterOutboundCutoff)
            {
                sb.Append(" (após ").Append(_settings.OutboundCutoffTime).Append(')');
            }
            sb.Append('\n');
        }
    }

    private MyTripEntryDto MapMyEntry(DailyTripEntry entry)
    {
        var confirmedLocal = ToLocal(entry.ConfirmedAtUtc);
        DateTime? updatedLocal = entry.UpdatedAtUtc.HasValue ? ToLocal(entry.UpdatedAtUtc.Value) : null;

        return new MyTripEntryDto
        {
            Mode = ModeToCode(entry.Mode),
            ModeLabel = ModeToLabel(entry.Mode),
            AddedAfterOutboundCutoff = entry.AddedAfterOutboundCutoff,
            ConfirmedDate = confirmedLocal.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture),
            ConfirmedTime = confirmedLocal.ToString("HH:mm", CultureInfo.InvariantCulture),
            UpdatedDate = updatedLocal?.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture),
            UpdatedTime = updatedLocal?.ToString("HH:mm", CultureInfo.InvariantCulture),
            IsUpdated = entry.UpdatedAtUtc.HasValue
        };
    }

    private static CallEntryItemDto MapCallItem(DailyTripEntry entry)
    {
        var user = entry.User;
        var fullName = user is null
            ? "Sem nome"
            : $"{user.Nome} {user.Sobrenome}".Trim();
        if (string.IsNullOrWhiteSpace(fullName))
        {
            fullName = user?.Email ?? user?.UserName ?? "Sem nome";
        }

        var instituicao = string.IsNullOrWhiteSpace(user?.Instituicao)
            ? "Instituição não informada"
            : user.Instituicao.Trim();
        var cidade = string.IsNullOrWhiteSpace(user?.Cidade)
            ? "Cidade não informada"
            : user.Cidade.Trim();
        var rota = user?.Rota?.Trim() ?? "";
        var telefone = string.IsNullOrWhiteSpace(user?.PhoneNumber) ? null : user.PhoneNumber.Trim();

        return new CallEntryItemDto
        {
            EntryId = entry.Id,
            FullName = fullName,
            Instituicao = instituicao,
            Cidade = cidade,
            Rota = rota,
            Telefone = telefone,
            TelefoneHref = BuildSafeTelHref(telefone),
            Mode = ModeToCode(entry.Mode),
            ModeLabel = ModeToLabel(entry.Mode),
            AddedAfterOutboundCutoff = entry.AddedAfterOutboundCutoff,
            OutboundChecked = entry.OutboundChecked,
            ReturnChecked = entry.ReturnChecked
        };
    }

    public static string? BuildSafeTelHref(string? phone)
    {
        if (string.IsNullOrWhiteSpace(phone))
        {
            return null;
        }

        var digits = new string(phone.Where(char.IsDigit).ToArray());
        if (digits.Length is 10 or 11)
        {
            return "tel:+55" + digits;
        }

        return digits.Length >= 8 ? "tel:" + digits : null;
    }

    private static List<InstitutionCountDto> BuildInstitutionCounts(List<DailyTripEntry> entries)
    {
        var groups = new Dictionary<string, (List<string> Labels, int Count)>(PtBrComparer);

        foreach (var entry in entries)
        {
            var raw = entry.User?.Instituicao?.Trim();
            var label = string.IsNullOrEmpty(raw) ? "Instituição não informada" : raw;

            if (!groups.TryGetValue(label, out var bucket))
            {
                bucket = (new List<string>(), 0);
            }

            bucket.Labels.Add(label);
            bucket.Count++;
            groups[label] = bucket;
        }

        return groups.Values
            .Select(g => new InstitutionCountDto
            {
                Name = g.Labels.OrderBy(l => l, PtBrComparer).First(),
                Count = g.Count
            })
            .OrderByDescending(i => i.Count)
            .ThenBy(i => i.Name, PtBrComparer)
            .ToList();
    }

    private DateTime ToLocal(DateTime utc)
    {
        var normalized = utc.Kind == DateTimeKind.Utc ? utc : DateTime.SpecifyKind(utc, DateTimeKind.Utc);
        return TimeZoneInfo.ConvertTimeFromUtc(normalized, _timeZone);
    }

    private string FormatLongDatePtBr(DateOnly date)
    {
        var text = date.ToDateTime(TimeOnly.MinValue).ToString("dddd, dd/MM/yyyy", PtBr);
        return string.IsNullOrEmpty(text) ? text : char.ToUpper(text[0], PtBr) + text[1..];
    }

    private static List<string> MergeDistinct(IEnumerable<string> defaults, IEnumerable<string?> fromDb)
    {
        var seen = new HashSet<string>(PtBrComparer);
        var result = new List<string>();

        foreach (var item in defaults.Concat(fromDb))
        {
            var trimmed = item?.Trim();
            if (!string.IsNullOrEmpty(trimmed) && seen.Add(trimmed))
            {
                result.Add(trimmed);
            }
        }

        return result;
    }

    private static (int TotalDistinct, int OutboundCount, int ReturnCount, int RoundTripCount, int OutboundOnlyCount, int ReturnOnlyCount, int PeakCount, int OutboundCheckedCount, int ReturnCheckedCount, int ReturnOnlyCheckedCount) CountEntries(
        List<DailyTripEntry> entries)
    {
        var roundTrip = 0;
        var outboundOnly = 0;
        var returnOnly = 0;
        var outboundChecked = 0;
        var returnChecked = 0;
        var returnOnlyChecked = 0;

        foreach (var e in entries)
        {
            switch (e.Mode)
            {
                case TripMode.RoundTrip:
                    roundTrip++;
                    if (e.OutboundChecked) outboundChecked++;
                    if (e.ReturnChecked) returnChecked++;
                    break;
                case TripMode.OutboundOnly:
                    outboundOnly++;
                    if (e.OutboundChecked) outboundChecked++;
                    break;
                case TripMode.ReturnOnly:
                    returnOnly++;
                    if (e.ReturnChecked)
                    {
                        returnChecked++;
                        returnOnlyChecked++;
                    }
                    break;
            }
        }

        var totalDistinct = roundTrip + outboundOnly + returnOnly;
        var outboundCount = roundTrip + outboundOnly;
        var returnCount = roundTrip + returnOnly;
        var peakCount = Math.Max(outboundCount, returnCount);

        return (totalDistinct, outboundCount, returnCount, roundTrip, outboundOnly, returnOnly, peakCount, outboundChecked, returnChecked, returnOnlyChecked);
    }

    public static string ModeToCode(TripMode mode) => mode switch
    {
        TripMode.RoundTrip => "round_trip",
        TripMode.OutboundOnly => "outbound_only",
        TripMode.ReturnOnly => "return_only",
        _ => throw new ArgumentOutOfRangeException(nameof(mode), mode, null)
    };

    public static string ModeToLabel(TripMode mode) => mode switch
    {
        TripMode.RoundTrip => "Ida e volta",
        TripMode.OutboundOnly => "Só ida",
        TripMode.ReturnOnly => "Só volta",
        _ => throw new ArgumentOutOfRangeException(nameof(mode), mode, null)
    };

    public static string VehicleToCode(TripVehicleType type) => type switch
    {
        TripVehicleType.None => "none",
        TripVehicleType.Van => "van",
        TripVehicleType.Microbus => "microbus",
        TripVehicleType.Bus => "bus",
        _ => throw new ArgumentOutOfRangeException(nameof(type), type, null)
    };

    public static string VehicleToLabel(TripVehicleType type, bool afterOutboundCutoff) => type switch
    {
        TripVehicleType.None => afterOutboundCutoff ? "Sem veículo definido" : "Sem previsão",
        TripVehicleType.Van => "Van",
        TripVehicleType.Microbus => "Micro-ônibus",
        TripVehicleType.Bus => "Ônibus",
        _ => throw new ArgumentOutOfRangeException(nameof(type), type, null)
    };
}
