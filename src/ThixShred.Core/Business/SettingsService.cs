using ThixShred.Core.Infrastructure;
using ThixShred.Core.Models;

namespace ThixShred.Core.Business;

/// <summary>
/// Reading and changing the settings of this computer. Every change is checked here (values, policy) before it is
/// saved; the UI only offers. <see cref="Changed"/> tells the app (theme, drives, tray) what is new.
/// </summary>
public static class SettingsService
{
    /// <summary>Raised after every saved change (any thread).</summary>
    public static event EventHandler<AppSettings>? Changed;

    public static AppSettings Get() => SettingsStore.Read();

    /// <summary>Changes the settings.</summary>
    public static AppSettings Update(Func<AppSettings, AppSettings> change)
    {
        AccessPolicy.EnsureConfigurationEditable();
        var current = SettingsStore.Read();
        var next = change(current);
        Validate(next);
        return Save(_ => next);
    }

    private static readonly HashSet<string> WindowModes = new(StringComparer.Ordinal) { "Normal", "Maximized", "FullScreen" };

    /// <summary>Things the app remembers by itself (window place, size and mode, menu): no configuration lock.</summary>
    public static AppSettings Remember(Func<AppSettings, AppSettings> change)
    {
        var current = SettingsStore.Read();
        var next = change(current);
        return Save(_ => current with
        {
            WindowWidth = Math.Clamp(next.WindowWidth, 720, 4000),
            WindowHeight = Math.Clamp(next.WindowHeight, 480, 3000),
            WindowX = next.WindowX,
            WindowY = next.WindowY,
            WindowMode = WindowModes.Contains(next.WindowMode) ? next.WindowMode : "Normal",
            IsSidebarCollapsed = next.IsSidebarCollapsed,
            ShowsTiles = next.ShowsTiles,
        });
    }

    /// <summary>The connection to MatCloud (only <see cref="CloudService"/>).</summary>
    internal static AppSettings UpdateCloud(Func<CloudSettings, CloudSettings> change) => Save(settings => settings with { Cloud = change(settings.Cloud) });

    /// <summary>The method chosen last: no configuration lock.</summary>
    internal static AppSettings RememberPlan(WipePlan plan) => Save(settings => settings with { Method = plan.Method, Verification = plan.Verification });

    private static AppSettings Save(Func<AppSettings, AppSettings> change)
    {
        var saved = SettingsStore.Update(change);
        Changed?.Invoke(null, saved);
        WipeService.OnSettingsChanged();
        return saved;
    }

    private static void Validate(AppSettings settings)
    {
        if (!Enum.IsDefined(settings.Theme))
        {
            throw new BusinessException(T("Diese Auswahl gibt es nicht.", "This choice does not exist."));
        }

        if (settings.MaximumAtOnce is < 0 or > 256)
        {
            throw new BusinessException(T("Es können 1 bis 256 Platten gleichzeitig laufen, oder alle.", "1 to 256 disks can run at once, or all of them."), "MaximumAtOnce");
        }

        if (settings.CertificateFolder.Length > 0 && !Path.IsPathFullyQualified(settings.CertificateFolder))
        {
            throw new BusinessException(T("Wähle einen Ordner auf diesem Computer oder im Netzwerk.", "Choose a folder on this computer or on the network."), "CertificateFolder");
        }

        if (settings.RestAt is not 0 and (< 40 or > 80))
        {
            throw new BusinessException(T("Die Temperatur liegt zwischen 40 und 80 °C.", "The temperature is between 40 and 80 °C."), "RestAt");
        }
    }
}
