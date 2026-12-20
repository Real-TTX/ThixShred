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
        var port = new Port { Ata = { [0xD0] = Table((5, 100, 100, 8, true), (9, 71, 71, 21_400, false), (194, 112, 95, 0x0015_0026, false), (197, 100, 100, 0, false), (7, 60, 60, 12, true)), [0xD1] = Limits((5, 36), (7, 60)) } };
        var health = SmartReader.Read(port, mayAskDirectly: true);
        Assert.Equal((SmartSource.Ata, 8L, 21_400L, 38), (health.Source, health.ReallocatedSectors, health.PowerOnHours, health.Temperature));
        Assert.Equal(new SmartValue(5, 8, 100, 100, 36, true), health.Values[0]);
        Assert.Empty(port.Commands); // it answered as a SATA disk: nobody asks it as another one
        Assert.Equal(DiskHealth.Watch, health.Values[0].Verdict);

        // attribute 7 stands at its limit: the maker says the disk is failing, whatever the counters say
        Assert.True(health.Values.Single(value => value.Id == 7).HasFailed);
        Assert.Equal(DiskHealth.Bad, health.Verdict);
        Assert.Equal("38 °C", SmartTexts.Raw(health.Values.Single(value => value.Id == 194)));
    }

    [Fact]
    public void Only_a_value_that_announces_the_end_makes_a_disk_bad()
    {
        // 190 is the temperature of a Seagate: at its limit the disk is warm, not dying; 9 is only old
        var values = Table((5, 100, 100, 0, true), (9, 1, 1, 71_400, false), (190, 44, 40, 56, false), (7, 80, 60, 12, true));
        HealthReport Read(params (byte Id, byte Limit)[] limits) => SmartReader.Read(new Port { Ata = { [0xD0] = values, [0xD1] = Limits(limits) } }, mayAskDirectly: true);
        SmartValue Of(HealthReport health, int id) => health.Values.Single(value => value.Id == id);

        var warm = Read((5, 36), (9, 1), (190, 45), (7, 45));
        Assert.Equal((DiskHealth.Good, false, 56), (warm.Verdict, warm.PredictsFailure, warm.Temperature));
        Assert.Equal([DiskHealth.Good, DiskHealth.Watch, DiskHealth.Watch, DiskHealth.Unknown], warm.Values.Select(value => value.Verdict));
        Assert.Equal((true, false), (Of(warm, 190).HasReachedLimit, Of(warm, 190).HasFailed));

        var failing = Read((7, 80));
        Assert.Equal((DiskHealth.Bad, true, DiskHealth.Bad), (failing.Verdict, failing.PredictsFailure, Of(failing, 7).Verdict)); // whatever the counters say

        // at its limit, but the counter is worse than that: the worse one counts
        values = Table((197, 5, 5, 60, false));
        Assert.Equal(DiskHealth.Bad, Of(Read((197, 5)), 197).Verdict);
    }

    [Theory]
    [InlineData(0, false)]
    [InlineData(1, true)]
    [InlineData(253, true)]
    [InlineData(254, false)]
    [InlineData(255, false)]
    public void Some_marks_are_none(byte mark, bool isMark)
    {
        var port = new Port { Ata = { [0xD0] = Table((10, mark, mark, 0, true), (9, 100, 100, 5, false)), [0xD1] = Limits((10, 253)) } };
        var health = SmartReader.Read(port, mayAskDirectly: true);
        Assert.Equal((isMark, isMark, isMark, isMark ? DiskHealth.Bad : DiskHealth.Good), (health.Values[0].IsRated, health.Values[0].HasFailed, health.PredictsFailure, health.Verdict));

        // the spare of an NVMe disk is a percentage: 0 is the end of it
        Assert.Equal(DiskHealth.Bad, new SmartValue(SmartId.NvmeSpare, 0, 0, null, 10).Verdict);
        Assert.Equal(DiskHealth.Unknown, new SmartValue(SmartId.NvmeSpare, 10, 10, null, 10).Verdict);
    }

    [Fact]
    public void A_disk_behind_a_dock_is_asked_through_scsi_in_both_forms()
    {
        var values = Table((9, 90, 90, 7000), (197, 100, 100, 3));
        foreach (byte form in (byte[])[0x85, 0xA1])
        {
            var port = new Port { Scsi = command => command[0] == 0x12 ? Disk : command[0] == form ? command.Contains((byte)0xD0) ? values : Limits((9, 0)) : null };
            var health = SmartReader.Read(port, mayAskDirectly: true);
            Assert.Equal((7000L, 3L, DiskHealth.Watch), (health.PowerOnHours, health.PendingSectors, health.Verdict));
        }

        // without rights nobody asks the dock
        var silent = new Port { Scsi = _ => throw new InvalidOperationException("asked without rights") };
        Assert.Equal(SmartSource.None, SmartReader.Read(silent, mayAskDirectly: false).Source);
    }

    [Fact]
    public void Only_a_disk_is_asked_in_the_form_that_a_drive_for_discs_would_take_for_erasing()
    {
        foreach (var kind in new byte[]?[] { [5, 0x80], [1], [0x1F], [0x7F], [], null }) // a drive for discs, for tapes, nothing there (twice), no answer
        {
            var port = new Port { Scsi = command => command[0] == 0x12 ? kind : Table((9, 100, 100, 1)), Sense = _ => new byte[32] };
            Assert.Equal(SmartSource.None, SmartReader.Read(port, mayAskDirectly: true).Source);
            Assert.Equal([0x12], port.Commands.Select(command => command[0]));
            port.Commands.Clear();
            Assert.Equal(HiddenState.Unknown, HiddenAreaReader.Read(port).State);
            Assert.Equal([0x12], port.Commands.Select(command => command[0]));
        }

        foreach (byte kind in (byte[])[0, 0x14]) // an ordinary disk, one with zones
        {
            Assert.Equal(SmartSource.Ata, SmartReader.Read(new Port { Scsi = command => command[0] == 0x12 ? [kind] : Table((9, 100, 100, 1)) }, mayAskDirectly: true).Source);
        }
    }

    [Fact]
    public void A_disk_that_hangs_is_asked_nothing_more()
    {
        // wherever it hangs: that question is the last one
        var sata = Table((9, 90, 90, 7000), (197, 100, 100, 3));
        Func<byte[], byte[]?>[] kinds =
        [
            command => command[0] == 0x12 ? Disk : null, // it answers to nothing else: every question is asked
            command => command[0] switch { 0x12 => Disk, 0xA1 => command[3] == 0xD0 ? sata : Limits((9, 0)), _ => null },
        ];
        foreach (var kind in kinds)
        {
            var all = new Port { Scsi = kind };
            Assert.False(SmartReader.Read(all, mayAskDirectly: true).IsStuck);
            Assert.True(all.Asked >= 5);
            for (var last = 1; last <= all.Asked; last++)
            {
                var port = new Port { Scsi = kind, HangsAt = last };
                var health = SmartReader.Read(port, mayAskDirectly: true);
                Assert.Equal((last, true), (port.Asked, health.IsStuck));
                Assert.Equal(all.Commands.Take(port.Commands.Count).Select(Convert.ToHexString), port.Commands.Select(Convert.ToHexString));
            }
        }

        // what it told before it hung stays: the values without their limits
        var half = SmartReader.Read(new Port { Scsi = kinds[1], HangsAt = 5 }, mayAskDirectly: true);
        Assert.Equal((true, 3L, DiskHealth.Watch), (half.IsStuck, half.PendingSectors, half.Verdict));
    }

    [Fact]
    public void A_disk_that_hangs_did_not_say_that_it_hides_nothing()
    {
        Func<int, Port>[] kinds =
        [
            last => Sata(Identity(), Visible, OverlayOf(Visible), hangsAt: last),
            last => Sata(Identity(false, false, version: 0x0FF0), Visible, null, command: 0x78, hangsAt: last), // it knows only the newest of the commands
            last => new Port { Scsi = command => command[0] == 0x12 ? Disk : command[14] == 0xEC ? Identity() : command[14] == 0xB1 ? OverlayOf(Visible) : null, HangsAt = last },
            last => new Port { HangsAt = last },
        ];
        foreach (var kind in kinds)
        {
            var all = kind(0);
            Assert.False(HiddenAreaReader.Read(all).IsStuck);
            for (var last = 1; last <= all.Asked; last++)
            {
                var port = kind(last);
                Assert.Equal(new HiddenArea(HiddenState.Unknown) { IsStuck = true }, HiddenAreaReader.Read(port));
                Assert.Equal(last, port.Asked);
            }
        }

        // what was found before it hung is there all the same
        var found = HiddenAreaReader.Read(Sata(Identity(), Visible + 8, OverlayOf(Visible + 8), hangsAt: 3));
        Assert.Equal(new HiddenArea(HiddenState.Found, 8 * 512L) { IsStuck = true }, found);
    }

    [Fact]
    public void A_question_hangs_when_it_took_all_its_time()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        const int notSupported = 50, device = 1117, timeout = 121;
        Assert.False(WindowsHealth.IsHanging(TimeSpan.FromMilliseconds(3), notSupported)); // refused at once
        Assert.False(WindowsHealth.IsHanging(TimeSpan.FromSeconds(6), device)); // the motor started, then it refused
        Assert.True(WindowsHealth.IsHanging(TimeSpan.FromSeconds(9.5), device));
        Assert.True(WindowsHealth.IsHanging(TimeSpan.FromSeconds(4), timeout));
    }

    [Fact]
    public void Only_reading_commands_are_ever_sent()
    {
        var port = new Port { Scsi = command => command[0] == 0x12 ? Disk : null };
        SmartReader.Read(port, mayAskDirectly: true);
        Assert.Equal([0x12, 0x85, 0xA1, 0x4D, 0x37], port.Commands.Select(command => command[0]).Distinct());
        Assert.All(port.Commands, command => Assert.True(command[0] switch
        {
            0x12 => command.Length == 6 && command[1] == 0, // INQUIRY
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
        var port = new Port { Scsi = command => command[0] switch { 0x12 => Disk, 0x4D => pages.GetValueOrDefault((byte)(command[2] & 0x3F)), 0x37 => [0, 0x0C, 0, 24], _ => null } };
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
            var port = new Port { Scsi = command => command[0] == 0x12 ? Disk : Noise(random.Next(0, 600)) };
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

    private static Port Sata(byte[] identity, long? native, byte[]? overlay, byte command = 0x27, int hangsAt = 0) => new()
    {
        HangsAt = hangsAt,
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
            Scsi = command => command[0] == 0x12 ? Disk : (command[0], command[14]) switch { (0x85, 0xEC) => Identity(), (0x85, 0xB1) => OverlayOf(native), _ => null },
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
                var dock = new Port { Scsi = command => command[0] == 0x12 ? Disk : command[14] == 0xEC ? Identity(has, has, version) : null };
                HiddenAreaReader.Read(dock);
                Assert.Equal([0x12, 0, 0, 0, 36, 0], dock.Commands[0]);
                Assert.True(dock.Commands.Count > 1);
                Assert.All(dock.Commands.Skip(1), command => Assert.True(command[0] == 0x85 && command[3] == 0 && IsAllowed(command[14], command[4]) && (command[1] >> 1) is 3 or 4, Convert.ToHexString(command)));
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

    [Fact]
    public async Task Once_the_window_is_there_every_disk_tells_everything_without_a_button()
    {
        using var data = new TestData();
        var sata = data.Connect("SATA-1");
        data.Health[sata.Id] = SampleData.HealthOf(SampleData.Disks[16].Id);
        // what Windows tells without rights: the table, but not the limits of the maker
        SmartService.ReadForTests = id => data.Health.GetValueOrDefault(id) is { } told ? told with { Values = [.. told.Values.Select(value => value with { Threshold = null })] } : new HealthReport();
        await SmartService.RefreshAsync(sata);
        Assert.Equal((false, 0), (SmartService.Of(sata)!.WasAskedDirectly, data.Helpers));
        Assert.All(SmartService.Of(sata)!.Health.Values, value => Assert.Null(value.Threshold));

        SmartService.AskWithRights(); // the window is on the screen
        if (OperatingSystem.IsMacOS())
        {
            await Task.Delay(200);
            Assert.Equal(0, data.Helpers); // macOS tells nothing more with rights
            return;
        }

        await TestData.Until(() => SmartService.Of(sata) is { WasAskedDirectly: true }, "the disk is asked with rights");
        Assert.Equal(1, data.Helpers);
        Assert.Contains(SmartService.Of(sata)!.Health.Values, value => value.Threshold > 0);

        // a disk that comes later is asked with rights at once, without a second question of the system
        var dock = data.Connect("DOCK-1", bus: DiskBus.Usb);
        data.Health[dock.Id] = SampleData.HealthOf(SampleData.Disks[9].Id);
        SmartService.ReadAll(isForced: false);
        await TestData.Until(() => SmartService.Of(dock) is { WasAskedDirectly: true }, "the new disk is asked with rights");
        Assert.Equal((1, DiskHealth.Watch), (data.Helpers, SmartService.Of(dock)!.Health.Verdict));
        Assert.Empty(WipeService.Queue); // asking is not erasing
    }

    [Fact]
    public async Task A_person_who_says_no_to_the_rights_is_asked_again_only_by_read_again()
    {
        if (OperatingSystem.IsMacOS())
        {
            return; // nothing is asked with rights there
        }

        using var data = new TestData();
        var dock = data.Connect("DOCK-1", bus: DiskBus.Usb);
        data.Health[dock.Id] = SampleData.HealthOf(SampleData.Disks[16].Id);
        SmartService.ReadForTests = _ => new HealthReport(); // the dock keeps silent without rights
        var questions = 0;
        Core.Wiping.ElevatedHelper.DeclineForTests = () =>
        {
            Interlocked.Increment(ref questions);
            return true;
        };
        await SmartService.RefreshAsync(dock);
        SmartService.AskWithRights();
        await TestData.Until(() => SmartService.IsDeclined && !SmartService.IsAskingWithRights, "the person said no");
        Assert.Equal((1, 0), (questions, data.Helpers));

        // nothing asks by itself again: not the next reading, not a disk that comes
        data.Connect("DOCK-2", bus: DiskBus.Usb);
        SmartService.ReadAll(isForced: true);
        await TestData.Until(() => SmartService.Of(data.Devices[1]) is not null, "the new disk is read");
        await Task.Delay(200);
        Assert.Equal(1, questions);

        // "Neu lesen" asks: no again, and the disk is read the usual way all the same, then yes
        SmartService.ReadForTests = _ => new HealthReport { Source = SmartSource.Ata, PowerOnHours = 7 }.Judge();
        var refused = await Assert.ThrowsAsync<BusinessException>(() => SmartService.RefreshAsync(dock));
        Assert.Contains("Administratorrechte", refused.Message, StringComparison.Ordinal);
        Assert.Equal(2, questions);
        Assert.Equal((false, 7L), (SmartService.Of(dock)!.WasAskedDirectly, SmartService.Of(dock)!.Health.PowerOnHours ?? 0));
        Core.Wiping.ElevatedHelper.DeclineForTests = null;
        await SmartService.RefreshAsync(dock);
        var reading = SmartService.Of(dock)!;
        Assert.Equal((true, SmartSource.Ata, 1, false), (reading.WasAskedDirectly, reading.Health.Source, data.Helpers, SmartService.IsDeclined));
    }

    [Fact]
    public async Task A_disk_that_hung_is_only_asked_again_when_the_person_wants_it()
    {
        using var data = new TestData();
        var (good, dock) = (data.Connect("GOOD"), data.Connect("DOCK", bus: DiskBus.Usb));
        data.Health[good.Id] = data.Health[dock.Id] = SampleData.HealthOf(SampleData.Disks[16].Id);
        var asked = CountQuestions(data);
        await SmartService.AskDirectlyAsync([good, dock]);
        Assert.Equal((1, 1), (asked[good.Id], asked[dock.Id]));

        // it hangs: what it told before stays, with its time
        var before = SmartService.Of(dock)!;
        data.Health[dock.Id] = new HealthReport { IsStuck = true };
        await SmartService.RefreshAsync(dock);
        Assert.Equal((2, true, before.Health.Values.Count, before.Read), (asked[dock.Id], SmartService.Of(dock)!.Health.IsStuck, SmartService.Of(dock)!.Health.Values.Count, SmartService.Of(dock)!.Read));

        SmartService.ReadAll(isForced: true); // what happens every five minutes
        await TestData.Until(() => asked[good.Id] == 2, "the other disk is asked");
        await Task.Delay(100);
        Assert.Equal(2, asked[dock.Id]);

        data.Health[dock.Id] = SampleData.HealthOf(SampleData.Disks[16].Id);
        await SmartService.RefreshAsync(dock);
        Assert.Equal((3, false), (asked[dock.Id], SmartService.Of(dock)!.Health.IsStuck));
    }

    [Fact]
    public async Task A_disk_that_hung_before_it_is_erased_is_left_in_peace()
    {
        using var data = new TestData();
        var device = data.Connect("DOCK", bus: DiskBus.Usb);
        data.Health[device.Id] = new HealthReport { IsStuck = true };
        var hidden = 0;
        var asked = CountQuestions(data, () => hidden++);
        await WipeService.AddAsync([device], new WipePlan(WipeMethodId.Zeros, Verification.Full));
        await TestData.Until(() => WipeService.History.Count == 1, "done");
        var job = WipeService.History[0];
        Assert.Equal((WipeState.Erased, 1, 0), (job.State, asked[device.Id], hidden));
        Assert.Equal((true, null, null), (job.HealthBefore!.IsStuck, job.HealthBefore.Hidden, job.HealthAfter));
        Assert.Equal("ließ sich nicht prüfen", Texts.Hidden(job.HealthBefore.Hidden));
    }

    [Fact]
    public async Task A_disk_that_hangs_while_it_is_erased_goes_on_without_its_temperature()
    {
        using var data = new TestData();
        SettingsService.Update(settings => settings with { RestAt = 50 });
        var device = data.Connect("HOT");
        using var isAsked = new ManualResetEventSlim();
        var asked = 0;
        HealthReport Answer() => Interlocked.Increment(ref asked) switch
        {
            2 => new HealthReport { Temperature = 61, PowerOnHours = 1 }.Judge(), // too hot: it rests
            3 => new HealthReport { IsStuck = true }, // and nobody will know when it has cooled down
            _ => new HealthReport { Temperature = 40, PowerOnHours = 1 }.Judge(),
        };
        ElevatedHelper.ServeForTests = pipe => WiperHost.Serve(pipe, () => [.. data.Devices], (disk, _) => data.Contents[disk.Id], _ =>
        {
            var health = Answer();
            if (health.IsStuck)
            {
                isAsked.Set();
            }

            return health;
        });
        data.Contents[device.Id].Before = (what, offset, _) =>
        {
            if (what == "write" && offset == 0)
            {
                isAsked.Wait(TimeSpan.FromSeconds(20));
                Thread.Sleep(1200); // time for another question, which must not come
            }
        };
        var usual = WiperHost.HealthEvery;
        WiperHost.HealthEvery = TimeSpan.FromMilliseconds(400);
        try
        {
            await WipeService.AddAsync([device], new WipePlan(WipeMethodId.Zeros, Verification.Full));
            await TestData.Until(() => WipeService.History.Count == 1, "done");
        }
        finally
        {
            WiperHost.HealthEvery = usual;
        }

        // before, hot, hanging – and once more when it has nothing else to do
        var job = WipeService.History[0];
        Assert.Equal((WipeState.Erased, 4, 40), (job.State, asked, job.HealthAfter!.Temperature));
    }

    // ---- Helpers ------------------------------------------------------------------------------------------------------------------------

    /// <summary>The head of the answer to INQUIRY: an ordinary disk.</summary>
    private static byte[] Disk => [0, 0x80, 6, 2, 31, 0, 0, 0];

    /// <summary>The helper of the test counts how often it asks a disk.</summary>
    private static System.Collections.Concurrent.ConcurrentDictionary<string, int> CountQuestions(TestData data, Action? onHidden = null)
    {
        var asked = new System.Collections.Concurrent.ConcurrentDictionary<string, int>();
        ElevatedHelper.ServeForTests = pipe => WiperHost.Serve(pipe, () => [.. data.Devices], (device, _) => data.Contents[device.Id], id =>
        {
            asked.AddOrUpdate(id, 1, (_, count) => count + 1);
            return data.Health[id];
        }, _ =>
        {
            onHidden?.Invoke();
            return new HiddenArea(HiddenState.None);
        });
        return asked;
    }

    private static byte[] Table(params (byte Id, byte Current, byte Worst, uint Raw)[] values) => Table([.. values.Select(value => (value.Id, value.Current, value.Worst, value.Raw, false))]);

    private static byte[] Table(params (byte Id, byte Current, byte Worst, uint Raw, bool IsPrefailure)[] values)
    {
        var table = new byte[512];
        for (var index = 0; index < values.Length; index++)
        {
            var entry = table.AsSpan(2 + index * 12);
            (entry[0], entry[1], entry[3], entry[4]) = (values[index].Id, (byte)(values[index].IsPrefailure ? 0x33 : 0x32), values[index].Current, values[index].Worst);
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
        /// <summary>The disk hangs at this question, counted from 1; 0: never.</summary>
        public int HangsAt { get; init; }

        /// <summary>How many questions went straight to the disk.</summary>
        public int Asked { get; private set; }

        public bool IsStuck { get; private set; }

        /// <summary>What the disk answers to a question straight to it.</summary>
        public Func<AtaQuestion, AtaAnswer?>? Direct { get; init; }

        public Func<byte[], byte[]?>? Sense { get; init; }

        public List<AtaQuestion> Questions { get; } = [];

        public AtaAnswer? AskAta(AtaQuestion question)
        {
            Questions.Add(question);
            return Hangs() ? null : Direct?.Invoke(question);
        }

        public byte[]? ReadSense(byte[] command)
        {
            Commands.Add(command);
            return Hangs() ? null : Sense?.Invoke(command);
        }

        public byte[]? Nvme { get; init; }

        public Dictionary<byte, byte[]> Ata { get; } = [];

        public Func<byte[], byte[]?>? Scsi { get; init; }

        public List<byte[]> Commands { get; } = [];

        public byte[]? ReadNvmeLog() => Nvme;

        public (bool PredictsFailure, byte[] Table)? ReadPrediction() => null;

        public byte[]? ReadAta(byte feature) => Hangs() ? null : Ata.GetValueOrDefault(feature);

        public byte[]? ReadScsi(byte[] command, int length)
        {
            Commands.Add(command);
            return Hangs() ? null : Scsi?.Invoke(command);
        }

        private bool Hangs() => IsStuck |= ++Asked == HangsAt;
    }
}
