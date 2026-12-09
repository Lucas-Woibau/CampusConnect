using System.Reflection;
using System.Security.Claims;
using System.Text;
using CampusConnect.Controllers;
using CampusConnect.Models;
using CampusConnect.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Xunit;

namespace CampusConnect.Tests;

public sealed class FakeTimeProvider : TimeProvider
{
    private DateTimeOffset _utcNow;

    public FakeTimeProvider(DateTimeOffset utcNow)
    {
        _utcNow = utcNow;
    }

    public void SetLocalSaoPaulo(int year, int month, int day, int hour, int minute, int second)
    {
        var tz = new TransportSettings().ResolveTimeZone();
        var local = new DateTime(year, month, day, hour, minute, second, DateTimeKind.Unspecified);
        var utc = TimeZoneInfo.ConvertTimeToUtc(local, tz);
        _utcNow = new DateTimeOffset(utc, TimeSpan.Zero);
    }

    public override DateTimeOffset GetUtcNow() => _utcNow;
}

public class TripListTests
{
    private static ApplicationDbContext CreateDb()
    {
        var options = new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString("N"))
            .Options;
        return new ApplicationDbContext(options);
    }

    private static TripListService CreateService(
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
        string instituicao = "UENF",
        string cidade = "ITAOCARA",
        string rota = "UENF",
        string? phone = "(27) 99999-0000")
    {
        var user = new ApplicationUser
        {
            Id = id,
            UserName = $"{id}@test.local",
            Email = $"{id}@test.local",
            Nome = nome,
            Sobrenome = sobrenome,
            Instituicao = instituicao,
            Cidade = cidade,
            Rota = rota,
            PhoneNumber = phone
        };
        db.Users.Add(user);
        await db.SaveChangesAsync();
        return user;
    }

    // 1. Limites de veículo + limites customizados
    [Theory]
    [InlineData(0, TripVehicleType.None, "Sem previsão")]
    [InlineData(1, TripVehicleType.Van, "Van")]
    [InlineData(15, TripVehicleType.Van, "Van")]
    [InlineData(16, TripVehicleType.Microbus, "Micro-ônibus")]
    [InlineData(28, TripVehicleType.Microbus, "Micro-ônibus")]
    [InlineData(29, TripVehicleType.Bus, "Ônibus")]
    [InlineData(46, TripVehicleType.Bus, "Ônibus")]
    public void SuggestVehicle_DefaultThresholds_ReturnsExpected(int peak, TripVehicleType expectedType, string expectedLabel)
    {
        using var db = CreateDb();
        var clock = new FakeTimeProvider(DateTimeOffset.UtcNow);
        var service = CreateService(db, clock);

        var actual = service.SuggestVehicle(peak);
        Assert.Equal(expectedType, actual);
        Assert.Equal(expectedLabel, TripListService.VehicleToLabel(actual, afterOutboundCutoff: false));
    }

    [Fact]
    public void SuggestVehicle_CustomThresholds_RespectsSettings()
    {
        using var db = CreateDb();
        var clock = new FakeTimeProvider(DateTimeOffset.UtcNow);
        var custom = new TransportSettings { VanMaxSeats = 10, MicrobusMaxSeats = 20, BusMaxSeats = 50 };
        custom.ValidateAndThrow();
        var service = CreateService(db, clock, custom);

        Assert.Equal(TripVehicleType.Van, service.SuggestVehicle(10));
        Assert.Equal(TripVehicleType.Microbus, service.SuggestVehicle(11));
        Assert.Equal(TripVehicleType.Bus, service.SuggestVehicle(21));
        Assert.Equal(50, custom.GetSeatCapacity(TripVehicleType.Bus));
    }

    // 2. Contagem combinada (cenário real do Bruno)
    [Fact]
    public async Task Summary_CombinedCounts_CalculatesOutboundReturnTotalAndRemainingSeats()
    {
        using var db = CreateDb();
        var clock = new FakeTimeProvider(DateTimeOffset.UtcNow);
        clock.SetLocalSaoPaulo(2026, 12, 8, 14, 0, 0);
        var service = CreateService(db, clock);
        var today = new DateOnly(2026, 12, 8);

        for (int i = 1; i <= 10; i++)
        {
            await AddUserAsync(db, $"rt{i}", "Aluno", $"RT{i}");
            await service.ConfirmAsync($"rt{i}", false, today, TripMode.RoundTrip);
        }
        for (int i = 1; i <= 6; i++)
        {
            await AddUserAsync(db, $"oo{i}", "Aluno", $"OO{i}");
            await service.ConfirmAsync($"oo{i}", false, today, TripMode.OutboundOnly);
        }
        for (int i = 1; i <= 19; i++)
        {
            await AddUserAsync(db, $"ro{i}", "Aluno", $"RO{i}");
            await service.ConfirmAsync($"ro{i}", false, today, TripMode.ReturnOnly);
        }

        var state = await service.GetStateAsync("rt1", false, today);
        Assert.Equal(16, state.Summary.OutboundCount);
        Assert.Equal(29, state.Summary.ReturnCount);
        Assert.Equal(35, state.Summary.TotalDistinct);
        Assert.Equal("bus", state.Summary.VehicleCode);
        Assert.Equal(46, state.Summary.VehicleCapacity);
        Assert.Equal(17, state.Summary.ReturnRemainingSeats);
    }

    // 3. Fases e cortes (America/Sao_Paulo), defaultDate = today e datas fora de {today, tomorrow} -> 400
    [Fact]
    public async Task PhasesAndDateBoundaries_RespectsSaoPauloClock()
    {
        using var db = CreateDb();
        var clock = new FakeTimeProvider(DateTimeOffset.UtcNow);
        var service = CreateService(db, clock);
        await AddUserAsync(db, "u1", "Ana", "Lima");

        var today = new DateOnly(2026, 12, 8);
        var tomorrow = today.AddDays(1);

        clock.SetLocalSaoPaulo(2026, 12, 8, 15, 59, 59);
        var s1 = await service.GetStateAsync("u1", false, today);
        Assert.Equal("open", s1.Phase);
        Assert.Equal("2026-12-08", s1.DefaultDate);

        clock.SetLocalSaoPaulo(2026, 12, 8, 16, 0, 0);
        var s2 = await service.GetStateAsync("u1", false, today);
        Assert.Equal("return_only", s2.Phase);
        Assert.Equal("2026-12-08", s2.DefaultDate);

        clock.SetLocalSaoPaulo(2026, 12, 8, 21, 59, 59);
        var s3 = await service.GetStateAsync("u1", false, today);
        Assert.Equal("return_only", s3.Phase);

        clock.SetLocalSaoPaulo(2026, 12, 8, 22, 0, 0);
        var s4 = await service.GetStateAsync("u1", true, today);
        Assert.Equal("closed", s4.Phase);
        Assert.Equal("2026-12-08", s4.DefaultDate);

        var (statusPast, _, errPast) = await service.ConfirmAsync("u1", false, today.AddDays(-1), TripMode.ReturnOnly);
        Assert.Equal(400, statusPast);
        Assert.Equal("invalid_date", errPast?.Code);

        var (statusFuture, _, errFuture) = await service.ConfirmAsync("u1", false, tomorrow.AddDays(1), TripMode.ReturnOnly);
        Assert.Equal(400, statusFuture);
        Assert.Equal("invalid_date", errFuture?.Code);
    }

    // 4. Congelamento automático às 16:00
    [Fact]
    public async Task AutoLockAt1600_CreatesDailyTripAndExcludesOutboundOnlyFromReturnSeats()
    {
        using var db = CreateDb();
        var clock = new FakeTimeProvider(DateTimeOffset.UtcNow);
        clock.SetLocalSaoPaulo(2026, 12, 8, 15, 30, 0);
        var service = CreateService(db, clock);
        var today = new DateOnly(2026, 12, 8);

        for (int i = 1; i <= 10; i++)
        {
            await AddUserAsync(db, $"rt{i}", "Aluno", $"RT{i}");
            await service.ConfirmAsync($"rt{i}", false, today, TripMode.RoundTrip);
        }
        for (int i = 1; i <= 3; i++)
        {
            await AddUserAsync(db, $"oo{i}", "Aluno", $"OO{i}");
            await service.ConfirmAsync($"oo{i}", false, today, TripMode.OutboundOnly);
        }

        Assert.Empty(db.DailyTrips);

        clock.SetLocalSaoPaulo(2026, 12, 8, 16, 0, 0);
        var state = await service.GetStateAsync("rt1", false, today);

        Assert.Equal("auto_locked", state.Summary.VehicleSource);
        Assert.Equal("van", state.Summary.VehicleCode);
        Assert.Equal(15, state.Summary.VehicleCapacity);
        Assert.Equal(5, state.Summary.ReturnRemainingSeats);
        Assert.Single(db.DailyTrips);
    }

    // 5. Congelamento não encolhe veículo após saída
    [Fact]
    public async Task AutoLockedVehicle_DoesNotShrinkWhenReturnOnlyStudentsRemoveAfter1600()
    {
        using var db = CreateDb();
        var clock = new FakeTimeProvider(DateTimeOffset.UtcNow);
        clock.SetLocalSaoPaulo(2026, 12, 8, 15, 0, 0);
        var service = CreateService(db, clock);
        var today = new DateOnly(2026, 12, 8);

        for (int i = 1; i <= 14; i++)
        {
            await AddUserAsync(db, $"rt{i}", "Aluno", $"RT{i}");
            await service.ConfirmAsync($"rt{i}", false, today, TripMode.RoundTrip);
        }
        for (int i = 1; i <= 2; i++)
        {
            await AddUserAsync(db, $"ro{i}", "Aluno", $"RO{i}");
            await service.ConfirmAsync($"ro{i}", false, today, TripMode.ReturnOnly);
        }

        clock.SetLocalSaoPaulo(2026, 12, 8, 16, 0, 0);
        var locked = await service.GetStateAsync("ro1", false, today);
        Assert.Equal("microbus", locked.Summary.VehicleCode);
        Assert.Equal(28, locked.Summary.VehicleCapacity);

        clock.SetLocalSaoPaulo(2026, 12, 8, 17, 0, 0);
        await service.RemoveAsync("ro1", false, today);
        await service.RemoveAsync("ro2", false, today);

        var after = await service.GetStateAsync("rt1", false, today);
        Assert.Equal("microbus", after.Summary.VehicleCode);
        Assert.Equal(28, after.Summary.VehicleCapacity);
        Assert.Equal(14, after.Summary.ReturnRemainingSeats);
    }

    [Fact]
    public async Task AutoLockedVehicle_DoesNotShrinkWhenRemoveIsFirstCallAfter1600()
    {
        using var db = CreateDb();
        var clock = new FakeTimeProvider(DateTimeOffset.UtcNow);
        clock.SetLocalSaoPaulo(2026, 12, 8, 15, 0, 0);
        var service = CreateService(db, clock);
        var today = new DateOnly(2026, 12, 8);

        for (int i = 1; i <= 14; i++)
        {
            await AddUserAsync(db, $"rt{i}", "Aluno", $"RT{i}");
            await service.ConfirmAsync($"rt{i}", false, today, TripMode.RoundTrip);
        }
        for (int i = 1; i <= 2; i++)
        {
            await AddUserAsync(db, $"ro{i}", "Aluno", $"RO{i}");
            await service.ConfirmAsync($"ro{i}", false, today, TripMode.ReturnOnly);
        }

        // Sem GetStateAsync prévio após 16:00: RemoveAsync deve congelar Micro-ônibus (16) antes de excluir.
        clock.SetLocalSaoPaulo(2026, 12, 8, 16, 1, 0);
        var (status1, removed1, _) = await service.RemoveAsync("ro1", false, today);
        Assert.Equal(200, status1);
        Assert.True(removed1!.Removed);
        Assert.Equal("auto_locked", removed1.State.Summary.VehicleSource);
        Assert.Equal("microbus", removed1.State.Summary.VehicleCode);
        Assert.Equal(28, removed1.State.Summary.VehicleCapacity);
        Assert.Equal(13, removed1.State.Summary.ReturnRemainingSeats);

        var (status2, removed2, _) = await service.RemoveAsync("ro2", false, today);
        Assert.Equal(200, status2);
        Assert.Equal("microbus", removed2!.State.Summary.VehicleCode);
        Assert.Equal(14, removed2.State.Summary.ReturnRemainingSeats);
    }

    // 6. Trava de vagas em Só volta (16:00..21:59) + reabertura + 0 inscritos -> no_trip_today
    [Fact]
    public async Task ReturnOnlyAfter1600_EnforcesSeatsAndReopensOnRemoveAndBlocksWhenNoTrip()
    {
        using var db = CreateDb();
        var clock = new FakeTimeProvider(DateTimeOffset.UtcNow);
        var today = new DateOnly(2026, 12, 8);

        // Caso sem inscritos às 16:00 -> no_trip_today
        clock.SetLocalSaoPaulo(2026, 12, 8, 16, 5, 0);
        var service = CreateService(db, clock);
        await AddUserAsync(db, "solo", "Solo", "Aluno");
        var (statusNoTrip, _, errNoTrip) = await service.ConfirmAsync("solo", false, today, TripMode.ReturnOnly);
        Assert.Equal(409, statusNoTrip);
        Assert.Equal("no_trip_today", errNoTrip?.Code);

        // Novo cenário com Van (15): 14 RT antes das 16h, 1 vaga na volta após 16h
        using var db2 = CreateDb();
        var clock2 = new FakeTimeProvider(DateTimeOffset.UtcNow);
        clock2.SetLocalSaoPaulo(2026, 12, 8, 15, 0, 0);
        var service2 = CreateService(db2, clock2);

        for (int i = 1; i <= 14; i++)
        {
            await AddUserAsync(db2, $"u{i}", "Aluno", $"U{i}");
            await service2.ConfirmAsync($"u{i}", false, today, TripMode.RoundTrip);
        }
        await AddUserAsync(db2, "late1", "Late", "Um");
        await AddUserAsync(db2, "late2", "Late", "Dois");

        clock2.SetLocalSaoPaulo(2026, 12, 8, 16, 10, 0);
        var (st1, ok1, _) = await service2.ConfirmAsync("late1", false, today, TripMode.ReturnOnly);
        Assert.Equal(200, st1);
        Assert.True(ok1!.State.MyEntry!.AddedAfterOutboundCutoff);
        Assert.Equal(0, ok1.State.Summary.ReturnRemainingSeats);

        var (st2, _, errFull) = await service2.ConfirmAsync("late2", false, today, TripMode.ReturnOnly);
        Assert.Equal(409, st2);
        Assert.Equal("return_full", errFull?.Code);

        // Remover late1 libera a vaga imediatamente
        var (stRem, remOk, _) = await service2.RemoveAsync("late1", false, today);
        Assert.Equal(200, stRem);
        Assert.True(remOk!.Removed);
        Assert.Equal(1, remOk.State.Summary.ReturnRemainingSeats);

        var (st3, ok3, _) = await service2.ConfirmAsync("late2", false, today, TripMode.ReturnOnly);
        Assert.Equal(200, st3);
        Assert.Equal("created", ok3!.Action);
    }

    // 7. Bloqueio da ida após 16:00
    [Fact]
    public async Task After1600_BlocksOutboundModesAndLocksExistingOutboundEntries()
    {
        using var db = CreateDb();
        var clock = new FakeTimeProvider(DateTimeOffset.UtcNow);
        clock.SetLocalSaoPaulo(2026, 12, 8, 15, 0, 0);
        var service = CreateService(db, clock);
        var today = new DateOnly(2026, 12, 8);

        await AddUserAsync(db, "rt", "João", "RT");
        await AddUserAsync(db, "oo", "Maria", "OO");
        await AddUserAsync(db, "out", "Pedro", "Fora");

        await service.ConfirmAsync("rt", false, today, TripMode.RoundTrip);
        await service.ConfirmAsync("oo", false, today, TripMode.OutboundOnly);

        clock.SetLocalSaoPaulo(2026, 12, 8, 16, 0, 0);

        var (s1, _, e1) = await service.ConfirmAsync("out", false, today, TripMode.RoundTrip);
        Assert.Equal(409, s1);
        Assert.Equal("outbound_cutoff_passed", e1?.Code);

        var (s2, _, e2) = await service.ConfirmAsync("out", false, today, TripMode.OutboundOnly);
        Assert.Equal(409, s2);
        Assert.Equal("outbound_cutoff_passed", e2?.Code);

        var (s3, _, e3) = await service.ConfirmAsync("oo", false, today, TripMode.ReturnOnly);
        Assert.Equal(409, s3);
        Assert.Equal("outbound_entry_locked", e3?.Code);

        var (s4, _, e4) = await service.RemoveAsync("rt", false, today);
        Assert.Equal(409, s4);
        Assert.Equal("outbound_entry_locked", e4?.Code);
    }

    // 8. Corte total às 22:00 (e tomorrow continua open)
    [Fact]
    public async Task At2200_ClosesTodayAndKeepsTomorrowOpen()
    {
        using var db = CreateDb();
        var clock = new FakeTimeProvider(DateTimeOffset.UtcNow);
        clock.SetLocalSaoPaulo(2026, 12, 8, 15, 0, 0);
        var service = CreateService(db, clock);
        var today = new DateOnly(2026, 12, 8);
        var tomorrow = today.AddDays(1);

        await AddUserAsync(db, "ro", "Ana", "RO");
        await AddUserAsync(db, "out", "Bia", "Out");
        await service.ConfirmAsync("ro", false, today, TripMode.ReturnOnly);

        clock.SetLocalSaoPaulo(2026, 12, 8, 22, 0, 0);

        var (s1, _, e1) = await service.ConfirmAsync("out", false, today, TripMode.ReturnOnly);
        Assert.Equal(409, s1);
        Assert.Equal("return_cutoff_passed", e1?.Code);

        var (s2, _, e2) = await service.RemoveAsync("ro", false, today);
        Assert.Equal(409, s2);
        Assert.Equal("return_cutoff_passed", e2?.Code);

        var (s3, ok3, _) = await service.ConfirmAsync("out", false, tomorrow, TripMode.RoundTrip);
        Assert.Equal(200, s3);
        Assert.Equal("created", ok3!.Action);
    }

    // 9. Override manual do admin (SetTripVehicle)
    [Fact]
    public async Task SetTripVehicle_ManualUpDownAndAutoRestore_PreservesEntries()
    {
        using var db = CreateDb();
        var clock = new FakeTimeProvider(DateTimeOffset.UtcNow);
        clock.SetLocalSaoPaulo(2026, 12, 8, 15, 0, 0);
        var service = CreateService(db, clock);
        var today = new DateOnly(2026, 12, 8);

        await AddUserAsync(db, "admin", "Admin", "User");
        for (int i = 1; i <= 15; i++)
        {
            await AddUserAsync(db, $"u{i}", "Aluno", $"U{i}");
            await service.ConfirmAsync($"u{i}", false, today, TripMode.RoundTrip);
        }

        clock.SetLocalSaoPaulo(2026, 12, 8, 16, 5, 0);
        var (stUp, okUp, _) = await service.SetTripVehicleAsync("admin", new SetTripVehicleRequest
        {
            Date = "2026-12-08",
            VehicleCode = "microbus"
        });
        Assert.Equal(200, stUp);
        Assert.Equal("manual", okUp!.CallData.TripSummary.VehicleSource);
        Assert.Equal(13, okUp.CallData.TripSummary.ReturnRemainingSeats);

        // Adiciona +3 em Só volta => 18 na volta
        for (int i = 16; i <= 18; i++)
        {
            await AddUserAsync(db, $"u{i}", "Aluno", $"U{i}");
            await service.ConfirmAsync($"u{i}", false, today, TripMode.ReturnOnly);
        }

        // Admin reduz para Van (15): não apaga ninguém, 0 vagas, excesso 3
        var (stDown, okDown, _) = await service.SetTripVehicleAsync("admin", new SetTripVehicleRequest
        {
            Date = "2026-12-08",
            VehicleCode = "van"
        });
        Assert.Equal(200, stDown);
        Assert.Equal(18, okDown!.CallData.TripSummary.ReturnCount);
        Assert.Equal(0, okDown.CallData.TripSummary.ReturnRemainingSeats);
        Assert.Equal(3, okDown.CallData.TripSummary.ReturnOverCapacityBy);

        await AddUserAsync(db, "extra", "Extra", "Aluno");
        var (stBlocked, _, errBlocked) = await service.ConfirmAsync("extra", false, today, TripMode.ReturnOnly);
        Assert.Equal(409, stBlocked);
        Assert.Equal("return_full", errBlocked?.Code);

        // Remover Só volta mesmo acima da capacidade continua funcionando
        var (stRem, remRes, _) = await service.RemoveAsync("u18", false, today);
        Assert.Equal(200, stRem);
        Assert.True(remRes!.Removed);

        // Opção "auto" restaura IsManualOverride = false
        var (stAuto, okAuto, _) = await service.SetTripVehicleAsync("admin", new SetTripVehicleRequest
        {
            Date = "2026-12-08",
            VehicleCode = "auto"
        });
        Assert.Equal(200, stAuto);
        Assert.Equal("auto_locked", okAuto!.CallData.TripSummary.VehicleSource);
        Assert.Equal("microbus", okAuto.CallData.TripSummary.VehicleCode);
    }

    // 10. Ciclo de inscrição antes das 16:00
    [Fact]
    public async Task OpenPhaseLifecycle_CreateUnchangedUpdateAndDelete()
    {
        using var db = CreateDb();
        var clock = new FakeTimeProvider(DateTimeOffset.UtcNow);
        clock.SetLocalSaoPaulo(2026, 12, 8, 10, 0, 0);
        var service = CreateService(db, clock);
        var today = new DateOnly(2026, 12, 8);

        await AddUserAsync(db, "u1", "Carlos", "Silva");

        var (_, c1, _) = await service.ConfirmAsync("u1", false, today, TripMode.RoundTrip);
        Assert.Equal("created", c1!.Action);
        Assert.False(c1.State.MyEntry!.IsUpdated);
        Assert.False(c1.State.MyEntry.AddedAfterOutboundCutoff);

        var (_, c2, _) = await service.ConfirmAsync("u1", false, today, TripMode.RoundTrip);
        Assert.Equal("unchanged", c2!.Action);
        Assert.False(c2.State.MyEntry!.IsUpdated);

        var dbEntry = await db.DailyTripEntries.FirstAsync();
        var callSvc = service;
        await callSvc.ToggleCheckAsync(new ToggleCheckRequest { EntryId = dbEntry.Id, Leg = "return", Checked = true });

        var (_, c3, _) = await service.ConfirmAsync("u1", false, today, TripMode.OutboundOnly);
        Assert.Equal("updated", c3!.Action);
        Assert.True(c3.State.MyEntry!.IsUpdated);

        var reloaded = await db.DailyTripEntries.AsNoTracking().FirstAsync();
        Assert.False(reloaded.ReturnChecked);
        Assert.Null(reloaded.ReturnCheckedAtUtc);

        var (_, rem, _) = await service.RemoveAsync("u1", false, today);
        Assert.True(rem!.Removed);
        Assert.Empty(db.DailyTripEntries);
    }

    // 11. Conferência do motorista e filtros
    [Fact]
    public async Task ToggleCheckAndFilters_EnforceLegRulesAndKeepGlobalSummary()
    {
        using var db = CreateDb();
        var clock = new FakeTimeProvider(DateTimeOffset.UtcNow);
        clock.SetLocalSaoPaulo(2026, 12, 8, 14, 0, 0);
        var service = CreateService(db, clock);
        var today = new DateOnly(2026, 12, 8);

        await AddUserAsync(db, "rt", "Bruno", "RT", "UENF");
        await AddUserAsync(db, "oo", "Caio", "OO", "UENF");
        await AddUserAsync(db, "ro", "Duda", "RO", "IFF CENTRO");

        await service.ConfirmAsync("rt", false, today, TripMode.RoundTrip);
        await service.ConfirmAsync("oo", false, today, TripMode.OutboundOnly);
        await service.ConfirmAsync("ro", false, today, TripMode.ReturnOnly);

        var entries = await db.DailyTripEntries.ToListAsync();
        var rtId = entries.First(e => e.UserId == "rt").Id;
        var ooId = entries.First(e => e.UserId == "oo").Id;
        var roId = entries.First(e => e.UserId == "ro").Id;

        // Após 22:00 conferência continua funcionando
        clock.SetLocalSaoPaulo(2026, 12, 8, 22, 30, 0);

        var (stRt, okRt, _) = await service.ToggleCheckAsync(new ToggleCheckRequest { EntryId = rtId, Leg = "return", Checked = true });
        Assert.Equal(200, stRt);
        Assert.True(okRt!.Checked);

        var (stOoErr, _, _) = await service.ToggleCheckAsync(new ToggleCheckRequest { EntryId = ooId, Leg = "return", Checked = true });
        Assert.Equal(400, stOoErr);

        var (stRoErr, _, _) = await service.ToggleCheckAsync(new ToggleCheckRequest { EntryId = roId, Leg = "outbound", Checked = true });
        Assert.Equal(400, stRoErr);

        // Filtro escondendo Só volta (UENF) preserva tripSummary.returnOnlyCount global = 1
        var filteredCall = await service.GetCallDataAsync(today, "UENF", null, null);
        Assert.Empty(filteredCall.ReturnOnlyItems);
        Assert.Equal(1, filteredCall.TripSummary.ReturnOnlyCount);
        Assert.Equal(2, filteredCall.FilteredCounts.TotalVisible);
    }

    // 12. Texto WhatsApp, gráfico por instituição e telefoneHref seguro
    [Fact]
    public async Task WhatsappTextInstitutionsAndPhoneHref_FormatCorrectly()
    {
        using var db = CreateDb();
        var clock = new FakeTimeProvider(DateTimeOffset.UtcNow);
        clock.SetLocalSaoPaulo(2026, 12, 8, 14, 0, 0);
        var service = CreateService(db, clock);
        var today = new DateOnly(2026, 12, 8);

        await AddUserAsync(db, "u1", "Zeca", "Alves", " UENF ", "ITAOCARA", "UENF", "(27) 99999-1111");
        await AddUserAsync(db, "u2", "Ana", "Borges", "UENF", "ITAOCARA", "UENF", "123");
        await service.ConfirmAsync("u1", false, today, TripMode.RoundTrip);
        await service.ConfirmAsync("u2", false, today, TripMode.RoundTrip);

        clock.SetLocalSaoPaulo(2026, 12, 8, 16, 15, 0);
        await AddUserAsync(db, "u3", "Beto", "Costa", "IFF CENTRO", "ITAOCARA", "UENF", "javascript:alert(1)");
        await service.ConfirmAsync("u3", false, today, TripMode.ReturnOnly);

        var state = await service.GetStateAsync("u1", false, today);
        Assert.Single(state.Institutions, i => i.Name.Equals("UENF", StringComparison.OrdinalIgnoreCase) && i.Count == 2);
        Assert.Single(state.Institutions, i => i.Name == "IFF CENTRO" && i.Count == 1);

        var callNoFilter = await service.GetCallDataAsync(today, null, null, null);
        Assert.Contains("Filtros: nenhum", callNoFilter.WhatsappText);
        Assert.Contains("Só volta (sem carteirinha na ida)\nBeto Costa - IFF CENTRO (após 16:00)", callNoFilter.WhatsappText);
        Assert.Contains("Ida e volta\nAna Borges - UENF\nZeca Alves - UENF", callNoFilter.WhatsappText);
        Assert.Contains("Só ida\nNenhum", callNoFilter.WhatsappText);

        var roItem = Assert.Single(callNoFilter.ReturnOnlyItems);
        Assert.Null(roItem.TelefoneHref);
        Assert.Equal("tel:+5527999991111", callNoFilter.OtherItems.First(i => i.FullName == "Zeca Alves").TelefoneHref);

        var callFiltered = await service.GetCallDataAsync(today, "IFF CENTRO", "ITAOCARA", null);
        Assert.Contains("Filtros: Instituição: IFF CENTRO, Cidade: ITAOCARA", callFiltered.WhatsappText);
    }

    // 13. Segurança e PDF
    [Fact]
    public async Task SecurityAttributesAndCallPdf_AreEnforcedAndGenerateValidPdf()
    {
        var reportAuth = typeof(ReportController).GetCustomAttribute<AuthorizeAttribute>();
        Assert.NotNull(reportAuth);
        Assert.Null(reportAuth!.Roles);

        var callPdfAuth = typeof(ReportController).GetMethod(nameof(ReportController.CallPdf))!
            .GetCustomAttribute<AuthorizeAttribute>();
        Assert.NotNull(callPdfAuth);
        Assert.Equal("admin,motorista", callPdfAuth!.Roles);

        var fullReportAuth = typeof(ReportController).GetMethod(nameof(ReportController.GenerateReportFull))!
            .GetCustomAttribute<AuthorizeAttribute>();
        Assert.NotNull(fullReportAuth);
        Assert.Equal("admin", fullReportAuth!.Roles);

        Assert.NotNull(typeof(TripListController).GetMethod(nameof(TripListController.Confirm))!
            .GetCustomAttribute<ValidateAntiForgeryTokenAttribute>());
        Assert.NotNull(typeof(TripListController).GetMethod(nameof(TripListController.Remove))!
            .GetCustomAttribute<ValidateAntiForgeryTokenAttribute>());
        Assert.NotNull(typeof(UsersController).GetMethod(nameof(UsersController.ToggleCheck))!
            .GetCustomAttribute<ValidateAntiForgeryTokenAttribute>());
        Assert.NotNull(typeof(UsersController).GetMethod(nameof(UsersController.SetTripVehicle))!
            .GetCustomAttribute<ValidateAntiForgeryTokenAttribute>());
        Assert.NotNull(typeof(ReportController).GetMethod(nameof(ReportController.GenerateReportFull))!
            .GetCustomAttribute<ValidateAntiForgeryTokenAttribute>());

        using var db = CreateDb();
        var clock = new FakeTimeProvider(DateTimeOffset.UtcNow);
        clock.SetLocalSaoPaulo(2026, 12, 8, 15, 0, 0);
        var service = CreateService(db, clock);
        var today = new DateOnly(2026, 12, 8);

        await AddUserAsync(db, "u1", "Carla", "Melo", "", "", "UENF", null);
        await service.ConfirmAsync("u1", false, today, TripMode.RoundTrip);

        clock.SetLocalSaoPaulo(2026, 12, 8, 16, 10, 0);
        await AddUserAsync(db, "u2", "Davi", "Nunes", "IFF CENTRO", "ITAOCARA", "UENF", null);
        await service.ConfirmAsync("u2", false, today, TripMode.ReturnOnly);

        var controller = new ReportController(service, db)
        {
            ControllerContext = new ControllerContext
            {
                HttpContext = new DefaultHttpContext
                {
                    User = new ClaimsPrincipal(new ClaimsIdentity(new[]
                    {
                        new Claim(ClaimTypes.Role, "admin")
                    }, "Test"))
                }
            }
        };

        var result = await controller.CallPdf("2026-12-08", null, null, null, CancellationToken.None);
        var fileResult = Assert.IsType<FileContentResult>(result);
        Assert.Equal("application/pdf", fileResult.ContentType);
        Assert.Equal("Chamada_2026-12-08.pdf", fileResult.FileDownloadName);
        Assert.StartsWith("%PDF-", Encoding.ASCII.GetString(fileResult.FileContents, 0, 5));
    }
}
