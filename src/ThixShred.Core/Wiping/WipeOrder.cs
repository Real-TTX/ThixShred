using ThixShred.Core.Models;

namespace ThixShred.Core.Wiping;

/// <summary>A job as the helper process gets it: the disk as the app knows it, the method, and how far it was before.</summary>
internal sealed record WipeOrder
{
    public Guid JobId { get; init; }

    public string DiskId { get; init; } = "";

    public string Model { get; init; } = "";

    public string Serial { get; init; } = "";

    public long Size { get; init; }

    public WipeMethodId Method { get; init; }

    public Verification Verification { get; init; }

    public string Seed { get; init; } = "";

    /// <summary>A hard disk rests from this temperature on (degrees Celsius) until it is five degrees cooler; null: never.</summary>
    public int? RestAt { get; init; }

    /// <summary>A disk with platters: it gets slower towards its end.</summary>
    public bool IsHard { get; init; }

    /// <summary>How far it was; a new job begins with nothing.</summary>
    public WipeStand Stand { get; init; } = new();
}

/// <summary>How far a job is: enough to go on from there.</summary>
internal sealed record WipeStand
{
    public WipePhase Phase { get; init; }

    public int Pass { get; init; }

    public long Offset { get; init; }

    public long Processed { get; init; }

    public double ActiveSeconds { get; init; }

    /// <summary>The time of the pass that is not done yet.</summary>
    public double PassSeconds { get; init; }

    public IReadOnlyList<PassRecord> Passes { get; init; } = [];

    public IReadOnlyList<ByteRange> Unwritten { get; init; } = [];

    public IReadOnlyList<ByteRange> Unverified { get; init; } = [];

    /// <summary>The part of <see cref="Unverified"/> that could not be read; null: an older version did not write down why.</summary>
    public IReadOnlyList<ByteRange>? Unreadable { get; init; }

    public long Compared { get; init; }

    public int Retries { get; init; }

    public int FlushErrors { get; init; }

    public bool IsBeginning => Phase != WipePhase.Verify && Pass == 0 && Offset == 0;
}

/// <summary>A running job right now.</summary>
internal sealed record WipeStatus(Guid JobId, WipeStand Stand, double Fraction, WipeLive Live, bool IsPaused, HealthReport? HealthBefore);

/// <summary>A job that is over – done, stopped or failed.</summary>
internal sealed record WipeEnd(Guid JobId, WipeStand Stand, double Fraction, WipeProblem Problem, string Detail, bool IsCancelled, HealthReport? HealthBefore, HealthReport? HealthAfter);
