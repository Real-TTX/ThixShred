using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using MatDesktop;
using ThixShred.Controls;
using ThixShred.Core.Business;
using ThixShred.Core.Infrastructure;
using ThixShred.Core.Models;
using ThixShred.Dialogs;
using ThixShred.Reports;

namespace ThixShred.Pages;

/// <summary>
/// The settings. Every change goes through the business layer (SettingsService, AutostartService,
/// UpdateService), which checks values and policies; an error is shown at its field or above the tabs.
/// </summary>
public partial class SettingsPage : UserControl
{
    public const string GeneralTab = "general";
    public const string WipingTab = "wiping";
    public const string CertificatesTab = "certificates";
    public const string ConnectionsTab = "connections";
    public const string UpdatesTab = "updates";

    /// <summary>The temperatures at which a hard disk rests; 0: never.</summary>
    private static readonly int[] RestTemperatures = [0, 50, 55, 60, 65, 70];

    private bool _isLoading;
    private CancellationTokenSource? _connecting;
    private string? _codePage;
    private UpdateManifest? _availableUpdate;

    public SettingsPage()
    {
        InitializeComponent();
        AutostartSwitch.IsCheckedChanged += (_, _) => Apply(() =>
        {
            if (AutostartSwitch.IsChecked == true)
            {
                AutostartService.Enable(App.ExecutablePath);
            }
            else
            {
                AutostartService.Disable();
            }
        });
        TrayRow.Description = TrayBehavior.Description;
        PolicyHelpText.Text = PolicyHelp;
        TraySwitch.IsCheckedChanged += (_, _) => Apply(() => SettingsService.Update(settings => settings with { MinimizeToTray = TraySwitch.IsChecked == true }));
        ThemeChoice.SelectionChanged += (_, _) => Apply(() => SettingsService.Update(settings => settings with { Theme = (ThemeChoice)Math.Max(0, ThemeChoice.SelectedIndex) }));
        LanguageRow.LanguageChanged += (_, language) => Apply(() => SettingsService.Update(settings => settings with { Language = language }));
        LanguageRow.RestartRequested += (_, _) => App.Instance.Restart();
        NotifySwitch.IsCheckedChanged += (_, _) => Apply(() => SettingsService.Update(settings => settings with { NotifyWhenDone = NotifySwitch.IsChecked == true }));
        RestChoice.ItemsSource = RestTemperatures.Select(limit => limit == 0 ? T("Nie anhalten", "Never pause") : F("ab {0} °C", "from {0} °C", limit)).ToList();
        RestChoice.SelectionChanged += (_, _) => Apply(() => SettingsService.Update(settings => settings with { RestAt = RestTemperatures[Math.Max(0, RestChoice.SelectedIndex)] }));
        foreach (var box in new[] { OperatorBox, OrganizationBox, AddressBox, ContactBox, PhoneBox })
        {
            box.LostFocus += (_, _) => Apply(() => SettingsService.Update(settings => settings with
            {
                Operator = (OperatorBox.Text ?? "").Trim(), Performer = new Party(OrganizationBox.Text ?? "", AddressBox.Text ?? "", ContactBox.Text ?? "", PhoneBox.Text ?? "").Trimmed(),
            }));
        }

        SaveSwitch.IsCheckedChanged += (_, _) => Apply(() => SettingsService.Update(settings => settings with { SavesCertificates = SaveSwitch.IsChecked == true }));
        ComputerSwitch.IsCheckedChanged += (_, _) => Apply(() => SettingsService.Update(settings => settings with { ShowsComputer = ComputerSwitch.IsChecked == true }));
        CloudService.StatusChanged += (_, _) => Ui.Post(LoadCloud);
        CheckUpdatesSwitch.IsCheckedChanged += (_, _) => Apply(() => SettingsService.Update(settings => settings with { CheckForUpdates = CheckUpdatesSwitch.IsChecked == true }));
        AutoInstallSwitch.IsCheckedChanged += (_, _) => Apply(() => SettingsService.Update(settings => settings with { InstallUpdatesAutomatically = AutoInstallSwitch.IsChecked == true }));

        SettingsService.Changed += (_, _) => Ui.Post(Load);
        UpdateCoordinator.Checked += (_, result) => ShowUpdateResult(result);
        Load();
    }

    /// <summary>What an administrator can restrict (set from code: the registry path has backslashes, which the AXAML markup extension would take as escapes).</summary>
    internal static string PolicyHelp => T(
        "Administratoren können ThixShred per Richtlinie einschränken (LockConfiguration, DisableCloud, DisableUpdates, DisableWiping) – unter Windows in HKLM\\SOFTWARE\\Policies\\ThixShred, unter macOS per Konfigurationsprofil info.schmoldt.thixshred.",
        "Administrators can restrict ThixShred by policy (LockConfiguration, DisableCloud, DisableUpdates, DisableWiping) – on Windows in HKLM\\SOFTWARE\\Policies\\ThixShred, on macOS with the configuration profile info.schmoldt.thixshred.");

    public void SelectTab(string tab) => Tabs.SelectedItem = tab switch
    {
        UpdatesTab => UpdatesTabItem,
        WipingTab => WipingTabItem,
        CertificatesTab => CertificatesTabItem,
        ConnectionsTab => ConnectionsTabItem,
        _ => GeneralTabItem,
    };

    /// <summary>Shows the stored settings (again after every change, also from the tray or the sidebar).</summary>
    private void Load()
    {
        _isLoading = true;
        try
        {
            var settings = SettingsService.Get();
            var locked = AccessPolicy.IsConfigurationLocked;
            PolicyNote.IsVisible = locked || AccessPolicy.AreUpdatesDisabled || AccessPolicy.IsWipingDisabled;

            AutostartSwitch.IsChecked = AutostartService.IsEnabled();
            AutostartSwitch.IsEnabled = AutostartService.IsSupported && !locked;
            TraySwitch.IsChecked = settings.MinimizeToTray;
            TraySwitch.IsEnabled = !locked;
            ThemeChoice.SelectedIndex = (int)settings.Theme;
            LanguageRow.Show(settings.Language);
            NotifySwitch.IsChecked = settings.NotifyWhenDone;

            RestChoice.SelectedIndex = Math.Max(0, Array.FindLastIndex(RestTemperatures, limit => limit <= settings.RestAt));
            SaveSwitch.IsChecked = settings.SavesCertificates;
            FolderRow.Description = CertificateKeeper.Folder;
            LogoRow.Description = CertificateKeeper.Look.LogoPath is null ? T("Bisher steht dort das Logo von ThixShred. PNG oder JPG, am besten quer.", "So far the logo of ThixShred stands there. PNG or JPG, best in landscape.") : T("Dein Logo steht oben auf jedem Zertifikat.", "Your logo stands at the top of every certificate.");
            RemoveLogoButton.IsVisible = CertificateKeeper.Look.LogoPath is not null;
            LoadCloud();
            OperatorBox.Text = settings.Operator;
            (OrganizationBox.Text, AddressBox.Text, ContactBox.Text, PhoneBox.Text) = (settings.Performer.Name, settings.Performer.Address, settings.Performer.Contact, settings.Performer.Phone);
            ComputerSwitch.IsChecked = settings.ShowsComputer;

            foreach (var control in new Control[] { ThemeChoice, LanguageRow, NotifySwitch, RestChoice, OperatorBox, OrganizationBox, AddressBox, ContactBox, PhoneBox, ComputerSwitch, SaveSwitch, FolderButton, LogoButton, RemoveLogoButton, CheckUpdatesSwitch, AutoInstallSwitch })
            {
                control.IsEnabled = !locked;
            }

            CheckUpdatesSwitch.IsChecked = settings.CheckForUpdates;
            AutoInstallSwitch.IsChecked = settings.InstallUpdatesAutomatically;
            InstalledVersionText.Text = MatVersion.Value(AppInfo.Version, AppInfo.Channel);
            ChannelText.Text = AppInfo.Channel switch
            {
                "release" => T("Release (Branch main)", "Release (branch main)"),
                "nightly" => T("Nightly (Branch dev)", "Nightly (branch dev)"),
                _ => T("Lokaler Build – keine Updates", "Local build – no updates"),
            };
            LastCheckText.Text = UpdateService.LastCheck is { } last ? Ui.FormatDateTime(last) : "–";
            CheckUpdateButton.IsEnabled = UpdateService.CanUpdate;
            CheckUpdatesSwitch.IsEnabled = AutoInstallSwitch.IsEnabled = UpdateService.CanUpdate && !locked;
            LauncherManagedCard.IsVisible = LauncherLink.IsManaged;

            DataFolderRow.Description = AppPaths.DataDirectory;
            LogFolderRow.Description = AppPaths.LogDirectory;
        }
        finally
        {
            _isLoading = false;
        }
    }

    // ---- Certificates -------------------------------------------------------------------------------------------------------------------

    private async void OnChooseFolderClick(object? sender, RoutedEventArgs e)
    {
        if (TopLevel.GetTopLevel(this)?.StorageProvider is not { } storage)
        {
            return;
        }

        var folders = await storage.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = T("Ordner für die Zertifikate", "Folder for the certificates") });
        if (folders.FirstOrDefault()?.TryGetLocalPath() is { } path)
        {
            Apply(() => SettingsService.Update(settings => settings with { CertificateFolder = path }));
        }
    }

    private void OnOpenFolderClick(object? sender, RoutedEventArgs e) => Try(() =>
    {
        Directory.CreateDirectory(CertificateKeeper.Folder);
        Ui.OpenExternal(CertificateKeeper.Folder);
    });

    private async void OnChooseLogoClick(object? sender, RoutedEventArgs e)
    {
        if (TopLevel.GetTopLevel(this)?.StorageProvider is not { } storage)
        {
            return;
        }

        var files = await storage.OpenFilePickerAsync(new FilePickerOpenOptions { Title = T("Logo für die Zertifikate", "Logo for the certificates"), FileTypeFilter = [FilePickerFileTypes.ImageAll] });
        if (files.FirstOrDefault()?.TryGetLocalPath() is { } path)
        {
            ChooseLogo(path);
        }
    }

    private void OnRemoveLogoClick(object? sender, RoutedEventArgs e) => ChooseLogo(null);

    internal void ChooseLogo(string? path)
    {
        Try(() => CertificateKeeper.ChooseLogo(path));
        Load();
    }

    /// <summary>A certificate of an invented disk with the person's own name and logo.</summary>
    private void OnSampleClick(object? sender, RoutedEventArgs e) => Try(() =>
    {
        var settings = SettingsService.Get();
        var model = SampleData.Jobs().Select(sample => sample.Job).First(candidate => candidate is { State: WipeState.Erased, Method: WipeMethodId.Dod });
        var job = model with
        {
            Operator = settings.Operator, Performer = settings.Performer, Customer = settings.Performer.IsEmpty ? Party.Nobody : model.Customer, Host = settings.ShowsComputer ? model.Host : [], Note = "", IsSimulated = true,
        };
        Ui.OpenExternal(CertificateKeeper.PathOf(job));
    });

    private void Try(Action action)
    {
        try
        {
            PageMessage.Hide();
            action();
        }
        catch (Exception exception) when (exception is BusinessException or IOException or UnauthorizedAccessException)
        {
            PageMessage.Show(exception.Message, InfoSeverity.Error);
        }
    }

    // ---- MatCloud -----------------------------------------------------------------------------------------------------------------------

    private void LoadCloud()
    {
        var cloud = SettingsService.Get().Cloud;
        var status = CloudService.Status;
        var isWaiting = _connecting is not null;
        CloudLogin.IsVisible = !cloud.IsConnected && !isWaiting;
        CloudConnected.IsVisible = cloud.IsConnected;
        if (!isWaiting)
        {
            CloudCode.IsVisible = false;
        }

        CloudLogin.IsEnabled = !AccessPolicy.IsCloudDisabled && !SampleData.IsDemo;
        if (AccessPolicy.IsCloudDisabled)
        {
            CloudMessage.Show(T("Von deiner Organisation ausgeschaltet (Richtlinie DisableCloud).", "Turned off by your organization (policy DisableCloud)."), InfoSeverity.Warning);
        }
        else if (status.State is CloudState.SignedOut or CloudState.Refused or CloudState.Offline)
        {
            CloudMessage.Show(status.Message, InfoSeverity.Warning);
        }
        else if (cloud.IsConnected)
        {
            CloudMessage.Hide();
        }

        if (string.IsNullOrEmpty(ServerUrlBox.Text))
        {
            ServerUrlBox.Text = cloud.ServerUrl.Length > 0 ? cloud.ServerUrl : CloudService.DefaultServerUrl;
        }

        if (string.IsNullOrEmpty(DeviceNameBox.Text))
        {
            DeviceNameBox.Text = cloud.DeviceName.Length > 0 ? cloud.DeviceName : AppInfo.MachineName;
        }

        CloudAccountText.Text = $"{(cloud.DisplayName.Length > 0 && cloud.DisplayName != cloud.UserName ? $"{cloud.DisplayName} ({cloud.UserName})" : cloud.UserName)}, {cloud.ServerUrl.Replace("https://", "", StringComparison.Ordinal)}";
        CloudDeviceText.Text = cloud.DeviceName;
        CloudStateText.Text = status.Message;
    }

    private async void OnConnectClick(object? sender, RoutedEventArgs e) => await ConnectAsync();

    /// <summary>MatCloud gives a code, the browser opens, the person confirms the same code there.</summary>
    internal async Task ConnectAsync()
    {
        if (_connecting is not null)
        {
            return;
        }

        FormErrors.ShowError(this, null, "");
        CloudMessage.Hide();
        _connecting = new CancellationTokenSource();
        try
        {
            await CloudService.ConnectInBrowserAsync(ServerUrlBox.Text ?? "", DeviceNameBox.Text ?? "", start => Ui.Post(() =>
            {
                _codePage = start.VerificationUrl;
                CloudCodeText.Text = start.Code;
                CloudCode.IsVisible = true;
                CloudLogin.IsVisible = false;
            }), Ui.OpenExternal, _connecting.Token);
        }
        catch (BusinessException exception)
        {
            if (!FormErrors.ShowError(this, exception.Field, exception.Message))
            {
                CloudMessage.Show(exception.Message, InfoSeverity.Error);
            }
        }
        finally
        {
            _connecting.Dispose();
            _connecting = null;
            CloudCode.IsVisible = false;
            LoadCloud();
        }
    }

    private void OnCancelConnectClick(object? sender, RoutedEventArgs e) => _connecting?.Cancel();

    private void OnOpenCodePageClick(object? sender, RoutedEventArgs e)
    {
        if (_codePage is not null)
        {
            Ui.OpenExternal(_codePage);
        }
    }

    private void OnUploadClick(object? sender, RoutedEventArgs e) => CloudService.Kick();

    private void OnOpenCloudClick(object? sender, RoutedEventArgs e) => Ui.OpenExternal(SettingsService.Get().Cloud.ServerUrl + "/Drive");

    private async void OnDisconnectClick(object? sender, RoutedEventArgs e)
    {
        if (await ConfirmDialog.AskAsync(Ui.WindowOf(this), T("Von MatCloud trennen?", "Disconnect from MatCloud?"),
                T("Neue Zertifikate werden dann nicht mehr hochgeladen. Was in MatCloud liegt, bleibt dort.", "New certificates are not uploaded any more then. What is in MatCloud stays there."), T("Trennen", "Disconnect"), isDestructive: true, icon: "logout"))
        {
            await CloudService.DisconnectAsync();
            LoadCloud();
        }
    }

    private void Apply(Action change)
    {
        if (_isLoading)
        {
            return;
        }

        try
        {
            FormErrors.ShowError(this, null, "");
            PageMessage.Hide();
            change();
        }
        catch (BusinessException exception)
        {
            ShowError(exception.Message, exception.Field);
            Load();
        }
    }

    private void ShowError(string message, string? field)
    {
        if (!FormErrors.ShowError(this, field, message))
        {
            PageMessage.Show(message, InfoSeverity.Error);
        }
    }

    private async void OnCheckUpdateClick(object? sender, RoutedEventArgs e)
    {
        CheckUpdateButton.IsEnabled = false;
        try
        {
            ShowUpdateResult(await UpdateCoordinator.CheckAsync());
        }
        catch (BusinessException exception)
        {
            UpdateMessage.Show(exception.Message, InfoSeverity.Error);
        }
        finally
        {
            CheckUpdateButton.IsEnabled = UpdateService.CanUpdate;
            LastCheckText.Text = UpdateService.LastCheck is { } last ? Ui.FormatDateTime(last) : "–";
        }
    }

    private void ShowUpdateResult(UpdateCheckResult result)
    {
        _availableUpdate = result.Manifest;
        InstallUpdateButton.IsVisible = result is { IsUpdateAvailable: true, CanInstall: true }; // else the message names the way
        UpdateMessage.Show(result.Message, result.HasFailed ? InfoSeverity.Warning : result.IsUpdateAvailable ? InfoSeverity.Success : InfoSeverity.Info);
    }

    private async void OnInstallUpdateClick(object? sender, RoutedEventArgs e)
    {
        if (_availableUpdate is null)
        {
            return;
        }

        InstallUpdateButton.IsEnabled = CheckUpdateButton.IsEnabled = false;
        UpdateProgress.IsVisible = true;
        try
        {
            await UpdateCoordinator.InstallAsync(_availableUpdate, new Progress<double>(value => UpdateProgress.Value = value), showWindow: true);
        }
        catch (Exception exception)
        {
            // whatever went wrong (a blocked installer, a timeout, no right to write): say so here, the page stays usable for another try
            if (exception is not (BusinessException or HttpRequestException or IOException))
            {
                Log.Error("Installing the update failed", exception);
            }

            UpdateMessage.Show(F("Das Update ist fehlgeschlagen: {0}", "The update failed: {0}", exception.Message), InfoSeverity.Error);
            InstallUpdateButton.IsEnabled = true;
            CheckUpdateButton.IsEnabled = UpdateService.CanUpdate;
            UpdateProgress.IsVisible = false;
        }
    }

    /// <summary>An app MatLauncher keeps up to date: its page in the launcher (MatLauncher docs/MANAGED-APPS.md).</summary>
    private void OnShowInLauncherClick(object? sender, RoutedEventArgs e) => LauncherLink.ShowInLauncher();

    private void OnReleasePageClick(object? sender, RoutedEventArgs e) => Ui.OpenExternal(UpdateService.ReleasePageUrl(AppInfo.IsLocalBuild ? "release" : AppInfo.Channel));

    private void OnOpenDataFolderClick(object? sender, RoutedEventArgs e) => Ui.OpenExternal(AppPaths.DataDirectory);

    private void OnOpenLogFolderClick(object? sender, RoutedEventArgs e)
    {
        Directory.CreateDirectory(AppPaths.LogDirectory);
        Ui.OpenExternal(AppPaths.LogDirectory);
    }
}
