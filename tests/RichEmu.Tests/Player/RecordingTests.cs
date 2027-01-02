using System.Buffers.Binary;
using System.Text;
using RichEmu.Player;
using RichEmu.Player.Recording;

namespace RichEmu.Tests.Player;

public sealed class RecordingTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("richemu-recording").FullName;
    private string File(string name) => Path.Combine(_folder, name);
    public void Dispose() => Directory.Delete(_folder, true);

    private sealed class FakeFile(string path) : IVideoFile
    {
        public readonly List<(byte[] Data, long Time, long Duration)> Pictures = [];
        public readonly List<(int Frames, long Time)> Sounds = [];
        public readonly ManualResetEventSlim Go = new(true);
        public Exception? Fails;
        public bool Finished;
        private readonly FileStream _file = System.IO.File.Create(path);
        public void AddPicture(ReadOnlySpan<byte> nv12, long time, long duration) { Go.Wait(); if (Fails is not null) throw Fails; Pictures.Add((nv12.ToArray(), time, duration)); }
        public void AddSound(ReadOnlySpan<short> stereo, long time, long duration) => Sounds.Add((stereo.Length / 2, time));
        public void Finish() => Finished = true;
        public void Dispose() => _file.Dispose();
    }

    private static void WaitFor(Func<bool> condition) => Assert.True(SpinWait.SpinUntil(condition, TimeSpan.FromSeconds(20)));

    private (VideoRecorder Recorder, FakeFile Video) Start(string name = "a.mp4", int width = 16, int height = 8)
    {
        FakeFile? video = null;
        var recorder = new VideoRecorder(File(name), width, height, path => video = new FakeFile(path));
        WaitFor(() => recorder.Ready);
        return (recorder, video!);
    }

    [Theory]
    [InlineData(4 / 3.0, 1080, 1440, 1080)]
    [InlineData(480 / 272.0, 1080, 1906, 1080)]
    [InlineData(16 / 9.0, 720, 1280, 720)]
    [InlineData(256 / 384.0, 1080, 720, 1080)]
    [InlineData(21 / 9.0, 1080, 1920, 822)]
    [InlineData(0, 720, 960, 720)]
    public void Videos_have_the_shape_of_the_picture(double aspect, int lines, int width, int height) => Assert.Equal((width, height), VideoLayout.RecordingSize(aspect, lines));

    [Theory]
    [InlineData(0xFF000000, 16, 128, 128)]
    [InlineData(0xFFFFFFFF, 235, 128, 128)]
    [InlineData(0xFFFF0000, 63, 102, 240)]
    [InlineData(0xFF00FF00, 173, 42, 26)]
    [InlineData(0xFF0000FF, 32, 240, 118)]
    public void Colors_are_the_ones_video_players_expect(uint color, int y, int u, int v)
    {
        const int width = 38, height = 4; // not a multiple of what is worked out at once
        var nv12 = new byte[width * height * 3 / 2];
        Nv12.Convert(Enumerable.Repeat(color, width * height).ToArray(), width, height, nv12);
        Assert.All(nv12[..(width * height)], b => Assert.InRange(b, y - 1, y + 1));
        Assert.All(nv12[(width * height)..].Where((_, i) => i % 2 == 0), b => Assert.InRange(b, u - 1, u + 1));
        Assert.All(nv12[(width * height)..].Where((_, i) => i % 2 == 1), b => Assert.InRange(b, v - 1, v + 1));
    }

    [Fact]
    public void Pictures_and_sound_follow_the_games_clock()
    {
        var (recorder, video) = Start();
        for (int i = 0; i < 120; i++)
        {
            recorder.Step(1 / 60.0, new short[1600]);
            WaitFor(() => recorder.TakeBuffer() is { } buffer && Add(buffer));
        }
        bool Add(uint[] buffer) { Array.Fill(buffer, 0xFFFFFFFF); recorder.AddPicture(buffer); return true; }
        recorder.Dispose();
        Assert.Equal(120, video.Pictures.Count);
        Assert.Equal(0, video.Pictures[0].Time);
        Assert.InRange(video.Pictures[^1].Time + video.Pictures[^1].Duration, 19_999_990, 20_000_010);
        Assert.All(video.Pictures, p => Assert.Equal(235, p.Data[0]));
        Assert.Equal(96000, video.Sounds.Sum(s => s.Frames));
        Assert.True(video.Finished && recorder.Saved && recorder.Problem is null);
        Assert.Equal([File("a.mp4")], Directory.GetFiles(_folder));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(780)] // a little less than a sixtieth of a second has
    [InlineData(820)]
    public void Sound_never_drifts_away_from_the_picture(int perFrame)
    {
        var (recorder, video) = Start();
        for (int i = 0; i < 3600; i++) recorder.Step(1 / 60.0, new short[perFrame * 2]);
        recorder.Dispose();
        Assert.InRange(video.Sounds.Sum(s => s.Frames) / 48000.0, 59.89, 60.11);
        long at = 0;
        foreach (var (frames, time) in video.Sounds) { Assert.InRange(time, at * 10_000_000 / 48000 - 1, at * 10_000_000 / 48000 + 1); at += frames; }
    }

    [Fact]
    public void A_slow_computer_loses_pictures_but_no_sound_and_never_holds_up_the_game()
    {
        var (recorder, video) = Start();
        video.Go.Reset();
        for (int i = 0; i < 60; i++)
        {
            recorder.Step(1 / 60.0, new short[1600]);
            if (recorder.TakeBuffer() is { } buffer) recorder.AddPicture(buffer);
        }
        Assert.Equal(52, recorder.PicturesLeftOut);
        video.Go.Set();
        recorder.Dispose();
        Assert.Equal(8, video.Pictures.Count);
        Assert.Equal(48000, video.Sounds.Sum(s => s.Frames));
    }

    [Fact]
    public void A_failure_ends_the_recording_and_is_explained()
    {
        var (recorder, video) = Start();
        video.Fails = new IOException("There is not enough space on the disk.");
        recorder.Step(1 / 60.0, []);
        recorder.AddPicture(recorder.TakeBuffer()!);
        WaitFor(() => recorder.Done);
        Assert.Contains("not enough space", recorder.Problem);
        Assert.Null(recorder.TakeBuffer());
        recorder.Step(1 / 60.0, new short[1600]);
        recorder.Dispose();
        Assert.Empty(Directory.GetFiles(_folder));

        using var refused = new VideoRecorder(File("b.mp4"), 16, 8, _ => throw new RecordingException("No encoder."));
        WaitFor(() => refused.Done);
        Assert.Equal("No encoder.", refused.Problem);
    }

    [Fact]
    public void Leftovers_are_removed_but_not_a_recording_in_progress()
    {
        System.IO.File.WriteAllText(File("old.mp4" + VideoRecorder.Unfinished), "half");
        System.IO.File.WriteAllText(File("keep.mp4"), "whole");
        var (recorder, _) = Start("now.mp4");
        VideoRecorder.CleanUp(_folder);
        Assert.Equal(["keep.mp4", "now.mp4" + VideoRecorder.Unfinished], Directory.GetFiles(_folder).Select(Path.GetFileName).Order());
        recorder.Dispose();
        VideoRecorder.CleanUp(File("missing"));
    }

    /// <summary>The real encoder. What the video looks like is checked with the finished program in the Windows workflow.</summary>
    [Fact]
    public void Windows_writes_a_video_with_picture_and_sound()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var recorder = new VideoRecorder(File("real.mp4"), 1440, 1080, path => OperatingSystem.IsWindows() ? new WindowsVideoFile(path, 1440, 1080, 60.0988) : throw new PlatformNotSupportedException());
        WaitFor(() => recorder.Ready || recorder.Done);
        for (int i = 0; i < 90 && recorder.Problem is null; i++)
        {
            recorder.Step(1 / 60.0988, new short[1598]);
            WaitFor(() => recorder.Problem is not null || recorder.TakeBuffer() is { } buffer && Add(buffer, (uint)i));
        }
        bool Add(uint[] buffer, uint shade) { Array.Fill(buffer, 0xFF000000 | shade * 0x20100); recorder.AddPicture(buffer); return true; }
        recorder.Dispose();
        Assert.Null(recorder.Problem);
        byte[] file = System.IO.File.ReadAllBytes(recorder.File);
        int header = file.AsSpan().IndexOf("mvhd"u8);
        Assert.True(header > 0, "the video has no index");
        double seconds = BinaryPrimitives.ReadUInt32BigEndian(file.AsSpan(header + 20)) / (double)BinaryPrimitives.ReadUInt32BigEndian(file.AsSpan(header + 16));
        Assert.InRange(seconds, 1.4, 1.7);
        foreach (string kind in new[] { "avc1", "mp4a" }) Assert.True(file.AsSpan().IndexOf(Encoding.ASCII.GetBytes(kind)) > 0, $"no {kind}");
    }
}
