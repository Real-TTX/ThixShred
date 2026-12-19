using System.Diagnostics;
using ThixShred.Core.Models;

namespace ThixShred.Core.Wiping;

/// <summary>
/// A disk that does not exist, for the demo: it takes as long as a real one – a hard disk gets slower towards its inner tracks –, keeps nothing, and gives back what the last pass wrote. One of them
/// has places that cannot be written.
/// </summary>
internal sealed class SimulatedDisk(DiskDevice device, WipeOrder order, double speed, long defectAt = -1) : IWipeDisk
{
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private readonly Random _random = new(device.Number);
    private readonly PassPattern _pattern = new(
        order.Method == WipeMethodId.Firmware ? WipePass.Of(0) : WipeMethods.Passes(order.Method, Convert.FromHexString(order.Seed))[^1], Convert.FromHexString(order.Seed), WipeMethods.PassCount(order.Method) - 1);

    private double _busyUntil;
    private bool _isErased;

    public long Length => device.Size;

    public int SectorSize => device.SectorSize;

    public void Write(long offset, ReadOnlySpan<byte> data)
    {
        Take(offset, data.Length);
        if (defectAt >= 0 && offset <= defectAt && offset + data.Length > defectAt)
        {
            throw new IOException("A simulated defect.");
        }
    }

    public void Read(long offset, Span<byte> buffer)
    {
        Take(offset, buffer.Length);
        if (order.Method == WipeMethodId.Firmware && !_isErased)
        {
            new Random((int)(offset / 4096)).NextBytes(buffer);
        }
        else
        {
            _pattern.Fill(buffer, offset);
        }
    }

    public void Flush()
    {
    }

    public void EraseItself()
    {
        Thread.Sleep(TimeSpan.FromSeconds(8));
        _isErased = true;
    }

    public void Finish()
    {
    }

    public void Dispose() => _pattern.Dispose();

    private void Take(long offset, int length)
    {
        var now = device.IsSolidState == true ? speed : speed * DiskZones.SpeedAt((double)offset / Length);
        now *= 0.96 + _random.NextDouble() * 0.08;
        _busyUntil = Math.Max(_busyUntil, _clock.Elapsed.TotalSeconds - 0.05) + length / now;
        var rest = _busyUntil - _clock.Elapsed.TotalSeconds;
        if (rest > 0.001)
        {
            Thread.Sleep(TimeSpan.FromSeconds(rest));
        }
    }
}
