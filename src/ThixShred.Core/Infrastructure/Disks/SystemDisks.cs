using System.Text.RegularExpressions;
using ThixShred.Core.Models;
using ThixShred.Core.Wiping;

namespace ThixShred.Core.Infrastructure.Disks;

/// <summary>The disks of this computer, whatever the system: list them (no rights needed), ask their SMART values, and – only in the helper process – open one to erase it.</summary>
internal static partial class SystemDisks
{
    public static IReadOnlyList<DiskDevice> List()
    {
        if (OperatingSystem.IsWindows())
        {
            return WindowsDisks.List();
        }

        return OperatingSystem.IsMacOS() ? MacDisks.List() : OperatingSystem.IsLinux() ? LinuxWiping.List() : [];
    }

    /// <summary>Opens a disk to erase it: from here on its contents are gone. Only <see cref="WiperHost"/> calls it, after its own checks.</summary>
    public static IWipeDisk OpenForWiping(DiskDevice device)
    {
        if (device.IsSystem || !(OperatingSystem.IsLinux() ? LinuxDisks.IsDevice(device.Id) : (OperatingSystem.IsWindows() ? WindowsDevice() : MacDevice()).IsMatch(device.Id)))
        {
            throw new WipeRefusedException(WipeProblem.Refused, $"{device.Id} is never erased.");
        }

        if (OperatingSystem.IsWindows())
        {
            return WindowsDisks.OpenForWiping(device);
        }

        return OperatingSystem.IsMacOS() ? MacDisks.OpenForWiping(device) : OperatingSystem.IsLinux() ? LinuxWiping.OpenForWiping(device) : throw new PlatformNotSupportedException();
    }

    /// <summary>Takes the write protection of Windows away from a disk. Only <see cref="WiperHost"/> calls it, after its own checks.</summary>
    public static void Release(DiskDevice device)
    {
        if (device.IsSystem || !OperatingSystem.IsWindows() || !WindowsDevice().IsMatch(device.Id))
        {
            throw new WipeRefusedException(WipeProblem.Refused, $"{device.Id} is not released.");
        }

        WindowsDisks.Release(device);
    }

    /// <param name="mayAskDirectly">This process has administrator rights: the disk itself is asked, which also reaches SATA disks in a dock and SAS disks.</param>
    public static HealthReport ReadHealth(string id, bool mayAskDirectly)
    {
        if (OperatingSystem.IsWindows())
        {
            return WindowsHealth.Read(id, mayAskDirectly);
        }

        return OperatingSystem.IsMacOS() ? MacDisks.ReadHealth(id) : OperatingSystem.IsLinux() ? LinuxWiping.ReadHealth(id, mayAskDirectly) : new HealthReport();
    }

    /// <summary>The areas the disk hides from the system. macOS passes such questions on to no disk.</summary>
    public static HiddenArea ReadHidden(string id) => OperatingSystem.IsWindows() ? WindowsHealth.ReadHidden(id) : OperatingSystem.IsLinux() ? LinuxWiping.ReadHidden(id) : new HiddenArea(HiddenState.Unknown);

    [GeneratedRegex(@"^\\\\\.\\PhysicalDrive\d{1,3}$", RegexOptions.IgnoreCase)]
    private static partial Regex WindowsDevice();

    [GeneratedRegex(@"^/dev/disk\d{1,3}$")]
    private static partial Regex MacDevice();
}
