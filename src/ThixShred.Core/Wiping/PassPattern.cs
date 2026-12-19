using ThixShred.Core.Models;

namespace ThixShred.Core.Wiping;

/// <summary>The bytes of one pass at any place of the disk: a pattern that repeats itself from the beginning of the disk, or random data.</summary>
internal sealed class PassPattern : IDisposable
{
    private readonly byte[] _pattern;
    private readonly RandomStream? _random;

    /// <summary>The place the buffer was last filled for, so a pattern of one byte is written into it only once.</summary>
    private int _filled;

    public PassPattern(WipePass pass, ReadOnlySpan<byte> seed, int number)
    {
        _pattern = pass.Pattern;
        _random = pass.IsRandom ? RandomStream.For(seed, number) : null;
    }

    /// <summary>Always the same bytes, wherever on the disk.</summary>
    public bool IsConstant => _pattern.Length == 1;

    /// <summary>Fills a buffer that only this pattern uses.</summary>
    public void FillOwn(Span<byte> buffer, long offset)
    {
        if (IsConstant && _filled >= buffer.Length)
        {
            return;
        }

        Fill(buffer, offset);
        _filled = buffer.Length;
    }

    public void Fill(Span<byte> buffer, long offset)
    {
        if (_random is not null)
        {
            _random.Fill(buffer, offset);
        }
        else if (IsConstant)
        {
            buffer.Fill(_pattern[0]);
        }
        else
        {
            // the first piece by hand, then what is there is copied behind itself; its length stays a multiple of the pattern
            var length = Math.Min(buffer.Length, _pattern.Length * 64);
            for (var index = 0; index < length; index++)
            {
                buffer[index] = _pattern[(int)((offset + index) % _pattern.Length)];
            }

            for (; length < buffer.Length; length *= 2)
            {
                buffer[..Math.Min(length, buffer.Length - length)].CopyTo(buffer[length..]);
            }
        }
    }

    public void Dispose() => _random?.Dispose();
}
