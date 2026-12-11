using System.IO;
using System.Linq;

// P8 package X (wording-only fixes of plainly false in-game lines outside the Guide): the lines reworded here, read from their
// source files, so a later edit cannot bring the false words back. Texts left as they are: the Guide's, the campaign.json
// guide lines, the misleading-but-true ones; the Guide itself is not touched.
internal static class PublicTextsTests
{
    private static string Repo => Path.GetFullPath(Path.Combine(Path.GetDirectoryName(TestPaths.Campaign("east_asia_1985")), "..", "..", ".."));

    private static string Source(params string[] path) => File.ReadAllText(Path.Combine(new[] { Repo }.Concat(path).ToArray()));

    // EMCON Full's tooltips (a group's MISSION menu, Options' standing order) said "enemy ESM hears it/them from half as far again beyond".
    // No enemy ESM listens on the campaign map (the AI's side has no ESM set: EsmEmconTests.TheAiSideGetsNoEsmDatums), so that clause is
    // gone and the rest of each line stays word for word.
    public static void TheEmconFullTipsPromiseNoEnemyEsm()
    {
        string menu = Source("src", "UI", "Map", "OrdersMenu.cs");
        string options = Source("src", "UI", "Strategy", "OptionsViewModel.cs");
        Assert.True(!menu.Contains("enemy ESM hears it from half as far again"), "the MISSION menu's Full tip still promises an enemy ESM");
        Assert.True(!options.Contains("enemy ESM hears them from half as far again"), "Options' Full tip still promises an enemy ESM");
        Assert.True(menu.Contains("\"Radars on on the campaign map: it sees as far as its radars reach. Battles, played or auto-resolved, choose their own emissions.\""),
                    "the MISSION menu's Full tip, the rest of its words kept");
        Assert.True(options.Contains("\"Your groups' radars on on the campaign map: they see as far as their radars reach. Battles choose their own emissions\""),
                    "Options' Full tip, the rest of its words kept");
    }
}
