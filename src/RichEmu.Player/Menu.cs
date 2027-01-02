using RichEmu.Core.Input;

namespace RichEmu.Player;

public sealed class MenuItem(string label)
{
    public string Label { get; } = label;
    /// <summary>Shown on the right; read each time the menu is drawn.</summary>
    public Func<string>? Value { get; init; }
    public Action? Select { get; init; }
    /// <summary>Left (-1) or right (+1).</summary>
    public Action<int>? Adjust { get; init; }
    /// <summary>The X button; used to add a second binding.</summary>
    public Action? Alternate { get; init; }
    /// <summary>The Y button; puts one thing back to normal.</summary>
    public Action? Reset { get; init; }
    public bool Enabled { get; init; } = true;
    public string? PicturePath { get; init; }
    public string? Detail { get; init; }
    public bool Dim { get; init; }
}

public sealed class MenuPage(string title, IReadOnlyList<MenuItem> items)
{
    public string Title { get; } = title;
    public string? Hint { get; init; }
    public IReadOnlyList<MenuItem> Items { get; } = items;
    public int Selected { get; set; } = Math.Max(0, items.ToList().FindIndex(i => i.Enabled));
    public bool ShowInputs { get; init; }
    /// <summary>The topmost item on screen while a finger scrolls; otherwise the page follows the selection.</summary>
    public int? First { get; set; }
}

/// <summary>A stack of pages driven only by directions, accept and back.</summary>
public sealed class Menu
{
    private readonly Stack<(MenuPage Page, Func<MenuPage> Rebuild)> _pages = new();
    public MenuPage? Page => _pages.TryPeek(out var top) ? top.Page : null;
    public bool IsOpen => _pages.Count > 0;
    /// <summary>Goes up whenever something visible changed.</summary>
    public int Version { get; private set; }

    public void Open(Func<MenuPage> build) { _pages.Push((build(), build)); Version++; }
    public void Close() { _pages.Clear(); Version++; }
    public void Back() { if (_pages.Count > 0) _pages.Pop(); Refresh(); }

    /// <summary>Builds the current page again after its contents changed, keeping the selection.</summary>
    public void Refresh()
    {
        Version++;
        if (!_pages.TryPop(out var top)) return;
        var page = top.Rebuild();
        page.Selected = Math.Clamp(top.Page.Selected, 0, Math.Max(0, page.Items.Count - 1));
        page.First = top.Page.First;
        _pages.Push((page, top.Rebuild));
    }

    public void Handle(MenuCommand command)
    {
        if (Page is not { } page) return;
        Version++;
        var item = page.Items.Count > 0 ? page.Items[page.Selected] : null;
        switch (command)
        {
            case MenuCommand.Up: Move(page, -1); break;
            case MenuCommand.Down: Move(page, 1); break;
            case MenuCommand.Left: item?.Adjust?.Invoke(-1); break;
            case MenuCommand.Right: item?.Adjust?.Invoke(1); break;
            case MenuCommand.Accept when item is { Enabled: true }:
                if (item.Select is not null) item.Select(); else item.Adjust?.Invoke(1);
                break;
            case MenuCommand.Alternate when item is { Enabled: true }: item.Alternate?.Invoke(); break;
            case MenuCommand.Reset when item is { Enabled: true }: item.Reset?.Invoke(); break;
            case MenuCommand.Back: Back(); break;
        }
    }

    /// <summary>A finger chose an item. Side is -1 on the left arrow of a setting, otherwise 1.</summary>
    public void Tap(int index, int side)
    {
        if (Page is not { } page || index >= page.Items.Count || !page.Items[index].Enabled) return;
        page.First ??= 0;
        page.Selected = index;
        Version++;
        var item = page.Items[index];
        if (item.Select is not null) item.Select(); else item.Adjust?.Invoke(side);
    }

    public void Scroll(int first) { if (Page is not { } page || page.First == first) return; page.First = first; Version++; }

    private static void Move(MenuPage page, int step)
    {
        page.First = null;
        for (int i = 1; i <= page.Items.Count; i++)
        {
            int next = ((page.Selected + step * i) % page.Items.Count + page.Items.Count) % page.Items.Count;
            if (!page.Items[next].Enabled) continue;
            page.Selected = next;
            return;
        }
    }
}

public enum MenuCommand { Up, Down, Left, Right, Accept, Back, Alternate, Reset }

/// <summary>
/// Turns a pad or keyboard into menu commands. Uses fixed buttons, so a broken game mapping can never lock anyone out of the menu.
/// </summary>
public sealed class MenuNavigator
{
    private static readonly TimeSpan FirstRepeat = TimeSpan.FromSeconds(0.4), NextRepeat = TimeSpan.FromSeconds(0.09);
    private static readonly (MenuCommand Command, PadInput[] Inputs)[] Bindings =
    [
        (MenuCommand.Up, [PadInput.Of(PadButton.DPadUp), PadInput.Of(PadAxis.LeftY, -1), PadInput.Key("Up")]),
        (MenuCommand.Down, [PadInput.Of(PadButton.DPadDown), PadInput.Of(PadAxis.LeftY, 1), PadInput.Key("Down")]),
        (MenuCommand.Left, [PadInput.Of(PadButton.DPadLeft), PadInput.Of(PadAxis.LeftX, -1), PadInput.Key("Left")]),
        (MenuCommand.Right, [PadInput.Of(PadButton.DPadRight), PadInput.Of(PadAxis.LeftX, 1), PadInput.Key("Right")]),
        (MenuCommand.Accept, [PadInput.Of(PadButton.South), PadInput.Key("Return"), PadInput.Key("X")]),
        (MenuCommand.Back, [PadInput.Of(PadButton.East), PadInput.Key("Escape"), PadInput.Key("Backspace")]),
        (MenuCommand.Alternate, [PadInput.Of(PadButton.West), PadInput.Key("Z")]),
        (MenuCommand.Reset, [PadInput.Of(PadButton.North), PadInput.Key("V")]),
    ];
    private readonly TimeSpan?[] _next = new TimeSpan?[Bindings.Length];
    private bool _waitForRelease = true;

    /// <summary>Ignore whatever is held until it is let go, so the button that opened a screen doesn't also act in it.</summary>
    public void Restart() => _waitForRelease = true;

    public IEnumerable<MenuCommand> Update(IReadOnlyList<RawPad> pads, TimeSpan now)
    {
        // Back and Start together open the menu in a game, so they also go back in it, as Escape does.
        bool Down(int i) => Bindings[i].Inputs.Any(input => pads.Any(p => p.Amount(input) >= 0.6f))
            || Bindings[i].Command == MenuCommand.Back && pads.Any(p => p[PadButton.Back] && p[PadButton.Start]);
        if (_waitForRelease)
        {
            if (Enumerable.Range(0, Bindings.Length).Any(Down)) yield break;
            _waitForRelease = false;
            Array.Clear(_next);
        }
        for (int i = 0; i < Bindings.Length; i++)
        {
            if (!Down(i)) { _next[i] = null; continue; }
            if (_next[i] is null) { _next[i] = now + FirstRepeat; yield return Bindings[i].Command; }
            else if (now >= _next[i] && Bindings[i].Command <= MenuCommand.Right) { _next[i] = now + NextRepeat; yield return Bindings[i].Command; }
            if (_waitForRelease) yield break;
        }
    }
}
