namespace CampusConnect.Models;

public sealed class PushSettings
{
    public string Subject { get; set; } = "mailto:admin@campusconnect.local";
    public string PublicKey { get; set; } = "";
    public string PrivateKey { get; set; } = "";
    public int MaxSubscriptionsPerUser { get; set; } = 5;
    public List<string> AllowedEndpointHosts { get; set; } =
    [
        "fcm.googleapis.com",
        "*.push.services.mozilla.com",
        "*.notify.windows.com",
        "*.push.apple.com",
        "*.push.samsungosp.com"
    ];

    public bool IsConfigured =>
        !string.IsNullOrWhiteSpace(Subject) &&
        !string.IsNullOrWhiteSpace(PublicKey) &&
        !string.IsNullOrWhiteSpace(PrivateKey);
}
