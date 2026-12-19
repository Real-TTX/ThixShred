using System.Net;
using System.Net.Http.Json;
using Avalonia.Headless.XUnit;
using MatCloud.Contract;
using MatCloud.Contract.Drive;
using SkiaSharp;
using ThixShred.Core.Business;
using ThixShred.Core.Infrastructure;
using ThixShred.Core.Models;
using ThixShred.Reports;

namespace ThixShred.Tests;

/// <summary>The PDFs that make themselves – on this computer and in MatCloud –, and that none of them says more than is true.</summary>
public sealed class CertificateTests : IDisposable
{
    private static readonly WipePlan Zeros = new(WipeMethodId.Zeros, Verification.Full, "Auftrag 7");

    private readonly TestData _data = new();
    private readonly FakeCloud _cloud = new();

    public CertificateTests()
    {
        CloudService.HandlerForTests = () => _cloud;
        TokenStore.UseMemoryForTests(true);
        CertificateKeeper.Start();
    }

    private string Folder => Path.Combine(_data.Folder, "Löschzertifikate");

    private List<string> Files => Directory.Exists(Folder) ? [.. Directory.GetFiles(Folder).Select(path => Path.GetFileName(path)).Order(StringComparer.Ordinal)] : [];

    public void Dispose()
    {
        CertificateKeeper.Stop();
        CloudService.StopAsync().Wait();
        CloudService.ResetForTests();
        CloudService.HandlerForTests = null;
        TokenStore.UseMemoryForTests(false);
        _data.Dispose();
    }

    // ---- On this computer ---------------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task Every_disk_gets_its_pdf_the_moment_it_is_done_and_the_queue_a_list()
    {
        var good = _data.Connect("SN-1", model: "ST4000NM0035");
        var bad = _data.Connect("SN/2", model: "WDC: Red");
        _data.Contents[bad.Id].DefectAt = 1 << 20;
        await WipeService.AddAsync([good, bad], Zeros);
        await TestData.Until(() => Files.Count == 3 && WipeService.History.All(job => job.CertificatePath.Length > 0), "three PDFs");
        var day = DateTime.Now.ToString("yyyy-MM-dd");
        Assert.Contains($"{day} ST4000NM0035 SN-1 gelöscht.pdf", Files);
        Assert.Contains($"{day} WDC- Red SN-2 NICHT gelöscht.pdf", Files);
        Assert.Contains(Files, name => name.EndsWith("Übersicht 2 Platten.pdf", StringComparison.Ordinal));
        Assert.All(Files, name => Assert.Equal("%PDF", System.Text.Encoding.ASCII.GetString(File.ReadAllBytes(Path.Combine(Folder, name)), 0, 4)));
        Assert.All(WipeService.History, job => Assert.Equal(job.CertificatePath, CertificateKeeper.PathOf(job)));

        // the same disk once more: the first certificate stays
        await WipeService.AddAsync([good], Zeros);
        await TestData.Until(() => Files.Contains($"{day} ST4000NM0035 SN-1 gelöscht (2).pdf"), "a second PDF of the disk");
    }

    [Fact]
    public async Task Turned_off_or_canceled_nothing_is_written_and_a_missing_drive_is_told()
    {
        SettingsService.Update(settings => settings with { SavesCertificates = false });
        var device = _data.Connect("SN-1");
        await WipeService.AddAsync([device], Zeros);
        await TestData.Until(() => WipeService.History.Count == 1, "done");
        await Task.Delay(200);
        Assert.Empty(Files);

        // the chosen folder cannot be made: a file stands in its place
        var blocked = Path.Combine(_data.Folder, "blocked");
        await File.WriteAllTextAsync(blocked, "");
        SettingsService.Update(settings => settings with { SavesCertificates = true, CertificateFolder = Path.Combine(blocked, "pdf") });
        string? told = null;
        CertificateKeeper.Failed += OnFailed;
        await WipeService.AddAsync([device], Zeros);
        await TestData.Until(() => told is not null, "the failure is told");
        CertificateKeeper.Failed -= OnFailed;
        Assert.Contains("blocked", told, StringComparison.Ordinal);
        Assert.Equal("", WipeService.History[0].CertificatePath);
        Assert.True(File.Exists(CertificateKeeper.PathOf(WipeService.History[0]))); // it can still be opened

        Assert.Equal("CertificateFolder", Assert.Throws<BusinessException>(() => SettingsService.Update(settings => settings with { CertificateFolder = "pdf" })).Field);

        void OnFailed(object? sender, string message) => told = message;
    }

    [AvaloniaFact]
    public void A_certificate_never_says_more_than_was_done()
    {
        var job = SampleData.Jobs().Select(sample => sample.Job).First(candidate => candidate is { State: WipeState.Erased, Method: WipeMethodId.Dod });
        IReadOnlyList<string> Read(WipeJob paper)
        {
            using var pages = CertificateSheet.Create([paper]);
            return [.. pages.Texts];
        }

        Assert.Contains(Read(job with { Verification = Verification.Full }), text => text.EndsWith("Das Ergebnis wurde vollständig zurückgelesen und geprüft.", StringComparison.Ordinal));
        Assert.Contains(Read(job), text => text.EndsWith("Das Ergebnis wurde an einer Stichprobe von 10 % geprüft.", StringComparison.Ordinal));
        Assert.Contains(Read(job with { Verification = Verification.None, Compared = 0 }), text => text.EndsWith("Das Ergebnis wurde nicht zurückgelesen.", StringComparison.Ordinal));

        // what overwriting cannot reach is told
        Assert.Contains(Read(job with { HealthAfter = job.HealthAfter! with { ReallocatedSectors = 112 } }), text => text.StartsWith("Die Platte hat 112 defekte Sektoren", StringComparison.Ordinal));
        Assert.Contains(Read(job with { IsSolidState = true }), text => text.StartsWith("Eine SSD hält Reservebereiche zurück", StringComparison.Ordinal));
    }

    [AvaloniaFact]
    public void The_certificate_of_the_demo_says_that_it_is_none()
    {
        var job = SampleData.Jobs().Select(sample => sample.Job).First(candidate => candidate.State == WipeState.Erased);
        using (var real = CertificateSheet.Create([job]))
        {
            Assert.DoesNotContain(real.Texts, text => text.Contains("DEMO", StringComparison.Ordinal));
        }

        using var invented = CertificateSheet.Create([job with { IsSimulated = true }]);
        Assert.Contains(invented.Texts, text => text.Contains("DEMO", StringComparison.Ordinal));
        using var picture = invented.Picture(0, 0.5f);
        Assert.Equal(298, picture.PixelSize.Width);
    }

    [Fact]
    public void An_own_logo_is_kept_as_a_copy_and_nonsense_is_refused()
    {
        var path = Path.Combine(_data.Folder, "firma.jpg");
        using (var bitmap = new SKBitmap(300, 90))
        {
            bitmap.Erase(SKColors.Teal);
            using var data = bitmap.Encode(SKEncodedImageFormat.Jpeg, 90);
            File.WriteAllBytes(path, data.ToArray());
        }

        Assert.Null(CertificateKeeper.Look.LogoPath);
        CertificateKeeper.ChooseLogo(path);
        File.Delete(path);
        Assert.NotNull(CertificateKeeper.Look.LogoPath);
        var job = SampleData.Jobs()[^1].Job;
        Assert.True(CertificateKeeper.Draw(job).Length > 1000);
        File.WriteAllText(path, "kein Bild");
        Assert.Equal("Logo", Assert.Throws<BusinessException>(() => CertificateKeeper.ChooseLogo(path)).Field);
        CertificateKeeper.ChooseLogo(null);
        Assert.Null(CertificateKeeper.Look.LogoPath);
    }

    [Fact]
    public void The_number_of_a_certificate_never_changes()
    {
        var job = new WipeJob { Id = new Guid("1a2b3c4d-0000-0000-0000-000000000001"), State = WipeState.Erased, Started = DateTimeOffset.UnixEpoch, Finished = new DateTimeOffset(2026, 12, 19, 12, 0, 0, TimeSpan.Zero) };
        Assert.Equal("TS-20261219-1A2B3C4D", job.CertificateNumber);
        Assert.Equal(job.CertificateNumber, (job with { IsCleared = true, CertificatePath = "x", CloudFileId = 3 }).CertificateNumber);
    }

    // ---- In MatCloud --------------------------------------------------------------------------------------------------------------------

    private async Task ConnectAsync() => Assert.True(await CloudService.ConnectInBrowserAsync("matcloud.test", "Werkstatt", start => _cloud.Approve(start.Code), _ => { }, CancellationToken.None));

    [Fact]
    public async Task Connected_every_certificate_goes_into_its_folder_also_the_older_ones()
    {
        await WipeService.AddAsync([_data.Connect("ALT")], Zeros);
        await TestData.Until(() => WipeService.History.Count == 1, "an older one");
        Assert.Empty(_cloud.Items);

        await ConnectAsync();
        Assert.Equal(("shred", "Werkstatt"), (_cloud.LastApp, SettingsService.Get().Cloud.DeviceName));
        await TestData.Until(() => WipeService.History.All(job => job.CloudFileId is not null), "the older one is there");
        await WipeService.AddAsync([_data.Connect("NEU")], Zeros);
        await TestData.Until(() => WipeService.History.Count == 2 && WipeService.History.All(job => job.CloudFileId is not null), "the new one, too");

        var year = DateTime.Now.Year.ToString();
        Assert.Equal(["Löschzertifikate", $"Löschzertifikate/{year}"], _cloud.Paths(DriveItemKind.Folder));
        Assert.Equal(2, _cloud.Paths(DriveItemKind.File).Count(path => path.StartsWith($"Löschzertifikate/{year}/", StringComparison.Ordinal) && path.EndsWith("gelöscht.pdf", StringComparison.Ordinal)));
        Assert.All(_cloud.Contents.Values, content => Assert.Equal("%PDF", System.Text.Encoding.ASCII.GetString(content, 0, 4)));
        Assert.Equal("Verbunden. 2 Zertifikate liegen in MatCloud.", CloudService.Status.Message);

        // renamed there: the folder is still known; thrown away: a new one is made
        _cloud.Rename("Löschzertifikate", "Nachweise");
        await WipeService.AddAsync([_data.Connect("DREI")], Zeros);
        await TestData.Until(() => WipeService.History.Count == 3 && WipeService.History.All(job => job.CloudFileId is not null), "into the renamed folder");
        Assert.Equal(3, _cloud.Paths(DriveItemKind.File).Count(path => path.StartsWith("Nachweise/", StringComparison.Ordinal)));
        _cloud.Trash("Nachweise");
        await WipeService.AddAsync([_data.Connect("VIER")], Zeros);
        await TestData.Until(() => WipeService.History.Count == 4 && WipeService.History.All(job => job.CloudFileId is not null), "into a new folder");
        Assert.Contains("Löschzertifikate", _cloud.Paths(DriveItemKind.Folder));
    }

    [Fact]
    public async Task What_cannot_be_uploaded_waits_and_a_removed_device_signs_out()
    {
        await ConnectAsync();
        _cloud.Answer = HttpStatusCode.InsufficientStorage;
        await WipeService.AddAsync([_data.Connect("SN-1")], Zeros);
        await TestData.Until(() => CloudService.Status.State == CloudState.Refused, "no room");
        Assert.Equal("In MatCloud ist kein Platz mehr.", CloudService.Status.Message);
        Assert.Single(CloudService.Waiting);

        _cloud.Answer = null;
        CloudService.Kick();
        await TestData.Until(() => CloudService.Waiting.Count == 0 && CloudService.Status.State == CloudState.Ready, "now it is there");

        _cloud.Answer = HttpStatusCode.Unauthorized;
        await WipeService.AddAsync([_data.Connect("SN-2")], Zeros);
        await TestData.Until(() => CloudService.Status.State == CloudState.SignedOut, "signed out");
        Assert.False(CloudService.IsConnected);
        Assert.Single(CloudService.Waiting); // and goes up after the next sign-in
        _cloud.Answer = null;
        await ConnectAsync();
        await TestData.Until(() => CloudService.Waiting.Count == 0, "all there");
        await CloudService.DisconnectAsync();
        Assert.False(CloudService.IsConnected);
        Assert.Equal(2, _cloud.Contents.Count);
    }

    [Fact]
    public async Task Certificates_of_the_demo_and_a_blocked_cloud_stay_here()
    {
        await ConnectAsync();
        SampleData.UseForDemo();
        DiskService.Refresh();
        var stick = SampleData.Disks.First(disk => disk.Bus == DiskBus.Nvme && !disk.IsSystem);
        await WipeService.AddAsync([stick], new WipePlan(WipeMethodId.Firmware, Verification.Sample));
        await TestData.Until(() => WipeService.History.Count == 1, "erased itself");
        Assert.True(WipeService.History[0].IsSimulated);
        Assert.Empty(CloudService.Waiting);
        await Task.Delay(300);
        Assert.Empty(_cloud.Contents);

        _data.Policies.Add("DisableCloud");
        await Assert.ThrowsAsync<BusinessException>(ConnectAsync);
    }

    [Fact]
    public void The_copy_of_the_contract_is_unchanged()
    {
        // copied from MatCloud (node tools/contract-copy.js <ThixShred>/src/ThixShred.Core there) and never edited here
        var folder = Path.Combine(Repository.Root, "src", "ThixShred.Core", "MatCloud");
        var lines = File.ReadAllLines(Path.Combine(folder, "matcloud.version"));
        Assert.StartsWith("MatCloud.Contract ", lines[0]);
        foreach (var line in lines.Skip(1).Where(line => line.Length > 0))
        {
            var (hash, file) = (line[..64], line[66..]);
            var text = File.ReadAllText(Path.Combine(folder, file)).Replace("\r\n", "\n", StringComparison.Ordinal);
            Assert.True(hash == Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(text))), file);
        }

        Assert.Contains(CloudApps.Shred, DriveContract.GuestApps);
    }

    /// <summary>MatCloud in memory, after the rules of the contract: the sign-in in the browser, folders and files of the Drive.</summary>
    private sealed class FakeCloud : HttpMessageHandler
    {
        private readonly object _gate = new();
        private readonly Dictionary<string, DeviceLinkState> _links = [];
        private long _lastId;

        public Dictionary<long, DriveItem> Items { get; } = [];

        public Dictionary<long, byte[]> Contents { get; } = [];

        public string LastApp { get; private set; } = "";

        private string _device = "";

        /// <summary>Every request of the device is answered with this instead.</summary>
        public HttpStatusCode? Answer { get; set; }

        public void Approve(string code)
        {
            lock (_gate)
            {
                _links[code] = DeviceLinkState.Approved;
            }
        }

        public void Rename(string name, string newName) => Change(name, item => item with { Name = newName });

        public void Trash(string name) => Change(name, item => item with { IsTrashed = true });

        /// <summary>The live items with their folders ("Löschzertifikate/2026").</summary>
        public List<string> Paths(DriveItemKind kind)
        {
            lock (_gate)
            {
                return [.. Items.Values.Where(item => item.Kind == kind && IsLive(item)).Select(PathOf).Order(StringComparer.Ordinal)];
            }
        }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var path = request.RequestUri!.AbsolutePath;
            var query = System.Web.HttpUtility.ParseQueryString(request.RequestUri.Query);
            var body = request.Content is null ? [] : await request.Content.ReadAsByteArrayAsync(cancellationToken);
            T Read<T>() => System.Text.Json.JsonSerializer.Deserialize<T>(body, CloudContract.Json)!;
            lock (_gate)
            {
                if (path == CloudContract.DeviceLink)
                {
                    var start = Read<DeviceLinkRequest>();
                    (LastApp, _device) = (start.App, start.DeviceName);
                    _links["CODE-1"] = DeviceLinkState.Pending;
                    return Json(HttpStatusCode.OK, new DeviceLinkStart("CODE-1", "https://matcloud.test/Connect?code=CODE-1", "poll", 600, 1));
                }

                if (path == CloudContract.DeviceLinkPoll)
                {
                    var account = new AccountInfo("anna", "Anna Berger", _device, LastApp, "0.1");
                    return Json(HttpStatusCode.OK, _links["CODE-1"] == DeviceLinkState.Approved
                        ? new DeviceLinkPollResponse(DeviceLinkState.Approved, new DeviceLoginResponse("token", 7, account)) : new DeviceLinkPollResponse(_links["CODE-1"], null));
                }

                if (path == CloudContract.DeviceLogout)
                {
                    return new HttpResponseMessage(HttpStatusCode.NoContent);
                }

                Assert.Equal("token", request.Headers.Authorization?.Parameter);
                if (Answer is { } answer)
                {
                    return Json(answer, new ApiError("Kein Platz."));
                }

                long? parent = long.TryParse(query["parentId"], out var id) ? id : null;
                if (path == DriveContract.Items)
                {
                    var items = Items.Values.Where(item => item.ParentId == parent && !item.IsTrashed).ToList();
                    return Json(HttpStatusCode.OK, new DriveListing(null, [], items, items.Count, 0, 200));
                }

                if (path == DriveContract.Folders)
                {
                    var folder = Read<DriveFolderRequest>();
                    return Json(HttpStatusCode.Created, Add(folder.ParentId, folder.Name, DriveItemKind.Folder));
                }

                if (path == DriveContract.Files)
                {
                    var file = Add(parent, query["name"]!, DriveItemKind.File);
                    Contents[file.Id] = body;
                    return Json(HttpStatusCode.Created, file);
                }

                return long.TryParse(path.Split('/')[^1], out var wanted) && Items.TryGetValue(wanted, out var found) ? Json(HttpStatusCode.OK, found) : Json(HttpStatusCode.NotFound, new ApiError("Nicht gefunden."));
            }
        }

        private static HttpResponseMessage Json<T>(HttpStatusCode status, T value) => new(status) { Content = JsonContent.Create(value, options: CloudContract.Json) };

        private DriveItem Add(long? parent, string name, DriveItemKind kind) =>
            Items[++_lastId] = new DriveItem { Id = _lastId, ParentId = parent, Name = name, Kind = kind, CreatedAt = DateTimeOffset.UtcNow, ModifiedAt = DateTimeOffset.UtcNow };

        private void Change(string name, Func<DriveItem, DriveItem> change)
        {
            lock (_gate)
            {
                var item = Items.Values.Single(candidate => candidate.Name == name && !candidate.IsTrashed);
                Items[item.Id] = change(item);
            }
        }

        private bool IsLive(DriveItem item) => !item.IsTrashed && (item.ParentId is not { } parent || IsLive(Items[parent]));

        private string PathOf(DriveItem item) => item.ParentId is { } parent ? $"{PathOf(Items[parent])}/{item.Name}" : item.Name;
    }
}
