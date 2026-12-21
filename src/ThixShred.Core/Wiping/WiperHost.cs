using System.Collections.Concurrent;
using System.IO.Pipes;
using ThixShred.Core.Infrastructure.Disks;
using ThixShred.Core.Models;

namespace ThixShred.Core.Wiping;

/// <summary>
/// The only part of ThixShred that writes to a disk: "ThixShred --disk-wiper &lt;pipe&gt;", started by the app with administrator rights (UAC on Windows, the password dialog of macOS). It connects to
/// the pipe of the app and erases what it is told to – every disk on a thread of its own, as many at once as the app starts – and stops everything when the app goes away. It believes nothing: right
/// before it opens a disk it looks itself whether the disk is the one that was meant, and whether the system runs from it.
/// </summary>
internal sealed class WiperHost
{
    public const string Argument = "--disk-wiper";

    private static readonly TimeSpan StatusEvery = TimeSpan.FromMilliseconds(400);

    /// <summary>How often the temperature of a disk is asked while it is erased; tests do not wait that long.</summary>
    internal static TimeSpan HealthEvery { get; set; } = TimeSpan.FromSeconds(20);

    /// <summary>A disk that hangs does not answer to a cancellation either; after this time the job is given up.</summary>
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(15);

    private readonly Stream _pipe;
    private readonly Func<IReadOnlyList<DiskDevice>> _list;
    private readonly Func<DiskDevice, WipeOrder, IWipeDisk> _open;
    private readonly Func<string, HealthReport> _readHealth;
    private readonly Func<string, HiddenArea>? _readHidden;
    private readonly Action<DiskDevice>? _release;
    private readonly ConcurrentDictionary<Guid, Job> _jobs = new();
    private readonly object _sending = new();
    private volatile bool _isOver;

    private WiperHost(Stream pipe, Func<IReadOnlyList<DiskDevice>> list, Func<DiskDevice, WipeOrder, IWipeDisk> open, Func<string, HealthReport> readHealth, Func<string, HiddenArea>? readHidden,
        Action<DiskDevice>? release) => (_pipe, _list, _open, _readHealth, _readHidden, _release) = (pipe, list, open, readHealth, readHidden, release);

    public static int Run(string pipeName)
    {
        using var pipe = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
        pipe.Connect(30_000);
        Serve(pipe, SystemDisks.List, (device, _) => SystemDisks.OpenForWiping(device), id => SystemDisks.ReadHealth(id, mayAskDirectly: true), SystemDisks.ReadHidden, SystemDisks.Release);
        return 0;
    }

    /// <summary>Works until the pipe closes.</summary>
    internal static void Serve(Stream pipe, Func<IReadOnlyList<DiskDevice>> list, Func<DiskDevice, WipeOrder, IWipeDisk> open, Func<string, HealthReport> readHealth, Func<string, HiddenArea>? readHidden = null, Action<DiskDevice>? release = null) =>
        new WiperHost(pipe, list, open, readHealth, readHidden, release).Serve();

    private void Serve()
    {
        new Thread(Report) { IsBackground = true, Name = "ThixShred status" }.Start();
        try
        {
            while (true)
            {
                Do(WiperProtocol.Receive<WiperRequest>(_pipe));
            }
        }
        catch (Exception exception) when (exception is IOException or InvalidDataException or ObjectDisposedException or OperationCanceledException)
        {
            // the app ended, or somebody sent nonsense: nothing more is written
        }

        _isOver = true;
        foreach (var job in _jobs.Values)
        {
            job.Cancel();
        }

        var deadline = DateTime.UtcNow + Patience;
        while (!_jobs.IsEmpty && DateTime.UtcNow < deadline)
        {
            Thread.Sleep(50);
        }
    }

    private void Do(WiperRequest request)
    {
        if (request is { Command: WiperCommand.Start, Order: { } order })
        {
            var job = new Job(this, order);
            if (_jobs.Values.Any(running => string.Equals(running.Order.DiskId, order.DiskId, StringComparison.OrdinalIgnoreCase)) || !_jobs.TryAdd(order.JobId, job))
            {
                Send(new WiperMessage(End: new WipeEnd(order.JobId, order.Stand, 0, WipeProblem.Refused, "This disk is being erased already.", false, null, null)));
                return;
            }

            job.Start();
        }
        else if (request.Command == WiperCommand.Health)
        {
            // a disk that does not answer holds up only its own question
            _ = Task.Run(() => Send(new WiperMessage(Health: new WiperHealth(request.JobId, request.DiskId, HealthOf(request.DiskId)))));
        }
        else if (request is { Command: WiperCommand.Release, Order: { } held })
        {
            _ = Task.Run(() => Send(new WiperMessage(Release: Release(request.JobId, held))));
        }
        else if (_jobs.TryGetValue(request.JobId, out var running))
        {
            switch (request.Command)
            {
                case WiperCommand.Pause:
                    running.Pause(true);
                    break;
                case WiperCommand.Resume:
                    running.Pause(false);
                    break;
                case WiperCommand.Cancel:
                    running.Cancel();
                    break;
            }
        }
    }

    /// <summary>The health with the hidden areas: not while a disk is written, only before, and not of a disk that hangs.</summary>
    private HealthReport WithHidden(HealthReport health, string id)
    {
        if (_readHidden is null || health.IsStuck)
        {
            return health;
        }

        var hidden = _readHidden(id);
        return health with { Hidden = hidden, IsStuck = hidden.IsStuck };
    }

    /// <summary>Takes the write protection of Windows away, after the same checks as before erasing: the disk that was meant, and not one of the system.</summary>
    private WiperRelease Release(Guid question, WipeOrder order)
    {
        try
        {
            var device = _list().FirstOrDefault(candidate => string.Equals(candidate.Id, order.DiskId, StringComparison.OrdinalIgnoreCase)) ?? throw new WipeRefusedException(WipeProblem.DiskGone, "The disk is no longer there.");
            if (device.Model != order.Model || device.Serial != order.Serial || device.Size != order.Size)
            {
                throw new WipeRefusedException(WipeProblem.OtherDisk, "Another disk was plugged in meanwhile.");
            }

            if (device.IsSystem || _release is null)
            {
                throw new WipeRefusedException(WipeProblem.Refused, "This disk is not released.");
            }

            _release(device);
            return new WiperRelease(question, WipeProblem.None, "");
        }
        catch (WipeRefusedException exception)
        {
            return new WiperRelease(question, exception.Problem, exception.Message);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            return new WiperRelease(question, WipeProblem.Other, exception.Message);
        }
    }

    /// <summary>Only of a disk the system lists.</summary>
    private HealthReport HealthOf(string id)
    {
        try
        {
            return _list().Any(device => string.Equals(device.Id, id, StringComparison.OrdinalIgnoreCase)) ? WithHidden(_readHealth(id), id) : new HealthReport();
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            return new HealthReport();
        }
    }

    private void Report()
    {
        var sinceHealth = TimeSpan.Zero;
        while (!_isOver)
        {
            Thread.Sleep(StatusEvery);
            sinceHealth += StatusEvery;
            if (sinceHealth >= HealthEvery)
            {
                sinceHealth = TimeSpan.Zero;
                foreach (var job in _jobs.Values)
                {
                    job.LookAtHealth();
                }
            }

            var running = _jobs.Values.Select(job => job.Status()).OfType<WipeStatus>().ToList();
            if (running.Count > 0)
            {
                Send(new WiperMessage(running));
            }
        }
    }

    private void Send(WiperMessage message)
    {
        lock (_sending)
        {
            try
            {
                WiperProtocol.Send(_pipe, message);
            }
            catch (Exception exception) when (exception is IOException or ObjectDisposedException or InvalidOperationException)
            {
                // the app went away: Serve ends
            }
        }
    }

    /// <summary>One disk with its thread.</summary>
    private sealed class Job(WiperHost host, WipeOrder order)
    {
        private readonly CancellationTokenSource _cancel = new();
        private HealthReport? _healthBefore;
        private HealthReport? _health;
        private bool _isHard;
        private int _isLooking;
        private int _isReported;
        private volatile bool _isPaused;
        private volatile WipeEngine? _engine;

        public WipeOrder Order => order;

        public void Start() => new Thread(Work) { IsBackground = true, Name = $"Erase {order.DiskId}" }.Start();

        /// <summary>Also while the disk is still being opened.</summary>
        public void Pause(bool isPaused)
        {
            _isPaused = isPaused;
            if (isPaused)
            {
                _engine?.Pause();
            }
            else
            {
                _engine?.Resume();
            }
        }

        public void Cancel()
        {
            if (_cancel.IsCancellationRequested)
            {
                return;
            }

            _cancel.Cancel();
            _ = Task.Delay(Patience).ContinueWith(_ => End(WipeProblem.Other, "The disk does not answer.", isCancelled: true), TaskScheduler.Default);
        }

        public WipeStatus? Status()
        {
            if (_engine is not { } engine)
            {
                return null;
            }

            var (fraction, live) = engine.Live();
            return new WipeStatus(order.JobId, engine.Stand(), fraction, live with { Temperature = _health?.Temperature }, engine.IsPaused, _healthBefore);
        }

        /// <summary>
        /// The temperature now; a hard disk that is too hot rests. A disk that does not answer holds up only this question, and it is the last one: Windows resets a dock that hangs, and with it every
        /// disk that is being erased in it.
        /// </summary>
        public void LookAtHealth()
        {
            if (_engine is null || _health is { IsStuck: true } || Interlocked.Exchange(ref _isLooking, 1) == 1)
            {
                return;
            }

            _ = Task.Run(() =>
            {
                try
                {
                    _health = host._readHealth(order.DiskId);
                    if (_health.IsStuck)
                    {
                        _engine?.Rest(false); // nobody will ever know that it has cooled down
                    }
                    else if (order.RestAt is { } limit && _isHard && _health.Temperature is { } temperature && (temperature >= limit || temperature <= limit - 5))
                    {
                        _engine?.Rest(temperature >= limit);
                    }
                }
                catch (Exception exception) when (exception is IOException or ObjectDisposedException or UnauthorizedAccessException)
                {
                    // the disk went, or the job has just ended
                }
                finally
                {
                    Interlocked.Exchange(ref _isLooking, 0);
                }
            });
        }

        private void Work()
        {
            try
            {
                var device = Find() ?? throw new WipeRefusedException(WipeProblem.DiskGone, "The disk is no longer there.");
                if (device.Model != order.Model || device.Serial != order.Serial || device.Size != order.Size)
                {
                    throw new WipeRefusedException(WipeProblem.OtherDisk, "Another disk was plugged in meanwhile.");
                }

                if (device.IsSystem)
                {
                    throw new WipeRefusedException(WipeProblem.Refused, "The running system needs this disk.");
                }

                _isHard = device.IsSolidState != true;
                _health = host._readHealth(order.DiskId);
                _healthBefore = host.WithHidden(_health, order.DiskId);
                _cancel.Token.ThrowIfCancellationRequested();
                using var claim = DiskClaim.Take(order.DiskId, Patience + Patience, _cancel.Token) ?? throw new WipeRefusedException(WipeProblem.Refused, "Another ThixShred is still writing to this disk.");
                using var disk = host._open(device, order);
                var engine = new WipeEngine(disk, order with { IsHard = device.IsSolidState == false }, () => Find()?.IsSameAs(device) == true);
                _engine = engine;
                if (_isPaused)
                {
                    engine.Pause();
                }

                engine.Run(_cancel.Token);
                disk.Flush();
                disk.Finish();
                End(WipeProblem.None, "");
            }
            catch (OperationCanceledException)
            {
                End(WipeProblem.None, "", isCancelled: true);
            }
            catch (WipeStoppedException exception)
            {
                End(exception.Problem, exception.Message);
            }
            catch (WipeRefusedException exception)
            {
                End(exception.Problem, exception.Message);
            }
            catch (UnauthorizedAccessException exception)
            {
                End(WipeProblem.WriteProtected, exception.Message);
            }
            catch (Exception exception)
            {
                // whatever it is: one disk that fails never ends the other thirty-nine
                End(WipeProblem.Other, $"{exception.GetType().Name}: {exception.Message}");
            }
        }

        private DiskDevice? Find() => host._list().FirstOrDefault(device => string.Equals(device.Id, order.DiskId, StringComparison.OrdinalIgnoreCase));

        private void End(WipeProblem problem, string detail, bool isCancelled = false)
        {
            if (Interlocked.Exchange(ref _isReported, 1) == 1)
            {
                return; // given up before
            }

            HealthReport? after = null;
            if (problem == WipeProblem.None && !isCancelled && _healthBefore is not { IsStuck: true, Source: SmartSource.None })
            {
                // also when it hung meanwhile: its own defects may have kept it busy, now it has nothing to do
                after = host._readHealth(order.DiskId);
            }

            var engine = _engine;
            _engine = null;
            host._jobs.TryRemove(order.JobId, out _);
            host.Send(new WiperMessage(End: new WipeEnd(order.JobId, engine?.Stand() ?? order.Stand, engine?.Live().Fraction ?? 0, problem, detail, isCancelled, _healthBefore, after)));
        }
    }
}
