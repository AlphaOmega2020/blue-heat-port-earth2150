using Earth2150.Formats;
using Xunit;

namespace Earth2150.Mission.Tests;

/// <summary>Finding the original game: the folder a player picks is resolved to the installation it belongs to.</summary>
public class GameInstallTests
{
    [Fact]
    public void Resolve_accepts_the_folder_its_wdfiles_and_a_parent_folder()
    {
        var dir = GameInstall.Find();
        Assert.NotNull(dir); // the other test classes need the installation too

        Assert.Equal(dir, GameInstall.Resolve(dir));
        Assert.Equal(dir, GameInstall.Resolve(dir + Path.DirectorySeparatorChar));
        Assert.Equal(dir, GameInstall.Resolve($"\"{dir}\""));
        Assert.Equal(dir, GameInstall.Resolve(Path.Combine(dir, "WDFiles")));
        Assert.Equal(dir, GameInstall.Resolve(Path.GetDirectoryName(dir)));
        Assert.Null(GameInstall.Resolve(Path.GetTempPath()));
        Assert.Null(GameInstall.Resolve(""));
        Assert.Null(GameInstall.Resolve(null));
    }

    [Fact]
    public void Prefers_the_folder_with_the_games_executable_but_takes_data_alone()
    {
        // A folder like a Steam library: two games of the trilogy side by side, only one of them Earth 2150.
        var library = Directory.CreateTempSubdirectory("bhp-install-").FullName;
        try
        {
            var other = Path.Combine(library, "Earth 2150 - The Moon Project");
            var ours = Path.Combine(library, "Earth 2150 - Escape from the Blue Planet");
            foreach (var game in new[] { other, ours })
            {
                Directory.CreateDirectory(Path.Combine(game, "WDFiles"));
                File.WriteAllText(Path.Combine(game, "WDFiles", "Meshes.wd"), "");
            }

            File.WriteAllText(Path.Combine(ours, "Earth2150.exe"), "");

            Assert.True(GameInstall.HasData(other));
            Assert.False(GameInstall.IsValid(other));
            Assert.True(GameInstall.IsValid(ours));
            Assert.Equal(ours, GameInstall.Resolve(library));
            Assert.Equal(ours, GameInstall.Resolve(ours));
            // The player's explicit choice is honoured even without the executable (a stripped data copy).
            Assert.Equal(other, GameInstall.Resolve(other));
            Assert.Equal(other, GameInstall.Find(other));
        }
        finally
        {
            Directory.Delete(library, recursive: true);
        }
    }
}
