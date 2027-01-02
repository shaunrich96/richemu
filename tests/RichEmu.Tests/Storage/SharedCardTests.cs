using System.Text;
using RichEmu.Core.Storage;
using RichEmu.Tests.Engines;

namespace RichEmu.Tests.Storage;

public sealed class SharedCardTests : IDisposable
{
    private readonly TempFolder _folder = new();
    private readonly SaveStore _store;
    public SharedCardTests() => _store = new SaveStore(_folder.Path);
    public void Dispose() => _folder.Dispose();

    /// <summary>A PlayStation memory card with the given saves; each block is filled with the save's mark.</summary>
    private static byte[] Card(params (string Name, int Blocks, byte Mark)[] saves)
    {
        var card = new byte[MemoryCard.Size];
        "MC"u8.CopyTo(card);
        for (int i = 1; i < 16; i++) { card[i * 128] = 0xA0; card[i * 128 + 8] = card[i * 128 + 9] = 0xFF; }
        int next = 1;
        foreach (var (name, blocks, mark) in saves)
            for (int part = 0; part < blocks; part++, next++)
            {
                var entry = card.AsSpan(next * 128, 128);
                entry[0] = (byte)(part == 0 ? 0x51 : part == blocks - 1 ? 0x53 : 0x52);
                if (part == 0) { BitConverter.TryWriteBytes(entry[4..], blocks * 8192); Encoding.ASCII.GetBytes(name).CopyTo(entry[10..]); }
                BitConverter.TryWriteBytes(entry[8..], (ushort)(part == blocks - 1 ? 0xFFFF : next));
                card.AsSpan(next * 8192, 8192).Fill((byte)(mark + part));
            }
        for (int i = 0; i < 16; i++) { byte sum = 0; for (int at = 0; at < 127; at++) sum ^= card[i * 128 + at]; card[i * 128 + 127] = sum; }
        return card;
    }

    /// <summary>Reads a card the way a console does: every save with the marks of its blocks in order.</summary>
    private static string Saves(byte[] card)
    {
        var found = new List<string>();
        for (int i = 0; i < 16; i++) { byte sum = 0; for (int at = 0; at < 128; at++) sum ^= card[i * 128 + at]; Assert.Equal(0, sum); }
        for (int i = 1; i < 16; i++)
        {
            if (card[i * 128] != 0x51) continue;
            string marks = "";
            int count = 0;
            for (int block = i; ; block = BitConverter.ToUInt16(card, block * 128 + 8) + 1, count++)
            {
                marks += (char)card[block * 8192 + 8191];
                if (BitConverter.ToUInt16(card, block * 128 + 8) == 0xFFFF) break;
            }
            Assert.Equal((count + 1) * 8192, BitConverter.ToInt32(card, i * 128 + 4));
            found.Add(Encoding.ASCII.GetString(card, i * 128 + 10, 20).TrimEnd('\0') + "=" + marks);
        }
        return string.Join(" ", found.Order());
    }

    private static byte[] Full(byte mark) => Card([.. Enumerable.Range(0, 15).Select(i => ($"{(char)mark}{i:00}", 1, mark))]);

    [Fact]
    public void Joining_cards_keeps_the_saves_of_both()
    {
        var joined = MemoryCard.Join(Card(("ONE", 1, (byte)'a'), ("TWO", 3, (byte)'f')), Card(("THREE", 2, (byte)'p'), ("FOUR", 1, (byte)'z')), false);
        Assert.Equal("FOUR=z ONE=a THREE=pq TWO=fgh", Saves(joined!));
    }

    [Theory, InlineData(false, "GAME=ab"), InlineData(true, "GAME=xyz")]
    public void The_newer_of_two_saves_with_one_name_is_kept(bool otherIsNewer, string expected) =>
        Assert.Equal(expected, Saves(MemoryCard.Join(Card(("GAME", 2, (byte)'a')), Card(("GAME", 3, (byte)'x')), otherIsNewer)!));

    [Fact]
    public void Cards_that_do_not_fit_together_or_are_damaged_are_not_joined()
    {
        Assert.Null(MemoryCard.Join(Full((byte)'a'), Card(("ONE", 1, (byte)'x')), true));
        Assert.Equal(Saves(Full((byte)'a')), Saves(MemoryCard.Join(Full((byte)'a'), Full((byte)'a'), true)!));
        Assert.Null(MemoryCard.Join(Card(), new byte[MemoryCard.Size], true));
        Assert.Null(MemoryCard.Join(new byte[MemoryCard.Size], Card(), true));
        Assert.Null(MemoryCard.Join(Card(), [1, 2, 3], true));
        var loop = Card(("ONE", 2, (byte)'a'));
        loop[2 * 128 + 8] = 0; loop[2 * 128 + 9] = 0; // the second block says that the first one follows
        Assert.Null(MemoryCard.Join(Card(), loop, true));
    }

    [Fact]
    public void Discs_get_one_card_with_the_saves_from_before_and_the_old_cards_are_kept()
    {
        byte[] one = Card(("ONE", 1, (byte)'a')), two = Card(("TWO", 1, (byte)'b'));
        _store.Write("disc1", one);
        _store.Write("disc2", two);
        Assert.Empty(_store.JoinCards(["disc1", "disc2", "disc3"]));
        Assert.Equal("disc1", _store.CardOwner(["disc1", "disc2", "disc3"]));
        Assert.Equal("ONE=a TWO=b", Saves(_store.Read("disc1")));
        foreach (var (id, card) in new[] { ("disc1", one), ("disc2", two) })
            Assert.Equal(card, File.ReadAllBytes(Path.Combine(_folder.Path, id, "battery-before-sharing.sav")));
        Assert.Empty(_store.Read("disc2"));
    }

    [Fact]
    public void The_shared_card_is_found_when_only_one_disc_is_left_or_an_earlier_one_is_added()
    {
        _store.Write("disc2", Card(("TWO", 1, (byte)'b')));
        _store.JoinCards(["disc2", "disc3"]);
        Assert.Equal("disc2", _store.CardOwner(["disc3"]));
        _store.Write("disc1", Card(("ONE", 1, (byte)'a')));
        _store.JoinCards(["disc1", "disc2", "disc3"]);
        string owner = _store.CardOwner(["disc1", "disc2", "disc3"]);
        foreach (string id in new[] { "disc1", "disc2", "disc3" }) Assert.Equal(owner, _store.CardOwner([id]));
        Assert.Equal("ONE=a TWO=b", Saves(_store.Read(owner)));
    }

    [Fact]
    public void Joining_again_changes_nothing()
    {
        _store.Write("disc2", Card(("TWO", 1, (byte)'b')));
        _store.JoinCards(["disc1", "disc2"]);
        byte[] played = Card(("NEW", 1, (byte)'c'));
        _store.Write("disc1", played);
        _store.JoinCards(["disc1", "disc2"]);
        Assert.Equal(played, _store.Read("disc1"));
    }

    [Fact]
    public void A_card_that_does_not_fit_stays_where_it_is_and_is_added_later()
    {
        byte[] two = Card(("TWO", 1, (byte)'b'));
        _store.Write("disc1", Full((byte)'a'));
        _store.Write("disc2", two);
        Assert.Equal(["disc2"], _store.JoinCards(["disc1", "disc2"]));
        Assert.Equal(two, _store.Read("disc2"));
        _store.Write("disc1", Card(("ONE", 1, (byte)'a')));
        Assert.Empty(_store.JoinCards(["disc1", "disc2"]));
        Assert.Equal("ONE=a TWO=b", Saves(_store.Read("disc1")));
    }

    [Fact]
    public void A_game_on_one_disc_is_left_alone()
    {
        _store.Write("game", [1, 2, 3]);
        Assert.Empty(_store.JoinCards(["game"]));
        Assert.Equal("game", _store.CardOwner(["game"]));
        Assert.Equal([Path.Combine(_folder.Path, "game", "battery.sav")], Directory.GetFiles(_folder.Path, "*", SearchOption.AllDirectories));
    }
}
