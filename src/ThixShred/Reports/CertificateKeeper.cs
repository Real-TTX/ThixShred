using SkiaSharp;
using ThixShred.Core.Business;
using ThixShred.Core.Infrastructure;
using ThixShred.Core.Models;

namespace ThixShred.Reports;

/// <summary>
/// Writes the PDFs by itself: one for every disk the moment it is done, and a list of all when the queue is – into a folder the person chooses, by default "Löschzertifikate" in their documents. It draws
/// the same PDF for MatCloud. A folder that cannot be written (a drive that is not there) is told once, and the certificates can be saved by hand later.
/// </summary>
internal static class CertificateKeeper
{
    private const long LargestLogo = 10 * 1024 * 1024;

    private static readonly object Gate = new();
    private static DateTimeOffset _lastList = DateTimeOffset.MinValue;

    /// <summary>A PDF could not be written; the message is for the person (any thread).</summary>
    public static event EventHandler<string>? Failed;

    /// <summary>Where the PDFs go. The demo keeps its own: nobody should find certificates of invented disks among the real ones.</summary>
    public static string Folder => SampleData.IsDemo ? Path.Combine(AppPaths.DataDirectory, "certificates") : SettingsService.Get().CertificateFolder is { Length: > 0 } chosen ? chosen : DefaultFolder;

    public static string DefaultFolder => Path.Combine(
        AppPaths.HasOverride ? AppPaths.DataDirectory : Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), T("Löschzertifikate", "Certificates of erasure"));

    public static CertificateLook Look => new(AppPaths.LogoFile is var logo && File.Exists(logo) ? logo : null);

    public static void Start()
    {
        _lastList = AppClock.UtcNow;
        CloudService.CertificateOf = job => (NameOf(job), Draw(job));
        WipeService.Ended += OnEnded;
        WipeService.QueueEnded += OnQueueEnded;
    }

    public static void Stop()
    {
        WipeService.Ended -= OnEnded;
        WipeService.QueueEnded -= OnQueueEnded;
        CloudService.CertificateOf = null;
    }

    /// <summary>"2026-12-19 ST4000NM0035 ZC1A4410 gelöscht.pdf".</summary>
    public static string NameOf(WipeJob job) => Harmless(string.Join(' ', new[]
    {
        (job.Finished ?? job.Created).ToLocalTime().ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture), Texts.Name(job.Model), job.Serial,
        job.State == WipeState.Erased ? T("gelöscht", "erased") : T("NICHT gelöscht", "NOT erased"),
    }.Where(part => part.Length > 0))) + ".pdf";

    public static byte[] Draw(WipeJob job)
    {
        using var stream = new MemoryStream();
        CertificateSheet.Write([job], stream, Look);
        return stream.ToArray();
    }

    /// <summary>The PDF of a job on this computer; written anew when it is not there (any more).</summary>
    public static string PathOf(WipeJob job)
    {
        if (job.CertificatePath.Length > 0 && File.Exists(job.CertificatePath))
        {
            return job.CertificatePath;
        }

        Directory.CreateDirectory(AppPaths.TempDirectory);
        var path = Path.Combine(AppPaths.TempDirectory, NameOf(job));
        CertificateSheet.Save([job], path, Look);
        return path;
    }

    /// <summary>Takes a picture as the logo of every certificate from now on (a copy: the original may go); null: that of ThixShred again.</summary>
    public static void ChooseLogo(string? path)
    {
        AccessPolicy.EnsureConfigurationEditable();
        if (path is null)
        {
            File.Delete(AppPaths.LogoFile);
            return;
        }

        using var picture = new FileInfo(path) is { Exists: true, Length: <= LargestLogo } ? SKBitmap.Decode(path) : null;
        if (picture is not { Width: > 15, Height: > 15 })
        {
            throw new BusinessException(T("Das ist kein brauchbares Bild. Nimm PNG oder JPG bis 10 MB.", "This is no usable picture. Take PNG or JPG up to 10 MB."), "Logo");
        }

        Directory.CreateDirectory(AppPaths.DataDirectory);
        using var data = picture.Encode(SKEncodedImageFormat.Png, 100);
        File.WriteAllBytes(AppPaths.LogoFile, data.ToArray());
    }

    /// <summary>The job is over: its certificate, at once and not on the thread that tells it.</summary>
    private static void OnEnded(object? sender, WipeJob job)
    {
        if (job.HasCertificate && SettingsService.Get().SavesCertificates)
        {
            _ = Task.Run(() => Save(job));
        }
    }

    private static void OnQueueEnded(object? sender, QueueSummary summary)
    {
        var since = _lastList;
        _lastList = AppClock.UtcNow;
        var jobs = WipeService.History.Where(job => job.HasCertificate && job.Finished > since).OrderBy(job => job.Finished).ToList();
        if (jobs.Count > 1 && SettingsService.Get().SavesCertificates)
        {
            _ = Task.Run(() => Try(() =>
            {
                var name = $"{AppClock.UtcNow.ToLocalTime():yyyy-MM-dd HHmm} {T("Übersicht", "List")} {Texts.Disks(jobs.Count)}";
                CertificateSheet.SaveList(jobs, Free(Harmless(name)));
            }));
        }
    }

    private static void Save(WipeJob job) => Try(() =>
    {
        string path;
        lock (Gate)
        {
            path = Free(Path.GetFileNameWithoutExtension(NameOf(job)));
            CertificateSheet.Save([job], path, Look);
        }

        WipeService.KeepCertificate(job.Id, path);
    });

    private static void Try(Action save)
    {
        try
        {
            save();
        }
        catch (Exception exception)
        {
            // whatever it is: a certificate that is missing must never be missing in silence
            Log.Error("A certificate could not be written", exception);
            Failed?.Invoke(null, F("Das Zertifikat ließ sich nicht in „{0}“ speichern: {1}", "The certificate could not be saved to “{0}”: {1}", Folder, exception.Message));
        }
    }

    /// <summary>A file that does not exist yet: a certificate is never overwritten.</summary>
    private static string Free(string name)
    {
        Directory.CreateDirectory(Folder);
        var path = Path.Combine(Folder, name + ".pdf");
        for (var number = 2; File.Exists(path); number++)
        {
            path = Path.Combine(Folder, $"{name} ({number}).pdf");
        }

        return path;
    }

    private static string Harmless(string name) => string.Concat(name.Select(character => char.IsControl(character) || "<>:\"/\\|?*".Contains(character) ? '-' : character)).Trim(' ', '.');
}
