using System;
using System.Buffers;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace Soenneker.ZipCodes.Runners.GeoNames.Utils;

internal sealed class GeoNamesRowReader(StreamReader reader) : IDisposable
{
    private char[] _buffer = ArrayPool<char>.Shared.Rent(8192);
    private int _start;
    private int _end;
    private bool _skipLf;

    // The returned slice is valid until the next read.
    internal async ValueTask<ReadOnlyMemory<char>?> Read(CancellationToken cancellationToken)
    {
        int scanned = 0;
        while (true)
        {
            if (_skipLf && _start < _end)
            {
                if (_buffer[_start] == '\n')
                    _start++;
                _skipLf = false;
            }

            int offset = _start + scanned;
            int newline = _buffer.AsSpan(offset, _end - offset).IndexOfAny('\r', '\n');
            if (newline >= 0)
            {
                int stop = offset + newline;
                ReadOnlyMemory<char> row = _buffer.AsMemory(_start, stop - _start);
                _skipLf = _buffer[stop] == '\r';
                _start = stop + 1;
                return row;
            }

            scanned = _end - _start;
            if (_start != 0)
            {
                _buffer.AsSpan(_start, scanned).CopyTo(_buffer);
                _start = 0;
                _end = scanned;
            }
            else if (_end == _buffer.Length)
            {
                char[] larger = ArrayPool<char>.Shared.Rent(checked(_end * 2));
                _buffer.CopyTo(larger, 0);
                ArrayPool<char>.Shared.Return(_buffer);
                _buffer = larger;
            }

            int count = await reader.ReadAsync(_buffer.AsMemory(_end), cancellationToken);
            if (count == 0)
            {
                _end = 0;
                if (scanned == 0)
                    return null;
                return _buffer.AsMemory(0, scanned);
            }
            _end += count;
        }
    }

    public void Dispose() => ArrayPool<char>.Shared.Return(_buffer);
}
