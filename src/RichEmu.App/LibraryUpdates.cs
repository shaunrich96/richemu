using Avalonia.Controls;
using RichEmu.Core.Storage;

namespace RichEmu.App;

/// <summary>Keeps RichEMU up to date while the library is open.</summary>
public sealed partial class LibraryWindow
{
    private const string UpdateButton = "Restart to update";
    private readonly Updates _updates = new(AppPaths.Default, Program.Version);
    private string? _updateReady;
    private Task<UpdateResult>? _checking;

    private async Task KeepUpdatedAsync()
    {
        if (!Updates.Available) return;
        ShowUpdate();
        try
        {
            while (true)
            {
                if (AppSettings.Load(_paths.Settings).AutoUpdate) await CheckForUpdate();
                await Task.Delay(TimeSpan.FromHours(6), _closing.Token);
            }
        }
        catch (OperationCanceledException) { }
    }

    private async Task<UpdateResult> CheckForUpdate()
    {
        // A check that is already running answers for both.
        _checking ??= Task.Run(() => _updates.CheckAsync(_closing.Token));
        try { return await _checking; }
        finally { _checking = null; ShowUpdate(); }
    }

    private void ShowUpdate()
    {
        string? ready = _updates.ReadyVersion;
        if (ready == _updateReady || _closing.IsCancellationRequested) return;
        _updateReady = ready;
        // Rebuilding the list on the left must not lose the place of someone using it with a controller.
        string? focused = (FocusManager?.GetFocusedElement() as Button)?.Tag as string;
        BuildRail();
        if (focused is not null) _rail.Children.OfType<Button>().FirstOrDefault(b => Equals(b.Tag, focused))?.Focus();
    }

    private void InstallUpdate()
    {
        if (_playing || !RunningMark.Release()) { SayBriefly("Close your game first, then restart to update."); return; }
        if (_updates.Install(asked: true)) { Close(); return; }
        RunningMark.Set();
        ShowUpdate();
        SayBriefly("The update could not be started. RichEMU will download it again.");
    }

    private Control UpdatePanel(bool automatic, Action<bool> changed)
    {
        if (!Updates.Available) return Note("This copy of RichEMU wasn't installed with RichEMU-Setup, so it can't update itself.");
        var choice = new ComboBox { ItemsSource = new[] { "Automatic", "Off" }, SelectedIndex = automatic ? 0 : 1, HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Stretch };
        choice.SelectionChanged += (_, _) => changed(choice.SelectedIndex == 0);
        var result = Note("New versions download while the library is open and install the next time you open RichEMU. Your games and saves are not touched.");
        Button? check = null;
        check = Flat("plain", "Check for updates now", async () =>
        {
            check!.IsEnabled = false;
            result.Text = "Looking for a new version";
            try
            {
                result.Text = await CheckForUpdate() switch
                {
                    UpdateResult.UpToDate => $"RichEMU {Program.Version} is the newest version.",
                    UpdateResult.Ready => $"RichEMU {_updateReady} is ready. Choose {UpdateButton} on the left, or open RichEMU again later.",
                    UpdateResult.NothingPublished => "No versions have been published yet.",
                    UpdateResult.Offline => "GitHub can't be reached. RichEMU will try again later.",
                    _ => "The new version didn't download correctly, so it wasn't kept. RichEMU will try again later.",
                };
            }
            catch (OperationCanceledException) { }
            check.IsEnabled = true;
        });
        return new StackPanel { Spacing = 10, Children = { Field("New versions", choice), result, check } };
    }
}
