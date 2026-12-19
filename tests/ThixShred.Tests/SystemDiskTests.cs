using ThixShred.Core.Infrastructure.Disks;
using ThixShred.Core.Models;

namespace ThixShred.Tests;

/// <summary>What Windows and macOS tell of their disks: the SMART values, the serial numbers, and above all which disks the running system needs. Nothing here opens a disk.</summary>
public sealed class SystemDiskTests
{
    private const string Head = """<?xml version="1.0" encoding="UTF-8"?><plist version="1.0">""";

    [Fact]
    public void Smart_values_become_a_verdict()
    {
        var table = new byte[512];
        void Set(int index, byte id, uint raw)
        {
            table[2 + index * 12] = id;
            BitConverter.TryWriteBytes(table.AsSpan(2 + index * 12 + 5), raw);
        }

        Set(0, 9, 21_400);
        Set(1, 194, 0x0015_0022); // the maximum in the high part
        Set(2, 5, 0);
        Set(3, 197, 0);
        if (OperatingSystem.IsWindows())
        {
            Assert.Equal("WD-WCC7K1AB23CD", WindowsDisks.SerialOf("2020202057202d4443573743314b424133324443"));
            Assert.Equal("S6PTNZ0R415098", WindowsDisks.SerialOf(" S6PTNZ0R415098. "));
        }

        var good = SmartReader.ParseAta(false, table, null)!.Judge();
        Assert.Equal((DiskHealth.Good, 21_400L, 34), (good.Verdict, good.PowerOnHours, good.Temperature));
        Set(3, 197, 3);
        Assert.Equal(DiskHealth.Watch, SmartReader.ParseAta(false, table, null)!.Judge().Verdict);
        Set(3, 197, 148);
        Assert.Equal(DiskHealth.Bad, SmartReader.ParseAta(false, table, null)!.Judge().Verdict);
        Assert.Null(SmartReader.ParseAta(false, new byte[512], null));

        var log = new byte[512];
        (log[1], log[2], log[5]) = (0x3B, 0x01, 12); // 315 K, 12 % used
        log[128] = 200;
        var nvme = SmartReader.ParseNvme(log).Judge();
        Assert.Equal((DiskHealth.Good, 42, 12, 200L), (nvme.Verdict, nvme.Temperature, nvme.WearPercent, nvme.PowerOnHours));
        log[0] = 0x04;
        Assert.Equal(DiskHealth.Bad, SmartReader.ParseNvme(log).Judge().Verdict);
        Assert.Equal(DiskHealth.Unknown, new HealthReport().Judge().Verdict);
    }

    [Fact]
    public void A_mac_knows_the_disk_it_runs_from_behind_its_apfs_container()
    {
        // macOS was started from an external SSD (disk4, SATA in a dock): nothing but the physical store of the container says so
        var disks = ListMac(answersRoot: true);
        Assert.Equal(["/dev/disk4"], disks.Where(disk => disk.IsSystem).Select(disk => disk.Id));
        var other = disks.Single(disk => disk.Id == "/dev/disk6");
        Assert.Equal(("WD-WCC7K1AB23CD", 4096, DiskBus.Usb, false, true), (other.Serial, other.SectorSize, other.Bus, other.IsSolidState, other.IsReadOnly));
        Assert.Equal(DiskHealth.Good, WithMac(true, () => MacDisks.ReadHealth(other.Id)).Verdict);
    }

    [Fact]
    public void When_a_mac_does_not_tell_its_system_disk_every_built_in_one_is_untouchable() =>
        Assert.Equal(["/dev/disk0"], ListMac(answersRoot: false).Where(disk => disk.IsSystem).Select(disk => disk.Id));

    [Fact]
    public void The_system_disk_and_anything_that_is_no_disk_are_never_opened()
    {
        var name = OperatingSystem.IsMacOS() ? "/dev/disk9" : @"\\.\PhysicalDrive9";
        foreach (var device in new[]
                 {
                     new DiskDevice { Id = name, IsSystem = true }, new DiskDevice { Id = Path.GetTempFileName() }, new DiskDevice { Id = @"\\.\C:" }, new DiskDevice { Id = "/dev/disk0s1" }, new DiskDevice { Id = "" },
                 })
        {
            Assert.Equal(WipeProblem.Refused, Assert.Throws<Core.Wiping.WipeRefusedException>(() => SystemDisks.OpenForWiping(device)).Problem);
        }
    }

    [Fact]
    public void Windows_knows_its_own_disk()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        // only asks, without any rights: the disk of Windows and the one it starts from are among those that are never erased
        var disks = WindowsDisks.List();
        Assert.Contains(disks, disk => disk.IsSystem);
        Assert.All(disks.Where(disk => disk.Volumes.Any(volume => volume.MountPoint == Path.GetPathRoot(Environment.SystemDirectory)!.TrimEnd('\\'))), disk => Assert.True(disk.IsSystem));
        if (WindowsNative.DiskOfBootPartition() is { } boot)
        {
            Assert.True(disks.Single(disk => disk.Number == boot).IsSystem);
        }
    }

    private static List<DiskDevice> ListMac(bool answersRoot) => WithMac(answersRoot, MacDisks.List);

    private static TResult WithMac<TResult>(bool answersRoot, Func<TResult> ask)
    {
        static string Whole(string name, long size) => $"<dict><key>DeviceIdentifier</key><string>{name}</string><key>Size</key><integer>{size}</integer></dict>";
        static string Info(string bus, string model, long size, int block, bool isInternal, bool isSolid, bool isWritable) =>
            Head + $"<dict><key>BusProtocol</key><string>{bus}</string><key>MediaName</key><string>{model}</string><key>TotalSize</key><integer>{size}</integer><key>DeviceBlockSize</key><integer>{block}</integer>"
                 + $"<key>SMARTStatus</key><string>Verified</string><key>Internal</key><{(isInternal ? "true" : "false")}/><key>SolidState</key><{(isSolid ? "true" : "false")}/><key>WritableMedia</key><{(isWritable ? "true" : "false")}/></dict></plist>";
        MacDisks.DiskutilForTests = arguments => arguments switch
        {
            ["list", ..] => Head + $"<dict><key>AllDisksAndPartitions</key><array>{Whole("disk0", 1_000_000_000_000)}{Whole("disk4", 2_000_000_000_000)}{Whole("disk6", 4_000_787_030_016)}</array></dict></plist>",
            ["info", _, "disk0"] => Info("SATA", "APPLE HDD", 1_000_000_000_000, 512, true, false, true),
            ["info", _, "disk4"] => Info("USB", "Samsung T7", 2_000_000_000_000, 512, false, true, true),
            ["info", _, "disk6"] => Info("USB", "WDC WD40EFRX", 4_000_787_030_016, 4096, false, false, false),
            ["info", _, "/"] when answersRoot => Head + "<dict><key>ParentWholeDisk</key><string>disk5</string><key>APFSPhysicalStores</key><array><dict><key>APFSPhysicalStore</key><string>disk4s2</string></dict></array></dict></plist>",
            ["ioreg"] => Head + "<array><dict><key>Device Characteristics</key><dict><key>Serial Number</key><string> WD-WCC7K1AB23CD</string></dict><key>IORegistryEntryChildren</key><array><dict><key>IORegistryEntryChildren</key><array><dict><key>Whole</key><true/><key>BSD Name</key><string>disk6</string></dict></array></dict></array></dict></array></plist>",
            _ => null,
        };
        try
        {
            return ask();
        }
        finally
        {
            MacDisks.DiskutilForTests = null;
        }
    }
}
