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
