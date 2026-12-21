using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Microsoft.Win32.SafeHandles;
using ThixShred.Core.Models;
using ThixShred.Core.Wiping;

namespace ThixShred.Core.Infrastructure.Disks;

/// <summary>
/// The disks of a Windows computer: every \\.\PhysicalDriveN with what the storage stack says of it (bus, model, serial number, size) and the volumes
/// Windows mounted from it. Listing only asks (no administrator rights); <see cref="OpenForWiping"/> needs them and is only called in the helper process.
/// </summary>
[SupportedOSPlatform("windows")]
internal static class WindowsDisks
{
    private const string DevicePrefix = @"\\.\PhysicalDrive";

    /// <summary>A volume with one of these belongs to the running system.</summary>
    private static readonly string[] SystemFiles = ["pagefile.sys", "hiberfil.sys", "swapfile.sys"];

    private static readonly ConcurrentDictionary<string, bool> ReadOnly = new();

    public static List<DiskDevice> List()
    {
        var volumesByDisk = VolumesByDisk(out var systemDisks);
        var drives = new List<DiskDevice>();
        var misses = 0;
        for (var number = 0; number < 256 && misses < 32; number++)
        {
            using var handle = WindowsNative.OpenForQuery(DevicePrefix + number);
            if (handle.IsInvalid)
            {
                misses++;
                continue;
            }

            misses = 0;
            if (Describe(handle, number, volumesByDisk.GetValueOrDefault(number) ?? [], systemDisks.Contains(number)) is { } drive)
            {
                drives.Add(drive);
            }
        }

        // nobody can tell what the system needs: then every disk that is built in stays untouchable
        return drives.Exists(drive => drive.IsSystem) ? drives : [.. drives.Select(drive => drive with { IsSystem = !drive.IsRemovable })];
    }

    private static DiskDevice? Describe(SafeFileHandle handle, int number, List<DiskVolume> volumes, bool isSystem)
    {
        // STORAGE_PROPERTY_QUERY { StorageDeviceProperty, PropertyStandardQuery }
        var descriptor = WindowsNative.Query(handle, WindowsNative.IoctlStorageQueryProperty, 1024, new byte[12]);
        var geometry = WindowsNative.Query(handle, WindowsNative.IoctlDiskGetDriveGeometryEx, 256);
        if (descriptor is null || descriptor.Length < 32 || geometry is null || geometry.Length < 32)
        {
            return null; // a card reader without a card, a drive that went away
        }

        var vendor = WindowsNative.AsciiAt(descriptor, BitConverter.ToInt32(descriptor, 12));
        var product = WindowsNative.AsciiAt(descriptor, BitConverter.ToInt32(descriptor, 16));
        var serial = SerialOf(WindowsNative.AsciiAt(descriptor, BitConverter.ToInt32(descriptor, 24)));
        var bus = BitConverter.ToInt32(descriptor, 28) switch
        {
            7 => DiskBus.Usb,
            0x0C or 0x0D => DiskBus.SdCard,
            0x0B or 3 or 2 => DiskBus.Sata,
            0x11 => DiskBus.Nvme,
            0x0A => DiskBus.Sas,
            8 => DiskBus.Raid,
            4 => DiskBus.FireWire,
            0x0E or 0x0F => DiskBus.Virtual,
            0 => DiskBus.Unknown,
            _ => DiskBus.Other,
        };

        var sectorSize = BitConverter.ToInt32(geometry, 20);
        var size = BitConverter.ToInt64(geometry, 24);
        if (size <= 0)
        {
            return null;
        }

        var model = string.Join(' ', new[] { vendor, product }.Where(part => part.Length > 0));
        var (isOffline, isProtected) = WindowsGuard.Read(handle);
        return new DiskDevice
        {
            Id = DevicePrefix + number,
            Number = number,
            Model = model,
            Serial = serial,
            Size = size,
            SectorSize = sectorSize is 512 or 4096 ? sectorSize : 512,
            Bus = bus,
            IsRemovable = descriptor[10] != 0,
            IsSolidState = bus == DiskBus.Nvme ? true : IsSolidState(handle),
            IsReadOnly = isProtected || IsReadOnly(handle, $"{number}|{model}|{serial}|{size}|{isOffline}"),
            IsHeldBack = isOffline || isProtected,
            Port = WindowsGuard.PortOf(handle),
            IsSystem = isSystem,
            Volumes = volumes,
        };
    }

    /// <summary>The mounted volumes per disk number, and the disks the running system needs.</summary>
    private static Dictionary<int, List<DiskVolume>> VolumesByDisk(out HashSet<int> systemDisks)
    {
        var result = new Dictionary<int, List<DiskVolume>>();
        systemDisks = [];
        var needed = NeededVolumes();
        foreach (var volume in WindowsNative.Volumes())
        {
            var disks = WindowsNative.DiskNumbersOf(volume);
            if (disks.Count == 0)
            {
                continue;
            }

            var mountPoints = WindowsNative.MountPointsOf(volume);
            var root = mountPoints.FirstOrDefault() ?? volume;
            var (label, fileSystem, size) = WindowsNative.InformationOf(root);
            var holdsSystem = needed.Contains(volume) || mountPoints.Any(point => SystemFiles.Any(file => File.Exists(Path.Combine(point, file))));
            foreach (var disk in disks)
            {
                if (holdsSystem)
                {
                    systemDisks.Add(disk);
                }

                if (!result.TryGetValue(disk, out var list))
                {
                    result[disk] = list = [];
                }

                list.Add(new DiskVolume(mountPoints.FirstOrDefault()?.TrimEnd('\\') ?? "", label, fileSystem, size));
            }
        }

        if (WindowsNative.DiskOfBootPartition() is { } boot)
        {
            systemDisks.Add(boot);
        }

        return result;
    }

    /// <summary>The volumes this computer, this person and this program cannot do without.</summary>
    private static HashSet<string> NeededVolumes() => new(
        new[] { Environment.SystemDirectory, Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), AppContext.BaseDirectory, AppPaths.DataDirectory }
            .Select(Path.GetPathRoot).Where(root => !string.IsNullOrEmpty(root)).Distinct(StringComparer.OrdinalIgnoreCase).Select(root => WindowsNative.VolumeOf(root!)).OfType<string>(),
        StringComparer.OrdinalIgnoreCase);

    /// <summary>Whether the disk has no moving parts (it says that seeking costs nothing); null: it does not tell.</summary>
    private static bool? IsSolidState(SafeFileHandle handle)
    {
        // STORAGE_PROPERTY_QUERY { StorageDeviceSeekPenaltyProperty = 7, PropertyStandardQuery } → DEVICE_SEEK_PENALTY_DESCRIPTOR { Version, Size, IncursSeekPenalty }
        var query = new byte[12];
        query[0] = 7;
        return WindowsNative.Query(handle, WindowsNative.IoctlStorageQueryProperty, 12, query) is { Length: >= 9 } answer ? answer[8] == 0 : null;
    }

    /// <summary>
    /// Whether the disk itself refuses to be written. Asked once for every disk: the question goes to the disk, and the list is made every few seconds. Never while Windows protects it: that answer would
    /// stay when the protection is long gone.
    /// </summary>
    private static bool IsReadOnly(SafeFileHandle handle, string key) => ReadOnly.GetOrAdd(key, _ =>
        !WindowsNative.Control(handle, WindowsNative.IoctlDiskIsWritable) && Marshal.GetLastWin32Error() == WindowsNative.ErrorWriteProtect);

    // ---- Only in the helper process -------------------------------------------------------------------------------------------------------

    /// <summary>
    /// Takes "offline" and "read-only" away from a disk, after its identity was asked through the very handle that changes them. Nothing is written to the disk by this; from then on Windows may.
    /// </summary>
    public static void Release(DiskDevice expected)
    {
        using var handle = WindowsNative.CreateFileW(expected.Id, WindowsNative.GenericRead | WindowsNative.GenericWrite, WindowsNative.FileShareRead | WindowsNative.FileShareWrite, IntPtr.Zero,
            WindowsNative.OpenExisting, 0, IntPtr.Zero);
        if (handle.IsInvalid)
        {
            throw new WipeRefusedException(WipeProblem.DiskGone, $"The disk cannot be opened (error {Marshal.GetLastWin32Error()}).");
        }

        if (Describe(handle, expected.Number, [], isSystem: false) is not { } found || !found.IsSameAs(expected))
        {
            throw new WipeRefusedException(WipeProblem.OtherDisk, "Another disk was plugged in meanwhile.");
        }

        if (!WindowsGuard.Set(handle, isHeldBack: false))
        {
            throw new WipeRefusedException(WipeProblem.WriteProtected, $"Windows keeps its protection (error {Marshal.GetLastWin32Error()}).");
        }
    }

    /// <summary>
    /// Opens the disk and takes it from Windows. Its identity is asked once more through the very handle that writes: whatever the numbers of the system do from then on, this handle stays with this disk.
    /// Then its volumes are locked and dismounted and its partitions taken away, so no file system writes into it and Windows lets every sector be written.
    /// </summary>
    public static DeviceWipeDisk OpenForWiping(DiskDevice expected)
    {
        var handle = WindowsNative.CreateFileW(expected.Id, WindowsNative.GenericRead | WindowsNative.GenericWrite, WindowsNative.FileShareRead | WindowsNative.FileShareWrite, IntPtr.Zero,
            WindowsNative.OpenExisting, WindowsNative.FileFlagNoBuffering, IntPtr.Zero);
        if (handle.IsInvalid)
        {
            var error = Marshal.GetLastWin32Error();
            throw new WipeRefusedException(error is 5 or WindowsNative.ErrorWriteProtect ? WipeProblem.WriteProtected : WipeProblem.DiskGone, $"The disk cannot be opened for writing (error {error}).");
        }

        var volumes = new List<SafeFileHandle>();
        try
        {
            if (Describe(handle, expected.Number, [], isSystem: false) is not { } found || !found.IsSameAs(expected))
            {
                throw new WipeRefusedException(WipeProblem.OtherDisk, "Another disk was plugged in meanwhile.");
            }

            volumes.AddRange(WindowsNative.Volumes().Where(volume => WindowsNative.DiskNumbersOf(volume).Contains(expected.Number)).Select(TakeVolume).OfType<SafeFileHandle>());

            // without its partitions Windows has no reason to mount anything again; a disk that has none refuses this, which is fine
            WindowsNative.Control(handle, WindowsNative.IoctlDiskDeleteDriveLayout);

            // the length of the disk itself: the geometry rounds down to whole cylinders on old drivers
            var length = WindowsNative.Query(handle, WindowsNative.IoctlDiskGetLengthInfo, 8) is { Length: 8 } answer ? BitConverter.ToInt64(answer, 0) : found.Size;
            return new DeviceWipeDisk(handle, length / found.SectorSize * found.SectorSize, found.SectorSize, volumes, found.Bus == DiskBus.Nvme ? Sanitize : null,
                finished => WindowsNative.Control(finished, WindowsNative.IoctlDiskUpdateProperties));
        }
        catch
        {
            volumes.ForEach(volume => volume.Dispose());
            handle.Dispose();
            throw;
        }
    }

    /// <summary>Locks and dismounts a volume; it stays so as long as the handle is open. One that a program holds open is dismounted all the same: its handles become worthless.</summary>
    private static SafeFileHandle? TakeVolume(string volume)
    {
        var handle = WindowsNative.CreateFileW(volume.TrimEnd('\\'), WindowsNative.GenericRead | WindowsNative.GenericWrite, WindowsNative.FileShareRead | WindowsNative.FileShareWrite, IntPtr.Zero,
            WindowsNative.OpenExisting, 0, IntPtr.Zero);
        if (handle.IsInvalid)
        {
            return null;
        }

        for (var attempt = 0; attempt < 12 && !WindowsNative.Control(handle, WindowsNative.FsctlLockVolume); attempt++)
        {
            Thread.Sleep(250);
        }

        WindowsNative.Control(handle, WindowsNative.FsctlDismountVolume);
        return handle;
    }

    /// <summary>
    /// NVMe Sanitize through the storage stack (Windows 11 and Server 2022, build 20348): a new key for everything the disk encrypts anyway, else erasing every block. Windows waits until the disk is
    /// done.
    /// </summary>
    private static void Sanitize(SafeFileHandle handle)
    {
        const int size = 16;
        const int twoHours = 7200;
        if (Environment.OSVersion.Version.Build < WindowsNative.FirstBuildWithSanitize)
        {
            throw new NotSupportedException("Windows passes the command on from Windows 11 and Windows Server 2022 on.");
        }

        var error = 0;
        foreach (var method in new[] { WindowsNative.SanitizeCryptoErase, WindowsNative.SanitizeBlockErase })
        {
            // STORAGE_REINITIALIZE_MEDIA { Version, Size, TimeoutInSeconds, SanitizeMethod : 4 | DisallowUnrestrictedSanitizeExit : 1 }
            var input = new byte[size];
            BitConverter.TryWriteBytes(input.AsSpan(0), size);
            BitConverter.TryWriteBytes(input.AsSpan(4), size);
            BitConverter.TryWriteBytes(input.AsSpan(8), twoHours);
            BitConverter.TryWriteBytes(input.AsSpan(12), method);
            if (WindowsNative.DeviceIoControl(handle, WindowsNative.IoctlStorageReinitializeMedia, input, size, null, 0, out _, IntPtr.Zero))
            {
                return;
            }

            error = Marshal.GetLastWin32Error();
        }

        // ERROR_INVALID_FUNCTION, ERROR_NOT_SUPPORTED, ERROR_INVALID_PARAMETER: the disk or its driver does not know the command
        throw error is 1 or 50 or 87 ? new NotSupportedException($"The disk does not know the command (error {error}).") : new IOException($"The disk did not erase itself (error {error}).");
    }

    /// <summary>
    /// The serial number as it is printed on the disk. Old ATA drivers hand it over as hexadecimal text with swapped pairs ("2020202057202d44…"), some end it
    /// with a dot.
    /// </summary>
    internal static string SerialOf(string raw)
    {
        var text = raw.Trim().TrimEnd('.');
        if (text.Length != 40 || !text.All(char.IsAsciiHexDigit))
        {
            return text;
        }

        var bytes = Convert.FromHexString(text);
        for (var index = 0; index + 1 < bytes.Length; index += 2)
        {
            (bytes[index], bytes[index + 1]) = (bytes[index + 1], bytes[index]);
        }

        return bytes.All(value => value is >= 0x20 and < 0x7F) ? System.Text.Encoding.ASCII.GetString(bytes).Trim() : text;
    }
}
