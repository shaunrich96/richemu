using System.Diagnostics;
using Android.Content;
using Android.Content.PM;
using Android.Graphics;
using Android.Net;
using Android.OS;
using AndroidX.Core.Content;
using Avalonia.Controls.ApplicationLifetimes;
using RichEmu.Core.Storage;
using RichEmu.Library;
using Path = System.IO.Path;

namespace RichEmu.App;

/// <summary>Everything the library does differently on a phone. The computer's is in src/RichEmu.App.</summary>
public static class Device
{
    private static Context Context => Android.App.Application.Context;

    public static bool IsPhone => true;
    public static string Kind => "device";
    public static string Name => Build.Model ?? "Phone";
    /// <summary>Not on mobile data that someone may pay for.</summary>
    public static bool IsOnFreeNetwork => Context.GetSystemService(Context.ConnectivityService) is ConnectivityManager { IsActiveNetworkMetered: false };

    public static void ShowLibrary(IApplicationLifetime? app) { if (app is IActivityApplicationLifetime phone) phone.MainViewFactory = () => new LibraryView(); }

    /// <summary>Android gives controllers to the screen in front, so MainActivity reads them.</summary>
    public static PadDriver? Pads(LibraryView library) => null;

    public static Task RunAsync(string[] arguments, CancellationToken cancel) => MainActivity.Current!.PlayAsync(arguments, cancel);
    public static void BringToFront(LibraryView library) { } // it is already there when a game's screen closes
    public static void Close(LibraryView library) => MainActivity.Current?.FinishAndRemoveTask();

    public static string ShortcutLabel => "Add to home screen";

    public static string? CreateShortcut(Game game, IReadOnlyList<Game> all, byte[] picture, AppPaths paths)
    {
        if (Context.GetSystemService(Context.ShortcutService) is not ShortcutManager { IsRequestPinShortcutSupported: true } shortcuts) return "Your home screen doesn't take shortcuts.";
        const int size = 432, inner = 300; // launchers cut the outer part into a shape of their own
        using var icon = Bitmap.CreateBitmap(size, size, Bitmap.Config.Argb8888!)!;
        using (var canvas = new Canvas(icon))
        {
            canvas.DrawColor(Color.Black);
            if (BitmapFactory.DecodeByteArray(picture, 0, picture.Length) is { } art)
            {
                float scale = Math.Min((float)inner / art.Width, (float)inner / art.Height), w = art.Width * scale, h = art.Height * scale;
                canvas.DrawBitmap(art, null, new RectF((size - w) / 2, (size - h) / 2, (size + w) / 2, (size + h) / 2), new Paint(PaintFlags.FilterBitmap));
            }
        }
        var open = new Intent(Context, typeof(StartActivity)).SetAction(Intent.ActionView)!.PutExtra(MainActivity.PlayExtra, game.Id);
        var shortcut = new ShortcutInfo.Builder(Context, "game-" + game.Id).SetShortLabel(game.Title)!.SetIcon(Android.Graphics.Drawables.Icon.CreateWithAdaptiveBitmap(icon))!.SetIntent(open)!.Build()!;
        shortcuts.RequestPinShortcut(shortcut, null);
        return null; // Android asks where it should go
    }

    public static string Word(string text) => text.Replace("all your PCs", "all your devices").Replace("each PC", "each device").Replace("more than one PC", "more than one device")
        .Replace("this PC", "this phone").Replace("this computer", "this phone").Replace("graphics card", "graphics chip");

    public static string? LicenseFolder => Phone.Licenses;

    public static void OpenFolder(string folder) => throw new IOException("Android has no window for folders.");

    // ---- the person's files

    public static Task<bool> MayReadFilesAsync(LibraryView library) => Task.FromResult(MayReadFiles);
    private static bool MayReadFiles => OperatingSystem.IsAndroidVersionAtLeast(30) ? Android.OS.Environment.IsExternalStorageManager
        : Context.CheckSelfPermission(Android.Manifest.Permission.ReadExternalStorage) == Permission.Granted;

    public static async Task<bool> AskToReadFilesAsync(LibraryView library)
    {
        if (!MayReadFiles) await MainActivity.Current!.AskForFilesAsync();
        return MayReadFiles;
    }

    public static IReadOnlyList<(string Name, string Path)> StorageRoots
    {
        get
        {
            // The app has a folder on each card, and what comes before it is the card.
            var roots = (Context.GetExternalFilesDirs(null) ?? []).Where(f => f is not null).Select(f => f!.AbsolutePath.Split("/Android/")[0]).ToList();
            return [.. roots.Select((path, i) => (i == 0 ? "This device" : roots.Count == 2 ? "Memory card" : $"Memory card {i}", path))];
        }
    }

    public static string[] LikelyFolders => [.. StorageRoots.SelectMany(r => new[] { Path.Combine(r.Path, "Download"), Path.Combine(r.Path, "Documents") })];

    // ---- updates

#if PUBLISHED
    public static bool CanUpdate => true;
#else
    public static bool CanUpdate => false;
#endif

    /// <summary>Opens Android's own question whether the new version may be installed.</summary>
    public static Func<ProcessStartInfo, bool>? StartSetup => setup =>
    {
        try
        {
            var file = FileProvider.GetUriForFile(Context, Context.PackageName + ".files", new Java.IO.File(setup.FileName));
            Context.StartActivity(new Intent(Intent.ActionView).SetDataAndType(file, "application/vnd.android.package-archive")!.AddFlags(ActivityFlags.GrantReadUriPermission | ActivityFlags.NewTask));
            return true;
        }
        catch (Exception e) when (e is ActivityNotFoundException or Java.Lang.Exception) { return false; }
    };
}
