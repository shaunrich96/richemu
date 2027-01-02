using Android.App;
using Android.Content;
using Android.Content.PM;
using Android.OS;

namespace RichEmu.App;

/// <summary>What the icons on the home screen open. It shows nothing itself: the app's own icon leads back to a game that is still open, and a game's icon plays that game.</summary>
[Activity(Name = "io.github.shaunrich96.richemu.StartActivity", MainLauncher = true, Exported = true, NoHistory = true, Theme = "@android:style/Theme.NoDisplay", ConfigurationChanges = MainActivity.Everything)]
public class StartActivity : Activity
{
    protected override void OnCreate(Bundle? savedInstanceState)
    {
        base.OnCreate(savedInstanceState);
        string? game = Intent?.GetStringExtra(MainActivity.PlayExtra);
        // Otherwise Android has already brought forward what was open, with this on top of it.
        if (IsTaskRoot || game is not null)
        {
            var library = new Intent(this, typeof(MainActivity)).AddFlags(ActivityFlags.ClearTop | ActivityFlags.SingleTop);
            if (game is not null) library.PutExtra(MainActivity.PlayExtra, game);
            StartActivity(library);
        }
        Finish();
    }
}
