using Android.App;
using Android.Content.PM;
using Android.Views;
using Org.Libsdl.App;
using RichEmu.Player;

namespace RichEmu.App;

/// <summary>The screen a game is played on. SDL draws it and reads fingers and controllers.</summary>
[Activity(Name = "io.github.shaunrich96.richemu.GameActivity", Exported = false, Process = ProcessName, Theme = "@style/RichEmu.Game", LaunchMode = LaunchMode.SingleTop, ScreenOrientation = ScreenOrientation.FullUser, ConfigurationChanges = MainActivity.Everything)]
public class GameActivity : SDLActivity
{
    public const string ProcessName = ":game";
    public const string Arguments = "arguments";

    protected override string[] GetLibraries() => ["SDL3"];

    protected override void OnPause()
    {
        PlayerHost.Leave();
        base.OnPause();
    }

    /// <summary>Runs on a thread of its own. The screen closes when this returns.</summary>
    protected override void Main()
    {
        try
        {
            SDL.SDL3.SDL_SetHint("SDL_ANDROID_TRAP_BACK_BUTTON", "1");
            SDL.SDL3.SDL_SetHint("SDL_ORIENTATIONS", "LandscapeLeft LandscapeRight Portrait PortraitUpsideDown");
            TouchPad.Pressed = () => RunOnUiThread(() => Window?.DecorView.PerformHapticFeedback(FeedbackConstants.VirtualKey));
            GameStart.Run(StartOptions.Parse(Intent?.GetStringArrayExtra(Arguments) ?? []), _ => 0); // the library has already looked for the file
        }
        catch (Exception e)
        {
            Android.Util.Log.Error("RichEMU", e.ToString());
            PlayerHost.ShowError("RichEMU", "The game had to close because of an unexpected problem. " + e.Message);
        }
    }
}
