using ThixShred.Core.Business;
using ThixShred.Core.Infrastructure;
using ThixShred.Core.Models;
using ThixShred.Core.Platform;
using ThixShred.Core.Wiping;

[assembly: CollectionBehavior(DisableTestParallelization = true)]

namespace ThixShred.Tests;

/// <summary>
/// The test process never sees the person's data folder (%LocalAppData%\ThixShred, ~/Library/Application Support/ThixShred) and never a real disk: from the moment the assembly loads – before any test,
/// also those without <see cref="TestData"/> – and between the tests the data folder is <see cref="Outside"/>, no disk is connected, and the helper process refuses to start.
/// </summary>
internal static class TestSandbox
{
    public static readonly string Outside = Path.Combine(Path.GetTempPath(), "thixshred-tests", "outside-" + Environment.ProcessId);

    [System.Runtime.CompilerServices.ModuleInitializer]
    internal static void Initialize()
    {
        Directory.CreateDirectory(Outside);
        Environment.SetEnvironmentVariable(AppPaths.DataDirectoryVariable, Outside);
        AppPaths.UseDirectoryForTests(Outside);
        DiskClaim.Scope = $"tests {Environment.ProcessId}";
        Close();
        AppDomain.CurrentDomain.ProcessExit += (_, _) =>
        {
            try
            {
                Directory.Delete(Outside, recursive: true);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
            }
        };
    }

    /// <summary>No disk, no helper process: a test brings its own.</summary>
    public static void Close()
    {
        DiskService.ListForTests = () => [];
        SmartService.ReadForTests = _ => new HealthReport();
        ElevatedHelper.ServeForTests = _ => throw new IOException("No test starts the real helper process.");
        ElevatedHelper.DeclineForTests = () => true; // and the window does not try by itself
    }
}

/// <summary>
/// Every test gets its own data folder, disks in memory and no machine policies. The helper "process" is a thread with the real <see cref="WiperHost"/>, the real pipe and the real protocol, but it only
/// knows the disks of the test. Nothing touches real disks, settings or the registry, no file is opened by the system (<see cref="FileSystemActions.ForTests"/>), and no address or folder opens
/// (<see cref="Ui.OpenExternalForTests"/>).
/// </summary>
internal sealed class TestData : IDisposable
{
    public TestData()
    {
        UiTestApp.BeginTest();
        Folder = Path.Combine(Path.GetTempPath(), "thixshred-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Folder);
        ShredStore.Close();
        AppPaths.UseDirectoryForTests(Folder);
        SettingsStore.Reset();
        WipeService.Reset();
        AccessPolicy.UsePolicyReaderForTests(name => Policies.Contains(name));
        Ui.OpenExternalForTests = path => Opened.Add(path); // never a real browser or folder
        FileSystemActions.ForTests = (action, path) => Actions.Add((action, path));
        ProcessRunner.ForTests = (_, _) => new ProcessResult(0, "", ""); // never the real diskutil or ioreg
        DiskService.Reset();
        DiskService.ListForTests = () => [.. Devices];
        SmartService.ReadForTests = id => Health.GetValueOrDefault(id) ?? new HealthReport();
        ElevatedHelper.DeclineForTests = null;
        ElevatedHelper.ServeForTests = pipe =>
        {
            Interlocked.Increment(ref _helpers);
            WiperHost.Serve(pipe, () => [.. Devices], (device, _) => Contents[device.Id], id => Health.GetValueOrDefault(id) ?? new HealthReport { PowerOnHours = 100, Temperature = 35 }.Judge(), id => Hidden.GetValueOrDefault(id) ?? new HiddenArea(HiddenState.None), Release);
        };
        DiskService.Refresh();
    }

    private int _helpers;

    public string Folder { get; }

    /// <summary>How often the helper process was started (one question for administrator rights each).</summary>
    public int Helpers => _helpers;

    /// <summary>The connected disks (add with <see cref="Connect"/>, take away with <see cref="Disconnect"/>).</summary>
    public List<DiskDevice> Devices { get; } = [];

    /// <summary>The bytes of every disk, by its id.</summary>
    public Dictionary<string, MemoryDisk> Contents { get; } = [];

    public Dictionary<string, HealthReport> Health { get; } = [];

    /// <summary>What a disk hides; nothing unless it stands here.</summary>
    public System.Collections.Concurrent.ConcurrentDictionary<string, HiddenArea> Hidden { get; } = new();

    /// <summary>The policies an administrator has set.</summary>
    public HashSet<string> Policies { get; } = [];

    /// <summary>What the system would have done (open, reveal, trash, delete) with which path.</summary>
    public List<(string Action, string Path)> Actions { get; } = [];

    /// <summary>The addresses and files that would have been opened.</summary>
    public List<string> Opened { get; } = [];

    /// <summary>The disks the helper took the write protection of Windows away from.</summary>
    public List<string> Released { get; } = [];

    private void Release(DiskDevice device)
    {
        lock (Devices)
        {
            var index = Devices.FindIndex(candidate => candidate.Id == device.Id);
            Devices[index] = Devices[index] with { IsHeldBack = false, IsReadOnly = false };
            Released.Add(device.Id);
        }
    }

    public DiskDevice Connect(string serial, int megabytes = 16, string model = "Testplatte", DiskBus bus = DiskBus.Sata, bool isSystem = false, string? mountPoint = null, bool? isSolidState = false,
        bool isHeldBack = false)
    {
        var number = Enumerable.Range(1, 200).First(candidate => Devices.All(disk => disk.Number != candidate));
        var device = new DiskDevice
        {
            Id = $@"\\.\PhysicalDrive{number}", Number = number, Model = model, Serial = serial, Size = megabytes * 1024L * 1024, Bus = bus, IsSystem = isSystem, IsSolidState = isSolidState,
            Volumes = mountPoint is null ? [] : [new DiskVolume(mountPoint, "Daten", "NTFS", megabytes * 1024L * 1024)], IsHeldBack = isHeldBack, IsReadOnly = isHeldBack,
            Port = new DiskPort(1, number, 0, 0),
        };
        Contents[device.Id] = new MemoryDisk(device.Size);
        lock (Devices)
        {
            Devices.Add(device);
        }

        DiskService.Refresh();
        return device;
    }

    public void Disconnect(DiskDevice device)
    {
        Devices.Remove(device);
        DiskService.Refresh();
    }

    /// <summary>Waits until something is so (the jobs run on threads of their own).</summary>
    public static async Task Until(Func<bool> isSo, string what, int seconds = 30)
    {
        for (var waited = 0; waited < seconds * 50; waited++)
        {
            if (isSo())
            {
                return;
            }

            await Task.Delay(20);
        }

        Assert.Fail($"Not so after {seconds} s: {what}");
    }

    public void Dispose()
    {
        try
        {
            UiTestApp.CloseWindows();
        }
        finally
        {
            Restore();
        }
    }

    private void Restore()
    {
        foreach (var disk in Contents.Values)
        {
            disk.Before = null;
        }

        WipeService.Reset();
        SmartService.Stop();
        SmartService.Reset();
        DiskService.Stop();
        SampleData.EndDemo();
        TestSandbox.Close();
        DiskService.Reset();
        ProcessRunner.ForTests = null;
        ShredStore.Close();
        Ui.OpenExternalForTests = null;
        FileSystemActions.ForTests = null;
        AccessPolicy.UsePolicyReaderForTests(null);
        SettingsStore.Reset();
        AppPaths.UseDirectoryForTests(TestSandbox.Outside); // never null: that is the person's folder
        AppClock.Pin(null);
        try
        {
            Directory.Delete(Folder, recursive: true);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
        }
    }
}
