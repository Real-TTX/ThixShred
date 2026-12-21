using System.Diagnostics;
using System.Security.Cryptography;
using ThixShred.Core.Models;

namespace ThixShred.Core.Wiping;

/// <summary>The job cannot go on; the stand is where it can be taken up again.</summary>
internal sealed class WipeStoppedException(WipeProblem problem, string message) : Exception(message)
{
    public WipeProblem Problem { get; } = problem;
}

/// <summary>
/// Erases one disk: writes the passes of its method from the first to the last sector, then reads back what the verification wants. It knows nothing of the system, only the open disk; every disk has
/// an engine and a thread of its own, so a slow one holds nobody up. Nothing that could not be written or read back is ever passed over in silence: it ends in <see cref="WipeStand.Unwritten"/> or
/// <see cref="WipeStand.Unverified"/>.
/// </summary>
/// <param name="isThere">Whether the system still lists this very disk.</param>
internal sealed class WipeEngine(IWipeDisk disk, WipeOrder order, Func<bool> isThere)
{
    /// <summary>Large enough that the disk never waits for the next one, small enough that pausing works at once.</summary>
    public const int Block = 4 * 1024 * 1024;

    /// <summary>The smallest part a defect costs: a physical sector of today's disks.</summary>
    public const int Unit = 4096;

    private const int Piece = 64 * 1024;

    /// <summary>What was written last may have been in the cache of the disk when the power went: going on begins before it.</summary>
    private const long StepBack = 256L * 1024 * 1024;

    private const int Probe = 1024 * 1024;

    private const int MaximumRanges = 1000;
    private const long MaximumDefects = 64L * 1024 * 1024;

    /// <summary>After so many failures in a row the disk is asked whether it is still there.</summary>
    private const int SuspiciousFailures = 8;

    private static readonly TimeSpan MaximumDefectTime = TimeSpan.FromHours(1);

    private readonly byte[] _seed = Convert.FromHexString(order.Seed);
    private readonly object _gate = new();
    private readonly ManualResetEventSlim _go = new(true);
    private readonly Queue<(double Seconds, long Bytes)> _recent = new();
    private readonly Queue<(double Seconds, long Bytes)> _longer = new();
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private readonly Stopwatch _defectTime = new();

    private RangeList _unwritten = new(order.Stand.Unwritten);
    private RangeList _unverified = new(order.Stand.Unverified);
    private RangeList _unreadable = new(order.Stand.Unreadable);

    /// <summary>A job that an older version began has places of which nobody wrote down why they are not confirmed.</summary>
    private readonly bool _knowsWhy = order.Stand.Unreadable is not null || order.Stand.Unverified.Count == 0;
    private readonly List<PassRecord> _passes = [.. order.Stand.Passes];
    private WipePhase _phase = order.Method == WipeMethodId.Firmware ? WipePhase.Firmware : order.Stand.Phase;
    private int _pass = order.Stand.Pass;
    private long _offset = order.Stand.Offset;
    private long _processed = order.Stand.Processed;
    private double _active = order.Stand.ActiveSeconds;
    private double _passSeconds = order.Stand.PassSeconds;
    private long _compared = order.Stand.Compared;
    private int _retries = order.Stand.Retries;
    private int _flushErrors = order.Stand.FlushErrors;
    private long _verified;
    private long _toVerify;
    private double _lastSign;
    private bool _isPaused;
    private bool _isTooHot;
    private int _failures;
    private (long Offset, IReadOnlyList<ByteRange> Unwritten, IReadOnlyList<ByteRange> Unverified, IReadOnlyList<ByteRange> Unreadable)? _beforeFailures;

    public bool IsPaused => _isPaused;

    /// <summary>The whole job; returns when the disk is erased, throws when it has to stop.</summary>
    public void Run(CancellationToken cancellationToken)
    {
        if (order.Method == WipeMethodId.Firmware)
        {
            EraseItself(cancellationToken);
            return;
        }

        var passes = WipeMethods.Passes(order.Method, _seed);
        if (passes.Count == 0)
        {
            throw new WipeStoppedException(WipeProblem.NotSupported, "The method has no passes.");
        }

        var places = SampleMap.Create(disk.Length, order.Verification, _seed);
        lock (_gate)
        {
            _toVerify = places.Sum(place => place.Length);
        }

        GoOn(passes);
        while (_phase == WipePhase.Write && _pass < passes.Count)
        {
            WritePass(passes[_pass], cancellationToken);
            Flush();
            lock (_gate)
            {
                _passes.Add(new PassRecord(WipePhase.Write, _pass + 1, passes[_pass].Name, disk.Length, _passSeconds));
                _passSeconds = 0;
                _pass++;
                _offset = 0;
                if (_pass == passes.Count)
                {
                    _phase = WipePhase.Verify;
                }
            }
        }

        Verify(passes[^1], passes.Count - 1, places, cancellationToken);
    }

    /// <summary>Stops after the block that is being written, until <see cref="Resume"/>.</summary>
    public void Pause()
    {
        lock (_gate)
        {
            _isPaused = true;
            _go.Reset();
        }
    }

    public void Resume()
    {
        lock (_gate)
        {
            _isPaused = false;
            if (!_isTooHot)
            {
                _go.Set();
            }
        }
    }

    /// <summary>The disk is too hot (it waits) or has cooled down (it goes on).</summary>
    public void Rest(bool isTooHot)
    {
        lock (_gate)
        {
            _isTooHot = isTooHot;
            if (isTooHot)
            {
                _go.Reset();
            }
            else if (!_isPaused)
            {
                _go.Set();
            }
        }
    }

    public WipeStand Stand()
    {
        lock (_gate)
        {
            return new WipeStand
            {
                Phase = _phase, Pass = _pass, Offset = _offset, Processed = _processed, ActiveSeconds = _active, PassSeconds = _passSeconds, Passes = [.. _passes],
                Unwritten = _unwritten.ToList(), Unverified = _unverified.ToList(), Unreadable = _knowsWhy ? _unreadable.ToList() : null, Compared = _compared, Retries = _retries, FlushErrors = _flushErrors,
            };
        }
    }

    public (double Fraction, WipeLive Live) Live()
    {
        lock (_gate)
        {
            var isWaiting = _isPaused || _isTooHot;
            var now = _clock.Elapsed.TotalSeconds;
            var total = Total;
            var done = Done;
            var speed = isWaiting ? 0 : SpeedOf(_recent, now);
            var steady = SpeedOf(_longer, _longer.Count > 0 ? _longer.Last().Seconds : now);
            return (total > 0 ? Math.Clamp((double)done / total, 0, 1) : 0, new WipeLive
            {
                Speed = speed,
                RemainingSeconds = _phase == WipePhase.Firmware ? null : done >= total ? 0 : steady > 0 ? RemainingAt(steady) : null,
                IsTooHot = _isTooHot,
                SilentSeconds = isWaiting ? 0 : Math.Max(0, now - _lastSign),
            });
        }
    }

    private long Total => order.Method == WipeMethodId.Firmware ? 0 : WipeMethods.PassCount(order.Method) * disk.Length + _toVerify;

    private long Done => _phase == WipePhase.Verify ? WipeMethods.PassCount(order.Method) * disk.Length + _verified : _pass * disk.Length + _offset;

    private double RemainingAt(double speed)
    {
        if (!order.IsHard)
        {
            return (Total - Done) / speed;
        }

        var place = (double)_offset / disk.Length;
        var atBeginning = speed / DiskZones.SpeedAt(place);
        var whole = DiskZones.TimeBetween(0, 1);
        var rest = DiskZones.TimeBetween(place, 1);
        return (_phase == WipePhase.Verify ? _toVerify * rest : disk.Length * (rest + (WipeMethods.PassCount(order.Method) - 1 - _pass) * whole) + _toVerify * whole) / atBeginning;
    }

    private static double SpeedOf(Queue<(double Seconds, long Bytes)> samples, double now) =>
        samples.Count > 1 && now - samples.Peek().Seconds > 0.5 ? (samples.Last().Bytes - samples.Peek().Bytes) / (now - samples.Peek().Seconds) : 0;

    // ---- Writing ------------------------------------------------------------------------------------------------------------------------

    private void WritePass(WipePass pass, CancellationToken cancellationToken)
    {
        using var pattern = new PassPattern(pass, _seed, _pass);
        using var first = new AlignedBuffer(Block);
        using var second = new AlignedBuffer(Block);
        var (current, next) = (first, pattern.IsConstant ? first : second);
        pattern.Fill(current.Span, _offset);
        while (_offset < disk.Length)
        {
            WaitAndCheck(cancellationToken);
            var offset = _offset;
            var length = (int)Math.Min(Block, disk.Length - offset);

            // the next block is made while this one is written
            var making = pattern.IsConstant || offset + length >= disk.Length ? null : Task.Run(() => pattern.Fill(next.Span, offset + Block), CancellationToken.None);
            try
            {
                Work(() => Write(offset, current.Span[..length]), length);
            }
            finally
            {
                making?.GetAwaiter().GetResult();
            }

            lock (_gate)
            {
                _offset = offset + length;
            }

            (current, next) = (next, current);
        }
    }

    private void Write(long offset, ReadOnlySpan<byte> data)
    {
        if (TryWrite(offset, data, isLast: false))
        {
            return;
        }

        // somewhere in this block the disk refuses: the healthy parts are written, only the defect itself is left out
        _defectTime.Start();
        for (var piece = 0; piece < data.Length; piece += Piece)
        {
            var length = Math.Min(Piece, data.Length - piece);
            if (TryWrite(offset + piece, data.Slice(piece, length), isLast: false))
            {
                continue;
            }

            for (var unit = 0; unit < length; unit += Unit)
            {
                var small = Math.Min(Unit, length - unit);
                if (!TryWrite(offset + piece + unit, data.Slice(piece + unit, small), isLast: true))
                {
                    lock (_gate)
                    {
                        _unwritten.Add(offset + piece + unit, small);
                    }

                    EnsureBearable(_unwritten);
                }
            }
        }

        _defectTime.Stop();
    }

    private bool TryWrite(long offset, ReadOnlySpan<byte> data, bool isLast)
    {
        try
        {
            disk.Write(offset, data);
            Succeeded();
            return true;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            if (IsRefusal(exception))
            {
                throw new WipeStoppedException(WipeProblem.WriteProtected, exception.Message);
            }

            Failed(exception, isLast);
            return false;
        }
    }

    private void Flush()
    {
        try
        {
            Work(disk.Flush, 0);
        }
        catch (IOException exception)
        {
            // the cache could not be emptied: nobody knows what is on the disk
            lock (_gate)
            {
                _flushErrors++;
            }

            EnsureThere(exception);
            throw new WipeStoppedException(WipeProblem.Other, exception.Message);
        }
    }

    // ---- Reading back -------------------------------------------------------------------------------------------------------------------

    private void Verify(WipePass pass, int number, IReadOnlyList<ByteRange> places, CancellationToken cancellationToken)
    {
        if (places.Count == 0)
        {
            return;
        }

        lock (_gate)
        {
            _verified = places.Sum(place => Math.Clamp(_offset - place.Start, 0, place.Length));
            _recent.Clear();
            _longer.Clear();
        }

        using var pattern = new PassPattern(pass, _seed, number);
        using var expected = new AlignedBuffer(Block);
        using var read = new AlignedBuffer(Block);
        foreach (var place in places.Where(place => place.End > _offset))
        {
            for (var at = Math.Max(place.Start, _offset); at < place.End;)
            {
                WaitAndCheck(cancellationToken);
                var offset = at;
                var length = (int)Math.Min(Block, place.End - at);
                Work(() =>
                {
                    pattern.FillOwn(expected.Span[..length], offset);
                    Compare(offset, read.Span[..length], expected.Span[..length]);
                }, length);
                at += length;
                lock (_gate)
                {
                    _offset = at;
                    _verified += length;
                    _compared += length;
                }
            }
        }

        lock (_gate)
        {
            _passes.Add(new PassRecord(WipePhase.Verify, 1, "", _toVerify, _passSeconds));
            _passSeconds = 0;
            _offset = disk.Length;
        }
    }

    private void Compare(long offset, Span<byte> buffer, ReadOnlySpan<byte> expected)
    {
        if (TryRead(offset, buffer, isLast: false))
        {
            if (buffer.SequenceEqual(expected))
            {
                return;
            }
        }
        else
        {
            _defectTime.Start();
            for (var piece = 0; piece < buffer.Length; piece += Piece)
            {
                var length = Math.Min(Piece, buffer.Length - piece);
                if (TryRead(offset + piece, buffer.Slice(piece, length), isLast: false))
                {
                    continue;
                }

                for (var unit = piece; unit < piece + length; unit += Unit)
                {
                    var small = Math.Min(Unit, piece + length - unit);
                    if (!TryRead(offset + unit, buffer.Slice(unit, small), isLast: true))
                    {
                        buffer[unit] = (byte)~expected[unit]; // not readable is not proven
                        lock (_gate)
                        {
                            _unreadable.Add(offset + unit, small);
                        }
                    }
                }
            }

            _defectTime.Stop();
        }

        for (var unit = 0; unit < buffer.Length; unit += Unit)
        {
            var small = Math.Min(Unit, buffer.Length - unit);
            if (!buffer.Slice(unit, small).SequenceEqual(expected.Slice(unit, small)))
            {
                lock (_gate)
                {
                    _unverified.Add(offset + unit, small);
                }
            }
        }

        EnsureBearable(_unverified, long.MaxValue);
    }

    private bool TryRead(long offset, Span<byte> buffer, bool isLast)
    {
        try
        {
            disk.Read(offset, buffer);
            Succeeded();
            return true;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            Failed(exception, isLast);
            return false;
        }
    }

    // ---- Going on -----------------------------------------------------------------------------------------------------------------------

    /// <summary>
    /// A job that goes on first looks whether its own bytes are on the disk, right before the place where it goes on. If not, this is another disk – a dock may report the same serial number for every
    /// one –, and nothing is written to it.
    /// </summary>
    private void GoOn(IReadOnlyList<WipePass> passes)
    {
        if (order.Stand.IsBeginning)
        {
            return;
        }

        var (pass, place) = (passes.Count - 1, disk.Length / 2);
        if (_phase == WipePhase.Write)
        {
            _pass = Math.Clamp(_pass, 0, passes.Count - 1);
            var reached = Math.Min(_offset, disk.Length);
            _offset = Math.Max(0, reached - StepBack) / Block * Block;

            // before the place it goes on from lies the pass that was being written; near the beginning of the disk the end of it tells more: there the pass before still stands
            (pass, place) = _offset > 0 ? (_pass, _offset - Probe) : _pass > 0 && reached <= disk.Length - Probe ? (_pass - 1, disk.Length - Probe) : (_pass, 0);
        }

        if (!Holds(passes[pass], pass, Math.Max(0, place / Unit * Unit)))
        {
            throw new WipeStoppedException(WipeProblem.OtherDisk, "What this job wrote is not on the disk.");
        }
    }

    /// <summary>Whether the bytes of a pass stand at this place. Known defects are left out; when nothing is left to compare, the answer is no.</summary>
    private bool Holds(WipePass pass, int number, long place)
    {
        var length = (int)Math.Min(Probe, disk.Length - place) / Unit * Unit;
        if (length <= 0)
        {
            return false;
        }

        using var pattern = new PassPattern(pass, _seed, number);
        using var expected = new AlignedBuffer(length);
        using var found = new AlignedBuffer(length);
        pattern.Fill(expected.Span, place);
        try
        {
            disk.Read(place, found.Span);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            EnsureThere(exception);
            return false;
        }

        var compared = 0;
        for (var unit = 0; unit < length; unit += Unit)
        {
            if (_unwritten.Touches(place + unit, Unit) || _unverified.Touches(place + unit, Unit))
            {
                continue;
            }

            if (!found.Span.Slice(unit, Unit).SequenceEqual(expected.Span.Slice(unit, Unit)))
            {
                return false;
            }

            compared++;
        }

        return compared > 0;
    }

    // ---- The disk erases itself ---------------------------------------------------------------------------------------------------------

    /// <summary>
    /// The command of the disk, and the only proof there is for it: blocks with contents, spread over the disk, are read before and after. One that is still the same means that nothing was erased.
    /// What the disk gives back for erased blocks is its own business – zeros, ones or noise.
    /// </summary>
    private void EraseItself(CancellationToken cancellationToken)
    {
        var places = SampleMap.Blocks(disk.Length, Unit, _seed);
        var before = new Dictionary<long, string>();
        using var buffer = new AlignedBuffer(Unit);
        foreach (var place in places)
        {
            WaitAndCheck(cancellationToken);
            if (TryRead(place, buffer.Span, isLast: true) && buffer.Span.IndexOfAnyExcept(buffer.Span[0]) >= 0)
            {
                before[place] = Convert.ToHexString(SHA256.HashData(buffer.Span));
            }
        }

        cancellationToken.ThrowIfCancellationRequested(); // from here on the disk cannot be stopped
        try
        {
            Work(disk.EraseItself, 0);
        }
        catch (NotSupportedException exception)
        {
            throw new WipeStoppedException(WipeProblem.NotSupported, exception.Message);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            EnsureThere(exception);
            throw new WipeStoppedException(WipeProblem.Other, exception.Message);
        }

        lock (_gate)
        {
            _passes.Add(new PassRecord(WipePhase.Firmware, 1, "", disk.Length, _passSeconds));
            _passSeconds = 0;
        }

        var same = 0;
        foreach (var (place, hash) in before)
        {
            if (!TryRead(place, buffer.Span, isLast: true))
            {
                lock (_gate)
                {
                    _unverified.Add(place, Unit);
                    _unreadable.Add(place, Unit);
                }

                continue;
            }

            _compared += Unit;
            same += Convert.ToHexString(SHA256.HashData(buffer.Span)) == hash ? 1 : 0;
        }

        if (same > 0)
        {
            throw new WipeStoppedException(WipeProblem.NotErased, $"{same} of {before.Count} blocks still hold what was there before.");
        }
    }

    // ---- Failures -----------------------------------------------------------------------------------------------------------------------

    private void Succeeded()
    {
        _failures = 0;
        _beforeFailures = null;
    }

    /// <summary>A failure is only a defect when the disk is still there; else what looked like defects since the last success is taken back.</summary>
    private void Failed(Exception exception, bool isLast)
    {
        if (!isLast)
        {
            lock (_gate)
            {
                _retries++;
            }
        }

        if (_failures++ == 0)
        {
            _beforeFailures = (_offset, _unwritten.ToList(), _unverified.ToList(), _unreadable.ToList());
        }

        if (_failures == 1 || (isLast && _failures % SuspiciousFailures == 0))
        {
            EnsureThere(exception);
        }
    }

    private void EnsureThere(Exception exception)
    {
        if (isThere() && Answers())
        {
            return;
        }

        if (_beforeFailures is { } before)
        {
            lock (_gate)
            {
                (_offset, _unwritten, _unverified, _unreadable) = (before.Offset, new RangeList(before.Unwritten), new RangeList(before.Unverified), new RangeList(before.Unreadable));
            }
        }

        throw new WipeStoppedException(WipeProblem.DiskGone, exception.Message);
    }

    /// <summary>At least one of several places far apart can be read: a disk that hangs or lost its cable answers nowhere.</summary>
    private bool Answers()
    {
        using var buffer = new AlignedBuffer(Unit);
        for (var part = 0; part < 4; part++)
        {
            try
            {
                disk.Read(disk.Length / 4 * part / Unit * Unit, buffer.Span);
                return true;
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                // the next place
            }
        }

        return false;
    }

    private void EnsureBearable(RangeList ranges, long maximum = MaximumDefects)
    {
        if (ranges.Count > MaximumRanges || ranges.Bytes > maximum || _defectTime.Elapsed > MaximumDefectTime)
        {
            throw new WipeStoppedException(WipeProblem.TooManyDefects, $"{ranges.Bytes} bytes in {ranges.Count} places.");
        }
    }

    /// <summary>ERROR_ACCESS_DENIED and ERROR_WRITE_PROTECT, EROFS: the whole disk refuses, not one sector.</summary>
    private static bool IsRefusal(Exception exception) =>
        exception is UnauthorizedAccessException || (OperatingSystem.IsWindows() ? exception.HResult is unchecked((int)0x80070005) or unchecked((int)0x80070013) : exception.HResult == 30);

    // ---- Time ---------------------------------------------------------------------------------------------------------------------------

    private void WaitAndCheck(CancellationToken cancellationToken)
    {
        if (!_go.IsSet)
        {
            _go.Wait(cancellationToken);
            lock (_gate)
            {
                _recent.Clear();
                _longer.Clear();
                _lastSign = _clock.Elapsed.TotalSeconds;
            }
        }

        cancellationToken.ThrowIfCancellationRequested();
    }

    private void Work(Action action, int bytes)
    {
        var started = _clock.Elapsed.TotalSeconds;
        lock (_gate)
        {
            if (_recent.Count == 0)
            {
                _recent.Enqueue((started, _processed));
                _longer.Enqueue((started, _processed));
            }
        }

        action();
        var now = _clock.Elapsed.TotalSeconds;
        lock (_gate)
        {
            _processed += bytes;
            _active += now - started;
            _passSeconds += now - started;
            _lastSign = now;
            _recent.Enqueue((now, _processed));
            while (_recent.Count > 2 && now - _recent.Peek().Seconds > 4)
            {
                _recent.Dequeue();
            }

            if (now - _longer.Last().Seconds > 2 || _longer.Count < 3)
            {
                _longer.Enqueue((now, _processed));
                while (_longer.Count > 2 && now - _longer.Peek().Seconds > 300)
                {
                    _longer.Dequeue();
                }
            }
        }
    }
}
