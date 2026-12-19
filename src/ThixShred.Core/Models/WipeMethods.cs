using System.Security.Cryptography;

namespace ThixShred.Core.Models;

/// <summary>How a disk is erased. The numbers are stored: never change or reuse one.</summary>
public enum WipeMethodId
{
    /// <summary>One pass of zeros: what NIST SP 800-88 calls Clear.</summary>
    Zeros = 0,

    /// <summary>One pass of random data.</summary>
    Random = 1,

    /// <summary>HMG Infosec Standard 5, Enhanced: zeros, ones, random.</summary>
    Is5Enhanced = 2,

    /// <summary>DoD 5220.22-M: a character, its complement, random.</summary>
    Dod = 3,

    /// <summary>DoD 5220.22-M ECE: the three passes, one character, the three passes.</summary>
    DodEce = 4,

    /// <summary>VSITR of the German BSI (1999): zeros and ones three times, then 0xAA.</summary>
    Vsitr = 5,

    /// <summary>Bruce Schneier: ones, zeros, five times random.</summary>
    Schneier = 6,

    /// <summary>Peter Gutmann: 35 passes for the disks of the 1990s.</summary>
    Gutmann = 7,

    /// <summary>The disk erases itself (NVMe Sanitize, crypto erase): what NIST SP 800-88 calls Purge.</summary>
    Firmware = 8,
}

/// <summary>What is read back after the last pass.</summary>
public enum Verification
{
    None = 0,

    /// <summary>NIST SP 800-88: two random places in each of a thousand sections, a tenth of the disk, and its first and last sectors.</summary>
    Sample = 1,

    /// <summary>Every sector.</summary>
    Full = 2,
}

/// <summary>One pass over the disk: a pattern that repeats itself, or random data (<see cref="Pattern"/> is empty).</summary>
public sealed record WipePass(byte[] Pattern)
{
    public static readonly WipePass Random = new([]);

    public bool IsRandom => Pattern.Length == 0;

    /// <summary>"00", "92 49 24", "Random".</summary>
    public string Name => IsRandom ? "Random" : string.Join(' ', Pattern.Select(value => value.ToString("X2")));

    public static WipePass Of(params byte[] pattern) => new(pattern);
}

/// <summary>The passes of every method, in the order they are written.</summary>
public static class WipeMethods
{
    private static readonly WipePass Zeros = WipePass.Of(0x00);
    private static readonly WipePass Ones = WipePass.Of(0xFF);

    /// <summary>All methods that overwrite, from quick to slow; <see cref="WipeMethodId.Firmware"/> is none of them.</summary>
    public static IReadOnlyList<WipeMethodId> Overwriting { get; } =
    [
        WipeMethodId.Zeros, WipeMethodId.Random, WipeMethodId.Is5Enhanced, WipeMethodId.Dod, WipeMethodId.DodEce, WipeMethodId.Vsitr, WipeMethodId.Schneier, WipeMethodId.Gutmann,
    ];

    /// <summary>The passes; the seed of the job decides in which order Gutmann's 27 patterns come, as the paper wants it.</summary>
    public static IReadOnlyList<WipePass> Passes(WipeMethodId method, byte[]? seed = null) => method switch
    {
        WipeMethodId.Zeros => [Zeros],
        WipeMethodId.Random => [WipePass.Random],
        WipeMethodId.Is5Enhanced or WipeMethodId.Dod => [Zeros, Ones, WipePass.Random],
        WipeMethodId.DodEce => [Zeros, Ones, WipePass.Random, WipePass.Of(0x96), Zeros, Ones, WipePass.Random],
        WipeMethodId.Vsitr => [Zeros, Ones, Zeros, Ones, Zeros, Ones, WipePass.Of(0xAA)],
        WipeMethodId.Schneier => [Ones, Zeros, .. Enumerable.Repeat(WipePass.Random, 5)],
        WipeMethodId.Gutmann => Gutmann(seed),
        _ => [],
    };

    public static int PassCount(WipeMethodId method) => Passes(method).Count;

    private static List<WipePass> Gutmann(byte[]? seed)
    {
        var fixedPasses = new List<WipePass> { WipePass.Of(0x55), WipePass.Of(0xAA), WipePass.Of(0x92, 0x49, 0x24), WipePass.Of(0x49, 0x24, 0x92), WipePass.Of(0x24, 0x92, 0x49) };
        fixedPasses.AddRange(Enumerable.Range(0, 16).Select(value => WipePass.Of((byte)(value * 0x11))));
        fixedPasses.AddRange([WipePass.Of(0x92, 0x49, 0x24), WipePass.Of(0x49, 0x24, 0x92), WipePass.Of(0x24, 0x92, 0x49), WipePass.Of(0x6D, 0xB6, 0xDB), WipePass.Of(0xB6, 0xDB, 0x6D), WipePass.Of(0xDB, 0x6D, 0xB6)]);
        if (seed is { Length: > 0 })
        {
            // the same seed gives the same order: a job that goes on tomorrow needs it
            fixedPasses = [.. fixedPasses.Select((pass, index) => (pass, Key: BitConverter.ToUInt64(SHA256.HashData([.. seed, .. "order"u8, (byte)index])))).OrderBy(entry => entry.Key).Select(entry => entry.pass)];
        }

        return [.. Enumerable.Repeat(WipePass.Random, 4), .. fixedPasses, .. Enumerable.Repeat(WipePass.Random, 4)];
    }
}
