using System.Buffers.Binary;

namespace RichEmu.Core.Storage;

/// <summary>
/// A PlayStation memory card: 16 blocks of 8 KB. The first holds a list with one 128-byte entry for each of the other 15,
/// which are where saves live. A save can take several blocks; each of their entries names the next one.
/// </summary>
public static class MemoryCard
{
    public const int Size = 128 << 10;
    private const int Block = 8192, Entry = 128, Blocks = 15;
    private const byte First = 0x51, Middle = 0x52, Last = 0x53, Free = 0xA0;
    private const int End = 0xFFFF;

    /// <summary>A copy of the card with the other card's saves added. Null if they don't all fit, or if either card can't be read.</summary>
    /// <param name="otherIsNewer">Whose save to keep when both have one with the same name.</param>
    public static byte[]? Join(byte[] card, byte[] other, bool otherIsNewer)
    {
        if (Saves(other) is not { } added || Saves(card) is null) return null;
        byte[] joined = [.. card];
        foreach (var (name, blocks) in added)
        {
            var old = Saves(joined)!.FirstOrDefault(s => s.Name == name);
            if (old.Blocks is not null)
            {
                if (!otherIsNewer || Contents(joined, old.Blocks).AsSpan().SequenceEqual(Contents(other, blocks))) continue;
                foreach (int block in old.Blocks) Clear(joined, block);
            }
            int[] room = [.. Enumerable.Range(1, Blocks).Where(b => (joined[b * Entry] & 0xF0) == Free).Take(blocks.Length)];
            if (room.Length < blocks.Length) return null;
            for (int i = 0; i < room.Length; i++)
            {
                other.AsSpan(blocks[i] * Block, Block).CopyTo(joined.AsSpan(room[i] * Block));
                var entry = joined.AsSpan(room[i] * Entry, Entry);
                other.AsSpan(blocks[i] * Entry, Entry).CopyTo(entry);
                BinaryPrimitives.WriteUInt16LittleEndian(entry[8..], (ushort)(i + 1 < room.Length ? room[i + 1] - 1 : End)); // counted from 0
                Seal(entry);
            }
        }
        return joined;
    }

    /// <summary>Every save with the blocks it takes, in order. Null if this is not a card in good order.</summary>
    private static List<(string Name, int[] Blocks)>? Saves(byte[] card)
    {
        if (card.Length != Size || card[0] != 'M' || card[1] != 'C') return null;
        var saves = new List<(string, int[])>();
        var taken = new HashSet<int>();
        for (int first = 1; first <= Blocks; first++)
        {
            if (card[first * Entry] != First) continue;
            var blocks = new List<int>();
            for (int block = first; ;)
            {
                if (block > Blocks || !taken.Add(block) || block != first && card[block * Entry] is not (Middle or Last)) return null;
                blocks.Add(block);
                int next = BinaryPrimitives.ReadUInt16LittleEndian(card.AsSpan(block * Entry + 8));
                if (next == End) break;
                block = next + 1;
            }
            var name = card.AsSpan(first * Entry + 10, 20);
            int end = name.IndexOf((byte)0);
            saves.Add((Convert.ToHexString(end < 0 ? name : name[..end]), [.. blocks]));
        }
        return saves;
    }

    private static byte[] Contents(byte[] card, int[] blocks) => [.. blocks.SelectMany(b => card.Skip(b * Block).Take(Block))];

    private static void Clear(byte[] card, int block)
    {
        var entry = card.AsSpan(block * Entry, Entry);
        entry.Clear();
        entry[0] = Free;
        BinaryPrimitives.WriteUInt16LittleEndian(entry[8..], End);
        Seal(entry);
    }

    private static void Seal(Span<byte> entry)
    {
        byte sum = 0;
        foreach (byte value in entry[..^1]) sum ^= value;
        entry[^1] = sum;
    }
}
