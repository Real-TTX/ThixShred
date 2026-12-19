using System.Security.Cryptography;
using System.Text;

namespace ThixShred.Core.Wiping;

/// <summary>
/// One writer per disk, over all processes: when ThixShred is ended and started again at once, the old helper process may still be busy with its last block while the new one wants to go on. The claim is a
/// named mutex – no file, because the helper has administrator rights and must not open a path that others can foresee – and goes with the process that holds it, however that ends. It belongs to the thread
/// that took it: take and dispose it on the thread of the disk.
/// </summary>
internal sealed class DiskClaim : IDisposable
{
    private readonly Mutex _mutex;

    private DiskClaim(Mutex mutex) => _mutex = mutex;

    /// <summary>Tests that run side by side have disks of the same name.</summary>
    internal static string Scope { get; set; } = "";

    /// <summary>Waits until the disk is free; null when it is not in time, or when somebody else holds its name.</summary>
    public static DiskClaim? Take(string diskId, TimeSpan patience, CancellationToken cancellationToken)
    {
        var name = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"{Scope}|{diskId.ToUpperInvariant()}")))[..24];
        Mutex? mutex = null;
        try
        {
            mutex = new Mutex(initiallyOwned: false, $@"Global\ThixShred-{name}");
            for (var deadline = DateTime.UtcNow + patience; ; cancellationToken.ThrowIfCancellationRequested())
            {
                if (IsTaken(mutex))
                {
                    return new DiskClaim(Interlocked.Exchange(ref mutex, null)!);
                }

                if (DateTime.UtcNow > deadline)
                {
                    return null;
                }
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or WaitHandleCannotBeOpenedException)
        {
            return null;
        }
        finally
        {
            mutex?.Dispose();
        }
    }

    private static bool IsTaken(Mutex mutex)
    {
        try
        {
            return mutex.WaitOne(100);
        }
        catch (AbandonedMutexException)
        {
            return true; // its process ended without saying goodbye: the disk is free, and ours now
        }
    }

    public void Dispose()
    {
        _mutex.ReleaseMutex();
        _mutex.Dispose();
    }
}
