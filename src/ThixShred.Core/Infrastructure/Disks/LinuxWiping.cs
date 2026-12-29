using Microsoft.Win32.SafeHandles;
using ThixShred.Core.Models;
using ThixShred.Core.Wiping;

namespace ThixShred.Core.Infrastructure.Disks;

/// <summary>The disks of Linux (<see cref="LinuxDisks"/>) as ThixShred knows disks: listed, opened to be erased, asked for their SMART values.</summary>
internal static class LinuxWiping
{
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(10);

    public static List<DiskDevice> List() =>
        [.. LinuxDisks.List(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), AppContext.BaseDirectory, AppPaths.DataDirectory).Select(disk => new DiskDevice
        {
            Id = disk.Id,
            Number = disk.Number,
            Model = disk.Model,
            Serial = disk.Serial,
            Size = disk.Size,
            SectorSize = disk.SectorSize,
            Bus = disk.Bus switch
            {
                "usb" => DiskBus.Usb,
                "sd" => DiskBus.SdCard,
                "sata" => DiskBus.Sata,
                "nvme" => DiskBus.Nvme,
                "sas" => DiskBus.Sas,
                "virtual" => DiskBus.Virtual,
                "" => DiskBus.Unknown,
                _ => DiskBus.Other,
            },
            IsRemovable = disk.IsRemovable,
            IsSolidState = !disk.IsRotational,
            IsReadOnly = disk.IsReadOnly,
            IsSystem = disk.IsNeeded,
            Port = disk.AtaPort is { } place ? new DiskPort(place.Controller, place.Port, 0, 0) : null,
            Volumes = [.. disk.Volumes.Select(volume => new DiskVolume(string.Join(", ", volume.MountPoints), volume.Label, volume.FileSystem, volume.Size))],
        })];

    /// <summary>
    /// For the helper process that erases the disk: its volumes are unmounted, then it is opened so that nothing else may use it. Linux refuses that as long as anything of it is mounted or part of a
    /// RAID. Then the list is asked once more whether it is still the same disk.
    /// </summary>
    public static DeviceWipeDisk OpenForWiping(DiskDevice expected)
    {
        EnsureSame(expected);
        SafeFileHandle handle;
        try
        {
            LinuxDisks.TakeApart(expected.Id);
            handle = LinuxDisks.Open(expected.Id, write: true, isExclusive: true);
        }
        catch (IOException exception)
        {
            throw new WipeRefusedException(WipeProblem.WriteProtected, exception.Message);
        }

        try
        {
            var found = EnsureSame(expected);
            return new DeviceWipeDisk(handle, found.Size / found.SectorSize * found.SectorSize, found.SectorSize, [], null, finished => LinuxDisks.Reread(finished));
        }
        catch
        {
            handle.Dispose();
            throw;
        }
    }

    public static HealthReport ReadHealth(string id, bool mayAskDirectly)
    {
        if (!mayAskDirectly)
        {
            return new HealthReport(); // Linux tells nothing to a program without rights
        }

        try
        {
            using var handle = LinuxDisks.Open(id, write: false, isExclusive: false);
            return SmartReader.Read(new Port(handle), mayAskDirectly: true);
        }
        catch (IOException)
        {
            return new HealthReport();
        }
    }

    public static HiddenArea ReadHidden(string id)
    {
        try
        {
            using var handle = LinuxDisks.Open(id, write: false, isExclusive: false);
            return HiddenAreaReader.Read(new Port(handle));
        }
        catch (IOException)
        {
            return new HiddenArea(HiddenState.Unknown);
        }
    }

    private static DiskDevice EnsureSame(DiskDevice expected)
    {
        var found = List().FirstOrDefault(disk => disk.Id == expected.Id);
        return found is null || !found.IsSameAs(expected) ? throw new WipeRefusedException(WipeProblem.OtherDisk, "Another disk was plugged in meanwhile.")
            : found.IsSystem ? throw new WipeRefusedException(WipeProblem.Refused, $"{expected.Id} is never erased.") : found;
    }

    /// <summary>Every question goes as a SCSI command: Linux itself translates it for a SATA disk (SAT).</summary>
    private sealed class Port(SafeFileHandle handle) : ISmartPort
    {
        public bool IsStuck { get; private set; }

        public byte[]? ReadNvmeLog() => LinuxDisks.ReadNvmeLog(handle);

        public (bool PredictsFailure, byte[] Table)? ReadPrediction() => null;

        public byte[]? ReadAta(byte feature) => null; // packed into a SCSI command it is the same question

        public AtaAnswer? AskAta(AtaQuestion question) => null;

        public byte[]? ReadSense(byte[] command)
        {
            Send(command, 0, out var sense);
            return sense.Length > 0 ? sense : null;
        }

        public byte[]? ReadScsi(byte[] command, int length) => Send(command, length, out _) is { Length: > 0 } answer ? answer : null;

        private byte[]? Send(byte[] command, int length, out byte[] sense)
        {
            var answer = LinuxDisks.Send(handle, command, length, Patience, out sense, out var isStuck);
            IsStuck |= isStuck;
            return answer;
        }
    }
}
