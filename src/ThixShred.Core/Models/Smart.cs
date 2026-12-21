using System.Text.Json.Serialization;

namespace ThixShred.Core.Models;

/// <summary>Where the values of a disk come from.</summary>
public enum SmartSource
{
    /// <summary>The disk (or its dock) does not tell.</summary>
    None = 0,

    /// <summary>The attribute table of a SATA disk.</summary>
    Ata = 1,

    /// <summary>The health log of an NVMe disk.</summary>
    Nvme = 2,

    /// <summary>The log pages of a SAS disk.</summary>
    Scsi = 3,

    /// <summary>Only the verdict of the system (macOS).</summary>
    System = 4,
}

/// <summary>
/// The numbers of the values that are no attributes of a SATA disk (those keep their own, 1 to 255). They are stored: never change or reuse one.
/// </summary>
public static class SmartId
{
    // ---- SATA: the attributes the app looks at itself ----
    public const int Reallocated = 5;
    public const int ReportedErrors = 187;
    public const int Timeouts = 188;
    public const int CableErrors = 199;
    public const int PowerOnHours = 9;
    public const int AirflowTemperature = 190;
    public const int Temperature = 194;
    public const int Pending = 197;
    public const int Uncorrectable = 198;

    // ---- NVMe ----
    public const int NvmeWarning = 1000;
    public const int NvmeTemperature = 1001;
    public const int NvmeSpare = 1002;
    public const int NvmeSpareLimit = 1003;
    public const int NvmeUsed = 1004;
    public const int NvmeRead = 1005;
    public const int NvmeWritten = 1006;
    public const int NvmeReadCommands = 1007;
    public const int NvmeWriteCommands = 1008;
    public const int NvmeBusyMinutes = 1009;
    public const int NvmePowerCycles = 1010;
    public const int NvmePowerOnHours = 1011;
    public const int NvmeUnsafeShutdowns = 1012;
    public const int NvmeMediaErrors = 1013;
    public const int NvmeErrorEntries = 1014;

    // ---- SAS ----
    public const int ScsiTemperature = 2000;
    public const int ScsiTemperatureLimit = 2001;
    public const int ScsiPowerOnHours = 2002;
    public const int ScsiGrownDefects = 2003;
    public const int ScsiReadCorrected = 2004;
    public const int ScsiReadUncorrected = 2005;
    public const int ScsiWriteCorrected = 2006;
    public const int ScsiWriteUncorrected = 2007;
    public const int ScsiVerifyUncorrected = 2008;
    public const int ScsiStartStops = 2009;
    public const int ScsiRead = 2010;
    public const int ScsiWritten = 2011;
}

/// <summary>One value as the disk tells it.</summary>
/// <param name="Id">The number of the attribute, or one of <see cref="SmartId"/>.</param>
/// <param name="Raw">The number itself; what it counts is the maker's business.</param>
/// <param name="Current">The maker's mark for it now (mostly 100 or 200 down to 1); null: there is none.</param>
/// <param name="Worst">The lowest mark it ever had.</param>
/// <param name="Threshold">The limit of the maker; 0: the value is only for information, null: not known. A SATA disk tells its limits only when it is asked directly.</param>
/// <param name="IsPrefailure">At its limit a SATA disk is about to fail; otherwise it is only old, or too warm.</param>
public sealed record SmartValue(int Id, long Raw, int? Current = null, int? Worst = null, int? Threshold = null, bool IsPrefailure = false)
{
    /// <summary>There is a mark and a limit to compare it with. 0, 254 and 255 are no marks of a SATA disk; the spare of an NVMe disk is a percentage.</summary>
    [JsonIgnore]
    public bool IsRated => Threshold is > 0 && (Id == SmartId.NvmeSpare ? Current is not null : Current is >= 1 and <= 253);

    /// <summary>The mark has come down to the limit of the maker.</summary>
    [JsonIgnore]
    public bool HasReachedLimit => IsRated && (Id == SmartId.NvmeSpare ? Current < Threshold : Current <= Threshold);

    /// <summary>The limit it has reached announces the end of the disk.</summary>
    [JsonIgnore]
    public bool HasFailed => HasReachedLimit && (IsPrefailure || Id == SmartId.NvmeSpare);

    /// <summary>How much this value worries: what has reached its limit, what counts defects and is not zero. Unknown: it says nothing about the health.</summary>
    [JsonIgnore]
    public DiskHealth Verdict => HasFailed ? DiskHealth.Bad : HasReachedLimit && Count != DiskHealth.Bad ? DiskHealth.Watch : Count;

    private DiskHealth Count => Id switch
    {
        SmartId.Pending or SmartId.Uncorrectable or SmartId.ScsiReadUncorrected or SmartId.ScsiWriteUncorrected or SmartId.ScsiVerifyUncorrected or SmartId.NvmeMediaErrors => Judge(Raw, 50),
        SmartId.Reallocated or SmartId.ScsiGrownDefects => Judge(Raw & 0xFFFFFFFF, 500),
        // the same as in ThixRescue: a warm SSD only warns, and a worn one is old, not broken (reading goes on beyond 100 %)
        SmartId.NvmeWarning => (Raw & 0b0001_1101) != 0 ? DiskHealth.Bad : Raw != 0 ? DiskHealth.Watch : DiskHealth.Good,
        SmartId.NvmeUsed => Raw >= 90 ? DiskHealth.Watch : DiskHealth.Good,
        _ => DiskHealth.Unknown,
    };

    private static DiskHealth Judge(long count, long bad) => count >= bad ? DiskHealth.Bad : count > 0 ? DiskHealth.Watch : DiskHealth.Good;
}
