using ThixShred.Core.Business;
using ThixShred.Core.Infrastructure;
using ThixShred.Core.Infrastructure.Disks;
using ThixShred.Core.Models;
using ThixShred.Core.Wiping;
using Xunit.Abstractions;

namespace ThixShred.Tests;

/// <summary>
/// The one test that erases a disk of the system: a virtual one, made for it by .github/workflows/wipe-check.yml on a throw-away computer (or a disk image attached by hand on a Mac). It only does
/// something when THIXSHRED_VIRTUAL_DISK names that disk, and it refuses every disk that is not virtual or larger than 2 GB. The workflow looks afterwards, without ThixShred, what is left of the files.
/// </summary>
public sealed class VirtualDiskTests(ITestOutputHelper output)
{
    private const long LargestVirtualDisk = 2L << 30;

    /// <summary>The workflow has made the disk offline and read-only, as the SAN policy of "Sicher anschließen" does; the real helper takes that away again.</summary>
    [Fact]
    public async Task The_real_helper_takes_the_protection_of_Windows_away()
    {
        if (Environment.GetEnvironmentVariable("THIXSHRED_VIRTUAL_DISK") is not { Length: > 0 } id || Environment.GetEnvironmentVariable("THIXSHRED_HELD_BACK") != "1")
        {
            return;
        }

        var device = SystemDisks.List().Single(disk => disk.Id == id);
        Assert.Equal(DiskBus.Virtual, device.Bus);
        Assert.True(device.Size <= LargestVirtualDisk && !device.IsSystem, $"{device.Model} {device.Size} is not the virtual disk of this test");
        output.WriteLine($"held: {device.Model}, held back {device.IsHeldBack}, read-only {device.IsReadOnly}, port {device.Port}, slot {device.Slot}");
        Assert.True(device is { IsHeldBack: true, IsReadOnly: true });

        using var data = new TestData();
        IReadOnlyList<DiskDevice> Only() => [.. SystemDisks.List().Where(disk => disk.Id == id)];
        DiskService.ListForTests = Only;
        ElevatedHelper.ServeForTests = pipe => WiperHost.Serve(pipe, Only, (_, _) => throw new InvalidOperationException("This test erases nothing."), id => SystemDisks.ReadHealth(id, mayAskDirectly: true), null, SystemDisks.Release);
        DiskService.Refresh();
        Assert.NotNull(DiskService.WhyNot(DiskService.Connected.Single()));
        Assert.Empty(await WipeService.ReleaseAsync([DiskService.Connected.Single()]));
        var released = Assert.Single(DiskService.Connected);
        output.WriteLine($"released: held back {released.IsHeldBack}, read-only {released.IsReadOnly}");
        Assert.Equal((false, false, null), (released.IsHeldBack, released.IsReadOnly, DiskService.WhyNot(released)));
    }

    [Fact]
    public async Task The_real_helper_erases_a_virtual_disk()
    {
        if (Environment.GetEnvironmentVariable("THIXSHRED_VIRTUAL_DISK") is not { Length: > 0 } id)
        {
            return;
        }

        MacDisks.ListsImagesForTests = true;
        var device = SystemDisks.List().Single(disk => disk.Id == id);
        Assert.Equal(DiskBus.Virtual, device.Bus);
        Assert.True(device.Size <= LargestVirtualDisk && !device.IsSystem, $"{device.Model} {device.Size} is not the virtual disk of this test");
        output.WriteLine($"disk: {device.Model}, {device.Size} bytes, sectors of {device.SectorSize}, volumes: {device.MountPoints}");

        using var data = new TestData();
        ProcessRunner.ForTests = null; // the real diskutil
        IReadOnlyList<DiskDevice> Only() => [.. SystemDisks.List().Where(disk => disk.Id == id)];
        DiskService.ListForTests = Only;
        ElevatedHelper.ServeForTests = pipe => WiperHost.Serve(pipe, Only, (disk, _) => SystemDisks.OpenForWiping(disk), id => SystemDisks.ReadHealth(id, mayAskDirectly: true), SystemDisks.ReadHidden);
        foreach (var method in new[] { WipeMethodId.Dod, WipeMethodId.Zeros })
        {
            DiskService.Refresh();
            var connected = Assert.Single(DiskService.Connected);
            await WipeService.AddAsync([connected], new WipePlan(method, Verification.Full));
            await TestData.Until(() => WipeService.Queue.All(job => job.IsFinished || job.State == WipeState.Interrupted), $"{method} is done", seconds: 300);
            var job = WipeService.Queue[^1];
            output.WriteLine($"result: {method}: {job.State} {job.Problem} {job.Detail} {Texts.Speed(job.AverageSpeed)}, {job.Compared} bytes compared, hidden areas: {job.HealthBefore?.Hidden?.State}, computer: {job.Host.Count} facts");
            Assert.Equal((WipeState.Erased, device.Size), (job.State, job.Compared));
        }

        DiskService.Refresh();
        Assert.Equal("", Assert.Single(DiskService.Connected).MountPoints);
    }
}
