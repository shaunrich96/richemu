using System.Security.Cryptography;
using System.Text.Json;
using RichEmu.Core.Storage;

namespace RichEmu.Achievements;

public sealed record SavedAccount(string User, string Token);

/// <summary>Remembers the login token, never the password. Encrypted so only this Windows user, or RichEMU on this phone, can read it.</summary>
public sealed class AccountStore(string path)
{
    private static readonly byte[] Purpose = "RichEMU RetroAchievements"u8.ToArray();

    /// <summary>The system's own encryption, where it isn't Windows'. Set by the Android app.</summary>
    public static (Func<byte[], byte[]> Protect, Func<byte[], byte[]> Unprotect)? Vault { get; set; }

    /// <summary>Encryption comes from the system; without it nothing is written and the login lasts for one session.</summary>
    public static bool CanRemember => OperatingSystem.IsWindows() || Vault is not null;

    public void Save(SavedAccount account)
    {
        byte[] plain = JsonSerializer.SerializeToUtf8Bytes(account);
        if (Vault is { } vault) AtomicFile.Write(path, vault.Protect(plain));
        else if (OperatingSystem.IsWindows()) AtomicFile.Write(path, ProtectedData.Protect(plain, Purpose, DataProtectionScope.CurrentUser));
    }

    public SavedAccount? Load()
    {
        if (!CanRemember || !File.Exists(path)) return null;
        try
        {
            if (Vault is { } vault) return JsonSerializer.Deserialize<SavedAccount>(vault.Unprotect(File.ReadAllBytes(path)));
            if (!OperatingSystem.IsWindows()) return null;
            return JsonSerializer.Deserialize<SavedAccount>(ProtectedData.Unprotect(File.ReadAllBytes(path), Purpose, DataProtectionScope.CurrentUser));
        }
        catch (Exception e) when (e is CryptographicException or JsonException) { return null; }
    }

    public void Forget() => File.Delete(path);
}
