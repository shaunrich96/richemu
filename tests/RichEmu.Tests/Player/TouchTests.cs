using RichEmu.Core;
using RichEmu.Core.Input;
using RichEmu.Player;
using RichEmu.Tests.Engines;

namespace RichEmu.Tests.Player;

public class TouchTests
{
    private readonly TouchPointer _touch = new() { Picture = new Area(240, 0, 1440, 1080) };
    private PointerState Now => _touch.Pointer(0);
    private void Frames(int count) { for (int i = 0; i < count; i++) _touch.FrameDone(); }

    [Fact]
    public void A_touch_lands_on_the_same_spot_of_the_picture()
    {
        Assert.Equal(PointerState.None, Now);
        _touch.Down(1, 240 + 360, 810);
        Assert.Equal(new PointerState(0.25, 0.75, true), Now);
        Assert.Equal(PointerState.None, _touch.Pointer(1));
        _touch.Move(1, 240 + 720, 540);
        Assert.Equal(new PointerState(0.5, 0.5, true), Now);
    }

    [Fact]
    public void A_touch_on_the_bars_is_off_the_picture()
    {
        _touch.Down(1, 100, 500);
        Assert.True(Now.X < 0 && Now.Pressed);
    }

    [Fact]
    public void A_quick_tap_lasts_long_enough_for_the_game_to_see_it()
    {
        _touch.Down(1, 960, 540);
        _touch.Up(1);
        Frames(2);
        Assert.Equal(new PointerState(0.5, 0.5, true), Now);
        Frames(1);
        Assert.Equal(new PointerState(0.5, 0.5, false), Now); // the aim stays: games check it a moment after the shot
    }

    [Fact]
    public void Holding_keeps_it_pressed_and_lifting_lets_go_at_once()
    {
        _touch.Down(1, 960, 540);
        Frames(100);
        Assert.True(Now.Pressed);
        _touch.Up(1);
        Assert.False(Now.Pressed);
    }

    [Fact]
    public void Only_the_first_finger_counts()
    {
        _touch.Down(1, 960, 540);
        Frames(10);
        _touch.Down(2, 240, 0);
        _touch.Move(2, 300, 0);
        _touch.Up(2);
        Assert.Equal(new PointerState(0.5, 0.5, true), Now);
    }

    [Fact]
    public void Pausing_lets_go_and_the_same_finger_does_nothing_afterwards()
    {
        _touch.Down(1, 960, 540);
        _touch.Release();
        Assert.False(Now.Pressed);
        _touch.Move(1, 240, 0);
        Assert.Equal(new PointerState(0.5, 0.5, false), Now);
        _touch.Down(2, 600, 810);
        Assert.True(Now.Pressed);
    }

    [Fact]
    public void Touch_reaches_the_game_alongside_the_controller()
    {
        var input = new CombinedInput(new Held(EmuButton.A), _touch);
        _touch.Down(1, 960, 540);
        Assert.True(input.Button(0, EmuButton.A));
        Assert.Equal(new PointerState(0.5, 0.5, true), input.Pointer(0));
        Assert.Equal(PointerState.None, input.Pointer(1));
    }
}
