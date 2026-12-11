using System.IO;
using System.Linq;
using System.Reflection;
using DynamicCampaignMod;

// ((1.0.5: mod 1.0.2 on a copy of the game that was not the Steam version's; "Part of the campaign map didn't
// come up. Missing: the drawing tools", his groups not on the map, nothing saying why) The game not being the one the mod was built for
// (src/GameMismatch.cs): told from the mod's own errors and warnings as ModLog writes them, said once in the log with what the game is, and
// told to the player in the campaign's error window. ModLog, Plugin, CampaignSession and CampaignUI (they need BepInEx and the game) read in
// their source.
internal static class GameMismatchTests
{
    // The lines of the player's log, as the mod wrote them.
    private const string DrawingTools = "Campaign screen, the drawing tools: System.MissingMethodException: Method not found: void SeapowerUI.ViewModels.MapDrawingLayer..ctor()\n"
                                        + "  at DynamicCampaignMod.UI.Map.DrawingTools.Attach () [0x00000] in <file>:248 ";
    private const string Symbol = "Submarine Patrol East: its map symbol could not be made; not shown on the map. System.MissingMethodException: Method not found: "
                                  + "System.ValueTuple`2<SeapowerUI.MapVisualPosture, Noesis.SolidColorBrush> SeaPower.CampaignMain.GetVisualPostureAndColour(SeapowerUI.ViewModels.MissionEditorViewModel/Side)\n"
                                  + "  at DynamicCampaignMod.Game.Mirror.MapMirror.Sync () [0x0021d] in <file>:97 ";
    private const string Globe = "Campaign screen, Globe map: System.TypeLoadException: Could not resolve type with token 010000e9 from typeref (expected class 'MapControl.MapTileLayer' "
                                 + "in assembly 'Seapower-Scripts, Version=0.0.0.0, Culture=neutral, PublicKeyToken=null')\n  at DynamicCampaignMod.UI.Map.GlobeMap.Apply () [0x000d2] in <file>:108 ";
    private const string Palette = "Unit symbols: the mod's colour table not given to its views (Method not found: System.ValueTuple`2<SeapowerUI.MapVisualPosture, Noesis.SolidColorBrush> "
                                   + "SeaPower.CampaignMain.GetVisualPostureAndColour(SeapowerUI.ViewModels.MissionEditorViewModel/Side)); its unit symbols may not show.";

    public static void AGameTheModWasNotBuiltForIsToldFromTheLog()
    {
        // His three errors, each thrown from the mod's own code, are signs, and each names what the game lacks (with Windows line ends too).
        Assert.True(GameMismatch.Is(DrawingTools) && GameMismatch.Is(Symbol) && GameMismatch.Is(Globe) && GameMismatch.Is(DrawingTools.Replace("\n", "\r\n")), "the player's lines");
        // His warning has the message alone: with no stack it can't be told whose code threw it, so it is no sign (the drawing tools' error
        // came before the campaign's window in his log).
        Assert.True(!GameMismatch.Is(Palette), "no stack: no sign");
        Assert.True(GameMismatch.What(DrawingTools) == "void SeapowerUI.ViewModels.MapDrawingLayer..ctor()", GameMismatch.What(DrawingTools));
        Assert.True(GameMismatch.What(Globe) == "MapControl.MapTileLayer", GameMismatch.What(Globe));
        Assert.True(GameMismatch.What(Symbol).StartsWith("System.ValueTuple`2<SeapowerUI.MapVisualPosture, Noesis.SolidColorBrush> SeaPower.CampaignMain.GetVisualPostureAndColour(")
                    && !GameMismatch.What(Symbol).Contains("\n") && GameMismatch.What(Symbol).Length <= 200, GameMismatch.What(Symbol));
        Assert.True(GameMismatch.Is("Options: System.MissingFieldException: Field not found: int SeaPower.Globals._x\n  at DynamicCampaignMod.UI.Options.Read () [0x00000]")
                    && GameMismatch.What("x: Field not found: int SeaPower.Globals._x.") == "int SeaPower.Globals._x", "a field");
        Assert.True(GameMismatch.Is("x: System.TypeLoadException: Could not load type 'SeaPower.Gone' from assembly 'Seapower-Scripts'.\n   at DynamicCampaignMod.Game.X.Y()")
                    && GameMismatch.What("Could not load type 'SeaPower.Gone' from assembly 'Seapower-Scripts'.") == "'SeaPower.Gone' from assembly 'Seapower-Scripts'", "a type, as .NET words it");
        // Wrapped in another exception: the frame under the sign is the inner one's.
        Assert.True(GameMismatch.Is("Campaign start, the map: System.Reflection.TargetInvocationException: Exception has been thrown by the target of an invocation. ---> "
                                    + "System.MissingMethodException: Method not found: void SeaPower.X.Y()\n  at DynamicCampaignMod.Game.Z.W () [0x00000]\n"
                                    + "   --- End of inner exception stack trace ---\n  at System.Reflection.MonoMethod.Invoke ()"), "an inner exception");

        // Another mod out of date on a game the mod supports: its patch fails inside a game method the mod calls, the mod
        // catches and logs it, and the first frame under the sign is not the mod's. No sign, however deep the mod's own frames are.
        Assert.True(!GameMismatch.Is("Campaign screen, Contact: System.MissingMethodException: Method not found: void SeaPower.X.Y()\n"
                                     + "  at (wrapper dynamic-method) SeaPower.CampaignMain.DMD<SeaPower.CampaignMain::LoadScenario>(SeaPower.CampaignMain)\n"
                                     + "  at DynamicCampaignMod.Game.Session.CampaignSession.Start () [0x00000]"), "another mod's patch under a game method the mod calls");
        Assert.True(!GameMismatch.Is("Campaign screen, Map names: System.TypeLoadException: Could not load type 'SeaPower.Gone'\n  at OtherMod.Patch.Prefix () [0x00000]\n"
                                     + "  at DynamicCampaignMod.UI.Map.MapNames.Frame () [0x00000]"), "another mod's own code");

        // What the mod logs on a game it was built for is no sign: its other errors, a patch whose target is gone and the members' table (both
        // have their own rules: Plugin's essential patches, GameFacts), a native library missing (a TypeLoadException by descent only).
        foreach (string line in new[]
                 {
                     null, "", "Campaign screen, Contact: System.NullReferenceException: Object reference not set to an instance of an object\n  at DynamicCampaignMod.UI.CampaignUI.ShowContact ()",
                     "Patch SalvoHoldPatch not applied (the mod goes on without it): Undefined target method for patch method static void DynamicCampaignMod.Game.Patches.SalvoHoldPatch::Postfix(Boolean& __result)",
                     "Game members (some missing: their features are off):\nOK      ObjectBase.Info (x)\nMISSING AI.ShipAntiShipMissileAutoEngagementBlocked (y)",
                     "Sound: System.DllNotFoundException: fmodstudio", "Message not shown (Default constructor not found for type X): header. text",
                     "Off for this game version: salvo holds (the game has no AI.ShipAntiShipMissileAutoEngagementBlocked).",
                 })
            Assert.True(!GameMismatch.Is(line), line ?? "null");

        // What is missing must be the game's: a member of a library beside the game (an older Harmony another mod
        // brings, a stale AnchorChain) thrown from the mod's own code is a fault of the install, and no sign; nor one that names neither.
        Assert.True(!GameMismatch.Is("Campaign screen, Contact: System.MissingMethodException: Method not found: System.Reflection.MethodInfo HarmonyLib.AccessTools.DeclaredMethod(System.Type,string)\n"
                                     + "  at DynamicCampaignMod.UI.CampaignUI.ShowContact () [0x00000]"), "a Harmony member");
        Assert.True(!GameMismatch.Is("Campaign screen, Contact: System.MissingMethodException: Method not found: !!0 HarmonyLib.Traverse.GetValue<SeaPower.ObjectBase>()\n"
                                     + "  at DynamicCampaignMod.UI.CampaignUI.ShowContact () [0x00000]"), "a Harmony member over a game type");
        Assert.True(!GameMismatch.Is("x: System.TypeLoadException: Could not load type 'AnchorChain.ACPlugin' from assembly 'AnchorChain'.\n  at DynamicCampaignMod.Plugin.X ()"), "an AnchorChain type");
        Assert.True(!GameMismatch.Is("x: System.MissingMethodException: Method not found: int System.Linq.Enumerable.Count<int>()\n  at DynamicCampaignMod.Plugin.X ()"), "neither the game's nor a library's");
        // (The earliest sign in the line decides, not the first of the list.)
        Assert.True(GameMismatch.Is("x: Could not load type 'SeaPower.Gone' (System.TypeLoadException)\n  at DynamicCampaignMod.Plugin.X ()"), "the earliest sign's line");

        // The game's own Unity errors copied into the log ("[game] ...", Unity's stack lines): the same rule, the first frame.
        Assert.True(!GameMismatch.Is("[game] MissingMethodException: Method not found: void SeaPower.X.Y()\nOtherMod.Patch.Postfix () (at <0>:0)\n"
                                     + "DynamicCampaignMod.Game.Session.CampaignDriver.Update () (at <1>:0)"), "another mod's, the mod's frame below");
        Assert.True(!GameMismatch.Is(@"[game] MissingMethodException: Method not found: void SeaPower.X.Y() while reading C:\Sea Power\DynamicCampaignMod\campaigns"), "the mod's folder named, no stack");
        Assert.True(GameMismatch.Is("[game] MissingMethodException: Method not found: void SeaPower.X.Y()\nDynamicCampaignMod.Game.Session.CampaignDriver.Update () (at <1>:0)"), "ours, uncaught");

        // A session: nothing seen until the first sign, which alone is kept; told once.
        GameMismatch.Reset();
        try
        {
            Assert.True(!GameMismatch.Seen && !GameMismatch.Untold && !GameMismatch.Note("Campaign screen, Contact: System.NullReferenceException") && !GameMismatch.Seen, "a new session");
            GameMismatch.Game = GameMismatch.Describe("0.9.0", "Seapower-Scripts.dll", 10880000, "6f0c1a52-0000-4000-8000-00000000abcd");
            Assert.True(GameMismatch.Game == "Sea Power 0.9.0 (Seapower-Scripts.dll 10,880,000 bytes, build id 6f0c1a52-0000-4000-8000-00000000abcd)", GameMismatch.Game);
            Assert.True(GameMismatch.Note(DrawingTools) && GameMismatch.Seen && GameMismatch.Untold, "the first sign");
            Assert.True(!GameMismatch.Note(Globe) && GameMismatch.First == "void SeapowerUI.ViewModels.MapDrawingLayer..ctor()", "the first is kept, later ones not read");
            string line = GameMismatch.LogLine();
            Assert.True(line == "Not the game the mod was built for: Sea Power 0.9.0 (Seapower-Scripts.dll 10,880,000 bytes, build id 6f0c1a52-0000-4000-8000-00000000abcd) has no "
                        + "void SeapowerUI.ViewModels.MapDrawingLayer..ctor(). Whatever else of the mod calls game code this game lacks will fail the same way; the player is told on "
                        + "the campaign map that this version of Sea Power is not supported.", line);
            // (The line itself is no sign of a second one: ModLog writes it past Note, and it reads as none anyway.)
            Assert.True(!GameMismatch.Is(line), "its own line");
            GameMismatch.Told = true;
            Assert.True(GameMismatch.Seen && !GameMismatch.Untold, "told");
            GameMismatch.Game = null;
            Assert.True(GameMismatch.LogLine().StartsWith("Not the game the mod was built for: this game has no void "), "the game unknown");
        }
        finally
        {
            GameMismatch.Reset();
        }
        Assert.True(GameMismatch.Describe(null, null, 0, null) == "Sea Power" && GameMismatch.Describe(" 0.9.3 ", "Seapower-Scripts.dll", 0, " ") == "Sea Power 0.9.3"
                    && GameMismatch.Describe("0.9.3", null, 12, null) == "Sea Power 0.9.3 (its code 12 bytes)", "unknown parts left out");
    }

    public static void ThePlayerIsToldTheGameVersionIsNotSupported()
    {
        const string reportTo = "the Bugs and feedback discussion on the mod's Steam Workshop page";
        Assert.True(GameMismatch.Title == "This version of Sea Power is not supported.", GameMismatch.Title);
        string start = GameMismatch.Text("0.9.0", new[] { "the drawing tools" }, reportTo);
        Assert.True(start == "The mod calls game code that this copy of Sea Power (version 0.9.0) does not have, so parts of the campaign will not show or work (not up: the drawing tools). "
                    + "The mod is made for the current Steam version of the game, not a beta branch: update the game through Steam and the mod through the Workshop. "
                    + "If both are up to date, the game has changed and the mod needs an update: please post the log in the Bugs and feedback discussion on the mod's Steam Workshop page.", start);
        string later = GameMismatch.Text(null, null, reportTo);
        Assert.True(later.StartsWith("The mod calls game code that this copy of Sea Power does not have, so parts of the campaign will not show or work. The mod is made for")
                    && GameMismatch.Text(" ", new string[0], reportTo) == later, later);
        Assert.True(GameMismatch.Text("0.9.3", new[] { "the map", "the clock" }, reportTo).Contains("(not up: the map, the clock). "), "several parts");

        string repo = typeof(TestPaths).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>().First(m => m.Key == "RepoDir").Value;
        string Source(params string[] path) => File.ReadAllText(Path.Combine(new[] { repo, "src" }.Concat(path).ToArray())).Replace("\r\n", "\n");
        // Every error and warning of the mod is read, after it is written; the first sign is followed by the one line.
        string log = Source("ModLog.cs");
        Assert.True(log.Contains("_source.Log(level, line);\n            if ((level & (LogLevel.Fatal | LogLevel.Error | LogLevel.Warning)) != LogLevel.None)\n                Mismatch(line);")
                    && log.Contains("public void LogFatal(object data) => Log(LogLevel.Fatal, data);") && log.Contains("public void LogError(object data) => Log(LogLevel.Error, data);")
                    && log.Contains("public void LogWarning(object data) => Log(LogLevel.Warning, data);")
                    && log.Contains("if (line is string text && GameMismatch.Note(text))\n                    _source.LogError(Clean(GameMismatch.LogLine()));"), "ModLog");
        Assert.True(log.Contains("public void LogInfo(object data) => _source.LogInfo(Clean(data));"), "the many info lines are not read");
        // The game said in the log as the menu comes up, and kept for the line and the window.
        string plugin = Source("Plugin.cs");
        Assert.True(plugin.Contains("LogTheGame();") && plugin.Contains("GameMismatch.Version = version;")
                    && plugin.Contains("GameMismatch.Game = GameMismatch.Describe(version, codeFile, bytes, buildId);") && plugin.Contains("Plugin.Log.LogInfo($\"Game: {GameMismatch.Game}.\");"), "Plugin");
        // At the campaign's start: instead of "Part of the campaign map didn't come up.", and with every part up when it was seen before.
        string session = Source("Game", "Session", "CampaignSession.cs");
        Assert.True(session.Contains("bool mismatch = GameMismatch.Seen;\n                    if (failed.Count > 0 || GameMismatch.Untold)")
                    && session.Contains("string title = mismatch ? GameMismatch.Title : \"Part of the campaign map didn't come up.\";")
                    && session.Contains("string text = mismatch ? GameMismatch.Text(GameMismatch.Version, failed, CampaignDriver.ReportTo)")
                    && session.Contains("if (mismatch && shown)\n                            GameMismatch.Told = true;"), "CampaignSession");
        // On the map, as soon as it is seen: once.
        string ui = Source("UI", "CampaignUI.cs");
        Assert.True(ui.Contains("if (GameMismatch.Untold)\n            {\n                GameMismatch.Told = true;\n                TickPart(\"Game not supported\", _mismatchTold);")
                    && ui.Contains("_mismatchTold = () => ShowError(GameMismatch.Title, GameMismatch.Text(GameMismatch.Version, null, Game.Session.CampaignDriver.ReportTo));"), "CampaignUI");
        // The globe failing on such a game doesn't put its own text over it.
        Assert.True(ui.Contains("_globeFailed = (title, text) =>\n            {\n                if (!GameMismatch.Seen)\n                    ShowError(title, text);\n                else if (GameMismatch.Untold)")
                    && !ui.Contains("_globeFailed = ShowError;"), "the globe's own error");
    }
}
