namespace ThixShred.Core.Wiping;

/// <summary>A disk in memory, for the self test and the tests: what is written can be looked at afterwards, and it can have a place that refuses to be written.</summary>
internal sealed class MemoryDisk : IWipeDisk
{
    public MemoryDisk(long size, long defectAt = -1)
    {
        Data = new byte[size];
        new Random(7).NextBytes(Data); // what must not be found afterwards
        DefectAt = defectAt;
    }

    public byte[] Data { get; }

    /// <summary>The sector with this byte cannot be written; -1: none.</summary>
    public long DefectAt { get; set; }

    /// <summary>Called before every write and read with "write" or "read", the place and the length; may wait, or throw what a disk would.</summary>
    public Action<string, long, int>? Before { get; set; }

    /// <summary>What happens when the disk is asked to erase itself; null: it does not know how.</summary>
    public Action? OnEraseItself { get; set; }

    public int Flushes { get; private set; }

    public bool IsFinished { get; private set; }

    public bool IsDisposed { get; private set; }

    public long Length => Data.Length;

    public int SectorSize => 512;

    public void Write(long offset, ReadOnlySpan<byte> data)
    {
        Check(offset, data.Length);
        Before?.Invoke("write", offset, data.Length);
        if (DefectAt >= 0 && offset <= DefectAt && offset + data.Length > DefectAt)
        {
            throw new IOException("The sector cannot be written.");
        }

        data.CopyTo(Data.AsSpan((int)offset));
    }

    public void Read(long offset, Span<byte> buffer)
    {
        Check(offset, buffer.Length);
        Before?.Invoke("read", offset, buffer.Length);
        Data.AsSpan((int)offset, buffer.Length).CopyTo(buffer);
    }

    public void Flush() => Flushes++;

    public void EraseItself() => (OnEraseItself ?? throw new NotSupportedException("This disk cannot erase itself.")).Invoke();

    public void Finish() => IsFinished = true;

    public void Dispose() => IsDisposed = true;

    private void Check(long offset, int length)
    {
        if (offset % SectorSize != 0 || length % SectorSize != 0 || offset < 0 || offset + length > Length)
        {
            throw new ArgumentOutOfRangeException(nameof(offset), $"{offset}, {length}: not whole sectors of this disk.");
        }
    }
}
