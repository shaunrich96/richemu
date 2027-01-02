using RichEmu.Coop;
using RichEmu.Core;
using RichEmu.Native;

namespace RichEmu.Tests.Engines;

[Collection("engine")]
public sealed class Ps2Tests : IDisposable
{
    private const uint Facts = 0x150000;
    private readonly TempFolder _folder = new();
    private string Bios => Directory.CreateDirectory(Path.Combine(_folder.Path, "bios")).FullName;

    public Ps2Tests()
    {
        Assert.NotEmpty(Engine.Folder);
        // Our stand-in for the BIOS starts by itself and looks for the disc, so the tests need nothing of Sony's.
        var bios = TestRom.Program("Ps2Bios.bin");
        Array.Resize(ref bios, 4 << 20);
        File.WriteAllBytes(Path.Combine(Bios, "any name.bin"), bios);
    }

    public void Dispose() => _folder.Dispose();

    private NativeCore Start(string renderer = "software", int scale = 2, string? bios = null)
    {
        var core = (NativeCore)CoreFactory.Create(SystemId.Ps2);
        core.SetOption("ps2_renderer", renderer);
        core.SetOption("ps2_scale", scale.ToString());
        core.SetOption("ps2_full_boot", "1");
        try { core.Load(_folder.File("Ps2.iso", TestRom.Program("Ps2.iso")), new CorePaths(CoreFactory.ResourceFolder, _folder.Path, bios ?? Bios), []); }
        catch { core.Dispose(); throw; }
        core.Run(30);
        return core;
    }

    private static uint Word(IEmulatorCore core, int index)
    {
        var data = new byte[4];
        Assert.Equal(4, core.ReadMemory(Facts + (uint)index * 4, data));
        return BitConverter.ToUInt32(data);
    }

    [Theory, InlineData("software", 1), InlineData("vulkan", 1), InlineData("vulkan", 2)]
    public void Draws_and_listens_to_the_controller(string renderer, int scale)
    {
        using var core = Start(renderer, scale);
        Assert.Equal((640 * scale, 448 * scale), (core.Video.Width, core.Video.Height));
        Assert.Equal(4.0 / 3, core.Video.Aspect, 2);
        Assert.InRange(core.FramesPerSecond, 59, 60);
        Assert.Equal(0xFF0000FF, core.CenterPixel());
        Assert.Equal(0xFF00FF00, core.Video.Pixels[64 * scale * core.Video.Width + 64 * scale]);
        core.Run(10, new Held(EmuButton.Circle));
        Assert.Equal(0xFFFF0000, core.CenterPixel());
        core.Run(10);
        Assert.Equal(0xFF0000FF, core.CenterPixel());
    }

    [Fact]
    public void Sticks_rumble_and_sound_work()
    {
        using var core = Start();
        for (int i = 0; i < 10; i++) core.Run(1, new FrameInput([new PlayerInput { StickX = short.MaxValue, StickY = -32768, Buttons = 1u << (int)EmuButton.Cross }]));
        Assert.Equal(0x00FFu, Word(core, 2));
        Assert.True(core.Rumble(0).Strong > 20000 && core.Rumble(0).Weak > 20000);
        var buffer = new short[400_000];
        core.ReadAudio(buffer);
        int frames = 0;
        for (int i = 0; i < 120; i++) { core.Run(1); frames += core.ReadAudio(buffer); }
        Assert.InRange(frames, core.SampleRate * 1.9, core.SampleRate * 2.1);
        Assert.True(buffer.Max() > 10000);
    }

    [Fact]
    public void Save_states_go_back_to_the_same_moment()
    {
        using var core = Start();
        byte[] state = core.SaveState();
        uint then = Word(core, 0);
        core.Run(50);
        Assert.InRange(Word(core, 0), then + 48, then + 52);
        core.LoadState(state);
        Assert.InRange(Word(core, 0), then - 1, then + 1);
        core.Run(5);
        Assert.Equal(0xFF0000FF, core.CenterPixel());
        core.Reset();
        core.Run(10);
        Assert.InRange(Word(core, 0), 1u, 12u);
    }

    [Fact]
    public void Reads_the_disc_and_plays_one_game_after_another()
    {
        using (var core = Start())
        {
            for (int i = 0; i < 20 && Word(core, 3) == 0; i++) core.Run(30); // the drive needs some seconds to look at a new disc
            Assert.Equal(0x4F4F42u, Word(core, 3)); // BOO, from SYSTEM.CNF
        }
        using var next = Start();
        Assert.Equal(0xFF0000FF, next.CenterPixel());
    }

    [Fact]
    public void Prefers_a_real_bios_to_the_free_replacement()
    {
        // One that does nothing under the replacement's name, next to one that draws.
        var idle = TestRom.Program("Ps2Bios.bin");
        idle.AsSpan(0, 0x10000).Clear();
        Array.Resize(ref idle, 4 << 20);
        File.WriteAllBytes(Path.Combine(Bios, RichEmu.Library.BiosFiles.OpenPs2), idle);
        File.Move(Path.Combine(Bios, "any name.bin"), Path.Combine(Bios, "scph.bin"));
        using var core = Start();
        Assert.Equal(0xFF0000FF, core.CenterPixel());
    }

    [Fact]
    public void Says_that_it_needs_a_bios()
    {
        string empty = Directory.CreateDirectory(Path.Combine(_folder.Path, "empty")).FullName;
        Assert.Contains("BIOS", Assert.Throws<EmulationException>(() => Start(bios: empty)).Message);
    }
}
