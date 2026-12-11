using System.IO;
using System.Linq;
using System.Reflection;
using DynamicCampaignMod;

// ((No user name left in the logs with a file path) The log's privacy cleaner (src/LogPrivacy.cs): the profile folder,
// slashes either way and case aside, reads %USERPROFILE% with the rest of the path kept; the name as a whole word anywhere %USERNAME%; a line
// without it unchanged, a longer word or folder holding the name untouched. Plugin.cs and ModLog.cs (they need the game's mod loader) read in
// their source: the mod's log is the wrapper, each call cleaned.
internal static class LogPrivacyTests
{
    private const string Profile = @"C:\Users\Jordan";
    private const string Name = "jordan";

    private static string Clean(string text) => LogPrivacy.Clean(text, Profile, Name);

    public static void TheProfileFolderReadsUserProfileEitherSlashAndCase()
    {
        string line = Clean(@"Saved to C:\Users\Jordan\AppData\LocalLow\Triassic Games\Sea Power\DynamicCampaignMod\saves\slot1.json.");
        Assert.True(line == @"Saved to %USERPROFILE%\AppData\LocalLow\Triassic Games\Sea Power\DynamicCampaignMod\saves\slot1.json.", $"backslashes: {line}");
        line = Clean("Portraits from c:/users/JORDAN/AppData/LocalLow/Triassic Games/Sea Power/DynamicCampaignMod/my-portraits");
        Assert.True(line == "Portraits from %USERPROFILE%/AppData/LocalLow/Triassic Games/Sea Power/DynamicCampaignMod/my-portraits", $"forward slashes, other case: {line}");
        line = Clean(@"Could not find a part of the path 'C:\\Users\\jordan\\AppData\\x.txt'. at C:/Users/jordan/x.cs:line 4");
        Assert.True(line == @"Could not find a part of the path '%USERPROFILE%\\AppData\\x.txt'. at %USERPROFILE%/x.cs:line 4", $"doubled backslashes, two in a line: {line}");
        line = Clean(@"The folder is C:\Users\Jordan.");
        Assert.True(line == "The folder is %USERPROFILE%.", $"the profile itself, ending a sentence: {line}");
    }

    public static void TheNameAsAPathSegmentReadsUserName()
    {
        string line = Clean(@"Loaded from D:\Backups\jordan\Sea Power\DynamicCampaignMod.dll and /home/Jordan/games");
        Assert.True(line == @"Loaded from D:\Backups\%USERNAME%\Sea Power\DynamicCampaignMod.dll and /home/%USERNAME%/games", $"the name as a segment: {line}");
        // (The profile's folder name counts too: a Microsoft account's folder is cut short, unlike the account name.)
        line = LogPrivacy.Clean(@"E:\jordan\saves", @"C:\Users\jordan", "jordanson");
        Assert.True(line == @"E:\%USERNAME%\saves", $"the profile's folder name as a segment: {line}");
    }

    public static void TextWithoutTheNameIsUnchanged()
    {
        const string plain = @"Campaign menu: 3 dynamic campaigns from 1 folder (F:\SteamLibrary\steamapps\common\Sea Power\Sea Power_Data\StreamingAssets\user\missions).";
        Assert.True(Clean(plain) == plain, "a line with no profile path or name");
        Assert.True(Clean("") == "" && Clean(null) == null, "empty and null");
        // (A longer folder or word holding the name is someone or something else: left alone.)
        const string longer = @"C:\Users\Jordanson\AppData and D:\jordanna\x, jordans";
        Assert.True(Clean(longer) == longer, $"no false hit on a longer word: {Clean(longer)}");
        // ((No backstop: the name is kept out of the logs entirely) The name as a word anywhere, in a path or not.)
        string anywhere = Clean(@"Report by Jordan: jordan said, F:\Mods\jordan-maps\a.txt (jordan).");
        Assert.True(anywhere == @"Report by %USERNAME%: %USERNAME% said, F:\Mods\%USERNAME%-maps\a.txt (%USERNAME%).", $"the name anywhere: {anywhere}");
        // (A generic account name, "User", isn't replaced as a bare segment: the game's own StreamingAssets\user stays readable; its profile still is.)
        string user = LogPrivacy.Clean(@"C:\Users\User\AppData\x and F:\Sea Power_Data\StreamingAssets\user\missions", @"C:\Users\User", "User");
        Assert.True(user == @"%USERPROFILE%\AppData\x and F:\Sea Power_Data\StreamingAssets\user\missions", $"a generic name: {user}");
        // (No profile or name known: nothing to take out.)
        Assert.True(LogPrivacy.Clean(@"C:\Users\Jordan\x", null, null) == @"C:\Users\Jordan\x", "nothing known");
        // (This machine's own profile, as the mod reads it, never left in.)
        string here = System.Environment.GetFolderPath(System.Environment.SpecialFolder.UserProfile);
        if (!string.IsNullOrEmpty(here))
            Assert.True(LogPrivacy.Clean(Path.Combine(here, "AppData", "x.txt")) == Path.Combine(LogPrivacy.ProfileMark, "AppData", "x.txt"), "this machine's profile");
    }

    public static void TheModsLogGoesThroughTheCleaner()
    {
        string repo = typeof(TestPaths).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>().First(m => m.Key == "RepoDir").Value;
        string plugin = File.ReadAllText(Path.Combine(repo, "src", "Plugin.cs"));
        string wrapper = File.ReadAllText(Path.Combine(repo, "src", "ModLog.cs"));
        Assert.True(plugin.Contains("internal static ModLog Log;") && plugin.Contains("Log = new ModLog(BepInEx.Logging.Logger.CreateLogSource(Name));")
                    && !plugin.Contains("ManualLogSource Log"), "Plugin.Log is the wrapper");
        foreach (string method in new[] { "LogInfo", "LogDebug", "LogMessage" })
            Assert.True(wrapper.Contains($"public void {method}(object data) => _source.{method}(Clean(data));"), $"ModLog.{method} cleans");
        // ((1.0.5) Errors and warnings by Log, which cleans before it writes and before the line is read for a game the mod was not built for
        // (GameMismatch, whose own line is cleaned too): nothing is written past the cleaner.)
        foreach (string level in new[] { "Warning", "Error", "Fatal" })
            Assert.True(wrapper.Contains($"public void Log{level}(object data) => Log(LogLevel.{level}, data);"), $"ModLog.Log{level} cleans, by Log");
        Assert.True(wrapper.Replace("\r\n", "\n").Contains("object line = Clean(data);\n            _source.Log(level, line);") && wrapper.Contains("_source.LogError(Clean(GameMismatch.LogLine()));")
                    && System.Text.RegularExpressions.Regex.Matches(wrapper, @"_source\.Log\w*\(").Count == 5, "Log cleans; nothing written past the cleaner");
        Assert.True(wrapper.Contains("LogPrivacy.Clean(data.ToString())") && wrapper.Contains("public event EventHandler<LogEventArgs> LogEvent"), "the cleaner, and LogEvent kept");
        string tests = File.ReadAllText(Path.Combine(repo, "src", "Game", "Battle", "AiTestBattles.cs"));
        Assert.True(tests.Contains("LogPrivacy.Clean(report.FileText(log))"), "the AI test report file cleaned");
    }
}
