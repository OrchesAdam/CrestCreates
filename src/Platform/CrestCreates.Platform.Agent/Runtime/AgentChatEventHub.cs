using System.Collections.Concurrent;
using System.Threading.Channels;

namespace CrestCreates.Platform.Agent.Runtime;

public sealed record AgentChatEvent(string Type, string DataJson, DateTimeOffset At);

/// <summary>Process-local SSE fan-out keyed by session. Slow subscribers drop the oldest events.</summary>
public sealed class AgentChatEventHub
{
    private const int SubscriberCapacity = 256;

    private readonly ConcurrentDictionary<Guid, ConcurrentDictionary<long, Channel<AgentChatEvent>>> _subscribers = new();
    private long _nextId;

    public AgentChatSubscription Subscribe(Guid sessionId)
    {
        var channel = Channel.CreateBounded<AgentChatEvent>(new BoundedChannelOptions(SubscriberCapacity)
        {
            FullMode = BoundedChannelFullMode.DropOldest,
            SingleReader = true,
            SingleWriter = false
        });
        var id = Interlocked.Increment(ref _nextId);
        _subscribers.GetOrAdd(sessionId, _ => new ConcurrentDictionary<long, Channel<AgentChatEvent>>())[id] = channel;
        return new AgentChatSubscription(this, sessionId, id, channel.Reader);
    }

    public void Publish(Guid sessionId, AgentChatEvent chatEvent)
    {
        if (!_subscribers.TryGetValue(sessionId, out var subscribers))
            return;

        foreach (var channel in subscribers.Values)
            channel.Writer.TryWrite(chatEvent);
    }

    private void Unsubscribe(Guid sessionId, long id)
    {
        if (!_subscribers.TryGetValue(sessionId, out var subscribers))
            return;

        if (subscribers.TryRemove(id, out var channel))
            channel.Writer.TryComplete();
        if (subscribers.IsEmpty)
            _subscribers.TryRemove(sessionId, out _);
    }

    public sealed class AgentChatSubscription : IAsyncDisposable
    {
        private readonly AgentChatEventHub _hub;
        private readonly Guid _sessionId;
        private readonly long _id;

        internal AgentChatSubscription(
            AgentChatEventHub hub, Guid sessionId, long id, ChannelReader<AgentChatEvent> reader)
        {
            _hub = hub;
            _sessionId = sessionId;
            _id = id;
            Reader = reader;
        }

        public ChannelReader<AgentChatEvent> Reader { get; }

        public ValueTask DisposeAsync()
        {
            _hub.Unsubscribe(_sessionId, _id);
            return ValueTask.CompletedTask;
        }
    }
}
