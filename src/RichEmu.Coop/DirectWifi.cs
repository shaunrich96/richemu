using System.Net;
using System.Reflection;

namespace RichEmu.Coop;

/// <summary>Finds and connects to nearby devices straight over the Wi-Fi hardware, with no router or shared network.</summary>
public interface IDirectWifi : IDisposable
{
    /// <summary>Why this can't be used right now, written for the player; null if it can.</summary>
    string? Problem { get; }
    event Action? Changed;

    /// <summary>Host: announces a game. "allow" asks the player about a device that wants to connect.</summary>
    void Announce(byte[] beacon, Func<string, Task<bool>> allow);
    /// <summary>Guest: listens for announcements. The second value is null when one can no longer be heard.</summary>
    void Look(Action<string, byte[]?> heard);
    /// <summary>Guest: connects to a device that was heard, and returns its address. Call it from the window's thread.</summary>
    Task<IPAddress> ConnectAsync(string device);
}

public static class DirectWifi
{
    /// <summary>Windows only. The part that talks to Windows is kept in its own folder, because it needs Windows' own libraries to be built.</summary>
    public static IDirectWifi? Create()
    {
        string file = Path.Combine(AppContext.BaseDirectory, "wifi", "RichEmu.WifiDirect.dll");
        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 19041) || !File.Exists(file)) return null;
        try { return (IDirectWifi?)Activator.CreateInstance(Assembly.LoadFrom(file).GetType("RichEmu.WifiDirect.WindowsDirectWifi", throwOnError: true)!); }
        catch (Exception e) // playing over a network still works
        {
            if (Environment.GetEnvironmentVariable("RICHEMU_LOG") is not null) Console.Error.WriteLine(e);
            return null;
        }
    }
}
