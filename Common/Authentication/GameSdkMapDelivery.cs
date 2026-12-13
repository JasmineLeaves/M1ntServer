using System.Net;
using System.Threading.Channels;

namespace MintServer.Authentication;

public sealed record GameMailRecord(string Id, string Title, string Subtitle, string Body, string Sender,
    string Attachments, long SentUtc, long ExpiresUtc, bool Starred, bool Read, bool Claimed);
public sealed record GameMapSnapshot(ulong RoleId, IReadOnlyList<string> Teleports, IReadOnlyList<string> Fog)
{
    public IReadOnlyList<GameMailRecord> Mail { get; init; } = [];
    public bool IncludesMail { get; init; }
}

/// <summary>Immutable world snapshots cross to the authenticated TCP writer through a bounded mailbox.</summary>
public sealed class GameSdkMapDelivery
{
    private readonly object _gate = new();
    private readonly Dictionary<(string Unique, IPAddress Remote), Subscription> _subscriptions = [];

    public Subscription Bind(string unique, IPAddress remote)
    {
        lock (_gate)
        {
            var key = (unique, remote);
            if (_subscriptions.ContainsKey(key)) throw new InvalidDataException("GameSDK identity already has a map subscription.");
            var subscription = new Subscription(() => { lock (_gate) { _subscriptions.Remove(key); } });
            _subscriptions.Add(key, subscription);
            return subscription;
        }
    }

    public bool Publish(string unique, IPAddress remote, GameMapSnapshot snapshot)
    {
        lock (_gate)
        {
            return _subscriptions.TryGetValue((unique, remote), out var subscription) && subscription.Publish(snapshot);
        }
    }

    public sealed class Subscription(Action remove) : IDisposable
    {
        private readonly Channel<GameMapSnapshot> _updates = Channel.CreateBounded<GameMapSnapshot>(
            new BoundedChannelOptions(1) { SingleReader = true, FullMode = BoundedChannelFullMode.DropOldest });
        private volatile bool _disposed;
        public ChannelReader<GameMapSnapshot> Reader => _updates.Reader;
        internal bool Publish(GameMapSnapshot value) => !_disposed && _updates.Writer.TryWrite(new(value.RoleId,
            Array.AsReadOnly(value.Teleports.ToArray()), Array.AsReadOnly(value.Fog.ToArray()))
            { Mail = Array.AsReadOnly(value.Mail.ToArray()), IncludesMail = value.IncludesMail });
        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            remove();
            _updates.Writer.TryComplete();
        }
    }
}
