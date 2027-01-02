using System.Buffers.Binary;
using RichEmu.Core;
using RichEmu.Native;

namespace RichEmu.Tests.Engines;

[Collection("engine")]
public sealed class CartridgeTests : IDisposable
{
    private readonly TempFolder _folder = new();
    private string Write(TestRom rom) => _folder.File("test" + rom.Extension, rom.Data);
    private IEmulatorCore Open(TestRom rom, byte[]? save = null)
    {
        var core = Engine.Open(rom.System, Write(rom), _folder, save);
        if (save is null && rom.Loading > 0) core.Run(rom.Loading);
        return core;
    }
    public void Dispose() => _folder.Dispose();

    [Theory, InlineData(SystemId.Nes), InlineData(SystemId.Snes), InlineData(SystemId.Genesis), InlineData(SystemId.N64),
        InlineData(SystemId.GameBoy), InlineData(SystemId.GameBoyColor), InlineData(SystemId.Gba), InlineData(SystemId.Ds), InlineData(SystemId.Ps1), InlineData(SystemId.Saturn), InlineData(SystemId.Dreamcast), InlineData(SystemId.GameCube)]
    public void Draws_a_picture_at_the_right_size_and_speed(SystemId system)
    {
        var rom = TestRom.For(system);
        using var core = Open(rom);
        core.Run(60);
        var video = core.Video;
        Assert.InRange(video.Width, 160, 1420);
        Assert.InRange(video.Height, 144, 490);
        Assert.InRange(video.Aspect, rom.MinAspect, 1.6);
        Assert.InRange(core.FramesPerSecond, 59.7, 60.2);
        Assert.NotEqual(0xFF000000, core.CenterPixel());
    }

    [Theory, InlineData(SystemId.Nes, 256, 240, 1.219), InlineData(SystemId.Snes, 512, 224, 1.306), InlineData(SystemId.Genesis, 1280, 224, 1.306)]
    public void Shows_only_the_game_without_the_border_around_it(SystemId system, int width, int height, double aspect)
    {
        using var core = Open(TestRom.For(system));
        core.Run(10);
        var video = core.Video;
        Assert.Equal((width, height), (video.Width, video.Height));
        Assert.Equal(aspect, video.Aspect, 3);
    }

    [Theory, InlineData(SystemId.Nes), InlineData(SystemId.Snes), InlineData(SystemId.Genesis), InlineData(SystemId.N64),
        InlineData(SystemId.GameBoy), InlineData(SystemId.GameBoyColor), InlineData(SystemId.Gba), InlineData(SystemId.Ds), InlineData(SystemId.Ps1), InlineData(SystemId.Saturn), InlineData(SystemId.Dreamcast), InlineData(SystemId.GameCube)]
    public void Holding_A_turns_the_screen_red(SystemId system)
    {
        var rom = TestRom.For(system);
        using var core = Open(rom);
        core.Run(30);
        uint before = core.CenterPixel();
        core.Run(3, new Held(rom.RedButton));
        uint held = core.CenterPixel();
        Assert.NotEqual(before, held);
        if (system == SystemId.GameBoy) { Assert.Equal(0xFF000000, held); return; } // it has no colors, so the program goes black
        Assert.True((held >> 16 & 0xFF) > 2 * (held & 0xFF), $"expected red, got {held:X8}");
        core.Run(3);
        uint released = core.CenterPixel();
        Assert.True((released >> 16 & 0xFF) < 2 * (released & 0xFF), $"expected not red, got {released:X8}");
    }

    [Theory, InlineData(SystemId.Nes), InlineData(SystemId.Snes), InlineData(SystemId.Genesis), InlineData(SystemId.N64),
        InlineData(SystemId.GameBoy), InlineData(SystemId.GameBoyColor), InlineData(SystemId.Gba), InlineData(SystemId.Ds), InlineData(SystemId.Ps1), InlineData(SystemId.Saturn), InlineData(SystemId.Dreamcast), InlineData(SystemId.GameCube)]
    public void Produces_one_second_of_audible_sound_per_second(SystemId system)
    {
        var rom = TestRom.For(system);
        using var core = Open(rom);
        core.Run(30);
        var buffer = new short[200_000];
        core.ReadAudio(buffer);
        int frames = 0;
        for (int i = 0; i < 60; i++) { core.Run(1); frames += core.ReadAudio(buffer.AsSpan(frames * 2)); }
        Assert.InRange(frames, core.SampleRate * 0.99, core.SampleRate * 1.01);
        if (rom.Audible) Assert.True(buffer.Take(frames * 2).Max(Math.Abs) > 500, "silent");
    }

    [Theory, InlineData(SystemId.Nes), InlineData(SystemId.Snes), InlineData(SystemId.Genesis), InlineData(SystemId.N64),
        InlineData(SystemId.GameBoy), InlineData(SystemId.GameBoyColor), InlineData(SystemId.Gba), InlineData(SystemId.Ds), InlineData(SystemId.Ps1), InlineData(SystemId.Saturn), InlineData(SystemId.Dreamcast), InlineData(SystemId.GameCube)]
    public void Loading_a_state_replays_the_same_picture(SystemId system)
    {
        var rom = TestRom.For(system);
        using var core = Open(rom);
        core.Run(45);
        byte[] state = core.SaveState();
        core.Run(30);
        uint[] first = core.Video.Pixels.ToArray();
        core.Run(7); // the colors repeat every 16 frames
        if (system != SystemId.GameBoy) Assert.NotEqual(first, core.Video.Pixels.ToArray()); // only two shades, so it may match
        core.LoadState(state);
        core.Run(30);
        uint[] again = core.Video.Pixels.ToArray();
        Assert.Equal(first.Length, again.Length);
        // The N64's video chip adds random noise of its own; the program's colors are at least 48 apart.
        int allowed = system == SystemId.N64 ? 16 : 0;
        int worst = first.Zip(again).Max(p => new[] { 0, 8, 16 }.Max(shift => Math.Abs((int)(p.First >> shift & 0xFF) - (int)(p.Second >> shift & 0xFF))));
        Assert.InRange(worst, 0, allowed);
    }

    [Theory, InlineData(SystemId.Nes), InlineData(SystemId.Snes), InlineData(SystemId.Genesis), InlineData(SystemId.N64),
        InlineData(SystemId.GameBoy), InlineData(SystemId.GameBoyColor), InlineData(SystemId.Gba), InlineData(SystemId.Ds), InlineData(SystemId.Ps1), InlineData(SystemId.Saturn), InlineData(SystemId.Dreamcast), InlineData(SystemId.GameCube)]
    public void Rejects_a_damaged_state_and_keeps_running(SystemId system)
    {
        var rom = TestRom.For(system);
        using var core = Open(rom);
        core.Run(5);
        Assert.Throws<EmulationException>(() => core.LoadState(new byte[500]));
        core.Run(5);
    }

    [Theory, InlineData(SystemId.Nes), InlineData(SystemId.Snes), InlineData(SystemId.Genesis), InlineData(SystemId.N64),
        InlineData(SystemId.GameBoy), InlineData(SystemId.GameBoyColor), InlineData(SystemId.Gba), InlineData(SystemId.Ds), InlineData(SystemId.Ps1), InlineData(SystemId.Saturn), InlineData(SystemId.Dreamcast), InlineData(SystemId.GameCube)]
    public void Achievements_can_read_memory(SystemId system)
    {
        var rom = TestRom.For(system);
        using var core = Open(rom);
        core.Run(40);
        var a = new byte[1]; var b = new byte[1];
        Assert.Equal(1, core.ReadMemory(rom.CounterAddress, a));
        core.Run(5);
        core.ReadMemory(rom.CounterAddress, b);
        // A real NES can miss one vertical blank when a game polls for it.
        Assert.InRange((byte)(b[0] - a[0]), 4, 5);
        Assert.Equal(0, core.ReadMemory(0x3FFFFFF, a));
    }

    [Theory, InlineData(SystemId.Nes), InlineData(SystemId.Snes), InlineData(SystemId.Genesis), InlineData(SystemId.N64),
        InlineData(SystemId.GameBoy), InlineData(SystemId.GameBoyColor), InlineData(SystemId.Gba), InlineData(SystemId.Ds), InlineData(SystemId.Ps1), InlineData(SystemId.Saturn), InlineData(SystemId.Dreamcast), InlineData(SystemId.GameCube)]
    public void Battery_save_survives_closing_the_game(SystemId system)
    {
        var rom = TestRom.For(system);
        byte[] fresh, save;
        using (var core = Open(rom))
        {
            fresh = core.GetSave();
            core.Run(100);
            save = core.GetSave();
        }
        Assert.NotEmpty(save);
        Assert.NotEqual(fresh, save);
        using var again = Open(rom, save);
        Assert.Equal(save, again.GetSave());
    }

    [Theory, InlineData(SystemId.Nes), InlineData(SystemId.Snes), InlineData(SystemId.Genesis), InlineData(SystemId.N64),
        InlineData(SystemId.GameBoy), InlineData(SystemId.GameBoyColor), InlineData(SystemId.Gba), InlineData(SystemId.Ds), InlineData(SystemId.Ps1), InlineData(SystemId.Saturn), InlineData(SystemId.Dreamcast), InlineData(SystemId.GameCube)]
    public void Never_writes_beside_the_game(SystemId system)
    {
        var rom = TestRom.For(system);
        string path = Write(rom);
        byte[] before = File.ReadAllBytes(path);
        using (var core = Engine.Open(system, path, _folder)) { core.Run(20); core.GetSave(); }
        Assert.Equal(before, File.ReadAllBytes(path));
        Assert.Equal([path], Directory.GetFiles(_folder.Path));
    }

    [Theory, InlineData(SystemId.Nes), InlineData(SystemId.Snes), InlineData(SystemId.Genesis), InlineData(SystemId.N64),
        InlineData(SystemId.GameBoy), InlineData(SystemId.GameBoyColor), InlineData(SystemId.Gba), InlineData(SystemId.Ds), InlineData(SystemId.Ps1), InlineData(SystemId.Saturn), InlineData(SystemId.Dreamcast), InlineData(SystemId.GameCube)]
    public void Opens_a_path_with_accents_and_Japanese(SystemId system)
    {
        var rom = TestRom.For(system);
        string path = _folder.File("Pokémon ゲーム" + rom.Extension, rom.Data);
        using var core = Engine.Open(system, path, _folder);
        core.Run(20); // the N64 takes a few frames to start
        Assert.True(core.Video.Number > 0);
    }

    [Theory, InlineData(SystemId.Nes), InlineData(SystemId.Snes), InlineData(SystemId.Genesis), InlineData(SystemId.N64),
        InlineData(SystemId.GameBoy), InlineData(SystemId.GameBoyColor), InlineData(SystemId.Gba), InlineData(SystemId.Ds), InlineData(SystemId.Ps1), InlineData(SystemId.Saturn), InlineData(SystemId.Dreamcast), InlineData(SystemId.GameCube)]
    public void Explains_a_damaged_or_missing_game(SystemId system)
    {
        var rom = TestRom.For(system);
        string bad = _folder.File("bad" + rom.Extension, [1, 2, 3, 4, 5]);
        Assert.Contains("not a valid game", Assert.Throws<EmulationException>(() => Engine.Open(system, bad, _folder)).Message);
        Assert.Contains("could not be opened", Assert.Throws<EmulationException>(() => Engine.Open(system, bad + "x", _folder)).Message);
    }

    [Theory, InlineData(SystemId.Nes), InlineData(SystemId.Snes), InlineData(SystemId.Genesis), InlineData(SystemId.N64),
        InlineData(SystemId.GameBoy), InlineData(SystemId.GameBoyColor), InlineData(SystemId.Gba), InlineData(SystemId.Ds), InlineData(SystemId.Ps1), InlineData(SystemId.Saturn), InlineData(SystemId.Dreamcast), InlineData(SystemId.GameCube)]
    public void Rejects_a_damaged_battery_save(SystemId system)
    {
        var rom = TestRom.For(system);
        string path = Write(rom);
        Assert.Contains("save file", Assert.Throws<EmulationException>(() => Engine.Open(system, path, _folder, [1, 2, 3, 4, 5, 6])).Message);
    }

    [Fact]
    public void Our_Saturn_BIOS_answers_the_calls_that_games_make()
    {
        using var core = Engine.Open(SystemId.Saturn, Write(TestRom.For(SystemId.Saturn)), _folder);
        core.Run(60);
        // The program checks them itself, and leaves 1000, or the number of the first check that failed.
        var result = new byte[4];
        core.ReadMemory(0x150020, result);
        Assert.Equal(1000, BinaryPrimitives.ReadInt32BigEndian(result));
    }

    /// <summary>
    /// Our own N64 program never leaves the cartridge's boot area, where ares runs code the slow way. Real games start with
    /// Nintendo's boot code and run from main memory, where ares translates them. RICHEMU_N64_PROGRAM names a program that does the same.
    /// </summary>
    [Theory, InlineData("SD"), InlineData("HD")]
    public void An_N64_program_that_starts_like_a_real_game_shows_its_picture(string quality)
    {
        if (Environment.GetEnvironmentVariable("RICHEMU_N64_PROGRAM") is not { Length: > 0 } file) return;
        // The boot code reads a little past the end of this one, where real cartridges still have data.
        byte[] data = File.ReadAllBytes(file);
        Array.Resize(ref data, 8 << 20);
        using var core = (NativeCore)CoreFactory.Create(SystemId.N64);
        core.SetOption("n64_boot_check", "true");
        core.SetOption("n64_quality", quality);
        core.Load(_folder.File("program.v64", data), new CorePaths(CoreFactory.ResourceFolder, _folder.Path), default);
        core.Run(150);
        var pixels = core.Video.Pixels;
        int lit = 0;
        foreach (uint pixel in pixels) if ((pixel & 0xFFFFFF) != 0) lit++;
        Assert.True(lit > pixels.Length / 2, $"{lit} of {pixels.Length} dots are lit");
    }

    [Fact]
    public void A_Saturn_BIOS_that_the_person_supplies_is_used_instead_of_ours()
    {
        var bios = new byte[0x80000];
        TestRom.Program("SaturnBios.bin").CopyTo(bios, 0);
        string folder = Directory.CreateDirectory(Path.Combine(_folder.Path, "bios")).FullName;
        File.WriteAllBytes(Path.Combine(folder, "saturn-test.bin"), bios);
        using var core = Engine.Open(SystemId.Saturn, Write(TestRom.For(SystemId.Saturn)), _folder, bios: folder);
        core.Run(20);
        // This one counts in a place of its own, and doesn't start the disc.
        var counter = new byte[1];
        core.ReadMemory(0x100013, counter);
        Assert.InRange(counter[0], 10, 20);
        core.ReadMemory(0x150013, counter);
        Assert.Equal(0, counter[0]);
    }

    [Fact]
    public void Touching_the_lower_DS_screen_reaches_the_game()
    {
        using var core = Open(TestRom.For(SystemId.Ds));
        core.Run(20);
        // While touched, the program colors the lower screen red = x / 8, green = y / 8, each in steps of 8.
        uint Lower(PointerState pointer) { core.Run(5, new Held { Touch = pointer }); var v = core.Video; return v.Pixels[300 * v.Width + 128] & 0xF8F8F8; }
        Assert.Equal(0u, Lower(PointerState.None));
        Assert.Equal(0x806000u, Lower(new(0.5, 0.75, true)));
        Assert.Equal(0x409000u, Lower(new(0.25, 0.875, true)));
        Assert.Equal(0x400000u, Lower(new(0.25, 0.2, true))); // a stroke that leaves the screen stays at its edge
        Assert.Equal(0u, Lower(new(0.25, 0.2, false)));
        Assert.Equal(0u, Lower(new(0.5, 0.25, true)));       // starting on the upper screen does nothing
        Assert.Equal(0u, Lower(new(0.5, 0.75, true)));       // even when it then moves down
        Assert.Equal(0u, Lower(new(0.5, 0.75, false)));
        Assert.Equal(0x806000u, Lower(new(0.5, 0.75, true)));
    }

    [Fact]
    public void Snes_standard_picture_mode_works_and_refuses_states_from_the_other_mode()
    {
        var rom = TestRom.For(SystemId.Snes);
        byte[] accurate;
        using (var core = Open(rom)) { core.Run(10); accurate = core.SaveState(); }
        try
        {
            using var core = (NativeCore)CoreFactory.Create(SystemId.Snes);
            core.SetOption("snes_accurate", "false");
            core.Load(Write(rom), new CorePaths(CoreFactory.ResourceFolder, _folder.Path), []);
            core.Run(30);
            Assert.Equal(0xFFu, core.CenterPixel() & 0xFF); // blue
            byte[] state = core.SaveState();
            core.Run(3, new Held(rom.RedButton));
            Assert.Equal(0xFF0000u, core.CenterPixel() & 0xFF00FF);
            Assert.Throws<EmulationException>(() => core.LoadState(accurate));
            core.LoadState(state);
            core.Run(3);
            Assert.Equal(0xFFu, core.CenterPixel() & 0xFF);
        }
        finally { ((NativeCore)CoreFactory.Create(SystemId.Snes)).SetOption("snes_accurate", "true"); }
    }

    [Fact]
    public void GameCube_states_and_reset_work_the_way_the_app_runs_it()
    {
        var rom = TestRom.For(SystemId.GameCube);
        var core = (NativeCore)CoreFactory.Create(SystemId.GameCube);
        try
        {
            core.SetOption("gamecube_dual_core", "1");
            core.SetOption("gamecube_scale", "2");
            core.Load(Write(rom), new CorePaths(CoreFactory.ResourceFolder, _folder.Path), []);
            var counter = new byte[1];
            byte Counter() { core.ReadMemory(rom.CounterAddress, counter); return counter[0]; }
            core.Run(40);
            byte[] save = core.GetSave(), state = core.SaveState();
            byte then = Counter();
            core.Run(30);
            Assert.InRange(Counter(), then + 29, then + 31);
            Assert.Throws<EmulationException>(() => core.LoadState(state[..(state.Length / 3)]));
            core.Run(2);
            core.LoadState(state);
            Assert.Equal(then, Counter());
            core.Run(5);
            core.Reset();
            core.Run(5);
            Assert.InRange(Counter(), 1, 10);
            Assert.Equal(save, core.GetSave());
        }
        finally { core.SetOption("gamecube_dual_core", "0"); core.SetOption("gamecube_scale", "1"); core.Dispose(); }
    }

    [Fact]
    public void Games_closed_before_they_start_do_not_disturb_the_next_one()
    {
        for (int i = 0; i < 25; i++)
        {
            foreach (var system in new[] { SystemId.Genesis, SystemId.Nes, SystemId.Snes }) Open(TestRom.For(system)).Dispose();
            using var core = Open(TestRom.For(SystemId.Genesis));
            core.Run(2);
        }
    }

    [Fact]
    public void N64_without_Vulkan_explains_itself_instead_of_showing_black()
    {
        if (OperatingSystem.IsWindows()) return; // the loader path can only be redirected on macOS
        var rom = TestRom.For(SystemId.N64);
        string path = Write(rom);
        string smoke = Path.Combine(CoreFactory.EngineFolder, "..", "..", "smoke");
        if (!File.Exists(smoke)) return; // built by native/build.py ares
        var start = new System.Diagnostics.ProcessStartInfo(smoke, ["3", path, CoreFactory.ResourceFolder, "5"]) { RedirectStandardOutput = true };
        start.Environment["GRANITE_VULKAN_LIBRARY"] = "/usr/lib/libSystem.B.dylib"; // loads, but isn't Vulkan
        start.Environment["RICH_TEST_BOOT"] = "1";
        using var process = System.Diagnostics.Process.Start(start)!;
        string output = process.StandardOutput.ReadToEnd();
        Assert.Contains("graphics card with Vulkan support", output);
    }
}
