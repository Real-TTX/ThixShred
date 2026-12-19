using System.Collections.Concurrent;
using ThixShred.Core.Infrastructure;
using ThixShred.Core.Infrastructure.Disks;
using ThixShred.Core.Models;

namespace ThixShred.Core.Business;

/// <summary>The SMART values of a disk and when they were read.</summary>
/// <param name="WasAskedDirectly">The helper process with administrator rights asked the disk itself; nothing more can be found out.</param>
public sealed record SmartReading(HealthReport Health, DateTimeOffset Read, bool WasAskedDirectly);

/// <summary>
/// The health of every connected disk. Each one is asked when it is connected and every few minutes after that, a few at a time. Without administrator rights the system only tells what it knows itself
/// (NVMe, most SATA disks); while the helper process runs, it asks the disks directly, also those in USB docks and SAS disks. A disk that is being erased is looked after by its job, and one that hung when
/// it was asked (<see cref="HealthReport.IsStuck"/>) is only asked again when the person wants it.
/// </summary>
public static class SmartService
{
    private const int AtOnce = 6;

    private static readonly TimeSpan ReadEvery = TimeSpan.FromMinutes(5);
    private static readonly ConcurrentDictionary<string, SmartReading> Readings = new();
    private static readonly ConcurrentDictionary<string, bool> Running = new();
    private static readonly SemaphoreSlim Places = new(AtOnce, AtOnce);
    private static Timer? _timer;

    /// <summary>The values of a disk are new (any thread).</summary>
    public static event EventHandler? Changed;

    /// <summary>Tests, the demo and the snapshots answer for the disks.</summary>
    internal static Func<string, HealthReport>? ReadForTests { get; set; }

    /// <summary>What is known of a disk: from its running job, else what was read last.</summary>
    public static SmartReading? Of(DiskDevice device) => Readings.GetValueOrDefault(KeyOf(device));

    /// <summary>The temperature right now: a running job knows it best.</summary>
    public static int? TemperatureOf(DiskDevice device) =>
        (WipeService.OpenJobOf(device) is { IsActive: true } job ? WipeService.LiveOf(job.Id).Temperature : null) ?? Of(device)?.Health.Temperature;

    /// <summary>The disk keeps silent, and asking it with administrator rights may help.</summary>
    public static bool CanAskDirectly(DiskDevice device) => !OperatingSystem.IsMacOS() && Of(device) is { WasAskedDirectly: false, Health.Source: not SmartSource.Nvme } && !AccessPolicy.IsWipingDisabled;

    /// <summary>Begins to look after the disks.</summary>
    public static void Start()
    {
        DiskService.Changed += OnDisksChanged;
        _timer = new Timer(_ => ReadAll(isForced: true), null, ReadEvery, ReadEvery);
        ReadAll(isForced: false);
    }

    public static void Stop()
    {
        DiskService.Changed -= OnDisksChanged;
        _timer?.Dispose();
        _timer = null;
    }

    /// <summary>Reads a disk now.</summary>
    public static Task RefreshAsync(DiskDevice device) => ReadAsync(device);

    /// <summary>
    /// Asks disks with administrator rights: the helper process starts if it does not run yet (one question of the system). It only reads; erasing needs its own confirmation as always.
    /// </summary>
    public static async Task AskDirectlyAsync(IReadOnlyCollection<DiskDevice> devices, CancellationToken cancellationToken = default)
    {
        await WipeService.ConnectAsync(cancellationToken).ConfigureAwait(false);
        await Task.WhenAll(devices.Select(ReadAsync)).ConfigureAwait(false);
    }

    internal static void Reset() => Readings.Clear();

    /// <summary>The values a job read before and after; they are newer than ours.</summary>
    internal static void Take(WipeJob job, HealthReport health)
    {
        if (DiskService.Connected.FirstOrDefault(device => device.Id == job.DiskId && job.IsFor(device)) is { } device && health.Source != SmartSource.None)
        {
            Keep(device, new SmartReading(health, AppClock.UtcNow, WasAskedDirectly: true));
        }
    }

    private static void OnDisksChanged(object? sender, EventArgs e) => ReadAll(isForced: false);

    /// <param name="isForced">All of them, not only the new ones.</param>
    internal static void ReadAll(bool isForced)
    {
        var connected = DiskService.Connected;
        var keys = connected.Select(KeyOf).ToHashSet();
        foreach (var gone in Readings.Keys.Where(key => !keys.Contains(key)))
        {
            Readings.TryRemove(gone, out _);
        }

        foreach (var device in connected.Where(device => isForced ? WipeService.OpenJobOf(device) is not { IsActive: true } && Of(device) is not { Health.IsStuck: true } : !Readings.ContainsKey(KeyOf(device))))
        {
            _ = ReadAsync(device);
        }
    }

    private static async Task ReadAsync(DiskDevice device)
    {
        var key = KeyOf(device);
        if (!Running.TryAdd(key, true))
        {
            return;
        }

        await Places.WaitAsync().ConfigureAwait(false);
        try
        {
            if (await WipeService.AskHealthAsync(device.Id).ConfigureAwait(false) is { } direct)
            {
                // a disk that hangs now did tell something before: that stays
                Keep(device, direct is { IsStuck: true, Source: SmartSource.None } && Of(device) is { Health.Source: not SmartSource.None } before
                    ? before with { Health = before.Health with { IsStuck = true } }
                    : new SmartReading(direct, AppClock.UtcNow, WasAskedDirectly: true));
                return;
            }

            var health = await Task.Run(() => ReadForTests is { } read ? read(device.Id) : SystemDisks.ReadHealth(device.Id, mayAskDirectly: false)).ConfigureAwait(false);

            // what the disk once told with rights is worth more than silence now
            if (health.Source != SmartSource.None || Of(device) is not { Health.Source: not SmartSource.None })
            {
                Keep(device, new SmartReading(health, AppClock.UtcNow, WasAskedDirectly: false));
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            Log.Warning($"The health of {device.Id} could not be read: {exception.Message}");
        }
        finally
        {
            Places.Release();
            Running.TryRemove(key, out _);
        }
    }

    private static void Keep(DiskDevice device, SmartReading reading)
    {
        Readings[KeyOf(device)] = reading;
        Changed?.Invoke(null, EventArgs.Empty);
    }

    private static string KeyOf(DiskDevice device) => $"{device.Id}|{device.Key}";
}
