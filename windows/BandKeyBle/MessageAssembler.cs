using System.Text;

namespace BandKeyBle;

public sealed class MessageAssembler
{
    private const int DefaultMaxClients = 32;
    private const int MaxFramesPerWrite = 16;

    private readonly Dictionary<string, BufferState> _buffers =
        new(StringComparer.Ordinal);
    private readonly object _gate = new();
    private readonly int _maxBytes;
    private readonly int _maxClients;
    private readonly TimeSpan _maxIdle;

    public MessageAssembler(
        int maxBytes = BleConstants.MaxMessageBytes,
        int maxClients = DefaultMaxClients,
        TimeSpan? maxIdle = null)
    {
        if (maxBytes <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(maxBytes));
        }
        if (maxClients <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(maxClients));
        }

        _maxBytes = maxBytes;
        _maxClients = maxClients;
        _maxIdle = maxIdle ?? TimeSpan.FromMinutes(5);
    }

    public IReadOnlyList<string> Append(string key, ReadOnlySpan<byte> chunk)
    {
        if (string.IsNullOrWhiteSpace(key))
        {
            return Array.Empty<string>();
        }

        lock (_gate)
        {
            var now = DateTimeOffset.UtcNow;
            PruneExpired(now);

            if (!_buffers.TryGetValue(key, out var state))
            {
                if (_buffers.Count >= _maxClients)
                {
                    PruneOldest();
                }
                if (_buffers.Count >= _maxClients)
                {
                    return Array.Empty<string>();
                }

                state = new BufferState();
                _buffers[key] = state;
            }

            state.LastSeenUtc = now;
            var buffer = state.Bytes;
            foreach (var value in chunk)
            {
                buffer.Add(value);
            }

            var messages = new List<string>();
            var start = 0;
            for (var i = 0; i < buffer.Count; i++)
            {
                if (buffer[i] != BleConstants.FrameTerminator)
                {
                    continue;
                }

                if (i > start)
                {
                    if (messages.Count >= MaxFramesPerWrite)
                    {
                        buffer.Clear();
                        return Array.Empty<string>();
                    }
                    messages.Add(Encoding.UTF8.GetString(buffer.GetRange(start, i - start).ToArray()));
                }

                start = i + 1;
            }

            if (start > 0)
            {
                buffer.RemoveRange(0, start);
            }

            if (buffer.Count > _maxBytes)
            {
                buffer.Clear();
            }

            return messages;
        }
    }

    public void Reset(string key)
    {
        lock (_gate)
        {
            _buffers.Remove(key);
        }
    }

    private void PruneExpired(DateTimeOffset now)
    {
        if (_buffers.Count == 0)
        {
            return;
        }

        var cutoff = now - _maxIdle;
        var expired = _buffers
            .Where(pair => pair.Value.LastSeenUtc < cutoff)
            .Select(pair => pair.Key)
            .ToArray();
        foreach (var key in expired)
        {
            _buffers.Remove(key);
        }
    }

    private void PruneOldest()
    {
        var oldest = _buffers.MinBy(pair => pair.Value.LastSeenUtc);
        if (oldest.Key is not null)
        {
            _buffers.Remove(oldest.Key);
        }
    }

    private sealed class BufferState
    {
        public List<byte> Bytes { get; } = new();
        public DateTimeOffset LastSeenUtc { get; set; } = DateTimeOffset.UtcNow;
    }
}
