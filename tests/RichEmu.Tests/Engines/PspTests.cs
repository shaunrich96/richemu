using RichEmu.Core;

namespace RichEmu.Tests.Engines;

[Collection("engine")]
public sealed class PspTests : IDisposable
{
    private readonly TempFolder _folder = new(), _stick = new();
    private string Program => _folder.File("test.elf", PspTestProgram.Build());
    public void Dispose() { _folder.Dispose(); _stick.Dispose(); }
    private IEmulatorCore Open(string path) => Engine.Open(SystemId.Psp, path, _stick);
    private static uint Counter(IEmulatorCore core) { var b = new byte[4]; core.ReadMemory(PspTestProgram.CounterAddress, b); return BitConverter.ToUInt32(b); }

    [Fact]
    public void Draws_a_picture_at_the_right_speed()
    {
        using var core = Open(Program);
        core.Run(60);
        var video = core.Video;
        Assert.Equal((480, 272), (video.Width, video.Height));
        Assert.InRange(video.Aspect, 1.76, 1.77);
        Assert.InRange(core.FramesPerSecond, 59.9, 60);
        Assert.Equal(0xFFu, core.CenterPixel() & 0xFF); // blue
        uint before = Counter(core);
        core.Run(60);
        Assert.InRange(Counter(core) - before, 59u, 61u);
    }

    [Fact]
    public void Holding_Cross_turns_the_screen_red()
    {
        using var core = Open(Program);
        core.Run(30);
        core.Run(4, new Held(EmuButton.Cross));
        Assert.Equal(0xFFFF0000, core.CenterPixel());
        core.Run(4);
        Assert.Equal(0xFFu, core.CenterPixel() & 0xFF);
    }

    [Fact]
    public void Loading_a_state_goes_back_in_time()
    {
        using var core = Open(Program);
        core.Run(45);
        uint then = Counter(core);
        byte[] state = core.SaveState();
        core.Run(30);
        core.LoadState(state);
        Assert.Equal(then, Counter(core));
        core.Run(30);
        Assert.InRange(Counter(core) - then, 29u, 31u);
        Assert.Throws<EmulationException>(() => core.LoadState(new byte[200]));
        core.Run(5);
    }

    [Fact]
    public void Produces_sound_samples_at_the_right_rate()
    {
        using var core = Open(Program);
        core.Run(30);
        var buffer = new short[200_000];
        core.ReadAudio(buffer);
        int frames = 0;
        for (int i = 0; i < 60; i++) { core.Run(1); frames += core.ReadAudio(buffer); }
        Assert.InRange(frames, 43_000, 45_500);
    }

    [Fact]
    public void Explains_damaged_and_missing_games_and_can_start_another()
    {
        string bad = _folder.File("bad.iso", new byte[200_000]);
        Assert.Contains("PSP game", Assert.Throws<EmulationException>(() => Open(bad)).Message);
        string truncated = _folder.File("cut.cso", [.. "CISO"u8.ToArray(), .. new byte[30]]);
        Assert.Throws<EmulationException>(() => Open(truncated));
        Assert.Contains("could not be opened", Assert.Throws<EmulationException>(() => Open(bad + "x")).Message);
        using var core = Open(_folder.File("Pokémon ゲーム.elf", PspTestProgram.Build()));
        core.Run(20);
        Assert.True(core.Video.Number > 0);
    }

    [Fact]
    public void Writes_only_to_its_own_memory_stick_folder()
    {
        string program = Program;
        using (var core = Open(program)) core.Run(10);
        Assert.Equal([program], Directory.GetFileSystemEntries(_folder.Path));
    }
}
