using System.Text;

namespace BandKeyService;

public static class NetworkGuard
{
    public const int MaxProtocolChars = 16 * 1024;
    public const int MaxProtocolBytes = 16 * 1024;
    public const int MaxLanConnections = 16;
    public const int MaxWebSocketConnections = 16;
    public const int MaxTrayConnections = 8;

    public static readonly TimeSpan ClientIdleTimeout = TimeSpan.FromMinutes(5);

    public static async Task<string?> ReadLineWithIdleTimeoutAsync(
        BoundedLineReader reader,
        CancellationToken cancellationToken)
    {
        try
        {
            return await reader.ReadLineAsync(cancellationToken)
                .AsTask()
                .WaitAsync(ClientIdleTimeout, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            return null;
        }
    }
}

public sealed class BoundedLineReader
{
    private readonly TextReader _reader;
    private readonly int _maxChars;
    private readonly char[] _singleCharacter = new char[1];
    private readonly StringBuilder _buffer = new();
    private bool _hasPendingCharacter;
    private char _pendingCharacter;

    public BoundedLineReader(TextReader reader, int maxChars)
    {
        _reader = reader;
        _maxChars = maxChars;
    }

    public async ValueTask<string?> ReadLineAsync(CancellationToken cancellationToken)
    {
        _buffer.Clear();
        while (true)
        {
            var character = await ReadCharacterAsync(cancellationToken).ConfigureAwait(false);
            if (character is null)
            {
                return _buffer.Length == 0 ? null : _buffer.ToString();
            }

            if (character == '\n')
            {
                return _buffer.ToString();
            }

            if (character == '\r')
            {
                var next = await ReadCharacterAsync(cancellationToken).ConfigureAwait(false);
                if (next is not null && next != '\n')
                {
                    _pendingCharacter = next.Value;
                    _hasPendingCharacter = true;
                }

                return _buffer.ToString();
            }

            _buffer.Append(character.Value);
            if (_buffer.Length > _maxChars)
            {
                throw new InvalidDataException($"单条消息超过 {_maxChars} 字符限制");
            }
        }
    }

    private async ValueTask<char?> ReadCharacterAsync(CancellationToken cancellationToken)
    {
        if (_hasPendingCharacter)
        {
            _hasPendingCharacter = false;
            return _pendingCharacter;
        }

        var read = await _reader.ReadAsync(_singleCharacter.AsMemory(), cancellationToken)
            .ConfigureAwait(false);
        return read == 0 ? null : _singleCharacter[0];
    }
}
