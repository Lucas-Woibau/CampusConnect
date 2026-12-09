using System.Globalization;

namespace CampusConnect.Models;

public sealed class RouteDefinitionSetting
{
    public string RouteName { get; set; } = "";
    public bool OrderPendingConfirmation { get; set; }
    public List<RouteStopSetting> Stops { get; set; } = [];
}

public sealed class RouteStopSetting
{
    public string Name { get; set; } = "";
    public string? Instituicao { get; set; }
}

public sealed class TransportSettings
{
    public string TimeZoneId { get; set; } = "America/Sao_Paulo";
    public string DepartureTime { get; set; } = "16:00";
    public string OutboundCutoffTime { get; set; } = "16:00";
    public string ReturnDepartureTime { get; set; } = "21:30";
    public string ReturnCutoffTime { get; set; } = "22:00";
    public int VanMaxSeats { get; set; } = 15;
    public int MicrobusMaxSeats { get; set; } = 28;
    public int BusMaxSeats { get; set; } = 46;
    public List<RouteDefinitionSetting> ReturnRoutes { get; set; } = [];

    public TimeZoneInfo ResolveTimeZone()
    {
        try
        {
            return TimeZoneInfo.FindSystemTimeZoneById(TimeZoneId);
        }
        catch (TimeZoneNotFoundException) when (string.Equals(TimeZoneId, "America/Sao_Paulo", StringComparison.Ordinal))
        {
            return TimeZoneInfo.FindSystemTimeZoneById("E. South America Standard Time");
        }
    }

    public TimeOnly ParseDepartureTime() =>
        TimeOnly.ParseExact(DepartureTime, "HH:mm", CultureInfo.InvariantCulture);

    public TimeOnly ParseOutboundCutoffTime() =>
        TimeOnly.ParseExact(OutboundCutoffTime, "HH:mm", CultureInfo.InvariantCulture);

    public TimeOnly ParseReturnDepartureTime() =>
        TimeOnly.ParseExact(ReturnDepartureTime, "HH:mm", CultureInfo.InvariantCulture);

    public TimeOnly ParseReturnCutoffTime() =>
        TimeOnly.ParseExact(ReturnCutoffTime, "HH:mm", CultureInfo.InvariantCulture);

    public int GetSeatCapacity(TripVehicleType type) => type switch
    {
        TripVehicleType.None => 0,
        TripVehicleType.Van => VanMaxSeats,
        TripVehicleType.Microbus => MicrobusMaxSeats,
        TripVehicleType.Bus => BusMaxSeats,
        _ => throw new ArgumentOutOfRangeException(nameof(type), type, null)
    };

    public List<RouteDefinitionSetting> GetEffectiveReturnRoutes()
    {
        if (ReturnRoutes is { Count: > 0 })
        {
            return ReturnRoutes;
        }

        return CreateDefaultReturnRoutes();
    }

    private static List<RouteDefinitionSetting> CreateDefaultReturnRoutes() =>
    [
        new RouteDefinitionSetting
        {
            RouteName = "UFF, FMC, ISECENSA, IPE, UNIFLU1, UENF",
            OrderPendingConfirmation = false,
            Stops =
            [
                new RouteStopSetting { Name = "UENF", Instituicao = "UENF" },
                new RouteStopSetting { Name = "IPE", Instituicao = "IPE" },
                new RouteStopSetting { Name = "UNIFLU1", Instituicao = "UNIFLU1" },
                new RouteStopSetting { Name = "ISECENSA", Instituicao = "ISECENSA" },
                new RouteStopSetting { Name = "FMC", Instituicao = "FMC" },
                new RouteStopSetting { Name = "UFF", Instituicao = "UFF" }
            ]
        },
        new RouteDefinitionSetting
        {
            RouteName = "AV.28",
            OrderPendingConfirmation = false,
            Stops =
            [
                new RouteStopSetting { Name = "Cidade das Crianças", Instituicao = null },
                new RouteStopSetting { Name = "IFF CENTRO", Instituicao = "IFF CENTRO" },
                new RouteStopSetting { Name = "UNIVERSO", Instituicao = "UNIVERSO" },
                new RouteStopSetting { Name = "UCAM(CÂNDIDO MENDES)", Instituicao = "UCAM(CÂNDIDO MENDES)" },
                new RouteStopSetting { Name = "UNIFLU2", Instituicao = "UNIFLU2" }
            ]
        },
        new RouteDefinitionSetting
        {
            RouteName = "PORTELA",
            OrderPendingConfirmation = true,
            Stops =
            [
                new RouteStopSetting { Name = "UENF", Instituicao = "UENF" },
                new RouteStopSetting { Name = "IPE", Instituicao = "IPE" },
                new RouteStopSetting { Name = "UNIFLU1", Instituicao = "UNIFLU1" },
                new RouteStopSetting { Name = "ISECENSA", Instituicao = "ISECENSA" },
                new RouteStopSetting { Name = "FMC", Instituicao = "FMC" },
                new RouteStopSetting { Name = "UFF", Instituicao = "UFF" },
                new RouteStopSetting { Name = "IFF CENTRO", Instituicao = "IFF CENTRO" },
                new RouteStopSetting { Name = "UNIVERSO", Instituicao = "UNIVERSO" },
                new RouteStopSetting { Name = "UCAM(CÂNDIDO MENDES)", Instituicao = "UCAM(CÂNDIDO MENDES)" },
                new RouteStopSetting { Name = "UNIFLU2", Instituicao = "UNIFLU2" },
                new RouteStopSetting { Name = "IFF GUARUS", Instituicao = "IFF GUARUS" },
                new RouteStopSetting { Name = "ESTÁCIO", Instituicao = "ESTÁCIO" }
            ]
        }
    ];

    public void ValidateAndThrow()
    {
        _ = ResolveTimeZone();
        _ = ParseDepartureTime();
        var outboundCutoff = ParseOutboundCutoffTime();
        _ = ParseReturnDepartureTime();
        var returnCutoff = ParseReturnCutoffTime();

        if (returnCutoff <= outboundCutoff)
        {
            throw new InvalidOperationException("TransportSettings.ReturnCutoffTime deve ser maior que OutboundCutoffTime.");
        }

        if (VanMaxSeats < 1)
        {
            throw new InvalidOperationException("TransportSettings.VanMaxSeats deve ser >= 1.");
        }

        if (MicrobusMaxSeats <= VanMaxSeats)
        {
            throw new InvalidOperationException("TransportSettings.MicrobusMaxSeats deve ser maior que VanMaxSeats.");
        }

        if (BusMaxSeats <= MicrobusMaxSeats)
        {
            throw new InvalidOperationException("TransportSettings.BusMaxSeats deve ser maior que MicrobusMaxSeats.");
        }

        var routes = GetEffectiveReturnRoutes();
        var seenRouteNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var route in routes)
        {
            var routeName = route.RouteName?.Trim() ?? "";
            if (string.IsNullOrEmpty(routeName))
            {
                throw new InvalidOperationException("TransportSettings.ReturnRoutes contém rota com RouteName vazio.");
            }

            if (!seenRouteNames.Add(routeName))
            {
                throw new InvalidOperationException($"TransportSettings.ReturnRoutes contém rota duplicada: '{routeName}'.");
            }

            if (route.Stops is null || route.Stops.Count == 0)
            {
                throw new InvalidOperationException($"TransportSettings.ReturnRoutes['{routeName}'] deve possuir ao menos 1 parada.");
            }

            foreach (var stop in route.Stops)
            {
                if (string.IsNullOrWhiteSpace(stop.Name))
                {
                    throw new InvalidOperationException($"TransportSettings.ReturnRoutes['{routeName}'] contém parada com Name vazio.");
                }
            }
        }
    }
}
