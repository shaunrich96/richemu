using RichEmu.Core;
using RichEmu.Library;

namespace RichEmu.App;

/// <summary>Offers to fetch the PlayStation 3's and PS Vita's system software when the first game needs it.</summary>
public sealed partial class LibraryWindow
{
    private CancellationTokenSource? _fetchingFirmware;

    /// <returns>True if the game can't start yet, because its firmware has to come first.</returns>
    private bool OfferFirmware(Game game)
    {
        using (var firmware = new Firmware(_paths.Bios)) if (!firmware.Needed(game.System)) return false;
        string console = game.System == SystemId.Ps3 ? "PlayStation 3" : "PS Vita";
        var text = Note($"{console} games need the console's system software. It belongs to Sony, so it isn't part of RichEMU, but Sony offers it for free. RichEMU can download it straight from Sony now, about 200 MB. This happens only once.");
        var terms = Note($"Sony's own terms apply to it. You can read about it on Sony's page: {Firmware.Page(game.System)}");
        Avalonia.Controls.Button? fetch = null;
        fetch = Flat("play", "Download and play", async () =>
        {
            fetch!.IsEnabled = false;
            _fetchingFirmware?.Cancel();
            var stop = _fetchingFirmware = CancellationTokenSource.CreateLinkedTokenSource(_closing.Token);
            try
            {
                text.Text = "Asking Sony for the newest version";
                var progress = new Progress<double>(p => { if (!stop.IsCancellationRequested) text.Text = $"Downloading from Sony: {p:P0}"; });
                using var firmware = new Firmware(_paths.Bios);
                var result = await Task.Run(() => firmware.DownloadAsync(game.System, progress, stop.Token));
                if (stop.IsCancellationRequested) return;
                bool isWaiting = Avalonia.VisualTree.VisualExtensions.IsAttachedToVisualTree(text);
                if (result == FirmwareResult.Ready && isWaiting) { CloseOverlay(); Play(game); return; }
                if (!isWaiting) { SayBriefly(result == FirmwareResult.Ready ? $"{console} games are ready to play" : $"The {console} system software didn't download"); return; }
                text.Text = result == FirmwareResult.Offline
                    ? "Sony's server can't be reached. Check your internet connection and try again."
                    : "The file didn't arrive correctly, so it wasn't kept. Try again, or put your own copy in the BIOS folder.";
            }
            catch (OperationCanceledException) { return; }
            fetch.IsEnabled = true;
            fetch.Focus(Avalonia.Input.NavigationMethod.Directional);
        });
        OpenOverlay($"{console} system software", text, terms, fetch,
            Flat("plain", "I have the file: choose it", () => AddFirmware(() => { CloseOverlay(); Play(game); })),
            Flat("plain", "Play without it, for homemade games", () => { _fetchingFirmware?.Cancel(); CloseOverlay(); Start(game); }),
            Flat("plain", "Cancel", () => { _fetchingFirmware?.Cancel(); CloseOverlay(); }));
        return true;
    }
}
