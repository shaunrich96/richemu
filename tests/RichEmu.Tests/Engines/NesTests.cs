using RichEmu.Core;

namespace RichEmu.Tests.Engines;

[Collection("engine")]
public sealed class NesTests : IDisposable
{
    private readonly TempFolder _folder = new();
    private string Rom => _folder.File("test.nes", NesTestRom.Build());
    public void Dispose() => _folder.Dispose();

    [Fact]
    public void Draws_a_picture_at_the_right_size_and_speed()
    {
        using var core = Engine.Open(SystemId.Nes, Rom, _folder);
        core.Run(60);
        var video = core.Video;
        Assert.InRange(video.Width, 240, 283);
        Assert.InRange(video.Height, 224, 242);
        Assert.InRange(video.Aspect, 1.1, 1.5);
        Assert.InRange(core.FramesPerSecond, 59.9, 60.2);
        Assert.NotEqual(0xFF000000, core.CenterPixel());
    }

    [Fact]
    public void Holding_A_turns_the_screen_red()
    {
        using var core = Engine.Open(SystemId.Nes, Rom, _folder);
        core.Run(30);
        uint before = core.CenterPixel();
        core.Run(3, new Held(EmuButton.A));
        uint held = core.CenterPixel();
        Assert.NotEqual(before, held);
        Assert.True((held >> 16 & 0xFF) > 2 * (held & 0xFF), $"expected red, got {held:X8}");
        core.Run(3);
        uint released = core.CenterPixel();
        Assert.True((released >> 16 & 0xFF) < 2 * (released & 0xFF), $"expected not red, got {released:X8}");
    }

    [Fact]
    public void Produces_one_second_of_audible_sound_per_second()
    {
        using var core = Engine.Open(SystemId.Nes, Rom, _folder);
        core.Run(30);
        var buffer = new short[200_000];
        core.ReadAudio(buffer);
        int frames = 0;
        for (int i = 0; i < 60; i++) { core.Run(1); frames += core.ReadAudio(buffer.AsSpan(frames * 2)); }
        Assert.InRange(frames, 47_500, 48_500);
        Assert.True(buffer.Take(frames * 2).Max(Math.Abs) > 500, "silent");
    }

    [Fact]
    public void Loading_a_state_replays_exactly_the_same_picture()
    {
        using var core = Engine.Open(SystemId.Nes, Rom, _folder);
        core.Run(45);
        byte[] state = core.SaveState();
        core.Run(30);
        uint[] first = core.Video.Pixels.ToArray();
        core.Run(17);
        Assert.NotEqual(first, core.Video.Pixels.ToArray());
        core.LoadState(state);
        core.Run(30);
        Assert.Equal(first, core.Video.Pixels.ToArray());
    }

    [Fact]
    public void Rejects_a_damaged_state_and_keeps_running()
    {
        using var core = Engine.Open(SystemId.Nes, Rom, _folder);
        core.Run(5);
        Assert.Throws<EmulationException>(() => core.LoadState(new byte[500]));
        core.Run(5);
    }

    [Fact]
    public void Achievements_can_read_memory()
    {
        using var core = Engine.Open(SystemId.Nes, Rom, _folder);
        core.Run(40);
        var a = new byte[1]; var b = new byte[1];
        Assert.Equal(1, core.ReadMemory(0x10, a));
        core.Run(5);
        core.ReadMemory(0x10, b);
        // A real NES can miss one vertical blank when a game polls for it.
        Assert.InRange((byte)(b[0] - a[0]), 4, 5);
        Assert.Equal(0, core.ReadMemory(0xFFFFFF, a));
    }

    [Fact]
    public void Battery_save_survives_closing_the_game()
    {
        byte[] save; var counter = new byte[1];
        using (var core = Engine.Open(SystemId.Nes, Rom, _folder))
        {
            core.Run(100);
            save = core.GetSave();
            core.ReadMemory(0x6000, counter);
            Assert.NotEqual(0, counter[0]);
        }
        Assert.NotEmpty(save);
        using var again = Engine.Open(SystemId.Nes, Rom, _folder, save);
        var restored = new byte[1];
        again.ReadMemory(0x6000, restored);
        Assert.Equal(counter[0], restored[0]);
    }

    [Fact]
    public void Never_writes_beside_the_game()
    {
        string rom = Rom;
        byte[] before = File.ReadAllBytes(rom);
        using (var core = Engine.Open(SystemId.Nes, rom, _folder)) { core.Run(20); core.GetSave(); }
        Assert.Equal(before, File.ReadAllBytes(rom));
        Assert.Equal([rom], Directory.GetFileSystemEntries(_folder.Path));
    }

    [Fact]
    public void Opens_a_path_with_accents_and_Japanese()
    {
        string rom = _folder.File("Pokémon ゲーム.nes", NesTestRom.Build());
        using var core = Engine.Open(SystemId.Nes, rom, _folder);
        core.Run(5);
        Assert.True(core.Video.Number > 0);
    }

    [Fact]
    public void Explains_a_damaged_or_missing_game()
    {
        string bad = _folder.File("bad.nes", [1, 2, 3, 4, 5]);
        Assert.Contains("not a valid game", Assert.Throws<EmulationException>(() => Engine.Open(SystemId.Nes, bad, _folder)).Message);
        Assert.Contains("could not be opened", Assert.Throws<EmulationException>(() => Engine.Open(SystemId.Nes, bad + "x", _folder)).Message);
    }

    [Fact]
    public void Rejects_a_damaged_battery_save()
    {
        string rom = Rom;
        Assert.Contains("save file", Assert.Throws<EmulationException>(() => Engine.Open(SystemId.Nes, rom, _folder, [1, 2, 3, 4, 5, 6])).Message);
    }
}
