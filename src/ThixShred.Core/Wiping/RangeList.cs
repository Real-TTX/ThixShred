using ThixShred.Core.Models;

namespace ThixShred.Core.Wiping;

/// <summary>Parts of a disk, sorted, joined where they touch.</summary>
internal sealed class RangeList
{
    private readonly List<ByteRange> _ranges;

    public RangeList(IEnumerable<ByteRange>? ranges = null)
    {
        _ranges = [];
        foreach (var range in ranges ?? [])
        {
            Add(range.Start, range.Length);
        }
    }

    public long Bytes { get; private set; }

    public int Count => _ranges.Count;

    public IReadOnlyList<ByteRange> ToList() => [.. _ranges];

    public void Add(long start, long length)
    {
        if (length <= 0)
        {
            return;
        }

        var end = start + length;
        var first = _ranges.FindIndex(range => range.End >= start);
        if (first < 0)
        {
            _ranges.Add(new ByteRange(start, length));
            Bytes += length;
            return;
        }

        var last = first;
        while (last < _ranges.Count && _ranges[last].Start <= end)
        {
            start = Math.Min(start, _ranges[last].Start);
            end = Math.Max(end, _ranges[last].End);
            Bytes -= _ranges[last].Length;
            last++;
        }

        _ranges.RemoveRange(first, last - first);
        _ranges.Insert(first, new ByteRange(start, end - start));
        Bytes += end - start;
    }

    /// <summary>Whether any of it lies in this part.</summary>
    public bool Touches(long start, long length) => _ranges.Exists(range => range.Start < start + length && range.End > start);
}
