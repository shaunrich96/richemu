using RichEmu.Core;
using RichEmu.Native;

namespace RichEmu.Tests.Engines;

/// <summary>"run_ahead" shows what the game will draw one or two frames early. Nothing but the picture may notice.</summary>
[Collection("engine")]
public sealed class RunAheadTests : IDisposable
{
    private readonly TempFolder _folder = new();
    public void Dispose()
    {
        // Engines keep their options for as long as the process lives, and other tests expect the usual ones.
        foreach (var core in _used)
        {
            core.SetOption("run_ahead", "0");
            core.SetOption("snes_accurate", "true");
        }
        _folder.Dispose();
    }
    private readonly List<NativeCore> _used = [];

    /// <summary>Both players press and release things all the time.</summary>
    private sealed class Presses : IInputState
    {
        public int Frame;
        private uint Now(int player) => (uint)((ulong)(Frame / 5 + 1) * 2654435761 * (ulong)(player + 3) >> 8);
        public bool Button(int player, EmuButton button) => player < 2 && (Now(player) >> (int)button & 1) != 0;
        public (short X, short Y) Stick(int player) => (0, 0);
    }

    private NativeCore Open(SystemId system, byte[] rom, int early, bool accurate = false)
    {
        _ = Engine.Folder;
        var core = (NativeCore)CoreFactory.Create(system);
        _used.Add(core);
        core.SetOption("snes_accurate", accurate ? "true" : "false");
        core.SetOption("run_ahead", early.ToString());
        try { core.Load(_folder.File("test" + TestRom.For(system).Extension, rom), new CorePaths(CoreFactory.ResourceFolder, _folder.Path), []); }
        catch { core.Dispose(); throw; }
        return core;
    }

    private static ulong Hash(ReadOnlySpan<uint> pixels)
    {
        ulong hash = 14695981039346656037;
        foreach (uint pixel in pixels) hash = (hash ^ pixel) * 1099511628211;
        return hash;
    }

    private sealed record Played(List<short> Sound, List<byte> Memory, byte[] Save, byte[] State, List<ulong> Pictures);

    private Played Play(SystemId system, byte[] rom, int early, IInputState input, int frames, bool accurate = false, byte[]? from = null)
    {
        using var core = Open(system, rom, early, accurate);
        if (from is not null) core.LoadState(from);
        List<short> sound = [];
        List<byte> memory = [];
        List<ulong> pictures = [];
        var buffer = new short[16384];
        var some = new byte[64];
        uint address = TestRom.For(system).CounterAddress;
        for (int frame = 0; frame < frames; frame++)
        {
            if (input is Presses presses) presses.Frame = frame;
            core.RunFrame(input);
            sound.AddRange(buffer.AsSpan(0, core.ReadAudio(buffer) * 2));
            core.ReadMemory(address, some);
            memory.AddRange(some);
            pictures.Add(Hash(core.Video.Pixels));
        }
        return new(sound, memory, core.GetSave(), core.SaveState(), pictures);
    }

    /// <summary>A SNES has something different in its memory every time it is switched on, so games to compare begin with the same state.</summary>
    private byte[] Beginning(SystemId system, byte[] rom, bool accurate)
    {
        using var core = Open(system, rom, 0, accurate);
        core.Run(20);
        return core.SaveState();
    }

    public static TheoryData<SystemId, bool, int> Consoles()
    {
        var all = new TheoryData<SystemId, bool, int>();
        foreach (var system in Enum.GetValues<SystemId>().Where(s => s.CanRespondFaster()))
            for (int early = 1; early <= 2; early++)
            {
                all.Add(system, false, early);
                if (system == SystemId.Snes) all.Add(system, true, early);
            }
        return all;
    }

    [Theory, MemberData(nameof(Consoles))]
    public void The_game_and_its_sound_stay_exactly_the_same(SystemId system, bool accurate, int early)
    {
        byte[] rom = TestRom.For(system).Data;
        byte[] from = Beginning(system, rom, accurate);
        var normal = Play(system, rom, 0, new Presses(), 200, accurate, from);
        var sooner = Play(system, rom, early, new Presses(), 200, accurate, from);
        Assert.Equal(normal.Memory, sooner.Memory);
        Assert.Equal(normal.Sound, sooner.Sound);
        Assert.Equal(normal.Save, sooner.Save);
        Assert.Equal(normal.State, sooner.State); // everything there is to know about the console
        Assert.NotEqual(normal.Pictures, sooner.Pictures);
    }

    [Theory, MemberData(nameof(Consoles))]
    public void The_picture_is_the_one_the_game_draws_later(SystemId system, bool accurate, int early)
    {
        byte[] rom = TestRom.For(system).Data;
        byte[] from = Beginning(system, rom, accurate);
        var normal = Play(system, rom, 0, new Held(), 60, accurate, from);
        var sooner = Play(system, rom, early, new Held(), 60, accurate, from);
        Assert.Equal(normal.Pictures[(5 + early)..], sooner.Pictures[5..^early]);
        Assert.True(normal.Pictures.Distinct().Count() > 1);
    }

    [Theory, InlineData(1), InlineData(2)]
    public void A_button_shows_sooner_in_a_game_that_takes_a_few_frames_to_show_it(int early)
    {
        int[] Waits(int ahead)
        {
            using var core = Open(SystemId.Nes, NesTestRom.Build(late: 2), ahead);
            bool Red() { uint color = core.CenterPixel(); return (color >> 16 & 0xFF) > 2 * (color & 0xFF); }
            int Until(bool red, IInputState input) { for (int frames = 1; frames < 10; frames++) { core.RunFrame(input); if (Red() == red) return frames; } return 99; }
            core.Run(33);
            Assert.False(Red());
            int press = Until(true, new Held(EmuButton.A));
            core.Run(7, new Held(EmuButton.A));
            return [press, Until(false, new Held())];
        }
        int[] normal = Waits(0), sooner = Waits(early);
        Assert.All(normal, frames => Assert.InRange(frames, 3, 5));
        Assert.Equal(normal.Select(frames => frames - early), sooner);
    }

    [Theory, InlineData(0), InlineData(1), InlineData(2)]
    public void All_six_Genesis_buttons_still_work(int early)
    {
        byte[] rom = TestRom.GenesisSixButtons();
        using (var core = Open(SystemId.Genesis, rom, early))
        {
            // The fourth reading with the select line on holds Z, Y, X and Mode, with 0 for pressed.
            byte Extra() { var value = new byte[1]; core.ReadMemory(0x27, value); return (byte)(~value[0] & 0xF); }
            core.Run(30);
            Assert.Equal(0, Extra());
            core.Run(5, new Held(EmuButton.Z));
            Assert.Equal(1, Extra());
            core.Run(5, new Held(EmuButton.X));
            Assert.Equal(4, Extra());
        }
        if (early > 0) Assert.Equal(Play(SystemId.Genesis, rom, 0, new Presses(), 100).Memory, Play(SystemId.Genesis, rom, early, new Presses(), 100).Memory);
    }

    [Fact]
    public void The_light_gun_still_hits()
    {
        using var core = Open(SystemId.Nes, LightGunRom.Build(20, 12), 2);
        core.Run(20);
        var video = core.Video;
        int at = video.Pixels.IndexOfAnyInRange(0xFFC0C0C0u, 0xFFFFFFFFu);
        Assert.True(at >= 0);
        double x = (at % video.Width + 8.0) / video.Width, y = (at / video.Width + 8.0) / video.Height;
        var seen = new byte[2];
        core.Run(4, new Held { Touch = new(x, y, true) });
        core.ReadMemory(0x20, seen);
        Assert.Equal([1, 0x10], seen);
        core.Run(4, new Held { Touch = new(0.02, 0.02, true) });
        core.ReadMemory(0x20, seen);
        Assert.Equal([0, 0x10], seen);
        core.Run(10);
    }

    [Theory, MemberData(nameof(Consoles))]
    public void States_load_and_it_can_be_switched_during_a_game(SystemId system, bool accurate, int early)
    {
        var rom = TestRom.For(system);
        using var core = Open(system, rom.Data, early, accurate);
        core.Run(45);
        byte[] state = core.SaveState();
        core.Run(30);
        ulong first = Hash(core.Video.Pixels);
        core.SetOption("run_ahead", "0");
        core.Run(8);
        core.Reset();
        core.Run(5);
        core.SetOption("run_ahead", early.ToString());
        core.LoadState(state);
        core.Run(30);
        Assert.Equal(first, Hash(core.Video.Pixels));
    }
}
