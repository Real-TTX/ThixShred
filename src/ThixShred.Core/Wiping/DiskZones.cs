namespace ThixShred.Core.Wiping;

/// <summary>
/// How a hard disk slows down from its outer to its inner tracks: at the end it manages about half of what it did at the beginning. Without this the rest of the time would be hours too short for most of
/// the way.
/// </summary>
internal static class DiskZones
{
    private const int Steps = 400;

    private static readonly double[] Times = Integrate();

    /// <summary>The speed at a place (0: the beginning of the disk, 1: its end) as a part of the speed at the beginning.</summary>
    public static double SpeedAt(double place) => 1 - 0.5 * Math.Pow(Math.Clamp(place, 0, 1), 1.4);

    /// <summary>The time between two places; 1 would be the whole disk at the speed of its beginning.</summary>
    public static double TimeBetween(double from, double to) => TimeTo(to) - TimeTo(from);

    private static double TimeTo(double place)
    {
        var at = Math.Clamp(place, 0, 1) * Steps;
        var index = Math.Min((int)at, Steps - 1);
        return Times[index] + (Times[index + 1] - Times[index]) * (at - index);
    }

    private static double[] Integrate()
    {
        var times = new double[Steps + 1];
        for (var step = 0; step < Steps; step++)
        {
            times[step + 1] = times[step] + 1 / SpeedAt((step + 0.5) / Steps) / Steps;
        }

        return times;
    }
}
