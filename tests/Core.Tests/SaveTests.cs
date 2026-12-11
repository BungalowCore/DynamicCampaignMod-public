using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.AI;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

// Saving and loading a campaign (0.17): the whole state, as it was.
internal static class SaveTests
{
    private static CampaignSave.Header HeaderOf(CampaignState state) => new CampaignSave.Header
    {
        CampaignId = state.Definition.Id,
        CampaignName = state.Definition.name,
        Name = "Test",
        SavedAt = new DateTime(2026, 9, 29, 12, 0, 0),
        CampaignTime = state.Now,
        PlayerSideId = state.PlayerSideId,
    };

    // A campaign a day and a half in with the fog of war (convoys at sea, AI tasks, contacts), saved and loaded: saved
    // again it is the same to the byte; the clock stays UTC; objects shared stay shared; and the loaded campaign runs on
    // exactly as the original does.
    public static void SavedCampaignLoadsAsItWas()
    {
        CampaignSim sim = TestWorld.NewSim(c => c.fogOfWar = true);
        Squadron eagles = sim.State.Squadrons.First(s => s.Name == "18th TFW");
        sim.Air.Launch(sim.Air.Prepare(eagles, "usaf_f-15c", "AirToAir", 2, "Eagle 1", launchWhenReady: true, out _));
        sim.Advance(sim.State.Now.AddMinutes(30));

        // Shared objects stay shared: a flight in the air, its airframes its squadron's own.
        CampaignState early = CampaignSave.Read(CampaignSave.Write(sim.State, HeaderOf(sim.State)), sim.State.Definition, out _, out _);
        Flight flight = early.Flights.Single(f => f.Name == "Eagle 1");
        Assert.True(flight.Airframes.Count == 2 && flight.Airframes.All(a => early.Squadrons.Any(s => s.Airframes.Contains(a))),
            "a flight's airframes are its squadron's own objects");

        for (int step = 0; step < 36 * 6; step++)
            sim.Advance(sim.State.Now.AddMinutes(10));
        sim.State.TaskForces.First(t => t.Ships.Count > 0).Ships[0].Damage = 0.25;

        string saved = CampaignSave.Write(sim.State, HeaderOf(sim.State));
        CampaignState loaded = CampaignSave.Read(saved, sim.State.Definition, out CampaignSave.Header header, out string refused);
        Assert.True(loaded != null && refused == null && header.Name == "Test", $"loaded ({refused})");
        Assert.True(CampaignSave.Write(loaded, HeaderOf(loaded)) == saved, "saved again: the same");
        Assert.True(loaded.Definition == sim.State.Definition && loaded.Now == sim.State.Now && loaded.PlayerSideId == sim.State.PlayerSideId, "clock, side, definition");
        Assert.True(loaded.Now.Kind == sim.State.Now.Kind && loaded.NextDetection == sim.State.NextDetection, $"the clock's kind ({loaded.Now.Kind}) and the next sweep");
        Assert.True(loaded.TaskForces.First(t => t.Ships.Count > 0).Ships[0].Damage == 0.25, "damage kept");
        Assert.True(loaded.AiSides.Values.Sum(a => a.Tasks.Count) == sim.State.AiSides.Values.Sum(a => a.Tasks.Count) && loaded.AiSides.Values.Sum(a => a.Tasks.Count) > 0,
            "the AI's tasks, with their types");
        Assert.True(loaded.IntelOf("blue").Contacts.Count == sim.State.IntelOf("blue").Contacts.Count, "the fog's contacts");

        // Run on side by side: the same.
        var again = new CampaignSim(loaded, sim.Nav, sim.Catalog);
        // (The same weather: TestWorld pins a calm one on the game it makes.)
        again.Weather.Sample = sim.Weather.Sample;
        for (int step = 0; step < 12 * 6; step++)
        {
            DateTime next = sim.State.Now.AddMinutes(10);
            sim.Advance(next);
            again.Advance(next);
            if (sim.State.PendingEngagement != null || again.State.PendingEngagement != null)
                break;
        }
        Assert.True(CampaignSave.Write(again.State, HeaderOf(again.State)) == CampaignSave.Write(sim.State, HeaderOf(sim.State)),
            "twelve hours on, the loaded campaign is where the original is");
    }

    // (Rework P1: campaigns saved before P are refused, on LOAD and on CONTINUE, with a message, no mark, no change
    // to the list) A save is written in format 6. One of any older format (5 down to the golden 0.21.1's 1) is refused with its own sentence,
    // nothing of it read; its header still reads, so the list shows it as any other. A save of another campaign still says so first.
    public static void ASaveFromBeforeTheEnemyReworkIsRefused()
    {
        CampaignSim sim = TestWorld.NewSim();
        string current = CampaignSave.Write(sim.State, HeaderOf(sim.State));
        Assert.True(CampaignSave.FormatVersion == 6 && CampaignSave.OldestReadable == 6 && current.Contains("\"Format\":6"), "(the current format: 6)");
        Assert.True(CampaignSave.Read(current, sim.State.Definition, out _, out string refused) != null && refused == null, $"format 6 loads ({refused})");
        foreach (int format in new[] { 5, 4, 1 })
        {
            string old = new System.Text.RegularExpressions.Regex("\"Format\":6").Replace(current, $"\"Format\":{format}", 1);
            Assert.True(CampaignSave.Read(old, sim.State.Definition, out CampaignSave.Header header, out refused) == null && refused == CampaignSave.BeforeEnemyRework
                        && header != null && header.Format == format, $"format {format} refused: {refused}");
            Assert.True(CampaignSave.ReadHeaderOf(old)?.Name == HeaderOf(sim.State).Name, $"format {format}: its header still reads (listed as any other)");
        }
        // (A header with no Format at all (hand-edited, cut short): format 0, refused the same, not read on as today's.)
        string none = new System.Text.RegularExpressions.Regex("\"Format\":6,?").Replace(current, "", 1);
        Assert.True(!none.Contains("\"Format\":6"), "(Format taken out)");
        Assert.True(CampaignSave.Read(none, sim.State.Definition, out CampaignSave.Header noFormat, out refused) == null
                    && refused == CampaignSave.BeforeEnemyRework && noFormat?.Format == 0, $"no Format: refused ({refused}, {noFormat?.Format})");
        Assert.True(CampaignSave.BeforeEnemyRework.Contains("version 0.25 or older") &&CampaignSave.BeforeEnemyRework.EndsWith("start a new campaign"), CampaignSave.BeforeEnemyRework);
        // Of another campaign and old: another campaign, said first.
        CampaignSave.Header otherHeader = HeaderOf(sim.State);
        otherHeader.CampaignId = "another";
        otherHeader.Format = 5;
        Assert.True(CampaignSave.Read(CampaignSave.Write(sim.State, otherHeader), sim.State.Definition, out _, out refused) == null && refused.Contains("another campaign"), refused);
    }

    // ((P2/P3) A format-6 save written before the game master was built: no Arrivals, Rhythm, takeover, squadrons' record nor
    // looked-at history; still holding the economy's AiSavingFor, AiOrderedThrough and CapitalLost. It loads, its missing fields at their defaults,
    // and runs on: the game master starts from what it finds (taken over at red's next plan).
    public static void AFormatSixSaveFromBeforeTheGameMasterLoads()
    {
        CampaignSim sim = TestWorld.NewSim(c => c.fogOfWar = true);
        sim.Advance(sim.State.Now.AddHours(2));
        JObject file = JObject.Parse(CampaignSave.Write(sim.State, HeaderOf(sim.State)));
        string[] gone = { "CastThrough", "TakenOver", "TakeoverAt", "TakeoverStrength", "LanesRedAtTakeover", "Arrivals", "ArrivalsMade", "Squadrons", "FieldLostAt", "FieldBack", "Rhythm" };
        int sides = 0;
        foreach (JObject o in file.Descendants().OfType<JObject>().ToList())
        {
            if (o.Property("TakenOver") != null && o.Property("Tasks") != null)
            {
                sides++;
                foreach (string name in gone)
                    o.Remove(name);
                o["AiSavingFor"] = null;
                o["AiOrderedThrough"] = sim.State.Now.ToString("o");
                o["CapitalLost"] = false;
            }
            if (o.Property("LookedThrough") != null)
            {
                o.Remove("Looked");
                o.Remove("LookedThrough");
            }
        }
        Assert.True(sides > 0, "(the enemy's AI state found in the save)");
        CampaignState loaded = CampaignSave.Read(file.ToString(Formatting.None), sim.State.Definition, out _, out string refused);
        Assert.True(loaded != null && refused == null, $"loaded ({refused})");
        SideAiState red = loaded.AiSides["red"];
        Assert.True(!red.TakenOver && red.Arrivals.Count == 0 && red.Rhythm != null && red.Rhythm.Pace.Count == 0 && red.LanesRedAtTakeover == null
                    && loaded.IntelOf("blue").Looked.Count == 0, "the game master's fields at their defaults");
        var again = new CampaignSim(loaded, sim.Nav, sim.Catalog);
        again.Weather.Sample = sim.Weather.Sample;
        again.Advance(loaded.Now.AddHours(1));
        Assert.True(loaded.AiSides["red"].TakenOver, "it runs on: the game master takes over at red's next plan");
    }

    // (Rework P1) CONTINUE (SaveSlots.Continue, Game/Session/Saves.LoadLatest): the newest save, from before the enemy rework, is passed
    // over for the newest that loads, the player told why in the note; with none loadable, why the newest can't; with none at all, so said.
    public static void ContinueFallsBackToTheNewestLoadableSave()
    {
        CampaignSim sim = TestWorld.NewSim();
        CampaignSave.Header Named(string name) { CampaignSave.Header h = HeaderOf(sim.State); h.Name = name; return h; }
        string Old(string name) => new System.Text.RegularExpressions.Regex("\"Format\":6").Replace(CampaignSave.Write(sim.State, Named(name)), "\"Format\":5", 1);
        var saves = new List<(string Name, string Json)>
        {
            ("Before P, newest", Old("Before P, newest")), ("Before P", Old("Before P")),
            ("After P", CampaignSave.Write(sim.State, Named("After P"))), ("After P, older", CampaignSave.Write(sim.State, Named("After P, older"))),
        };
        var tried = new List<string>();
        var failures = new List<string>();
        string loadedNote = null, loadedName = null;
        string Load((string Name, string Json) save, string note)
        {
            tried.Add(save.Name);
            if (CampaignSave.Read(save.Json, sim.State.Definition, out _, out string refused) == null)
                return $"'{save.Name}' can't be loaded: {refused}.";
            loadedName = save.Name;
            loadedNote = note;
            return null;
        }
        string result = SaveSlots.Continue(saves, s => s.Name, Load, failures.Add);
        Assert.True(result == null && loadedName == "After P" && tried.SequenceEqual(new[] { "Before P, newest", "Before P", "After P" }), $"the newest that loads: {loadedName} ({string.Join(", ", tried)})");
        Assert.True(loadedNote == $"Loaded 'After P': 'Before P, newest' can't be loaded: {CampaignSave.BeforeEnemyRework}.", loadedNote);
        Assert.True(failures.Count == 2, $"each failure heard ({failures.Count})");
        result = SaveSlots.Continue(saves.Take(2), s => s.Name, Load);
        Assert.True(result == $"'Before P, newest' can't be loaded: {CampaignSave.BeforeEnemyRework}.", $"none loads: why the newest can't ({result})");
        Assert.True(SaveSlots.Continue(new List<(string Name, string Json)>(), s => s.Name, Load) == "No save of this campaign.", "none at all");
    }

    // A save of another campaign, or of a newer format, or broken, is refused with a reason.
    public static void WrongSavesAreRefused()
    {
        CampaignSim sim = TestWorld.NewSim();
        CampaignSave.Header header = HeaderOf(sim.State);
        header.CampaignId = "another";
        string other = CampaignSave.Write(sim.State, header);
        Assert.True(CampaignSave.Read(other, sim.State.Definition, out _, out string refused) == null && refused.Contains("another campaign"), refused);
        header = HeaderOf(sim.State);
        header.Format = CampaignSave.FormatVersion + 1;
        Assert.True(CampaignSave.Read(CampaignSave.Write(sim.State, header), sim.State.Definition, out _, out refused) == null && refused.Contains("newer"), refused);
        Assert.True(CampaignSave.Read("{ not json", sim.State.Definition, out _, out refused) == null && refused != null, refused);
        // A save naming a type that isn't the campaign's: refused, nothing of that type made (the AI under way: tasks by type).
        for (int step = 0; step < 12; step++)
            sim.Advance(sim.State.Now.AddMinutes(10));
        string saved = CampaignSave.Write(sim.State, HeaderOf(sim.State));
        var named = new System.Text.RegularExpressions.Regex("\"\\$type\":\"[^\"]+\"");
        Assert.True(named.IsMatch(saved), "the save names its tasks' types");
        string forged = named.Replace(saved, "\"$type\":\"System.IO.FileInfo, mscorlib\"", 1);
        Assert.True(CampaignSave.Read(forged, sim.State.Definition, out _, out refused) == null && refused.Contains("may not"), refused);
        // A save of an older map, with a base the campaign no longer has (0.21: Otaru and Chitose): refused, naming it.
        sim.State.BaseOwner["otaru_gone"] = "blue";
        string older = CampaignSave.Write(sim.State, HeaderOf(sim.State));
        Assert.True(CampaignSave.Read(older, sim.State.Definition, out _, out refused) == null && refused.Contains("older map") && refused.Contains("otaru_gone"), refused);
    }

    // A contact waiting for the player (a save before a battle): loaded, it waits again, its groups the state's own.
    public static void PendingContactIsSaved()
    {
        CampaignSim sim = TestWorld.NewSim();
        TaskForce desron = sim.State.TaskForces.First(t => t.Name == "DESRON 15"), frunze = sim.State.TaskForces.First(t => t.Name == "Frunze Group");
        var sea = new DynamicCampaignMod.Core.Geo.GeoPoint(30.0, 135.0);
        foreach (TaskForce taskForce in new[] { desron, frunze })
        {
            sim.Orders.Sortie(taskForce);
            taskForce.Route.Clear();
        }
        desron.Position = sea;
        frunze.Position = DynamicCampaignMod.Core.Geo.GeoPoint.Offset(sea, 90, 20);
        for (int step = 0; step < 6 && sim.State.PendingEngagement == null; step++)
            sim.Advance(sim.State.Now.AddMinutes(10));
        Assert.True(sim.State.PendingEngagement != null, "a contact");

        CampaignState loaded = CampaignSave.Read(CampaignSave.Write(sim.State, HeaderOf(sim.State)), sim.State.Definition, out _, out string refused);
        Engagement pending = loaded?.PendingEngagement;
        Assert.True(pending != null && pending.Contacts.Count == sim.State.PendingEngagement.Contacts.Count, $"the contact waits again ({refused})");
        Assert.True(pending.Contacts.All(m => loaded.TaskForces.Contains(m as TaskForce) || loaded.Flights.Contains(m as Flight)), "its groups are the state's own");
    }

    // Save slots: a name saved again goes to its own save's slot (any case); names that make the same file name get their
    // own; no named save's slot looks like an autosave's; long names are cut; autosaves are told apart by time.
    public static void SaveSlotsNeverShareAFile()
    {
        var existing = new List<SaveSlots.Existing>();
        string Add(string name)
        {
            string slot = SaveSlots.Named(name, existing);
            existing.RemoveAll(e => e.Slot == slot);
            existing.Add(new SaveSlots.Existing { Slot = slot, Name = name });
            return slot;
        }
        string mine = Add("My Save");
        Assert.True(mine == "My-Save", mine);
        Assert.True(Add("my save") == mine, "the same name in another case: its save");
        Assert.True(Add("My_Save") == "My-Save-2" && Add("my-save") == "my-save-3", "names making the same file name: slots of their own");
        Assert.True(Add("A:1") == "A-1" && Add("A/1") == "A-1-2", "symbols");
        Assert.True(!Add("Autosave 1 Jan").StartsWith(SaveSlots.AutoPrefix, System.StringComparison.OrdinalIgnoreCase), "never an autosave's slot");
        string longName = new string('x', 100);
        Assert.True(Add(longName).Length == SaveSlots.MaxLength && Add(longName + "y") == new string('x', SaveSlots.MaxLength) + "-2", "long names cut, still apart");
        Assert.True(Add("???") == "save", "a name with nothing to keep");
        var now = new DateTime(1985, 6, 1, 0, 0, 0, DateTimeKind.Utc);
        string auto = SaveSlots.Auto(now, false, existing);
        existing.Add(new SaveSlots.Existing { Slot = auto, Name = "a", Autosave = true });
        Assert.True(auto == "autosave-19850601-0000" && SaveSlots.Auto(now, false, existing) == auto + "-2" && SaveSlots.Auto(now, true, existing) == auto + "-battle",
            "autosaves by time, before a battle marked");
    }

    // The daily autosave: none when a session starts (or a save is loaded) whatever the hour, one at the next 00:00Z, one
    // (not several) after the clock jumped days ahead.
    public static void DailyAutosaveOncePerNewDay()
    {
        DateTime day = default;
        var start = new DateTime(1985, 6, 1, 23, 50, 0, DateTimeKind.Utc);
        Assert.True(!SaveSlots.NewDay(ref day, start), "not at the start");
        Assert.True(!SaveSlots.NewDay(ref day, start.AddMinutes(5)), "not the same day");
        Assert.True(SaveSlots.NewDay(ref day, start.AddMinutes(10)) && !SaveSlots.NewDay(ref day, start.AddMinutes(20)), "once at 00:00Z");
        Assert.True(SaveSlots.NewDay(ref day, start.AddDays(3)) && !SaveSlots.NewDay(ref day, start.AddDays(3).AddMinutes(1)), "once after a jump");
    }

    // (Audit L59) A field's sorted or hashed collection keeps the comparer its initialiser gives it through a save and a load (the
    // reader makes collections with their default constructor): the fronts' Ordinal sets and dictionaries, the hull names' OrdinalIgnoreCase;
    // their contents as saved, and saved again the same.
    public static void SortedCollectionsKeepTheirComparerOnLoad()
    {
        CampaignSim sim = TestWorld.NewSim();
        CampaignState state = sim.State;
        state.Fronts.CitiesLost.Add("b");
        state.Fronts.CitiesLost.Add("B");
        state.Fronts.RailCuts["a"] = state.Now;
        state.Fronts.Corps.Identified.Add("x");
        state.Fronts.Corps.CutOffSince["y"] = state.Now;
        state.HullNamesGiven.Add("Oslo F300");
        string saved = CampaignSave.Write(state, HeaderOf(state));
        CampaignState loaded = CampaignSave.Read(saved, state.Definition, out _, out string refused);
        Assert.True(loaded != null, $"loaded ({refused})");
        FrontState fronts = loaded.Fronts;
        Assert.True(fronts.CitiesLost.Comparer == StringComparer.Ordinal && fronts.RailCuts.Comparer == StringComparer.Ordinal
                    && fronts.Corps.Identified.Comparer == StringComparer.Ordinal && fronts.Corps.CutOffSince.Comparer == StringComparer.Ordinal
                    && fronts.Corps.Attached.Comparer == StringComparer.Ordinal && fronts.Corps.History.Comparer == StringComparer.Ordinal,
            $"Ordinal kept ({fronts.CitiesLost.Comparer.GetType().Name})");
        Assert.True(loaded.HullNamesGiven.Comparer == StringComparer.OrdinalIgnoreCase && loaded.HullNamesGiven.Contains("OSLO f300"), "OrdinalIgnoreCase kept");
        Assert.True(fronts.CitiesLost.SequenceEqual(new[] { "B", "b" }) && fronts.RailCuts.ContainsKey("a") && fronts.Corps.Identified.Contains("x")
                    && fronts.Corps.CutOffSince["y"] == state.Now, "contents as saved");
        Assert.True(CampaignSave.Write(loaded, HeaderOf(loaded)) == saved, "saved again: the same");
    }

    // The map's drawings are saved with the campaign (0.19.1: map drawings did not save): a ring round a marker, a
    // polygon's corners shared by index, a text, as they were.
    public static void MapDrawingsAreSaved()
    {
        CampaignSim sim = TestWorld.NewSim();
        List<MapDrawing> drawings = sim.State.Drawings;
        drawings.Add(new MapDrawing { Kind = "Marker", Color = "Red", Lat = 35.1, Lon = 139.6 });
        drawings.Add(new MapDrawing { Kind = "RelativeMarker", Color = "Red", RelTo = 0, OffLat = 0.5, OffLon = 0 });
        drawings.Add(new MapDrawing { Kind = "Ring", Color = "Red", A = 0, B = 1 });
        var polygon = new MapDrawing { Kind = "Polygon", Color = "Blue" };
        polygon.Points.AddRange(new[] { 0, 1, 4 });
        drawings.Add(polygon);
        drawings.Add(new MapDrawing { Kind = "Marker", Lat = 34, Lon = 140 });
        drawings.Add(new MapDrawing { Kind = "Text", Text = "Barrier line", RelTo = 4, Lat = 34.2, Lon = 140, FontSize = 14, Locked = true, Font = "Serif" });
        CampaignState loaded = CampaignSave.Read(CampaignSave.Write(sim.State, HeaderOf(sim.State)), sim.State.Definition, out _, out string refused);
        Assert.True(refused == null && loaded.Drawings.Count == 6, $"six drawings ({refused})");
        Assert.True(loaded.Drawings[2].A == 0 && loaded.Drawings[2].B == 1 && loaded.Drawings[3].Points.SequenceEqual(new[] { 0, 1, 4 }), "shared points by index");
        MapDrawing text = loaded.Drawings[5];
        Assert.True(text.Text == "Barrier line" && text.RelTo == 4 && text.Locked && text.Font == "Serif" && text.FontSize == 14 && loaded.Drawings[0].Color == "Red", "as they were");
    }

    // (0.22) A save's header is read first: a newer format is refused with the friendly reason whatever its state holds;
    // a type named in a generic argument is checked before anything is looked up.
    public static void SavesAreCheckedBeforeTheyAreRead()
    {
        string newer = "{\"Header\":{\"Format\":99,\"ModVersion\":\"9.9.9\",\"CampaignId\":\"fixtures\"},\"State\":{\"Now\":{\"what\":[1,2,";
        Assert.True(CampaignSave.Read(newer, TestWorld.Campaign, out _, out string refused) == null && refused.Contains("newer") && refused.Contains("9.9.9"), refused);

        CampaignSim sim = TestWorld.NewSim();
        for (int step = 0; step < 12; step++)
            sim.Advance(sim.State.Now.AddMinutes(10));
        string saved = CampaignSave.Write(sim.State, HeaderOf(sim.State));
        var named = new System.Text.RegularExpressions.Regex("\"\\$type\":\"[^\"]+\"");
        string forged = named.Replace(saved, "\"$$type\":\"System.Collections.Generic.List`1[[System.IO.FileInfo, mscorlib]], mscorlib\"", 1);
        Assert.True(CampaignSave.Read(forged, TestWorld.Campaign, out _, out refused) == null && refused.Contains("may not"), refused);
    }

    // (0.22) The golden save names the tests' assembly (Core compiled into Core.Tests); in the game the names are the mod's,
    // as Mono writes them (collections in mscorlib, HashSet in System.Core, versions and keys after the name): allowed;
    // the same names in any other assembly, or of a type outside the campaign's state, refused.
    public static void TheModsOwnTypeNamesAreAllowed()
    {
        const string Mod = "DynamicCampaignMod";
        const string Mscorlib = "mscorlib, Version=4.0.0.0, Culture=neutral, PublicKeyToken=b77a5c561934e089";
        const string SystemCore = "System.Core, Version=4.0.0.0, Culture=neutral, PublicKeyToken=b77a5c561934e089";
        const string ModFull = "DynamicCampaignMod, Version=0.22.0.0, Culture=neutral, PublicKeyToken=null";
        Assert.True(CampaignSave.TypeNameAllowed("DynamicCampaignMod.Core.State.CampaignState", Mod, Mod), "the state, short assembly name");
        Assert.True(CampaignSave.TypeNameAllowed("DynamicCampaignMod.Core.State.CampaignState", ModFull, Mod), "the state, full assembly name");
        Assert.True(CampaignSave.TypeNameAllowed("System.Collections.Generic.List`1[[DynamicCampaignMod.Core.AI.AiTask, " + ModFull + "]]", Mscorlib, Mod),
            "a List of a mod type (mscorlib)");
        Assert.True(CampaignSave.TypeNameAllowed("System.Collections.Generic.HashSet`1[[DynamicCampaignMod.Core.State.TaskForce, " + ModFull + "]]", SystemCore, Mod),
            "a HashSet of a mod type (System.Core)");
        Assert.True(CampaignSave.TypeNameAllowed("System.Collections.Generic.Dictionary`2[[System.String, " + Mscorlib + "],[System.Collections.Generic.List`1[["
                                                 + "DynamicCampaignMod.Core.AI.AiTask, " + ModFull + "]], " + Mscorlib + "]]", Mscorlib, Mod),
            "a Dictionary of strings to Lists of a mod type");
        Assert.True(CampaignSave.TypeNameAllowed("System.Collections.Generic.List`1[[DynamicCampaignMod.Core.AI.AiTask, DynamicCampaignMod]]", "mscorlib", Mod),
            "short names throughout");
        Assert.True(!CampaignSave.TypeNameAllowed("DynamicCampaignMod.Core.State.CampaignState", "DynamicCampaignModX", Mod), "another assembly, refused");
        Assert.True(!CampaignSave.TypeNameAllowed("DynamicCampaignMod.Game.Session.Saves", ModFull, Mod), "the mod's, outside Core: refused");
        Assert.True(!CampaignSave.TypeNameAllowed("System.Collections.Generic.List`1[[System.IO.FileInfo, " + Mscorlib + "]]", Mscorlib, Mod), "a List of a file: refused");
        Assert.True(!CampaignSave.TypeNameAllowed("System.Collections.Generic.HashSet`1[[DynamicCampaignMod.Core.State.TaskForce, Evil]]", SystemCore, Mod),
            "a mod type's name in another assembly, as an argument: refused");
        // (And by default the assembly the state is in: here the tests'.)
        Assert.True(CampaignSave.TypeNameAllowed("DynamicCampaignMod.Core.State.CampaignState", typeof(CampaignState).Assembly.GetName().Name), "this assembly's, by default");
    }

    // (1.0.1 save-profiles) A save names its run (this game's seed) and, in Career, the commander's name as written; a 1.0 header has neither and
    // reads with both null; its title's rank cut off joins it to the run of that name (best effort).
    public static void ASaveNamesItsRun()
    {
        CampaignSim sim = TestWorld.NewSim();
        sim.State.GroupSeed = 4242;
        CampaignSave.Header h = HeaderOf(sim.State);
        SaveList.Fill(h, sim.State);
        Assert.True(h.Run == "4242" && (h.Career ? h.CommanderName == PlayerCommander.Of(sim.State).Name : h.CommanderName == null), $"run {h.Run}, {h.CommanderName}");
        CampaignSave.Header back = CampaignSave.ReadHeader(CampaignSave.WriteHeader(h));
        Assert.True(back.Run == "4242", "written and read");
        CampaignSave.Header older = CampaignSave.ReadHeader("{ \"Format\": 6, \"Name\": \"1.0\", \"Career\": true, \"Commander\": \"Capt. James Harlan\" }");
        Assert.True(older.Run == null && older.CommanderName == null, "a 1.0 header: neither");
        var run = new CampaignSave.Header { Format = 6, Run = "7", Career = true, CommanderName = "James Harlan", SavedAt = new DateTime(2026, 11, 2) };
        older.SavedAt = new DateTime(2026, 11, 1);
        List<SaveList.Run> runs = SaveList.Runs(new[] { new SaveEntry { Header = run }, new SaveEntry { Header = older } }, sim.State.Definition);
        Assert.True(runs.Count == 1 && runs[0].Saves.Count == 2 && SaveList.RunName(runs[0], sim.State.Definition) == "Career · James Harlan", $"joined by name ({runs.Count})");
        runs = SaveList.Runs(new[] { new SaveEntry { Header = older } }, sim.State.Definition);
        Assert.True(SaveList.RunName(runs[0], sim.State.Definition) == "Career · James Harlan", SaveList.RunName(runs[0], sim.State.Definition));
    }
}
