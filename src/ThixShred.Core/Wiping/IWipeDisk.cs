namespace ThixShred.Core.Wiping;

/// <summary>A disk that is open for writing. Every place and length is a whole number of sectors, every buffer comes from <see cref="AlignedBuffer"/>.</summary>
internal interface IWipeDisk : IDisposable
{
    long Length { get; }

    int SectorSize { get; }

    /// <summary>Throws an <see cref="IOException"/> when the disk does not take it.</summary>
    void Write(long offset, ReadOnlySpan<byte> data);

    void Read(long offset, Span<byte> buffer);

    /// <summary>Everything written so far is on the disk, not in its cache.</summary>
    void Flush();

    /// <summary>The disk erases itself; returns when it is done. <see cref="NotSupportedException"/>: it cannot, or the system does not let us ask.</summary>
    void EraseItself();

    /// <summary>The system looks at the disk anew.</summary>
    void Finish();
}

/// <summary>The disk is open, but it is not the one the job is for, or it must not be written.</summary>
internal sealed class WipeRefusedException(Models.WipeProblem problem, string message) : IOException(message)
{
    public Models.WipeProblem Problem { get; } = problem;
}

/// <summary>Memory as a raw device wants it: aligned to a page.</summary>
internal sealed unsafe class AlignedBuffer(int size) : IDisposable
{
    private byte* _memory = (byte*)System.Runtime.InteropServices.NativeMemory.AlignedAlloc((nuint)size, 4096);

    public Span<byte> Span => _memory is null ? throw new ObjectDisposedException(nameof(AlignedBuffer)) : new Span<byte>(_memory, size);

    public void Dispose()
    {
        if (_memory is not null)
        {
            System.Runtime.InteropServices.NativeMemory.AlignedFree(_memory);
            _memory = null;
        }
    }
}
