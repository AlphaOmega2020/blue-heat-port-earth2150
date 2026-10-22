using Earth2150.AI;
using Earth2150.Formats;
using Earth2150.Formats.Par;
using Earth2150.Formats.Text;
using Earth2150.Formats.Wd;
using Earth2150.Simulation;
using Xunit;
using Xunit.Abstractions;

namespace Earth2150.Mission.Tests;

/// <summary>
/// The campaign difficulty reaches the computer players: missions call LoadScript with the original's computer-player
/// script of the chosen difficulty (single\singleEasy, singleMedium, singleHard), which the native AI maps onto its
/// Easy, Normal and Hard profiles (game/src/AI/AiProfile.cs, linked into this project; AiPlayer.ApplyScriptLevel).
/// </summary>
public class AiLevelTests(ITestOutputHelper output)
{
    private sealed record Install(GameFileSystem Fs, ParDatabase Rules, MissionCatalog Catalog, LanguageFile Language);

    private static readonly Lazy<Install?> Game = new(() =>
    {
        var dir = GameInstall.Find();
        if (dir == null)
            return null;
        var fs = GameFileSystem.Mount(dir);
        return new Install(fs, ParDatabase.Load(fs), MissionCatalog.Build(fs), LanguageFile.Load(fs));
    });

    [Theory]
    [InlineData("single\\singleEasy", AiDifficulty.Easy)]
    [InlineData("single\\singleMedium", AiDifficulty.Normal)]
    [InlineData("single\\singleHard", AiDifficulty.Hard)]
    [InlineData("SINGLE/SINGLEHARD.eco", AiDifficulty.Hard)]
    [InlineData("aiplayers\\Easy.eco", AiDifficulty.Easy)]
    [InlineData("medium", AiDifficulty.Normal)]
    [InlineData("hard", AiDifficulty.Hard)]
    [InlineData("Expert", AiDifficulty.Expert)]
    public void Original_ai_scripts_map_to_levels(string script, AiDifficulty level) => Assert.Equal(level, AiProfile.ForScript(script));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("single")]
    [InlineData("units\\Tank")]
    public void Other_scripts_leave_the_level(string? script) => Assert.Null(AiProfile.ForScript(script));

    [Fact]
    public void Campaign_missions_load_the_ai_script_of_the_chosen_difficulty()
    {
        var game = Game.Value;
        if (game == null)
        {
            output.WriteLine("SKIPPED: no Earth 2150 installation found (set EARTH2150_DIR).");
            return;
        }

        var missions = game.Catalog.Entries.Where(e => !e.IsBase && e.Flags > 0 && game.Fs.Exists($"Levels\\{e.LevelId}.mis"))
            .OrderBy(e => e.LevelId, StringComparer.Ordinal).ToList();
        var unmapped = new List<string>();
        int withScripts = 0, following = 0;
        foreach (var entry in missions)
        {
            // Player → level at campaign difficulty 0 (Leicht) and 2 (Schwer).
            var levels = new Dictionary<int, AiDifficulty?[]>();
            foreach (var difficulty in new[] { 0, 2 })
            {
                var (world, mission) = HeadlessLevel.Load(game.Fs, game.Rules, entry.LevelId);
                var runtime = MissionRuntime.Create(world, game.Fs, mission, entry.LevelId, new MissionContext
                {
                    Catalog = game.Catalog, Language = game.Language, Rules = game.Rules, Difficulty = difficulty,
                });
                for (var t = 0; t < 3 * SimWorld.TicksPerSecond && !runtime.Ended; t++)
                {
                    world.Step();
                    runtime.Tick();
                }

                foreach (var player in world.Scripting.Players.Where(p => p.Ai.Script != null))
                {
                    var level = AiProfile.ForScript(player.Ai.Script);
                    if (level == null)
                        unmapped.Add($"{entry.LevelId} difficulty {difficulty}: P{player.Player} loads '{player.Ai.Script}'");
                    if (!levels.TryGetValue(player.Player, out var pair))
                        levels[player.Player] = pair = new AiDifficulty?[2];
                    pair[difficulty / 2] = level;
                }
            }

            if (levels.Count == 0)
            {
                output.WriteLine($"{entry.LevelId}: no computer-player script");
                continue;
            }

            withScripts++;
            // Most enemies follow the campaign difficulty; some slots keep a fixed or opposite level (allies, set pieces).
            if (levels.Values.Any(l => l[0] == AiDifficulty.Easy && l[1] == AiDifficulty.Hard))
                following++;
            output.WriteLine($"{entry.LevelId}: " + string.Join("; ", levels.OrderBy(l => l.Key).Select(l => $"P{l.Key} {l.Value[0]?.ToString() ?? "-"} -> {l.Value[1]?.ToString() ?? "-"}")));
        }

        output.WriteLine($"{withScripts} of {missions.Count} missions load a computer-player script; in {following} an enemy goes from Easy to Hard with the campaign difficulty");
        Assert.Empty(unmapped);
        Assert.True(withScripts >= 60, $"only {withScripts} missions load a computer-player script");
        Assert.True(following >= withScripts - 3, $"only {following} of {withScripts} missions follow the campaign difficulty");
    }
}
