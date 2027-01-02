using System.Buffers.Binary;
using RichEmu.Coop;
using RichEmu.Core;
using RichEmu.Native;

namespace RichEmu.Tests.Engines;

/// <summary>Our own test program, which RPCS3 runs without the console's firmware. Real games need the firmware, which the tests can't have.</summary>
[Collection("engine")]
public sealed class Ps3Tests : IDisposable
{
    private const uint Blue = 0xFF0000FF, Red = 0xFFFF0000, Green = 0xFF00FF00;
    private readonly TempFolder _folder = new();

    public Ps3Tests() => Assert.NotEmpty(Engine.Folder);

    public void Dispose() => _folder.Dispose();

    private NativeCore Load(string name, byte[] content, int scale = 1)
    {
        var core = (NativeCore)CoreFactory.Create(SystemId.Ps3);
        core.SetOption("ps3_scale", scale.ToString());
        try { core.Load(_folder.File(name, content), new CorePaths(CoreFactory.ResourceFolder, _folder.Path, _folder.Path), []); }
        catch { core.Dispose(); throw; }
        return core;
    }

    private NativeCore Start(int scale = 1)
    {
        var core = Load("Ps3.elf", TestRom.Program("Ps3.elf"), scale);
        WaitForPictures(core);
        return core;
    }

    /// <summary>The first start translates the program, which takes some seconds.</summary>
    private static void WaitForPictures(NativeCore core)
    {
        for (int i = 0; i < 120 && !(Word(core, 0) is > 5 and < 1_000_000 && core.Video.Pixels[20 * core.Video.Width + 20] == Green); i++) core.Run(30);
        Assert.Equal(5u, Word(core, 3));
        Assert.Equal(Blue, core.CenterPixel());
    }

    private static uint Word(IEmulatorCore core, int index)
    {
        var data = new byte[4];
        return core.ReadMemory(0x10010 + (uint)index * 4, data) == 4 ? BinaryPrimitives.ReadUInt32BigEndian(data) : 0;
    }

    [Fact]
    public void Draws_and_listens_to_the_controller()
    {
        using var core = Start();
        Assert.Equal((1280, 720), (core.Video.Width, core.Video.Height));
        Assert.Equal(16.0 / 9, core.Video.Aspect, 2);
        core.Run(20, new Held(EmuButton.Circle));
        Assert.Equal(Red, core.CenterPixel());
        core.Run(20);
        Assert.Equal(Blue, core.CenterPixel());
        core.Reset();
        core.Run(2);
        WaitForPictures(core);
    }

    [Fact]
    public void Sticks_rumble_and_sound_work()
    {
        using var core = Start();
        for (int i = 0; i < 20; i++) core.Run(1, new FrameInput([new PlayerInput { StickX = short.MaxValue, StickY = -32768, Buttons = 1u << (int)EmuButton.Cross }]));
        Assert.Equal(0x0040u, Word(core, 1));
        uint left = Word(core, 2) >> 16;
        Assert.True(left >> 8 > 0xF0 && (left & 0xFF) < 0x10, $"The left stick is at {left:X4}");
        Assert.True(core.Rumble(0).Strong > 20000 && core.Rumble(0).Weak > 20000);
        var buffer = new short[400_000];
        core.ReadAudio(buffer);
        int frames = 0;
        for (int i = 0; i < 60; i++) { core.Run(1); frames += core.ReadAudio(buffer); }
        Assert.InRange(frames, core.SampleRate * 0.9, core.SampleRate * 1.1);
        Assert.True(buffer.Max() > 10000);
    }

    [Fact]
    public void Waits_while_the_menu_is_open_and_plays_one_game_after_another()
    {
        using (var core = Start())
        {
            Thread.Sleep(700);
            uint then = Word(core, 0);
            Thread.Sleep(1000);
            Assert.Equal(then, Word(core, 0));
            core.Run(60);
            Assert.True(Word(core, 0) > then + 10);
        }
        using var next = Start(2);
        Assert.Equal(Blue, next.CenterPixel());
    }

    [Theory, InlineData("Broken.elf", "no PlayStation 3 game"), InlineData("Game.iso", "firmware")]
    public void Says_what_is_wrong(string name, string reason) =>
        Assert.Contains(reason, Assert.Throws<EmulationException>(() => Load(name, new byte[4096])).Message);
}
