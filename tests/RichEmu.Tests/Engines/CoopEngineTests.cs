using RichEmu.Coop;
using RichEmu.Core;

namespace RichEmu.Tests.Engines;

/// <summary>Playing together only works if an engine, given the same state and the same presses, always does exactly the same.</summary>
[Collection("engine")]
public class CoopEngineTests
{
    private sealed class Presses(int seed) : IInputState
    {
        public int Frame;
        private uint Now(int player) => (uint)((ulong)(Frame / 7 + 1) * 2654435761 * (ulong)(player + seed) >> 8);
        public bool Button(int player, EmuButton button) => player < 2 && (Now(player) >> (int)button & 1) != 0;
        public (short X, short Y) Stick(int player) => player < 2 ? ((short)(Now(player) % 160 - 80), (short)(Now(player) / 7 % 160 - 80)) : ((short)0, (short)0);
    }

    private static List<ulong> Play(IEmulatorCore core, byte[] state)
    {
        core.LoadState(state);
        var presses = new Presses(3);
        var results = new List<ulong>();
        for (; presses.Frame < 240; presses.Frame++)
        {
            core.RunFrame(presses);
            if (presses.Frame % 8 != 0) continue;
            ulong picture = 0;
            foreach (uint pixel in core.Video.Pixels) picture = (picture ^ pixel) * 1099511628211;
            results.Add(CoopSession.Fingerprint(core, presses.Frame / 8));
            results.Add(picture);
        }
        return results;
    }

    [Theory, InlineData(SystemId.Nes), InlineData(SystemId.Snes), InlineData(SystemId.Genesis), InlineData(SystemId.N64)]
    public void The_same_state_and_presses_give_the_same_game(SystemId system)
    {
        using var folder = new TempFolder();
        var rom = TestRom.For(system);
        string path = folder.File("test" + rom.Extension, rom.Data);
        byte[] state;
        List<ulong> host, guest;
        using (var core = Engine.Open(system, path, folder, null))
        {
            core.Run(90, new Held(rom.RedButton));
            state = core.SaveState();
            host = Play(core, state);
        }
        using (var core = Engine.Open(system, path, folder, null))
        {
            core.Run(7); // the guest's console was in a different place
            guest = Play(core, state);
        }
        Assert.Equal(host, guest);
        Assert.True(host.Distinct().Count() > 4, "the test game should react to the presses");
    }

    [Fact]
    public void A_round_starts_with_the_light_gun_put_down()
    {
        using var folder = new TempFolder();
        using var core = Engine.Open(SystemId.Nes, folder.File("gun.nes", LightGunRom.Build(20, 12)), folder, null);
        var shot = new PlayerInput { Pointer = PointerInput.From(new PointerState(0.1, 0.1, true)) };
        var secondPad = new FrameInput([default, new PlayerInput { Buttons = 1u << (int)EmuButton.A }]);
        byte Ram(uint address) { var b = new byte[1]; core.ReadMemory(address, b); return b[0]; }
        core.Run(10);
        core.Run(6, new FrameInput([shot]));
        Assert.Equal(0x10, Ram(0x21)); // the gun is in hand
        byte[] state = core.SaveState();
        core.RunFrame(secondPad);      // what CoopSession does before it loads
        core.LoadState(state);
        core.Run(6);
        ulong host = CoopSession.Fingerprint(core, 0);
        core.LoadState(state);         // as on a device that never held the gun
        core.Run(6);
        Assert.Equal(host, CoopSession.Fingerprint(core, 0));
        core.Run(6, new FrameInput([shot]));
        Assert.Equal(0x10, Ram(0x21)); // and the next shot picks it up
    }
}
