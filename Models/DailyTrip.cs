namespace CampusConnect.Models;

public class DailyTrip
{
    public DateOnly TripDate { get; set; }
    public TripVehicleType VehicleType { get; set; }
    public int SeatCapacity { get; set; }
    public bool IsManualOverride { get; set; }
    public DateTime LockedAtUtc { get; set; }
    public string? UpdatedByUserId { get; set; }
    public ApplicationUser? UpdatedByUser { get; set; }
}
