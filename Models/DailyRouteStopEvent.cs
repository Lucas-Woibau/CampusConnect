namespace CampusConnect.Models;

public class DailyRouteStopEvent
{
    public int Id { get; set; }
    public int DailyRouteRunId { get; set; }
    public DailyRouteRun? DailyRouteRun { get; set; }
    public int StopIndex { get; set; }
    public string StopName { get; set; } = "";
    public DateTime DepartedAtUtc { get; set; }
    public string? MarkedByUserId { get; set; }
    public ApplicationUser? MarkedByUser { get; set; }
}
