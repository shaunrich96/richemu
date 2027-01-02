using System.Buffers.Binary;
using RichEmu.Core;
using RichEmu.Library;

namespace RichEmu.Player;

/// <summary>The discs of the running game and which of them is in the console. Save states go through it, because each belongs to a disc.</summary>
public sealed class DiscTray
{
    private readonly IEmulatorCore _core;
    private readonly Disc _started;
    private readonly Func<Disc, string> _ready;

    /// <param name="discs">The game's discs in order; empty for games that aren't on a disc that can be changed.</param>
    /// <param name="started">The disc that the engine has loaded.</param>
    /// <param name="ready">Gives the file to play for a disc, which is another one if the disc is packed.</param>
    public DiscTray(IEmulatorCore core, IReadOnlyList<Disc> discs, string started, Func<Disc, string>? ready = null)
    {
        (_core, _ready) = (core, ready ?? (d => d.Path));
        var disc = discs.FirstOrDefault(d => d.Path == started) ?? new Disc(1, started, "");
        Discs = core.DiscsInside > 1 ? [.. Enumerable.Range(0, core.DiscsInside).Select(i => disc with { Number = i + 1, Inside = i })] : discs;
        Current = _started = Discs.FirstOrDefault(d => d.Path == started) ?? disc;
    }

    public IReadOnlyList<Disc> Discs { get; }
    public Disc Current { get; private set; }
    public bool CanChange => Discs.Count > 1;

    /// <summary>Changes the disc the way a person would, so the game notices.</summary>
    public void Insert(Disc disc) => Put(disc, openLid: true);

    private void Put(Disc disc, bool openLid)
    {
        if (disc == Current) return;
        _core.InsertDisc(_ready(disc), disc.Inside, openLid);
        Current = disc;
    }

    /// <summary>A save state file: a mark, the length of the engine's state, the disc's number if there are several, the state, and the progress of trophies.</summary>
    public byte[] SaveState(byte[] progress)
    {
        byte[] game = _core.SaveState(), length = BitConverter.GetBytes(game.Length);
        return CanChange ? [.. "RST2"u8, .. length, .. BitConverter.GetBytes(Current.Number), .. game, .. progress] : [.. "RST1"u8, .. length, .. game, .. progress];
    }

    /// <summary>Goes back to a save state, with the disc that was in the console then. Returns the progress of trophies.</summary>
    public byte[] LoadState(byte[]? file)
    {
        bool numbered = file is { Length: >= 12 } && file.AsSpan().StartsWith("RST2"u8);
        int start = numbered ? 12 : 8;
        if (file is null || file.Length < start || !numbered && !file.AsSpan().StartsWith("RST1"u8)) throw new EmulationException("This save state is damaged.");
        int length = BinaryPrimitives.ReadInt32LittleEndian(file.AsSpan(4));
        if (length < 0 || length > file.Length - start) throw new EmulationException("This save state is damaged.");
        int number = numbered ? BinaryPrimitives.ReadInt32LittleEndian(file.AsSpan(8)) : _started.Number;
        var disc = Discs.FirstOrDefault(d => d.Number == number) ?? (number == _started.Number ? _started : null)
            ?? throw new EmulationException($"This state was saved with disc {number} in the console, and RichEMU can't find that disc.");

        var before = Current;
        Put(disc, openLid: false); // the state knows what the game had noticed
        try { _core.LoadState(file.AsSpan(start, length)); }
        catch { Put(before, openLid: false); throw; }
        return file[(start + length)..];
    }
}
