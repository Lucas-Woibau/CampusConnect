namespace CampusConnect.Models;

public class DailyRouteRun
{
    public int Id { get; set; }
    public DateOnly TripDate { get; set; }
    public string RouteName { get; set; } = "";
    public string? DriverUserId { get; set; }
    public ApplicationUser? DriverUser { get; set; }
    public int CurrentStopIndex { get; set; } = -1;
    public DateTime? ClaimedAtUtc { get; set; }
    public DateTime LastUpdatedAtUtc { get; set; }
    public List<DailyRouteStopEvent> StopEvents { get; set; } = new();
}
