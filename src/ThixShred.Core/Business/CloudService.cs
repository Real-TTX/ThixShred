using System.Net;
using MatCloud.Contract;
using MatCloud.Contract.Drive;
using ThixShred.Core.Infrastructure;
using ThixShred.Core.Models;

namespace ThixShred.Core.Business;

public enum CloudState
{
    Off,

    /// <summary>The browser is open, the person confirms the code there.</summary>
    Connecting,
    Ready,
    Uploading,

    /// <summary>MatCloud does not answer; ThixShred tries again by itself.</summary>
    Offline,

    /// <summary>MatCloud answers, but does not take the certificates (no room, the Drive is switched off).</summary>
    Refused,

    /// <summary>The device was removed in MatCloud.</summary>
    SignedOut,
}

/// <summary>What the connection does right now, in words for the person.</summary>
public sealed record CloudStatus(CloudState State, string Message);

/// <summary>
/// The connection to MatCloud: every certificate goes as a PDF into the folder "Löschzertifikate" of the person's own Drive, sorted by year – there it can be opened in the browser, shared with a customer
/// and survives this computer. Nothing else leaves the computer. The sign-in happens in the browser; the token is kept protected. What could not be uploaded is tried again until it is there.
/// </summary>
public static class CloudService
{
    public const string DefaultServerUrl = "https://matcloud.info";

    private static readonly TimeSpan IdleWait = TimeSpan.FromMinutes(10);
    private static readonly TimeSpan FirstRetry = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan LongestRetry = TimeSpan.FromMinutes(10);

    private static readonly object Gate = new();
    private static CancellationTokenSource? _stop;
    private static TaskCompletionSource _kick = NewKick();
    private static Task _loop = Task.CompletedTask;
    private static CloudStatus? _status;

    /// <summary>Raised when <see cref="Status"/> changes (any thread).</summary>
    public static event EventHandler? StatusChanged;

    public static CloudStatus Status => _status ?? new CloudStatus(CloudState.Off, NotConnected);

    public static bool IsConnected => SettingsService.Get().Cloud.IsConnected;

    /// <summary>Makes the PDF of a job (the app draws it; this library has no drawing).</summary>
    internal static Func<WipeJob, (string Name, byte[] Content)>? CertificateOf { get; set; }

    private static string NotConnected => T("Nicht verbunden", "Not connected");

    /// <summary>The certificates that are not in MatCloud yet.</summary>
    public static IReadOnlyList<WipeJob> Waiting => [.. WipeService.History.Where(job => job is { HasCertificate: true, IsSimulated: false, CloudFileId: null }).Reverse()];

    // ---- Connecting ---------------------------------------------------------------------------------------------------------------------

    /// <summary>Signs this computer in: MatCloud gives a code, the browser opens, the person confirms the code there. Returns false when the person gave up.</summary>
    public static async Task<bool> ConnectInBrowserAsync(string serverUrl, string deviceName, Action<DeviceLinkStart> onCode, Action<string> openAddress, CancellationToken cancellationToken)
    {
        AccessPolicy.EnsureCloudAllowed();
        var url = CheckServerUrl(serverUrl);
        var name = string.IsNullOrWhiteSpace(deviceName) ? AppInfo.MachineName : deviceName.Trim();
        if (name.Length > CloudContract.MaxDeviceNameLength)
        {
            throw new BusinessException(F("Der Gerätename ist zu lang (höchstens {0} Zeichen).", "The device name is too long (at most {0} characters).", CloudContract.MaxDeviceNameLength), nameof(CloudSettings.DeviceName));
        }

        SetStatus(CloudState.Connecting, T("Warte auf die Bestätigung im Browser …", "Waiting for the confirmation in the browser …"));
        try
        {
            using var client = Create(url, null);
            var start = await client.StartLinkAsync(new DeviceLinkRequest(name, AppInfo.PlatformName, AppInfo.Version, AppInfo.CloudAppId), cancellationToken);
            onCode(start);
            openAddress(start.VerificationUrl);
            Keep(url, await client.WaitForLinkAsync(start, cancellationToken));
            return true;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            SetStatus(CloudState.Off, NotConnected);
            return false;
        }
        catch (CloudException exception)
        {
            SetStatus(CloudState.Off, NotConnected);
            throw new BusinessException(exception.Message, exception.Field == "deviceName" ? nameof(CloudSettings.DeviceName) : null);
        }
        catch (Exception exception) when (IsUnreachable(exception))
        {
            SetStatus(CloudState.Off, NotConnected);
            throw new BusinessException(F("MatCloud ist unter {0} nicht erreichbar.", "MatCloud cannot be reached at {0}.", url), nameof(CloudSettings.ServerUrl));
        }
    }

    /// <summary>The sign-in MatLauncher left when it installed ThixShred: then this computer is connected without the browser. Never throws.</summary>
    public static async Task ConnectFromLauncherAsync()
    {
        if (IsConnected || AccessPolicy.IsCloudDisabled)
        {
            CloudHandoff.Remove(AppInfo.CloudAppId);
            return;
        }

        if (CloudHandoff.Find(AppInfo.CloudAppId) is not { } handoff)
        {
            return;
        }

        try
        {
            var url = CheckServerUrl(handoff.ServerUrl);
            using var client = Create(url, null);
            var login = await client.RedeemHandoffAsync(handoff, CancellationToken.None);
            CloudHandoff.Remove(AppInfo.CloudAppId);
            if (login is not null && !IsConnected)
            {
                Keep(url, login);
            }
        }
        catch (Exception exception) when (exception is BusinessException or CloudException || IsUnreachable(exception))
        {
            Log.Warning($"The sign-in of MatLauncher could not be used: {exception.Message}");
        }
    }

    /// <summary>Takes the connection away; what is in MatCloud stays there.</summary>
    public static async Task DisconnectAsync()
    {
        var cloud = SettingsService.Get().Cloud;
        await StopAsync();
        if (await Task.Run(() => Token(cloud)) is { } token) // on Linux the desktop may ask for the password of its keyring
        {
            try
            {
                using var client = Create(cloud.ServerUrl, token);
                await client.LogoutAsync(CancellationToken.None);
            }
            catch (Exception exception) when (exception is CloudException || IsUnreachable(exception))
            {
                Log.Warning($"MatCloud could not be told about signing out: {exception.Message}");
            }
        }

        Forget(cloud);
        SetStatus(CloudState.Off, NotConnected);
    }

    // ---- Uploading ----------------------------------------------------------------------------------------------------------------------

    /// <summary>Begins to upload what is missing, when this computer is connected.</summary>
    public static void Start()
    {
        if (!IsConnected || AccessPolicy.IsCloudDisabled)
        {
            SetStatus(CloudState.Off, AccessPolicy.IsCloudDisabled ? T("Durch Richtlinie ausgeschaltet", "Turned off by policy") : NotConnected);
            return;
        }

        lock (Gate)
        {
            if (_stop is not null)
            {
                return;
            }

            _stop = new CancellationTokenSource();
            var token = _stop.Token;
            WipeService.Changed += OnJobsChanged;
            _loop = Task.Run(() => RunAsync(token), CancellationToken.None);
        }
    }

    public static async Task StopAsync()
    {
        Task loop;
        lock (Gate)
        {
            WipeService.Changed -= OnJobsChanged;
            _stop?.Cancel();
            _stop = null;
            loop = _loop;
        }

        await Task.WhenAny(loop, Task.Delay(TimeSpan.FromSeconds(3))).ConfigureAwait(false);
    }

    /// <summary>Looks now instead of later.</summary>
    public static void Kick()
    {
        lock (Gate)
        {
            _kick.TrySetResult();
        }
    }

    internal static void ResetForTests() => _status = null;

    private static void OnJobsChanged(object? sender, EventArgs e)
    {
        if (Waiting.Count > 0)
        {
            Kick();
        }
    }

    private static async Task RunAsync(CancellationToken stopToken)
    {
        var retry = FirstRetry;
        while (!stopToken.IsCancellationRequested)
        {
            Task kicked;
            lock (Gate)
            {
                if (_kick.Task.IsCompleted)
                {
                    _kick = NewKick();
                }

                kicked = _kick.Task;
            }

            var wait = IdleWait;
            try
            {
                if (OperatingSystem.IsLinux() && Waiting.Count > 0 && Token(SettingsService.Get().Cloud) is null && await LinuxApp.WaitForKeyringAsync(stopToken,
                        () => SetStatus(CloudState.Offline, T("Schlüsselbund gesperrt – zum Entsperren die App neu starten", "Keyring locked – restart the app to unlock it"))))
                {
                    continue; // still signed in: a computer that signs in without a password has a closed keyring
                }

                await UploadAllAsync(stopToken);
                retry = FirstRetry;
            }
            catch (OperationCanceledException) when (stopToken.IsCancellationRequested)
            {
                return;
            }
            catch (CloudException exception) when (exception.IsUnauthorized)
            {
                Log.Warning("MatCloud does not know this device any more");
                lock (Gate)
                {
                    WipeService.Changed -= OnJobsChanged;
                    _stop = null;
                }

                Forget(SettingsService.Get().Cloud);
                SetStatus(CloudState.SignedOut, T("Dieses Gerät wurde in MatCloud entfernt. Verbinde dich neu.", "This device was removed in MatCloud. Connect again."));
                return;
            }
            catch (Exception exception) when (exception is CloudException or IOException || IsUnreachable(exception))
            {
                Log.Warning($"The certificates could not be uploaded: {exception.Message}");
                SetStatus(exception is CloudException ? CloudState.Refused : CloudState.Offline, exception is CloudException refused
                    ? refused.StatusCode == HttpStatusCode.InsufficientStorage ? T("In MatCloud ist kein Platz mehr.", "There is no room left in MatCloud.") : refused.Message
                    : T("MatCloud ist nicht erreichbar. ThixShred versucht es weiter.", "MatCloud cannot be reached. ThixShred keeps trying."));
                wait = retry;
                retry = TimeSpan.FromTicks(Math.Min(retry.Ticks * 2, LongestRetry.Ticks));
            }

            await Task.WhenAny(kicked, Task.Delay(wait, stopToken)).ConfigureAwait(false);
        }
    }

    private static async Task UploadAllAsync(CancellationToken cancellationToken)
    {
        var cloud = SettingsService.Get().Cloud;
        var waiting = Waiting;
        if (waiting.Count > 0 && CertificateOf is { } certificateOf && Token(cloud) is { } token)
        {
            using var client = Create(cloud.ServerUrl, token);
            var folders = new Dictionary<int, long>();
            for (var index = 0; index < waiting.Count; index++)
            {
                SetStatus(CloudState.Uploading, F("Zertifikat {0} von {1} wird hochgeladen", "Uploading certificate {0} of {1}", index + 1, waiting.Count));
                var job = waiting[index];
                var year = (job.Finished ?? job.Created).ToLocalTime().Year;
                if (!folders.TryGetValue(year, out var folder))
                {
                    folders[year] = folder = await FolderAsync(client, year, cancellationToken);
                }

                var (name, content) = certificateOf(job);
                using var stream = new MemoryStream(content, writable: false);
                var file = await client.UploadDriveFileAsync(folder, name, stream, DriveNameConflict.Rename, cancellationToken);
                WipeService.KeepCloudFile(job.Id, file.Id);
            }
        }

        var there = WipeService.History.Count(job => job.CloudFileId is not null);
        SetStatus(CloudState.Ready, there == 0 ? T("Verbunden. Neue Zertifikate werden hochgeladen.", "Connected. New certificates are uploaded.")
            : there == 1 ? T("Verbunden. Ein Zertifikat liegt in MatCloud.", "Connected. One certificate is in MatCloud.") : F("Verbunden. {0} Zertifikate liegen in MatCloud.", "Connected. {0} certificates are in MatCloud.", there));
    }

    /// <summary>"Löschzertifikate/2026": the first folder is known by its number, so the person may rename or move it; when it is gone, a new one is made.</summary>
    private static async Task<long> FolderAsync(MatCloudClient client, int year, CancellationToken cancellationToken)
    {
        var root = SettingsService.Get().Cloud.FolderId;
        if (root != 0)
        {
            try
            {
                if ((await client.GetDriveItemAsync(root, cancellationToken)).IsTrashed)
                {
                    root = 0;
                }
            }
            catch (CloudException exception) when (exception.StatusCode == HttpStatusCode.NotFound)
            {
                root = 0;
            }
        }

        if (root == 0)
        {
            root = await FindOrCreateAsync(client, null, T("Löschzertifikate", "Certificates of erasure"), cancellationToken);
            SettingsService.UpdateCloud(cloud => cloud with { FolderId = root });
        }

        return await FindOrCreateAsync(client, root, year.ToString(System.Globalization.CultureInfo.InvariantCulture), cancellationToken);
    }

    private static async Task<long> FindOrCreateAsync(MatCloudClient client, long? parent, string name, CancellationToken cancellationToken)
    {
        for (var offset = 0; ;)
        {
            var page = await client.ListDriveFolderAsync(parent, cancellationToken, offset: offset);
            if (page.Items.FirstOrDefault(item => item.Kind == DriveItemKind.Folder && string.Equals(item.Name, name, StringComparison.OrdinalIgnoreCase)) is { } found)
            {
                return found.Id;
            }

            offset += page.Items.Count;
            if (page.Items.Count == 0 || offset >= page.Total)
            {
                return (await client.CreateDriveFolderAsync(parent, name, cancellationToken)).Id;
            }
        }
    }

    // ---- Small things -------------------------------------------------------------------------------------------------------------------

    private static string CheckServerUrl(string serverUrl)
    {
        try
        {
            return MatCloudClient.NormalizeServerUrl(string.IsNullOrWhiteSpace(serverUrl) ? DefaultServerUrl : serverUrl);
        }
        catch (UriFormatException)
        {
            throw new BusinessException(T("Das ist keine gültige Adresse (z. B. https://matcloud.info).", "This is no valid address (e.g. https://matcloud.info)."), nameof(CloudSettings.ServerUrl));
        }
    }

    private static MatCloudClient Create(string url, string? token) => new(url, token, $"ThixShred/{Plain(AppInfo.Version)} ({Plain(AppInfo.PlatformName)})", HandlerForTests?.Invoke());

    /// <summary>Tests talk to a server in memory.</summary>
    internal static Func<HttpMessageHandler>? HandlerForTests { get; set; }

    /// <summary>Only what a User-Agent header allows.</summary>
    private static string Plain(string text) => string.Concat(text.Select(character => char.IsAsciiLetterOrDigit(character) || character is '.' or '-' or '_' ? character : '-'));

    private static bool IsUnreachable(Exception exception) => exception is HttpRequestException or TaskCanceledException or TimeoutException or UriFormatException or System.Text.Json.JsonException;

    private static void Keep(string url, DeviceLoginResponse login)
    {
        var token = TokenStore.Save(AccountKey(url, login.Account.UserName), login.Token);
        SettingsService.UpdateCloud(_ => new CloudSettings
        {
            ServerUrl = url, UserName = login.Account.UserName, DisplayName = login.Account.DisplayName, DeviceName = login.Account.DeviceName, DeviceId = login.DeviceId, ProtectedToken = token,
        });
        Log.Info($"Connected to {url} as device {login.DeviceId}");
        Start();
        Kick();
    }

    private static void Forget(CloudSettings cloud)
    {
        if (cloud.ServerUrl.Length > 0)
        {
            TokenStore.Delete(AccountKey(cloud.ServerUrl, cloud.UserName));
        }

        SettingsService.UpdateCloud(current => new CloudSettings { ServerUrl = current.ServerUrl, DeviceName = current.DeviceName });
    }

    private static string? Token(CloudSettings cloud) => cloud.IsConnected ? TokenStore.Read(AccountKey(cloud.ServerUrl, cloud.UserName), cloud.ProtectedToken) : null;

    private static string AccountKey(string serverUrl, string userName) => $"{userName}@{serverUrl}";

    private static TaskCompletionSource NewKick() => new(TaskCreationOptions.RunContinuationsAsynchronously);

    private static void SetStatus(CloudState state, string message)
    {
        var status = new CloudStatus(state, message);
        if (status != _status)
        {
            _status = status;
            StatusChanged?.Invoke(null, EventArgs.Empty);
        }
    }
}
