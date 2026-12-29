using ThixShred.Core.Infrastructure;
using ThixShred.Core.Models;
using ThixShred.Core.Wiping;

namespace ThixShred.Core.Business;

/// <summary>
/// An invented rack of disks: forty to erase, the disk of the system and one that is protected. The snapshots and tests show it standing still (<see cref="Jobs"/>); "ThixShred --demo" erases it for
/// practice (<see cref="UseForDemo"/>): the disks are simulated, no real one is ever listed, opened or asked.
/// </summary>
internal static class SampleData
{
    public const string DemoArgument = "--demo";

    private const long Gigabyte = 1_000_000_000;

    /// <summary>The invented disk with a place that cannot be written.</summary>
    private const int DefectiveNumber = 9;

    /// <summary>ThixShred runs with simulated disks.</summary>
    public static bool IsDemo { get; private set; }

    private static readonly List<DiskDevice> Rack = Build();

    /// <summary>The disks as they are now: the demo can take the write protection of Windows away.</summary>
    public static IReadOnlyList<DiskDevice> Disks
    {
        get
        {
            lock (Rack)
            {
                return [.. Rack];
            }
        }
    }

    public static DiskDevice Protected => Disks[1];

    /// <summary>The demo: the simulated disks in place of the real ones, and a helper "process" inside the app that only knows them.</summary>
    public static void UseForDemo()
    {
        IsDemo = true;
        DiskService.ListForTests = () => Disks;
        SmartService.ReadForTests = HealthOf;
        ElevatedHelper.ServeForTests = pipe => WiperHost.Serve(pipe, () => Disks, (device, order) => new SimulatedDisk(device, order, SpeedOf(device), device.Number == DefectiveNumber ? 3 * Gigabyte / 4096 * 4096 : -1), HealthOf, HiddenOf, Release);
        if (SettingsService.Get().ProtectedDisks.Count == 0)
        {
            DiskService.Protect([Protected], true);
        }
    }

    /// <summary>The rack of the pictures: two disks came with "Sicher anschließen" of ThixRescue, Windows keeps them offline and read-only.</summary>
    public static IReadOnlyList<DiskDevice> PictureDisks => [.. Disks.Select((disk, index) => index is 38 or 39 ? disk with { IsHeldBack = true, IsReadOnly = true } : disk)];

    /// <summary>What the helper does to a disk Windows holds back, for the invented ones.</summary>
    private static void Release(DiskDevice device)
    {
        lock (Rack)
        {
            var index = Rack.FindIndex(disk => disk.Id == device.Id);
            Rack[index] = Rack[index] with { IsHeldBack = false, IsReadOnly = false };
        }
    }

    /// <summary>Tests: back to what they had.</summary>
    internal static void EndDemo() => IsDemo = false;

    /// <summary>The values of an invented disk, in the table its kind has: NVMe, SAS or SATA.</summary>
    public static HealthReport HealthOf(string id) => HealthOf(id, 0);

    /// <param name="hoursLater">How much longer the disk ran by then.</param>
    private static HealthReport HealthOf(string id, double hoursLater)
    {
        var device = Disks.First(disk => disk.Id == id);
        var plain = PlainHealthOf(id);
        plain = plain with { PowerOnHours = plain.PowerOnHours + (long)hoursLater };
        var hours = plain.PowerOnHours ?? 0;
        var temperature = plain.Temperature ?? 35;
        long moved = plain.ReallocatedSectors ?? 0, pending = plain.PendingSectors ?? 0;
        IReadOnlyList<SmartValue> values = device.Bus switch
        {
            DiskBus.Usb => [],
            DiskBus.Nvme =>
            [
                new(SmartId.NvmeWarning, 0), new(SmartId.NvmeTemperature, temperature), new(SmartId.NvmeSpare, 100, 100, null, 10), new(SmartId.NvmeSpareLimit, 10), new(SmartId.NvmeUsed, plain.WearPercent ?? 0),
                new(SmartId.NvmeRead, hours * 2_600_000_000), new(SmartId.NvmeWritten, hours * 1_900_000_000), new(SmartId.NvmeReadCommands, hours * 41_000), new(SmartId.NvmeWriteCommands, hours * 28_500),
                new(SmartId.NvmeBusyMinutes, hours * 4), new(SmartId.NvmePowerCycles, 214 + device.Number), new(SmartId.NvmePowerOnHours, hours), new(SmartId.NvmeUnsafeShutdowns, 9), new(SmartId.NvmeMediaErrors, 0),
                new(SmartId.NvmeErrorEntries, 3),
            ],
            DiskBus.Sas =>
            [
                new(SmartId.ScsiTemperature, temperature), new(SmartId.ScsiTemperatureLimit, 60), new(SmartId.ScsiPowerOnHours, hours), new(SmartId.ScsiStartStops, 118 + device.Number), new(SmartId.ScsiGrownDefects, moved),
                new(SmartId.ScsiReadCorrected, 4_811 + device.Number * 37), new(SmartId.ScsiRead, hours * 88_000_000_000), new(SmartId.ScsiReadUncorrected, pending), new(SmartId.ScsiWriteCorrected, 12),
                new(SmartId.ScsiWritten, hours * 31_000_000_000), new(SmartId.ScsiWriteUncorrected, 0), new(SmartId.ScsiVerifyUncorrected, 0),
            ],
            _ =>
            [
                new(1, 0, 200, 200, 51, true), new(3, 4_425, 178, 173, 21, true), new(4, 96 + device.Number, 100, 100, 0), new(SmartId.Reallocated, moved, moved > 0 ? 184 : 200, moved > 0 ? 184 : 200, 140, true), new(7, 0, 200, 200, 0),
                new(SmartId.PowerOnHours, hours, (int)Math.Max(1, 100 - hours / 730), (int)Math.Max(1, 100 - hours / 730), 0), new(10, 0, 100, 253, 0), new(12, 88 + device.Number, 100, 100, 0), new(192, 61, 200, 200, 0),
                new(193, 2_140 + device.Number * 11, 200, 200, 0), new(SmartId.Temperature, temperature, 150 - temperature, 102, 0), new(196, moved > 0 ? 5 : 0, 200, 200, 0), new(SmartId.Pending, pending, 200, 200, 0),
                new(SmartId.Uncorrectable, 0, 100, 253, 0), new(199, 0, 200, 200, 0), new(200, 0, 100, 253, 0),
            ],
        };
        return device.Bus == DiskBus.Usb ? new HealthReport()
            : plain with { Values = values, Source = device.Bus switch { DiskBus.Nvme => SmartSource.Nvme, DiskBus.Sas => SmartSource.Scsi, _ => SmartSource.Ata } };
    }

    private static HealthReport PlainHealthOf(string id)
    {
        var device = Disks.First(disk => disk.Id == id);
        return new HealthReport
        {
            PowerOnHours = 18_400 + device.Number * 731,
            Temperature = (device.IsSolidState == true ? 36 : 39) + device.Number * 7 % 11,
            ReallocatedSectors = device.Bus == DiskBus.Nvme ? null : device.Number == DefectiveNumber ? 112 : 0,
            PendingSectors = device.Bus == DiskBus.Nvme ? null : device.Number == DefectiveNumber ? 8 : 0,
            UncorrectableSectors = 0,
            WearPercent = device.IsSolidState == true ? 6 + device.Number % 9 : null,
        }.Judge();
    }

    internal static Party Performer => new("Berger IT-Service", T("Lindenstraße 12, 50674 Köln", "12 Linden Street, 50674 Cologne"), "Anna Berger", "+49 221 5550123");

    internal static Party Customer => new(T("Stadtwerke Musterstadt", "Musterstadt Utilities"), T("Am Hafen 3, 12345 Musterstadt", "3 Harbour Road, 12345 Musterstadt"), "Jonas Weber", "+49 30 5550177");

    internal static IReadOnlyList<HostFact> Host { get; } =
    [
        new(HostPart.OperatingSystem, "Microsoft Windows 10.0.26300"), new(HostPart.SystemManufacturer, "Supermicro"), new(HostPart.SystemProduct, "SYS-540A-TR"), new(HostPart.SystemVersion, "0123456789"),
        new(HostPart.SystemSerial, "S412987X1A05512"), new(HostPart.SystemUuid, "3A5B7C1D-4E2F-4A60-9B8C-7D6E5F4A3B2C"), new(HostPart.BiosVendor, "American Megatrends International"), new(HostPart.BiosVersion, "1.4a"),
        new(HostPart.BiosDate, "09/12/2025"), new(HostPart.BoardManufacturer, "Supermicro"), new(HostPart.BoardProduct, "X12SPA-TF"), new(HostPart.BoardVersion, "1.02"), new(HostPart.BoardSerial, "ZM21AS600417"),
        new(HostPart.ChassisManufacturer, "Supermicro"), new(HostPart.ChassisType, "17"), new(HostPart.ChassisSerial, "C7470LK10N50212"), new(HostPart.ProcessorManufacturer, "Intel(R) Corporation"),
        new(HostPart.ProcessorName, "Intel(R) Xeon(R) W-3345 CPU @ 3.00GHz"), new(HostPart.ProcessorFamily, "Intel64 Family 6 Model 106 Stepping 6, GenuineIntel"), new(HostPart.ProcessorSpeed, "3000"),
    ];

    /// <summary>The queue in the middle of the work: some are done, one has a defect, most are running, the rest waits.</summary>
    public static IReadOnlyList<(WipeJob Job, WipeLive Live)> Jobs()
    {
        var now = AppClock.UtcNow;
        var samples = new List<(WipeJob, WipeLive)>();
        foreach (var device in Disks.Skip(2))
        {
            var index = device.Number - 2;
            var method = device.Bus == DiskBus.Nvme ? WipeMethodId.Firmware : index % 2 == 0 ? WipeMethodId.Zeros : WipeMethodId.Dod;
            var speed = SpeedOf(device);
            var job = new WipeJob
            {
                Id = new Guid(device.Number, 0x5348, 0x5244, 1, 2, 3, 4, 5, 6, 7, 8), DiskId = device.Id, Model = device.Model, Serial = device.Serial, Size = device.Size, Bus = device.Bus,
                IsSolidState = device.IsSolidState, Contents = string.Join(", ", device.Volumes.Select(volume => $"{volume.MountPoint} {volume.Label}".Trim())), HealthBefore = HealthOf(device.Id) with { Hidden = HiddenOf(device.Id) }, Method = method,
                Verification = Verification.Sample, Seed = new string('5', 64), Created = now.AddHours(-9), Started = now.AddHours(-9), Operator = "Anna Berger", Performer = Performer, Customer = Customer, Host = Host,
                Note = "Auftrag 2026-118", Computer = AppInfo.MachineName, Version = AppInfo.Version,
            };
            if (index < 7 || device.Bus == DiskBus.Nvme)
            {
                var hours = device.Bus == DiskBus.Nvme ? 8.9 : 0.4 + index * 0.3;
                var bytes = device.Bus == DiskBus.Nvme ? 0 : device.Size * job.PassCount + device.Size / 10;
                var average = speed * 0.78;
                var isBad = device.Number == DefectiveNumber - 1;
                samples.Add((job with
                {
                    CertificatePath = $@"C:\Users\Anna\Documents\{AppInfo.ProductName}\{device.Serial}.pdf",
                    State = isBad ? WipeState.Incomplete : WipeState.Erased, Finished = now.AddHours(-hours), Started = now.AddHours(-hours).AddSeconds(-(bytes > 0 ? bytes / average : 74)),
                    Fraction = 1, Processed = bytes, ActiveSeconds = bytes > 0 ? bytes / average : 74, Compared = bytes > 0 ? device.Size / 10 : 8_192_000, Curve = CurveOf(device, speed, 1), Heat = HeatOf(device),
                    Phase = WipePhase.Verify, Unwritten = isBad ? [new ByteRange(1_873_741_824, 24_576), new ByteRange(2_147_614_720, 4096)] : [], HealthAfter = HealthOf(device.Id, bytes > 0 ? bytes / average / 3600 : 0),
                    Passes = method == WipeMethodId.Firmware
                        ? [new PassRecord(WipePhase.Firmware, 1, "", device.Size, 74)]
                        : [.. WipeMethods.Passes(method).Select((pass, number) => new PassRecord(WipePhase.Write, number + 1, pass.Name, device.Size, device.Size / average)), new PassRecord(WipePhase.Verify, 1, "", device.Size / 10, device.Size / average / 10)],
                }, new WipeLive()));
            }
            else if (index < 31)
            {
                var total = device.Size * job.PassCount + device.Size / 10;
                var fraction = 0.18 + index * 37 % 61 / 100.0;
                var done = (long)(total * fraction);
                var pass = (int)Math.Min(job.PassCount - 1, done / device.Size);
                var current = SpeedAt(device, speed, Math.Min(1, (double)(done - pass * device.Size) / device.Size));
                var isPaused = index == 12;
                var isHot = index == 17;
                samples.Add((job with
                {
                    State = isPaused ? WipeState.Paused : WipeState.Running, Pass = pass, Offset = Math.Min(device.Size, done - pass * device.Size), Fraction = fraction, Processed = done,
                    ActiveSeconds = done / (speed * 0.8), Curve = CurveOf(device, speed, fraction),
                }, new WipeLive
                {
                    Speed = isPaused || isHot ? 0 : current, RemainingSeconds = (total - done) / (speed * 0.76), Temperature = isHot ? 61 : HealthOf(device.Id).Temperature, IsTooHot = isHot,
                }));
            }
            else
            {
                samples.Add((job with { State = WipeState.Waiting, Started = null }, new WipeLive()));
            }
        }

        // what works stands above what waits, what is done below
        return [.. samples.OrderBy(sample => sample.Item1.IsActive ? 0 : sample.Item1.State == WipeState.Waiting ? 1 : 2)];
    }

    /// <summary>No invented disk hides anything; SAS and NVMe disks cannot.</summary>
    private static HiddenArea HiddenOf(string id) => new(Disks.First(disk => disk.Id == id).Bus switch { DiskBus.Sata => HiddenState.None, DiskBus.Usb => HiddenState.Unknown, _ => HiddenState.NotApplicable });

    private static float[] HeatOf(DiskDevice device)
    {
        var top = PlainHealthOf(device.Id).Temperature ?? 40;
        return [.. Enumerable.Range(0, WipeJob.CurvePoints).Select(point => (float)(top - 12 * Math.Exp(-point / 9.0) + Math.Round(Math.Sin(point / 11.0))))];
    }

    private static float[] CurveOf(DiskDevice device, double speed, double fraction)
    {
        var random = new Random(device.Number);
        var passes = device.Bus == DiskBus.Nvme ? 1 : device.Number % 2 == 0 ? 1.1 : 3.1;
        return [.. Enumerable.Range(0, WipeJob.CurvePoints).Select(point => (double)point / WipeJob.CurvePoints)
            .Select(place => place > fraction ? 0f : (float)(SpeedAt(device, speed, place * passes % 1) * (0.97 + random.NextDouble() * 0.06)))];
    }

    private static double SpeedAt(DiskDevice device, double speed, double place) => device.IsSolidState == true ? speed : speed * DiskZones.SpeedAt(place);

    private static double SpeedOf(DiskDevice device) => 1e6 * (device.Bus switch
    {
        DiskBus.Nvme => 1450,
        DiskBus.Usb => 34,
        _ when device.IsSolidState == true => 430,
        _ => device.Size > 8000 * Gigabyte ? 258 : device.Size > 4100 * Gigabyte ? 224 : 168 + device.Number % 7,
    });

    private static List<DiskDevice> Build()
    {
        var disks = new List<DiskDevice>();
        // the ports as a server with a SATA controller on the board and two SAS controllers would count them; USB sticks and NVMe SSDs are a controller of their own each
        var places = new Dictionary<int, int>();
        DiskPort Next(int controller, bool isPort)
        {
            var place = places[controller] = places.GetValueOrDefault(controller, -1) + 1;
            return isPort ? new DiskPort(controller, place, 0, 0) : new DiskPort(controller, 0, place, 0);
        }

        void Add(string model, string serial, long size, DiskBus bus, bool isSolidState, bool isSystem = false, params DiskVolume[] volumes) => disks.Add(new DiskDevice
        {
            Id = OperatingSystem.IsMacOS() ? $"/dev/disk{disks.Count}" : OperatingSystem.IsLinux() ? $"/dev/sd{(char)('a' + disks.Count)}" : $@"\\.\PhysicalDrive{disks.Count}", Number = disks.Count, Model = model, Serial = serial, Size = size, SectorSize = 512, Bus = bus,
            IsRemovable = bus == DiskBus.Usb, IsSolidState = isSolidState, IsSystem = isSystem, Volumes = volumes,
            Port = bus is DiskBus.Nvme or DiskBus.Usb ? new DiskPort(10 + disks.Count, 0, 0, 0) : model.StartsWith("ST4000", StringComparison.Ordinal) || model.StartsWith("WDC WD40", StringComparison.Ordinal) ? Next(2, false)
                : model.StartsWith("HGST", StringComparison.Ordinal) || model.StartsWith("TOSHIBA", StringComparison.Ordinal) ? Next(3, false) : Next(1, true),
        });

        Add("Samsung SSD 990 PRO 2TB", "S7DNNJ0X104583K", 2_000_398_934_016, DiskBus.Nvme, true, true, new DiskVolume("C:", "Windows", "NTFS", 1_999 * Gigabyte));
        Add("WDC WD80EFZZ-68BTXN0", "WD-CA1KJ20K", 8_001_563_222_016, DiskBus.Sata, false, false, new DiskVolume("D:", "Daten", "NTFS", 8_001 * Gigabyte));
        for (var index = 0; index < 12; index++)
        {
            Add("ST4000NM0035-1V4107", $"ZC1{(char)('A' + index)}{4410 + index * 137}", 4_000_787_030_016, DiskBus.Sas, false, false, index == 3 ? [new DiskVolume("F:", "Backup 2023", "NTFS", 4_000 * Gigabyte)] : []);
        }

        for (var index = 0; index < 8; index++)
        {
            Add("WDC WD40EFRX-68N32N0", $"WD-WCC7K{index + 1}{(char)('H' + index)}{2301 + index * 91}", 4_000_787_030_016, DiskBus.Sata, false);
        }

        for (var index = 0; index < 8; index++)
        {
            Add("HGST HUS726T6TALE6L4", $"V8G{(char)('K' + index)}{7102 + index * 53}", 6_001_175_126_016, DiskBus.Sata, false);
        }

        for (var index = 0; index < 4; index++)
        {
            Add("TOSHIBA MG08ACA16TE", $"X0{index + 2}A04{31 + index}FVGG", 16_000_900_661_248, DiskBus.Sata, false);
        }

        for (var index = 0; index < 3; index++)
        {
            Add("Samsung SSD 870 EVO 500GB", $"S62BNX0R{510_233 + index * 17}T", 500_107_862_016, DiskBus.Sata, true, false, index == 0 ? [new DiskVolume("G:", "Fotos", "NTFS", 500 * Gigabyte)] : []);
        }

        for (var index = 0; index < 2; index++)
        {
            Add("INTEL SSDSC2KB480G8", $"BTYF94{index + 2}108WP480BGN", 480_103_981_056, DiskBus.Sata, true);
        }

        for (var index = 0; index < 2; index++)
        {
            Add("KIOXIA KXG60ZNV512G", $"Y0PF{index + 1}01FTYSQ", 512_110_190_592, DiskBus.Nvme, true);
        }

        Add("SanDisk Ultra", "4C530001230715118394", 61_530_439_680, DiskBus.Usb, true, false, new DiskVolume("H:", "STICK", "exFAT", 61 * Gigabyte));
        return disks;
    }
}
