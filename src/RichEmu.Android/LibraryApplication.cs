using Android.App;
using Android.Runtime;
using Avalonia.Android;

namespace RichEmu.App;

/// <summary>Created first in each of the app's processes: the library's, and the one a game runs in.</summary>
[Application(Label = "RichEMU", Icon = "@mipmap/icon", RoundIcon = "@mipmap/icon", Theme = "@style/RichEmu", AllowBackup = false)]
public class LibraryApplication(IntPtr handle, JniHandleOwnership owner) : AvaloniaAndroidApplication<LibraryApp>(handle, owner)
{
    public override void OnCreate()
    {
        Phone.Prepare(this);
        // A game draws by itself and has no use for the library's user interface.
        if (ProcessName?.EndsWith(GameActivity.ProcessName) == true) return;
        base.OnCreate();
    }
}
