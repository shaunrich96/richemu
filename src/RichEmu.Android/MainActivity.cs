using Android.App;
using Android.Content;
using Android.Content.PM;
using Android.Net.Wifi;
using Android.OS;
using Android.Views;
using Avalonia.Android;
using Avalonia.Input;

namespace RichEmu.App;

/// <summary>The library's screen.</summary>
[Activity(Name = "io.github.shaunrich96.richemu.MainActivity", Exported = false, Theme = "@style/RichEmu", LaunchMode = LaunchMode.SingleTop, WindowSoftInputMode = SoftInput.AdjustResize, ConfigurationChanges = Everything)]
public class MainActivity : AvaloniaMainActivity
{
    /// <summary>What may change without Android starting the screen anew.</summary>
    public const ConfigChanges Everything = ConfigChanges.Orientation | ConfigChanges.ScreenSize | ConfigChanges.SmallestScreenSize | ConfigChanges.ScreenLayout | ConfigChanges.UiMode
        | ConfigChanges.Keyboard | ConfigChanges.KeyboardHidden | ConfigChanges.Navigation | ConfigChanges.Density | ConfigChanges.FontScale | ConfigChanges.LayoutDirection | ConfigChanges.Locale;
    /// <summary>In what opens this screen: a game to play at once.</summary>
    public const string PlayExtra = "play";

    private const int GameRequest = 7001, FilesRequest = 7002;
    private TaskCompletionSource? _game, _files;
    private WifiManager.MulticastLock? _hearing;

    public static MainActivity? Current { get; private set; }
    private LibraryView? Library => Content as LibraryView;

    protected override void OnCreate(Bundle? savedInstanceState)
    {
        Current = this;
        if (savedInstanceState is null) LibraryView.StartWithGame = Intent?.GetStringExtra(PlayExtra);
        base.OnCreate(savedInstanceState);
        BackRequested += (_, e) => e.Handled = Library?.GoBack() == true;
        _ = Phone.UnpackAsync(); // has a head start; a problem is shown when a game needs it
    }

    /// <summary>A game on the home screen was chosen while the library was already there.</summary>
    protected override void OnNewIntent(Intent? intent)
    {
        base.OnNewIntent(intent);
        if (intent?.GetStringExtra(PlayExtra) is not { } game) return;
        LibraryView.StartWithGame = game;
        Library?.PlayWanted();
    }

    protected override void OnResume()
    {
        base.OnResume();
        _hearing ??= (GetSystemService(WifiService) as WifiManager)?.CreateMulticastLock("RichEMU");
        _hearing?.Acquire();
    }

    protected override void OnPause()
    {
        if (_hearing?.IsHeld == true) _hearing.Release();
        base.OnPause();
    }

    protected override void OnDestroy()
    {
        Library?.Shut();
        if (Current == this) Current = null;
        base.OnDestroy();
    }

    // ---- games, which run in a process of their own

    public async Task PlayAsync(string[] arguments, CancellationToken cancel)
    {
        await Phone.UnpackAsync();
        EndGame();
        _game = new TaskCompletionSource();
        StartActivityForResult(new Intent(this, typeof(GameActivity)).PutExtra(GameActivity.Arguments, arguments), GameRequest);
        await _game.Task.WaitAsync(cancel);
    }

    protected override void OnActivityResult(int requestCode, Result resultCode, Intent? data)
    {
        base.OnActivityResult(requestCode, resultCode, data);
        if (requestCode == GameRequest) { EndGame(); _game?.TrySetResult(); }
        if (requestCode == FilesRequest) _files?.TrySetResult();
    }

    /// <summary>An engine can only be used once, so the next game needs a new process. Everything is saved before a game's screen closes.</summary>
    private void EndGame()
    {
        foreach (var process in (GetSystemService(ActivityService) as ActivityManager)?.RunningAppProcesses ?? [])
            if (process.ProcessName?.EndsWith(GameActivity.ProcessName) == true) Process.KillProcess(process.Pid);
    }

    // ---- the person's files

    public async Task AskForFilesAsync()
    {
        _files = new TaskCompletionSource();
        if (!OperatingSystem.IsAndroidVersionAtLeast(30)) RequestPermissions([Android.Manifest.Permission.ReadExternalStorage, Android.Manifest.Permission.WriteExternalStorage], FilesRequest);
        else
        {
            try { StartActivityForResult(new Intent(Android.Provider.Settings.ActionManageAppAllFilesAccessPermission, Android.Net.Uri.Parse("package:" + PackageName)), FilesRequest); }
            catch (ActivityNotFoundException) { StartActivityForResult(new Intent(Android.Provider.Settings.ActionManageAllFilesAccessPermission), FilesRequest); }
        }
        await _files.Task;
    }

    public override void OnRequestPermissionsResult(int requestCode, string[] permissions, Permission[] grantResults)
    {
        base.OnRequestPermissionsResult(requestCode, permissions, grantResults);
        if (requestCode == FilesRequest) _files?.TrySetResult();
    }

    // ---- controllers

    public override bool DispatchKeyEvent(KeyEvent? e)
    {
        if (e is null || (e.Source & (InputSourceType.Gamepad | InputSourceType.Joystick)) is var source && source != InputSourceType.Gamepad && source != InputSourceType.Joystick && !KeyEvent.IsGamepadButton(e.KeyCode)) return base.DispatchKeyEvent(e);
        Key? key = e.KeyCode switch
        {
            Keycode.DpadUp => Key.Up, Keycode.DpadDown => Key.Down, Keycode.DpadLeft => Key.Left, Keycode.DpadRight => Key.Right,
            Keycode.ButtonA or Keycode.DpadCenter => Key.Enter, Keycode.ButtonB or Keycode.Back => Key.Escape, Keycode.ButtonX => Key.F, _ => null,
        };
        if (key is null) return base.DispatchKeyEvent(e);
        if (e.Action == KeyEventActions.Down && (e.RepeatCount == 0 || key is Key.Up or Key.Down or Key.Left or Key.Right)) Library?.PressFromPad(key.Value);
        return true;
    }

    private Key? _pushed;

    public override bool DispatchGenericMotionEvent(MotionEvent? e)
    {
        if (e is null || (e.Source & InputSourceType.Joystick) != InputSourceType.Joystick || e.Action != MotionEventActions.Move) return base.DispatchGenericMotionEvent(e);
        float x = e.GetAxisValue(Axis.HatX) + e.GetAxisValue(Axis.X), y = e.GetAxisValue(Axis.HatY) + e.GetAxisValue(Axis.Y);
        Key? now = Math.Max(Math.Abs(x), Math.Abs(y)) < 0.6f ? null : Math.Abs(x) > Math.Abs(y) ? x < 0 ? Key.Left : Key.Right : y < 0 ? Key.Up : Key.Down;
        if (now != _pushed && now is { } key) Library?.PressFromPad(key);
        _pushed = now;
        return true;
    }
}
