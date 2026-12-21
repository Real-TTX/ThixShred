using ThixShred.Core.Business;
using ThixShred.Core.Infrastructure;
using ThixShred.Core.Models;
using ThixShred.Core.Wiping;

namespace ThixShred.Tests;

/// <summary>The queue with the real helper "process" behind the real pipe, on disks in memory: many at once, what waits, what goes wrong – and that a wrong disk is never touched.</summary>
public sealed class QueueTests : IDisposable
{
    private static readonly WipePlan Zeros = new(WipeMethodId.Zeros, Verification.Full, "Auftrag 7");

    private readonly TestData _data = new();

    public void Dispose() => _data.Dispose();

    private static bool IsOver => WipeService.Queue.All(job => job.IsFinished || job.State == WipeState.Interrupted);

    private static WipeJob JobOf(DiskDevice device) => WipeService.Queue.Last(job => job.DiskId == device.Id);

    private bool IsZero(DiskDevice device) => _data.Contents[device.Id].Data.AsSpan().IndexOfAnyExcept((byte)0) < 0;

    private static byte[] Copy(MemoryDisk disk) => [.. disk.Data];

    // ---- Many disks ---------------------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task Forty_disks_are_erased_at_once_with_one_question_for_rights()
    {
        var devices = Enumerable.Range(1, 40).Select(index => _data.Connect($"SN-{index}", megabytes: 16)).ToList();
        var measured = new HashSet<Guid>();
        WipeService.ProgressChanged += Measure;
        foreach (var disk in _data.Contents.Values)
        {
            disk.Before = (_, _, _) => Thread.Sleep(350);
        }

        await WipeService.AddAsync(devices, Zeros);
        Assert.Equal(40, WipeService.Queue.Count(job => job.State == WipeState.Running));
        await TestData.Until(() => IsOver, "all done");
        WipeService.ProgressChanged -= Measure;

        Assert.All(devices, device => Assert.True(IsZero(device)));
        Assert.All(WipeService.Queue, job => Assert.Equal((WipeState.Erased, job.Size, "Auftrag 7"), (job.State, job.Compared, job.Note)));
        Assert.Equal(1, _data.Helpers);
        Assert.Equal(40, measured.Count);
        Assert.Equal(40, WipeService.History.Count);

        void Measure(object? sender, EventArgs e) => measured.UnionWith(WipeService.Queue.Where(job => WipeService.LiveOf(job.Id).Speed > 0).Select(job => job.Id));
    }

    [Fact]
    public async Task With_a_limit_the_others_wait_and_follow_one_by_one()
    {
        SettingsService.Update(settings => settings with { MaximumAtOnce = 3 });
        var devices = Enumerable.Range(1, 10).Select(index => _data.Connect($"SN-{index}", megabytes: 8)).ToList();
        int running = 0, most = 0;
        foreach (var disk in _data.Contents.Values)
        {
            disk.Before = (what, offset, _) =>
            {
                if (what == "write" && offset == 0)
                {
                    most = Math.Max(most, Interlocked.Increment(ref running));
                }

                Thread.Sleep(20);
                if (what == "read" && offset >= 4 << 20)
                {
                    Interlocked.Decrement(ref running);
                }
            };
        }

        await WipeService.AddAsync(devices, Zeros);
        Assert.Equal((3, 7), (WipeService.Summary().Running, WipeService.Summary().Waiting));

        // the last one wants to be next
        var last = JobOf(devices[^1]);
        WipeService.MoveToFront([last.Id]);
        await TestData.Until(() => WipeService.Find(last.Id)!.State != WipeState.Waiting, "the last one begins");
        Assert.True(WipeService.Queue.Count(job => job.State == WipeState.Waiting) >= 4);
        await TestData.Until(() => IsOver, "all done");
        Assert.Equal(3, most);
        Assert.All(devices, device => Assert.True(IsZero(device)));
    }

    [Fact]
    public async Task A_higher_limit_starts_more_at_once()
    {
        SettingsService.Update(settings => settings with { MaximumAtOnce = 1 });
        var devices = Enumerable.Range(1, 4).Select(index => _data.Connect($"SN-{index}", megabytes: 8)).ToList();
        var mayGoOn = new ManualResetEventSlim(); // held: a busy computer had the first one erased before the next line
        foreach (var disk in _data.Contents.Values)
        {
            disk.Before = (_, _, _) => mayGoOn.Wait(TimeSpan.FromSeconds(20));
        }

        await WipeService.AddAsync(devices, Zeros);
        Assert.Equal(1, WipeService.Summary().Running);
        SettingsService.Update(settings => settings with { MaximumAtOnce = 0 });
        Assert.Equal(4, WipeService.Summary().Running);
        mayGoOn.Set();
        await TestData.Until(() => IsOver, "all done");
    }

    // ---- What must never happen ---------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task The_disk_of_the_system_and_protected_ones_are_refused()
    {
        var system = _data.Connect("SYS", isSystem: true);
        var mine = _data.Connect("MINE");
        var other = _data.Connect("OTHER");
        DiskService.Protect([mine], true);
        var before = _data.Contents.ToDictionary(entry => entry.Key, entry => Copy(entry.Value));
        foreach (var choice in new[] { new[] { system }, [mine], [other, mine], [other, system] })
        {
            await Assert.ThrowsAsync<BusinessException>(() => WipeService.AddAsync(choice, Zeros));
        }

        Assert.Empty(WipeService.Queue);
        Assert.Equal(0, _data.Helpers);
        Assert.All(before, entry => Assert.True(entry.Value.AsSpan().SequenceEqual(_data.Contents[entry.Key].Data)));

        DiskService.Protect([mine], false);
        using var mayGoOn = new ManualResetEventSlim();
        _data.Contents[mine.Id].Before = (_, _, _) => mayGoOn.Wait(TimeSpan.FromSeconds(30)); // else a fast computer is done before the next line
        await WipeService.AddAsync([mine], Zeros);
        Assert.Throws<BusinessException>(() => DiskService.Protect([mine], true));
        await Assert.ThrowsAsync<BusinessException>(() => WipeService.AddAsync([mine], Zeros)); // not twice
        mayGoOn.Set();
        await TestData.Until(() => IsOver, "done");
    }

    [Fact]
    public async Task A_disk_Windows_holds_back_is_released_only_when_asked_and_only_the_one_meant()
    {
        var held = _data.Connect("HELD", isHeldBack: true);
        var system = _data.Connect("SYS", isSystem: true, isHeldBack: true);
        var free = _data.Connect("FREE");
        await Assert.ThrowsAsync<BusinessException>(() => WipeService.AddAsync([held], Zeros));
        Assert.Contains("„Schreibschutz aufheben“", DiskService.WhyNot(held), StringComparison.Ordinal);
        Assert.Equal(0, _data.Helpers);

        // the disk of the system and one that is free are not even asked for
        Assert.Empty(await WipeService.ReleaseAsync([system, free]));
        Assert.Empty(_data.Released);

        // between the app's check and the helper's another disk took the number: refused
        var index = _data.Devices.FindIndex(candidate => candidate.Id == held.Id);
        _data.Devices[index] = held with { Serial = "OTHER" };
        Assert.Contains("andere Platte", Assert.Single(await WipeService.ReleaseAsync([held])), StringComparison.Ordinal);
        Assert.Empty(_data.Released);
        _data.Devices[index] = held;

        Assert.Empty(await WipeService.ReleaseAsync([held]));
        Assert.Equal([held.Id], _data.Released);
        var released = DiskService.Connected.Single(device => device.Id == held.Id);
        Assert.Equal((false, false, null), (released.IsHeldBack, released.IsReadOnly, DiskService.WhyNot(released)));
        Assert.Equal(1, _data.Helpers); // one question for rights, the same helper erases afterwards
        await WipeService.AddAsync([released], Zeros);
        await TestData.Until(() => IsOver, "done");
        Assert.Equal(WipeState.Erased, JobOf(released).State);
        Assert.Equal(1, _data.Helpers);
    }

    [Fact]
    public async Task The_helper_looks_for_itself_and_refuses_the_system_and_another_disk()
    {
        var device = _data.Connect("SN-1");
        var before = Copy(_data.Contents[device.Id]);
        await WipeService.AddAsync([_data.Connect("SN-2")], Zeros); // the helper runs
        await TestData.Until(() => IsOver, "done");

        // between the app's check and the helper's the number has gone to another disk, or the disk turns out to hold the system
        foreach (var (swapped, problem) in new[]
                 {
                     (device with { Serial = "SN-9" }, WipeProblem.OtherDisk), (device with { Size = device.Size + 512 }, WipeProblem.OtherDisk), (device with { Model = "Andere" }, WipeProblem.OtherDisk),
                     (device with { IsSystem = true }, WipeProblem.Refused),
                 })
        {
            var index = _data.Devices.FindIndex(candidate => candidate.Id == device.Id);
            _data.Devices[index] = swapped; // the app has not asked the system again yet
            await WipeService.AddAsync([device], Zeros);
            await TestData.Until(() => IsOver, "refused");
            Assert.Equal((WipeState.Failed, problem), (JobOf(device).State, JobOf(device).Problem));
            _data.Devices[index] = device;
        }

        Assert.True(before.AsSpan().SequenceEqual(_data.Contents[device.Id].Data));
    }

    [Fact]
    public async Task A_waiting_disk_that_was_unplugged_needs_the_person_again()
    {
        SettingsService.Update(settings => settings with { MaximumAtOnce = 1 });
        var first = _data.Connect("SN-1");
        var second = _data.Connect("SN-2");
        _data.Contents[first.Id].Before = (_, _, _) => Thread.Sleep(80);
        await WipeService.AddAsync([first, second], Zeros);
        _data.Disconnect(second);
        Assert.Equal((WipeState.Interrupted, WipeProblem.DiskGone), (JobOf(second).State, JobOf(second).Problem));

        // back again at another number: nothing begins by itself
        var back = second with { Id = @"\\.\PhysicalDrive77", Number = 77 };
        _data.Contents[back.Id] = _data.Contents[second.Id];
        _data.Devices.Add(back);
        DiskService.Refresh();
        await TestData.Until(() => JobOf(first).IsFinished, "the first one is done");
        await Task.Delay(200);
        Assert.Equal(WipeState.Interrupted, WipeService.Queue.Single(job => job.Serial == "SN-2").State);
        Assert.False(IsZero(back));

        Assert.Empty(await WipeService.ContinueAsync([WipeService.Queue.Single(job => job.Serial == "SN-2").Id]));
        await TestData.Until(() => IsOver && IsZero(back), "the second one, too");
        Assert.Equal((WipeState.Erased, back.Id), (JobOf(back).State, JobOf(back).DiskId));
    }

    [Fact]
    public async Task Policies_stop_everything()
    {
        var device = _data.Connect("SN-1");
        _data.Policies.Add("DisableWiping");
        Assert.NotNull(DiskService.WhyNot(device));
        await Assert.ThrowsAsync<BusinessException>(() => WipeService.AddAsync([device], Zeros));
        _data.Policies.Clear();
        _data.Policies.Add("LockConfiguration");
        Assert.Throws<BusinessException>(() => DiskService.Protect([device], true));
        Assert.Throws<BusinessException>(() => SettingsService.Update(settings => settings with { MaximumAtOnce = 5 }));
        await WipeService.AddAsync([device], Zeros);
        await TestData.Until(() => IsOver, "done");
        Assert.Throws<BusinessException>(() => WipeService.DeleteHistory([JobOf(device).Id]));
    }

    // ---- Stopping and going on ----------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task One_disk_is_paused_while_the_others_go_on()
    {
        var devices = Enumerable.Range(1, 3).Select(index => _data.Connect($"SN-{index}", megabytes: 32)).ToList();
        foreach (var disk in _data.Contents.Values)
        {
            disk.Before = (_, _, _) => Thread.Sleep(40);
        }

        await WipeService.AddAsync(devices, Zeros);
        var paused = JobOf(devices[0]);
        WipeService.Pause([paused.Id]);
        await TestData.Until(() => devices.Skip(1).All(device => JobOf(device).State == WipeState.Erased), "the others are done");
        var offset = JobOf(devices[0]).Offset;
        await Task.Delay(600);
        Assert.Equal((WipeState.Paused, offset), (JobOf(devices[0]).State, JobOf(devices[0]).Offset));
        Assert.False(IsZero(devices[0]));
        await WipeService.ContinueAsync([paused.Id]);
        await TestData.Until(() => IsOver, "all done");
        Assert.True(IsZero(devices[0]));
    }

    [Fact]
    public async Task Canceling_leaves_a_disk_that_does_not_count_as_erased()
    {
        SettingsService.Update(settings => settings with { MaximumAtOnce = 1 });
        var running = _data.Connect("SN-1", megabytes: 64);
        var waiting = _data.Connect("SN-2");
        _data.Contents[running.Id].Before = (_, _, _) => Thread.Sleep(60);
        await WipeService.AddAsync([running, waiting], Zeros);
        await TestData.Until(() => JobOf(running).Offset > 0, "it runs");
        WipeService.Cancel([.. WipeService.Queue.Select(job => job.Id)]);
        await TestData.Until(() => IsOver, "canceled");
        Assert.All(WipeService.Queue, job => Assert.Equal(WipeState.Cancelled, job.State));
        Assert.Null(WipeService.LastErased(running));
        Assert.Null(JobOf(waiting).Started);
        Assert.False(IsZero(waiting));
        Assert.Null(DiskService.WhyNot(running)); // it can be erased again
    }

    [Fact]
    public async Task After_the_program_ended_the_jobs_wait_and_go_on_where_they_were()
    {
        var device = _data.Connect("SN-1", megabytes: 64);
        var disk = _data.Contents[device.Id];
        disk.Before = (_, _, _) => Thread.Sleep(60);
        await WipeService.AddAsync([device], new WipePlan(WipeMethodId.Dod, Verification.Full));
        await TestData.Until(() => JobOf(device) is { Pass: 1, Offset: > 0 }, "in the second pass");
        WipeService.Stop();
        ShredStore.Close();
        WipeService.Reset();
        var job = JobOf(device);
        Assert.Equal((WipeState.Interrupted, WipeProblem.Ended, 1), (job.State, job.Problem, job.Pass));
        disk.Before = null;
        Assert.Empty(await WipeService.ContinueAsync([job.Id]));
        await TestData.Until(() => IsOver, "done");
        job = JobOf(device);
        Assert.Equal(WipeState.Erased, job.State);
        Assert.Equal(3, job.Passes.Count(pass => pass.Phase == WipePhase.Write));
    }

    [Fact]
    public async Task A_job_never_goes_on_on_a_disk_that_does_not_hold_its_bytes()
    {
        // the dock reports "DOCK" for every disk
        var device = _data.Connect("DOCK", megabytes: 64);
        var disk = _data.Contents[device.Id];
        disk.Before = (_, _, _) => Thread.Sleep(60);
        await WipeService.AddAsync([device], new WipePlan(WipeMethodId.Dod, Verification.Full));
        await TestData.Until(() => JobOf(device) is { Pass: 1, Offset: > 0 }, "in the second pass");
        WipeService.Stop();
        var other = new MemoryDisk(device.Size);
        var before = Copy(other);
        _data.Contents[device.Id] = other;
        await WipeService.ContinueAsync([JobOf(device).Id]);
        await TestData.Until(() => IsOver, "refused");
        Assert.Equal((WipeState.Failed, WipeProblem.OtherDisk), (JobOf(device).State, JobOf(device).Problem));
        Assert.True(before.AsSpan().SequenceEqual(other.Data));
    }

    [Fact]
    public async Task A_disk_that_is_pulled_out_while_it_runs_stops_alone()
    {
        var first = _data.Connect("SN-1", megabytes: 32);
        var second = _data.Connect("SN-2", megabytes: 32);
        _data.Contents[second.Id].Before = (_, _, _) => Thread.Sleep(30);
        _data.Contents[first.Id].Before = (_, offset, _) =>
        {
            Thread.Sleep(30);
            if (offset >= 8 << 20)
            {
                _data.Devices.Remove(first);
                throw new IOException("The device is not connected.");
            }
        };
        await WipeService.AddAsync([first, second], Zeros);
        await TestData.Until(() => IsOver, "one done, one stopped");
        Assert.Equal((WipeState.Interrupted, WipeProblem.DiskGone), (JobOf(first).State, JobOf(first).Problem));
        Assert.Empty(JobOf(first).Unwritten);
        Assert.Equal(WipeState.Erased, JobOf(second).State);
        DiskService.Refresh();
        Assert.NotEmpty(await WipeService.ContinueAsync([JobOf(first).Id])); // it is not connected
    }

    // ---- Results ------------------------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task A_defect_makes_the_result_incomplete_and_stays_in_the_log()
    {
        var device = _data.Connect("SN-1", mountPoint: "E:");
        _data.Contents[device.Id].DefectAt = 5 << 20;
        _data.Contents[device.Id].Before = (what, offset, length) =>
        {
            if (what == "read" && offset <= 8 << 20 && offset + length > 8 << 20)
            {
                throw new IOException("CRC error");
            }
        };
        _data.Health[device.Id] = new HealthReport { ReallocatedSectors = 7, PowerOnHours = 9 }.Judge();
        var done = new TaskCompletionSource<QueueSummary>();
        WipeService.QueueEnded += OnEnded;
        await WipeService.AddAsync([device], Zeros);
        var summary = await done.Task.WaitAsync(TimeSpan.FromSeconds(30));
        WipeService.QueueEnded -= OnEnded;
        Assert.Equal((0, 1), (summary.Erased, summary.Bad));
        var job = JobOf(device);
        Assert.Equal((WipeState.Incomplete, 4096L, 7L, "E: Daten"), (job.State, job.UnwrittenBytes, job.HealthBefore!.ReallocatedSectors, job.Contents));
        Assert.Null(WipeService.LastErased(device));
        Assert.Equal((4096L, true), (job.UnreadableBytes, job.HasBadSectors));
        ShredStore.Close();
        WipeService.Reset();
        Assert.Equal(4096L, WipeService.History.Single().UnreadableBytes);

        WipeService.ClearFinished();
        Assert.Empty(WipeService.Queue);
        Assert.Single(WipeService.History);
        WipeService.DeleteHistory([job.Id]);
        ShredStore.Close();
        WipeService.Reset();
        Assert.Empty(WipeService.History);

        void OnEnded(object? sender, QueueSummary result) => done.TrySetResult(result);
    }

    [Fact]
    public async Task A_hot_hard_disk_rests_and_an_ssd_erases_itself()
    {
        SettingsService.Update(settings => settings with { RestAt = 50 });
        var ssd = _data.Connect("SSD", bus: DiskBus.Nvme, isSolidState: true);
        var disk = _data.Contents[ssd.Id];
        disk.OnEraseItself = () => disk.Data.AsSpan().Clear();
        await Assert.ThrowsAsync<BusinessException>(() => WipeService.AddAsync([ssd, _data.Connect("HDD")], new WipePlan(WipeMethodId.Firmware, Verification.Sample)));
        await WipeService.AddAsync([ssd], new WipePlan(WipeMethodId.Firmware, Verification.Sample));
        await TestData.Until(() => IsOver, "done");
        Assert.Equal((WipeState.Erased, WipePhase.Firmware), (JobOf(ssd).State, JobOf(ssd).Passes.Single().Phase));
    }

    [Fact]
    public void Wrong_settings_are_refused_at_their_field()
    {
        Assert.Equal("MaximumAtOnce", Assert.Throws<BusinessException>(() => SettingsService.Update(settings => settings with { MaximumAtOnce = -1 })).Field);
        Assert.Equal("RestAt", Assert.Throws<BusinessException>(() => SettingsService.Update(settings => settings with { RestAt = 20 })).Field);
    }

    [Fact]
    public void Nonsense_on_the_pipe_ends_the_connection()
    {
        using var broken = new MemoryStream([255, 255, 255, 127, 1, 2, 3]);
        Assert.Throws<InvalidDataException>(() => WiperProtocol.Receive<WiperRequest>(broken));
        using var text = new MemoryStream([3, 0, 0, 0, (byte)'a', (byte)'b', (byte)'c']);
        Assert.Throws<InvalidDataException>(() => WiperProtocol.Receive<WiperRequest>(text));
        using var cut = new MemoryStream([9, 0, 0, 0, 1]);
        Assert.Throws<EndOfStreamException>(() => WiperProtocol.Receive<WiperRequest>(cut));
    }
}
