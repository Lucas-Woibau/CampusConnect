namespace CampusConnect.Models;

public class DailyTripEntry
{
    public int Id { get; set; }
    public string UserId { get; set; } = "";
    public ApplicationUser? User { get; set; }
    public DateOnly TripDate { get; set; }
    public TripMode Mode { get; set; }
    public bool AddedAfterOutboundCutoff { get; set; }
    public DateTime ConfirmedAtUtc { get; set; }
    public DateTime? UpdatedAtUtc { get; set; }
    public bool OutboundChecked { get; set; }
    public DateTime? OutboundCheckedAtUtc { get; set; }
    public bool ReturnChecked { get; set; }
    public DateTime? ReturnCheckedAtUtc { get; set; }
}
