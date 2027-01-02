using System.IO.Compression;
using System.Security.Cryptography;
using Android.Content;
using Android.Security.Keystore;
using Java.Security;
using Javax.Crypto;
using Javax.Crypto.Spec;
using RichEmu.Achievements;
using RichEmu.Native;

namespace RichEmu.App;

/// <summary>Tells the shared code where things are on Android.</summary>
public static class Phone
{
    private static string _files = "", _unpacked = "";
    private static Context _context = null!;

    public static void Prepare(Context context)
    {
        _context = context;
        _files = context.FilesDir!.AbsolutePath;
        _unpacked = Path.Combine(_files, "engine-data");
        Environment.SetEnvironmentVariable("RICHEMU_HOME", Path.Combine(_files, "RichEMU"));
        // Automated checks leave their instructions here. Nothing but the app itself can write in this folder.
        string checks = Path.Combine(_files, "checks.env");
        if (File.Exists(checks))
            foreach (string line in File.ReadAllLines(checks))
                if (line.Split('=', 2) is [var name, var value]) Environment.SetEnvironmentVariable(name, value);
        CoreFactory.EngineFolder = context.ApplicationInfo!.NativeLibraryDir!;
        CoreFactory.ResourceFolder = Path.Combine(_unpacked, "resources");
        AccountStore.Vault = (Protect, Unprotect);
    }

    // ---- the engines' data

    private static Task? _unpacking;

    /// <summary>Unpacks the engines' data the first time a version of the app is used.</summary>
    public static Task UnpackAsync() => _unpacking ??= Task.Run(() =>
    {
        string mark = Path.Combine(_unpacked, "version"), version = _context.PackageManager!.GetPackageInfo(_context.PackageName!, 0)!.LastUpdateTime.ToString();
        if (File.Exists(mark) && File.ReadAllText(mark) == version) return;
        if (Directory.Exists(_unpacked)) Directory.Delete(_unpacked, true);
        Directory.CreateDirectory(_unpacked);
        using (var packed = _context.Assets!.Open("resources.zip"))
        using (var whole = new MemoryStream())
        {
            packed.CopyTo(whole); // the app's own files can't be read out of order, which this needs
            new ZipArchive(whole).ExtractToDirectory(_unpacked);
        }
        File.WriteAllText(mark, version);
    });

    public static string Licenses => Path.Combine(_unpacked, "licenses");

    // ---- the RetroAchievements login, encrypted with a key that never leaves the phone's own key store

    private static IKey Key()
    {
        var store = KeyStore.GetInstance("AndroidKeyStore")!;
        store.Load(null);
        if (store.GetKey("account", null) is { } key) return key;
        var maker = KeyGenerator.GetInstance("AES", "AndroidKeyStore")!;
        maker.Init(new KeyGenParameterSpec.Builder("account", KeyStorePurpose.Encrypt | KeyStorePurpose.Decrypt).SetBlockModes("GCM")!.SetEncryptionPaddings("NoPadding")!.Build());
        return maker.GenerateKey()!;
    }

    private static byte[] Protect(byte[] plain)
    {
        var cipher = Cipher.GetInstance("AES/GCM/NoPadding")!;
        cipher.Init(Javax.Crypto.CipherMode.EncryptMode, Key());
        byte[] start = cipher.GetIV()!;
        return [(byte)start.Length, .. start, .. cipher.DoFinal(plain)!];
    }

    private static byte[] Unprotect(byte[] hidden)
    {
        try
        {
            var cipher = Cipher.GetInstance("AES/GCM/NoPadding")!;
            cipher.Init(Javax.Crypto.CipherMode.DecryptMode, Key(), new GCMParameterSpec(128, hidden[1..(1 + hidden[0])]));
            return cipher.DoFinal(hidden[(1 + hidden[0])..])!;
        }
        catch (Exception e) when (e is Java.Lang.Exception or ArgumentException or IndexOutOfRangeException) { throw new CryptographicException("The saved login can't be read.", e); }
    }
}
