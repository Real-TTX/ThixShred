using System.Buffers.Binary;
using ThixShred.Core.Models;

namespace ThixShred.Core.Infrastructure.Disks;

/// <summary>A disk that can be asked; every answer is null when it (or its dock, or the system) does not know the question. All questions only read.</summary>
internal interface ISmartPort
{
    /// <summary>A question had no answer in all its time: the disk or its dock hangs, and nothing more is asked.</summary>
    bool IsStuck { get; }

    /// <summary>The health log of an NVMe disk (512 bytes).</summary>
    byte[]? ReadNvmeLog();

    /// <summary>What the system keeps of the SMART data (the table of 512 bytes), and whether the disk expects to fail. Needs no rights.</summary>
    (bool PredictsFailure, byte[] Table)? ReadPrediction();

    /// <summary>SMART command B0h with this feature (D0h the values, D1h the limits) straight to a SATA disk; 512 bytes. Needs rights.</summary>
    byte[]? ReadAta(byte feature);

    /// <summary>An ATA command that only reads, straight to a SATA disk. Needs rights.</summary>
    AtaAnswer? AskAta(AtaQuestion question);

    /// <summary>A SCSI command without data whose answer stands in the sense data (SAT: the registers of the ATA command). Needs rights.</summary>
    byte[]? ReadSense(byte[] command);

    /// <summary>A SCSI command with an answer of up to <paramref name="length"/> bytes. Needs rights.</summary>
    byte[]? ReadScsi(byte[] command, int length);
}

/// <summary>
/// Gets everything a disk tells of its health, whatever it is: NVMe, SATA, SATA behind a USB dock (SAT: the ATA command packed into a SCSI one), SAS. What a disk says is not trusted: every length is
/// checked, and nonsense means "unknown". A question without an answer in all its time (<see cref="ISmartPort.IsStuck"/>) is the last one: Windows resets a dock that hangs, with every disk in it.
/// </summary>
internal static class SmartReader
{
    private const byte SmartValues = 0xD0;
    private const byte SmartLimits = 0xD1;
    private const int Sector = 512;
    private const int AttributeCount = 30;
    private const int AttributeSize = 12;

    /// <summary>INQUIRY: what kind of device this is.</summary>
    private static readonly byte[] Inquiry = [0x12, 0, 0, 0, 36, 0];

    private const byte LogWrite = 0x02, LogRead = 0x03, LogVerify = 0x05, LogTemperature = 0x0D, LogStartStop = 0x0E, LogBackground = 0x15;

    public static HealthReport Read(ISmartPort port, bool mayAskDirectly)
    {
        if (port.ReadNvmeLog() is { Length: >= Sector } log && log.AsSpan().IndexOfAnyExcept((byte)0) >= 0)
        {
            return ParseNvme(log).Judge();
        }

        var prediction = port.ReadPrediction();
        var predictsFailure = prediction?.PredictsFailure == true;
        var health = (mayAskDirectly ? AskDirectly(port, predictsFailure) : null) ?? (prediction is { } told ? ParseAta(predictsFailure, told.Table, null) : null) ?? new HealthReport();
        return health.Judge() with { IsStuck = port.IsStuck };
    }

    /// <summary>Whether SCSI commands may go there: 0 is an ordinary disk, 14h one with zones. A1h, the short form of SAT, means "erase" to a drive for discs.</summary>
    internal static bool IsDisk(ISmartPort port) => AskScsi(port, Inquiry, Inquiry[4]) is { Length: > 0 } identity && (identity[0] & 0x1F) is 0 or 0x14;

    /// <summary>A SCSI command, unless the disk hangs.</summary>
    internal static byte[]? AskScsi(ISmartPort port, byte[] command, int length) => port.IsStuck ? null : port.ReadScsi(command, length);

    /// <summary>The disk as a SATA disk, as one behind a dock or a controller (in two forms), as a SAS disk. Null: it tells nothing.</summary>
    private static HealthReport? AskDirectly(ISmartPort port, bool predictsFailure)
    {
        if (Tables(port.ReadAta) is { } sata)
        {
            return sata;
        }

        return !IsDisk(port) ? null : Tables(feature => port.ReadScsi(Sat16(feature), Sector)) ?? Tables(feature => port.ReadScsi(Sat12(feature), Sector)) ?? ReadSas(port, predictsFailure);

        HealthReport? Tables(Func<byte, byte[]?> ask) =>
            !port.IsStuck && ask(SmartValues) is { } values && IsIntact(values) ? ParseAta(predictsFailure, values, port.IsStuck ? null : ask(SmartLimits)) : null;
    }

    // ---- SATA ---------------------------------------------------------------------------------------------------------------------------

    /// <summary>ATA PASS-THROUGH (16) of SAT: PIO data in, one sector, the answer is the sector.</summary>
    internal static byte[] Sat16(byte feature) => [0x85, 4 << 1, 0x0E, 0, feature, 0, 1, 0, 0, 0, 0x4F, 0, 0xC2, 0, 0xB0, 0];

    /// <summary>ATA PASS-THROUGH (12): older docks only know this one.</summary>
    internal static byte[] Sat12(byte feature) => [0xA1, 4 << 1, 0x0E, feature, 1, 0, 0x4F, 0xC2, 0, 0xB0, 0, 0];

    /// <summary>The bytes of a SMART sector add up to zero; a dock that answers with something else is found out.</summary>
    internal static bool IsIntact(ReadOnlySpan<byte> sector)
    {
        if (sector.Length < Sector)
        {
            return false;
        }

        byte sum = 0;
        foreach (var value in sector[..Sector])
        {
            sum += value;
        }

        return sum == 0 && sector[..Sector].IndexOfAnyExcept((byte)0) >= 0;
    }

    /// <summary>The attribute table: 30 entries of 12 bytes from offset 2 (number, flags, mark now, worst mark, raw value in 6 bytes); the limits stand in a table of their own at the same places.</summary>
    internal static HealthReport? ParseAta(bool predictsFailure, ReadOnlySpan<byte> table, ReadOnlySpan<byte> limits)
    {
        var thresholds = new Dictionary<byte, int>();
        foreach (var offset in Entries(limits.Length))
        {
            if (IsIntact(limits) && limits[offset] != 0)
            {
                thresholds[limits[offset]] = limits[offset + 1];
            }
        }

        var values = new List<SmartValue>();
        foreach (var offset in Entries(table.Length))
        {
            var entry = table.Slice(offset, AttributeSize);
            var id = entry[0];
            if (id != 0 && values.TrueForAll(value => value.Id != id))
            {
                var raw = BinaryPrimitives.ReadUInt32LittleEndian(entry[5..]) | ((long)BinaryPrimitives.ReadUInt16LittleEndian(entry[9..]) << 32);
                values.Add(new SmartValue(id, raw, entry[3], entry[4], thresholds.TryGetValue(id, out var threshold) ? threshold : null, IsPrefailure: (entry[1] & 1) != 0));
            }
        }

        if (values.Count == 0)
        {
            return predictsFailure ? new HealthReport { PredictsFailure = true } : null;
        }

        long? Raw(int id) => values.Find(value => value.Id == id)?.Raw;

        // some makers keep more than the counter in the raw value (minimum and maximum temperature, minutes): only the low part counts
        var temperature = (int?)((Raw(SmartId.Temperature) ?? Raw(SmartId.AirflowTemperature)) & 0xFF);
        return new HealthReport
        {
            Source = SmartSource.Ata,
            Values = values,
            PredictsFailure = predictsFailure || values.Exists(value => value.HasFailed),
            PowerOnHours = Raw(SmartId.PowerOnHours) & 0xFFFFFF,
            Temperature = temperature is > 0 and < 120 ? temperature : null,
            ReallocatedSectors = Raw(SmartId.Reallocated) & 0xFFFFFFFF,
            PendingSectors = Raw(SmartId.Pending) & 0xFFFFFFFF,
            UncorrectableSectors = Raw(SmartId.Uncorrectable) & 0xFFFFFFFF,
        };
    }

    private static IEnumerable<int> Entries(int length) => Enumerable.Range(0, AttributeCount).Select(index => 2 + index * AttributeSize).Where(offset => offset + AttributeSize <= length);

    // ---- NVMe ---------------------------------------------------------------------------------------------------------------------------

    /// <summary>The SMART / health log page (NVM Express base specification, log 02h). Its counters have 16 bytes; nobody needs more than 8.</summary>
    internal static HealthReport ParseNvme(ReadOnlySpan<byte> log)
    {
        const long unit = 512_000; // data is counted in thousands of 512 bytes
        var kelvin = BinaryPrimitives.ReadUInt16LittleEndian(log[1..]);
        int? temperature = kelvin is > 273 and < 423 ? kelvin - 273 : null;
        var values = new List<SmartValue> { new(SmartId.NvmeWarning, log[0]) };
        if (temperature is { } degrees)
        {
            values.Add(new SmartValue(SmartId.NvmeTemperature, degrees));
        }

        values.Add(new SmartValue(SmartId.NvmeSpare, log[3], log[3], null, log[4]));
        values.Add(new SmartValue(SmartId.NvmeSpareLimit, log[4]));
        values.Add(new SmartValue(SmartId.NvmeUsed, log[5]));
        values.Add(new SmartValue(SmartId.NvmeRead, Times(Counter(log, 32), unit)));
        values.Add(new SmartValue(SmartId.NvmeWritten, Times(Counter(log, 48), unit)));
        (int Id, int Offset)[] counters =
        [
            (SmartId.NvmeReadCommands, 64), (SmartId.NvmeWriteCommands, 80), (SmartId.NvmeBusyMinutes, 96), (SmartId.NvmePowerCycles, 112), (SmartId.NvmePowerOnHours, 128), (SmartId.NvmeUnsafeShutdowns, 144),
            (SmartId.NvmeMediaErrors, 160), (SmartId.NvmeErrorEntries, 176),
        ];
        foreach (var (id, offset) in counters)
        {
            values.Add(new SmartValue(id, Counter(log, offset)));
        }

        return new HealthReport
        {
            Source = SmartSource.Nvme,
            Values = values,
            // spare used up, unreliable, read only, backup failed – not the temperature; the spare is also compared here, some SSDs forget the warning
            PredictsFailure = (log[0] & 0b0001_1101) != 0 || log[3] < log[4],
            Temperature = temperature,
            WearPercent = log[5],
            PowerOnHours = Counter(log, 128),
            UncorrectableSectors = Counter(log, 160),
        };
    }

    private static long Counter(ReadOnlySpan<byte> log, int offset) => Math.Max(0, BinaryPrimitives.ReadInt64LittleEndian(log[offset..]));

    private static long Times(long count, long unit) => count > long.MaxValue / unit ? long.MaxValue : count * unit;

    // ---- SAS ----------------------------------------------------------------------------------------------------------------------------

    /// <summary>LOG SENSE (4Dh) of the pages every SAS disk has, and READ DEFECT DATA (37h) for the sectors it replaced.</summary>
    private static HealthReport? ReadSas(ISmartPort port, bool predictsFailure)
    {
        var values = new List<SmartValue>();
        void Add(int id, long? value)
        {
            if (value is { } number)
            {
                values.Add(new SmartValue(id, number));
            }
        }

        var temperature = Parameters(port, LogTemperature);
        Add(SmartId.ScsiTemperature, Degrees(temperature, 0));
        Add(SmartId.ScsiTemperatureLimit, Degrees(temperature, 1));

        // the background scan counts the minutes the disk was on
        Add(SmartId.ScsiPowerOnHours, Parameters(port, LogBackground).TryGetValue(0, out var scan) && scan.Length >= 4 ? BinaryPrimitives.ReadUInt32BigEndian(scan) / 60 : null);
        Add(SmartId.ScsiStartStops, Number(Parameters(port, LogStartStop), 4));
        Add(SmartId.ScsiGrownDefects, GrownDefects(port));
        foreach (var (page, corrected, uncorrected, amount) in new[]
                 {
                     (LogRead, SmartId.ScsiReadCorrected, SmartId.ScsiReadUncorrected, SmartId.ScsiRead), (LogWrite, SmartId.ScsiWriteCorrected, SmartId.ScsiWriteUncorrected, SmartId.ScsiWritten),
                     (LogVerify, 0, SmartId.ScsiVerifyUncorrected, 0),
                 })
        {
            var errors = Parameters(port, page);
            if (corrected != 0)
            {
                Add(corrected, Number(errors, 3));
                Add(amount, Number(errors, 5));
            }

            Add(uncorrected, Number(errors, 6));
        }

        if (values.Count == 0)
        {
            return null;
        }

        long? Raw(int id) => values.Find(value => value.Id == id)?.Raw;
        long? Sum(params int[] ids) => ids.Any(id => Raw(id) is not null) ? ids.Sum(id => Raw(id) ?? 0) : null;
        return new HealthReport
        {
            Source = SmartSource.Scsi, Values = values, PredictsFailure = predictsFailure, Temperature = (int?)Raw(SmartId.ScsiTemperature), PowerOnHours = Raw(SmartId.ScsiPowerOnHours),
            ReallocatedSectors = Raw(SmartId.ScsiGrownDefects), UncorrectableSectors = Sum(SmartId.ScsiReadUncorrected, SmartId.ScsiWriteUncorrected, SmartId.ScsiVerifyUncorrected),
        };
    }

    /// <summary>The parameters of a log page by their number: page code, length, then for each number (2 bytes), control, length, value.</summary>
    private static Dictionary<int, byte[]> Parameters(ISmartPort port, byte page)
    {
        const int size = 252;
        var found = new Dictionary<int, byte[]>();
        if (AskScsi(port, [0x4D, 0, (byte)(0x40 | page), 0, 0, 0, 0, 0, size, 0], size) is not { Length: >= 4 } answer || (answer[0] & 0x3F) != page)
        {
            return found;
        }

        var end = Math.Min(answer.Length, 4 + BinaryPrimitives.ReadUInt16BigEndian(answer.AsSpan(2)));
        for (var at = 4; at + 4 <= end;)
        {
            var length = answer[at + 3];
            if (at + 4 + length > end)
            {
                break;
            }

            found[BinaryPrimitives.ReadUInt16BigEndian(answer.AsSpan(at))] = answer[(at + 4)..(at + 4 + length)];
            at += 4 + length;
        }

        return found;
    }

    private static long? Number(Dictionary<int, byte[]> parameters, int number)
    {
        if (!parameters.TryGetValue(number, out var bytes) || bytes.Length is 0 or > 8 || bytes.All(value => value == 0xFF))
        {
            return null;
        }

        return Math.Max(0, bytes.Aggregate(0L, (sum, value) => (sum << 8) | value));
    }

    /// <summary>Two bytes, the second is the temperature; FFh: the disk does not know.</summary>
    private static long? Degrees(Dictionary<int, byte[]> parameters, int number) => parameters.TryGetValue(number, out var bytes) && bytes is [_, > 0 and < 120, ..] ? bytes[1] : null;

    /// <summary>The list of the sectors the disk replaced since it left the factory, as short addresses of 4 bytes or physical ones of 8; only its length matters.</summary>
    private static long? GrownDefects(ISmartPort port)
    {
        const byte grownList = 0x08, factoryList = 0x10;
        foreach (byte format in (byte[])[4, 0])
        {
            // the second byte of the answer names the list and the format the disk really gives
            if (AskScsi(port, [0x37, 0, (byte)(grownList | format), 0, 0, 0, 0, 0, 4, 0], 4) is { Length: 4 } head && (head[1] & (grownList | factoryList)) == grownList)
            {
                return BinaryPrimitives.ReadUInt16BigEndian(head.AsSpan(2)) / ((head[1] & 0x07) == 0 ? 4 : 8);
            }
        }

        return null;
    }
}
