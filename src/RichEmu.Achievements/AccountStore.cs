using System.Security.Cryptography;
using System.Text.Json;
using RichEmu.Core.Storage;

namespace RichEmu.Achievements;

public sealed record SavedAccount(string User, string Token);

/// <summary>Remembers the login token, never the password. Encrypted so only this Windows user can read it.</summary>
public sealed class AccountStore(string path)
{
    private static readonly byte[] Purpose = "RichEMU RetroAchievements"u8.ToArray();

    /// <summary>Encryption comes from Windows; elsewhere nothing is written and the login lasts for one session.</summary>
    public static bool CanRemember => OperatingSystem.IsWindows();

    public void Save(SavedAccount account)
    {
        if (!OperatingSystem.IsWindows()) return;
        AtomicFile.Write(path, ProtectedData.Protect(JsonSerializer.SerializeToUtf8Bytes(account), Purpose, DataProtectionScope.CurrentUser));
    }

    public SavedAccount? Load()
    {
        if (!OperatingSystem.IsWindows() || !File.Exists(path)) return null;
        try
        {
            return JsonSerializer.Deserialize<SavedAccount>(ProtectedData.Unprotect(File.ReadAllBytes(path), Purpose, DataProtectionScope.CurrentUser));
        }
        catch (Exception e) when (e is CryptographicException or JsonException) { return null; }
    }

    public void Forget() => File.Delete(path);
}
