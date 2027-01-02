using RichEmu.Coop;
using RichEmu.Core;
using RichEmu.Native;

namespace RichEmu.Tests.Engines;

/// <summary>One Xbox serves a whole process, as it does in the app, so these tests share its folder and its disk.</summary>
public sealed class XboxFolder : IDisposable
{
    public TempFolder Folder { get; } = new();
    public string Bios { get; }

    public XboxFolder()
    {
        Assert.NotEmpty(Engine.Folder);
        Bios = Directory.CreateDirectory(Path.Combine(Folder.Path, "bios", "xbox")).Parent!.FullName;
        File.WriteAllBytes(Path.Combine(Bios, "xbox", "anything.bin"), TestRom.Program("XboxBios.bin"));
    }

    public NativeCore Open(string game)
    {
        var core = (NativeCore)CoreFactory.Create(SystemId.Xbox);
        // Our stand-in for the BIOS starts by itself and then runs the disc, so the tests need nothing of Microsoft's.
        core.SetOption("xbox_boot", "bios");
        core.SetOption("xbox_scale", "2");
        core.SetOption("game", "test");
        try { core.Load(game, new CorePaths(CoreFactory.ResourceFolder, Folder.Path, Bios), []); }
        catch { core.Dispose(); throw; }
        return core;
    }

    public NativeCore Start(string disc)
    {
        // The console keeps the last disc open until it gets another one, and Windows lets nobody write to it then.
        string game = Path.Combine(Folder.Path, disc);
        if (!File.Exists(game)) Folder.File(disc, TestRom.Program(disc));
        var core = Open(game);
        core.Run(120);
        return core;
    }

    public void Dispose() => Folder.Dispose();
}

[Collection("engine")]
public sealed class XboxTests(XboxFolder xbox) : IClassFixture<XboxFolder>
{
    private static uint Word(IEmulatorCore core, uint address)
    {
        var data = new byte[4];
        Assert.Equal(4, core.ReadMemory(address, data));
        return BitConverter.ToUInt32(data);
    }

    [Theory, InlineData("Xbox.iso", 0x20555043u), InlineData("XboxGpu.iso", 0x20555047u)]
    public void Plays_a_disc(string disc, uint marker)
    {
        using var core = xbox.Start(disc);
        Assert.Equal(marker, Word(core, 0x150004)); // read from the disc
        Assert.Equal(60, core.FramesPerSecond);
        // Only what the graphics chip draws can be drawn in more detail.
        int scale = disc == "XboxGpu.iso" ? 2 : 1;
        Assert.Equal((640 * scale, 480 * scale), (core.Video.Width, core.Video.Height));
        Assert.Equal(4.0 / 3, core.Video.Aspect, 3);
        Assert.Equal(0xFF0000FF, core.CenterPixel());
        core.Run(20, new Held(EmuButton.A));
        Assert.Equal(0xFFFF0000, core.CenterPixel());
        core.Run(20);
        Assert.Equal(0xFF0000FF, core.CenterPixel());
        // The graphics chip draws a green square in the corner; the other disc only uses the processor.
        uint corner = core.Video.Pixels[96 * scale * core.Video.Width + 96 * scale];
        Assert.Equal(disc == "XboxGpu.iso" ? 0xFF00FF00 : 0xFF0000FF, corner);
    }

    [Fact]
    public void Sound_keeps_pace_with_the_game()
    {
        using var core = xbox.Start("Xbox.iso");
        var buffer = new short[400_000];
        core.ReadAudio(buffer);
        int frames = 0;
        for (int i = 0; i < 180; i++) { core.Run(1); frames += core.ReadAudio(buffer); }
        Assert.InRange(frames, core.SampleRate * 2.7, core.SampleRate * 3.3);
    }

    [Fact]
    public void Save_states_go_back_to_the_same_moment()
    {
        using var core = xbox.Start("Xbox.iso");
        byte[] state = core.SaveState();
        uint then = Word(core, 0x150000);
        core.Run(60);
        Assert.InRange(Word(core, 0x150000), then + 30, then + 90);
        core.LoadState(state);
        // The console runs on while it is asked, so it may be a few pictures away.
        Assert.InRange(Word(core, 0x150000), then - 3, then + 3);
        Assert.Throws<EmulationException>(() => core.LoadState(new byte[500]));
        uint after = Word(core, 0x150000);
        core.Run(30);
        Assert.True(Word(core, 0x150000) > after, "the game should go on after a damaged state");
    }

    [Fact]
    public void The_disk_keeps_what_games_write()
    {
        uint starts;
        using (var core = xbox.Start("Xbox.iso")) starts = Word(core, 0x150008);
        Assert.True(starts > 0);
        using (var again = xbox.Start("Xbox.iso")) Assert.Equal(starts + 1, Word(again, 0x150008));
        Assert.True(File.Exists(Path.Combine(xbox.Folder.Path, "xbox", "test.qcow2")));
        Assert.True(File.Exists(Path.Combine(xbox.Folder.Path, "xbox", "test.eeprom.bin")));
    }

    [Fact]
    public void A_second_controller_plugs_in_when_it_is_used()
    {
        using var core = xbox.Start("Xbox.iso");
        uint Pads() => (uint)Enumerable.Range(0, 4).Count(socket => Word(core, 0x150010 + 32 * (uint)socket) != 0);
        Assert.Equal(1u, Pads());
        core.Run(120, new FrameInput([default, new PlayerInput { Buttons = 1u << (int)EmuButton.Start }]));
        Assert.Equal(2u, Pads());
    }

    [Fact]
    public void Explains_what_is_missing()
    {
        string disc = xbox.Folder.File("any.iso", TestRom.Program("Xbox.iso"));
        var core = (NativeCore)CoreFactory.Create(SystemId.Xbox);
        core.SetOption("xbox_boot", "");
        var problem = Assert.Throws<EmulationException>(() => core.Load(disc, new CorePaths(CoreFactory.ResourceFolder, xbox.Folder.Path, xbox.Bios), []));
        Assert.Contains("boot ROM (512 bytes)", problem.Message);
        Assert.DoesNotContain("BIOS (", problem.Message);
        problem = Assert.Throws<EmulationException>(() => core.Load(disc, new CorePaths(CoreFactory.ResourceFolder, xbox.Folder.Path, xbox.Folder.Path), []));
        Assert.Contains("BIOS (256 KB", problem.Message);
        Assert.Contains("could not be opened", Assert.Throws<EmulationException>(() => xbox.Open(disc + "x")).Message);
        Assert.Contains("not a valid game", Assert.Throws<EmulationException>(() => xbox.Open(xbox.Folder.File("bad.iso", [1, 2, 3]))).Message);
        // None of that stops the next game.
        using var fine = xbox.Start("Xbox.iso");
        Assert.Equal(0x20555043u, Word(fine, 0x150004));
    }
}
