using System.Text.Json;
using RichEmu.Core;

namespace RichEmu.Coop;

/// <summary>Which consoles can be shared between devices, and by how many people.</summary>
public static class CoopGames
{
    public static int Players(SystemId system) => system switch { SystemId.Nes or SystemId.Snes or SystemId.Genesis => 2, SystemId.N64 => 4, _ => 1 };
    public static bool Supports(SystemId system) => Players(system) > 1;
}

/// <summary>Settings that change how the console itself behaves. Every device has to use the host's.</summary>
public sealed record CoopOptions(int N64Scale, bool SnesAccurate, bool GenesisSixButtons);

public sealed record CoopGuest(int Player, string Address, int Port);

/// <summary>What the library hands to the game's own process when people play together.</summary>
/// <param name="Player">This device's player, counting from 0. The host is always 0.</param>
/// <param name="Names">Everyone's name, in player order.</param>
/// <param name="Port">The port this device uses for the game.</param>
/// <param name="Host">Where the host is; empty on the host itself.</param>
public sealed record CoopStart(int Player, string[] Names, string Token, int Port, CoopOptions Options, string Host = "", int HostPort = 0, CoopGuest[]? Guests = null)
{
    public bool IsHost => Player == 0;

    public string ToArgument() => Convert.ToBase64String(JsonSerializer.SerializeToUtf8Bytes(this));

    public static CoopStart? FromArgument(string? text)
    {
        try { return text is null ? null : JsonSerializer.Deserialize<CoopStart>(Convert.FromBase64String(text)); }
        catch (Exception e) when (e is FormatException or JsonException) { return null; }
    }
}
