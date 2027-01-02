using System.IO.Compression;
using RichEmu.Coop;
using RichEmu.Core;
using RichEmu.Native;

namespace RichEmu.Tests.Engines;

[Collection("engine")]
public sealed class VitaTests : IDisposable
{
    private const uint Facts = 0x81100000;
    private readonly TempFolder _folder = new();
    private string Bios => Directory.CreateDirectory(Path.Combine(_folder.Path, "bios")).FullName;

    public VitaTests() => Assert.NotEmpty(Engine.Folder);
    public void Dispose() => _folder.Dispose();

    private NativeCore Open(string game, string id = "test", int scale = 2)
    {
        var core = (NativeCore)CoreFactory.Create(SystemId.Vita);
        core.SetOption("vita_scale", scale.ToString());
        core.SetOption("game", id);
        try { core.Load(game, new CorePaths(CoreFactory.ResourceFolder, _folder.Path, Bios), []); }
        catch { core.Dispose(); throw; }
        return core;
    }

    private NativeCore Start(int scale = 2)
    {
        string game = Path.Combine(_folder.Path, "Vita.vpk");
        if (!File.Exists(game)) _folder.File("Vita.vpk", TestRom.Program("Vita.vpk"));
        var core = Open(game, scale: scale);
        Play(core, 40);
        return core;
    }

    /// <summary>The console keeps time by itself, so the frames must not come all at once.</summary>
    private static void Play(NativeCore core, int frames, PlayerInput input = default)
    {
        for (int i = 0; i < frames; i++) { core.Run(1, new FrameInput([input])); Thread.Sleep(15); }
    }

    private static PlayerInput Hold(EmuButton button) => new() { Buttons = 1u << (int)button };
    private static PlayerInput Touch(double x, double y) => new() { Pointer = PointerInput.From(new PointerState(x, y, true)) };

    private static uint Word(IEmulatorCore core, int index)
    {
        var data = new byte[4];
        Assert.Equal(4, core.ReadMemory(Facts + (uint)index * 4, data));
        return BitConverter.ToUInt32(data);
    }

    [Theory, InlineData(1), InlineData(2)]
    public void Installs_and_plays_a_game(int scale)
    {
        using var core = Start(scale);
        Assert.Equal((960 * scale, 544 * scale), (core.Video.Width, core.Video.Height));
        Assert.Equal(960.0 / 544, core.Video.Aspect, 3);
        Assert.Equal(0xFF0000FF, core.CenterPixel());
        Play(core, 20, Hold(EmuButton.Cross));
        Assert.Equal(0xFFFF0000, core.CenterPixel());
        Play(core, 20, new PlayerInput { StickX = short.MaxValue, StickY = -32768, RightX = short.MinValue });
        Assert.Equal(0xFF0000FF, core.CenterPixel());
        Assert.Equal(0x7F0000FFu, Word(core, 3));
        Assert.True(Word(core, 0) > 40);
    }

    [Fact]
    public void Touches_reach_the_screen_and_the_back()
    {
        using var core = Start();
        uint At(double x, double y) => core.Video.Pixels[(int)(y * core.Video.Height) * core.Video.Width + (int)(x * core.Video.Width)];
        Play(core, 20, Touch(0.25, 0.75));
        Assert.Equal(0xFF00FF00, At(0.25, 0.75));
        Assert.Equal(0xFF0000FF, At(0.5, 0.5));
        Assert.Equal(0u, Word(core, 4));
        Play(core, 20, Touch(0.25, 0.75) with { Buttons = Hold(EmuButton.L2).Buttons });
        Assert.Equal(0xFF0000FF, At(0.25, 0.75));
        Assert.NotEqual(0u, Word(core, 4));
        Play(core, 20);
        Assert.Equal(0u, Word(core, 4));
    }

    [Fact]
    public void Sound_arrives_at_the_right_pace()
    {
        using var core = Start();
        var buffer = new short[400_000];
        core.ReadAudio(buffer);
        Play(core, 60, Hold(EmuButton.Circle));
        int frames = core.ReadAudio(buffer);
        Assert.InRange(frames, core.SampleRate * 0.4, core.SampleRate * 1.1);
        Assert.Equal(8000, buffer.AsSpan(0, frames * 2).ToArray().Max());
    }

    [Fact]
    public void The_memory_card_keeps_what_games_write()
    {
        using (var core = Start())
        {
            Assert.Equal(1u, Word(core, 1));
            core.Reset();
            Play(core, 40);
            Assert.Equal(2u, Word(core, 1));
        }
        using var again = Start();
        Assert.Equal(3u, Word(again, 1));
    }

    [Fact]
    public void A_game_can_close_itself()
    {
        using var core = Start();
        Assert.Equal(GameStatus.Running, core.Status);
        Play(core, 30, Hold(EmuButton.Start));
        Assert.Equal(GameStatus.Ended, core.Status);
    }

    [Fact]
    public void Explains_what_it_can_not_do()
    {
        Assert.Contains("could not be opened", Assert.Throws<EmulationException>(() => Open(Path.Combine(_folder.Path, "none.vpk"))).Message);
        Assert.Contains(".vpk or .zip", Assert.Throws<EmulationException>(() => Open(_folder.File("bad.vpk", [1, 2, 3, 4]))).Message);
        string sold = _folder.File("sold.vpk", TestRom.Program("Vita.vpk"));
        using (var zip = ZipFile.Open(sold, ZipArchiveMode.Update))
        {
            var entry = zip.GetEntry("sce_sys/param.sfo")!;
            var facts = new MemoryStream();
            using (var from = entry.Open()) from.CopyTo(facts);
            entry.Delete();
            byte[] changed = facts.ToArray();
            "PCSE99999"u8.CopyTo(changed.AsSpan(changed.AsSpan().IndexOf("RICH00001"u8)));
            using var to = zip.CreateEntry("sce_sys/param.sfo").Open();
            to.Write(changed);
        }
        Assert.Contains("PSVUPDAT.PUP", Assert.Throws<EmulationException>(() => Open(sold, "sold")).Message);
        // None of that stops the next game.
        using var core = Start();
        Assert.Equal(0xFF0000FF, core.CenterPixel());
        Assert.Throws<EmulationException>(() => core.SaveState());
    }
}
