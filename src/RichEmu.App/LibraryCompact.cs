using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using RichEmu.Library;

namespace RichEmu.App;

/// <summary>The library on a narrow screen: the consoles and the chosen game slide over the shelf instead of standing beside it.</summary>
public sealed partial class LibraryView
{
    private const double RoomForAll = 900;

    private bool _compact;
    private readonly Border _shade = new() { Background = new SolidColorBrush(Colors.Black, 0.72), IsVisible = false };
    private readonly Button _openRail = new()
    {
        Width = 48, Height = 48, IsVisible = false, VerticalAlignment = VerticalAlignment.Center,
        Content = new StackPanel { Spacing = 5, VerticalAlignment = VerticalAlignment.Center, Children = { Line(), Line(), Line() } },
    };
    private static Border Line() => new() { Width = 20, Height = 2, Background = new SolidColorBrush(Look.Ink) };

    private void PrepareCompact()
    {
        _openRail.Classes.Add("plain");
        _openRail.Padding = new Thickness(0);
        _openRail.Click += (_, _) => OpenDrawer(_railHost);
        Avalonia.Automation.AutomationProperties.SetName(_openRail, "Menu");
        _shade.PointerPressed += (_, _) => CloseDrawers();
        Grid.SetColumnSpan(_shade, 3);
        foreach (var drawer in new[] { _railHost, _side }) drawer.Background = Brush(Look.Room);
        Arrange(Device.IsPhone);
        SizeChanged += (_, e) => { if (e.NewSize.Width < RoomForAll != _compact) { Arrange(!_compact); CloseDrawers(); ShowDetails(); } };
    }

    private void Arrange(bool compact)
    {
        _compact = compact;
        _layout.ColumnDefinitions = new ColumnDefinitions(compact ? "0,*,0" : "Auto,*,Auto");
        foreach (var (drawer, column, width, side) in new[] { (_railHost, 0, 224.0, HorizontalAlignment.Left), (_side, 2, 350.0, HorizontalAlignment.Right) })
        {
            Grid.SetColumn(drawer, compact ? 0 : column);
            Grid.SetColumnSpan(drawer, compact ? 3 : 1);
            drawer.HorizontalAlignment = compact ? side : HorizontalAlignment.Stretch;
            (drawer.Width, drawer.MaxWidth) = compact && drawer == _side ? (double.NaN, 420) : (compact ? 280 : width, double.PositiveInfinity);
            drawer.IsVisible = !compact;
        }
        _openRail.IsVisible = compact;
        _heading.FontSize = compact ? 28 : 40;
        _status.FontSize = compact ? 13 : 15;
        // On a phone the search box has a line of its own.
        _top.Margin = compact ? new Thickness(6, 6, 14, 4) : new Thickness(26, 22, 24, 10);
        _top.ColumnDefinitions = new ColumnDefinitions(compact ? "Auto,Auto,*" : "0,Auto,*,Auto");
        _top.RowDefinitions = new RowDefinitions(compact ? "Auto,Auto" : "Auto");
        Grid.SetColumn(_heading, 1); Grid.SetColumn(_status, 2);
        Grid.SetColumn(_search, compact ? 0 : 3); Grid.SetColumnSpan(_search, compact ? 3 : 1); Grid.SetRow(_search, compact ? 1 : 0);
        (_search.Width, _search.Margin) = compact ? (double.NaN, new Thickness(10, 6, 0, 2)) : (260, default);
        _rows.Padding = compact ? new Thickness(6, 4, 0, 24) : new Thickness(18, 4, 6, 24);
    }

    private void OpenDrawer(ScrollViewer drawer)
    {
        CloseDrawers();
        drawer.Offset = default;
        drawer.IsVisible = _shade.IsVisible = true;
        FocusFirst(drawer, drawer == _side ? 1 : 0);
    }

    /// <summary>Where a controller or keyboard starts. With fingers there is no such place, and marking one would only confuse.</summary>
    private void FocusFirst(Control place, int skip = 0)
    {
        if (Device.IsPhone && !_byPad) return;
        Dispatcher.UIThread.Post(() => place.GetVisualDescendants().OfType<InputElement>().Where(c => c is { Focusable: true, IsEffectivelyVisible: true } && (c is Button or ComboBox || c is TextBox && !Device.IsPhone))
            .Skip(skip).FirstOrDefault()?.Focus(NavigationMethod.Directional), DispatcherPriority.Loaded);
    }

    private bool _byPad;

    /// <summary>A phone's controller pressed something. The first press only shows where it starts.</summary>
    public void PressFromPad(Key key)
    {
        bool started = _byPad;
        _byPad = true;
        if (key == Key.Escape) { if (GoBack()) return; }
        if (started && FocusManager?.GetFocusedElement() is Visual { IsEffectivelyVisible: true } and not TopLevel) { PadDriver.Press(Top!, key); return; }
        if (_browser.IsVisible) FocusFirst(_browser, 1);
        else if (_overlay.IsVisible) FocusFirst(_overlay, 1);
        else if (_compact && _side.IsVisible) FocusFirst(_side, 1);
        else if (_compact && _railHost.IsVisible) FocusFirst(_railHost);
        else FocusSelected();
    }

    private bool CloseDrawers()
    {
        if (!_compact || !_shade.IsVisible) return false;
        _railHost.IsVisible = _side.IsVisible = _shade.IsVisible = false;
        return true;
    }

    private void OpenGame(Game game)
    {
        _selected = game;
        ShowDetails();
        OpenDrawer(_side);
    }

    private Button CompactBack()
    {
        var back = Flat("plain", "\u2039  Back", () => GoBack());
        (back.HorizontalAlignment, back.Margin, back.FontSize) = (HorizontalAlignment.Left, new Thickness(-16, -8, 0, 0), 19);
        return back;
    }

    /// <summary>Closes whatever is on top. Returns false if that is the library itself.</summary>
    public bool GoBack()
    {
        if (_browser.IsVisible) { _browserBack?.Invoke(); return true; }
        if (_overlay.IsVisible) { CloseOverlay(); return true; }
        if (!CloseDrawers()) return false;
        FocusSelected();
        return true;
    }
}
