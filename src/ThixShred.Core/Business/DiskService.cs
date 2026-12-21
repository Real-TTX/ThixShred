using ThixShred.Core.Infrastructure;
using ThixShred.Core.Infrastructure.Disks;
using ThixShred.Core.Models;

namespace ThixShred.Core.Business;

/// <summary>
/// The disks that are connected right now – a watcher asks the system every few seconds –, and which of them may be erased. The rules are here and nowhere else: the pages ask <see cref="WhyNot"/>, the
/// queue asks it again before it takes a disk, and the helper process looks at the system disk once more by itself.
/// </summary>
public static class DiskService
{
    private static readonly TimeSpan WatchEvery = TimeSpan.FromSeconds(3);

    private static readonly object Gate = new();
    private static IReadOnlyList<DiskDevice> _connected = [];
    private static string _signature = "";
    private static CancellationTokenSource? _stop;

    /// <summary>A disk came or went, or its protection changed (any thread).</summary>
    public static event EventHandler? Changed;

    /// <summary>Tests, the demo and the snapshots: the connected disks instead of the system's.</summary>
    internal static Func<IReadOnlyList<DiskDevice>>? ListForTests { get; set; }

    public static IReadOnlyList<DiskDevice> Connected => _connected;

    public static bool IsProtected(DiskDevice device) => SettingsService.Get().ProtectedDisks.Contains(device.Key);

    /// <summary>Protects disks from being chosen, or takes the protection away. A disk in the queue cannot be protected: it would be erased all the same.</summary>
    public static void Protect(IReadOnlyCollection<DiskDevice> devices, bool isProtected)
    {
        if (isProtected && devices.FirstOrDefault(device => WipeService.OpenJobOf(device) is not null) is { } busy)
        {
            throw new BusinessException(F("„{0}“ ist in der Warteschlange. Nimm die Platte dort heraus, bevor du sie schützt.", "“{0}” is in the queue. Take the disk out of it before you protect it.", busy.Model));
        }

        var keys = devices.Select(device => device.Key).ToHashSet();
        SettingsService.Update(settings => settings with { ProtectedDisks = [.. settings.ProtectedDisks.Where(key => !keys.Contains(key)), .. isProtected ? keys : []] });
        Changed?.Invoke(null, EventArgs.Empty);
    }

    /// <summary>Why this disk cannot be erased; null: it can.</summary>
    public static string? WhyNot(DiskDevice device)
    {
        if (AccessPolicy.IsWipingDisabled)
        {
            return T("Das Löschen wurde von einem Administrator gesperrt.", "Erasing has been blocked by an administrator.");
        }

        if (device.IsSystem)
        {
            return OperatingSystem.IsMacOS()
                ? T("Das laufende System braucht diese Platte (macOS, dein Benutzerordner oder ThixShred selbst). Sie wird nie gelöscht.",
                    "The running system needs this disk (macOS, your user folder or ThixShred itself). It is never erased.")
                : T("Das laufende System braucht diese Platte (Windows, die Startpartition, eine Auslagerungsdatei, dein Benutzerordner oder ThixShred selbst). Sie wird nie gelöscht.",
                    "The running system needs this disk (Windows, the boot partition, a page file, your user folder or ThixShred itself). It is never erased.");
        }

        if (IsProtected(device))
        {
            return T("Du hast diese Platte geschützt.", "You protected this disk.");
        }

        if (device.IsHeldBack)
        {
            return T("Windows hält diese Platte zurück und lässt nichts darauf schreiben. Das kommt von „Sicher anschließen“ in ThixRescue oder von Windows Server. „Schreibschutz aufheben“ gibt sie frei.",
                "Windows holds this disk back and lets nothing be written to it. That comes from “Connect safely” in ThixRescue or from Windows Server. “Remove write protection” releases it.");
        }

        if (device.IsReadOnly)
        {
            return T("Die Platte selbst ist schreibgeschützt, zum Beispiel über einen Schalter an der Karte oder am Dock. Das kann kein Programm aufheben.",
                "The disk itself is write-protected, for example by a switch on the card or the dock. No program can change that.");
        }

        return WipeService.OpenJobOf(device) is null ? null : T("Die Platte ist schon in der Warteschlange.", "The disk is in the queue already.");
    }

    /// <summary>The disk can be asked to erase itself (NVMe Sanitize, from Windows 11 on).</summary>
    public static bool CanEraseItself(DiskDevice device) => device.Bus == DiskBus.Nvme && (ListForTests is not null || (OperatingSystem.IsWindows() && Environment.OSVersion.Version.Build >= WindowsNative.FirstBuildWithSanitize));

    /// <summary>Asks the system now (and raises <see cref="Changed"/> when something is different).</summary>
    public static void Refresh()
    {
        IReadOnlyList<DiskDevice> devices;
        try
        {
            devices = (ListForTests ?? SystemDisks.List)();
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or System.Xml.XmlException or System.ComponentModel.Win32Exception)
        {
            Log.Warning($"The disks could not be listed: {exception.Message}");
            return;
        }

        var signature = string.Join("\n", devices.Select(device => $"{device.Id};{device.Key};{device.MountPoints};{device.IsSystem};{device.IsReadOnly};{device.IsHeldBack};{device.Slot}"));
        lock (Gate)
        {
            if (signature == _signature)
            {
                return;
            }

            _signature = signature;
            _connected = devices;
        }

        WipeService.OnDisksChanged();
        Changed?.Invoke(null, EventArgs.Empty);
    }

    /// <summary>Starts the watcher.</summary>
    public static void Start()
    {
        _stop ??= new CancellationTokenSource();
        var token = _stop.Token;
        _ = Task.Run(async () =>
        {
            while (!token.IsCancellationRequested)
            {
                Refresh();
                await Task.Delay(WatchEvery, token).ContinueWith(_ => { }, TaskScheduler.Default);
            }
        }, token);
    }

    public static void Stop()
    {
        _stop?.Cancel();
        _stop = null;
    }

    /// <summary>Tests: nothing is connected.</summary>
    internal static void Reset()
    {
        lock (Gate)
        {
            _connected = [];
            _signature = "";
        }
    }
}
