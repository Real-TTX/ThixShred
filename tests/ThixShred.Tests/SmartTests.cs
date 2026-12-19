using System.Buffers.Binary;
using ThixShred.Core.Business;
using ThixShred.Core.Infrastructure.Disks;
using ThixShred.Core.Models;
using ThixShred.Core.Wiping;

namespace ThixShred.Tests;

/// <summary>Reading the SMART values of every kind of disk – also those that only answer in their own way – and what a disk tells when nobody has rights.</summary>
public sealed class SmartTests
{
    // ---- What the disks say -------------------------------------------------------------------------------------------------------------

    [Fact]
    public void A_sata_disk_tells_its_values_marks_and_limits()
    {
        var port = new Port { Ata = { [0xD0] = Table((5, 100, 100, 8), (9, 71, 71, 21_400), (194, 112, 95, 0x0015_0026), (197, 100, 100, 0), (7, 60, 60, 12)), [0xD1] = Limits((5, 36), (7, 60)) } };
        var health = SmartReader.Read(port, mayAskDirectly: true);
        Assert.Equal((SmartSource.Ata, 8L, 21_400L, 38), (health.Source, health.ReallocatedSectors, health.PowerOnHours, health.Temperature));
        Assert.Equal(new SmartValue(5, 8, 100, 100, 36), health.Values[0]);
        Assert.Equal(DiskHealth.Watch, health.Values[0].Verdict);

        // attribute 7 stands at its limit: the maker says the disk is failing, whatever the counters say
        Assert.True(health.Values.Single(value => value.Id == 7).HasFailed);
        Assert.Equal(DiskHealth.Bad, health.Verdict);
        Assert.Equal("38 °C", SmartTexts.Raw(health.Values.Single(value => value.Id == 194)));
    }

    [Fact]
    public void A_disk_behind_a_dock_is_asked_through_scsi_in_both_forms()
    {
        var values = Table((9, 90, 90, 7000), (197, 100, 100, 3));
        foreach (byte form in (byte[])[0x85, 0xA1])
        {
            var port = new Port { Scsi = command => command[0] == form ? command.Contains((byte)0xD0) ? values : Limits((9, 0)) : null };
            var health = SmartReader.Read(port, mayAskDirectly: true);
            Assert.Equal((7000L, 3L, DiskHealth.Watch), (health.PowerOnHours, health.PendingSectors, health.Verdict));
        }

        // without rights nobody asks the dock
        var silent = new Port { Scsi = _ => throw new InvalidOperationException("asked without rights") };
        Assert.Equal(SmartSource.None, SmartReader.Read(silent, mayAskDirectly: false).Source);
    }

    [Fact]
    public void Only_reading_commands_are_ever_sent()
    {
        var port = new Port { Scsi = _ => null };
        SmartReader.Read(port, mayAskDirectly: true);
        Assert.NotEmpty(port.Commands);
        Assert.All(port.Commands, command => Assert.True(command[0] switch
        {
            0x85 => command[14] == 0xB0 && command[4] is 0xD0 or 0xD1 && command[1] == 8, // SMART READ DATA / READ THRESHOLDS, data in
            0xA1 => command[9] == 0xB0 && command[3] is 0xD0 or 0xD1 && command[1] == 8,
            0x4D or 0x37 => true, // LOG SENSE, READ DEFECT DATA
            _ => false,
        }, Convert.ToHexString(command)));
    }

    [Fact]
    public void A_sas_disk_tells_its_log_pages_and_grown_defects()
    {
        var pages = new Dictionary<byte, byte[]>
        {
            [0x0D] = Page(0x0D, (0, [0, 41]), (1, [0, 60])), [0x15] = Page(0x15, (0, Big(1_284_000, 4))), [0x0E] = Page(0x0E, (4, Big(130, 4))), [0x03] = Page(0x03, (3, Big(5000, 4)), (5, Big(9_000_000_000_000, 8)), (6, Big(2, 4))),
            [0x02] = Page(0x02, (3, Big(1, 4)), (6, Big(0, 4))), [0x05] = Page(0x05, (6, Big(0, 4))),
        };
        var port = new Port { Scsi = command => command[0] switch { 0x4D => pages.GetValueOrDefault((byte)(command[2] & 0x3F)), 0x37 => [0, 0x0C, 0, 24], _ => null } };
        var health = SmartReader.Read(port, mayAskDirectly: true);
        Assert.Equal((SmartSource.Scsi, 41, 21_400L, 3L, 2L, DiskHealth.Watch), (health.Source, health.Temperature, health.PowerOnHours, health.ReallocatedSectors, health.UncorrectableSectors, health.Verdict));
        Assert.Equal("9 TB", SmartTexts.Raw(health.Values.Single(value => value.Id == SmartId.ScsiRead)));
    }

    [Fact]
    public void An_nvme_ssd_tells_its_whole_log()
    {
        var log = new byte[512];
        (log[1], log[2], log[3], log[4], log[5]) = (0x3B, 0x01, 9, 10, 93);
        BinaryPrimitives.WriteInt64LittleEndian(log.AsSpan(48), 1_000_000); // thousands of 512 bytes
        BinaryPrimitives.WriteInt64LittleEndian(log.AsSpan(160), 1);
        var health = SmartReader.Read(new Port { Nvme = log }, mayAskDirectly: false);
        Assert.Equal((SmartSource.Nvme, 42, 93, 1L), (health.Source, health.Temperature, health.WearPercent, health.UncorrectableSectors));
        Assert.Equal("512 GB", SmartTexts.Raw(health.Values.Single(value => value.Id == SmartId.NvmeWritten)));
        Assert.True(health.Values.Single(value => value.Id == SmartId.NvmeSpare).HasFailed, "the spare is below its limit");
        Assert.Equal(DiskHealth.Bad, health.Verdict);
    }

    [Fact]
    public void Nonsense_means_unknown()
    {
        var random = new Random(4);
        byte[] Noise(int length)
        {
            var bytes = new byte[length];
            random.NextBytes(bytes);
            return bytes;
        }

        for (var round = 0; round < 300; round++)
        {
            // a dock that answers anything to everything must not crash the helper; a table whose checksum is wrong is no table
            var port = new Port { Scsi = _ => Noise(random.Next(0, 600)) };
            Assert.NotEqual(SmartSource.Ata, SmartReader.Read(port, mayAskDirectly: true).Source);
        }

        Assert.Equal(SmartSource.None, SmartReader.Read(new Port { Nvme = new byte[512], Ata = { [0xD0] = new byte[512] } }, mayAskDirectly: true).Source);
    }

    // ---- Hidden areas -------------------------------------------------------------------------------------------------------------------

    private const long Visible = 976_773_168;

    /// <summary>IDENTIFY DEVICE of a disk with 48 bit addresses.</summary>
    private static byte[] Identity(bool hasProtectedArea = true, bool hasOverlay = true, int version = 0x01F0, long visible = Visible, int sectorWords = 0)
    {
        var data = new byte[512];
        void Word(int number, int value) => BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(number * 2), (ushort)value);
        Word(0, 0x0040);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(120), (uint)Math.Min(visible, 268_435_455));
        Word(80, version);
        Word(82, hasProtectedArea ? 1 << 10 : 0);
        Word(83, 1 << 14 | 1 << 10 | (hasOverlay ? 1 << 11 : 0));
        BinaryPrimitives.WriteInt64LittleEndian(data.AsSpan(200), visible);
        if (sectorWords > 0)
        {
            Word(106, 1 << 14 | 1 << 12);
            BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(234), (uint)sectorWords);
        }

        data[510] = 0xA5;
        return Sealed(data);
    }

    private static byte[] OverlayOf(long sectors)
    {
        var data = new byte[512];
        BinaryPrimitives.WriteInt64LittleEndian(data.AsSpan(6), sectors - 1);
        data[510] = 0xA5;
        return Sealed(data);
    }

    private static Port Sata(byte[] identity, long? native, byte[]? overlay, byte command = 0x27) => new()
    {
        Direct = question => question.Command switch
        {
            0xEC => new AtaAnswer(identity, 0),
            0xB1 => overlay is null ? null : new AtaAnswer(overlay, 0),
            var other when other == command && native is { } sectors => new AtaAnswer([], sectors - 1),
            _ => null,
        },
    };

    [Fact]
    public void Hidden_areas_are_found_and_none_is_only_said_when_the_disk_said_it()
    {
        Assert.Equal(new HiddenArea(HiddenState.None), HiddenAreaReader.Read(Sata(Identity(), Visible, OverlayOf(Visible))));
        Assert.Equal(new HiddenArea(HiddenState.Found, 2_000_000 * 512L), HiddenAreaReader.Read(Sata(Identity(), Visible + 2_000_000, OverlayOf(Visible + 2_000_000))));

        // an overlay hides more than the protected area tells
        Assert.Equal(new HiddenArea(HiddenState.Found, 5000 * 512L), HiddenAreaReader.Read(Sata(Identity(), Visible, OverlayOf(Visible + 5000))));
        Assert.Equal(new HiddenArea(HiddenState.Found, 10 * 4096L), HiddenAreaReader.Read(Sata(Identity(sectorWords: 2048), Visible + 10, OverlayOf(Visible + 10))));

        // frozen by the BIOS, silent, or nonsense of a dock: nobody knows
        Assert.Equal(HiddenState.Unknown, HiddenAreaReader.Read(Sata(Identity(), Visible, null)).State);
        Assert.Equal(HiddenState.Unknown, HiddenAreaReader.Read(Sata(Identity(), null, OverlayOf(Visible))).State);
        Assert.Equal(HiddenState.Unknown, HiddenAreaReader.Read(Sata(Identity(), 17, OverlayOf(Visible))).State);
        Assert.Equal(HiddenState.Unknown, HiddenAreaReader.Read(new Port()).State);

        // a new disk has a command of its own for it; one that knows none of them has no such areas
        Assert.Equal(new HiddenArea(HiddenState.Found, 512 * 8), HiddenAreaReader.Read(Sata(Identity(false, false, version: 0x0FF0), Visible + 8, null, command: 0x78)));
        Assert.Equal(HiddenState.NotApplicable, HiddenAreaReader.Read(Sata(Identity(false, false), null, null)).State);
        var nvme = new byte[512];
        nvme[3] = 100;
        Assert.Equal(HiddenState.NotApplicable, HiddenAreaReader.Read(new Port { Nvme = nvme }).State);
    }

    [Fact]
    public void Behind_a_dock_the_registers_come_in_the_sense_data()
    {
        var native = Visible + 4096;
        byte[] Registers(long address) =>
        [
            0x72, 1, 0, 0x1D, 0, 0, 0, 14, 0x09, 12, 1, 0, 0, 0, (byte)(address >> 24), (byte)address, (byte)(address >> 32), (byte)(address >> 8), (byte)(address >> 40), (byte)(address >> 16), 0x40, 0x50, .. new byte[10],
        ];
        var port = new Port
        {
            Scsi = command => (command[0], command[14]) switch { (0x85, 0xEC) => Identity(), (0x85, 0xB1) => OverlayOf(native), _ => null },
            Sense = command => command[14] == 0x27 ? Registers(native - 1) : null,
        };
        Assert.Equal(new HiddenArea(HiddenState.Found, 4096 * 512L), HiddenAreaReader.Read(port));

        // the whole 48 bit come back, a failed command says nothing
        Assert.Equal(0x1234_5678_9ABC, HiddenAreaReader.FromSense(Registers(0x1234_5678_9ABC), is48Bit: true)!.Address);
        var failed = Registers(5);
        failed[21] = 0x51;
        Assert.Null(HiddenAreaReader.FromSense(failed, is48Bit: true));
        for (var length = 0; length < 32; length++)
        {
            HiddenAreaReader.FromSense(Registers(5).AsSpan(0, length), is48Bit: true); // never beyond the end
        }
    }

    [Fact]
    public void Looking_for_hidden_areas_only_asks()
    {
        // IDENTIFY DEVICE, READ NATIVE MAX ADDRESS (EXT), GET NATIVE MAX ADDRESS EXT (78h/0000h), DEVICE CONFIGURATION IDENTIFY (B1h/C2h) – and none of their neighbours that change the disk
        // (SET MAX ADDRESS F9h/37h, 78h/0001h, DEVICE CONFIGURATION SET B1h/C3h, RESTORE B1h/C0h, FREEZE LOCK B1h/C1h)
        static bool IsAllowed(byte command, byte feature) => (command, feature) is (0xEC, 0) or (0x27, 0) or (0xF8, 0) or (0x78, 0) or (0xB1, 0xC2);
        foreach (var version in (int[])[0x01F0, 0x0FF0])
        {
            foreach (var has in (bool[])[true, false])
            {
                var direct = Sata(Identity(has, has, version), Visible, OverlayOf(Visible));
                HiddenAreaReader.Read(direct);
                Assert.NotEmpty(direct.Questions);
                Assert.All(direct.Questions, question => Assert.True(IsAllowed(question.Command, question.Feature)));
                var dock = new Port { Scsi = command => command[14] == 0xEC ? Identity(has, has, version) : null };
                HiddenAreaReader.Read(dock);
                Assert.All(dock.Commands, command => Assert.True(command[0] == 0x85 && command[3] == 0 && IsAllowed(command[14], command[4]) && (command[1] >> 1) is 3 or 4, Convert.ToHexString(command)));
            }
        }
    }

    [Fact]
    public async Task Hidden_areas_come_with_the_job_and_forbid_to_say_everything_is_erased()
    {
        using var data = new TestData();
        var device = data.Connect("HPA-1");
        data.Hidden[device.Id] = new HiddenArea(HiddenState.Found, 1_000_000_000);
        await WipeService.AddAsync([device], new WipePlan(WipeMethodId.Zeros, Verification.Full));
        await TestData.Until(() => WipeService.History.Count == 1, "done");
        var job = WipeService.History[0];
        Assert.Equal((WipeState.Erased, 1_000_000_000L), (job.State, job.HiddenBytes));
        Assert.Contains("NICHT gelöscht", Texts.Outcome(job), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_disk_has_one_writer_at_a_time()
    {
        var id = $"claim-{Guid.NewGuid():N}";
        using var isTaken = new ManualResetEventSlim();
        using var mayEnd = new ManualResetEventSlim();
        var first = Task.Factory.StartNew(() =>
        {
            using var claim = DiskClaim.Take(id, TimeSpan.Zero, CancellationToken.None);
            Assert.NotNull(claim);
            isTaken.Set();
            mayEnd.Wait(TimeSpan.FromSeconds(20));
        }, TaskCreationOptions.LongRunning);
        Assert.True(isTaken.Wait(TimeSpan.FromSeconds(20)));
        Assert.Null(DiskClaim.Take(id, TimeSpan.Zero, CancellationToken.None));
        DiskClaim.Take(id + "-other", TimeSpan.Zero, CancellationToken.None)!.Dispose();
        mayEnd.Set();
        await first;
        await Task.Factory.StartNew(() => DiskClaim.Take(id.ToUpperInvariant(), TimeSpan.FromSeconds(5), CancellationToken.None)!.Dispose(), TaskCreationOptions.LongRunning);
    }

    // ---- The service --------------------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task A_silent_disk_tells_everything_once_it_is_asked_with_rights()
    {
        using var data = new TestData();
        var dock = data.Connect("DOCK-1", bus: DiskBus.Usb);
        data.Health[dock.Id] = SampleData.HealthOf(SampleData.Disks[16].Id);
        SmartService.ReadForTests = _ => new HealthReport(); // what Windows tells without rights
        await SmartService.RefreshAsync(dock);
        Assert.Equal((SmartSource.None, false, 0), (SmartService.Of(dock)!.Health.Source, SmartService.Of(dock)!.WasAskedDirectly, data.Helpers));
        Assert.Equal(!OperatingSystem.IsMacOS(), SmartService.CanAskDirectly(dock));

        await SmartService.AskDirectlyAsync([dock]);
        var reading = SmartService.Of(dock)!;
        Assert.Equal((SmartSource.Ata, true, 1), (reading.Health.Source, reading.WasAskedDirectly, data.Helpers));
        Assert.True(reading.Health.Values.Count > 10);
        Assert.False(SmartService.CanAskDirectly(dock));
        Assert.Empty(WipeService.Queue); // asking is not erasing
        Assert.True(data.Contents[dock.Id].Data.AsSpan().IndexOfAnyExcept((byte)0) >= 0);
    }

    // ---- Helpers ------------------------------------------------------------------------------------------------------------------------

    private static byte[] Table(params (byte Id, byte Current, byte Worst, uint Raw)[] values)
    {
        var table = new byte[512];
        for (var index = 0; index < values.Length; index++)
        {
            var entry = table.AsSpan(2 + index * 12);
            (entry[0], entry[3], entry[4]) = (values[index].Id, values[index].Current, values[index].Worst);
            BinaryPrimitives.WriteUInt32LittleEndian(entry[5..], values[index].Raw);
        }

        return Sealed(table);
    }

    private static byte[] Limits(params (byte Id, byte Limit)[] limits)
    {
        var table = new byte[512];
        for (var index = 0; index < limits.Length; index++)
        {
            (table[2 + index * 12], table[3 + index * 12]) = (limits[index].Id, limits[index].Limit);
        }

        return Sealed(table);
    }

    /// <summary>The last byte makes the sum of all zero.</summary>
    private static byte[] Sealed(byte[] table)
    {
        table[511] = (byte)-table.Aggregate(0, (sum, value) => sum + value);
        return table;
    }

    private static byte[] Page(byte code, params (int Number, byte[] Value)[] parameters)
    {
        var body = parameters.SelectMany(parameter => (byte[])[(byte)(parameter.Number >> 8), (byte)parameter.Number, 0, (byte)parameter.Value.Length, .. parameter.Value]).ToArray();
        return [code, 0, (byte)(body.Length >> 8), (byte)body.Length, .. body];
    }

    private static byte[] Big(long value, int length) => [.. Enumerable.Range(0, length).Select(index => (byte)(value >> (8 * (length - 1 - index))))];

    private sealed class Port : ISmartPort
    {
        /// <summary>What the disk answers to a question straight to it.</summary>
        public Func<AtaQuestion, AtaAnswer?>? Direct { get; init; }

        public Func<byte[], byte[]?>? Sense { get; init; }

        public List<AtaQuestion> Questions { get; } = [];

        public AtaAnswer? AskAta(AtaQuestion question)
        {
            Questions.Add(question);
            return Direct?.Invoke(question);
        }

        public byte[]? ReadSense(byte[] command)
        {
            Commands.Add(command);
            return Sense?.Invoke(command);
        }

        public byte[]? Nvme { get; init; }

        public Dictionary<byte, byte[]> Ata { get; } = [];

        public Func<byte[], byte[]?>? Scsi { get; init; }

        public List<byte[]> Commands { get; } = [];

        public byte[]? ReadNvmeLog() => Nvme;

        public (bool PredictsFailure, byte[] Table)? ReadPrediction() => null;

        public byte[]? ReadAta(byte feature) => Ata.GetValueOrDefault(feature);

        public byte[]? ReadScsi(byte[] command, int length)
        {
            Commands.Add(command);
            return Scsi?.Invoke(command);
        }
    }
}
