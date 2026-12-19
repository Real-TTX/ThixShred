using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using System.Security.Cryptography;
using ArmAes = System.Runtime.Intrinsics.Arm.Aes;
using X86Aes = System.Runtime.Intrinsics.X86.Aes;

namespace ThixShred.Core.Wiping;

/// <summary>
/// Random data for a whole disk that can be made again at any place: AES-128 in counter mode, the counter is the number of the 16-byte block on the disk. The verification makes the same bytes once
/// more and compares. Forty disks at once need several gigabytes a second, so the instructions of the processor are used directly where it has them; <see cref="FillPortable"/> gives the same bytes.
/// </summary>
internal sealed class RandomStream : IDisposable
{
    private const int Block = 16;
    private const int Rounds = 10;

    private static readonly byte[] SBox = MakeSBox();

    private readonly Vector128<byte>[] _keys;
    private readonly Aes _aes;

    /// <param name="key">16 bytes.</param>
    public RandomStream(ReadOnlySpan<byte> key)
    {
        _keys = Expand(key);
        _aes = Aes.Create();
        _aes.Key = key.ToArray();
    }

    /// <summary>The stream of one pass: every pass of a job has its own key.</summary>
    public static RandomStream For(ReadOnlySpan<byte> seed, int pass)
    {
        Span<byte> input = stackalloc byte[seed.Length + sizeof(int)];
        seed.CopyTo(input);
        BitConverter.TryWriteBytes(input[seed.Length..], pass);
        return new RandomStream(SHA256.HashData(input).AsSpan(0, Block));
    }

    /// <summary>Fills the buffer with the bytes that belong at this place of the disk (both whole blocks of 16 bytes).</summary>
    public void Fill(Span<byte> buffer, long offset)
    {
        if (offset % Block != 0 || buffer.Length % Block != 0)
        {
            throw new ArgumentException("Only whole blocks of 16 bytes.", nameof(buffer));
        }

        if (X86Aes.IsSupported)
        {
            FillX86(buffer, (ulong)(offset / Block), _keys);
        }
        else if (ArmAes.IsSupported)
        {
            FillArm(buffer, (ulong)(offset / Block), _keys);
        }
        else
        {
            FillPortable(buffer, offset);
        }
    }

    /// <summary>The same with the library of .NET.</summary>
    internal void FillPortable(Span<byte> buffer, long offset)
    {
        var counters = new byte[buffer.Length];
        var numbers = MemoryMarshal.Cast<byte, ulong>(counters.AsSpan());
        for (var index = 0; index < numbers.Length; index += 2)
        {
            numbers[index] = (ulong)(offset / Block) + (ulong)index / 2;
        }

        _aes.EncryptEcb(counters, buffer, PaddingMode.None);
    }

    public void Dispose() => _aes.Dispose();

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private static void FillX86(Span<byte> buffer, ulong counter, Vector128<byte>[] keys)
    {
        var target = MemoryMarshal.Cast<byte, Vector128<byte>>(buffer);
        ref var first = ref MemoryMarshal.GetReference(target);
        var k0 = keys[0];
        var last = keys[Rounds];
        var index = 0;
        for (; index + 8 <= target.Length; index += 8, counter += 8)
        {
            // eight at once: the processor works on them side by side
            var a = Counter(counter) ^ k0;
            var b = Counter(counter + 1) ^ k0;
            var c = Counter(counter + 2) ^ k0;
            var d = Counter(counter + 3) ^ k0;
            var e = Counter(counter + 4) ^ k0;
            var f = Counter(counter + 5) ^ k0;
            var g = Counter(counter + 6) ^ k0;
            var h = Counter(counter + 7) ^ k0;
            for (var round = 1; round < Rounds; round++)
            {
                var key = keys[round];
                a = X86Aes.Encrypt(a, key);
                b = X86Aes.Encrypt(b, key);
                c = X86Aes.Encrypt(c, key);
                d = X86Aes.Encrypt(d, key);
                e = X86Aes.Encrypt(e, key);
                f = X86Aes.Encrypt(f, key);
                g = X86Aes.Encrypt(g, key);
                h = X86Aes.Encrypt(h, key);
            }

            Unsafe.Add(ref first, index) = X86Aes.EncryptLast(a, last);
            Unsafe.Add(ref first, index + 1) = X86Aes.EncryptLast(b, last);
            Unsafe.Add(ref first, index + 2) = X86Aes.EncryptLast(c, last);
            Unsafe.Add(ref first, index + 3) = X86Aes.EncryptLast(d, last);
            Unsafe.Add(ref first, index + 4) = X86Aes.EncryptLast(e, last);
            Unsafe.Add(ref first, index + 5) = X86Aes.EncryptLast(f, last);
            Unsafe.Add(ref first, index + 6) = X86Aes.EncryptLast(g, last);
            Unsafe.Add(ref first, index + 7) = X86Aes.EncryptLast(h, last);
        }

        for (; index < target.Length; index++, counter++)
        {
            var state = Counter(counter) ^ k0;
            for (var round = 1; round < Rounds; round++)
            {
                state = X86Aes.Encrypt(state, keys[round]);
            }

            target[index] = X86Aes.EncryptLast(state, last);
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private static void FillArm(Span<byte> buffer, ulong counter, Vector128<byte>[] keys)
    {
        // ARM adds the key before the round, not after it
        var target = MemoryMarshal.Cast<byte, Vector128<byte>>(buffer);
        ref var first = ref MemoryMarshal.GetReference(target);
        var beforeLast = keys[Rounds - 1];
        var last = keys[Rounds];
        var index = 0;
        for (; index + 4 <= target.Length; index += 4, counter += 4)
        {
            var a = Counter(counter);
            var b = Counter(counter + 1);
            var c = Counter(counter + 2);
            var d = Counter(counter + 3);
            for (var round = 0; round < Rounds - 1; round++)
            {
                var key = keys[round];
                a = ArmAes.MixColumns(ArmAes.Encrypt(a, key));
                b = ArmAes.MixColumns(ArmAes.Encrypt(b, key));
                c = ArmAes.MixColumns(ArmAes.Encrypt(c, key));
                d = ArmAes.MixColumns(ArmAes.Encrypt(d, key));
            }

            Unsafe.Add(ref first, index) = ArmAes.Encrypt(a, beforeLast) ^ last;
            Unsafe.Add(ref first, index + 1) = ArmAes.Encrypt(b, beforeLast) ^ last;
            Unsafe.Add(ref first, index + 2) = ArmAes.Encrypt(c, beforeLast) ^ last;
            Unsafe.Add(ref first, index + 3) = ArmAes.Encrypt(d, beforeLast) ^ last;
        }

        for (; index < target.Length; index++, counter++)
        {
            var state = Counter(counter);
            for (var round = 0; round < Rounds - 1; round++)
            {
                state = ArmAes.MixColumns(ArmAes.Encrypt(state, keys[round]));
            }

            target[index] = ArmAes.Encrypt(state, beforeLast) ^ last;
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector128<byte> Counter(ulong value) => Vector128.CreateScalar(value).AsByte();

    // ---- The keys of the rounds (FIPS 197, 5.2) ------------------------------------------------------------------------------------------

    private static Vector128<byte>[] Expand(ReadOnlySpan<byte> key)
    {
        if (key.Length != Block)
        {
            throw new ArgumentException("The key has 16 bytes.", nameof(key));
        }

        Span<byte> words = stackalloc byte[Block * (Rounds + 1)];
        key.CopyTo(words);
        Span<byte> word = stackalloc byte[4];
        byte constant = 1;
        for (var at = Block; at < words.Length; at += 4)
        {
            words.Slice(at - 4, 4).CopyTo(word);
            if (at % Block == 0)
            {
                (word[0], word[1], word[2], word[3]) = ((byte)(SBox[word[1]] ^ constant), SBox[word[2]], SBox[word[3]], SBox[word[0]]);
                constant = Double(constant);
            }

            for (var index = 0; index < 4; index++)
            {
                words[at + index] = (byte)(words[at - Block + index] ^ word[index]);
            }
        }

        var keys = new Vector128<byte>[Rounds + 1];
        for (var round = 0; round < keys.Length; round++)
        {
            keys[round] = Vector128.Create<byte>(words.Slice(round * Block, Block));
        }

        return keys;
    }

    private static byte[] MakeSBox()
    {
        var box = new byte[256];
        byte p = 1, q = 1;
        do
        {
            p = (byte)(p ^ Double(p)); // times 3
            q ^= (byte)(q << 1); // divided by 3
            q ^= (byte)(q << 2);
            q ^= (byte)(q << 4);
            q ^= (byte)((q & 0x80) != 0 ? 0x09 : 0);
            box[p] = (byte)(q ^ byte.RotateLeft(q, 1) ^ byte.RotateLeft(q, 2) ^ byte.RotateLeft(q, 3) ^ byte.RotateLeft(q, 4) ^ 0x63);
        }
        while (p != 1);

        box[0] = 0x63;
        return box;
    }

    private static byte Double(byte value) => (byte)((value << 1) ^ ((value & 0x80) != 0 ? 0x1B : 0));
}
