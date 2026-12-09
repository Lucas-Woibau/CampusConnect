using System.Threading.Channels;
using CampusConnect.Models;

namespace CampusConnect.Services;

public interface IPushNotificationQueue
{
    bool TryEnqueue(RoutePushJob job);
    IAsyncEnumerable<RoutePushJob> ReadAllAsync(CancellationToken ct = default);
}

public sealed class PushNotificationQueue : IPushNotificationQueue
{
    private readonly Channel<RoutePushJob> _channel = Channel.CreateBounded<RoutePushJob>(
        new BoundedChannelOptions(100)
        {
            FullMode = BoundedChannelFullMode.DropOldest,
            SingleReader = true
        });

    public bool TryEnqueue(RoutePushJob job) => _channel.Writer.TryWrite(job);

    public IAsyncEnumerable<RoutePushJob> ReadAllAsync(CancellationToken ct = default) =>
        _channel.Reader.ReadAllAsync(ct);
}
