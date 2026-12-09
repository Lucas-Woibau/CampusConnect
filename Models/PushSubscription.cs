using System.ComponentModel.DataAnnotations;

namespace CampusConnect.Models;

public sealed class PushSubscription
{
    public long Id { get; set; }

    [Required, MaxLength(255)]
    public string UserId { get; set; } = "";

    public ApplicationUser? User { get; set; }

    [Required, MaxLength(512)]
    public string Endpoint { get; set; } = "";

    [Required, MaxLength(64)]
    public string EndpointHash { get; set; } = "";

    [Required, MaxLength(200)]
    public string P256dh { get; set; } = "";

    [Required, MaxLength(100)]
    public string Auth { get; set; } = "";

    [MaxLength(255)]
    public string? UserAgent { get; set; }

    public DateTime CreatedAtUtc { get; set; }
    public DateTime LastUpdatedAtUtc { get; set; }
}
