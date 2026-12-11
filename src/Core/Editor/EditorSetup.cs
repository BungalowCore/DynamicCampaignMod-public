using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Sim;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace DynamicCampaignMod.Core.Editor
{
    // ((Campaign setup) What the loader passes but the game then plays otherwise than the designer may think, said in the check as
    // the game behaves: a side the start can't be made for (an error: the menu would list a campaign that doesn't start), and for a campaign
    // still being made (a new one on an empty map has neither bases nor forces) what it still lacks, each a warning naming what the game does.
    // Also the setup's own: a missing start, a side without a name, points below 0, theatre map names the mod hasn't, a view off the theatre,
    // and a land grid moved or a theatre changed under games already saved.)
    internal sealed partial class EditorApi
    {
        private void CheckSetup(string dir, CampaignDefinition d, EditorCheck check)
        {
            // (The start the war begins at: left out, the game reads the first day of year 1.)
            if (check.Parsed is JObject raw && raw["start"] == null)
                check.Warnings.Add($"{CampaignFile} has no \"start\": the war would begin on 1 January of the year 1.");
            IReadOnlyList<string> nations = Options.Nations?.Invoke();
            foreach (SideDefinition side in d.sides)
            {
                string name = string.IsNullOrWhiteSpace(side.name) ? side.id : side.name.Trim();
                // (Game/Session/TriassicCampaignFiles writes the player's first nation into the game's own campaign files: with none the start
                // fails, and the start screen offers the side all the same.)
                if (side.Playable && (side.nations == null || side.nations.Count == 0))
                    check.Errors.Add($"\"{name}\" has no nation: the game can't start the campaign with it as the player's side.");
                if (string.IsNullOrWhiteSpace(side.name))
                    check.Warnings.Add($"The side \"{side.id}\" has no name: the start screen and the messages show none.");
                if (nations != null && nations.Count > 0)
                    foreach (string unknown in (side.nations ?? new List<string>()).Where(n => !nations.Contains(n)).Distinct())
                        check.Warnings.Add($"\"{name}\" has the nation \"{unknown}\", which this game doesn't have.");
                if (side.startingPoints < 0)
                    check.Warnings.Add($"\"{name}\" starts with {side.startingPoints} points: below 0, it can buy nothing until its income makes them up.");
            }
            // (Data/MapNames.FileFor: the campaign's own map_names.json, else the mod's theatre file "mapNames" names; none, the map draws the
            // campaign's "labels" alone.)
            if (!string.IsNullOrWhiteSpace(d.mapNames) && MapNamesDefinition.FileFor(Path.Combine(dir, CampaignFile), d.mapNames) == null)
                check.Warnings.Add($"\"mapNames\" is \"{d.mapNames}\", a theatre the mod has no map names for: the map shows the campaign's own labels only.");
            // (Game/Session/CampaignSession: the campaign map opens on "view", wherever it is.)
            if (d.ViewAuthored && !d.bounds.Contains(d.view.lat, d.bounds.Continuous(d.view.lon)))
                check.Warnings.Add($"The opening view ({d.view.lat:0.##}, {d.view.lon:0.##}) is outside the theatre: the campaign map opens there.");
            CheckStartLacks(d, check);
            CheckTables(d, check);
            CheckFlags(d, check);
            CheckLandMoved(dir, d, check);
        }

        // ((Campaign editor 1.1) A played side with an empty shop, no ranks or no shipyard: the game starts it, and plays
        // it so.
        // - shop: the Shipyard offers the side's own catalogue rows only (Sim/Shipyards.CatalogueOf);
        // - ranks: a side with none has the one rank "Commander" at 0 renown (Shipyards.RanksOf), and the shop's tier a side may order is its
        //   rank's index (Shipyards.TierOf, RankOf: in Career too, capped at the last rank), so only tier 0 ever opens;
        // - yards: with none of its nations in "yards", a nation's new ships join the fleet by default at the side's first depot of that
        //   nation, else its first depot (Shipyards.YardFor; the player may pick another when ordering: ChoiceYards, ChoiceFleets); with no
        //   depot at all YardFor is null and the order is refused ("No depot left to requisition ships.", Shipyards.Order; the Shipyard panel's
        //   "No depot left: nothing can be requisitioned.", ProcurementViewModel).)
        private static void CheckTables(CampaignDefinition d, EditorCheck check)
        {
            foreach (SideDefinition side in d.sides.Where(s => s.Playable))
            {
                string name = string.IsNullOrWhiteSpace(side.name) ? side.id : side.name.Trim();
                if (!d.catalogue.Any(e => e.side == side.id))
                    check.Warnings.Add($"\"{name}\" can buy nothing: Tables › What can be bought has no row for it, so its Shipyard has nothing to order.");
                if (!(d.ranks.TryGetValue(side.id, out List<RankDefinition> ranks) && ranks.Count > 0))
                    check.Warnings.Add($"\"{name}\" has no ranks in Tables › Ranks: the game gives it the one rank \"Commander\", so only tier 0 of What can be bought ever opens.");
                if (!(side.nations ?? new List<string>()).Any(n => d.YardsOf(n).Count > 0))
                    check.Warnings.Add($"\"{name}\" has no shipyard in Tables › Shipyards: by default the ships it buys join the fleet at its first depot of their nation, else at its first depot (the player may pick another when ordering); with no depot at all, nothing can be requisitioned.");
            }
        }

        // ((Campaign editor 1.1) A ship or aircraft in a force whose game nations are none of its side's. The game accepts any
        // nation of the side at any base (a US F-15C at a Norwegian field flies the US flag), and gives a unit of a nation that is not on its side
        // its side's flag: Sim/Flags.OfShip and OfAircraft through CampaignState.NationOf (State/CampaignState.cs:536-540), which turns a nation
        // not among the side's into the side's first. Only such units are said, with the flag the game gives them: a ship the force's own
        // "nation" (else the side's first); an aircraft the force's "nation" when it is the side's, else its catalogue row's for the side, else
        // its base's (Flags.cs:42-52). A unit the host's list doesn't know, or knows no nation of, is left alone.
        private void CheckFlags(CampaignDefinition d, EditorCheck check)
        {
            IReadOnlyList<EditorUnit> units = Options.Units?.Invoke();
            if (units == null || units.Count == 0)
                return;
            var byId = new Dictionary<string, EditorUnit>(StringComparer.Ordinal);
            foreach (EditorUnit u in units)
                if (u?.id != null && !byId.ContainsKey(u.id))
                    byId[u.id] = u;
            foreach (ForceDefinition f in d.forces.Where(f => f.type != ForceType.Ground))
            {
                SideDefinition side = d.Side(f.side);
                List<string> own = side?.nations ?? new List<string>();
                if (side == null || own.Count == 0)
                    continue;
                string NationOf(string n) => n != null && own.Contains(n) ? n : own[0];
                foreach (string spec in f.units.Distinct())
                {
                    string id = ForceDefinition.ParseUnit(spec).Unit;
                    if (!byId.TryGetValue(id ?? "", out EditorUnit u) || u.nations == null || u.nations.Count == 0 || u.nations.Any(own.Contains))
                        continue;
                    string flag = f.type == ForceType.Air
                        ? (!string.IsNullOrEmpty(f.nation) && own.Contains(f.nation) ? f.nation
                            : NationOf(d.catalogue.FirstOrDefault(e => e.unit == id && e.side == f.side && !string.IsNullOrEmpty(e.nation))?.nation ?? d.Base(f.@base)?.nation))
                        : NationOf(string.IsNullOrEmpty(f.nation) ? own[0] : f.nation);
                    string sideName = string.IsNullOrWhiteSpace(side.name) ? side.id : side.name.Trim();
                    check.Warnings.Add($"\"{f.name}\" has the {u.name ?? id} ({string.Join(", ", u.nations)}), of no nation of \"{sideName}\": the game flies it under the flag of {flag}.");
                }
            }
        }

        // A campaign the game starts, but plays otherwise than a finished one: no bases (no points, nothing to take, Sim/Victory), a side
        // that holds at the start every base it must hold to win (Victory.Check gives it the war in the first hour), a side with no forces.
        private static void CheckStartLacks(CampaignDefinition d, EditorCheck check)
        {
            string NameOf(SideDefinition s) => string.IsNullOrWhiteSpace(s.name) ? s.id : s.name.Trim();
            if (d.bases.Count == 0)
                check.Warnings.Add("No bases yet: neither side earns points, and no side can win by taking bases.");
            else
                foreach (SideDefinition side in d.sides)
                {
                    // (Victory.Objectives and Achieved, with every base its own side's as StateFactory starts them.)
                    List<BaseDefinition> objectives = d.bases.Where(b => !(b.homeland && b.side != side.id) && !b.IsObjectiveExemptFor(side.id)).ToList();
                    if (objectives.Count > 0 && objectives.All(b => b.side == side.id))
                        check.Warnings.Add($"\"{NameOf(side)}\" holds every base it needs to win from the start: the game gives it the victory in the first hour "
                                           + "(give the other side a base outside its home soil whose \"notObjectiveFor\" doesn't name this side).");
                }
            // (Sim/Fronts/LandFronts.Start raises every division of the order of battle as its side's troops, when the land is baked, which
            // "landNations" asks for: a side with divisions there has forces at the start, ships or none.)
            bool landWar = d.landNations != null && d.landNations.Count > 0;
            foreach (SideDefinition side in d.sides)
                if (!d.forces.Any(f => f.side == side.id) && !(landWar && d.OrderOfBattle().Any(x => x.side == side.id)))
                    check.Warnings.Add($"\"{NameOf(side)}\" has no forces: no ships, aircraft or troops of its own at the start.");
        }

        // (Sim/Fronts/LandFronts, as a save is loaded: the cells it says changed hands and its divisions are found by their hex ids ("q,r") on the
        // land map as it is baked now. Moving "landGridOrigin" gives every hex another id, so a saved game finds its taken land and its divisions
        // at other places; a smaller theatre leaves cells past its new edge out, and what a save holds there is forgotten.) Said against the
        // campaign as it is on disk, whose saves there may be.
        private static void CheckLandMoved(string dir, CampaignDefinition d, EditorCheck check)
        {
            JObject old;
            try
            {
                string file = Path.Combine(dir, CampaignFile);
                old = File.Exists(file) ? EditorJson.Parse(File.ReadAllText(file)) as JObject : null;
            }
            catch (Exception e) when (e is JsonException || e is IOException || e is UnauthorizedAccessException)
            {
                return;
            }
            if (!(old?["landNations"] is JObject was) || !was.HasValues)
                return;
            // (A country no longer a side's, made neutral or taken out: the bake leaves its hexes out as it does past a theatre's edge, so a
            // saved game forgets the land taken there just the same.)
            var gone = was.Properties()
                .Where(p => p.Value.Type == JTokenType.String && (string)p.Value != CampaignDefinition.NeutralLand)
                .Select(p => p.Name)
                .Where(c => d.LandSideOf(c) == null)
                .ToList();
            if (gone.Count > 0)
                check.Warnings.Add($"{string.Join(", ", gone)} {(gone.Count == 1 ? "is" : "are")} no longer a side's land: games already saved of this campaign forget the land they took there, "
                                   + "and their divisions there are moved to the nearest land their side holds.");
            if (d.landNations == null || d.landNations.Count == 0)
                return;
            double[] Pair(JToken t) => t is JArray a && a.Count == 2 && a.All(v => v.Type == JTokenType.Float || v.Type == JTokenType.Integer) ? a.Select(v => (double)v).ToArray() : null;
            double[] origin = Pair(old["landGridOrigin"]);
            if (origin != null && d.landGridOrigin != null && (origin[0] != d.landGridOrigin[0] || origin[1] != d.landGridOrigin[1]))
                check.Warnings.Add($"\"landGridOrigin\" moved from [{origin[0]}, {origin[1]}]: every land hex gets another id, and games already saved of this campaign "
                                   + "would find the land they took and their divisions at other places.");
            if (old["bounds"] is JObject b && new[] { "latMin", "latMax", "lonMin", "lonMax" }.All(k => b[k] != null && (b[k].Type == JTokenType.Float || b[k].Type == JTokenType.Integer)))
            {
                bool smaller = (double)b["latMin"] < d.bounds.latMin || (double)b["latMax"] > d.bounds.latMax || (double)b["lonMin"] < d.bounds.lonMin || (double)b["lonMax"] > d.bounds.lonMax;
                if (smaller)
                    check.Warnings.Add("The theatre no longer reaches as far as it did: games already saved of this campaign forget the land they took past its new edge, "
                                       + "and their divisions there are moved to the nearest land their side holds.");
            }
        }

        // (The land map baked current but with no cell: none of the sides' countries has land inside the theatre. The game then has no land
        // war (LandFronts runs on the cells there are): a war at sea.)
        private static void CheckLandEmpty(string dir, CampaignDefinition d, EditorCheck check)
        {
            if (check.BakeLand || d.landNations == null || d.landNations.Count == 0 || LandCellCount(Path.Combine(dir, LandMap.TableFile)) != 0)
                return;
            check.Warnings.Add("None of the sides' countries has land inside the theatre: the game plays it as a war at sea, with no land war.");
        }

        // The cells a land_cells.bin holds, from its header alone; -1 when it can't be read.
        public static int LandCellCount(string file)
        {
            try
            {
                using (var reader = new BinaryReader(File.OpenRead(file), Encoding.UTF8))
                {
                    if (Encoding.ASCII.GetString(reader.ReadBytes(8)) != "DCMLAND1" || reader.ReadInt32() != LandMap.FormatVersion)
                        return -1;
                    // (LandMap.Write: six strings, the origin, the window, the countries, then the cells' count.)
                    for (int i = 0; i < 6; i++)
                        reader.ReadString();
                    reader.ReadDouble();
                    reader.ReadDouble();
                    for (int i = 0; i < 4; i++)
                        reader.ReadInt32();
                    int countries = reader.ReadInt32();
                    if (countries < 0 || countries > short.MaxValue)
                        return -1;
                    for (int i = 0; i < countries; i++)
                    {
                        reader.ReadString();
                        reader.ReadString();
                    }
                    return reader.ReadInt32();
                }
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException || e is DecoderFallbackException || e is FormatException || e is ArgumentException)
            {
                return -1;
            }
        }
    }
}
