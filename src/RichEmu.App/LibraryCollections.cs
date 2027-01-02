using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using RichEmu.Core.Storage;
using RichEmu.Library;

namespace RichEmu.App;

/// <summary>How the shelf is sorted, and the collections a person makes.</summary>
public sealed partial class LibraryWindow
{
    private static readonly (string Name, GameOrder Order)[] Orders =
    [
        ("Title", GameOrder.Title), ("Recently played", GameOrder.RecentlyPlayed), ("Recently added", GameOrder.RecentlyAdded),
        ("Most played", GameOrder.MostPlayed), ("Release date", GameOrder.Released), ("Console", GameOrder.Console),
    ];
    private readonly ComboBox _orderBox = new() { Background = Brushes.Transparent, BorderThickness = new Thickness(0), FontSize = 17, MinWidth = 160, VerticalAlignment = VerticalAlignment.Center };
    private readonly StackPanel _orderRow = new() { Orientation = Orientation.Horizontal, Spacing = 2 };
    private GameOrder _order;
    private IReadOnlyList<Collection> _collections = [];
    private long _collection; // the one on screen, if the shelf is one

    private Control OrderBar()
    {
        _order = AppSettings.Load(_paths.Settings).LibraryOrder;
        _orderBox.ItemsSource = Orders.Select(o => o.Name).ToList();
        _orderBox.SelectedIndex = Math.Max(0, Array.FindIndex(Orders, o => o.Order == _order));
        Avalonia.Automation.AutomationProperties.SetName(_orderBox, "Sort by");
        _orderBox.SelectionChanged += (_, _) =>
        {
            if (_orderBox.SelectedIndex < 0) return;
            _order = Orders[_orderBox.SelectedIndex].Order;
            if (!(AppSettings.Load(_paths.Settings) with { LibraryOrder = _order }).Save(_paths.Settings)) SayBriefly("Your settings could not be saved");
            _selected = null; // show the start of the new order
            Refresh();
            _rows.ScrollIntoView(0);
        };
        _orderRow.Children.AddRange([new TextBlock { Text = "Sort by", FontSize = 17, Foreground = Brush(Look.Soft), VerticalAlignment = VerticalAlignment.Center }, _orderBox]);
        var change = Flat("plain", "Change collection", () => { if (Current is { } c) ChangeCollection(c); });
        _changeCollection = change;
        return new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12, Height = 42, Margin = new Thickness(26, 0, 24, 4), Children = { _orderRow, change } };
    }
    private Button? _changeCollection;

    private Collection? Current => _shelf == Shelf.Collection ? _collections.FirstOrDefault(c => c.Id == _collection) : null;

    private void ShowOrderBar()
    {
        _orderRow.IsVisible = _shelf != Shelf.Recent; // that shelf is an order of its own
        _changeCollection!.IsVisible = Current is not null;
    }

    private void OpenCollection(long id)
    {
        (_shelf, _system, _collection, _selected) = (Shelf.Collection, null, id, null);
        Reload();
    }

    /// <summary>A name and a button. The action returns false if the name can't be used.</summary>
    private Control[] NameForm(string label, string name, string button, Func<string, bool> use)
    {
        var box = new TextBox { Text = name, MaxLength = 60 };
        var problem = Note("");
        problem.IsVisible = false;
        void Try()
        {
            if (use(box.Text ?? "")) return;
            problem.Text = string.IsNullOrWhiteSpace(box.Text) ? "Type a name first." : "You already have a collection with that name.";
            problem.IsVisible = true;
        }
        box.KeyDown += (_, e) => { if (e.Key == Key.Enter) { e.Handled = true; Try(); } };
        return [Field(label, box), problem, Flat("play", button, Try)];
    }

    private void NewCollection() => OpenOverlay("New collection",
    [
        Note("Put games of any console together, such as the ones you play with friends."),
        .. NameForm("Name", "", "Create", name =>
        {
            if (_db.AddCollection(name) is not { } id) return false;
            OpenCollection(id);
            CloseOverlay();
            return true;
        }),
        Flat("plain", "Cancel", CloseOverlay),
    ]);

    private void ChangeCollection(Collection collection)
    {
        Button? delete = null;
        bool asked = false;
        delete = Flat("plain", "Delete this collection", () =>
        {
            if (!asked) { asked = true; delete!.Content = "Press again to delete. Its games stay in your library."; return; }
            _db.DeleteCollection(collection.Id);
            (_shelf, _selected) = (Shelf.All, null);
            Reload();
            CloseOverlay();
        });
        OpenOverlay("Change collection",
        [
            .. NameForm("Name", collection.Name, "Save name", name => { if (!_db.RenameCollection(collection.Id, name)) return false; Reload(); CloseOverlay(); return true; }),
            delete, Flat("plain", "Cancel", CloseOverlay),
        ]);
    }

    private void ChooseCollections(Game game)
    {
        var boxes = new StackPanel { Spacing = 2 };
        foreach (var collection in _db.Collections())
        {
            var box = new CheckBox { Content = new TextBlock { Text = collection.Name, TextTrimming = TextTrimming.CharacterEllipsis }, IsChecked = collection.Games.Contains(game.Id), FontSize = 18, MinHeight = 42, Padding = new Thickness(10, 0), VerticalContentAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Stretch };
            Avalonia.Automation.AutomationProperties.SetName(box, collection.Name);
            box.Tag = collection.Name;
            box.IsCheckedChanged += (_, _) => { _db.SetInCollection(collection.Id, game.Id, box.IsChecked == true); Reload(); };
            boxes.Children.Add(box);
        }
        OpenOverlay("Collections", [Note(game.Title), boxes,
            .. NameForm("New collection", "", "Create and add", name =>
            {
                if (_db.AddCollection(name) is not { } id) return false;
                _db.SetInCollection(id, game.Id, true);
                Reload();
                ChooseCollections(game);
                return true;
            }),
            Flat("plain", "Done", CloseOverlay)]);
    }
}
