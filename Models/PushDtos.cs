namespace CampusConnect.Models;

public sealed class PushStatusResponse
{
    public bool Enabled { get; set; }
    public string VapidPublicKey { get; set; } = "";
    public int ActiveDeviceCount { get; set; }
}

public sealed class PushSubscriptionKeysRequest
{
    public string? P256dh { get; set; }
    public string? Auth { get; set; }
}

public sealed class PushSubscribeRequest
{
    public string? Endpoint { get; set; }
    public PushSubscriptionKeysRequest? Keys { get; set; }
}

public sealed class PushUnsubscribeRequest
{
    public string? Endpoint { get; set; }
}

public sealed class PushSubscriptionActionResponse
{
    public bool Subscribed { get; set; }
    public int ActiveDeviceCount { get; set; }
    public string Message { get; set; } = "";
}

public sealed record RoutePushJob(
    DateOnly TripDate,
    string RouteName,
    string StopName,
    string? NextStopName,
    string DepartedAtLocalTime,
    bool Completed);
