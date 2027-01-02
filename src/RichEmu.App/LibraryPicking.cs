using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;

namespace RichEmu.App;

/// <summary>Choosing files and folders. Computers have a window for it; Android's hides the Download folder and gives no real paths, so there RichEMU has its own.</summary>
public sealed partial class LibraryView
{
    private readonly Panel _browser = new() { IsVisible = false };
    private Action? _browserBack;

    private async Task<string[]> PickFilesAsync(string title, FilePickerFileType? type = null, bool several = false)
    {
        if (Device.IsPhone) return await BrowseAsync(title, folders: false, type?.Patterns);
        var chosen = await Top!.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions { Title = title, AllowMultiple = several, FileTypeFilter = type is null ? null : [type] });
        return [.. chosen.Select(f => f.TryGetLocalPath()).OfType<string>()];
    }

    private async Task<string[]> PickFoldersAsync(string title, bool several = false)
    {
        if (Device.IsPhone) return await BrowseAsync(title, folders: true, null);
        var chosen = await Top!.StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = title, AllowMultiple = several });
        return [.. chosen.Select(f => f.TryGetLocalPath()).OfType<string>()];
    }

    private void AskForFiles(Action then) => OpenOverlay("Let RichEMU see your games",
        Note("Android keeps your files hidden from apps until you allow it. RichEMU reads your games where they are and never changes them."),
        Note("On the next screen, turn on access for RichEMU, then come back."),
        Flat("play", "Continue", async () =>
        {
            if (!await Device.AskToReadFilesAsync(this)) { SayBriefly("RichEMU still can't see your files"); return; }
            CloseOverlay();
            then();
        }),
        Flat("plain", "Not now", CloseOverlay));

    private async Task<string[]> BrowseAsync(string title, bool folders, IReadOnlyList<string>? patterns)
    {
        if (!await Device.MayReadFilesAsync(this) && !await AskFirst()) return [];
        var done = new TaskCompletionSource<string[]>();
        var roots = Device.StorageRoots;
        var list = new StackPanel();
        var place = new TextBlock { FontSize = 15, Foreground = Brush(Look.Soft), TextTrimming = TextTrimming.PrefixCharacterEllipsis };
        string? at = null;
        var use = Flat("play", "Use this folder", () => done.TrySetResult([at!]));
        var scroll = new ScrollViewer { Content = list };

        string Title(string path) => roots.FirstOrDefault(r => r.Path == path).Name ?? Path.GetFileName(path);
        void Open(string? folder)
        {
            at = folder;
            use.IsVisible = folders && at is not null;
            list.Children.Clear();
            place.Text = at is null ? "" : string.Join(" \u203A ", Trail(at));
            if (at is null) foreach (var root in roots) list.Children.Add(Row(root.Name, true, () => Open(root.Path)));
            else
            {
                List<(string Path, bool IsFolder)> items;
                try
                {
                    var here = new DirectoryInfo(at);
                    items = [.. here.EnumerateDirectories().Where(d => !d.Name.StartsWith('.')).OrderBy(d => d.Name, StringComparer.CurrentCultureIgnoreCase).Select(d => (d.FullName, true)),
                        .. here.EnumerateFiles().Where(f => !f.Name.StartsWith('.') && (patterns is null || patterns.Any(p => f.Name.EndsWith(p.TrimStart('*'), StringComparison.OrdinalIgnoreCase)))).OrderBy(f => f.Name, StringComparer.CurrentCultureIgnoreCase).Select(f => (f.FullName, false))];
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { items = []; list.Children.Add(Note("This folder can't be opened.")); }
                foreach (var (path, isFolder) in items)
                    // Files are listed when choosing a folder too, so that it is clear which one has the games.
                    list.Children.Add(Row(Path.GetFileName(path), isFolder, isFolder ? () => Open(path) : folders ? null : () => done.TrySetResult([path])));
                if (items.Count == 0) list.Children.Add(Note("Nothing here."));
            }
            scroll.Offset = default;
            FocusFirst(list);
        }
        IEnumerable<string> Trail(string path)
        {
            var parts = new Stack<string>();
            for (string? p = path; p is not null; p = Path.GetDirectoryName(p)) { parts.Push(Title(p)); if (roots.Any(r => r.Path == p)) break; }
            return parts;
        }
        Control Row(string name, bool isFolder, Action? action)
        {
            var text = new TextBlock { Text = name, FontSize = 18, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center, Foreground = Brush(isFolder || action is not null ? Look.Ink : Look.Soft) };
            var mark = new Avalonia.Controls.Shapes.Path
            {
                Width = 22, Height = 18, Stretch = Stretch.Uniform, Margin = new Thickness(0, 0, 14, 0), Fill = Brush(isFolder ? Look.Accent : Look.Line),
                Data = Geometry.Parse(isFolder ? "M0,2 L0,16 L20,16 L20,4 L9,4 L7,2 Z" : "M3,0 L13,0 L17,4 L17,18 L3,18 Z"),
            };
            DockPanel.SetDock(mark, Dock.Left);
            var content = new DockPanel { Children = { mark, text } };
            if (action is null) return new Border { Padding = new Thickness(16, 10), Child = content };
            var button = Flat("plain", content, action);
            button.Tag = name;
            button.MinHeight = 48;
            return button;
        }

        _browserBack = () =>
        {
            if (at is null) done.TrySetResult([]);
            else Open(roots.Any(r => r.Path == at) ? null : Path.GetDirectoryName(at));
        };
        var head = new StackPanel { Spacing = 6, Margin = new Thickness(20, 18, 20, 8), Children = { CompactBack(), new TextBlock { Text = title, FontSize = 28, FontWeight = FontWeight.Bold, TextWrapping = TextWrapping.Wrap }, place } };
        var foot = new StackPanel { Margin = new Thickness(20, 8, 20, 16), Children = { use, Flat("plain", "Cancel", () => done.TrySetResult([])) } };
        DockPanel.SetDock(head, Dock.Top); DockPanel.SetDock(foot, Dock.Bottom);
        scroll.Margin = new Thickness(6, 0);
        _browser.Background = Brush(Look.Room);
        _browser.Children.Clear();
        _browser.Children.Add(new DockPanel { MaxWidth = 700, Children = { head, foot, scroll } });
        _browser.IsVisible = true;
        Open(roots.Count == 1 ? roots[0].Path : null);
        var chosen = await done.Task;
        _browser.IsVisible = false;
        _browser.Children.Clear();
        _browserBack = null;
        return chosen;

        Task<bool> AskFirst()
        {
            var allowed = new TaskCompletionSource<bool>();
            AskForFiles(() => allowed.TrySetResult(true));
            return allowed.Task; // never finishes if the person says no, and nothing waits for it then
        }
    }
}
