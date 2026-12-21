using System.Security.Cryptography;
using ThixShred.Core.Infrastructure;
using ThixShred.Core.Models;
using ThixShred.Core.Platform;
using ThixShred.Core.Wiping;

namespace ThixShred.Core.Business;

/// <summary>The whole queue in numbers.</summary>
/// <param name="Speed">Bytes per second of all disks together.</param>
/// <param name="Fraction">What is done of everything in the queue, 0 to 1.</param>
/// <param name="RemainingSeconds">Until the last disk is done; null while it cannot be told.</param>
public sealed record QueueSummary(int Running, int Paused, int Waiting, int Interrupted, int Erased, int Bad, double Speed, double Fraction, double? RemainingSeconds)
{
    public int Open => Running + Paused + Waiting;
}

/// <summary>
/// The queue: which disks are erased, how, how many at once, and what became of them. One helper process with administrator rights does the work (<see cref="WiperHost"/>); this class decides what it
/// begins, keeps how far every job is – after a crash or a power cut it goes on from there –, and writes the log.
///
/// A job belongs to the disk that was confirmed. When that disk is unplugged, even for a moment, the job stops, and only the person can let it go on: docks exist that report the same serial number for
/// every disk.
/// </summary>
public static class WipeService
{
    private static readonly TimeSpan SaveEvery = TimeSpan.FromSeconds(20);

    private static readonly object Gate = new();
    private static readonly SemaphoreSlim Connecting = new(1, 1);
    private static readonly TimeSpan HealthPatience = TimeSpan.FromSeconds(25);

    private static readonly Dictionary<Guid, WipeLive> Lives = [];
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<Guid, TaskCompletionSource<HealthReport?>> HealthQuestions = new();
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<Guid, TaskCompletionSource<WiperRelease>> ReleaseQuestions = new();
    private static List<WipeJob>? _jobs;
    private static string? _jobsPath;
    private static WiperClient? _client;
    private static IDisposable? _awake;
    private static DateTime _saved = DateTime.MinValue;
    private static bool _isHeld;

    /// <summary>Jobs came, went or changed their state (any thread).</summary>
    public static event EventHandler? Changed;

    /// <summary>The numbers of the running jobs are new, about twice a second.</summary>
    public static event EventHandler? ProgressChanged;

    /// <summary>A job is over or needs the person.</summary>
    public static event EventHandler<WipeJob>? Ended;

    /// <summary>The last job that could run is done.</summary>
    public static event EventHandler<QueueSummary>? QueueEnded;

    /// <summary>The jobs of the queue, in the order they begin: those that work, those that wait, then what is done and not yet taken away.</summary>
    public static IReadOnlyList<WipeJob> Queue
    {
        get
        {
            lock (Gate)
            {
                return [.. Jobs().Where(job => !job.IsCleared)];
            }
        }
    }

    /// <summary>Everything that ended, the newest first.</summary>
    public static IReadOnlyList<WipeJob> History
    {
        get
        {
            lock (Gate)
            {
                return [.. Jobs().Where(job => job.IsFinished).OrderByDescending(job => job.Finished)];
            }
        }
    }

    /// <summary>Nothing new begins; what runs goes on.</summary>
    public static bool IsHeld => _isHeld;

    public static bool IsBusy
    {
        get
        {
            lock (Gate)
            {
                return Jobs().Any(job => job.IsActive);
            }
        }
    }

    public static WipeJob? Find(Guid id)
    {
        lock (Gate)
        {
            return Jobs().Find(job => job.Id == id);
        }
    }

    public static WipeLive LiveOf(Guid id)
    {
        lock (Gate)
        {
            return Lives.GetValueOrDefault(id) ?? new WipeLive();
        }
    }

    /// <summary>The job that has not ended and is for this disk.</summary>
    public static WipeJob? OpenJobOf(DiskDevice device)
    {
        lock (Gate)
        {
            return Jobs().Find(job => job is { IsFinished: false } && job.IsFor(device) && (device.Serial.Length > 0 || job.DiskId == device.Id));
        }
    }

    /// <summary>When this disk was erased last; a disk without a serial number cannot be recognised.</summary>
    public static WipeJob? LastErased(DiskDevice device)
    {
        lock (Gate)
        {
            return device.Serial.Length == 0 ? null : Jobs().FindLast(job => job.State == WipeState.Erased && job.IsFor(device));
        }
    }

    // ---- The queue ----------------------------------------------------------------------------------------------------------------------

    /// <summary>
    /// Puts disks into the queue; the first ones begin at once. The person has confirmed exactly these disks. The system asks for administrator rights the first time; when they are refused, nothing
    /// happens.
    /// </summary>
    public static async Task<IReadOnlyList<WipeJob>> AddAsync(IReadOnlyList<DiskDevice> devices, WipePlan plan, CancellationToken cancellationToken = default)
    {
        AccessPolicy.EnsureWipingAllowed();
        if (devices.Count == 0)
        {
            throw new BusinessException(T("Wähle mindestens eine Platte.", "Choose at least one disk."), "Disks");
        }

        if (!Enum.IsDefined(plan.Method) || !Enum.IsDefined(plan.Verification))
        {
            throw new BusinessException(T("Dieses Verfahren gibt es nicht.", "This method does not exist."), "Method");
        }

        EnsureWipeable(devices, plan.Method);
        await ConnectAsync(cancellationToken);
        var settings = SettingsService.RememberPlan(plan);
        var host = settings.ShowsComputer ? await Task.Run(HostReader.Get, cancellationToken) : [];
        List<WipeJob> added;
        lock (Gate)
        {
            EnsureWipeable(devices, plan.Method); // the question of the system may have taken minutes
            added = [.. devices.Select(device => new WipeJob
            {
                Id = Guid.NewGuid(), DiskId = device.Id, Model = device.Model, Serial = device.Serial, Size = device.Size, SectorSize = device.SectorSize, Bus = device.Bus, IsSolidState = device.IsSolidState,
                Contents = ContentsOf(device), Method = plan.Method, Verification = plan.Verification, Seed = Convert.ToHexString(RandomNumberGenerator.GetBytes(32)), Created = AppClock.UtcNow,
                Operator = settings.Operator, Performer = settings.Performer, Customer = plan.Customer ?? Party.Nobody, Host = settings.ShowsComputer ? host : [], Note = plan.Note.Trim(), Computer = AppInfo.MachineName, Version = AppInfo.Version,
                IsSimulated = SampleData.IsDemo,
            })];
            Jobs().AddRange(added);
            ShredStore.Save(added);
        }

        Pump();
        Changed?.Invoke(null, EventArgs.Empty);
        return added;
    }

    /// <summary>Stops a running disk after the block it writes; the others go on, and the next one that waits may begin.</summary>
    public static void Pause(IReadOnlyCollection<Guid> ids) => ChangeAll(ids, job => job.State == WipeState.Running, job =>
    {
        _client?.Send(WiperCommand.Pause, job.Id);
        return job with { State = WipeState.Paused };
    });

    /// <summary>
    /// Goes on with paused jobs at once, and puts interrupted ones back into the queue when their disk is there. The person has confirmed those once more. Returns why some could not go on.
    /// </summary>
    public static async Task<IReadOnlyList<string>> ContinueAsync(IReadOnlyCollection<Guid> ids, CancellationToken cancellationToken = default)
    {
        AccessPolicy.EnsureWipingAllowed();
        ChangeAll(ids, job => job.State == WipeState.Paused, job =>
        {
            _client?.Send(WiperCommand.Resume, job.Id);
            return job with { State = WipeState.Running };
        });

        var interrupted = Queue.Where(job => ids.Contains(job.Id) && job.State == WipeState.Interrupted).ToList();
        if (interrupted.Count == 0)
        {
            return [];
        }

        await ConnectAsync(cancellationToken);
        var problems = new List<string>();
        foreach (var job in interrupted)
        {
            var candidates = DiskService.Connected.Where(job.IsFor).ToList();
            var device = candidates.Count > 1 ? candidates.Find(candidate => candidate.Id == job.DiskId) : candidates.FirstOrDefault();
            if (device is null)
            {
                problems.Add(candidates.Count > 1
                    ? F("{0}: mehrere Platten melden dieselbe Seriennummer.", "{0}: several disks report the same serial number.", job.Model)
                    : F("{0}: die Platte ist nicht angeschlossen.", "{0}: the disk is not connected.", job.Model));
            }
            else if (device.IsSystem || device.IsReadOnly || device.IsHeldBack || DiskService.IsProtected(device))
            {
                problems.Add($"{job.Model}: {DiskService.WhyNot(device)}");
            }
            else
            {
                ChangeAll([job.Id], found => found.State == WipeState.Interrupted, found => found with { State = WipeState.Waiting, DiskId = device.Id, Problem = WipeProblem.None, Detail = "" });
            }
        }

        Pump();
        Changed?.Invoke(null, EventArgs.Empty);
        return problems;
    }

    /// <summary>Takes jobs out of the queue. A disk that was begun is not erased then, and its contents are partly gone.</summary>
    public static void Cancel(IReadOnlyCollection<Guid> ids)
    {
        ChangeAll(ids, job => job is { IsFinished: false, IsActive: false }, job => Finish(job, WipeState.Cancelled));
        foreach (var job in Queue.Where(job => ids.Contains(job.Id) && job.IsActive))
        {
            _client?.Send(WiperCommand.Cancel, job.Id);
        }

        Pump();
    }

    /// <summary>These begin next, in the order they had.</summary>
    public static void MoveToFront(IReadOnlyCollection<Guid> ids)
    {
        lock (Gate)
        {
            var jobs = Jobs();
            var chosen = jobs.Where(job => ids.Contains(job.Id) && job.State == WipeState.Waiting).ToList();
            var first = jobs.FindIndex(job => job.State == WipeState.Waiting);
            if (chosen.Count == 0 || first < 0)
            {
                return;
            }

            jobs.RemoveAll(chosen.Contains);
            jobs.InsertRange(first, chosen);
        }

        Changed?.Invoke(null, EventArgs.Empty);
    }

    /// <summary>Nothing new begins, or the queue goes on.</summary>
    public static void Hold(bool isHeld)
    {
        _isHeld = isHeld;
        Pump();
        Changed?.Invoke(null, EventArgs.Empty);
    }

    /// <summary>Takes everything that ended off the queue; it stays in the log.</summary>
    public static void ClearFinished() => ChangeAll([.. Queue.Select(job => job.Id)], job => job.IsFinished, job => job with { IsCleared = true });

    /// <summary>The PDF of a job was saved on this computer.</summary>
    internal static void KeepCertificate(Guid id, string path) => ChangeAll([id], job => job.IsFinished, job => job with { CertificatePath = path });

    /// <summary>The PDF of a job is in MatCloud.</summary>
    internal static void KeepCloudFile(Guid id, long fileId) => ChangeAll([id], job => job.IsFinished, job => job with { CloudFileId = fileId });

    /// <summary>Removes entries of the log for good.</summary>
    public static void DeleteHistory(IReadOnlyCollection<Guid> ids)
    {
        AccessPolicy.EnsureConfigurationEditable();
        lock (Gate)
        {
            var gone = Jobs().Where(job => ids.Contains(job.Id) && job.IsFinished).Select(job => job.Id).ToHashSet();
            Jobs().RemoveAll(job => gone.Contains(job.Id));
            ShredStore.Delete(gone);
        }

        Changed?.Invoke(null, EventArgs.Empty);
    }

    public static QueueSummary Summary()
    {
        lock (Gate)
        {
            var jobs = Jobs().Where(job => !job.IsCleared).ToList();
            var counted = jobs.Where(job => job.State is not (WipeState.Failed or WipeState.Cancelled)).ToList();
            var total = counted.Sum(WorkOf);
            return new QueueSummary(
                jobs.Count(job => job.State == WipeState.Running), jobs.Count(job => job.State == WipeState.Paused), jobs.Count(job => job.State == WipeState.Waiting),
                jobs.Count(job => job.State == WipeState.Interrupted), jobs.Count(job => job.State == WipeState.Erased), jobs.Count(job => job.State is WipeState.Failed or WipeState.Incomplete),
                jobs.Where(job => job.State == WipeState.Running).Sum(job => Lives.GetValueOrDefault(job.Id)?.Speed ?? 0),
                total > 0 ? counted.Sum(job => WorkOf(job) * (job.State is WipeState.Erased or WipeState.Incomplete ? 1 : job.Fraction)) / total : 0,
                RemainingOf(jobs));
        }
    }

    // ---- Estimates ----------------------------------------------------------------------------------------------------------------------

    /// <summary>How long a disk will take, from what such disks usually manage. Only a guess, and said so.</summary>
    public static double EstimateSeconds(DiskDevice device, WipeMethodId method, Verification verification) =>
        method == WipeMethodId.Firmware ? 60 : WorkOf(device.Size, method, verification) / UsualSpeed(device.Bus, device.IsSolidState, device.IsRemovable);

    private static double UsualSpeed(DiskBus bus, bool? isSolidState, bool isRemovable) => 1e6 * (bus switch
    {
        DiskBus.Nvme => 1500,
        DiskBus.SdCard => 25,
        DiskBus.Usb when isRemovable => 30,
        _ => isSolidState == true ? 400 : 150,
    });

    private static double WorkOf(WipeJob job) => WorkOf(job.Size, job.Method, job.Verification);

    private static double WorkOf(long size, WipeMethodId method, Verification verification) =>
        method == WipeMethodId.Firmware ? 1 : (double)size * (WipeMethods.PassCount(method) + verification switch { Verification.Full => 1, Verification.Sample => 0.1, _ => 0 });

    /// <summary>The disks that wait take the places of those that end, one after the other.</summary>
    private static double? RemainingOf(List<WipeJob> jobs)
    {
        var running = jobs.Where(job => job.State == WipeState.Running).Select(job => Lives.GetValueOrDefault(job.Id)?.RemainingSeconds).ToList();
        if (running.Count == 0 || running.Any(seconds => seconds is null))
        {
            return null;
        }

        var ends = new PriorityQueue<double, double>(running.Select(seconds => (seconds!.Value, seconds.Value)));
        var last = running.Max()!.Value;
        var limit = SettingsService.Get().MaximumAtOnce;
        foreach (var job in jobs.Where(job => job.State == WipeState.Waiting))
        {
            var begin = limit == 0 || ends.Count < limit ? 0 : ends.Dequeue();
            var end = begin + WorkOf(job) / UsualSpeed(job.Bus, job.IsSolidState, isRemovable: false);
            ends.Enqueue(end, end);
            last = Math.Max(last, end);
        }

        return last;
    }

    // ---- Start and end of the program ---------------------------------------------------------------------------------------------------

    /// <summary>ThixShred ends: the running jobs stop where they are and can go on next time.</summary>
    public static void Stop()
    {
        WiperClient? client;
        lock (Gate)
        {
            client = _client;
            _client = null;
            var stopped = new List<WipeJob>();
            var jobs = Jobs();
            for (var index = 0; index < jobs.Count; index++)
            {
                if (!jobs[index].IsFinished && jobs[index].State != WipeState.Interrupted)
                {
                    jobs[index] = jobs[index] with { State = WipeState.Interrupted, Problem = WipeProblem.Ended };
                    stopped.Add(jobs[index]);
                }
            }

            ShredStore.Save(stopped);
            Lives.Clear();
            LetSleep();
        }

        client?.Dispose(); // the helper process sees the pipe close and stops writing
    }

    /// <summary>Tests and the snapshots: the jobs are read anew.</summary>
    internal static void Reset()
    {
        WiperClient? client;
        lock (Gate)
        {
            (client, _client, _jobs, _isHeld) = (_client, null, null, false);
            Lives.Clear();
            LetSleep();
        }

        client?.Dispose();
    }

    /// <summary>The snapshots: jobs as if they ran.</summary>
    internal static void ShowSample(IReadOnlyList<(WipeJob Job, WipeLive Live)> samples)
    {
        lock (Gate)
        {
            _jobs = [.. samples.Select(sample => sample.Job)];
            _jobsPath = AppPaths.DatabaseFile;
            Lives.Clear();
            foreach (var (job, live) in samples)
            {
                Lives[job.Id] = live;
            }
        }

        Changed?.Invoke(null, EventArgs.Empty);
    }

    /// <summary>The disks are others now: what waits for a disk that went needs the person.</summary>
    internal static void OnDisksChanged()
    {
        var connected = DiskService.Connected;
        List<Guid> gone;
        lock (Gate)
        {
            gone = [.. Jobs().Where(job => job.State == WipeState.Waiting && !connected.Any(device => device.Id == job.DiskId && job.IsFor(device))).Select(job => job.Id)];
        }

        if (gone.Count > 0)
        {
            ChangeAll(gone, job => job.State == WipeState.Waiting, job => job with { State = WipeState.Interrupted, Problem = WipeProblem.DiskGone });
        }
    }

    // ---- The helper process -------------------------------------------------------------------------------------------------------------

    /// <summary>The helper process runs: what it is asked, it asks the disks with administrator rights.</summary>
    internal static bool IsHelperRunning => _client is { IsLost: false };

    /// <summary>Asks the helper process for the SMART values of a disk; null when it does not run or does not answer in time.</summary>
    internal static async Task<HealthReport?> AskHealthAsync(string diskId)
    {
        if (_client is not { IsLost: false } client)
        {
            return null;
        }

        var question = Guid.NewGuid();
        var answer = new TaskCompletionSource<HealthReport?>(TaskCreationOptions.RunContinuationsAsynchronously);
        HealthQuestions[question] = answer;
        try
        {
            client.AskHealth(question, diskId);
            return await answer.Task.WaitAsync(HealthPatience).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            return null;
        }
        finally
        {
            HealthQuestions.TryRemove(question, out _);
        }
    }

    /// <summary>
    /// Takes the write protection of Windows ("offline", "read-only") away from these disks; the person has confirmed it. Returns why some kept it. Nothing is written to the disks by this, but from then
    /// on Windows may.
    /// </summary>
    public static async Task<IReadOnlyList<string>> ReleaseAsync(IReadOnlyCollection<DiskDevice> devices, CancellationToken cancellationToken = default)
    {
        if (AccessPolicy.IsWipingDisabled)
        {
            throw new BusinessException(T("Das Löschen wurde von einem Administrator gesperrt.", "Erasing has been blocked by an administrator."));
        }

        await ConnectAsync(cancellationToken).ConfigureAwait(false);
        var problems = new List<string>();
        foreach (var device in devices.Where(device => device is { IsHeldBack: true, IsSystem: false }))
        {
            var question = Guid.NewGuid();
            var answer = new TaskCompletionSource<WiperRelease>(TaskCreationOptions.RunContinuationsAsynchronously);
            ReleaseQuestions[question] = answer;
            try
            {
                _client?.Release(question, new WipeOrder { DiskId = device.Id, Model = device.Model, Serial = device.Serial, Size = device.Size });
                var release = await answer.Task.WaitAsync(HealthPatience, cancellationToken).ConfigureAwait(false);
                if (release.Problem != WipeProblem.None)
                {
                    Log.Warning($"{device.Id} was not released: {release.Problem} {release.Detail}");
                    problems.Add(release.Problem switch
                    {
                        WipeProblem.DiskGone => F("{0}: die Platte ist nicht mehr da.", "{0}: the disk is no longer there.", device.Model),
                        WipeProblem.OtherDisk => F("{0}: inzwischen steckt dort eine andere Platte.", "{0}: another disk is plugged in there now.", device.Model),
                        _ => F("{0}: Windows hat den Schreibschutz nicht aufgehoben.", "{0}: Windows did not remove the write protection.", device.Model),
                    });
                }
            }
            catch (TimeoutException)
            {
                problems.Add(F("{0}: keine Antwort.", "{0}: no answer.", device.Model));
            }
            finally
            {
                ReleaseQuestions.TryRemove(question, out _);
            }
        }

        await Task.Run(DiskService.Refresh, CancellationToken.None).ConfigureAwait(false);
        return problems;
    }

    /// <summary>Starts the helper process if it does not run: the system asks the person for administrator rights.</summary>
    internal static async Task ConnectAsync(CancellationToken cancellationToken)
    {
        await Connecting.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_client is { IsLost: false })
            {
                return;
            }

            var client = new WiperClient(await ElevatedHelper.StartAsync(cancellationToken).ConfigureAwait(false));
            client.Received += message => OnReceived(client, message);
            client.Lost += OnLost;
            lock (Gate)
            {
                _client = client;
            }

            client.Listen();
        }
        finally
        {
            Connecting.Release();
        }
    }

    /// <summary>Begins as many jobs as may run.</summary>
    private static void Pump()
    {
        var limit = SettingsService.Get().MaximumAtOnce;
        var restAt = SettingsService.Get().RestAt;
        var begun = new List<WipeOrder>();
        lock (Gate)
        {
            if (_client is not { IsLost: false } || _isHeld)
            {
                return;
            }

            var jobs = Jobs();
            var running = jobs.Count(job => job.State == WipeState.Running);
            for (var index = 0; index < jobs.Count && (limit == 0 || running < limit); index++)
            {
                if (jobs[index] is not { State: WipeState.Waiting } job)
                {
                    continue;
                }

                jobs[index] = job with { State = WipeState.Running, Started = job.Started ?? AppClock.UtcNow };
                ShredStore.Save([jobs[index]]);
                begun.Add(new WipeOrder
                {
                    JobId = job.Id, DiskId = job.DiskId, Model = job.Model, Serial = job.Serial, Size = job.Size, Method = job.Method, Verification = job.Verification, Seed = job.Seed,
                    RestAt = restAt == 0 ? null : restAt,
                    Stand = new WipeStand
                    {
                        Phase = job.Phase, Pass = job.Pass, Offset = job.Offset, Processed = job.Processed, ActiveSeconds = job.ActiveSeconds, PassSeconds = job.PassSeconds, Passes = job.Passes,
                        Unwritten = job.Unwritten, Unverified = job.Unverified, Unreadable = job.Unreadable, Compared = job.Compared, Retries = job.Retries, FlushErrors = job.FlushErrors,
                    },
                });
                running++;
            }

            if (begun.Count > 0)
            {
                _awake ??= KeepAwake.Hold();
            }
        }

        foreach (var order in begun)
        {
            _client?.Start(order);
        }

        if (begun.Count > 0)
        {
            Changed?.Invoke(null, EventArgs.Empty);
        }
    }

    /// <summary>The settings changed: more disks may run at once.</summary>
    internal static void OnSettingsChanged() => Pump();

    private static void OnReceived(WiperClient client, WiperMessage message)
    {
        if (client != _client)
        {
            return;
        }

        if (message.Health is { } health && HealthQuestions.TryGetValue(health.JobId, out var waiting))
        {
            waiting.TrySetResult(health.Health);
        }

        if (message.Release is { } release && ReleaseQuestions.TryGetValue(release.JobId, out var held))
        {
            held.TrySetResult(release);
        }

        if (message.Running is { } running)
        {
            var misunderstood = new List<(WiperCommand Command, Guid Id)>();
            lock (Gate)
            {
                var jobs = Jobs();
                foreach (var status in running)
                {
                    var index = jobs.FindIndex(job => job.Id == status.JobId);
                    if (index >= 0 && jobs[index].IsActive)
                    {
                        if (status.IsPaused != (jobs[index].State == WipeState.Paused))
                        {
                            // the helper process got the two commands the other way round, or one before it knew the job
                            misunderstood.Add((status.IsPaused ? WiperCommand.Resume : WiperCommand.Pause, status.JobId));
                        }

                        Lives[status.JobId] = status.Live;
                        jobs[index] = Take(jobs[index], status.Stand, status.Fraction, status.Live.Speed, status.Live.Temperature) with { HealthBefore = jobs[index].HealthBefore ?? status.HealthBefore };
                    }
                }

                if (DateTime.UtcNow - _saved > SaveEvery)
                {
                    _saved = DateTime.UtcNow;
                    ShredStore.Save([.. jobs.Where(job => job.IsActive)]);
                }
            }

            misunderstood.ForEach(command => client.Send(command.Command, command.Id));
            ProgressChanged?.Invoke(null, EventArgs.Empty);
        }

        if (message.End is { } end)
        {
            OnEnd(end);
        }
    }

    private static void OnEnd(WipeEnd end)
    {
        WipeJob? ended = null;
        QueueSummary? summary = null;
        lock (Gate)
        {
            var jobs = Jobs();
            var index = jobs.FindIndex(job => job.Id == end.JobId);
            if (index < 0 || !jobs[index].IsActive)
            {
                return;
            }

            var job = Take(jobs[index], end.Stand, end.Fraction, 0, null) with
            {
                Problem = end.Problem, Detail = end.Detail, HealthBefore = jobs[index].HealthBefore ?? end.HealthBefore, HealthAfter = end.HealthAfter,
            };
            job = end switch
            {
                { IsCancelled: true } => Finish(job, WipeState.Cancelled),
                { Problem: WipeProblem.DiskGone } => job with { State = WipeState.Interrupted },
                { Problem: not WipeProblem.None } => Finish(job, WipeState.Failed),
                _ => Finish(job, job.Unwritten.Count == 0 && job.Unverified.Count == 0 ? WipeState.Erased : WipeState.Incomplete) with { Fraction = 1 },
            };
            jobs[index] = ended = job;
            Lives.Remove(job.Id);
            ShredStore.Save([job]);
            if (!jobs.Exists(other => other.IsActive))
            {
                LetSleep();
            }
        }

        Log.Info($"{ended.Model} ({ended.Serial}): {ended.State} {ended.Problem} {ended.Detail}");
        if ((end.HealthAfter ?? end.HealthBefore) is { } health)
        {
            SmartService.Take(ended, health);
        }

        Pump();
        lock (Gate)
        {
            if (!Jobs().Exists(job => job.IsActive || job.State == WipeState.Waiting))
            {
                summary = Summary();
            }
        }

        Changed?.Invoke(null, EventArgs.Empty);
        Ended?.Invoke(null, ended);
        if (summary is not null)
        {
            QueueEnded?.Invoke(null, summary);
        }
    }

    /// <summary>The helper process is gone (somebody ended it, or it crashed): nothing is written any more.</summary>
    private static void OnLost(WiperClient client)
    {
        lock (Gate)
        {
            if (_client != client)
            {
                return; // ThixShred ended it itself
            }

            _client = null;
            Lives.Clear();
            LetSleep();
        }

        Log.Warning("The helper process ended");
        ChangeAll([.. Queue.Select(job => job.Id)], job => job.IsActive || job.State == WipeState.Waiting, job => job with { State = WipeState.Interrupted, Problem = WipeProblem.Ended });
    }

    // ---- Small things -------------------------------------------------------------------------------------------------------------------

    private static void EnsureWipeable(IReadOnlyList<DiskDevice> devices, WipeMethodId method)
    {
        foreach (var device in devices)
        {
            var now = DiskService.Connected.FirstOrDefault(connected => connected.Id == device.Id);
            if (now is null || !now.IsSameAs(device))
            {
                throw new BusinessException(F("„{0}“ ist nicht mehr angeschlossen.", "“{0}” is no longer connected.", device.Model), "Disks");
            }

            if (DiskService.WhyNot(now) is { } reason)
            {
                throw new BusinessException($"{device.Model}: {reason}", "Disks");
            }

            if (method == WipeMethodId.Firmware && !DiskService.CanEraseItself(now))
            {
                throw new BusinessException(F("„{0}“ kann sich nicht selbst löschen. Das geht nur mit NVMe-SSDs und ab Windows 11.", "“{0}” cannot erase itself. Only NVMe SSDs can, from Windows 11 on.", device.Model), "Method");
            }
        }
    }

    private static string ContentsOf(DiskDevice device) => string.Join(", ", device.Volumes.Where(volume => volume.MountPoint.Length > 0 || volume.Label.Length > 0)
        .Select(volume => $"{volume.MountPoint} {volume.Label}".Trim()));

    private static WipeJob Take(WipeJob job, WipeStand stand, double fraction, double speed, int? temperature)
    {

        return job with
        {
            Phase = stand.Phase, Pass = stand.Pass, Offset = stand.Offset, Processed = stand.Processed, ActiveSeconds = stand.ActiveSeconds, PassSeconds = stand.PassSeconds, Passes = stand.Passes,
            Unwritten = stand.Unwritten, Unverified = stand.Unverified, Unreadable = stand.Unreadable, Compared = stand.Compared, Retries = stand.Retries, FlushErrors = stand.FlushErrors, Fraction = fraction,
            Curve = With(job.Curve, fraction, speed), Heat = With(job.Heat, fraction, temperature ?? 0),
        };
    }

    /// <summary>The value belongs to this point of the progress.</summary>
    private static IReadOnlyList<float> With(IReadOnlyList<float> curve, double fraction, double value)
    {
        if (value <= 0)
        {
            return curve;
        }

        var points = curve.Count == WipeJob.CurvePoints ? curve.ToArray() : new float[WipeJob.CurvePoints];
        points[Math.Clamp((int)(fraction * WipeJob.CurvePoints), 0, WipeJob.CurvePoints - 1)] = (float)value;
        return points;
    }

    private static WipeJob Finish(WipeJob job, WipeState state) => job with { State = state, Finished = AppClock.UtcNow };

    private static void ChangeAll(IReadOnlyCollection<Guid> ids, Func<WipeJob, bool> isMeant, Func<WipeJob, WipeJob> change)
    {
        var changed = new List<WipeJob>();
        lock (Gate)
        {
            var jobs = Jobs();
            for (var index = 0; index < jobs.Count; index++)
            {
                if (ids.Contains(jobs[index].Id) && isMeant(jobs[index]))
                {
                    changed.Add(jobs[index] = change(jobs[index]));
                }
            }

            ShredStore.Save(changed);
        }

        if (changed.Count > 0)
        {
            Pump();
            Changed?.Invoke(null, EventArgs.Empty);
        }
    }

    private static void LetSleep()
    {
        _awake?.Dispose();
        _awake = null;
    }

    /// <summary>All jobs; what was open when ThixShred ended last time waits for the person.</summary>
    private static List<WipeJob> Jobs()
    {
        if (_jobs is null || _jobsPath != AppPaths.DatabaseFile)
        {
            _jobsPath = AppPaths.DatabaseFile;
            _jobs = [.. ShredStore.LoadJobs().Select(job => job.IsFinished || job.State == WipeState.Interrupted ? job : job with { State = WipeState.Interrupted, Problem = WipeProblem.Ended })];
        }

        return _jobs;
    }
}
