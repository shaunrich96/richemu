using System.Security.Cryptography;
using System.Text;
using RichEmu.Core;

namespace RichEmu.Coop;

/// <summary>What a device that is waiting for players tells everyone nearby. Small enough to travel inside a Wi-Fi Direct announcement.</summary>
/// <param name="Id">Different each time a game is offered.</param>
/// <param name="Game">See <see cref="GameKey"/>.</param>
/// <param name="Engine">See <see cref="EngineKey"/>.</param>
public sealed record Beacon(ulong Id, string HostName, string Title, SystemId System, ulong Game, ulong Engine, byte Players, byte MaxPlayers)
{
    private const byte Version = 1;
    private const int LongestName = 24, LongestTitle = 60;

    public byte[] ToBytes()
    {
        using var data = new MemoryStream();
        using var w = new BinaryWriter(data);
        w.Write(Version); w.Write(Id); w.Write(Cut(HostName, LongestName)); w.Write(Cut(Title, LongestTitle));
        w.Write((byte)System); w.Write(Game); w.Write(Engine); w.Write(Players); w.Write(MaxPlayers);
        return data.ToArray();
    }

    public static Beacon? Parse(byte[] bytes)
    {
        try
        {
            using var r = new BinaryReader(new MemoryStream(bytes));
            if (r.ReadByte() != Version) return null;
            return new(r.ReadUInt64(), Clean(r.ReadString()), Clean(r.ReadString()), (SystemId)r.ReadByte(), r.ReadUInt64(), r.ReadUInt64(), r.ReadByte(), r.ReadByte());
        }
        catch (Exception e) when (e is IOException or FormatException or ArgumentException) { return null; }
    }

    /// <summary>Shortens to a number of UTF-8 bytes without splitting a letter.</summary>
    internal static string Cut(string text, int bytes)
    {
        var kept = new StringBuilder();
        foreach (var rune in Clean(text).EnumerateRunes()) { if ((bytes -= rune.Utf8SequenceLength) < 0) break; kept.Append(rune); }
        return kept.ToString();
    }

    /// <summary>Names arrive from other devices and end up on screen.</summary>
    public static string Clean(string text) => new([.. text.Where(c => !char.IsControl(c)).Take(80)]);

    /// <summary>The same for everyone who has the same game file.</summary>
    public static ulong GameKey(string gameId) => BitConverter.ToUInt64(SHA256.HashData(Encoding.UTF8.GetBytes(gameId)));

    /// <summary>The same for everyone whose engine behaves exactly alike. Devices on different versions can play together as long as the engine didn't change.</summary>
    public static ulong EngineKey(string engineLibrary)
    {
        using var file = File.OpenRead(engineLibrary);
        return BitConverter.ToUInt64(SHA256.HashData(file)) + Protocol;
    }

    /// <summary>Goes up whenever the devices would no longer understand each other.</summary>
    private const ulong Protocol = 1;
}
