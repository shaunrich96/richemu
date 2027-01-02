using System.Text;
using RichEmu.Core;
using RichEmu.Library;
using RichEmu.Tests.Engines;

namespace RichEmu.Tests.Library;

public sealed class DiscSetTests : IDisposable
{
    private readonly TempFolder _folder = new();
    public void Dispose() => _folder.Dispose();

    /// <summary>The test game with another serial number.</summary>
    internal static byte[] Disc(string serial)
    {
        byte[] data = [.. TestRom.For(SystemId.Ps1).Data], from = Encoding.ASCII.GetBytes("RICH_000.01"), to = Encoding.ASCII.GetBytes($"{serial[..4]}_{serial[4..7]}.{serial[7..]}");
        for (int at; (at = data.AsSpan().IndexOf(from)) >= 0;) { if (from.SequenceEqual(to)) break; to.CopyTo(data, at); }
        return data;
    }

    private string Put(string name, string serial)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(_folder.Path, name))!);
        return Path.GetFullPath(_folder.File(name, Disc(serial))); // Windows has its own way to separate folders
    }

    private static IReadOnlyList<Disc> Find(string path, params Game[] library) => DiscSet.Find(path, RomIdentifier.Identify(path)!.Id, library);
    private static Game InLibrary(string path, string databaseName) =>
        new() { Id = RomIdentifier.Identify(path)!.Id, System = SystemId.Ps1, Path = path, Title = "", DatabaseName = databaseName };

    [Theory]
    [InlineData("Some Game (USA) (Disc 1).bin", "Some Game (USA) (Disc 2).bin")]
    [InlineData("Some Game (USA) (Disc 1) (GDI).bin", "Some Game (USA) (Disc 2) (NOD).bin")]
    [InlineData("Some Game (Disc 1 of 2)(US)[SLUS-00001].bin", "Some Game (Disc 2 of 2)(US)[SLUS-00002].bin")]
    [InlineData("some_game_cd1.bin", "some_game_cd2.bin")]
    [InlineData("Some Game - Disk 1.bin", "Some Game - Disk 2.bin")]
    [InlineData("Some Game (Disc 1)/game.bin", "Some Game (Disc 2)/game.bin")]
    [InlineData("Some Game/Disc 1.bin", "Some Game/Disc 2.bin")]
    public void Discs_of_one_game_are_found_by_their_file_names(string first, string second)
    {
        string one = Put(first, "SLUS00001"), two = Put(second, "SLUS00002");
        Put("Another Game (USA) (Disc 2).bin", "SLUS00003");
        Disc[] both = [new(1, one, "ps1-slus00001"), new(2, two, "ps1-slus00002")];
        Assert.Equal(both, Find(one));
        Assert.Equal(both, Find(two));
    }

    [Fact]
    public void Discs_in_other_folders_are_found_through_the_library()
    {
        string one = Put("a/ffa.bin", "SLUS00001"), two = Put("b/ffb.bin", "SLUS00002"), other = Put("b/other.bin", "SLUS00003");
        Game[] library = [InLibrary(one, "Some Game (USA) (Disc 1)"), InLibrary(two, "Some Game (USA) (Disc 2)"), InLibrary(other, "Some Game II (USA) (Disc 2)")];
        Assert.Equal([1, 2], Find(two, library).Select(d => d.Number));
        Assert.Equal([one, two], Find(one, library).Select(d => d.Path));
    }

    [Fact]
    public void Discs_with_the_same_serial_number_are_still_told_apart()
    {
        string one = Put("Some Game (Disc 1).bin", "SLPS00001"), two = Put("Some Game (Disc 2).bin", "SLPS00001");
        Assert.Equal([one, two], Find(one).Select(d => d.Path));
    }

    [Theory]
    [InlineData("Some Game (USA).bin", "Some Game 2 (USA).bin", "SLUS00002")]
    [InlineData("Some Game (France) (Disc 1).bin", "Some Game (Germany) (Disc 2).bin", "SLES00002")]
    [InlineData("Some Game (Disc 1).bin", "Some Game (Disc 2).bin", "SLES00002")] // from another region
    [InlineData("Magazine Demo Disc 1.bin", "Magazine Demo Disc 2.bin", "SLUS00002")]
    [InlineData("Some Discworld 1.bin", "Some Discworld 2.bin", "SLUS00002")]
    public void Different_games_are_kept_apart(string first, string second, string serial)
    {
        string one = Put(first, first.Contains("France") ? "SLES00001" : "SLUS00001");
        Put(second, serial);
        Assert.Equal([one], Find(one).Select(d => d.Path));
    }

    [Fact]
    public void One_file_is_chosen_when_a_disc_is_there_twice()
    {
        string one = Put("Some Game (Disc 1) (Rev 1).bin", "SLUS00001");
        Put("Some Game (Disc 1).bin", "SLUS00001");
        Put("Some Game (Disc 2).bin", "SLUS00002");
        string two = Put("Some Game (Disc 2) (Rev 1).bin", "SLUS00002");
        Assert.Equal([one, two], Find(one).Select(d => d.Path));
    }

    [Fact]
    public void A_file_that_is_no_game_is_not_a_disc()
    {
        string one = Put("Some Game (Disc 1).bin", "SLUS00001");
        _folder.File("Some Game (Disc 2).bin", new byte[5000]);
        _folder.File("Some Game (Disc 3).txt", [1]);
        Assert.Equal([one], Find(one).Select(d => d.Path));
    }
}
