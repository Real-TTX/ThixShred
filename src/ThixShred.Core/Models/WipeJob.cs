using System.Text.Json.Serialization;

namespace ThixShred.Core.Models;

/// <summary>Where a job stands. The numbers are stored.</summary>
public enum WipeState
{
    Waiting = 0,
    Running = 1,

    /// <summary>The person paused it.</summary>
    Paused = 2,

    /// <summary>ThixShred ended, the disk was unplugged, or the helper process is gone. It goes on only when the person says so.</summary>
    Interrupted = 3,

    /// <summary>Everything was written and the verification found nothing.</summary>
    Erased = 4,

    /// <summary>It ran to the end, but parts of the disk could not be written or read back: the disk is not erased.</summary>
    Incomplete = 5,
    Failed = 6,
    Cancelled = 7,
}

public enum WipePhase
{
    Write = 0,
    Verify = 1,

    /// <summary>The disk erases itself.</summary>
    Firmware = 2,
}

/// <summary>Why a job stopped or failed.</summary>
public enum WipeProblem
{
    None = 0,

    /// <summary>The disk was unplugged, or the system lost it.</summary>
    DiskGone = 1,

    /// <summary>Another disk is there now.</summary>
    OtherDisk = 2,

    /// <summary>The system or the disk does not allow writing.</summary>
    WriteProtected = 3,

    /// <summary>So many places cannot be written that going on makes no sense.</summary>
    TooManyDefects = 4,

    /// <summary>The disk does not know the command to erase itself, or the system does not pass it on.</summary>
    NotSupported = 5,

    /// <summary>The old contents are still there after the disk said it erased itself.</summary>
    NotErased = 6,

    /// <summary>ThixShred or its helper process ended.</summary>
    Ended = 7,

    /// <summary>The disk holds the running system, or is protected.</summary>
    Refused = 8,
    Other = 9,
}

/// <summary>A part of the disk in bytes.</summary>
public sealed record ByteRange(long Start, long Length)
{
    [JsonIgnore]
    public long End => Start + Length;

    /// <summary>How much of it lies in those (sorted and joined, so none of them counts twice).</summary>
    public long SharedWith(IReadOnlyList<ByteRange> others) => others.Sum(other => Math.Max(0, Math.Min(other.End, End) - Math.Max(other.Start, Start)));
}

/// <summary>A pass (or the verification) that is done.</summary>
/// <param name="Seconds">The time it worked, without pauses.</param>
public sealed record PassRecord(WipePhase Phase, int Number, string Pattern, long Bytes, double Seconds)
{
    [JsonIgnore]
    public double Speed => Seconds > 0 ? Bytes / Seconds : 0;
}

/// <summary>A disk to erase: what it is, how, and how far it is. Finished jobs are the log.</summary>
public sealed record WipeJob
{
    /// <summary>The points of <see cref="Curve"/>.</summary>
    public const int CurvePoints = 120;

    public Guid Id { get; init; }

    // ---- The disk ----

    public string DiskId { get; init; } = "";

    public string Model { get; init; } = "";

    public string Serial { get; init; } = "";

    public long Size { get; init; }

    public int SectorSize { get; init; } = 512;

    public DiskBus Bus { get; init; }

    public bool? IsSolidState { get; init; }

    /// <summary>What was on it when the job was made ("E: Fotos").</summary>
    public string Contents { get; init; } = "";

    public HealthReport? HealthBefore { get; init; }

    public HealthReport? HealthAfter { get; init; }

    // ---- The plan ----

    public WipeMethodId Method { get; init; }

    public Verification Verification { get; init; } = Verification.Sample;

    /// <summary>From it comes the random data of every pass and the places of the sample (32 bytes, hexadecimal). It is worthless for anybody.</summary>
    public string Seed { get; init; } = "";

    // ---- Where it stands ----

    public WipeState State { get; init; }

    /// <summary>The pass that is written, counted from 0, and how far it is.</summary>
    public int Pass { get; init; }

    public WipePhase Phase { get; init; }

    public long Offset { get; init; }

    /// <summary>The whole job, 0 to 1.</summary>
    public double Fraction { get; init; }

    /// <summary>The time it worked, without pauses.</summary>
    public double ActiveSeconds { get; init; }

    /// <summary>The time of the pass that is not done yet.</summary>
    public double PassSeconds { get; init; }

    /// <summary>Bytes written and read so far.</summary>
    public long Processed { get; init; }

    public IReadOnlyList<PassRecord> Passes { get; init; } = [];

    /// <summary>The speed over the progress of the job (bytes per second; 0: not there yet).</summary>
    public IReadOnlyList<float> Curve { get; init; } = [];

    /// <summary>The temperature over the progress of the job (degrees Celsius; 0: not known there).</summary>
    public IReadOnlyList<float> Heat { get; init; } = [];

    /// <summary>Parts that could not be written in at least one pass.</summary>
    public IReadOnlyList<ByteRange> Unwritten { get; init; } = [];

    /// <summary>Parts that could not be read back, or held something else than what was written.</summary>
    public IReadOnlyList<ByteRange> Unverified { get; init; } = [];

    /// <summary>
    /// The part of <see cref="Unverified"/> that the disk could not read: its sectors are bad. The rest was read and held something else. Null: not known, the disk was erased before 21.12.2026.
    /// </summary>
    public IReadOnlyList<ByteRange>? Unreadable { get; init; }

    /// <summary>Bytes the verification compared.</summary>
    public long Compared { get; init; }

    /// <summary>How often a block failed and was tried again in smaller pieces.</summary>
    public int Retries { get; init; }

    /// <summary>How often the cache of the disk could not be emptied.</summary>
    public int FlushErrors { get; init; }

    public WipeProblem Problem { get; init; }

    /// <summary>What the system said, for the log.</summary>
    public string Detail { get; init; } = "";

    public DateTimeOffset Created { get; init; }

    public DateTimeOffset? Started { get; init; }

    public DateTimeOffset? Finished { get; init; }

    // ---- The certificate ----

    public string Operator { get; init; } = "";

    /// <summary>The organization that erases.</summary>
    public Party Performer { get; init; } = Party.Nobody;

    /// <summary>Whose disk it is.</summary>
    public Party Customer { get; init; } = Party.Nobody;

    /// <summary>The computer it was erased at; empty: the person does not want it on the certificate.</summary>
    public IReadOnlyList<HostFact> Host { get; init; } = [];

    /// <summary>The order, the inventory number, whatever the person wrote.</summary>
    public string Note { get; init; } = "";

    public string Computer { get; init; } = "";

    public string Version { get; init; } = "";

    /// <summary>The disk was invented (the demo): its papers say so.</summary>
    public bool IsSimulated { get; init; }

    /// <summary>The PDF on this computer; empty: none was saved by itself.</summary>
    public string CertificatePath { get; init; } = "";

    /// <summary>The PDF in MatCloud (the number of the file in the Drive); null: not there.</summary>
    public long? CloudFileId { get; init; }

    /// <summary>The person took it off the queue; it stays in the log.</summary>
    public bool IsCleared { get; init; }

    [JsonIgnore]
    public bool IsFinished => State is WipeState.Erased or WipeState.Incomplete or WipeState.Failed or WipeState.Cancelled;

    /// <summary>It ran to an end that is worth a paper: erased, or not erased although it should be.</summary>
    [JsonIgnore]
    public bool HasCertificate => Started is not null && State is (WipeState.Erased or WipeState.Incomplete or WipeState.Failed);

    [JsonIgnore]
    public bool IsActive => State is WipeState.Running or WipeState.Paused;

    [JsonIgnore]
    public int PassCount => WipeMethods.PassCount(Method);

    [JsonIgnore]
    public double AverageSpeed => ActiveSeconds > 0.01 ? Processed / ActiveSeconds : 0;

    /// <summary>Bytes the disk hides from the system (HPA, DCO): they were not erased.</summary>
    [JsonIgnore]
    public long HiddenBytes => HealthBefore?.Hidden is { State: HiddenState.Found, Bytes: var bytes } ? bytes : 0;

    [JsonIgnore]
    public long UnwrittenBytes => Unwritten.Sum(range => range.Length);

    [JsonIgnore]
    public long UnverifiedBytes => Unverified.Sum(range => range.Length);

    /// <summary>Null: not known (<see cref="Unreadable"/>).</summary>
    [JsonIgnore]
    public long? UnreadableBytes => Unreadable?.Sum(range => range.Length);

    /// <summary>Sectors the disk itself could not read any more, as it said last.</summary>
    [JsonIgnore]
    public long PendingSectors => (HealthAfter ?? HealthBefore)?.PendingSectors ?? 0;

    /// <summary>What went wrong comes from bad sectors, not from somebody who wrote to the disk meanwhile. A job that does not know why is judged by what the disk told afterwards.</summary>
    [JsonIgnore]
    public bool HasBadSectors => Unwritten.Count > 0 || UnreadableBytes > 0 || (Unverified.Count > 0 && Unreadable is null && PendingSectors > 0);

    /// <summary>The number on the certificate ("TS-20261219-1A2B3C4D"): the day and the beginning of the job's own number, so it never changes.</summary>
    [JsonIgnore]
    public string CertificateNumber => $"TS-{(Finished ?? Created).ToLocalTime().ToString("yyyyMMdd", System.Globalization.CultureInfo.InvariantCulture)}-{Id.ToString("N")[..8].ToUpperInvariant()}";

    /// <summary>The disk as the system named it when the job was made.</summary>
    public bool IsFor(DiskDevice device) => device.Model == Model && device.Serial == Serial && device.Size == Size;
}

/// <summary>The numbers of a running job that change all the time; they are not stored.</summary>
public sealed record WipeLive
{
    /// <summary>Bytes per second over the last seconds.</summary>
    public double Speed { get; init; }

    /// <summary>What is left at the speed of the job; null while it cannot be told.</summary>
    public double? RemainingSeconds { get; init; }

    public int? Temperature { get; init; }

    /// <summary>It waits until the disk has cooled down.</summary>
    public bool IsTooHot { get; init; }

    /// <summary>Seconds since the disk last finished something.</summary>
    public double SilentSeconds { get; init; }
}

/// <summary>What the person chose for the disks.</summary>
public sealed record WipePlan(WipeMethodId Method, Verification Verification, string Note = "", Party? Customer = null);
