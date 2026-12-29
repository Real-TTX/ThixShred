using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using ThixShred.Core.Wiping;

namespace ThixShred.Core.Infrastructure.Disks;

/// <summary>
/// A real disk open for writing (\\.\PhysicalDriveN without the cache of Windows, /dev/rdiskN, /dev/sdX without the cache of Linux), with its volumes locked. The cache of the disk itself stays on, else every block would cost a turn of the
/// platter: <see cref="Flush"/> empties it at the end of a pass.
/// </summary>
internal sealed class DeviceWipeDisk(SafeFileHandle handle, long length, int sectorSize, IReadOnlyList<SafeFileHandle> volumes, Action<SafeFileHandle>? sanitize, Action<SafeFileHandle> finish) : IWipeDisk
{
    /// <summary>DKIOCSYNCHRONIZECACHE = _IO('d', 22): fsync alone leaves the data in the cache of the disk.</summary>
    private const ulong MacSynchronizeCache = 0x20006416;

    public long Length => length;

    public int SectorSize => sectorSize;

    public void Write(long offset, ReadOnlySpan<byte> data)
    {
        EnsureInside(offset, data.Length);
        if (OperatingSystem.IsLinux())
        {
            WriteAligned(offset, data);
            return;
        }

        RandomAccess.Write(handle, data, offset);
    }

    public void Read(long offset, Span<byte> buffer)
    {
        EnsureInside(offset, buffer.Length);
        if (OperatingSystem.IsLinux())
        {
            ReadAligned(offset, buffer);
            return;
        }

        for (var done = 0; done < buffer.Length;)
        {
            var read = RandomAccess.Read(handle, buffer[done..], offset + done);
            if (read <= 0)
            {
                throw new IOException($"The disk ends early at {offset + done}.");
            }

            done += read;
        }
    }

    public void Flush()
    {
        if (OperatingSystem.IsWindows())
        {
            // ERROR_INVALID_FUNCTION: a disk without a cache has nothing to empty
            if (!FlushFileBuffers(handle) && Marshal.GetLastWin32Error() is var error and not 1)
            {
                throw new IOException($"The cache of the disk could not be emptied (error {error}).", unchecked((int)0x80070000) | error);
            }
        }
        else
        {
            _ = fsync(handle);
            if (OperatingSystem.IsLinux())
            {
                return; // fsync empties the cache of the disk, too
            }

            _ = ioctl(handle, MacSynchronizeCache); // some docks do not know it: then fsync has to do
        }
    }

    public void EraseItself()
    {
        if (sanitize is null)
        {
            throw new NotSupportedException("The system passes the command on to NVMe disks only.");
        }

        sanitize(handle);
    }

    public void Finish() => finish(handle);

    public void Dispose()
    {
        foreach (var volume in volumes)
        {
            volume.Dispose();
        }

        handle.Dispose();
    }

    // Past its cache, Linux only takes memory that begins at a page.
    private unsafe void WriteAligned(long offset, ReadOnlySpan<byte> data)
    {
        var buffer = (byte*)NativeMemory.AlignedAlloc((nuint)Math.Max(data.Length, 1), 4096);
        try
        {
            data.CopyTo(new Span<byte>(buffer, data.Length));
            RandomAccess.Write(handle, new ReadOnlySpan<byte>(buffer, data.Length), offset);
        }
        finally
        {
            NativeMemory.AlignedFree(buffer);
        }
    }

    private unsafe void ReadAligned(long offset, Span<byte> data)
    {
        var buffer = (byte*)NativeMemory.AlignedAlloc((nuint)Math.Max(data.Length, 1), 4096);
        try
        {
            for (var done = 0; done < data.Length;)
            {
                var read = RandomAccess.Read(handle, new Span<byte>(buffer + done, data.Length - done), offset + done);
                done += read > 0 ? read : throw new IOException($"The disk ends early at {offset + done}.");
            }

            new ReadOnlySpan<byte>(buffer, data.Length).CopyTo(data);
        }
        finally
        {
            NativeMemory.AlignedFree(buffer);
        }
    }

    private void EnsureInside(long offset, int count)
    {
        if (offset < 0 || count < 0 || offset + count > length || offset % sectorSize != 0 || count % sectorSize != 0)
        {
            throw new ArgumentOutOfRangeException(nameof(offset), $"{offset}, {count}: not whole sectors of this disk.");
        }
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool FlushFileBuffers(SafeFileHandle handle);

    [DllImport("libc", SetLastError = true)]
    private static extern int fsync(SafeFileHandle handle);

    [DllImport("libc", SetLastError = true)]
    private static extern int ioctl(SafeFileHandle handle, ulong request);
}
