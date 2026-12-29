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
/// (NVMe, most SATA disks, without the limits of the maker); while the helper process runs, it asks the disks directly, also those in USB docks and SAS disks. Once the window is on the screen
/// (<see cref="AskWithRights"/>), a disk that keeps something back starts the helper process by itself (one question of the system), and every disk is asked with rights from then on. A disk that
/// is being erased is looked after by its job, and one that hung when it was asked (<see cref="HealthReport.IsStuck"/>) is only asked again when the person wants it.
/// </summary>
public static class SmartService
{
    private const int AtOnce = 6;

    private static readonly TimeSpan ReadEvery = TimeSpan.FromMinutes(5);
    private static readonly ConcurrentDictionary<string, SmartReading> Readings = new();
    private static readonly ConcurrentDictionary<string, bool> Running = new();
    private static readonly SemaphoreSlim Places = new(AtOnce, AtOnce);
    private static Timer? _timer;
    private static volatile bool _mayAskWithRights;
    private static volatile bool _isDeclined;
    private static int _isConnecting;

    /// <summary>The values of a disk are new (any thread).</summary>
    public static event EventHandler? Changed;

    /// <summary>Tests, the demo and the snapshots answer for the disks.</summary>
    internal static Func<string, HealthReport>? ReadForTests { get; set; }

    /// <summary>What is known of a disk: from its running job, else what was read last.</summary>
    public static SmartReading? Of(DiskDevice device) => Readings.GetValueOrDefault(KeyOf(device));

    /// <summary>The temperature right now: a running job knows it best.</summary>
    public static int? TemperatureOf(DiskDevice device) =>
        (WipeService.OpenJobOf(device) is { IsActive: true } job ? WipeService.LiveOf(job.Id).Temperature : null) ?? Of(device)?.Health.Temperature;

    /// <summary>The disk was asked without rights, and with them it may tell more: its limits, or anything at all behind a dock.</summary>
    public static bool CanAskDirectly(DiskDevice device) => !OperatingSystem.IsMacOS() && Of(device) is { WasAskedDirectly: false, Health.Source: not SmartSource.Nvme } && !AccessPolicy.IsWipingDisabled;

    /// <summary>The helper process is starting to ask the disks with rights (the system is asking the person).</summary>
    public static bool IsAskingWithRights => Volatile.Read(ref _isConnecting) == 1;

    /// <summary>The person did not give ThixShred administrator rights: nothing asks for them again by itself, only "Neu lesen".</summary>
    public static bool IsDeclined => _isDeclined;

    /// <summary>
    /// The window is on the screen: from now on a disk that keeps something back is asked with administrator rights, without a button. Before that (a start into the tray) no question of the system
    /// comes out of nowhere.
    /// </summary>
    public static void AskWithRights()
    {
        _mayAskWithRights = true;
        AskWhatIsKeptBack();
    }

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

    /// <summary>
    /// Reads a disk now (the person wants it): one that would tell more with administrator rights is asked with them, also after the person said no once.
    /// </summary>
    /// <exception cref="BusinessException">The person said no to the rights; the disk was read the usual way all the same.</exception>
    public static async Task RefreshAsync(DiskDevice device)
    {
        BusinessException? refused = null;
        if (CanAskDirectly(device) && !WipeService.IsHelperRunning)
        {
            try
            {
                await ConnectAsync(CancellationToken.None).ConfigureAwait(false);
            }
            catch (BusinessException exception)
            {
                refused = exception;
            }
        }

        await ReadAsync(device).ConfigureAwait(false);
        if (refused is not null)
        {
            throw refused;
        }
    }

    /// <summary>
    /// Asks disks with administrator rights: the helper process starts if it does not run yet (one question of the system). It only reads; erasing needs its own confirmation as always.
    /// </summary>
    internal static async Task AskDirectlyAsync(IReadOnlyCollection<DiskDevice> devices, CancellationToken cancellationToken = default)
    {
        await ConnectAsync(cancellationToken).ConfigureAwait(false);
        await Task.WhenAll(devices.Select(ReadAsync)).ConfigureAwait(false);
    }

    internal static void Reset()
    {
        Readings.Clear();
        _mayAskWithRights = false;
        _isDeclined = false;
        Volatile.Write(ref _isConnecting, 0);
    }

    /// <exception cref="BusinessException">The person did not give the rights.</exception>
    private static async Task ConnectAsync(CancellationToken cancellationToken)
    {
        try
        {
            await WipeService.ConnectAsync(cancellationToken).ConfigureAwait(false);
            _isDeclined = false;
        }
        catch (BusinessException)
        {
            _isDeclined = true;
            Changed?.Invoke(null, EventArgs.Empty);
            throw new BusinessException(T("Ohne Administratorrechte verrät die Platte nur, was das System von ihr weiß. Es wurde nichts verändert.",
                "Without administrator rights the disk only tells what the system knows of it. Nothing was changed."));
        }
    }

    /// <summary>
    /// Disks that were asked without rights and would tell more with them: the helper process starts (once; when the person says no, not again by itself) and asks them. Called after every reading.
    /// </summary>
    private static void AskWhatIsKeptBack()
    {
        if (!_mayAskWithRights || _isDeclined || WipeService.IsHelperRunning || !DiskService.Connected.Any(IsKeptBack) || Interlocked.Exchange(ref _isConnecting, 1) == 1)
        {
            return;
        }

        Changed?.Invoke(null, EventArgs.Empty);
        _ = Task.Run(async () =>
        {
            try
            {
                await ConnectAsync(CancellationToken.None).ConfigureAwait(false);
            }
            catch (Exception exception) when (exception is BusinessException or IOException or InvalidOperationException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
            {
                _isDeclined = true;
                Log.Info($"The disks are not asked with administrator rights: {exception.Message}");
                return;
            }
            finally
            {
                Volatile.Write(ref _isConnecting, 0);
                Changed?.Invoke(null, EventArgs.Empty);
            }

            // a disk that is being read the usual way right now asks once more by itself when it is done
            await Task.WhenAll(DiskService.Connected.Where(IsKeptBack).Select(ReadAsync)).ConfigureAwait(false);
        });
    }

    /// <summary>Would tell more with rights, and is not being erased: that disk is looked after by its job.</summary>
    private static bool IsKeptBack(DiskDevice device) => CanAskDirectly(device) && WipeService.OpenJobOf(device) is not { IsActive: true };

    /// <summary>The snapshots: the values as the helper process would tell them, without one.</summary>
    internal static void KeepForSnapshots(DiskDevice device, HealthReport health) => Keep(device, new SmartReading(health, AppClock.UtcNow, WasAskedDirectly: true));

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

        var hadHelper = WipeService.IsHelperRunning;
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

        // read without rights: the helper process came meanwhile, or may be started for it (never twice for one reading: a helper that does not answer would ask for ever)
        if (!hadHelper && IsKeptBack(device))
        {
            if (WipeService.IsHelperRunning)
            {
                _ = ReadAsync(device);
            }
            else
            {
                AskWhatIsKeptBack();
            }
        }
    }

    private static void Keep(DiskDevice device, SmartReading reading)
    {
        Readings[KeyOf(device)] = reading;
        Changed?.Invoke(null, EventArgs.Empty);
    }

    private static string KeyOf(DiskDevice device) => $"{device.Id}|{device.Key}";
}
