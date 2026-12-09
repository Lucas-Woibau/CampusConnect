namespace CampusConnect.Models;

public sealed class RouteTrackerPageViewModel
{
    public string InitialStateJson { get; set; } = "{}";
    public string TripSummaryInitialStateJson { get; set; } = "{}";
}

public sealed class RouteTrackerStateDto
{
    public string Date { get; set; } = "";
    public string DateLabel { get; set; } = "";
    public string ServerNowLocal { get; set; } = "";
    public string DefaultRouteName { get; set; } = "";
    public string? UserRouteName { get; set; }
    public bool CanOperate { get; set; }
    public bool IsAdmin { get; set; }
    public List<RouteRunItemDto> Routes { get; set; } = new();
}

public sealed class RouteRunItemDto
{
    public string RouteName { get; set; } = "";
    public bool OrderPendingConfirmation { get; set; }
    public string Status { get; set; } = "";
    public string SummaryText { get; set; } = "";
    public string? DriverName { get; set; }
    public bool IsOwnedByCurrentUser { get; set; }
    public bool CanClaim { get; set; }
    public bool CanAdvance { get; set; }
    public bool CanUndo { get; set; }
    public bool CanRelease { get; set; }
    public int CurrentStopIndex { get; set; }
    public int? NextStopIndex { get; set; }
    public string? NextStopName { get; set; }
    public string? LastUpdatedTime { get; set; }
    public List<RouteStopStateDto> Stops { get; set; } = new();
}

public sealed class RouteStopStateDto
{
    public int Index { get; set; }
    public string Name { get; set; } = "";
    public string State { get; set; } = "";
    public string? DepartedTime { get; set; }
    public int? ConfirmedReturnCount { get; set; }
}

public sealed class RouteClaimRequest
{
    public string? RouteName { get; set; }
}

public sealed class RouteAdvanceRequest
{
    public string? RouteName { get; set; }
    public int? ExpectedStopIndex { get; set; }
}

public sealed class RouteUndoRequest
{
    public string? RouteName { get; set; }
}

public sealed class RouteReleaseRequest
{
    public string? RouteName { get; set; }
}

public sealed class RouteActionResponse
{
    public bool Changed { get; set; }
    public string Message { get; set; } = "";
    public RouteTrackerStateDto State { get; set; } = new();
}

public sealed class RouteTrackerErrorResponse
{
    public string Code { get; set; } = "";
    public string Message { get; set; } = "";
    public RouteTrackerStateDto? State { get; set; }
}
