using System.Buffers.Binary;
using ThixShred.Core.Models;

namespace ThixShred.Core.Infrastructure.Disks;

/// <param name="HasData">It answers with a sector, not only with its registers.</param>
internal readonly record struct AtaQuestion(byte Command, byte Feature, bool Is48Bit, bool HasData);

/// <param name="Data">512 bytes, or empty.</param>
/// <param name="Address">The address in the registers.</param>
internal sealed record AtaAnswer(byte[] Data, long Address);

/// <summary>
/// Whether a SATA disk hides sectors at its end. It tells three numbers: how many sectors it shows (IDENTIFY DEVICE), how many it would show without a host protected area (READ NATIVE MAX ADDRESS, on
/// newer disks GET NATIVE MAX ADDRESS), and how many it has without a device configuration overlay (DEVICE CONFIGURATION IDENTIFY). All questions only read; nothing is changed. Straight to the disk first,
/// then through a USB dock (SAT), if a disk is behind it. What is not answered stays unknown – "no hidden areas" is only said when the disk said it –, and a disk that hangs is asked nothing more.
/// </summary>
internal static class HiddenAreaReader
{
    internal static readonly AtaQuestion Identify = new(0xEC, 0, Is48Bit: false, HasData: true);
    internal static readonly AtaQuestion NativeMaximum = new(0xF8, 0, Is48Bit: false, HasData: false);
    internal static readonly AtaQuestion NativeMaximum48 = new(0x27, 0, Is48Bit: true, HasData: false);
    internal static readonly AtaQuestion AccessibleMaximum = new(0x78, 0, Is48Bit: true, HasData: false);
    internal static readonly AtaQuestion Overlay = new(0xB1, 0xC2, Is48Bit: false, HasData: true);

    private const int Sector = 512;

    public static HiddenArea Read(ISmartPort port)
    {
        if (port.ReadNvmeLog() is { Length: >= Sector } log && log.AsSpan().IndexOfAnyExcept((byte)0) >= 0)
        {
            return new HiddenArea(HiddenState.NotApplicable);
        }

        // SAS disks know neither of the two; they answer to INQUIRY with a page ATA disks do not have: without proof it stays unknown
        var area = Ask(question => port.IsStuck ? null : port.AskAta(question)) ?? (SmartReader.IsDisk(port) ? Ask(question => ThroughDock(port, question)) : null) ?? new HiddenArea(HiddenState.Unknown);

        // a disk that hung did not say that it has no such areas; what was found before stays
        return port.IsStuck ? (area.State == HiddenState.Found ? area : new HiddenArea(HiddenState.Unknown)) with { IsStuck = true } : area;

        static HiddenArea? Ask(Func<AtaQuestion, AtaAnswer?> ask) => ask(Identify) is { Data.Length: Sector } identity && IsIdentity(identity.Data) ? Judge(identity.Data, ask) : null;
    }

    private static HiddenArea Judge(ReadOnlySpan<byte> identity, Func<AtaQuestion, AtaAnswer?> ask)
    {
        // a word that bit 15 and 14 do not call valid (01) says nothing
        var commands = IsValid(Word(identity, 83));
        var has48 = commands && (Word(identity, 83) & (1 << 10)) != 0;
        var hasProtectedArea = commands && (Word(identity, 82) & (1 << 10)) != 0;
        var hasOverlay = commands && (Word(identity, 83) & (1 << 11)) != 0;
        var version = Word(identity, 80);
        var isNew = version is not (0 or 0xFFFF) && version >> 10 != 0; // ACS-3: the address got a command of its own

        long visible = has48 ? BinaryPrimitives.ReadInt64LittleEndian(identity[200..]) & 0xFFFF_FFFF_FFFF : BinaryPrimitives.ReadUInt32LittleEndian(identity[120..]);
        if ((Word(identity, 69) & (1 << 3)) != 0 && BinaryPrimitives.ReadInt64LittleEndian(identity[460..]) is > 0 and var extended)
        {
            visible = extended;
        }

        if (visible <= 0)
        {
            return new HiddenArea(HiddenState.Unknown);
        }

        var (real, isSure) = (visible, true);
        if (hasProtectedArea)
        {
            Add(ask(has48 ? NativeMaximum48 : NativeMaximum)?.Address);
        }
        else if (isNew && ask(AccessibleMaximum) is { Address: > 0 } accessible)
        {
            Add(accessible.Address);
            hasProtectedArea = true;
        }

        if (hasOverlay)
        {
            // frozen by the BIOS, it does not answer: then nobody knows
            Add(ask(Overlay) is { Data: { Length: Sector } overlay } && SmartReader.IsIntact(overlay) ? BinaryPrimitives.ReadInt64LittleEndian(overlay.AsSpan(6)) & 0xFFFF_FFFF_FFFF : null);
        }

        if (real > visible)
        {
            return new HiddenArea(HiddenState.Found, (real - visible) * SectorSize(identity));
        }

        return new HiddenArea(!isSure ? HiddenState.Unknown : hasProtectedArea || hasOverlay ? HiddenState.None : HiddenState.NotApplicable);

        // the highest address; the disk has one sector more
        void Add(long? address)
        {
            // an address below what the disk shows is nonsense of a dock
            if (address is not { } highest || highest + 1 < visible)
            {
                isSure = false;
                return;
            }

            real = Math.Max(real, highest + 1);
        }
    }

    /// <summary>The same question packed into a SCSI command (ATA PASS-THROUGH 16): data comes as data, registers come in the sense data because CK_COND asks for them.</summary>
    private static AtaAnswer? ThroughDock(ISmartPort port, AtaQuestion question)
    {
        if (question.HasData)
        {
            return SmartReader.AskScsi(port, Pack(question), Sector) is { Length: Sector } data ? new AtaAnswer(data, 0) : null;
        }

        return !port.IsStuck && port.ReadSense(Pack(question)) is { } sense ? FromSense(sense, question.Is48Bit) : null;
    }

    internal static byte[] Pack(AtaQuestion question)
    {
        var protocol = question.HasData ? 4 : 3; // PIO data in, or no data
        return
        [
            0x85, (byte)(protocol << 1 | (question.Is48Bit ? 1 : 0)), (byte)(question.HasData ? 0x0E : 0x20), 0, question.Feature, 0, (byte)(question.HasData ? 1 : 0), 0, 0, 0, 0, 0, 0,
            (byte)(question.HasData ? 0 : 0x40), question.Command, 0,
        ];
    }

    /// <summary>The registers in the descriptor "ATA status return" (09h) of the sense data.</summary>
    internal static AtaAnswer? FromSense(ReadOnlySpan<byte> sense, bool is48Bit)
    {
        if (sense.Length < 8 || (sense[0] & 0x7F) is not (0x72 or 0x73))
        {
            return null;
        }

        for (var at = 8; at + 14 <= Math.Min(sense.Length, 8 + sense[7]);)
        {
            var part = sense[at..];
            if (part[0] != 0x09)
            {
                at += 2 + part[1];
                continue;
            }

            const byte failed = 0x01 | 0x20; // error, device fault
            if ((part[13] & failed) != 0)
            {
                return null;
            }

            long address = part[7] | part[9] << 8 | part[11] << 16;
            address |= is48Bit ? (long)part[6] << 24 | (long)part[8] << 32 | (long)part[10] << 40 : (long)(part[12] & 0x0F) << 24;
            return new AtaAnswer([], address);
        }

        return null;
    }

    private static bool IsIdentity(ReadOnlySpan<byte> data) => (data[1] & 0x80) == 0 && data.IndexOfAnyExcept((byte)0) >= 0 // an ATA disk
                                                               && (data[510] != 0xA5 || SmartReader.IsIntact(data)); // and its checksum, if it has one

    private static bool IsValid(int word) => word >> 14 == 1;

    private static int Word(ReadOnlySpan<byte> data, int number) => BinaryPrimitives.ReadUInt16LittleEndian(data[(number * 2)..]);

    private static long SectorSize(ReadOnlySpan<byte> identity)
    {
        var sizes = Word(identity, 106);
        return IsValid(sizes) && (sizes & (1 << 12)) != 0 && BinaryPrimitives.ReadUInt32LittleEndian(identity[234..]) is >= 256 and <= 32768 and var words ? words * 2L : Sector;
    }
}
