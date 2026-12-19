namespace MintServer.GameServer.Game.MintServer.Domain;

public interface IDomainEvent { }

public sealed record CharactersAcquiredEvent(IReadOnlyList<string> CharacterKeys) : IDomainEvent;

/// <summary>Session-local, world-thread event bus. Subscribers are synchronous projectors.</summary>
public sealed class DomainEventBus
{
    private readonly Dictionary<Type, List<Delegate>> _handlers = [];

    public IDisposable Subscribe<TEvent>(Action<TEvent> handler) where TEvent : IDomainEvent
    {
        ArgumentNullException.ThrowIfNull(handler);
        if (!_handlers.TryGetValue(typeof(TEvent), out var handlers))
            _handlers.Add(typeof(TEvent), handlers = []);
        handlers.Add(handler);
        return new Subscription(() =>
        {
            if (!_handlers.TryGetValue(typeof(TEvent), out var current)) return;
            current.Remove(handler);
            if (current.Count == 0) _handlers.Remove(typeof(TEvent));
        });
    }

    public void Publish<TEvent>(TEvent value) where TEvent : IDomainEvent
    {
        if (!_handlers.TryGetValue(typeof(TEvent), out var handlers)) return;
        foreach (var handler in handlers.ToArray()) ((Action<TEvent>)handler)(value);
    }

    private sealed class Subscription(Action unsubscribe) : IDisposable
    {
        private Action? _unsubscribe = unsubscribe;
        public void Dispose() => Interlocked.Exchange(ref _unsubscribe, null)?.Invoke();
    }
}