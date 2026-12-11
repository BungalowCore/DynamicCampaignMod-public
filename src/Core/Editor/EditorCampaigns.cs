using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace DynamicCampaignMod.Core.Editor
{
    // What the check found: errors stop a save (and would stop the game loading or starting the campaign), warnings don't. Bake notes are
    // the warnings a save puts right by baking again: dropped from its answer once it has.
    internal sealed class EditorCheck
    {
        public readonly List<string> Errors = new List<string>(), Warnings = new List<string>();
        public readonly List<string> LandNotes = new List<string>(), SectorNotes = new List<string>();
        // ((Campaign editor 1.1, P2c part 3) tools/NavCheck's five tests (EditorApi.CheckSea), warnings of their own: not the loader's
        // words, so the page lists them under their own heading and its top bar counts the loader's alone. Null: not asked for.)
        public List<string> Sea;
        public CampaignDefinition Definition;
        public JToken Parsed;
        // Whether a save bakes the land or the sectors again (an input changed or a file is missing).
        public bool BakeLand, BakeSectors;

        public bool Ok => Errors.Count == 0;

        public JObject Answer(bool keepBakeNotes = true)
        {
            var answer = new JObject
            {
                ["ok"] = Ok,
                ["errors"] = new JArray(Errors.Select(e => new JObject { ["text"] = e })),
                ["warnings"] = new JArray(Warnings.Concat(keepBakeNotes ? LandNotes : Enumerable.Empty<string>())
                    .Concat(keepBakeNotes ? SectorNotes : Enumerable.Empty<string>()).Select(w => new JObject { ["text"] = w })),
            };
            if (Sea != null)
                answer["sea"] = new JArray(Sea.Select(w => new JObject { ["text"] = w }));
            return answer;
        }
    }

    internal sealed partial class EditorApi
    {
        // The sector bake's code as the mod builds it (SectorMap.ToolHashOf(src/Core/Sim/SectorMap.cs), pinned by EditorTests): the hash a
        // sectors.bin baked by the editor carries, as tools/SectorBake's does, so the shipped files' test reads it as current. (Here, not in
        // SectorMap.cs, which it is the hash of.)
        public const string SectorBakerHash = "9c21d932416c7de9";

        // ---- Check ----

        // The campaign's text checked as the game loads it, for the campaign folder `dir` (its regions file, hull names and commanders read
        // as for the file there): the loader's own message when it refuses, its load notes, the units the game would refuse a start for
        // (Game/Session/CampaignSession.RefuseUnknownUnits) as errors and the others it names as warnings, and the bakes a save would redo.
        // ((Sea sectors in the editor) `regionsText`: the sea regions as they would be written with it, read in place of the file.)
        // ((Campaign editor 1.1, P2a) `hullNamesText`: hull_names.json as it would be written with it, likewise.)
        // ((Campaign editor 1.1, P2c part 3) `sea`: tools/NavCheck's five tests too (CheckSea), as warnings. Only the page's Check window asks
        // for them (/api/check?sea=1): never a save, never the check the page runs after each edit.)
        public EditorCheck Check(string dir, string text, string regionsText = null, string hullNamesText = null, bool sea = false)
        {
            var check = new EditorCheck();
            try
            {
                check.Definition = CampaignDefinition.FromText(text, Path.Combine(dir, CampaignFile), regionsText, hullNamesText);
            }
            catch (Exception e)
            {
                check.Errors.Add(e.Message);
                return check;
            }
            try
            {
                check.Parsed = EditorJson.Parse(text);
                if (!(check.Parsed is JObject))
                    check.Errors.Add($"{CampaignFile}: the file must be one object {{ ... }}.");
            }
            catch (JsonException e)
            {
                check.Errors.Add($"{CampaignFile}: {e.Message}");
            }
            CampaignDefinition definition = check.Definition;
            // ((The Texts window) An intelligence sentence that drops or invents a name in braces: the game would use the mod's in its
            // place (a load note), the editor refuses to save it.)
            foreach (string note in definition.LoadNotes)
                (definition.TextRefusals.Contains(note) ? check.Errors : check.Warnings).Add($"{CampaignFile}: {note}");
            foreach (string key in (definition.texts ?? new Dictionary<string, string>()).Keys)
                // ((Campaign editor 1.1, P1) A key the game keeps unread on purpose (CampaignDefinition.KeptUnreadTexts: "guideVictory", kept for
                // the record in all five campaigns) is no typo: no warning for it.)
                if (CampaignTextKeys.Of(key) == null && !Intel.IntelTexts.IsKey(key) && !CampaignDefinition.KeptUnreadTexts.Contains(key))
                    check.Warnings.Add($"{CampaignFile}: \"texts\" has \"{key}\", which the game doesn't read.");
            // ((The Texts window) An award's own name is only the last fallback of AwardBook.NameIn: one the US Navy and the generic
            // navy both name is never shown, whatever it is reworded to; each navy's name of it is what the game reads.)
            bool Names(string navy, string id) => definition.awards?.Navy(navy)?.names is Dictionary<string, string> names && names.TryGetValue(id, out string n) && !string.IsNullOrWhiteSpace(n);
            foreach (var award in definition.wording?.awards ?? new Dictionary<string, AwardWording>())
                if (!string.IsNullOrWhiteSpace(award.Value?.name) && Names("usn", award.Key) && Names(AwardBook.Generic, award.Key))
                    check.Warnings.Add($"{CampaignFile}: \"wording\" \"awards\" \"{award.Key}\" has a \"name\" the game never shows: every navy names it (\"awardNavies\" \"usn\" and \"generic\" \"names\").");
            CheckUnits(definition, check);
            if (!definition.comingSoon)
            {
                CheckLand(dir, definition, check);
                CheckLandEmpty(dir, definition, check);
                CheckSectors(dir, definition, check);
                // ((Campaign setup) What the game does with the setup, and what a campaign still being made lacks: EditorSetup.)
                CheckSetup(dir, definition, check);
                if (sea)
                    CheckSea(definition, check);
            }
            return check;
        }

        private void CheckUnits(CampaignDefinition definition, EditorCheck check)
        {
            IReadOnlyList<EditorUnit> units = Options.Units?.Invoke();
            if (units == null || units.Count == 0)
            {
                check.Warnings.Add("This host gave no unit list: the campaign's units were not checked.");
                return;
            }
            // (By the exact name, as UnitCatalog.Unknown looks names up in the game: no case folded, nothing trimmed.)
            var known = new HashSet<string>(units.Select(u => u.id).Where(id => id != null), StringComparer.Ordinal);
            // (What the game refuses a start for: its task forces' ships, its squadrons' aircraft, the convoys' escorts and what the catalogue
            // sells, as CampaignSession.RefuseUnknownUnits lists them from the state the campaign starts with.)
            IEnumerable<string> refused = definition.forces.Where(f => f.type != ForceType.Ground).SelectMany(f => f.units).Select(s => ForceDefinition.ParseUnit(s).Unit)
                .Concat(definition.catalogue.Where(c => !c.ground).Select(c => c.unit))
                .Concat(definition.convoys?.escorts?.Values ?? Enumerable.Empty<string>());
            List<string> unknown = Unknown(refused, known);
            if (unknown.Count > 0)
                check.Errors.Add($"This game has no {string.Join(", ", unknown.Take(6))}{(unknown.Count > 6 ? $" and {unknown.Count - 6} more" : "")} "
                                 + "(a game update or a mod missing?): the game refuses to start the campaign.");
            // (Names the game only reads past: a merchant, a value, a loadout of a class it lacks is skipped, not refused. Worth a look.)
            // ((Campaign editor 1.1, P1) Every other place a campaign names a unit too: the loadout years, the yards' class choices, the named
            // ships' stand-ins and starting wings ("<class> named <ship>", AirWings.KeyOf), the catalogue's pools, the lesson's enemy pair, the
            // ground forces' land units, the traffic (an airliner's "unit/SquadronN" by its unit) and the group templates' slot classes. Not
            // "marineLife": the game's biologic units are in no host's list (EditorServer.ReadUnits leaves them out). A class in "removedUnits"
            // is no fault in any of them: the campaign says it is gone (State/SaveMigration).)
            string UnitOf(string text) => string.IsNullOrWhiteSpace(text) ? null : ForceDefinition.ParseUnit(text).Unit;
            GroundDefinition ground = definition.ground ?? new GroundDefinition();
            IEnumerable<string> Lists(Dictionary<string, List<string>> byNation) => (byNation ?? new Dictionary<string, List<string>>()).Values.SelectMany(l => l ?? new List<string>()).Select(UnitOf);
            TrafficDefinition traffic = definition.traffic ?? new TrafficDefinition();
            var named = new List<(string Where, IEnumerable<string> Units)>
            {
                ("loadout years", definition.loadoutDates?.Keys ?? Enumerable.Empty<string>()),
                ("yard choices", definition.yardChoices?.Keys ?? Enumerable.Empty<string>()),
                ("stand-ins", (definition.standIns ?? new List<string>()).Select(s => AirWings.KeyOf(s).Unit)),
                ("starting wings", (definition.startingWingStrength ?? new Dictionary<string, double>()).Keys.Select(k => AirWings.KeyOf(k).Unit)),
                ("catalogue's pools", definition.catalogue.Where(c => c != null && c.poolAlso != null).SelectMany(c => c.poolAlso)),
                ("lessons' enemy pair", (definition.lessons?.contact?.units ?? new List<string>()).Select(UnitOf)),
                ("ground forces", ground.units.Where(u => u != null).SelectMany(u => u.landUnits ?? new List<string>()).Select(UnitOf)
                    .Concat(Lists(ground.garrisons)).Concat(Lists(ground.airDefence)).Concat(Lists(ground.troops))
                    .Concat((ground.defences ?? new Dictionary<string, List<DefenceOffer>>()).Values.SelectMany(l => l ?? new List<DefenceOffer>()).Select(d => d?.unit))),
                ("traffic", (traffic.merchants ?? new List<string>()).Concat(Lists(traffic.fishing))
                    .Concat((traffic.airliners ?? new List<string>()).Select(a => a?.Split('/')[0]))
                    // (An airway's own airliners, which the game flies there in place of the list's: AirTraffic.Populate.)
                    .Concat((traffic.airways ?? new List<ShippingLane>()).Where(w => w?.airliners != null).SelectMany(w => w.airliners).Select(a => a?.Split('/')[0]))),
                ("group templates", (definition.groupTemplates ?? new List<GroupTemplateDefinition>()).Where(t => t != null)
                    .SelectMany(t => t.slots ?? new List<GroupSlotDefinition>()).Where(s => s?.classes != null).SelectMany(s => s.classes.Keys)),
                ("convoys' merchants", definition.convoys?.merchants?.Values.SelectMany(l => l ?? new List<string>()) ?? Enumerable.Empty<string>()),
                ("airlift transports", definition.convoys?.airlifts?.Values ?? Enumerable.Empty<string>()),
                ("air wings", (definition.airWings ?? new Dictionary<string, Dictionary<string, string>>())
                    .SelectMany(w => new[] { AirWings.KeyOf(w.Key).Unit }.Concat((w.Value ?? new Dictionary<string, string>()).Keys))),
                ("loadouts", definition.loadouts?.Keys ?? Enumerable.Empty<string>()),
                ("replenishment ships", definition.replenishment?.Keys ?? Enumerable.Empty<string>()),
                ("tankers", definition.tankers?.Keys ?? Enumerable.Empty<string>()),
                ("spy ships", definition.spyShips?.units ?? Enumerable.Empty<string>()),
                ("values", definition.values?.Keys ?? Enumerable.Empty<string>()),
            };
            var gone = new HashSet<string>(definition.removedUnits ?? new List<string>(), StringComparer.Ordinal);
            foreach (var (where, list) in named)
            {
                List<string> missing = Unknown(list, known).Where(u => !gone.Contains(u)).ToList();
                if (missing.Count > 0)
                    check.Warnings.Add($"{CampaignFile} names in its {where} {string.Join(", ", missing.Take(6))}{(missing.Count > 6 ? $" and {missing.Count - 6} more" : "")}, "
                                       + "which this game doesn't have: left out in play.");
            }
        }

        private static List<string> Unknown(IEnumerable<string> units, HashSet<string> known) =>
            units.Where(u => !string.IsNullOrEmpty(u)).Where(u => !known.Contains(u)).Distinct(StringComparer.Ordinal)
                .OrderBy(u => u, StringComparer.Ordinal).ToList();

        // The land bake: needed when campaign.json has "landNations"; every country it names one of the bake's (else the bake would fail);
        // the files there and baked from these inputs, else a save bakes them again.
        private void CheckLand(string dir, CampaignDefinition definition, EditorCheck check)
        {
            if (definition.landNations == null || definition.landNations.Count == 0)
            {
                // ((Campaign editor 1.1, P1) No country on land, and a land map left from when it had some: LandMap.For would still load it.)
                if (LandLeftOver(dir).Count > 0)
                    check.LandNotes.Add("The land map is left from when the campaign had land: saving takes it away.");
                return;
            }
            List<string> countries;
            try
            {
                countries = LandBaker.CountryNamesOf(Options.WorldFolder);
            }
            catch (Exception e) when (e is IOException || e is InvalidDataException || e is UnauthorizedAccessException || e is JsonException)
            {
                check.Errors.Add($"The land can't be baked here: {e.Message}");
                return;
            }
            foreach (string unknown in definition.landNations.Keys.Where(k => !countries.Contains(k)))
                check.Errors.Add($"\"landNations\" names \"{unknown}\", which is no country the editor knows (it takes the Natural Earth country names).");
            string reason = LandStale(dir, definition);
            if (reason != null)
            {
                check.BakeLand = true;
                check.LandNotes.Add($"The land map {reason}: {SavingMakes}.");
            }
        }

        // The land bake's files in a campaign folder.
        private static List<string> LandLeftOver(string dir) =>
            new[] { LandMap.TableFile, LandMap.RasterFile, LandBorders.File }.Select(f => Path.Combine(dir, f)).Where(File.Exists).ToList();

        // (The words a player reads in the Check window, the page's own vocabulary: no file names, hashes or "bakes".)
        public const string SavingMakes = "saving makes it again";

        // Why the folder's land bake isn't of these inputs, or null when it is.
        private string LandStale(string dir, CampaignDefinition definition)
        {
            foreach (string file in new[] { LandMap.TableFile, LandMap.RasterFile, LandBorders.File })
                if (!File.Exists(Path.Combine(dir, file)))
                    return "isn't made yet";
            var header = LandHeader(Path.Combine(dir, LandMap.TableFile));
            if (header == null)
                return "is damaged";
            var (countries, borders) = LandBaker.WorldHashes(Options.WorldFolder);
            return header.Value.Campaign != LandMap.CampaignInputsHash(definition) ? "no longer matches the campaign (a base, key city, strait, land nation or the theatre changed)"
                : header.Value.Countries != countries || header.Value.Borders != borders ? "was made from other country data"
                : header.Value.Tool != LandMap.BakerHash ? "was made by another version of the mod"
                : HeightmapHash() is string heights && header.Value.Heightmap != heights ? "was made for other terrain (a game update?)"
                : null;
        }

        private static (string Campaign, string Countries, string Heightmap, string Borders, string Tool)? LandHeader(string file)
        {
            try
            {
                using (var reader = new BinaryReader(File.OpenRead(file), Encoding.UTF8))
                {
                    if (Encoding.ASCII.GetString(reader.ReadBytes(8)) != "DCMLAND1" || reader.ReadInt32() != LandMap.FormatVersion)
                        return null;
                    return (reader.ReadString(), reader.ReadString(), reader.ReadString(), reader.ReadString(), reader.ReadString());
                }
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException || e is DecoderFallbackException || e is FormatException || e is ArgumentException)
            {
                // (Damaged: a string's length bytes broken make ReadString throw FormatException. A save bakes it again.)
                return null;
            }
        }

        // The sector bake: needed when campaign.json has sectors (its fleets' sea regions); baked from these inputs, else a save bakes it again.
        private void CheckSectors(string dir, CampaignDefinition definition, EditorCheck check)
        {
            if (definition.sectors == null || definition.sectors.Count == 0)
                return;
            string reason = SectorsStale(dir, definition);
            if (reason != null)
            {
                check.BakeSectors = true;
                check.SectorNotes.Add($"The sea sectors {reason}: saving makes them again.");
            }
        }

        private string SectorsStale(string dir, CampaignDefinition definition)
        {
            string file = Path.Combine(dir, SectorMap.File);
            if (!File.Exists(file))
                return "aren't made yet";
            (string Campaign, string Heightmap, string Tool)? header;
            try
            {
                using (var reader = new BinaryReader(File.OpenRead(file), Encoding.UTF8))
                    header = Encoding.ASCII.GetString(reader.ReadBytes(8)) == "DCMSECT1" && reader.ReadInt32() == SectorMap.FormatVersion
                        ? (reader.ReadString(), reader.ReadString(), reader.ReadString())
                        : ((string, string, string)?)null;
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException || e is DecoderFallbackException || e is FormatException || e is ArgumentException)
            {
                header = null;
            }
            if (header == null)
                return "are damaged";
            return header.Value.Campaign != SectorMap.InputsHash(definition) ? "no longer match the campaign (its sea regions, straits or the theatre changed)"
                : header.Value.Tool != SectorBakerHash ? "were made by another version of the mod"
                : HeightmapHash() is string heights && header.Value.Heightmap != heights ? "were made for other terrain (a game update?)"
                : null;
        }

        // The heightmap file's hash (52 MB read once a run: SectorMap keeps it by the file's write time).
        private string HeightmapHash() => SectorMap.HeightmapHashOf(Options.HeightmapPath);

        // ---- Save ----

        // The check, and when it passes the campaign written: its land and sectors baked first where their inputs changed or a file is
        // missing (into a folder of their own: a bake that fails writes nothing, the campaign file neither), then moved into place, then
        // campaign.json in the house style through a temporary file, the one before it kept as campaign.json.bak.
        // ((Sea sectors in the editor) Or the pair { "campaign", "regions" }: checked together, the regions written to their file
        // (ResolveRegions: the campaign's own) with the campaign and its bakes, all or nothing, the file before kept as .bak.)
        private EditorResponse Save(string dir, bool mine, string body)
        {
            if (!mine && !Options.WriteShipped)
                return Error(403, "The mod's own campaigns can't be changed here: save it as your own copy.");
            var timer = Stopwatch.StartNew();
            SeaPair pair = ReadPair(body, out string bad);
            if (pair == null)
                return Error(400, bad);
            lock (_writeLock)
            {
                string refused = ResolveRegions(dir, pair);
                EditorCheck check = Check(dir, pair.Campaign, pair.RegionsText, pair.HullNamesText);
                if (refused != null)
                    check.Errors.Add(refused);
                var baked = new JObject { ["land"] = false, ["sectors"] = false };
                if (!check.Ok)
                    return Json(Saved(check, baked, timer, keepBakeNotes: true));
                // ((The bake texts, LandMap.BakeAgain, send a player here) A bake whose header is current but which doesn't load (damaged, or
                // its borders of another bake) is baked again too: the check reads only the headers, a save, rare, reads the files whole.)
                // (A player's campaign keeps the id its folder gives it, "mine.<folder>", whatever the page sent: MyCampaigns.Load.)
                if (mine && check.Parsed is JObject own)
                    own["id"] = MyCampaigns.IdPrefix + Path.GetFileName(dir);
                if (check.Parsed is JObject whole)
                    PruneWording(whole);
                CampaignDefinition loaded = check.Definition;
                if (!loaded.comingSoon && !check.BakeLand && loaded.landNations != null && loaded.landNations.Count > 0 && !LandLoads(dir))
                    check.BakeLand = true;
                if (!loaded.comingSoon && !check.BakeSectors && loaded.sectors != null && loaded.sectors.Count > 0 && !SectorsLoad(dir))
                    check.BakeSectors = true;
                string staging = Path.Combine(dir, ".editor-save-" + Guid.NewGuid().ToString("N"));
                // (campaign.json's new text written to its temporary file first: what can fail in writing it (a full disk) fails before any
                // bake is moved. The bakes are then moved in with their old files kept as .prev, and put back if campaign.json can't be
                // moved into place, so that the campaign file and its bakes always change together.)
                string temporary = null, regionsTemporary = null, regionsTarget = null, sealTemporary = null, hullTemporary = null;
                var moved = new List<(string Target, string Previous)>();
                // ((Campaign editor 1.1, P2a) The sidecars the page sent: "null" takes the file away, any other text replaces it.)
                bool sealGone = pair.SealSpotsText == "null", hullGone = pair.HullNamesText == "null";
                try
                {
                    temporary = PrepareCampaign(dir, check.Parsed);
                    if (pair.HullNamesText != null && !hullGone)
                        hullTemporary = PrepareSidecar(dir, CampaignDefinition.HullNamesFile, pair.HullNamesText);
                    // ((Campaign editor 1.1, P1) The SEAL spots of the places this save changes worked out first (EditorSeal): what fails
                    // there fails before anything is moved.)
                    string sealText = null;
                    // ((P2a) A campaign not playable yet has no places worked out: the page's file written as it sent it, in SealBake's style.)
                    if (!sealGone && loaded.comingSoon && pair.SealSpotsText != null)
                        sealText = JsonConvert.SerializeObject(new SortedDictionary<string, double[]>(
                            JsonConvert.DeserializeObject<Dictionary<string, double[]>>(pair.SealSpotsText) ?? new Dictionary<string, double[]>(), StringComparer.Ordinal), Formatting.Indented) + Environment.NewLine;
                    else if (!sealGone && !loaded.comingSoon)
                    {
                        try
                        {
                            sealText = SealSpotsAfter(dir, loaded, out int sealBaked, out int sealDropped, pair.SealSpotsText);
                        }
                        catch (Exception e) when (!(e is OutOfMemoryException))
                        {
                            check.Errors.Add($"The SEAL team's landing places could not be worked out, nothing was saved: {e.Message}");
                            return Json(Saved(check, baked, timer, keepBakeNotes: true));
                        }
                    }
                    if (sealText != null)
                    {
                        sealTemporary = Path.Combine(dir, Admiralty.SealSpotsFile) + ".tmp";
                        File.WriteAllText(sealTemporary, sealText, Utf8);
                    }
                    if (pair.Regions != null)
                    {
                        regionsTemporary = PrepareRegions(dir, pair);
                        regionsTarget = Path.Combine(Path.GetDirectoryName(dir), pair.RegionsFile);
                    }
                    if (check.BakeLand || check.BakeSectors)
                    lock (_bakeLock)
                    {
                        // (One bake at a time, a new campaign's too: EditorNew.)
                        Directory.CreateDirectory(staging);
                        CampaignDefinition definition = check.Definition;
                        Heightmap heights = Geo.Heightmap.Load(definition.bounds, Options.HeightmapPath).Carve(definition.straits);
                        string heightsHash = HeightmapHash();
                        if (check.BakeLand)
                        {
                            try
                            {
                                // ((1.0.1 package 7) The land's own heights: only the straits that cut the land carved.)
                                LandBaker.BakeCampaign(definition, LandBaker.LandHeights(definition, Options.HeightmapPath), heightsHash, Options.WorldFolder, staging);
                            }
                            catch (Exception e) when (!(e is OutOfMemoryException))
                            {
                                check.Errors.Add($"The land bake failed, nothing was saved: {e.Message}");
                            }
                        }
                        if (check.BakeSectors && check.Ok)
                        {
                            try
                            {
                                SectorMap sectors = SectorMap.Bake(definition, heights);
                                sectors.HeightmapHash = heightsHash;
                                sectors.ToolHash = SectorBakerHash;
                                sectors.Note = $"SectorBake rules {SectorMap.RulesVersion}";
                                sectors.Write(staging);
                            }
                            catch (Exception e) when (!(e is OutOfMemoryException))
                            {
                                check.Errors.Add($"The sector bake failed, nothing was saved: {e.Message}");
                            }
                        }
                        if (!check.Ok)
                            return Json(Saved(check, baked, timer, keepBakeNotes: true));
                        foreach (string file in Directory.GetFiles(staging))
                        {
                            string target = Path.Combine(dir, Path.GetFileName(file)), previous = target + ".prev";
                            bool had = File.Exists(target);
                            Replace(file, target, had ? previous : null);
                            moved.Add((target, had ? previous : null));
                        }
                        baked["land"] = check.BakeLand;
                        baked["sectors"] = check.BakeSectors;
                    }
                    // ((Campaign editor 1.1, P1) A campaign with no country on land is a war at sea, but LandMap.For still loads a land bake
                    // left in its folder from when it had land: taken away with this save, all or nothing (kept as .prev, put back with the
                    // bakes if campaign.json can't be moved into place, deleted after).)
                    if (!loaded.comingSoon && (loaded.landNations == null || loaded.landNations.Count == 0))
                        foreach (string target in LandLeftOver(dir))
                        {
                            string previous = target + ".prev";
                            if (File.Exists(previous))
                                File.Delete(previous);
                            File.Move(target, previous);
                            moved.Add((target, previous));
                        }
                    if (sealTemporary != null)
                    {
                        string target = Path.Combine(dir, Admiralty.SealSpotsFile);
                        // ((P2a) A file the folder hadn't: taken away again if campaign.json can't be moved into place.)
                        bool had = File.Exists(target);
                        Replace(sealTemporary, target, had ? target + ".prev" : null);
                        sealTemporary = null;
                        moved.Add((target, had ? target + ".prev" : null));
                        baked["sealSpots"] = true;
                    }
                    // ((Campaign editor 1.1, P2a) The hull names as sent, or either sidecar taken away, as a bake is: put back if campaign.json
                    // can't be moved into place.)
                    if (hullTemporary != null)
                    {
                        string target = Path.Combine(dir, CampaignDefinition.HullNamesFile);
                        bool had = File.Exists(target);
                        Replace(hullTemporary, target, had ? target + ".prev" : null);
                        hullTemporary = null;
                        moved.Add((target, had ? target + ".prev" : null));
                        baked["hullNames"] = true;
                    }
                    foreach (var (gone, file) in new[] { (hullGone, CampaignDefinition.HullNamesFile), (sealGone, Admiralty.SealSpotsFile) })
                    {
                        string target = Path.Combine(dir, file), previous = target + ".prev";
                        if (!gone || !File.Exists(target))
                            continue;
                        if (File.Exists(previous))
                            File.Delete(previous);
                        File.Move(target, previous);
                        moved.Add((target, previous));
                    }
                    // ((Sea sectors) The regions moved in as a bake is, their old file kept as .prev: put back with the bakes if campaign.json
                    // can't be moved into place.)
                    if (regionsTemporary != null)
                    {
                        bool had = File.Exists(regionsTarget);
                        Replace(regionsTemporary, regionsTarget, had ? regionsTarget + ".prev" : null);
                        regionsTemporary = null;
                        moved.Add((regionsTarget, had ? regionsTarget + ".prev" : null));
                    }
                    CommitCampaign(dir, temporary);
                    temporary = null;
                }
                catch (Exception)
                {
                    // (campaign.json not moved into place: the old bakes and regions back, the old campaign kept with them.)
                    RestoreBakes(moved);
                    throw;
                }
                finally
                {
                    foreach (string left in new[] { temporary, regionsTemporary, sealTemporary, hullTemporary })
                        if (left != null && File.Exists(left))
                            File.Delete(left);
                    if (Directory.Exists(staging))
                        Directory.Delete(staging, true);
                }
                foreach (var (target, previous) in moved)
                {
                    if (previous == null || !File.Exists(previous))
                        continue;
                    // (The regions file before kept as .bak, as campaign.json's; the old bakes not. ((P2a fix) The hull names, written
                    // by hand, kept as .bak too, and the SEAL places when the page sent them (replaced or taken away); worked out, a bake's.)
                    string name = Path.GetFileName(target);
                    if (target == regionsTarget || name == CampaignDefinition.HullNamesFile || name == Admiralty.SealSpotsFile && pair.SealSpotsText != null)
                        Replace(previous, target + ".bak", null);
                    else
                        File.Delete(previous);
                }
                JObject answer = Saved(check, baked, timer, keepBakeNotes: false);
                if (regionsTarget != null)
                    answer["regionsFile"] = pair.RegionsFile;
                return Json(answer);
            }
        }

        // ((The Texts window) "wording" holds only what the campaign changed: an empty object or list in it (an award given back to
        // the mod's words, the last allied award removed) is left out of the file, and "wording" itself when nothing is left.)
        public static void PruneWording(JObject campaign)
        {
            if (!(campaign["wording"] is JToken wording))
                return;
            bool Empty(JToken t) => t is JObject o && !o.HasValues || t is JArray a && a.Count == 0 || t.Type == JTokenType.Null;
            void Prune(JToken t)
            {
                if (t is JObject o)
                    foreach (JProperty p in o.Properties().ToList())
                    {
                        Prune(p.Value);
                        if (Empty(p.Value))
                            p.Remove();
                    }
            }
            Prune(wording);
            if (Empty(wording))
                campaign.Remove("wording");
        }

        private static bool LandLoads(string dir)
        {
            try
            {
                return LandMap.Load(dir).BordersNote == null;
            }
            catch (Exception e) when (e is InvalidDataException || e is IOException || e is UnauthorizedAccessException)
            {
                return false;
            }
        }

        private static bool SectorsLoad(string dir)
        {
            try
            {
                SectorMap.Load(dir);
                return true;
            }
            catch (Exception e) when (e is InvalidDataException || e is IOException || e is UnauthorizedAccessException)
            {
                return false;
            }
        }

        private static JObject Saved(EditorCheck check, JObject baked, Stopwatch timer, bool keepBakeNotes)
        {
            JObject answer = check.Answer(keepBakeNotes);
            answer["baked"] = baked;
            answer["ms"] = timer.ElapsedMilliseconds;
            return answer;
        }

        // campaign.json's new text written in the house style to its temporary file, keeping the file's own line ends and, where a number
        // holds the value it had, its text there ("78.0" stays "78.0" though the page sends 78): the temporary file's path.
        private static string PrepareCampaign(string dir, JToken parsed)
        {
            string target = Path.Combine(dir, CampaignFile), temporary = target + ".tmp";
            string old = File.Exists(target) ? File.ReadAllText(target) : null;
            string newline = old != null && old.Contains("\r\n") ? "\r\n" : "\n";
            KeepNumbersOf(parsed, old);
            File.WriteAllText(temporary, EditorJson.HouseStyle(parsed, newline), Utf8);
            return temporary;
        }

        // ((Campaign editor 1.1, P2a) A sidecar's new text (hull_names.json) written in the house style to its temporary file, keeping the old
        // file's line ends and number text as campaign.json's: the temporary file's path.)
        private static string PrepareSidecar(string dir, string file, string text)
        {
            string target = Path.Combine(dir, file), temporary = target + ".tmp";
            string old = File.Exists(target) ? File.ReadAllText(target) : null;
            JToken parsed = EditorJson.Parse(text);
            KeepNumbersOf(parsed, old);
            File.WriteAllText(temporary, EditorJson.HouseStyle(parsed, old != null && old.Contains("\r\n") ? "\r\n" : "\n"), Utf8);
            return temporary;
        }

        // The temporary file moved into place, the one before kept as campaign.json.bak.
        private static void CommitCampaign(string dir, string temporary)
        {
            string target = Path.Combine(dir, CampaignFile);
            Replace(temporary, target, target + ".bak");
        }

        private static void KeepNumbersOf(JToken parsed, string oldText)
        {
            if (oldText == null)
                return;
            try
            {
                EditorJson.KeepNumberText(parsed, EditorJson.Parse(oldText));
            }
            catch (JsonException)
            {
                // (The file before doesn't parse: nothing to keep.)
            }
        }

        // The bakes moved in by a save that then failed put back as they were: each from its .prev, or taken away when there was none.
        private static void RestoreBakes(List<(string Target, string Previous)> moved)
        {
            foreach (var (target, previous) in moved)
            {
                try
                {
                    if (previous != null && File.Exists(previous))
                        Replace(previous, target, null);
                    else if (previous == null && File.Exists(target))
                        File.Delete(target);
                }
                catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
                {
                    // (Left as it is: the next save sees the bake stale and makes it again.)
                }
            }
        }

        // `source` moved to `target` (replacing it, the old one kept as `backup` when given).
        private static void Replace(string source, string target, string backup)
        {
            if (!File.Exists(target))
            {
                File.Move(source, target);
                return;
            }
            if (backup != null && File.Exists(backup))
                File.Delete(backup);
            File.Replace(source, target, backup);
        }

        // ---- Copy ----

        // The longest folder name a copy may have (the shipped ones are at most 30).
        public const int MaxCopyFolder = 40;

        private sealed class CopyRequest
        {
            public string from, folder, name;
        }

        // A campaign copied under the player's campaigns as `folder`, named `name`: its files (its bakes still current: neither the name nor
        // the id is an input of them), an id of its own (so that its saves are its own), and its own sea regions file (each player's
        // campaign carries one, so that reshaping its sectors changes no other campaign). Refused, leaving nothing, if the copy doesn't load.
        private EditorResponse Copy(string text)
        {
            CopyRequest request;
            try
            {
                request = JsonConvert.DeserializeObject<CopyRequest>(text);
            }
            catch (JsonException e)
            {
                return Error(400, $"the copy's request isn't JSON: {e.Message}");
            }
            // ((Campaign setup) The same rules and words as a new campaign's folder: FolderRefused.)
            if (FolderRefused(request?.folder) is string badFolder)
                return Error(400, badFolder);
            if (string.IsNullOrWhiteSpace(request.name))
                return Error(400, "the copy needs a name.");
            if (string.IsNullOrEmpty(Options.PlayerRoot))
                return Error(403, "this host keeps no campaigns of the player's.");
            var source = Find(request.from);
            if (source == null)
                return Error(404, $"no campaign \"{request.from}\" to copy.");
            lock (_writeLock)
            {
                if (Find(request.folder) != null || Roots().Any(r => Directory.Exists(Path.Combine(r.Root, request.folder))))
                    return Error(409, $"there is already a campaign \"{request.folder}\": choose another folder name.");
                string root = Path.GetFullPath(Options.PlayerRoot), dir = Path.Combine(root, request.folder);
                JObject campaign;
                try
                {
                    campaign = EditorJson.Parse(File.ReadAllText(Path.Combine(source.Value.Dir, CampaignFile))) as JObject
                               ?? throw new InvalidDataException($"{CampaignFile} of \"{request.from}\" is not one object.");
                }
                catch (JsonException e)
                {
                    return Error(422, $"\"{request.from}\" can't be copied: {e.Message}");
                }
                string regionsCopy = null;
                if (campaign["seaRegions"]?.Type == JTokenType.String)
                {
                    // (A file name beside the campaign folders only, as CampaignAnswer and Regions take it: never a path out of the roots.)
                    string named = ((string)campaign["seaRegions"]).Trim();
                    if (!ValidFolderName(named))
                        return Error(422, $"\"{request.from}\" names the sea regions file \"{named}\", which isn't a file name beside the campaign folders.");
                    string regions = Path.Combine(Path.GetDirectoryName(source.Value.Dir), named);
                    regionsCopy = $"sea_regions_{request.folder}.json";
                    if (File.Exists(Path.Combine(root, regionsCopy)))
                        return Error(409, $"there is already a sea regions file {regionsCopy}: choose another folder name.");
                    if (!File.Exists(regions))
                        return Error(422, $"\"{request.from}\" names the sea regions file {campaign["seaRegions"]}, which isn't there.");
                    Directory.CreateDirectory(root);
                    File.Copy(regions, Path.Combine(root, regionsCopy));
                    campaign["seaRegions"] = regionsCopy;
                }
                campaign["name"] = request.name.Trim();
                // (An id of its own, so that its saves and generated files never mix with the original's.)
                campaign["id"] = MyCampaigns.IdPrefix + request.folder;
                try
                {
                    Directory.CreateDirectory(dir);
                    foreach (string file in Directory.GetFiles(source.Value.Dir))
                    {
                        string name = Path.GetFileName(file);
                        if (name != CampaignFile && !name.EndsWith(".bak", StringComparison.OrdinalIgnoreCase) && !name.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase)
                            && !name.EndsWith(".prev", StringComparison.OrdinalIgnoreCase))
                            File.Copy(file, Path.Combine(dir, name));
                    }
                    File.WriteAllText(Path.Combine(dir, CampaignFile), EditorJson.HouseStyle(campaign), Utf8);
                    CampaignDefinition.Load(Path.Combine(dir, CampaignFile));
                }
                catch (Exception e) when (!(e is OutOfMemoryException))
                {
                    if (Directory.Exists(dir))
                        Directory.Delete(dir, true);
                    if (regionsCopy != null && File.Exists(Path.Combine(root, regionsCopy)))
                        File.Delete(Path.Combine(root, regionsCopy));
                    return Error(422, $"the copy doesn't load, nothing was kept: {e.Message}");
                }
                return Json(new JObject { ["folder"] = request.folder });
            }
        }

        // ---- Delete (the developer's host only) ----

        // ((The Texts window) The page's test suite cleans up after itself: a player's copy, named "mine.<folder>" (so that no
        // shipped campaign can ever be meant), removed with its own sea regions file "sea_regions_<folder>.json" when no other campaign names
        // it. Only when the host allows it (EditorOptions.AllowDelete): the game's server never answers it.)
        private EditorResponse DeleteCopy(string key)
        {
            if (key == null || !key.StartsWith(MyCampaigns.IdPrefix, StringComparison.Ordinal) || !ValidFolderName(key) || string.IsNullOrEmpty(Options.PlayerRoot))
                return Error(400, $"\"{key}\": only a copy of the player's is removed, named \"{MyCampaigns.IdPrefix}<folder>\".");
            var found = Find(key);
            if (found == null || !found.Value.Mine)
                return Error(404, $"no campaign of the player's \"{key}\".");
            lock (_writeLock)
            {
                string dir = found.Value.Dir, root = Path.GetDirectoryName(dir), folder = Path.GetFileName(dir);
                string regions = RegionsFileOf(File.ReadAllText(Path.Combine(dir, CampaignFile)));
                Directory.Delete(dir, true);
                bool own = regions != null && string.Equals(regions, $"sea_regions_{folder}.json", StringComparison.OrdinalIgnoreCase) && ValidFolderName(regions);
                if (own && SharingRegions(root, regions).Count == 0 && File.Exists(Path.Combine(root, regions)))
                {
                    File.Delete(Path.Combine(root, regions));
                    if (File.Exists(Path.Combine(root, regions + ".bak")))
                        File.Delete(Path.Combine(root, regions + ".bak"));
                }
                else
                    own = false;
                return Json(new JObject { ["ok"] = true, ["folder"] = folder, ["regionsFile"] = own ? (JToken)regions : JValue.CreateNull() });
            }
        }

        // ---- Sea regions (package 2) ----

        // The campaign's own sea regions file written (house style, through a temporary file, the one before kept as .bak). Refused when the
        // campaign names none, or shares it with another campaign (saved as its own copy first), or the regions don't read as the loader
        // reads them. The sector bake is then stale: the next save bakes it again.
        private EditorResponse Regions(string dir, bool mine, string text)
        {
            if (!mine && !Options.WriteShipped)
                return Error(403, "The mod's own campaigns can't be changed here: save it as your own copy.");
            string root = Path.GetDirectoryName(dir), regionsFile = RegionsFileOf(File.ReadAllText(Path.Combine(dir, CampaignFile)));
            if (regionsFile == null || !ValidFolderName(regionsFile))
                return Error(409, "this campaign names no sea regions file (\"seaRegions\") of its own.");
            List<string> others = SharingRegions(root, regionsFile).Where(o => o != Path.GetFileName(dir)).ToList();
            if (others.Count > 0)
                return Error(409, $"{regionsFile} is shared with {string.Join(", ", others)}: give this campaign its own first.");
            JToken parsed;
            try
            {
                parsed = EditorJson.Parse(text);
                if (!(parsed is JObject) || JsonConvert.DeserializeObject<SeaRegionsDefinition>(text) == null)
                    return Error(400, "the sea regions must be one object { ... }.");
            }
            catch (JsonException e)
            {
                return Error(400, $"the sea regions aren't JSON the game reads: {e.Message}");
            }
            lock (_writeLock)
            {
                string target = Path.Combine(root, regionsFile), temporary = target + ".tmp", backup = target + ".bak";
                bool had = File.Exists(target);
                if (had)
                {
                    try
                    {
                        EditorJson.KeepNumberText(parsed, EditorJson.Parse(File.ReadAllText(target)));
                    }
                    catch (JsonException)
                    {
                    }
                }
                File.WriteAllText(temporary, EditorJson.HouseStyle(parsed), Utf8);
                Replace(temporary, target, had ? backup : null);
                // (The saved campaign.json must still load with these regions (each region in a fleet of each side, no fleet naming a region
                // that's gone): else the old file put back and the change refused. A region added or taken from a fleet changes both files,
                // which this request alone can't do.)
                try
                {
                    CampaignDefinition.Load(Path.Combine(dir, CampaignFile));
                }
                catch (Exception e) when (!(e is OutOfMemoryException))
                {
                    if (had)
                        Replace(backup, target, null);
                    else
                        File.Delete(target);
                    return Error(422, $"the campaign wouldn't load with these sea regions, nothing was changed: {e.Message}");
                }
            }
            return Json(new JObject { ["ok"] = true, ["file"] = regionsFile });
        }
    }
}
