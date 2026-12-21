using System.Text.Json.Serialization;

namespace ThixShred.Core.Models;

/// <summary>How a disk is connected (Windows: STORAGE_BUS_TYPE, macOS: the BusProtocol of diskutil).</summary>
public enum DiskBus
{
    Unknown = 0,
    Usb = 1,
    SdCard = 2,
    Sata = 3,
    Nvme = 4,
    Thunderbolt = 5,
    FireWire = 6,
    Virtual = 7,
    Other = 8,
    Sas = 9,

    /// <summary>A volume of a RAID controller, not a single disk.</summary>
    Raid = 10,
}

/// <summary>A mounted volume of a disk: its drive letter or mount point, its name and file system.</summary>
public sealed record DiskVolume(string MountPoint, string Label, string FileSystem, long Size);

/// <summary>The address a controller gives a disk (SCSI_ADDRESS of Windows). USB docks and NVMe SSDs are a controller of their own each.</summary>
public sealed record DiskPort(int Controller, int Path, int Target, int Lun);

/// <summary>
/// A disk that is connected right now, as the system describes it (no rights needed). <see cref="Id"/> is the device of the system
/// (<c>\\.\PhysicalDrive3</c>, <c>/dev/disk4</c>). It changes from one day to the next, so whoever writes compares <see cref="Key"/>, too.
/// </summary>
public sealed record DiskDevice
{
    public string Id { get; init; } = "";

    /// <summary>The number of the system (PhysicalDrive3 → 3, disk4 → 4).</summary>
    public int Number { get; init; } = -1;

    /// <summary>Vendor and model ("WDC WD40EFRX-68N32N0").</summary>
    public string Model { get; init; } = "";

    /// <summary>The serial number as it is printed on the disk; empty when the system does not know it (some USB docks).</summary>
    public string Serial { get; init; } = "";

    public long Size { get; init; }

    public int SectorSize { get; init; } = 512;

    public DiskBus Bus { get; init; }

    public bool IsRemovable { get; init; }

    /// <summary>The disk has no moving parts; null when it does not tell.</summary>
    public bool? IsSolidState { get; init; }

    /// <summary>The disk refuses to be written: Windows protects it (<see cref="IsHeldBack"/>), or the disk itself does (the switch of an SD card).</summary>
    public bool IsReadOnly { get; init; }

    /// <summary>Windows keeps the disk offline or read-only. Nothing stands on the disk about that, and it can be taken away (<see cref="Business.WipeService.ReleaseAsync"/>).</summary>
    public bool IsHeldBack { get; init; }

    /// <summary>Where the disk hangs; null when the system does not tell (macOS).</summary>
    public DiskPort? Port { get; init; }

    /// <summary>
    /// The slot as the controller counts it: the port of a SATA controller, the place at a SAS or RAID controller. The case may be labelled differently. Null where the number says nothing (USB, NVMe).
    /// </summary>
    public string? Slot => Port is not { } port || Bus is not (DiskBus.Sata or DiskBus.Sas or DiskBus.Raid or DiskBus.Other) ? null
        : (Bus == DiskBus.Sata && port.Target == 0 ? $"{port.Path}" : port.Path == 0 ? $"{port.Target}" : $"{port.Path}.{port.Target}") + (port.Lun == 0 ? "" : $"/{port.Lun}");

    /// <summary>The running system needs it: Windows or macOS, its boot partition, a page file, the person's folder, this program or its data.</summary>
    public bool IsSystem { get; init; }

    public IReadOnlyList<DiskVolume> Volumes { get; init; } = [];

    /// <summary>"E:, F:" or "/Volumes/BOOT".</summary>
    public string MountPoints => string.Join(", ", Volumes.Where(volume => volume.MountPoint.Length > 0).Select(volume => volume.MountPoint));

    /// <summary>What tells this disk from another one, whatever its number is today.</summary>
    public string Key => $"{Model}|{Serial}|{Size}";

    /// <summary>The same disk as <paramref name="other"/>, as far as the system tells.</summary>
    public bool IsSameAs(DiskDevice other) => Key == other.Key;
}

/// <summary>What SMART says of a disk, as a verdict.</summary>
public enum DiskHealth
{
    /// <summary>The disk (or its USB dock) does not tell.</summary>
    Unknown = 0,
    Good = 1,

    /// <summary>First signs: a few sectors moved or waiting.</summary>
    Watch = 2,

    /// <summary>Many unreadable sectors, or the disk itself expects to fail.</summary>
    Bad = 3,
}

/// <summary>The SMART values that matter here; null: the disk does not tell the value.</summary>
public sealed record HealthReport
{
    /// <summary>The parts of the disk it keeps from the system; null: nobody asked.</summary>
    public HiddenArea? Hidden { get; init; }

    public DiskHealth Verdict { get; init; }

    public SmartSource Source { get; init; }

    /// <summary>Everything the disk tells, in its own order; the properties below are picked from it.</summary>
    public IReadOnlyList<SmartValue> Values { get; init; } = [];

    public long? PowerOnHours { get; init; }

    public int? Temperature { get; init; }

    /// <summary>Sectors the disk replaced by spare ones. What was in them can no longer be overwritten.</summary>
    public long? ReallocatedSectors { get; init; }

    /// <summary>Sectors that could not be read and wait for a decision.</summary>
    public long? PendingSectors { get; init; }

    public long? UncorrectableSectors { get; init; }

    /// <summary>The used part of an SSD's life in percent.</summary>
    public int? WearPercent { get; init; }

    /// <summary>The disk itself predicts its failure.</summary>
    public bool PredictsFailure { get; init; }

    /// <summary>A question had no answer in all its time: the disk or its dock hangs. Nothing more was asked, and nobody asks again by himself.</summary>
    public bool IsStuck { get; init; }

    /// <summary>The verdict from the values: what the disk predicts, then the counted sectors.</summary>
    public HealthReport Judge()
    {
        var waiting = (PendingSectors ?? 0) + (UncorrectableSectors ?? 0);
        var moved = ReallocatedSectors ?? 0;
        var isSilent = PendingSectors is null && UncorrectableSectors is null && ReallocatedSectors is null && WearPercent is null && PowerOnHours is null;
        var verdict = PredictsFailure || waiting >= 50 || moved >= 500 ? DiskHealth.Bad
            : waiting > 0 || moved > 0 || WearPercent >= 90 ? DiskHealth.Watch
            : isSilent ? DiskHealth.Unknown : DiskHealth.Good;
        return this with { Verdict = verdict };
    }
}

/// <summary>Whether a disk hides sectors. The numbers are stored.</summary>
public enum HiddenState
{
    /// <summary>The disk, its dock or the system did not answer.</summary>
    Unknown = 0,
    None = 1,
    Found = 2,

    /// <summary>This kind of disk has no such areas.</summary>
    NotApplicable = 3,
}

/// <summary>Sectors at the end of a SATA disk that the system does not see: a host protected area (HPA), or a size reduced by device configuration overlay (DCO). Overwriting does not reach them.</summary>
public sealed record HiddenArea(HiddenState State, long Bytes = 0)
{
    /// <summary>The disk or its dock hung while it was asked; <see cref="HealthReport.IsStuck"/> takes it over.</summary>
    [JsonIgnore]
    public bool IsStuck { get; init; }
}
