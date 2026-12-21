using ThixShred.Core.Models;
using ThixShred.Core.Wiping;

namespace ThixShred.Tests;

/// <summary>
/// The engine on disks in memory: that every byte is overwritten with what the method says, that the verification finds what is wrong, and that nothing which went wrong is ever called erased.
/// </summary>
public sealed class EngineTests
{
    private const int Size = 24 * 1024 * 1024 + 512 * 3; // no whole number of blocks
    private static readonly byte[] Seed = [.. Enumerable.Range(1, 32).Select(value => (byte)value)];

    private static WipeOrder Order(WipeMethodId method, Verification verification = Verification.Full, WipeStand? stand = null, long size = Size) => new()
    {
        JobId = Guid.NewGuid(), DiskId = "memory", Size = size, Method = method, Verification = verification, Seed = Convert.ToHexString(Seed), Stand = stand ?? new WipeStand(),
    };

    private static WipeEngine Engine(MemoryDisk disk, WipeOrder order, Func<bool>? isThere = null) => new(disk, order, isThere ?? (() => true));

    // ---- What is written ----------------------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData(WipeMethodId.Zeros, 1)]
    [InlineData(WipeMethodId.Random, 1)]
    [InlineData(WipeMethodId.Is5Enhanced, 3)]
    [InlineData(WipeMethodId.Dod, 3)]
    [InlineData(WipeMethodId.DodEce, 7)]
    [InlineData(WipeMethodId.Vsitr, 7)]
    [InlineData(WipeMethodId.Schneier, 7)]
    [InlineData(WipeMethodId.Gutmann, 35)]
    public void Every_method_overwrites_every_byte_in_every_pass(WipeMethodId method, int passes)
    {
        var disk = new MemoryDisk(Size);
        var written = new List<long>();
        disk.Before = (what, _, length) =>
        {
            if (what == "write")
            {
                written.Add(length);
            }
        };
        var engine = Engine(disk, Order(method));
        engine.Run(CancellationToken.None);

        var stand = engine.Stand();
        Assert.Equal(passes, WipeMethods.PassCount(method));
        Assert.Equal((long)passes * Size, written.Sum());
        Assert.Equal(passes, stand.Passes.Count(pass => pass.Phase == WipePhase.Write));
        Assert.Equal(Size, stand.Compared);
        Assert.Empty(stand.Unwritten);
        Assert.Empty(stand.Unverified);
        Assert.Equal((long)(passes + 1) * Size, stand.Processed);
        Assert.Equal(1, engine.Live().Fraction);
        Assert.True(disk.Flushes >= passes, "the cache is emptied after every pass");

        using var last = new PassPattern(WipeMethods.Passes(method, Seed)[^1], Seed, passes - 1);
        var expected = new byte[(Size + 15) / 16 * 16];
        last.Fill(expected, 0);
        Assert.True(disk.Data.AsSpan().SequenceEqual(expected.AsSpan(0, Size)), "the disk holds the last pass");
    }

    [Fact]
    public void The_passes_are_those_of_the_standards()
    {
        static string Names(WipeMethodId method) => string.Join(" | ", WipeMethods.Passes(method).Select(pass => pass.Name));
        Assert.Equal("00", Names(WipeMethodId.Zeros));
        Assert.Equal("00 | FF | Random", Names(WipeMethodId.Dod));
        Assert.Equal("00 | FF | Random | 96 | 00 | FF | Random", Names(WipeMethodId.DodEce));
        Assert.Equal("00 | FF | 00 | FF | 00 | FF | AA", Names(WipeMethodId.Vsitr));
        Assert.Equal("FF | 00 | Random | Random | Random | Random | Random", Names(WipeMethodId.Schneier));

        // Gutmann: 4 random, the 27 patterns of the paper in an order of their own, 4 random
        var gutmann = WipeMethods.Passes(WipeMethodId.Gutmann, Seed);
        Assert.All(gutmann.Take(4).Concat(gutmann.TakeLast(4)), pass => Assert.True(pass.IsRandom));
        var patterns = gutmann.Skip(4).Take(27).Select(pass => pass.Name).ToList();
        string[] paper =
        [
            "55", "AA", "92 49 24", "49 24 92", "24 92 49", "00", "11", "22", "33", "44", "55", "66", "77", "88", "99", "AA", "BB", "CC", "DD", "EE", "FF", "92 49 24", "49 24 92", "24 92 49", "6D B6 DB", "B6 DB 6D", "DB 6D B6",
        ];
        Assert.Equal(paper.Order(StringComparer.Ordinal), patterns.Order(StringComparer.Ordinal));
        Assert.NotEqual(paper, patterns);
        Assert.Equal(patterns, WipeMethods.Passes(WipeMethodId.Gutmann, Seed).Skip(4).Take(27).Select(pass => pass.Name));
    }

    [Fact]
    public void A_pattern_of_three_bytes_goes_on_over_the_blocks()
    {
        using var pattern = new PassPattern(WipePass.Of(0x92, 0x49, 0x24), Seed, 0);
        var whole = new byte[100_000];
        pattern.Fill(whole, 0);
        Assert.Equal([0x92, 0x49, 0x24, 0x92], whole[..4]);
        var part = new byte[4096];
        pattern.Fill(part, 51_200);
        Assert.True(part.AsSpan().SequenceEqual(whole.AsSpan(51_200, part.Length)));
    }

    [Fact]
    public void Random_data_is_aes_and_the_same_at_the_same_place()
    {
        using var stream = new RandomStream(Seed.AsSpan(0, 16));
        foreach (var (offset, length) in new[] { (0L, 16), (4096L, 16 * 7), (1L << 43, 1 << 20) })
        {
            byte[] direct = new byte[length], portable = new byte[length];
            stream.Fill(direct, offset);
            stream.FillPortable(portable, offset);
            Assert.True(direct.AsSpan().SequenceEqual(portable), $"at {offset}");
        }

        // FIPS 197, appendix C.1: the key schedule and the rounds, checked through a counter block would need its plain text; the library is the reference here
        byte[] first = new byte[1 << 20], second = new byte[1 << 20];
        using RandomStream one = RandomStream.For(Seed, 0), other = RandomStream.For(Seed, 1);
        one.Fill(first, 0);
        other.Fill(second, 0);
        Assert.False(first.AsSpan().SequenceEqual(second), "every pass has data of its own");
        Assert.InRange(first.Distinct().Count(), 256, 256);
        Assert.Throws<ArgumentException>(() => one.Fill(new byte[10], 0));
    }

    // ---- The verification ---------------------------------------------------------------------------------------------------------------

    [Fact]
    public void The_sample_covers_a_tenth_of_the_disk_as_nist_wants_it()
    {
        foreach (var length in new[] { 1L << 30, 500_107_862_016, 16_000_900_661_248, 1_000_204_886_016 + 512 })
        {
            var places = SampleMap.Create(length, Verification.Sample, Seed);
            Assert.InRange(places.Sum(place => place.Length) / (double)length, 0.0999, 0.12);
            Assert.Equal(0, places[0].Start);
            Assert.Equal(length, places[^1].End);
            Assert.All(places, place => Assert.True(place.Start % 512 == 0 && place.Length % 512 == 0 && place.End <= length));
            Assert.All(places.Zip(places.Skip(1)), pair => Assert.True(pair.First.End < pair.Second.Start));
            var section = length / SampleMap.Sections / 4096 * 4096;
            for (var index = 0; index < SampleMap.Sections; index++)
            {
                Assert.True(places.Sum(place => Math.Max(0, Math.Min(place.End, (index + 1) * section) - Math.Max(place.Start, index * section))) >= section * 0.09, $"section {index}");
            }
        }

        Assert.Equal([new ByteRange(0, 5 << 20)], SampleMap.Create(5 << 20, Verification.Sample, Seed));
        Assert.Empty(SampleMap.Create(1L << 40, Verification.None, Seed));
        Assert.NotEqual(SampleMap.Create(1L << 40, Verification.Sample, Seed), SampleMap.Create(1L << 40, Verification.Sample, [.. Seed.Reverse()]));
    }

    [Fact]
    public void A_disk_that_lies_about_writing_is_found_out()
    {
        // one sector keeps what was there before, without an error
        const int keeps = 9 * 1024 * 1024 + 512;
        var disk = new MemoryDisk(Size);
        var old = disk.Data.AsSpan(keeps, 512).ToArray();
        var isRead = false;
        disk.Before = (what, _, _) =>
        {
            if (what == "read" && !isRead)
            {
                isRead = true;
                old.CopyTo(disk.Data, keeps);
            }
        };
        var engine = Engine(disk, Order(WipeMethodId.Random));
        engine.Run(CancellationToken.None);
        Assert.Equal([new ByteRange(keeps / 4096 * 4096, 4096)], engine.Stand().Unverified);
        Assert.Empty(engine.Stand().Unreadable!); // it was read, it held something else
    }

    [Fact]
    public void Without_verification_nothing_is_read()
    {
        var disk = new MemoryDisk(Size);
        var reads = 0;
        disk.Before = (what, _, _) => reads += what == "read" ? 1 : 0;
        var engine = Engine(disk, Order(WipeMethodId.Zeros, Verification.None));
        engine.Run(CancellationToken.None);
        Assert.Equal((0, 0), (reads, (int)engine.Stand().Compared));
        Assert.DoesNotContain(engine.Stand().Passes, pass => pass.Phase == WipePhase.Verify);
    }

    // ---- Defects ------------------------------------------------------------------------------------------------------------------------

    [Fact]
    public void A_defect_costs_one_physical_sector_and_is_reported()
    {
        const long defect = 13 * 1024 * 1024 + 5000;
        var disk = new MemoryDisk(Size, defect);
        var engine = Engine(disk, Order(WipeMethodId.Dod));
        engine.Run(CancellationToken.None);
        var range = Assert.Single(engine.Stand().Unwritten);
        Assert.Equal(new ByteRange(defect / 4096 * 4096, 4096), range);
        Assert.Equal(new ByteRange(range.Start, 4096), Assert.Single(engine.Stand().Unverified));

        // everything around it is overwritten
        using var last = new PassPattern(WipePass.Random, Seed, 2);
        var expected = new byte[(Size + 15) / 16 * 16];
        last.Fill(expected, 0);
        Assert.True(disk.Data.AsSpan(0, (int)range.Start).SequenceEqual(expected.AsSpan(0, (int)range.Start)));
        Assert.True(disk.Data.AsSpan((int)range.End).SequenceEqual(expected.AsSpan((int)range.End, Size - (int)range.End)));
    }

    [Fact]
    public void A_place_that_cannot_be_read_back_is_not_confirmed()
    {
        var disk = new MemoryDisk(Size);
        disk.Before = (what, offset, length) =>
        {
            if (what == "read" && offset <= 8 << 20 && offset + length > 8 << 20)
            {
                throw new IOException("CRC error");
            }
        };
        var engine = Engine(disk, Order(WipeMethodId.Zeros));
        engine.Run(CancellationToken.None);
        Assert.Equal([new ByteRange(8 << 20, 4096)], engine.Stand().Unverified);
        Assert.Equal(engine.Stand().Unverified, engine.Stand().Unreadable);
        Assert.Empty(engine.Stand().Unwritten);
    }

    [Fact]
    public void A_job_that_an_older_version_began_does_not_guess_why()
    {
        var disk = new MemoryDisk(Size);
        Engine(disk, Order(WipeMethodId.Zeros, Verification.None)).Run(CancellationToken.None);
        var stand = new WipeStand { Phase = WipePhase.Verify, Pass = 0, Offset = Size, Unverified = [new ByteRange(4096, 4096)] };
        var engine = Engine(disk, Order(WipeMethodId.Zeros, stand: stand));
        engine.Run(CancellationToken.None);
        Assert.Equal((1, true), (engine.Stand().Unverified.Count, engine.Stand().Unreadable is null));
    }

    [Fact]
    public void A_dying_disk_is_given_up()
    {
        var disk = new MemoryDisk(Size);
        disk.Before = (what, offset, _) =>
        {
            if (what == "write" && offset / 4096 % 2 == 1)
            {
                throw new IOException("The sector cannot be written.");
            }
        };
        disk.DefectAt = -1;
        var failing = new MemoryDisk(Size) { Before = (what, offset, length) => ThrowOnOdd(what, offset, length) };
        var problem = Assert.Throws<WipeStoppedException>(() => Engine(failing, Order(WipeMethodId.Zeros)).Run(CancellationToken.None));
        Assert.Equal(WipeProblem.TooManyDefects, problem.Problem);

        static void ThrowOnOdd(string what, long offset, int length)
        {
            if (what == "write" && (length > 4096 || offset / 4096 % 2 == 1))
            {
                throw new IOException("The sector cannot be written.");
            }
        }
    }

    [Fact]
    public void A_disk_that_is_pulled_out_is_no_defect_and_goes_on_later()
    {
        var disk = new MemoryDisk(Size);
        var isThere = true;
        disk.Before = (_, offset, _) =>
        {
            isThere &= offset < 12 << 20;
            if (!isThere)
            {
                throw new IOException("The device is not connected.");
            }
        };
        var engine = Engine(disk, Order(WipeMethodId.Random), () => isThere);
        Assert.Equal(WipeProblem.DiskGone, Assert.Throws<WipeStoppedException>(() => engine.Run(CancellationToken.None)).Problem);
        var stand = engine.Stand();
        Assert.Equal((12L << 20, 0), (stand.Offset, stand.Unwritten.Count));

        disk.Before = null;
        var second = Engine(disk, Order(WipeMethodId.Random, stand: stand));
        second.Run(CancellationToken.None);
        Assert.Empty(second.Stand().Unverified);
        Assert.Equal(Size, second.Stand().Compared);
    }

    [Fact]
    public void A_disk_that_hangs_without_leaving_is_no_defect_either()
    {
        // the system still lists it, but it answers nowhere any more
        var disk = new MemoryDisk(Size);
        var isDead = false;
        disk.Before = (what, offset, _) =>
        {
            isDead |= what == "write" && offset >= 8 << 20;
            if (isDead)
            {
                throw new IOException("The request timed out.");
            }
        };
        var engine = Engine(disk, Order(WipeMethodId.Zeros));
        Assert.Equal(WipeProblem.DiskGone, Assert.Throws<WipeStoppedException>(() => engine.Run(CancellationToken.None)).Problem);
        Assert.Equal((8L << 20, 0), (engine.Stand().Offset, engine.Stand().Unwritten.Count));
    }

    [Fact]
    public void A_write_protected_disk_is_refused_as_a_whole()
    {
        var disk = new MemoryDisk(Size) { Before = (what, _, _) => { if (what == "write") { throw new UnauthorizedAccessException("write protected"); } } };
        Assert.Equal(WipeProblem.WriteProtected, Assert.Throws<WipeStoppedException>(() => Engine(disk, Order(WipeMethodId.Zeros)).Run(CancellationToken.None)).Problem);
    }

    // ---- Going on -----------------------------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData(WipeMethodId.Zeros, 2)]
    [InlineData(WipeMethodId.Dod, 4)]
    [InlineData(WipeMethodId.Dod, 9)]
    [InlineData(WipeMethodId.Dod, 18)]
    [InlineData(WipeMethodId.Dod, 23)]
    public void A_job_that_was_stopped_anywhere_goes_on_and_ends_the_same(WipeMethodId method, int blocks)
    {
        var disk = new MemoryDisk(Size);
        using var stop = new CancellationTokenSource();
        var count = 0;
        disk.Before = (_, _, _) =>
        {
            if (++count > blocks)
            {
                stop.Cancel();
            }
        };
        var engine = Engine(disk, Order(method));
        Assert.Throws<OperationCanceledException>(() => engine.Run(stop.Token));
        disk.Before = null;
        var second = Engine(disk, Order(method, stand: engine.Stand()));
        second.Run(CancellationToken.None);

        var whole = new MemoryDisk(Size);
        Engine(whole, Order(method)).Run(CancellationToken.None);
        Assert.True(disk.Data.AsSpan().SequenceEqual(whole.Data));
        Assert.Equal(WipeMethods.PassCount(method), second.Stand().Passes.Count(pass => pass.Phase == WipePhase.Write));
        Assert.Empty(second.Stand().Unverified);
    }

    [Fact]
    public void Another_disk_with_the_same_number_is_never_written()
    {
        // a dock reports one serial number for every disk: the bytes of the job are not on this one
        const long size = 300L << 20;
        var other = new MemoryDisk(size);
        var before = other.Data.AsSpan(0, 1 << 20).ToArray();
        foreach (var stand in new[] { new WipeStand { Pass = 0, Offset = 280L << 20 }, new WipeStand { Pass = 1, Offset = 4 << 20 }, new WipeStand { Phase = WipePhase.Verify, Pass = 3, Offset = 8 << 20 } })
        {
            var problem = Assert.Throws<WipeStoppedException>(() => Engine(other, Order(WipeMethodId.Dod, stand: stand, size: size)).Run(CancellationToken.None));
            Assert.Equal(WipeProblem.OtherDisk, problem.Problem);
        }

        Assert.True(other.Data.AsSpan(0, 1 << 20).SequenceEqual(before));
    }

    [Fact]
    public async Task Pausing_and_resting_stop_the_writing_until_both_are_over()
    {
        var disk = new MemoryDisk(Size) { Before = (_, _, _) => Thread.Sleep(15) };
        var engine = Engine(disk, Order(WipeMethodId.Vsitr));
        engine.Pause();
        var run = Task.Run(() => engine.Run(CancellationToken.None));
        await Task.Delay(150);
        Assert.Equal(0, engine.Stand().Processed);
        engine.Rest(true);
        engine.Resume();
        await Task.Delay(150);
        Assert.Equal(0, engine.Stand().Processed);
        Assert.True(engine.Live().Live.IsTooHot);
        engine.Rest(false);
        await Task.Delay(600);
        var (fraction, live) = engine.Live();
        Assert.True(fraction > 0 && live.Speed > 1e6, $"{fraction} {live.Speed}");
        await run.WaitAsync(TimeSpan.FromSeconds(30));
        Assert.Equal(0, engine.Live().Live.RemainingSeconds);
    }

    [Fact]
    public void The_rest_of_the_time_knows_that_a_hard_disk_gets_slower()
    {
        // at the beginning: 1 TB at 200 MB/s would be 83 minutes, the inner tracks make it about 106
        Assert.Equal(1, DiskZones.SpeedAt(0));
        Assert.Equal(0.5, DiskZones.SpeedAt(1), 3);
        Assert.InRange(DiskZones.TimeBetween(0, 1), 1.25, 1.35);
        Assert.Equal(DiskZones.TimeBetween(0, 1), DiskZones.TimeBetween(0, 0.37) + DiskZones.TimeBetween(0.37, 1), 6);

        // a simulated disk of 400 MB that really slows down: the guess after a quarter is close to what it takes
        var device = new DiskDevice { Number = 3, Size = 400L << 20, IsSolidState = false };
        var order = Order(WipeMethodId.Zeros, Verification.None, size: device.Size) with { IsHard = true };
        var engine = new WipeEngine(new SimulatedDisk(device, order, 200e6), order, () => true);
        var watch = System.Diagnostics.Stopwatch.StartNew();
        (double At, double Left)? guess = null;
        var run = Task.Run(() => engine.Run(CancellationToken.None));
        while (!run.IsCompleted)
        {
            if (guess is null && engine.Live() is { Fraction: > 0.35 } now && now.Live.RemainingSeconds is { } left)
            {
                guess = (watch.Elapsed.TotalSeconds, left);
            }

            Thread.Sleep(5);
        }

        var took = watch.Elapsed.TotalSeconds - guess!.Value.At;
        Assert.InRange(guess.Value.Left / took, 0.75, 1.3);
    }

    // ---- The disk erases itself ---------------------------------------------------------------------------------------------------------

    [Fact]
    public void A_disk_that_erases_itself_is_believed_only_when_the_old_data_is_gone()
    {
        var good = new MemoryDisk(Size);
        good.OnEraseItself = () => good.Data.AsSpan().Clear();
        var engine = Engine(good, Order(WipeMethodId.Firmware));
        engine.Run(CancellationToken.None);
        Assert.True(engine.Stand().Compared >= 1000 * 4096);
        Assert.Equal(WipePhase.Firmware, Assert.Single(engine.Stand().Passes).Phase);

        var liar = new MemoryDisk(Size) { OnEraseItself = () => { } };
        Assert.Equal(WipeProblem.NotErased, Assert.Throws<WipeStoppedException>(() => Engine(liar, Order(WipeMethodId.Firmware)).Run(CancellationToken.None)).Problem);

        var partly = new MemoryDisk(Size);
        partly.OnEraseItself = () => partly.Data.AsSpan(0, Size / 2).Clear();
        Assert.Equal(WipeProblem.NotErased, Assert.Throws<WipeStoppedException>(() => Engine(partly, Order(WipeMethodId.Firmware)).Run(CancellationToken.None)).Problem);

        var old = new MemoryDisk(Size);
        Assert.Equal(WipeProblem.NotSupported, Assert.Throws<WipeStoppedException>(() => Engine(old, Order(WipeMethodId.Firmware)).Run(CancellationToken.None)).Problem);
    }

    // ---- Ranges -------------------------------------------------------------------------------------------------------------------------

    [Fact]
    public void Ranges_join_where_they_touch()
    {
        var ranges = new RangeList();
        ranges.Add(100, 10);
        ranges.Add(200, 10);
        ranges.Add(110, 10);
        Assert.Equal([new ByteRange(100, 20), new ByteRange(200, 10)], ranges.ToList());
        ranges.Add(90, 200);
        Assert.Equal([new ByteRange(90, 200)], ranges.ToList());
        Assert.Equal(200, ranges.Bytes);
        Assert.True(ranges.Touches(289, 5));
        Assert.False(ranges.Touches(290, 5));
    }
}
