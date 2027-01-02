using RichEmu.Core;

namespace RichEmu.Tests.Engines;

/// <summary>
/// A tiny NES shooting range of our own: one white 32 by 32 block on black. Once per frame it stores what it saw:
/// $20 is 1 if the gun saw light, $21 is $10 if the trigger was pulled, $22 is 1 if player 2's pad held A.
/// </summary>
public static class LightGunRom
{
    /// <param name="showHits">Turns the block red while the trigger is pulled on the block, for checks that look at the screen.</param>
    public static byte[] Build(int column, int row, bool showHits = false)
    {
        var code = new List<byte>();
        void Emit(params byte[] bytes) => code.AddRange(bytes);
        void Store(byte value, ushort address) => Emit(0xA9, value, 0x8D, (byte)address, (byte)(address >> 8));
        void WaitForVblank() => Emit(0x2C, 0x02, 0x20, 0x10, 0xFB);
        void PictureAddress(int address) { Store((byte)(address >> 8), 0x2006); Store((byte)address, 0x2006); }

        Emit(0x78, 0xD8, 0xA2, 0xFF, 0x9A);                                 // SEI CLD LDX #$FF TXS
        Store(0, 0x2000); Store(0, 0x2001);
        WaitForVblank(); WaitForVblank();
        PictureAddress(0x3F00); Store(0x0F, 0x2007); Store(0x30, 0x2007);   // black, white
        PictureAddress(0x2000);
        Emit(0xA9, 0, 0xA0, 4, 0xA2, 0);                                    // clear the 1024 bytes of the background
        Emit(0x8D, 0x07, 0x20, 0xCA, 0xD0, 0xFA, 0x88, 0xD0, 0xF7);
        for (int line = 0; line < 4; line++)
        {
            PictureAddress(0x2000 + (row + line) * 32 + column);
            for (int i = 0; i < 4; i++) Store(1, 0x2007);
        }
        PictureAddress(0); Store(0, 0x2005); Store(0, 0x2005);
        WaitForVblank();
        Store(0x0A, 0x2001);                                                // show the background

        int frame = code.Count;
        Emit(0xA5, 0x30, 0x85, 0x20, 0xA5, 0x31, 0x85, 0x21);               // publish last frame's light and trigger
        if (showHits)
        {
            PictureAddress(0x3F01);
            Emit(0xA9, 0x30, 0xA6, 0x20, 0xF0, 0x06, 0xA6, 0x21, 0xF0, 0x02, 0xA9, 0x16, 0x8D, 0x07, 0x20);
            PictureAddress(0);
        }
        Emit(0xA9, 0, 0x85, 0x30, 0x85, 0x31);
        Store(1, 0x4016); Store(0, 0x4016);
        Emit(0xAD, 0x17, 0x40, 0x29, 0x01, 0x85, 0x22);                     // player 2's A button
        int poll = code.Count;
        Emit(0xAD, 0x17, 0x40, 0xAA, 0x29, 0x08, 0xD0, 0x04);               // light bit is 0 when light is seen
        Emit(0xA9, 0x01, 0x85, 0x30);
        Emit(0x8A, 0x29, 0x10, 0x05, 0x31, 0x85, 0x31);
        Emit(0x2C, 0x02, 0x20);
        Emit(0x10, (byte)(poll - (code.Count + 2)));                        // until the next vertical blank
        int target = 0xC000 + frame;
        Emit(0x4C, (byte)target, (byte)(target >> 8));

        var bank = new byte[0x4000];
        code.CopyTo(bank);
        for (int vector = 0x3FFA; vector < 0x4000; vector += 2) (bank[vector], bank[vector + 1]) = (0x00, 0xC0);
        var tiles = new byte[0x2000];
        Array.Fill(tiles, (byte)0xFF, 16, 8);                               // tile 1 is solid
        return [0x4E, 0x45, 0x53, 0x1A, 1, 1, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, .. bank, .. tiles];
    }
}

[Collection("engine")]
public sealed class LightGunTests : IDisposable
{
    private sealed class Aim(PointerState pointer, bool secondPadA = false) : IInputState
    {
        public bool Button(int player, EmuButton button) => secondPadA && player == 1 && button == EmuButton.A;
        public (short X, short Y) Stick(int player) => (0, 0);
        public PointerState Pointer(int player) => player == 0 ? pointer : PointerState.None;
    }

    private readonly TempFolder _folder = new();
    public void Dispose() => _folder.Dispose();
    private IEmulatorCore Open(int column = 20, int row = 12) =>
        Engine.Open(SystemId.Nes, _folder.File("range.nes", LightGunRom.Build(column, row)), _folder);

    /// <summary>Where the white block really is in the picture, so this holds however the picture is cropped.</summary>
    private static (double X, double Y) Block(IEmulatorCore core)
    {
        var video = core.Video;
        double x = 0, y = 0; int count = 0;
        for (int i = 0; i < video.Pixels.Length; i++)
            if ((video.Pixels[i] & 0xFF) > 0x80) { x += i % video.Width + 0.5; y += i / video.Width + 0.5; count++; }
        Assert.True(count > 300, $"only {count} white dots");
        return (x / count / video.Width, y / count / video.Height);
    }

    private static byte Read(IEmulatorCore core, uint address)
    {
        var value = new byte[1];
        Assert.Equal(1, core.ReadMemory(address, value));
        return value[0];
    }
    private static (bool Light, bool Trigger) Gun(IEmulatorCore core) => (Read(core, 0x20) == 1, Read(core, 0x21) == 0x10);

    [Theory, InlineData(20, 12), InlineData(1, 1), InlineData(27, 24)]
    public void Sees_light_only_where_the_finger_points(int column, int row)
    {
        using var core = Open(column, row);
        core.Run(20);
        var (x, y) = Block(core);
        core.Run(4, new Aim(new(x, y, true)));
        Assert.Equal((true, true), Gun(core));

        double away = 32.0 / 256; // just past the edge of the block, plus the gun's own width
        foreach (var (ax, ay) in new[] { (x - away, y), (x + away, y), (x, y - away), (x, y + away) })
        {
            core.Run(4, new Aim(new(ax, ay, true)));
            Assert.Equal((false, true), Gun(core));
        }
    }

    [Fact]
    public void Lifting_the_finger_releases_the_trigger_but_keeps_the_aim()
    {
        using var core = Open();
        core.Run(20);
        var (x, y) = Block(core);
        core.Run(4, new Aim(new(x, y, true)));
        core.Run(4, new Aim(new(x, y, false)));
        Assert.Equal((true, false), Gun(core));
    }

    [Fact]
    public void Touching_beside_the_picture_shoots_off_the_screen()
    {
        using var core = Open();
        core.Run(20);
        core.Run(4, new Aim(new(-0.2, 0.5, true)));
        Assert.Equal((false, true), Gun(core));
    }

    [Fact]
    public void The_second_controller_works_until_the_screen_is_touched_and_again_when_it_is_used()
    {
        using var core = Open();
        core.Run(20);
        core.Run(4, new Aim(PointerState.None, secondPadA: true));
        Assert.Equal(1, Read(core, 0x22));
        core.Run(4, new Aim(new(0.5, 0.5, true)));
        Assert.Equal((0, true), (Read(core, 0x22), Gun(core).Trigger));
        core.Run(4, new Aim(new(0.5, 0.5, false), secondPadA: true));
        Assert.Equal(1, Read(core, 0x22));
    }

    [Fact]
    public void The_gun_draws_nothing_on_the_picture()
    {
        using var core = Open();
        core.Run(20);
        uint[] before = core.Video.Pixels.ToArray();
        core.Run(4, new Aim(new(0.3, 0.3, true)));
        Assert.Equal(before, core.Video.Pixels.ToArray());
    }

    [Fact]
    public void Save_states_work_whether_or_not_the_gun_is_in_use()
    {
        using var core = Open();
        core.Run(20);
        byte[] withPad = core.SaveState();
        var (x, y) = Block(core);
        var shot = new Aim(new(x, y, true));
        core.Run(4, shot);
        byte[] withGun = core.SaveState();
        Assert.Equal(withPad.Length, withGun.Length);
        foreach (byte[] state in new[] { withPad, withGun })
        {
            core.LoadState(state);
            core.Run(4, shot);
            Assert.Equal((true, true), Gun(core));
        }
        core.Run(4, new Aim(PointerState.None, secondPadA: true));
        core.LoadState(withGun);
        core.Run(4, shot);
        Assert.Equal((true, true), Gun(core));
    }
}
