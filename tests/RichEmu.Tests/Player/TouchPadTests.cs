using RichEmu.Core;
using RichEmu.Player;

namespace RichEmu.Tests.Player;

public class TouchPadTests
{
    private static TouchPad Pad(SystemId system, int width = 1080, int height = 2400, float density = 2.625f)
    {
        var pad = new TouchPad(system);
        pad.Layout(width, height, new Area(0, 0, width, height), density);
        return pad;
    }

    private static (float X, float Y) At(TouchPad pad, EmuButton button) { var c = pad.Controls.First(c => c.Kind == TouchKind.Button && c.Button == button); return (c.X, c.Y); }

    public static TheoryData<SystemId, int, int> Screens()
    {
        var data = new TheoryData<SystemId, int, int>();
        foreach (var system in Enum.GetValues<SystemId>())
            foreach (var (w, h) in new[] { (1080, 2400), (2400, 1080), (1080, 1920), (1920, 1080), (1600, 2560), (2560, 1600) }) data.Add(system, w, h);
        return data;
    }

    [Theory, MemberData(nameof(Screens))]
    public void Controls_are_on_the_screen_and_apart(SystemId system, int width, int height)
    {
        var pad = Pad(system, width, height, Math.Min(width, height) / 411f);
        foreach (var c in pad.Controls)
            Assert.True(c.X - c.Width / 2 >= 0 && c.X + c.Width / 2 <= width && c.Y - c.Height / 2 >= 0 && c.Y + c.Height / 2 <= height, $"{c.Kind} {c.Label} is off the screen");
        for (int i = 0; i < pad.Controls.Count; i++)
            for (int j = i + 1; j < pad.Controls.Count; j++)
            {
                var (a, b) = (pad.Controls[i], pad.Controls[j]);
                float dx = Math.Abs(a.X - b.X), dy = Math.Abs(a.Y - b.Y);
                bool apart = a.IsRound && b.IsRound ? MathF.Sqrt(dx * dx + dy * dy) >= (a.Width + b.Width) / 2 : dx >= (a.Width + b.Width) / 2 || dy >= (a.Height + b.Height) / 2;
                Assert.True(apart, $"{a.Kind} {a.Label} and {b.Kind} {b.Label} overlap");
            }
    }

    [Theory, MemberData(nameof(Screens))]
    public void Every_button_of_the_console_can_be_pressed(SystemId system, int width, int height)
    {
        var pad = Pad(system, width, height);
        var needed = RichEmu.Core.Input.DefaultLayouts.For(system).Keys.Where(c => (int)c < Enum.GetValues<EmuButton>().Length).Select(c => (EmuButton)(int)c)
            .Except([EmuButton.Up, EmuButton.Down, EmuButton.Left, EmuButton.Right, EmuButton.L3, EmuButton.R3]); // pressing in a stick isn't offered
        Assert.Empty(needed.Except(pad.Controls.Where(c => c.Kind == TouchKind.Button).Select(c => c.Button)));
    }

    [Fact]
    public void The_picture_is_above_the_buttons_when_upright_and_fills_the_screen_otherwise()
    {
        var upright = Pad(SystemId.Gba);
        Assert.All(upright.Controls, c => Assert.True(c.Y - c.Height / 2 >= upright.Picture.Y + upright.Picture.Height));
        Assert.Equal(new Area(0, 0, 2400, 1080), Pad(SystemId.Gba, 2400, 1080).Picture);
    }

    [Fact]
    public void A_tap_shorter_than_a_frame_still_reaches_the_game()
    {
        var pad = Pad(SystemId.Nes);
        var (x, y) = At(pad, EmuButton.A);
        Assert.True(pad.Down(1, x, y, out bool menu));
        Assert.False(menu);
        pad.Up(1);
        Assert.True(pad.Button(0, EmuButton.A));
        Assert.False(pad.Button(1, EmuButton.A));
        pad.FrameDone(); pad.FrameDone();
        Assert.False(pad.Button(0, EmuButton.A));
    }

    [Fact]
    public void A_thumb_can_slide_to_the_next_button()
    {
        var pad = Pad(SystemId.Nes);
        var (a, b) = (At(pad, EmuButton.A), At(pad, EmuButton.B));
        pad.Down(1, b.X, b.Y, out _);
        pad.Move(1, a.X, a.Y);
        pad.FrameDone(); pad.FrameDone();
        Assert.True(pad.Button(0, EmuButton.A));
        Assert.False(pad.Button(0, EmuButton.B));
    }

    [Theory]
    [InlineData(1, 0, EmuButton.Right)]
    [InlineData(-1, -1, EmuButton.Left, EmuButton.Up)]
    [InlineData(0, 1, EmuButton.Down)]
    [InlineData(0.05f, 0)]
    public void The_cross_gives_eight_directions(float x, float y, params EmuButton[] expected)
    {
        var pad = Pad(SystemId.Nes);
        var cross = pad.Controls.Single(c => c.Kind == TouchKind.DPad);
        pad.Down(1, cross.X + x * cross.Width / 3, cross.Y + y * cross.Width / 3, out _);
        Assert.Equal(expected.Order(), new[] { EmuButton.Up, EmuButton.Down, EmuButton.Left, EmuButton.Right }.Where(b => pad.Button(0, b)).Order());
    }

    [Fact]
    public void A_stick_follows_the_finger_past_its_edge()
    {
        var pad = Pad(SystemId.N64);
        var stick = pad.Controls.Single(c => c.Kind == TouchKind.Stick);
        pad.Down(1, stick.X, stick.Y, out _);
        pad.Move(1, stick.X + stick.Width * 3, stick.Y);
        Assert.Equal((32767, 0), ((int)pad.Stick(0).X, (int)pad.Stick(0).Y));
        pad.Up(1);
        Assert.Equal((0, 0), ((int)pad.Stick(0).X, (int)pad.Stick(0).Y));
    }

    [Fact]
    public void Touches_beside_the_buttons_are_left_to_the_game()
    {
        var pad = Pad(SystemId.Ds);
        Assert.False(pad.Down(1, pad.Picture.Width / 2, pad.Picture.Y + pad.Picture.Height / 2, out _));
        var pause = pad.Controls.Single(c => c.Kind == TouchKind.Menu);
        Assert.True(pad.Down(2, pause.X, pause.Y, out bool menu));
        Assert.True(menu);
    }

    [Fact]
    public void The_right_stick_and_triggers_reach_the_console()
    {
        var pad = Pad(SystemId.GameCube);
        var c = pad.Controls.Single(c => c.Kind == TouchKind.RightStick);
        pad.Down(1, c.X, c.Y - c.Height / 2, out _);
        var (x, y) = At(pad, EmuButton.R);
        pad.Down(2, x, y, out _);
        Assert.Equal(-32767, pad.Axis(0, EmuAxis.RightY));
        Assert.Equal(32767, pad.Axis(0, EmuAxis.RightTrigger));
    }
}
