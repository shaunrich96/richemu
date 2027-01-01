using RichEmu.Core.Storage;
using RichEmu.Tests.Engines;

namespace RichEmu.Tests.Storage;

public sealed class SaveStoreTests : IDisposable
{
    private readonly TempFolder _folder = new();
    private readonly SaveStore _store;
    public SaveStoreTests() => _store = new SaveStore(_folder.Path);
    public void Dispose() => _folder.Dispose();

    [Fact]
    public void Reads_back_what_was_written_per_game()
    {
        _store.Write("one", [1, 2, 3]);
        _store.Write("two", [9]);
        Assert.Equal([1, 2, 3], _store.Read("one"));
        Assert.Equal([9], _store.Read("two"));
        Assert.Empty(_store.Read("three"));
    }

    [Fact]
    public void A_write_that_dies_halfway_leaves_the_old_save()
    {
        _store.Write("game", [1, 2, 3]);
        string path = _store.SavePath("game");
        Assert.Throws<IOException>(() => AtomicFile.Write(path, stream => { stream.WriteByte(7); throw new IOException("power cut"); }));
        Assert.Equal([1, 2, 3], _store.Read("game"));
        _store.Write("game", [4]);
        Assert.Equal([4], _store.Read("game"));
        Assert.Single(Directory.GetFiles(Path.GetDirectoryName(path)!));
    }

    [Fact]
    public void Flushes_a_change_within_five_seconds_and_only_when_changed()
    {
        byte[] memory = [0];
        int writes = 0;
        var saver = new AutoSaver(() => memory, data => { writes++; _store.Write("game", data); }, memory);
        for (int s = 0; s <= 10; s++) saver.Tick(TimeSpan.FromSeconds(s));
        Assert.Equal(0, writes);
        memory = [5];
        for (double s = 10; s <= 15; s += 0.1) saver.Tick(TimeSpan.FromSeconds(s));
        Assert.Equal([5], _store.Read("game"));
        Assert.Equal(1, writes);
        memory = [6];
        saver.Flush();
        Assert.Equal([6], _store.Read("game"));
    }

    [Fact]
    public void A_failed_write_is_reported_and_tried_again()
    {
        byte[] memory = [1];
        bool locked = true;
        var saver = new AutoSaver(() => memory, data => { if (locked) throw new IOException("in use"); _store.Write("game", data); }, []);
        saver.Tick(TimeSpan.FromSeconds(3));
        Assert.Contains("in use", saver.Problem);
        Assert.False(saver.Flush());
        locked = false;
        saver.Tick(TimeSpan.FromSeconds(6));
        Assert.Null(saver.Problem);
        Assert.Equal([1], _store.Read("game"));
    }

    [Fact]
    public void Keeps_ten_state_slots_with_pictures_and_times()
    {
        for (int slot = 0; slot < 10; slot++) _store.WriteState("game", slot, [(byte)slot], [1, 2]);
        Assert.Equal([7], _store.ReadState("game", 7));
        Assert.Null(_store.ReadState("other", 0));
        Assert.Equal(10, _store.States("game").Count(s => s is not null));
        Assert.Throws<ArgumentOutOfRangeException>(() => _store.WriteState("game", 10, [1], []));
    }

    [Theory, InlineData("../evil"), InlineData("a/b"), InlineData("")]
    public void Refuses_ids_that_are_not_plain_names(string id) =>
        Assert.Throws<ArgumentException>(() => _store.Write(id, [1]));
}
