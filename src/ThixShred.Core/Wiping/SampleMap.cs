using System.Security.Cryptography;
using ThixShred.Core.Models;

namespace ThixShred.Core.Wiping;

/// <summary>
/// The places the verification reads. The sample follows NIST SP 800-88 Rev. 1, 4.7.3: the disk in a thousand sections, in each two random places that do not overlap and cover at least 5 % of it
/// each – a tenth of the disk – and the first and last sectors. A small disk is read as a whole: that takes no longer.
/// </summary>
internal static class SampleMap
{
    public const int Sections = 1000;

    private const int Alignment = 4096;

    /// <summary>Below this size a sample is the whole disk.</summary>
    private const long SmallDisk = 1L << 30;

    public static IReadOnlyList<ByteRange> Create(long length, Verification verification, ReadOnlySpan<byte> seed)
    {
        if (verification == Verification.None || length <= 0)
        {
            return [];
        }

        if (verification == Verification.Full || length < SmallDisk)
        {
            return [new ByteRange(0, length)];
        }

        var numbers = new Numbers(seed);
        var places = new RangeList();
        var section = length / Sections / Alignment * Alignment;
        var half = section / 2 / Alignment * Alignment;
        var sample = (section + 19) / 20;
        sample = (sample + Alignment - 1) / Alignment * Alignment;
        for (var index = 0; index < Sections; index++)
        {
            // one place in each half of the section: they cannot overlap
            places.Add(index * section + numbers.Below((half - sample) / Alignment + 1) * Alignment, sample);
            places.Add(index * section + half + numbers.Below((section - half - sample) / Alignment + 1) * Alignment, sample);
        }

        places.Add(0, Alignment);
        var last = (length - Alignment) / Alignment * Alignment;
        places.Add(last, length - last);
        return places.ToList();
    }

    /// <summary>Single blocks all over the disk, to compare before and after the disk erased itself.</summary>
    public static IReadOnlyList<long> Blocks(long length, int block, ReadOnlySpan<byte> seed)
    {
        var numbers = new Numbers(seed);
        var count = length / block;
        var places = new SortedSet<long> { 0 };
        for (var index = 0; index < Sections * 2 && places.Count < count; index++)
        {
            places.Add(numbers.Below(count) * block);
        }

        return [.. places];
    }

    /// <summary>Random numbers from the seed of the job: a verification that was interrupted goes on at the same places.</summary>
    private sealed class Numbers
    {
        private readonly RandomStream _stream;
        private readonly byte[] _buffer = new byte[4096];
        private long _place;
        private int _at = 4096;

        public Numbers(ReadOnlySpan<byte> seed) => _stream = new RandomStream(SHA256.HashData([.. seed, .. "places"u8]).AsSpan(0, 16));

        public long Below(long limit)
        {
            if (_at == _buffer.Length)
            {
                _stream.Fill(_buffer, _place);
                _place += _buffer.Length;
                _at = 0;
            }

            var value = BitConverter.ToUInt64(_buffer, _at);
            _at += sizeof(ulong);
            return limit <= 1 ? 0 : (long)(value % (ulong)limit);
        }
    }
}
