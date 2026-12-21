using System.Threading.Channels;
using ConnectionMonitor.Contracts;

namespace ConnectionMonitor.Service.Ipc;

/// <summary>
/// Distribuisce l'ultimo stato a tutti i client collegati. Ogni client ha una coda limitata: se è lento,
/// perde gli snapshot più vecchi invece di rallentare il ciclo di monitoraggio.
/// </summary>
public sealed class StatusHub
{
    private readonly Lock _lock = new();
    private readonly List<Channel<StatusSnapshot>> _subscribers = [];
    private StatusSnapshot? _latest;

    public StatusSnapshot? Latest
    {
        get
        {
            lock (_lock)
            {
                return _latest;
            }
        }
    }

    /// <summary>App collegate in questo momento.</summary>
    public int SubscriberCount
    {
        get
        {
            lock (_lock)
            {
                return _subscribers.Count;
            }
        }
    }

    public void Publish(StatusSnapshot snapshot)
    {
        lock (_lock)
        {
            _latest = snapshot;
            foreach (var channel in _subscribers)
            {
                channel.Writer.TryWrite(snapshot);
            }
        }
    }

    /// <summary>Si iscrive agli aggiornamenti; riceve subito l'ultimo stato noto, se esiste.</summary>
    public Subscription Subscribe()
    {
        var channel = Channel.CreateBounded<StatusSnapshot>(new BoundedChannelOptions(16)
        {
            FullMode = BoundedChannelFullMode.DropOldest,
            SingleReader = true,
        });

        lock (_lock)
        {
            _subscribers.Add(channel);
            if (_latest is not null)
            {
                channel.Writer.TryWrite(_latest);
            }
        }

        return new Subscription(this, channel);
    }

    private void Unsubscribe(Channel<StatusSnapshot> channel)
    {
        lock (_lock)
        {
            _subscribers.Remove(channel);
        }

        channel.Writer.TryComplete();
    }

    public sealed class Subscription(StatusHub hub, Channel<StatusSnapshot> channel) : IDisposable
    {
        public ChannelReader<StatusSnapshot> Reader => channel.Reader;

        public void Dispose() => hub.Unsubscribe(channel);
    }
}
