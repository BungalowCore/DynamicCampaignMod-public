using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json;
using Newtonsoft.Json.Converters;

namespace DynamicCampaignMod.Core.Data
{
    // The static description of a campaign, read from dynamic_campaigns/<id>/campaign.json.
    // Field names match the JSON keys.
    public class CampaignDefinition
    {
        public string name;

        // ((M1f) A campaign's name without the mod's "DCM " prefix (the prefix stays in the game's Campaign menu, which lists the
        // game's campaigns beside ours): "Pacific 1985: Red Tide", for the setup screen's title.)
        public static string WithoutPrefix(string name) =>
            name != null && name.StartsWith("DCM ", StringComparison.Ordinal) ? name.Substring(4).TrimStart() : name;

        public string description;
        public DateTime start;
        // (0.25: difficulty stars, out of 5, shown for each campaign: Island by Island 2, Red Tide 4) The campaign's own
        // difficulty rating, 1 to 5 stars: the game's Campaign menu shows them (Mission.Difficulty, stars × 20) and the start screen
        // under the title. It is the campaign's, apart from the difficulty level (Normal) the player plays it at. 0 (left out): unrated.
        public int stars;
        public const int MaxStars = 5;
        // (0.25: the Atlantic 1970 campaigns blank for now, listed on the start screen, greyed 'Coming soon') A campaign not
        // playable yet: its campaign.json is the header only (id, name, description, start, the sides with the player's, stars). Listed
        // in the Campaign menu as "(coming soon)"; its start screen shows it greyed, START disabled; StateFactory refuses it. Only its
        // header is validated (no bounds, bases or forces to check).
        public bool comingSoon;

        // (0.25: the campaigns renamed) What the campaign's chance is seeded by (the weather, the supply start shares and convoy draws,
        // the opening's voice, intelligence picks, the AI's daily draws): campaign.json "seed", else its name. The two Pacific campaigns keep
        // their old names here, so the rename changes nothing in play, in the tests or in a save carried on.
        public string seed;
        [JsonIgnore] public string Seed => string.IsNullOrWhiteSpace(seed) ? name : seed;
        // (Rework C1: which theatre a campaign uses, from its bounds or a campaign.json field) The weather's climatology
        // (Sim/Weather/WeatherClimate): "pacific" or "atlantic" (refused otherwise, at load); left out: from the bounds
        // (WeatherTheatre.Of: centred between 100 W and 60 E, the Atlantic's; else the Pacific's).
        public string weather;
        // ((F13: a campaign opts in) The theatre's map names it draws (Core/Data/MapNames: mod/map_names/<mapNames>.json,
        // "pacific" or "atlantic"); left out, only its own map_names.json beside campaign.json, else its "labels" as before.
        public string mapNames;

        // "Difficulty 2 of 5" (the start screen's tooltip); null when unrated.
        [JsonIgnore] public string StarsText => stars > 0 ? $"Difficulty {stars} of {MaxStars}" : null;

        // The tutorial: at the top of the Campaign menu.
        public bool tutorial;

        // (The Campaign menu by theatre) The name before its colon, "DCM Pacific 1985"; the tutorial's "", first (Game/Patches/CampaignMenuPatch sorts on it).
        [JsonIgnore] public string MenuTheatre => tutorial ? "" : (name ?? "").Split(':')[0].Trim();

        public GeoBounds bounds;
        public MapViewDefinition view;
        // ((Globe map, step 1) campaign.json gave "view" (false: the theatre's middle filled in at load, Validate).)
        [JsonIgnore] public bool ViewAuthored;
        // The sides; the player chooses one on the start screen (CampaignState.PlayerSideId, the first playable by default; 0.25: an "aiOnly"
        // side is not offered).
        public List<SideDefinition> sides = new List<SideDefinition>();
        public List<BaseDefinition> bases = new List<BaseDefinition>();
        public List<MapLabelDefinition> labels = new List<MapLabelDefinition>();
        public List<ForceDefinition> forces = new List<ForceDefinition>();
        // Standing patrol orders for the AI (whichever side it commands): a surface force that sails its points in a loop.
        public List<PatrolDefinition> patrols = new List<PatrolDefinition>();
        // Landings already under way when the campaign begins (0.19; the AI's, whichever side it commands; 0.25: or the player's own, the red
        // campaign's, which wait for the player's order): a landing force at sea with troops aboard and its escort, sailing for an enemy base.
        public List<InvasionDefinition> invasions = new List<InvasionDefinition>();
        // ((Rework P6, A1) The game master's big landings, in their order (EnemyLandingDefinition), and the places of its distractions
        // (EnemyDistractionDefinition); left out: none (the game master picks its own targets from the start: P6 rule 2).)
        public List<EnemyLandingDefinition> enemyLandings = new List<EnemyLandingDefinition>();
        public List<EnemyDistractionDefinition> enemyDistractions = new List<EnemyDistractionDefinition>();
        // ((Rework P6, A1) By side, its bases outside its homeland that the other side's game master may land on
        // (Red Tide's Korsakov, Cam Ranh; Red Storm Rising's Alexandria, Tartus): a side named here has its homeland spared, no big landing on
        // any base or beach inside its "territories" but these (EnemyLandingPlaces.Homeland). Left out: no side's homeland is spared.
        public Dictionary<string, List<string>> outposts = new Dictionary<string, List<string>>();
        // ((Rework P6, A1) What loading left out of the lists above, and why (logged by the game: CampaignSession); empty when all is well.)
        [JsonIgnore] public readonly List<string> LoadNotes = new List<string>();
        // The AI's side (0.19): no ranks; the catalogue tiers it may order, by days of war.
        public AiDefinition ai = new AiDefinition();
        // Each side's ranks, lowest first (by side id): renown brings promotion, and each rank unlocks the next
        // tier of the catalogue.
        public Dictionary<string, List<RankDefinition>> ranks = new Dictionary<string, List<RankDefinition>>();
        // Where each nation's new ships and aircraft join the fleet (by nation, a depot's base id; Sim/Shipyards.YardFor). Since
        // 0.20 (Cam Ranh for Soviet and Chinese ships, Vladivostok too close to Japan and easily blockaded) a
        // list, "vladivostok, cam_ranh": ships are built at the safest of them, aircraft at the first's airfield.
        public Dictionary<string, string> yards = new Dictionary<string, string>();

        // A nation's yards (base ids, in campaign.json's order).
        public List<string> YardsOf(string nation) =>
            nation != null && yards.TryGetValue(nation, out string list) && list != null
                ? list.Split(',').Select(y => y.Trim()).Where(y => y.Length > 0).ToList()
                : new List<string>();

        public bool IsYard(string baseId) => yards.Keys.Any(n => YardsOf(n).Contains(baseId));

        // (0.24.3: the requisition panel lets the player pick the yard for the PHM and the US frigates) Ship classes whose
        // yard the player picks when ordering, by ini name: "pearl_harbor, yokosuka, sydney" (those the side holds are offered:
        // Sim/Shipyards.ChoiceYards). A class not listed arrives at its nation's yard as before.
        public Dictionary<string, string> yardChoices = new Dictionary<string, string>();

        public List<string> YardChoicesOf(string unit) =>
            unit != null && yardChoices.TryGetValue(unit, out string list) && list != null
                ? list.Split(',').Select(y => y.Trim()).Where(y => y.Length > 0).ToList()
                : new List<string>();

        // (0.25: aircraft can be ordered for other yards, the same as ships) The yards a nation's bought aircraft can be ordered for, by nation: "US": "pearl_harbor,
        // yokosuka, sydney" (those its side holds as depots are offered, Sim/Shipyards.ChoiceYards); they are delivered to the
        // airfield by the yard picked (Shipyards.AirfieldFor). A nation not listed: its aircraft at the field by its yard, as before.
        public Dictionary<string, string> aircraftYards = new Dictionary<string, string>();

        public List<string> AircraftYardsOf(string nation) =>
            nation != null && aircraftYards != null && aircraftYards.TryGetValue(nation, out string list) && list != null
                ? list.Split(',').Select(y => y.Trim()).Where(y => y.Length > 0).ToList()
                : new List<string>();

        // Ship classes' air wings changed (0.19.1, Data/AirWings): by class, "<aircraft>": "<squadron>,<count>|..." ("" takes it off);
        // or one named ship's (0.22: Midway's F-14s replaced with F-4s), "<class> named <ship's name>", on top of its class's.
        public Dictionary<string, Dictionary<string, string>> airWings = new Dictionary<string, Dictionary<string, string>>();
        // ((Game 0.9 port) Ship classes' loadouts named: by class, the game's loadout it sails with
        // in this campaign where nothing else is asked for (a hull's own refit, a Career pick), in place of the one of the year. For a
        // class whose loadouts the game gives no dates (the Valiant: "Early", her Mk 23 and Mk 8 of 1972, where the game's default one
        // carries the Tigerfish of 1980). Read by the unit catalogue where it chooses the year's (Game/Units/UnitCatalog.StoresIn,
        // Data/WeaponLoad.StartLoadout), so the class's full load, ratings, prices and missions follow. None: the year's, as before.
        public Dictionary<string, string> loadouts = new Dictionary<string, string>();
        // ((1.0.1 package 7: CALCM allowed) Aircraft loadouts' years of service in this campaign, in place of the game's
        // LoadoutDate_<name>: by aircraft, "<loadout>": <year> (Data/LoadoutDates; the B-52G's LandAttack in 1985). None: the game's.
        public Dictionary<string, Dictionary<string, int>> loadoutDates = new Dictionary<string, Dictionary<string, int>>();
        // ((1.0.1 package 7) What left the campaign, for an older save to load: "removedBases" { "<old base>": "<the base its own go to>" }
        // and "removedUnits" [ "<unit>" ] (State/SaveMigration). None: a save naming a base no longer here is refused, as before.
        public Dictionary<string, string> removedBases = new Dictionary<string, string>();
        public List<string> removedUnits = new List<string>();
        // (0.25: the air wing kept at about 50% strength; Constellation the same rule as the Midway, but
        // more like 40%) Carriers that start the campaign understrength: by named ship, keyed as airWings ("<class> named <ship>",
        // the name as her force names her), the share of her whole wing aboard at the start (above 0, at most 1), each type rounded
        // and none she flies dropped to 0 (Sim/CarrierWings.StartShort, from StateFactory). The rest is her shortfall, made good by
        // Replace lost aircraft at a depot; never a loss (no battle, no loss log). Only the ships campaign.json starts: a carrier
        // bought later comes whole. None: every wing whole, as before.
        public Dictionary<string, double> startingWingStrength = new Dictionary<string, double>();
        // (Rework A4: named stand-ins never count) Ships campaign.json starts on another class's hull, keyed as airWings
        // ("<class> named <ship>", the name as her force names her): USS Midway on a Kitty Hawk hull, Shirane and Kurama on Haruna
        // hulls. None of them is a ship of that class for its limit (Sim/ClassLimits, HullNames.StandIn). Explicit, not guessed from
        // the names: Atlantic 1972's real hulls were named as their navies wrote them ("KNM Oslo F300", "Dostoyny"), not as the game's
        // lists do ("Oslo F300", "Dostoynyy SKR-503"; the game's spelling since audit L55, but for the 1972 designations). An ally's ship
        // on a US or Soviet class needs none: its flag isn't the class's.
        public List<string> standIns = new List<string>();

        // The share of her wing aboard at the start for a ship campaign.json starts (`unit`, named `ship` in her force); null: whole.
        // ((1.0.1) The names matched as the forces' named ships are (ShipNamed, StateFactory.ShipNames.Matches), either way
        // round: the force's "Constellation" and the hull's "Constellation CV-64" (AlliedWar asks by the hull's name) are one ship.)
        public double? StartingWingStrength(string unit, string ship)
        {
            if (ship == null)
                return null;
            foreach (var entry in startingWingStrength ?? new Dictionary<string, double>())
                if (AirWings.KeyOf(entry.Key) is var (u, s) && u == unit && s != null && (ShipNamed(ship, null, s) || ShipNamed(s, null, ship)))
                    return entry.Value;
            return null;
        }

        // A ship's game name (`full`: "Admiral Fokin RKR-118") or short name, or that name without its hull number ("Admiral Fokin") or its
        // type ("Minsk" for "TAVKR Minsk"), is `name` (case and spaces round it aside): how campaign.json may name a ship.
        public static bool ShipNamed(string full, string shortName, string name)
        {
            if (name == null)
                return false;
            bool Is(string a) => string.Equals(a?.Trim(), name.Trim(), StringComparison.OrdinalIgnoreCase);
            full ??= "";
            int last = full.LastIndexOf(' ');
            int first = full.IndexOf(' ');
            return Is(full) || Is(shortName) || last > 0 && Is(full.Substring(0, last)) || first > 0 && Is(full.Substring(first + 1));
        }
        // (0.23.1: price from the game's values) Each unit's price and kill value in points, by its ini name: the game's own
        // point values (its cache's pointvalues.csv, 0.8.4, the Default loadout's), frozen here so a game update moves nothing, with the
        // carriers' tier ladder, a landing ship's 100 a battalion it lifts and a few kept prices. A unit
        // not listed: Scoring's formula (UnitCostValue / 20, aircraft by role). Read by the unit catalogue (ShipSpec/AircraftSpec.Value).
        public Dictionary<string, double> values = new Dictionary<string, double>();
        // (0.22: replenishment ships, fuel + ammo, player only) Replenishment ships by
        // class: the fuel (t) and weapons (t, as supply weighs them: Data/SupplyClass) each carries for other ships
        // (Sim/Replenishment). A class not listed is no replenishment ship.
        public Dictionary<string, ReplenishmentDefinition> replenishment = new Dictionary<string, ReplenishmentDefinition>();
        // (0.22 R5: a KC-10 at Tokyo works the same way as the supply ships, but only to refuel aircraft) Tankers
        // by aircraft type: the jet fuel (t) each carries to give our flights in the air (Sim/Tankers), on top of its own tanks. A
        // type not listed is no tanker.
        public Dictionary<string, TankerDefinition> tankers = new Dictionary<string, TankerDefinition>();
        // What sides can order: ship classes at their shipyards, aircraft at their air bases (Sim/Shipyards). (Rework A4) A ship
        // class's "limit" (and "pool") caps it: Sim/ClassLimits.
        public List<CatalogueEntry> catalogue = new List<CatalogueEntry>();
        // (Rework A4: historical caps + our own name lists) The names new ships of a class take, in order, in the campaign's
        // year: hull_names.json beside campaign.json (HullNamesFile), read at load when there; null without one (the game's named
        // hulls alone, as before). Sim/HullNames.
        [JsonIgnore] public HullNamesDefinition hullNames;
        public const string HullNamesFile = "hull_names.json";
        // ((Rework F4: names per navy from the campaign seed) The lists the player's named commanders are drawn from: the mod's own
        // (CommanderBook: <mod>/commanders, <mod>/portraits), read at load; the built-in minimum without them.)
        [JsonIgnore] public CommanderBook commanders = CommanderBook.Builtin;
        // ((Rework M1e) The awards the player's commander earns, the mod's (AwardBook: <mod>/career/awards.json), read at load;
        // the built-in ladder without it.)
        [JsonIgnore] public AwardBook awards = AwardBook.Builtin;
        // ((Campaign editor, the Texts window) The campaign's own wording of those awards and commanders (Data/CampaignWording):
        // laid over copies of the mod's at load, into `awards` and `commanders` above. Left out: the mod's, as before.)
        public CampaignWording wording = new CampaignWording();
        // ((The Texts window) The intelligence reports' sentences its players read, by key (Intel/IntelTexts.ForCampaign: the mod's with the
        // campaign's own "texts" "intel.<name>" over them), worked out at load; and the campaign's sentences refused then (each also a load note:
        // the game uses the mod's; the editor's check refuses the campaign).)
        [JsonIgnore] public Dictionary<string, string> IntelSentences;
        [JsonIgnore] public readonly List<string> TextRefusals = new List<string>();
        // Fog of war: sides know the enemy only through their sensors (contacts). Off: everyone sees everything.
        public bool fogOfWar;
        // (0.22.1: the red Il airlift confused players, removed for now) Whether the enemy AI
        // flies airlifts (Sim/Airlift); off unless the campaign says so.
        public bool enemyAirlifts;
        // Each side's home countries (by side id), as simplified outlines: under the fog their land is always known
        // (the map shows it clear). Only land counts; the outlines may take in sea.
        public Dictionary<string, List<TerritoryDefinition>> territories = new Dictionary<string, List<TerritoryDefinition>>();
        // (Atlantic 1972: the Bosporus and the Dardanelles) Straits narrower than the heightmap's 0.05° pixel, which it shows as land:
        // each a line of [lat, lon] points down its middle, carved into the heightmap as water when the campaign loads
        // (Geo/Heightmap.Carve), so that routes, ships and the sea's checks find it open. The game's own terrain has them.
        public List<StraitDefinition> straits = new List<StraitDefinition>();
        // Neutral shipping and marine life put into battles: shipping lanes and the unit types to use.
        public TrafficDefinition traffic = new TrafficDefinition();
        // (0.22 R4: Soviet 'spy' ships with a set chance to spawn at the start of a battle based on the shipping
        // lanes) A spy ship that may be shadowing a battle (Sim/SpyShips); null: none.
        public SpyShipsDefinition spyShips;
        // Supply convoys (Sim/Supply): their merchants and escort by nation.
        public ConvoyDefinition convoys = new ConvoyDefinition();
        // Ground forces (Sim/Invasions): landing forces, the garrisons defending bases, what assault ships carry.
        public GroundDefinition ground = new GroundDefinition();
        // The campaign's story (0.19.1: more storytelling in the briefing), optional: the opening SITREP's
        // own text, by side (Sim/Story.Opening adds what the state shows).
        public StoryDefinition story = new StoryDefinition();
        // ((Tutorial lessons: locked by default, the lessons counted from the data) The tutorial's lessons
        // (Sim/Lessons), optional: each lesson's card, its ticks and what it opens, the scripted enemy pair, the last page. Null: no lessons,
        // nothing locked (every other campaign).)
        public LessonsDefinition lessons;
        // (0.25) The campaign's own words where the UI would otherwise speak of Pacific 1985: by key (the Guide's "guideWar",
        // "guideEnemy", ..., the victory texts, the shipyard's landing line; keys listed in docs/ARCHITECTURE.md), read with Text().
        public Dictionary<string, string> texts = new Dictionary<string, string>();
        // ((1.0.1 package 7: guideVictory restored) Text keys kept in campaign.json that nothing reads: "guideVictory", the old
        // conquest ending's words (no conquest ending since package 5), kept for the record. The tests' "a key nothing reads is a typo" spares these.
        public static readonly string[] KeptUnreadTexts = { "guideVictory" };
        // (0.25: the opening is guided by staff orders, but the player is free) A side's war plan: capture orders its staff
        // offers the player of that side, in order (Sim/Admiralty.WarPlan), each when its "hours" from the start have passed or the
        // one before it has fallen to the player, whichever comes first; one already the player's is passed over. Red Tide's:
        // Taiwan, Okinawa, Korea, the Philippines, then Singapore.
        public List<WarPlanEntry> warPlan = new List<WarPlanEntry>();
        // ((Rework G11, Ivy Bells) The enemy's cable a submarine of the player's side can tap, one a campaign; none: no such order.)
        public CableTapDefinition cableTap;
        // (Rework B1: named group templates per navy as data in each campaign.json) The task forces the AI forms, by navy: each a
        // named kind of group (a Kiev group, a KPUG, a missile-boat screen, a carrier battle group...) with its slots (a role, how many,
        // which classes, weighted), its size range and its missions (AI/GroupTemplates, CommanderGroups). For both sides' navies, used
        // by the AI side only; none (a campaign without them, the tests' frozen fixture): the 0.20 doctrine by ship roles, as before.
        public List<GroupTemplateDefinition> groupTemplates = new List<GroupTemplateDefinition>();
        // (Rework D1: the numbers in a 'warWill' block per campaign.json) What moves each side's war will under the new rules
        // (Sim/WarWill): the defaults are the tuned numbers; the block may change any of them, the others kept.
        public WarWillDefinition warWill = new WarWillDefinition();
        // (Rework H1b-2: the land war covers the whole map, like Hearts of Iron 4) The land war over the baked land map
        // (Sim/Fronts/LandMap, LandFronts): its regions (H1's fronts: start lines and pockets, order of battle, tempo, attacker, pools), each
        // country's land supply and garrison, the countries' pools, and how the war ends on land (LandWarDefinition). None (the tests' frozen
        // fixture, Red Storm Rising): no land war, as before.
        public LandWarDefinition landWar;
        // (Rework H1: divisions as counters (type, strength, organisation, attack/defence)) The land war's division templates, by
        // nation and type (infantry, mechanised, armour, marines, airborne): the campaign's own, its year's armies.
        public List<DivisionTemplateDefinition> divisionTemplates = new List<DivisionTemplateDefinition>();
        // (Rework H1b: any country that is part of the war has its land available) Whose each country's land is at the
        // start, by the land bake's country names (mod/editor/world/countries.json: "USSR", "West Germany", "Japan" ...): a side's id, or
        // "neutral" (closed to both); a country left out is neutral. The cells are baked from it (tools/LandBake), the mod only loads them
        // (Sim/Fronts/LandMap): a change here needs the bake run again (the tests say so).
        public Dictionary<string, string> landNations = new Dictionary<string, string>();
        // (Rework H1b) The land grid's fixed origin [lat, lon]: the centre of its equal-area projection (Sim/Fronts/LandGrid). Never moved
        // once shipped: every cell's id is its hex there, which a save keeps.
        public double[] landGridOrigin;
        // (Rework H1b: the capitals and major cities of the belligerents) The key cities outside the land war's regions (a region's
        // own stay in its "cities"): name, place and H3's tier (capital, major, minor). Each makes its cell urban (LandMap).
        public List<KeyCityDefinition> keyCities = new List<KeyCityDefinition>();
        public const string NeutralLand = "neutral";
        // ((Rework F3: fleets as predefined sets of sectors, no gaps between sectors, every sector in a fleet;
        // sea sectors like HoI4's and unique, the same regions for both sides, each side gives its regions to its fleets, fixed by the
        // campaign) The theatre's sea regions are one file both sides' campaigns share ("seaRegions": a file beside the campaign folders,
        // mod/dynamic_campaigns/sea_regions_pacific.json, sea_regions_atlantic.json: id, name and areas, [lat, lon] polygons read only by the
        // bake); the player's side's fleets here (id, name, its fleet base: F3 only names it, F3b builds the depot chain on it, and its
        // "regions", every region in exactly one fleet). At load they make `sectors`: the regions in the file's order, each with its fleet (a
        // region is a sector: one commander each). Baked like the land cells (the same cheap raster lookup): tools/SectorBake fills
        // every 0.1° pixel of the bounds, sea first by water distance from the areas, then land from the nearest sea, into sectors.bin beside
        // campaign.json (Sim/SectorMap). A pixel in two areas is the first listed region's. None: no fleets nor sectors (the tests' fixture;
        // every campaign of the mod has them, Red Storm Rising and the tutorial too): the command tree stays Theatre > task forces and bases.)
        public string seaRegions;
        public List<FleetDefinition> fleets = new List<FleetDefinition>();
        [JsonIgnore] public List<SectorDefinition> sectors = new List<SectorDefinition>();
        // (The regions file as read, and where; null without one.)
        [JsonIgnore] public SeaRegionsDefinition SeaRegionSet;
        [JsonIgnore] public string SeaRegionsPath;
        // ((Rework F3b) The side whose fleets make the command tree (the first playable side with fleets; ValidateSectors): the
        // other side's fleets only feed its supply chain (Sim/Lanes/SupplyChain).)
        [JsonIgnore] public string CommandSideId;
        // ((Rework M1c) Career's starts: where a Career game may begin (a named sea area, or a smaller airfield), for which
        // nations of the playable side, of what kind, how hard, and the one points budget every start of the campaign composes its task force
        // in (Sim/CareerStarts). None: Career offers no start here, the default post (Sim/Career.DefaultPost) as before.)
        public CareerStartsDefinition careerStarts;

        // (Rework F3b) A fleet's side: its "side", else its base's in campaign.json.
        public string FleetSideOf(FleetDefinition fleet) => fleet == null ? null : fleet.side ?? (fleet.@base != null ? Base(fleet.@base)?.side : null);

        // (Rework F3b) A side's fleets, in campaign.json's order; a fleet by id.
        public IEnumerable<FleetDefinition> FleetsOf(string sideId) => (fleets ?? new List<FleetDefinition>()).Where(f => sideId != null && FleetSideOf(f) == sideId);

        public FleetDefinition Fleet(string id) => id == null ? null : fleets?.FirstOrDefault(f => f.id == id);

        // (Rework H1b) Every key city: the land war's regions' (in their order: H1's fronts'), then "keyCities". (The bake's inputs hash
        // reads them in this order: H1b-2 moving the fronts into "landWar"'s regions changed none of it.)
        public IEnumerable<KeyCityDefinition> AllKeyCities() =>
            Regions.SelectMany(f => f.cities ?? new List<KeyCityDefinition>()).Concat(keyCities ?? new List<KeyCityDefinition>());

        // (Rework H1b) The side a country's land starts with (landNations), or null: neutral, closed.
        public string LandSideOf(string country) =>
            country != null && landNations != null && landNations.TryGetValue(country, out string side) && side != NeutralLand ? side : null;

        // (Rework H1b-2) The land war's regions (none without a "landWar").
        [JsonIgnore] public List<LandRegionDefinition> Regions => landWar?.regions ?? new List<LandRegionDefinition>();

        public LandRegionDefinition Region(string id) => id == null ? null : Regions.FirstOrDefault(f => f.id == id);

        // ((Rework P8, package R2) Every reinforcement entry of the land war, the regions' and the pools', in the data's order.)
        [JsonIgnore] public IEnumerable<FrontReinforcementDefinition> Reinforcements =>
            Regions.SelectMany(r => r.reinforcements ?? new List<FrontReinforcementDefinition>()).Concat(landWar?.pools ?? new List<FrontReinforcementDefinition>());

        public FrontReinforcementDefinition Reinforcement(string name) => name == null ? null : Reinforcements.FirstOrDefault(r => r.name == name);

        // (H1b-2) The whole order of battle at the start: the regions' divisions in their order, then "landWar" "divisions".
        public IEnumerable<DivisionDefinition> OrderOfBattle() =>
            Regions.SelectMany(r => r.divisions ?? new List<DivisionDefinition>()).Concat(landWar?.divisions ?? new List<DivisionDefinition>());

        public DivisionTemplateDefinition DivisionTemplate(string nation, string type) =>
            divisionTemplates?.FirstOrDefault(t => t.nation == nation && t.type == type);

        // (Rework I1b) The type a nation's territorials are raised as: its infantry, else the first type it has (null: none).
        public string TerritorialType(string nation) =>
            DivisionTemplate(nation, "infantry") != null ? "infantry" : divisionTemplates?.FirstOrDefault(t => t.nation == nation)?.type;

        public GroundUnitTemplate GroundTemplate(string id) => ground.units.FirstOrDefault(u => u.id == id);

        // Inside one of the side's home countries (territories; sea too, within the outline).
        public bool IsHomeOf(string sideId, double lat, double lon) =>
            territories.TryGetValue(sideId, out List<TerritoryDefinition> home) && home.Any(t => t.Contains(lat, lon));

        [JsonIgnore] public string FilePath;

        // The campaign's own id (0.22, campaign.json "id", e.g. "bungalow.east_asia_1985": named by its author, so that two
        // mods shipping a campaign in a folder of the same name don't share saves and generated files); without one, its
        // folder's name, as before.
        public string id;

        // The id saves and generated files go by (id, else FolderName).
        [JsonIgnore] public string Id => !string.IsNullOrWhiteSpace(id) ? id.Trim() : FolderName;

        // Its folder's name under dynamic_campaigns: the id of saves written before campaign.json had one (0.21 and older).
        [JsonIgnore] public string FolderName => Path.GetFileName(Path.GetDirectoryName(FilePath));

        // A save's campaign id names this campaign: its id, or its folder's name (a save from before it had an id).
        public bool IsCampaign(string campaignId) => campaignId == Id || campaignId == FolderName;

        public SideDefinition Side(string id) => sides.FirstOrDefault(s => s.id == id);

        // The sides the start screen shows (0.25): all but an "aiOnly" one, which it doesn't show at all; a "comingSoon" one is
        // there, dimmed, and can't be chosen. PlayableSides are those that can be; the player's is the first when none is asked
        // for or the one asked for can't be played.
        public List<SideDefinition> OfferedSides() => sides.Where(s => !s.aiOnly).ToList();

        public List<SideDefinition> PlayableSides() => sides.Where(s => s.Playable).ToList();

        public SideDefinition PlayerSide(string requestedId) =>
            Side(requestedId ?? "") is SideDefinition chosen && chosen.Playable ? chosen : sides.FirstOrDefault(s => s.Playable) ?? sides[0];

        // (0.25: the Pacific copy moves out of the code) The campaign's own wording for a part of the UI (the Guide, the
        // victory texts, the shipyard's lines), campaign.json "texts"; `fallback` (generic, true of any campaign) when it has none.
        // "{name}" in a text stands for `values`' pair of that name.
        public string Text(string key, string fallback, params (string Name, string Value)[] values)
        {
            string text = texts != null && texts.TryGetValue(key, out string own) && !string.IsNullOrWhiteSpace(own) ? own : fallback;
            foreach (var (name, value) in values)
                text = text.Replace("{" + name + "}", value);
            return text;
        }

        public BaseDefinition Base(string id) => bases.FirstOrDefault(b => b.id == id);

        // An air base within ColocatedNm of its supply port, or marked "colocated" (0.18: pairs further apart shown as one), is
        // shown and opened with the port: one marker on the map (the port's), PORT and AIR OPS on its bottom bar, its
        // squadrons on the port's base screen; one place for landings and capture (Invasions.Place).
        public const double ColocatedNm = 25;

        public BaseDefinition ColocatedPort(BaseDefinition airfield)
        {
            BaseDefinition port = airfield?.kind == BaseKind.AirBase && airfield.port != null ? Base(airfield.port) : null;
            return port != null && (airfield.colocated || Geo.GeoPoint.DistanceNm(new Geo.GeoPoint(airfield.lat, airfield.lon), new Geo.GeoPoint(port.lat, port.lon)) <= ColocatedNm) ? port : null;
        }

        public BaseDefinition ColocatedAirfield(BaseDefinition port) =>
            port == null || port.kind == BaseKind.AirBase ? null : bases.FirstOrDefault(b => ColocatedPort(b) == port);

        // ((1.0.1 jsonHint) Why Load refused a file, for the menu's "(can't load)" entry and the log: the file's name, the line and
        // position Json.NET gives, its message without the path and line it repeats ("campaign.json, line 214, position 9: Invalid property
        // identifier character: }."). A message of our own drops the full path it starts with.)
        public static string LoadError(Exception e, string path)
        {
            string file = Path.GetFileName(path ?? "") is { Length: > 0 } f ? f : "campaign.json";
            string message = (e?.Message ?? "unknown error").Trim();
            int line = 0, position = 0;
            if (e is JsonReaderException reader)
                (line, position) = (reader.LineNumber, reader.LinePosition);
            else if (e is JsonSerializationException serialization)
                (line, position) = (serialization.LineNumber, serialization.LinePosition);
            if (line > 0)
                message = System.Text.RegularExpressions.Regex.Replace(message, @"\s*(Path '.*?',\s*)?line \d+, position \d+\.?$", "").TrimEnd(' ', ',', '.');
            if (!string.IsNullOrEmpty(path) && message.StartsWith(path + ":", StringComparison.OrdinalIgnoreCase))
                message = message.Substring(path.Length + 1).Trim();
            if (!message.EndsWith(".") && !message.EndsWith("?") && !message.EndsWith(")"))
                message += ".";
            return line > 0 ? $"{file}, line {line}, position {position}: {message}" : $"{file}: {message}";
        }

        // ((1.0.1 jsonHint) The "(can't load)" entry: its name (the folder's, no title to read) and its description's paragraphs, the same
        // first one in the log. folder: the campaign's folder name; error: LoadError's text.)
        public static string CantLoadName(string folder) => $"{folder} (can't load)";

        public static string[] CantLoadParagraphs(string folder, string error) => new[]
        {
            $"Can't load: {error}",
            "The file is damaged or was edited by hand. Undo the edit, or let Steam verify the mod's files. The same text is in BepInEx\\LogOutput.log.",
            $"Folder: dynamic_campaigns\\{folder}",
            "Dynamic Campaign Mod.",
        };

        public static CampaignDefinition Load(string path) => FromText(File.ReadAllText(path), path);

        // ((Campaign editor on the globe) The campaign loaded and checked from campaign.json's text as if it were the file at
        // `path`, which need not exist: the files beside it are read as for that file (its hull_names.json, the sea regions file one folder
        // up, the commanders and awards two up). The editor's Check and Save run the game's own loading this way before anything is
        // written; Load is this on the file's text.) ((Sea sectors in the editor) `regionsText`: the sea regions file's text as the
        // editor would write it, read in place of the file "seaRegions" names (which need not exist yet), so that the pair is checked before
        // either is written.)
        // ((Campaign editor 1.1, P2a) `hullNamesText`: hull_names.json's text as the editor would write it ("null": the file taken away), read in
        // place of the file, so that the two are checked together before either is written. Null: the file, as always.)
        public static CampaignDefinition FromText(string json, string path, string regionsText = null, string hullNamesText = null)
        {
            var definition = JsonConvert.DeserializeObject<CampaignDefinition>(json)
                             ?? throw new InvalidDataException($"{path}: no campaign in the file (it is empty or null).");
            definition.FilePath = path;
            // (A start with no offset, "1985-06-01T00:00:00", is UTC, as the shipped one's Z says: 0.22, it was taken as the
            // player's local time and shifted by their UTC offset.)
            definition.start = definition.start.Kind == DateTimeKind.Unspecified
                ? DateTime.SpecifyKind(definition.start, DateTimeKind.Utc)
                : DateTime.SpecifyKind(definition.start.ToUniversalTime(), DateTimeKind.Utc);
            // (Rework A4) Its hull names, if it has them (not read for a campaign not playable yet).
            string names = Path.Combine(Path.GetDirectoryName(path) ?? "", HullNamesFile);
            if (!definition.comingSoon && hullNamesText != null)
                definition.hullNames = JsonConvert.DeserializeObject<HullNamesDefinition>(hullNamesText);
            else if (!definition.comingSoon && File.Exists(names))
                definition.hullNames = JsonConvert.DeserializeObject<HullNamesDefinition>(File.ReadAllText(names));
            // ((Rework F3) The theatre's sea regions, shared by its campaigns: read from the file it names, beside the campaign folders.)
            if (!definition.comingSoon && !string.IsNullOrWhiteSpace(definition.seaRegions))
            {
                string regions = Path.Combine(Path.GetDirectoryName(Path.GetDirectoryName(path) ?? "") ?? "", definition.seaRegions.Trim());
                if (regionsText == null && !File.Exists(regions))
                    throw new InvalidDataException($"{path}: \"seaRegions\" names {definition.seaRegions}, which isn't beside the campaign folders.");
                definition.SeaRegionSet = JsonConvert.DeserializeObject<SeaRegionsDefinition>(regionsText ?? File.ReadAllText(regions));
                definition.SeaRegionsPath = regions;
            }
            definition.Validate();
            // ((The Texts window) Its intelligence sentences: a refused one is a load note, the mod's used in its place.)
            definition.IntelSentences = Intel.IntelTexts.ForCampaign(path, definition.texts, definition.TextRefusals);
            definition.LoadNotes.AddRange(definition.TextRefusals);
            // ((Rework F4) Its commanders' lists, the mod's.)
            if (!definition.comingSoon)
            {
                CommanderBook modCommanders = CommanderBook.ForCampaign(path);
                // ((Rework M1e) Its awards, the mod's.)
                AwardBook modAwards = AwardBook.ForCampaign(path);
                // ((The Texts window) Its own "wording" checked against the mod's and laid over copies of them.)
                definition.wording ??= new CampaignWording();
                definition.wording.Validate(path, modAwards, modCommanders);
                definition.commanders = CommanderBook.ForCampaign(path, definition.wording);
                definition.awards = AwardBook.ForCampaign(path, definition.wording);
                // (A fleet's or sector's navy one of the lists' (a navy the campaign's wording adds among them).)
                if (modCommanders != CommanderBook.Builtin)
                    foreach (FleetDefinition fleet in definition.fleets ?? new List<FleetDefinition>())
                        foreach (string navy in new[] { fleet.navy }.Concat(fleet.sectorNavies?.Values ?? Enumerable.Empty<string>()).Where(n => n != null))
                            if (definition.commanders.Navy(navy) == null)
                                throw new InvalidDataException($"{path}: fleet \"{fleet.id}\" names the navy \"{navy}\", which neither commanders/navies.json nor the campaign's \"wording\" \"navies\" lists.");
            }
            foreach (BaseDefinition b in definition.bases)
            {
                b.shipyard = definition.IsYard(b.id);
                b.FrontLat = definition.ai.frontLat;
            }
            return definition;
        }

        // Fail at load, with a message naming the problem, rather than somewhere in the map screen.
        // (Rework I2) The land war's rail: each node an id once (letters, digits, '_' and '-'), a name, a place inside the bounds,
        // a kind, a "landNations" country, a "baseId" naming a base; each link and crossing two known nodes, not the same, once; a crossing's
        // kind known.
        private void ValidateRail()
        {
            RailDefinition rail = landWar?.rail;
            if (rail == null)
                return;
            rail.nodes ??= new List<RailNodeDefinition>();
            rail.links ??= new List<string[]>();
            rail.crossings ??= new List<RailCrossingDefinition>();
            var ids = new HashSet<string>(StringComparer.Ordinal);
            foreach (RailNodeDefinition n in rail.nodes)
            {
                if (n == null || string.IsNullOrWhiteSpace(n.id) || !n.id.All(ch => char.IsLetterOrDigit(ch) || ch == '_' || ch == '-') || string.IsNullOrWhiteSpace(n.name)
                    || !bounds.Contains(n.lat, n.lon) || !RailNodeDefinition.Kinds.Contains(n.kind) || n.country == null || !(landNations?.ContainsKey(n.country) ?? false))
                    throw new InvalidDataException($"{FilePath}: \"landWar\" rail node \"{n?.id}\" needs an \"id\" (letters, digits, '_' and '-'), a \"name\", a place inside the bounds, "
                                                   + $"a \"kind\" ({string.Join(", ", RailNodeDefinition.Kinds)}) and a \"country\" of \"landNations\".");
                if (!ids.Add(n.id))
                    throw new InvalidDataException($"{FilePath}: \"landWar\" rail node id \"{n.id}\" is used twice.");
                if (n.baseId != null && Base(n.baseId) == null)
                    throw new InvalidDataException($"{FilePath}: \"landWar\" rail node \"{n.id}\" has \"baseId\": \"{n.baseId}\", which is no base.");
            }
            var pairs = new HashSet<string>(StringComparer.Ordinal);
            void Pair(string a, string b, string what)
            {
                if (a == null || b == null || !ids.Contains(a) || !ids.Contains(b) || a == b)
                    throw new InvalidDataException($"{FilePath}: \"landWar\" rail {what} [{a}, {b}] needs two different known nodes.");
                if (!pairs.Add(string.CompareOrdinal(a, b) < 0 ? a + "|" + b : b + "|" + a))
                    throw new InvalidDataException($"{FilePath}: \"landWar\" rail {what} [{a}, {b}] joins two nodes already joined.");
            }
            foreach (string[] link in rail.links)
                Pair(link?.Length == 2 ? link[0] : null, link?.Length == 2 ? link[1] : null, "link");
            foreach (RailCrossingDefinition c in rail.crossings)
            {
                if (c == null || !RailCrossingDefinition.Kinds.Contains(c.kind))
                    throw new InvalidDataException($"{FilePath}: \"landWar\" rail crossing \"{c?.name}\" needs a \"kind\": {string.Join(", ", RailCrossingDefinition.Kinds)}.");
                Pair(c.a, c.b, $"crossing \"{c.name}\"");
            }
        }

        private void Validate()
        {
            if (string.IsNullOrEmpty(name))
                throw new InvalidDataException($"{FilePath}: missing \"name\".");
            // (A folder name too, under saves/ and the generated files.)
            if (!string.IsNullOrWhiteSpace(id) && id.Trim().Any(c => !char.IsLetterOrDigit(c) && c != '.' && c != '_' && c != '-'))
                throw new InvalidDataException($"{FilePath}: \"id\" may only have letters, digits, '.', '_' and '-'.");
            if (stars < 0 || stars > MaxStars)
                throw new InvalidDataException($"{FilePath}: \"stars\" is {stars}; the campaign's difficulty, 1 to {MaxStars} (or left out).");
            // (Rework C1; checked for a campaign coming soon too: its header names its theatre.)
            if (!string.IsNullOrWhiteSpace(weather) && Core.Sim.WeatherTheatre.ById(weather.Trim()) == null)
                throw new InvalidDataException($"{FilePath}: \"weather\" is \"{weather}\"; one of {string.Join(", ", Core.Sim.WeatherTheatre.Ids.Select(i => $"\"{i}\""))} (or left out: from the bounds).");
            if (comingSoon)
            {
                // (The header only: what the menu and the start screen show. Nothing else is read until it is made playable.)
                if (start == default)
                    throw new InvalidDataException($"{FilePath}: a \"comingSoon\" campaign still needs its \"start\".");
                if (!sides.Any(s => s.Playable && !string.IsNullOrWhiteSpace(s.name)))
                    throw new InvalidDataException($"{FilePath}: a \"comingSoon\" campaign still names the side the player will command (\"sides\").");
                return;
            }
            if (bounds == null || bounds.latMin >= bounds.latMax || bounds.lonMin >= bounds.lonMax)
                throw new InvalidDataException($"{FilePath}: \"bounds\" is missing or empty.");
            // (Rework D1) The war will's numbers (a block left out: the defaults).
            warWill ??= new WarWillDefinition();
            if (warWill.Refused(sides.Select(s => s.id)) is string refused)
                throw new InvalidDataException($"{FilePath}: \"warWill\": {refused}.");
            if (sides.Count < 2)
                throw new InvalidDataException($"{FilePath}: needs at least two \"sides\".");
            foreach (var side in territories)
            {
                if (Side(side.Key) == null)
                    throw new InvalidDataException($"{FilePath}: territories of unknown side \"{side.Key}\".");
                foreach (TerritoryDefinition t in side.Value)
                    if (t.polygon.Count < 3 || t.polygon.Any(p => p.Length != 2))
                        throw new InvalidDataException($"{FilePath}: territory \"{t.name}\" needs at least three [lat, lon] points.");
            }
            foreach (StraitDefinition strait in straits)
                if (strait.points.Count < 2 || strait.points.Any(p => p.Length != 2 || !bounds.Contains(p[0], p[1])))
                    throw new InvalidDataException($"{FilePath}: strait \"{strait.name}\" needs at least two [lat, lon] points inside the campaign bounds.");
            foreach (var b in bases)
            {
                if (Side(b.side) == null)
                    throw new InvalidDataException($"{FilePath}: base \"{b.id}\" has unknown side \"{b.side}\".");
                if (!bounds.Contains(b.lat, b.lon))
                    throw new InvalidDataException($"{FilePath}: base \"{b.id}\" is outside the campaign bounds.");
            }
            var duplicate = bases.GroupBy(b => b.id).FirstOrDefault(g => g.Count() > 1);
            if (duplicate != null)
                throw new InvalidDataException($"{FilePath}: base id \"{duplicate.Key}\" is used twice.");
            ValidateSectors();
            // Base names and map labels are section names in the game's campaign files ("[Sasebo]"): nothing its ini reader
            // takes for a comment or a section's end (0.22, IniText).
            foreach (string name in bases.Select(b => b.name).Concat(labels.Select(l => l.text)))
                if (name != null && (IniText.AsGameReads(name) != name || name.Contains("[") || name.Contains("]")))
                    throw new InvalidDataException($"{FilePath}: the name \"{name}\" can't have ; # // [ or ] (the game's files would read it wrong).");
            foreach (var b in bases)
            {
                if (string.IsNullOrEmpty(b.nation))
                    throw new InvalidDataException($"{FilePath}: base \"{b.id}\" needs a \"nation\" (a game nation such as US, Japan, Soviet).");
                if (b.colocated && (b.kind != BaseKind.AirBase || b.port == null))
                    throw new InvalidDataException($"{FilePath}: base \"{b.id}\" is \"colocated\", which only an air base with a \"port\" can be.");
                if ((b.convoys != 0 || b.escorts != 0) && !b.depot || b.convoys < 0 || b.escorts < 0)
                    throw new InvalidDataException($"{FilePath}: base \"{b.id}\" has \"convoys\"/\"escorts\", which only a depot can have (never below 0).");
                if (b.airlifts != 0 && !b.depot || b.airlifts < 0)
                    throw new InvalidDataException($"{FilePath}: base \"{b.id}\" has \"airlifts\", which only a depot can have (never below 0).");
                if (b.startShare < 0 || b.startShare > 1)
                    throw new InvalidDataException($"{FilePath}: base \"{b.id}\" has a \"startShare\" outside 0-1.");
                foreach (var store in b.stores ?? new Dictionary<string, int>())
                    if (!Enum.TryParse(store.Key, out SupplyClass _) || store.Value <= 0)
                        throw new InvalidDataException($"{FilePath}: base \"{b.id}\" has a store \"{store.Key}\": {store.Value}; a supply class (AntiShip, Torpedo, ...) and a count above 0.");
                if (b.production < 0 || b.production > 0 && !b.depot)
                    throw new InvalidDataException($"{FilePath}: base \"{b.id}\" has a \"production\", which only a depot can have (never below 0).");
                if ((b.notObjectiveFor ?? new List<string>()).Any(s => Side(s) == null || s == b.side))
                    throw new InvalidDataException($"{FilePath}: base \"{b.id}\" has \"notObjectiveFor\" naming an unknown side or its own.");
                if (b.supplyFrom != null && Base(b.supplyFrom)?.depot != true)
                    throw new InvalidDataException($"{FilePath}: base \"{b.id}\" has \"supplyFrom\": \"{b.supplyFrom}\", which must be a depot.");
                // ((Rework N1) Transatlantic trunks: a depot's, to other depots of its side, each once.)
                List<string> topsUp = b.topsUp ?? new List<string>();
                if (topsUp.Count > 0 && !b.depot)
                    throw new InvalidDataException($"{FilePath}: base \"{b.id}\" has \"topsUp\", which only a depot can have.");
                foreach (string other in topsUp)
                    if (other == b.id || Base(other) is not BaseDefinition to || !to.depot || to.side != b.side || topsUp.Count(x => x == other) > 1)
                        throw new InvalidDataException($"{FilePath}: base \"{b.id}\" has \"topsUp\": \"{other}\", which must be another depot of its side, named once.");
                ValidateField(b);
                if (b.port == null)
                    continue;
                BaseDefinition port = Base(b.port);
                if (b.kind != BaseKind.AirBase || port == null || port.kind == BaseKind.AirBase || port.side != b.side)
                    throw new InvalidDataException($"{FilePath}: air base \"{b.id}\" has \"port\": \"{b.port}\", which must be a port or naval base of its side.");
            }
            foreach (var f in forces)
            {
                BaseDefinition home = Base(f.@base);
                if (home == null)
                    throw new InvalidDataException($"{FilePath}: force \"{f.name}\" is based at unknown base \"{f.@base}\".");
                if (home.side != f.side)
                    throw new InvalidDataException($"{FilePath}: force \"{f.name}\" ({f.side}) is based at \"{home.id}\", which belongs to {home.side}.");
                bool airfield = home.kind == BaseKind.AirBase;
                if (f.type != ForceType.Ground && f.type == ForceType.Air != airfield)
                    throw new InvalidDataException($"{FilePath}: force \"{f.name}\" is {f.type} but \"{home.id}\" is a {home.kind}.");
                if (f.units.Count == 0)
                    throw new InvalidDataException($"{FilePath}: force \"{f.name}\" has no units.");
                if (f.type == ForceType.Ground && f.units.Any(u => GroundTemplate(ForceDefinition.ParseUnit(u).Unit) == null))
                    throw new InvalidDataException($"{FilePath}: ground force \"{f.name}\" names a unit not in \"ground.units\".");
                if (f.at != null && (f.type != ForceType.Surface || f.at.Length != 2 || !bounds.Contains(f.at[0], f.at[1])))
                    throw new InvalidDataException($"{FilePath}: force \"{f.name}\" is \"at\" sea, but only a surface force can be, at [lat, lon] inside the campaign bounds.");
                if (f.units.Any(u => { var (_, count, names) = ForceDefinition.ParseNamed(u); return names.Count > count; }))
                    throw new InvalidDataException($"{FilePath}: force \"{f.name}\" names more ships than it has.");
                if (f.type != ForceType.Surface && f.units.Any(u => ForceDefinition.ParseNamed(u).Names.Count > 0))
                    throw new InvalidDataException($"{FilePath}: force \"{f.name}\" names its units, but only ships can be named.");
                // (0.22 R4) A starting load only for a surface force with replenishment ships ("replenishment"), and only "full".
                if (f.cargo != null && (f.cargo != ForceDefinition.FullCargo || f.type != ForceType.Surface
                                        || !f.units.Any(u => replenishment != null && replenishment.ContainsKey(ForceDefinition.ParseUnit(u).Unit))))
                    throw new InvalidDataException($"{FilePath}: force \"{f.name}\" has \"cargo\": \"{f.cargo}\"; only \"{ForceDefinition.FullCargo}\", for a surface force with replenishment ships (\"replenishment\").");
                // (0.25) A flag of its own only for an air force (Atlantic 1972: or a surface force), and one of its side's nations.
                if (f.nation != null && (f.type == ForceType.Ground || Side(f.side)?.nations.Contains(f.nation) != true))
                    throw new InvalidDataException($"{FilePath}: force \"{f.name}\" has \"nation\": \"{f.nation}\"; only an air or surface force can, one of its side's \"nations\".");
            }
            // A ship named twice (same side and class) would share one hull.
            var twice = forces.Where(f => f.type == ForceType.Surface)
                .SelectMany(f => f.units.SelectMany(u => { var (unit, _, names) = ForceDefinition.ParseNamed(u); return names.Select(n => (f.side, unit, Name: n.ToLowerInvariant())); }))
                .GroupBy(x => x).FirstOrDefault(g => g.Count() > 1);
            if (twice != null)
                throw new InvalidDataException($"{FilePath}: the {twice.Key.side} {twice.Key.unit} \"{twice.Key.Name}\" is named twice.");
            // (0.25: with at least two sides above, an "aiOnly" side is the AI's and the other is played.)
            if (!sides.Any(s => s.Playable))
                throw new InvalidDataException($"{FilePath}: every side is \"comingSoon\" or \"aiOnly\": none to play.");
            foreach (var text in texts ?? new Dictionary<string, string>())
                if (string.IsNullOrWhiteSpace(text.Key) || text.Value == null)
                    throw new InvalidDataException($"{FilePath}: \"texts\" needs a key and a text for each entry (\"{text.Key}\").");
            foreach (ShippingLane lane in traffic.lanes)
            {
                if (lane.points.Count < 2 || lane.points.Any(pt => pt.Length != 2))
                    throw new InvalidDataException($"{FilePath}: shipping lane \"{lane.name}\" needs at least two [lat, lon] points.");
            }
            foreach (var p in patrols)
            {
                ForceDefinition force = forces.FirstOrDefault(f => f.name == p.force);
                if (force == null || force.type != ForceType.Surface)
                    throw new InvalidDataException($"{FilePath}: patrol for \"{p.force}\", which is not a surface force.");
                if (p.points.Count == 0 || p.points.Any(pt => pt.Length != 2 || !bounds.Contains(pt[0], pt[1])))
                    throw new InvalidDataException($"{FilePath}: patrol of \"{p.force}\" needs [lat, lon] points inside the campaign bounds.");
            }
            foreach (var ship in replenishment ?? new Dictionary<string, ReplenishmentDefinition>())
                if (ship.Value == null || ship.Value.fuelT < 0 || ship.Value.ammoT < 0 || ship.Value.fuelT + ship.Value.ammoT <= 0)
                    throw new InvalidDataException($"{FilePath}: \"replenishment\" {ship.Key} needs a \"fuelT\" or \"ammoT\" above 0 (and neither below 0).");
            foreach (var tanker in tankers ?? new Dictionary<string, TankerDefinition>())
                if (tanker.Value == null || tanker.Value.fuelT <= 0)
                    throw new InvalidDataException($"{FilePath}: \"tankers\" {tanker.Key} needs a \"fuelT\" above 0.");
            if (spyShips != null && (spyShips.units == null || spyShips.units.Count == 0 || Side(spyShips.side ?? "") == null || string.IsNullOrEmpty(spyShips.nation)
                                     || spyShips.chance < 0 || spyShips.chance > 1 || spyShips.laneNm <= 0 || spyShips.minNm < 0 || spyShips.maxNm < spyShips.minNm))
                throw new InvalidDataException($"{FilePath}: \"spyShips\" needs \"units\", a known \"side\", a \"nation\", a \"chance\" of 0-1, a \"laneNm\" above 0 and 0 <= \"minNm\" <= \"maxNm\".");
            // (0.25) A nation's aircraft yards: a nation of one of the sides, and depots of that side.
            foreach (var nation in aircraftYards ?? new Dictionary<string, string>())
            {
                SideDefinition side = sides.FirstOrDefault(s => s.nations.Contains(nation.Key));
                if (side == null || AircraftYardsOf(nation.Key).Count == 0
                    || AircraftYardsOf(nation.Key).Any(y => Base(y) is not BaseDefinition yard || !yard.depot || yard.kind == BaseKind.AirBase || yard.side != side.id))
                    throw new InvalidDataException($"{FilePath}: \"aircraftYards\" {nation.Key}: \"{nation.Value}\"; a nation of a side, and depots (ports or naval bases) of that side.");
            }
            foreach (var wing in airWings ?? new Dictionary<string, Dictionary<string, string>>())
                foreach (var line in wing.Value ?? new Dictionary<string, string>())
                    if (!AirWings.Valid(line.Value))
                        throw new InvalidDataException($"{FilePath}: \"airWings\" {wing.Key}: \"{line.Key}\": \"{line.Value}\" is no air wing line (\"Squadron1,12|Squadron2,10\", or \"\" to take it off).");
            // ((Game 0.9 port) A class's loadout named: a class and a loadout, both said. (That the class has it is the game's files'
            // to say: the unit catalogue warns and keeps the year's; WeaponLoadTests checks the campaigns' own.)
            foreach (var named in loadouts ?? new Dictionary<string, string>())
                if (string.IsNullOrWhiteSpace(named.Key) || string.IsNullOrWhiteSpace(named.Value))
                    throw new InvalidDataException($"{FilePath}: \"loadouts\" \"{named.Key}\": \"{named.Value}\"; a ship class and the loadout it sails with (\"rn_ssn_valiant\": \"Early\").");
            // (1.0.1 package 7) A removed base: gone from "bases", the base its own go to still there.
            foreach (var gone in removedBases ?? new Dictionary<string, string>())
                if (Base(gone.Key) != null || Base(gone.Value ?? "") == null)
                    throw new InvalidDataException($"{FilePath}: \"removedBases\" \"{gone.Key}\": \"{gone.Value}\"; a base no longer in \"bases\" and the base its own go to (\"gdynia\": \"kaliningrad\").");
            // (1.0.1 package 7) An aircraft loadout's year: an aircraft, a loadout and a year, all said.
            foreach (var dated in loadoutDates ?? new Dictionary<string, Dictionary<string, int>>())
                foreach (var line in dated.Value ?? new Dictionary<string, int>())
                    if (string.IsNullOrWhiteSpace(dated.Key) || string.IsNullOrWhiteSpace(line.Key) || line.Value < 1900 || line.Value > 2100)
                        throw new InvalidDataException($"{FilePath}: \"loadoutDates\" \"{dated.Key}\": \"{line.Key}\": {line.Value}; an aircraft, its loadout and the year it may fly it (\"usaf_b-52g\": {{ \"LandAttack\": 1985 }}).");
            // (0.25) A starting wing's share: for a ship a surface force names, of that class, above 0 and at most 1. (That she is a
            // carrier is the catalogue's to say: StateFactory.)
            foreach (var strength in startingWingStrength ?? new Dictionary<string, double>())
            {
                var (unit, ship) = AirWings.KeyOf(strength.Key);
                if (ship == null || !(strength.Value > 0 && strength.Value <= 1))
                    throw new InvalidDataException($"{FilePath}: \"startingWingStrength\" {strength.Key}: {strength.Value.ToString(System.Globalization.CultureInfo.InvariantCulture)}; it needs a \"<class> named <ship>\" key and a share above 0, at most 1 (0.5: half her wing).");
                bool named = forces.Any(f => f.type == ForceType.Surface && f.units.Any(u => ForceDefinition.ParseNamed(u) is var (n, _, names) && n == unit
                                                                                            && names.Any(x => string.Equals(x, ship, StringComparison.OrdinalIgnoreCase))));
                if (!named)
                    throw new InvalidDataException($"{FilePath}: \"startingWingStrength\" {strength.Key}: no surface force names a {unit} \"{ship}\".");
            }
            // (Rework A4) A stand-in: a ship a surface force names, keyed so.
            foreach (string standIn in standIns ?? new List<string>())
            {
                var (unit, ship) = AirWings.KeyOf(standIn ?? "");
                if (ship == null || !forces.Any(f => f.type == ForceType.Surface && f.units.Any(u => ForceDefinition.ParseNamed(u) is var (n, _, names) && n == unit
                                                                                                  && names.Any(x => string.Equals(x, ship, StringComparison.OrdinalIgnoreCase)))))
                    throw new InvalidDataException($"{FilePath}: \"standIns\" \"{standIn}\": it needs a \"<class> named <ship>\" a surface force names.");
            }
            foreach (var i in invasions)
            {
                ForceDefinition landing = forces.FirstOrDefault(f => f.name == i.landing), escort = i.escort == null ? null : forces.FirstOrDefault(f => f.name == i.escort);
                BaseDefinition target = Base(i.target);
                if (landing == null || landing.type != ForceType.Surface || landing.at == null)
                    throw new InvalidDataException($"{FilePath}: invasion by \"{i.landing}\", which must be a surface force at sea (\"at\").");
                if (i.escort != null && (escort == null || escort.type != ForceType.Surface || escort.side != landing.side))
                    throw new InvalidDataException($"{FilePath}: invasion by \"{i.landing}\" is escorted by \"{i.escort}\", which must be a surface force of its side.");
                if (target == null || target.side == landing.side)
                    throw new InvalidDataException($"{FilePath}: invasion by \"{i.landing}\" of \"{i.target}\", which must be an enemy base.");
                // (Troops are optional since 0.20: a landing ship's battalions are its lift.)
                if (i.troops.Any(t => forces.FirstOrDefault(f => f.name == t) is not ForceDefinition g || g.type != ForceType.Ground || g.side != landing.side))
                    throw new InvalidDataException($"{FilePath}: invasion by \"{i.landing}\" names \"troops\" that aren't ground forces of its side.");
                if (i.sailHours < 0)
                    throw new InvalidDataException($"{FilePath}: invasion by \"{i.landing}\" has a negative \"sailHours\".");
            }
            // ((Rework P6, A1) The game master's lists: what can't be used left out with a note, never thrown.)
            EnemyLandingPlaces.Check(this);
            foreach (WarPlanEntry entry in warPlan ?? new List<WarPlanEntry>())
                if (Side(entry.side ?? "") == null || Base(entry.target ?? "") is not BaseDefinition target || target.side == entry.side
                    || entry.hours < 0 || entry.days <= 0 || entry.points < 0 || entry.renown < 0 || entry.penalty < 0)
                    throw new InvalidDataException($"{FilePath}: \"warPlan\" entry for \"{entry.target}\" needs a known \"side\", a \"target\" base of another side, "
                                                   + "\"hours\" of 0 or more, \"days\" above 0, and no \"points\", \"renown\" or \"penalty\" below 0.");
            // (A plan is a played side's, in order of its hours: one for a side nobody plays would never come, and an
            // entry due before the one above it would wait on it all the same.)
            foreach (var plan in (warPlan ?? new List<WarPlanEntry>()).GroupBy(e => e.side))
            {
                if (Side(plan.Key)?.aiOnly == true)
                    throw new InvalidDataException($"{FilePath}: \"warPlan\" entries for \"{plan.Key}\", a side nobody plays (\"aiOnly\").");
                List<WarPlanEntry> entries = plan.ToList();
                for (int i = 1; i < entries.Count; i++)
                    if (entries[i].hours < entries[i - 1].hours)
                        throw new InvalidDataException($"{FilePath}: \"warPlan\" entry for \"{entries[i].target}\" has fewer \"hours\" than the one before it of its side.");
                // (0.25, audit F50) A save keeps an entry dealt with by its key (WarPlanEntry.Key): two alike would be one.
                if (entries.GroupBy(e => e.Key).FirstOrDefault(g => g.Count() > 1) is IGrouping<string, WarPlanEntry> same)
                    throw new InvalidDataException($"{FilePath}: two \"warPlan\" entries for \"{same.First().target}\" of the same side with the same \"name\": give them different names.");
            }
            foreach (var entry in ranks)
            {
                if (Side(entry.Key) == null || entry.Value.Count == 0 || entry.Value[0].renown != 0)
                    throw new InvalidDataException($"{FilePath}: ranks of \"{entry.Key}\" need a known side and a first rank at 0 renown.");
            }
            foreach (var yard in yards)
                foreach (string id in YardsOf(yard.Key))
                    if (Base(id) == null)
                        throw new InvalidDataException($"{FilePath}: yard \"{id}\" of {yard.Key} is not a base.");
            foreach (CatalogueEntry entry in catalogue)
            {
                if (Side(entry.side) == null || string.IsNullOrEmpty(entry.unit) || string.IsNullOrEmpty(entry.nation))
                    throw new InvalidDataException($"{FilePath}: catalogue entry \"{entry.unit}\" needs a unit, a known side and a nation.");
                if (entry.max < 0)
                    throw new InvalidDataException($"{FilePath}: catalogue entry \"{entry.unit}\" has a \"max\" below 0.");
            }
            ValidateLimits();
            ValidateHullNames();
            ValidateGroupTemplates();
            ValidateFronts();
            ValidateCareerStarts();
            // ((Tutorial lessons) The lessons' block, as it loads: LessonsDefinition.Problem.)
            if (lessons?.Problem(this) is string lessonsWrong)
                throw new InvalidDataException($"{FilePath}: \"lessons\": {lessonsWrong}.");
            // ((Rework I4) The battle ashore's battalion mixes and garrisons, the mod's own: checked as any campaign loads.)
            if (PortAssaultTables.Problems() is List<string> ashore && ashore.Count > 0)
                throw new InvalidDataException($"{FilePath}: the battle ashore's tables: {string.Join("; ", ashore)}.");
            values ??= new Dictionary<string, double>();
            foreach (var value in values)
                if (!(value.Value > 0))
                    throw new InvalidDataException($"{FilePath}: \"values\" gives \"{value.Key}\" {value.Value}; a value must be above 0.");
            // ((Globe map, step 1) Whether the campaign gives its own opening view: the globe opens there as the flat
            // map did; only one with none is framed on the globe (Core/Geo/GlobeFraming.FramesTheatre).)
            ViewAuthored = view != null;
            view ??= new MapViewDefinition
            {
                lat = (bounds.latMin + bounds.latMax) / 2,
                lon = (bounds.lonMin + bounds.lonMax) / 2,
                pixelsPerDegree = 30,
            };
        }

        // ((Rework M1c) Career's starts, at load: a budget above 0, at most CareerStartsDefinition.SubsCap submarines for a
        // submarine start; each start an id of its own, a name, one nation or more all of one playable side, a kind and a difficulty;
        // a sea start a point inside the bounds and no base; an air start a base of that side that is an airfield, and no point. Whether a
        // sea point is open water needs the heightmap, which isn't read here: the tests check every start's (CareerStartsTests), and
        // Sim/CareerStarts.Apply moves a point found on land to the nearest open water.)
        private void ValidateCareerStarts()
        {
            if (careerStarts == null)
                return;
            string at = $"{FilePath}: \"careerStarts\"";
            if (careerStarts.budget <= 0)
                throw new InvalidDataException($"{at} needs a \"budget\" above 0.");
            if (careerStarts.subsMost < 1 || careerStarts.subsMost > CareerStartsDefinition.SubsCap)
                throw new InvalidDataException($"{at} has \"subsMost\" {careerStarts.subsMost}; 1 to {CareerStartsDefinition.SubsCap}.");
            careerStarts.starts ??= new List<CareerStartDefinition>();
            var ids = new HashSet<string>();
            foreach (CareerStartDefinition start in careerStarts.starts)
            {
                string s = $"{at}: start \"{start.id}\"";
                if (string.IsNullOrWhiteSpace(start.id) || !ids.Add(start.id))
                    throw new InvalidDataException($"{at}: every start needs an id of its own (\"{start.id}\").");
                if (string.IsNullOrWhiteSpace(start.name))
                    throw new InvalidDataException($"{s} needs a \"name\".");
                if (start.nations == null || start.nations.Count == 0)
                    throw new InvalidDataException($"{s} needs \"nations\" (the nationalities it is offered to).");
                SideDefinition side = PlayableSides().FirstOrDefault(p => p.nations.Contains(start.nations[0]));
                if (side == null || start.nations.Any(n => !side.nations.Contains(n)))
                    throw new InvalidDataException($"{s} names {string.Join(", ", start.nations)}: every one a nation of one playable side.");
                if (start.kind == null || start.difficulty == null)
                    throw new InvalidDataException($"{s} needs a \"kind\" (tf, sub, air) and a \"difficulty\" (easy, medium, hard).");
                if (start.kind == CareerStartKind.Air)
                {
                    BaseDefinition field = Base(start.@base ?? "");
                    if (field == null || field.kind != BaseKind.AirBase || field.side != side.id)
                        throw new InvalidDataException($"{s} is an air start: its \"base\" must be an airfield of {side.id}'s (\"{start.@base}\").");
                    if (start.lat != null || start.lon != null)
                        throw new InvalidDataException($"{s} is an air start: it takes its base's place, no \"lat\"/\"lon\".");
                }
                else
                {
                    if (start.lat == null || start.lon == null || !bounds.Contains(start.lat.Value, start.lon.Value))
                        throw new InvalidDataException($"{s} needs a \"lat\" and \"lon\" inside the campaign bounds.");
                    if (start.@base != null)
                        throw new InvalidDataException($"{s} starts at sea: no \"base\" (it has no home port).");
                }
            }
        }

        // (Rework A4: validated at load) A ship class's "limit" 0 or more (a ship class's only: not aircraft nor a
        // landing force; the deprecated "max" not with it); a "pool" only with a limit, every entry of a side's pool with the same
        // limit and nation (the pool's total stands on each, caps-table.md); "poolAlso" (units of its pool outside the catalogue, the
        // start-only Adams Mk-11 and Kashin) only on a pool's entry, none of them an entry of the side nor in another of its pools.
        private void ValidateLimits()
        {
            foreach (CatalogueEntry entry in catalogue)
            {
                string at = $"{FilePath}: catalogue entry \"{entry.unit}\" ({entry.side})";
                if (entry.limit < 0)
                    throw new InvalidDataException($"{at} has a \"limit\" below 0.");
                if (entry.limit != null && entry.max > 0)
                    throw new InvalidDataException($"{at} has both \"limit\" and the old \"max\": give \"limit\" alone.");
                if (entry.Limit != null && (entry.aircraft || entry.ground))
                    throw new InvalidDataException($"{at} has a \"limit\": only a ship class can.");
                if (entry.pool != null && (string.IsNullOrWhiteSpace(entry.pool) || entry.Limit == null))
                    throw new InvalidDataException($"{at} has a \"pool\" without a \"limit\" (the pool's total).");
                if (entry.poolAlso != null && (entry.pool == null || entry.poolAlso.Any(string.IsNullOrWhiteSpace)))
                    throw new InvalidDataException($"{at} has \"poolAlso\" without a \"pool\", or an empty unit in it.");
            }
            foreach (var pool in catalogue.Where(e => e.pool != null).GroupBy(e => (e.side, e.pool)))
            {
                CatalogueEntry first = pool.First();
                if (pool.Any(e => e.Limit != first.Limit || e.nation != first.nation))
                    throw new InvalidDataException($"{FilePath}: pool \"{pool.Key.pool}\" of {pool.Key.side} has entries with different \"limit\"s or nations "
                                                   + $"({string.Join(", ", pool.Select(e => $"{e.unit} {e.Limit} {e.nation}"))}): each carries the pool's total.");
                List<string> also = pool.Where(e => e.poolAlso != null).SelectMany(e => e.poolAlso).ToList();
                if (also.FirstOrDefault(u => catalogue.Any(e => e.side == pool.Key.side && e.unit == u)) is string listed)
                    throw new InvalidDataException($"{FilePath}: pool \"{pool.Key.pool}\" of {pool.Key.side} has \"{listed}\" in \"poolAlso\", which is a catalogue entry of the side: give it the \"pool\" instead.");
                if (catalogue.Where(e => e.side == pool.Key.side && e.pool != null && e.pool != pool.Key.pool && e.poolAlso != null)
                        .SelectMany(e => e.poolAlso).FirstOrDefault(also.Contains) is string twice)
                    throw new InvalidDataException($"{FilePath}: \"{twice}\" is in two pools of {pool.Key.side}.");
            }
        }

        // (Rework A4) hull_names.json: of the campaign's year (its "start"), each class's flag one of the campaign's nations, its names
        // given, none twice.
        private void ValidateHullNames()
        {
            if (hullNames == null)
                return;
            string file = Path.Combine(Path.GetDirectoryName(FilePath) ?? "", HullNamesFile);
            if (hullNames.year != 0 && hullNames.year != start.Year)
                throw new InvalidDataException($"{file}: \"year\" {hullNames.year}, not the campaign's ({start.Year}).");
            foreach (var named in hullNames.classes ?? new Dictionary<string, HullNamesDefinition.ClassNames>())
            {
                if (named.Value == null || string.IsNullOrWhiteSpace(named.Value.nation) || !sides.Any(s => s.nations.Contains(named.Value.nation)))
                    throw new InvalidDataException($"{file}: \"{named.Key}\" needs a \"nation\", one of the campaign's.");
                if (named.Value.names == null || named.Value.names.Count == 0 || named.Value.names.Any(string.IsNullOrWhiteSpace))
                    throw new InvalidDataException($"{file}: \"{named.Key}\" needs its \"names\", none empty.");
                if (named.Value.names.GroupBy(n => n.Trim(), StringComparer.OrdinalIgnoreCase).FirstOrDefault(g => g.Count() > 1) is IGrouping<string, string> twice)
                    throw new InvalidDataException($"{file}: \"{named.Key}\" has \"{twice.Key}\" twice.");
            }
            // ((Rework P7, package F) The extras: each navy one of the campaign's, each kind known, names given, none twice in its navy, none a
            // real name of the lists (any class, either side, with or without its hull number).)
            var real = new HashSet<string>((hullNames.classes ?? new Dictionary<string, HullNamesDefinition.ClassNames>()).Values
                .Where(c => c?.names != null).SelectMany(c => c.names).Select(DynamicCampaignMod.Core.State.Hull.ShortName).Select(n => n.Trim()), StringComparer.OrdinalIgnoreCase);
            foreach (var navy in hullNames.extras ?? new Dictionary<string, Dictionary<string, List<string>>>())
            {
                if (string.IsNullOrWhiteSpace(navy.Key) || !sides.Any(s => s.nations.Contains(navy.Key)))
                    throw new InvalidDataException($"{file}: \"extras\" has \"{navy.Key}\", not one of the campaign's nations.");
                var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var kind in navy.Value ?? new Dictionary<string, List<string>>())
                {
                    if (!HullNamesDefinition.Kinds.Contains(kind.Key))
                        throw new InvalidDataException($"{file}: \"extras\" of {navy.Key} has kind \"{kind.Key}\"; one of {string.Join(", ", HullNamesDefinition.Kinds)}.");
                    if (kind.Value == null || kind.Value.Count == 0 || kind.Value.Any(string.IsNullOrWhiteSpace))
                        throw new InvalidDataException($"{file}: \"extras\" of {navy.Key} \"{kind.Key}\" needs its names, none empty.");
                    foreach (string name in kind.Value.Select(n => n.Trim()))
                    {
                        if (!seen.Add(name))
                            throw new InvalidDataException($"{file}: \"extras\" of {navy.Key} has \"{name}\" twice.");
                        if (real.Contains(name) || real.Contains(DynamicCampaignMod.Core.State.Hull.ShortName(name)))
                            throw new InvalidDataException($"{file}: \"extras\" of {navy.Key} has \"{name}\", a real name of the lists.");
                    }
                }
            }
        }

        // (Rework B1: validated at load) Group templates: an id once each; a known side and kind, its nations the side's; a name
        // with its number ("{n}"), a leader's name with the leader ("{leader}") if any; a size of 1 or more, least <= most; missions from
        // GroupTemplateDefinition.MissionTags; slots, the first (the core, the group's leader) for at least one ship, each with its count
        // (least <= most, most 1 or more) and classes (weights above 0), each class one the side has (its catalogue or its forces: a
        // misspelt unit is caught here, not in a battle); the slots able to fill its least and not forced past its most.
        private void ValidateGroupTemplates()
        {
            groupTemplates ??= new List<GroupTemplateDefinition>();
            foreach (GroupTemplateDefinition t in groupTemplates)
            {
                string at = $"{FilePath}: group template \"{t?.id}\"";
                if (t == null || string.IsNullOrWhiteSpace(t.id))
                    throw new InvalidDataException($"{FilePath}: a group template needs an \"id\".");
                if (Side(t.side ?? "") is not SideDefinition side)
                    throw new InvalidDataException($"{at} has unknown side \"{t.side}\".");
                if (t.nations == null || t.nations.Count == 0 || t.nations.Any(n => !side.nations.Contains(n)))
                    throw new InvalidDataException($"{at} needs \"nations\", each one of its side's ({string.Join(", ", side.nations)}).");
                if (!GroupTemplateDefinition.Kinds.Contains(t.kind))
                    throw new InvalidDataException($"{at} has \"kind\": \"{t.kind}\"; one of {string.Join(", ", GroupTemplateDefinition.Kinds)}.");
                // ((M1f) Or its ordinal, "{nth}": "{nth} Frigate Squadron", "1st Frigate Squadron": AI/GroupTemplates.Numbered.)
                if (string.IsNullOrWhiteSpace(t.name) || !t.name.Contains("{n}") && !t.name.Contains("{nth}") || t.leader != null && !t.leader.Contains("{leader}"))
                    throw new InvalidDataException($"{at} needs a \"name\" with its number, \"{{n}}\" (\"KPUG-{{n}}\") or \"{{nth}}\" (\"{{nth}} Frigate Squadron\"), and a \"leader\" name, if any, with \"{{leader}}\".");
                if (t.size == null || t.size.Length != 2 || t.size[0] < 1 || t.size[0] > t.size[1])
                    throw new InvalidDataException($"{at} needs a \"size\" [least, most], 1 <= least <= most.");
                if (!(t.weight > 0))
                    throw new InvalidDataException($"{at} has a \"weight\" of {t.weight}; above 0 (1 if left out).");
                if ((t.missions ?? new List<string>()).FirstOrDefault(m => !GroupTemplateDefinition.MissionTags.Contains(m)) is string mission)
                    throw new InvalidDataException($"{at} has the mission \"{mission}\"; one of {string.Join(", ", GroupTemplateDefinition.MissionTags)}.");
                if (t.slots == null || t.slots.Count == 0)
                    throw new InvalidDataException($"{at} needs \"slots\".");
                var classes = new HashSet<string>(catalogue.Where(e => e.side == t.side && !e.aircraft && !e.ground).Select(e => e.unit)
                    .Concat(forces.Where(f => f.side == t.side && f.type == ForceType.Surface).SelectMany(f => f.units.Select(u => ForceDefinition.ParseUnit(u).Unit))));
                foreach (GroupSlotDefinition slot in t.slots)
                {
                    if (slot?.count == null || slot.count.Length != 2 || slot.count[0] < 0 || slot.count[0] > slot.count[1] || slot.count[1] < 1)
                        throw new InvalidDataException($"{at} has a slot \"{slot?.role}\" without a \"count\" [least, most], 0 <= least <= most, most 1 or more.");
                    if (slot.classes == null || slot.classes.Count == 0 || slot.classes.Values.Any(w => !(w > 0)))
                        throw new InvalidDataException($"{at} has a slot \"{slot.role}\" without \"classes\", or a class weighted 0 or less.");
                    if (slot.classes.Keys.FirstOrDefault(u => !classes.Contains(u)) is string unknown)
                        throw new InvalidDataException($"{at} has \"{unknown}\" in its slot \"{slot.role}\", a class {t.side} has in neither its catalogue nor its forces.");
                }
                if (t.slots[0].count[0] < 1)
                    throw new InvalidDataException($"{at}: its first slot (\"{t.slots[0].role}\"), the group's core and leader, needs at least one ship.");
                if (t.slots.Sum(s => s.count[0]) > t.size[1] || t.slots.Sum(s => s.count[1]) < t.size[0])
                    throw new InvalidDataException($"{at}: its slots can't make its size ({t.size[0]}-{t.size[1]}): {t.slots.Sum(s => s.count[0])}-{t.slots.Sum(s => s.count[1])} ships.");
            }
            if (groupTemplates.GroupBy(t => t.id).FirstOrDefault(g => g.Count() > 1) is IGrouping<string, GroupTemplateDefinition> twice)
                throw new InvalidDataException($"{FilePath}: group template id \"{twice.Key}\" is used twice.");
        }

        // ((Rework F3: every sector in a fleet; each side gives its regions to its fleets) The fleets and regions at
        // load, made into `sectors` (the regions in their file's order, each with the fleet that has it): ids once each (letters, digits, '_'
        // and '-': a save keeps them), a name each; a fleet's base a known base; every region in exactly one fleet, every fleet's regions known
        // and at least one; each area three [lat, lon] points or more. At most SectorMap.MostSectors (the baked raster's byte). The bake checks
        // the rest: every region gets sea of its own.)
        private void ValidateSectors()
        {
            fleets ??= new List<FleetDefinition>();
            sectors = new List<SectorDefinition>();
            CommandSideId = null;
            bool Id(string id) => !string.IsNullOrWhiteSpace(id) && id.All(c => char.IsLetterOrDigit(c) || c == '_' || c == '-');
            // ((F3-1) A campaign coming soon reads no regions file (Load): its fleets wait until it is playable.)
            if (comingSoon)
                return;
            if (SeaRegionSet == null && fleets.Count > 0)
                throw new InvalidDataException($"{FilePath}: \"fleets\" without \"seaRegions\" (the theatre's regions file).");
            foreach (FleetDefinition fleet in fleets)
            {
                if (!Id(fleet.id) || string.IsNullOrWhiteSpace(fleet.name))
                    throw new InvalidDataException($"{FilePath}: a fleet needs an \"id\" (letters, digits, '_' and '-') and a \"name\".");
                if (fleet.@base != null && bases.All(b => b.id != fleet.@base))
                    throw new InvalidDataException($"{FilePath}: fleet \"{fleet.id}\" has unknown base \"{fleet.@base}\".");
                // ((Rework F3b) Its side: "side", else its base's in campaign.json; a known side. Its depot ("depot"): a depot of its
                // side.)
                string side = FleetSideOf(fleet);
                if (side == null || sides.All(s => s.id != side))
                    throw new InvalidDataException($"{FilePath}: fleet \"{fleet.id}\" needs a known \"side\" (or a base of a known side).");
                if (fleet.@base != null && Base(fleet.@base).side != side)
                    throw new InvalidDataException($"{FilePath}: fleet \"{fleet.id}\" of {side} has its base \"{fleet.@base}\" on another side.");
                if (fleet.depot != null && !(Base(fleet.depot) is BaseDefinition depot && depot.depot && depot.side == side))
                    throw new InvalidDataException($"{FilePath}: fleet \"{fleet.id}\" has \"depot\" \"{fleet.depot}\", not a depot of {side}.");
            }
            // ((Rework F3b: the chain on both sides) Each side with fleets gives every region to exactly one of its fleets; the side
            // whose fleets make the command tree (CommandSideId: the first playable side with fleets, else the first with any) is `fleet`, every
            // side's in `Fleets`.)
            List<string> fleetSides = sides.Select(s => s.id).Where(id => fleets.Any(f => FleetSideOf(f) == id)).ToList();
            CommandSideId = fleetSides.FirstOrDefault(id => Side(id)?.Playable == true) ?? fleetSides.FirstOrDefault();
            foreach (SeaRegionDefinition region in SeaRegionSet?.regions ?? new List<SeaRegionDefinition>())
            {
                var sector = new SectorDefinition { id = region.id, name = region.name, areas = region.areas };
                foreach (string side in fleetSides)
                {
                    List<FleetDefinition> holders = fleets.Where(f => FleetSideOf(f) == side && f.regions != null && f.regions.Contains(region.id)).ToList();
                    if (holders.Count != 1)
                        throw new InvalidDataException($"{FilePath}: sea region \"{region.id}\" is in {holders.Count} fleets of {side}; every region in exactly one a side.");
                    sector.Fleets[side] = holders[0].id;
                }
                sector.fleet = CommandSideId != null && sector.Fleets.TryGetValue(CommandSideId, out string commanding) ? commanding : null;
                sectors.Add(sector);
            }
            foreach (FleetDefinition fleet in fleets)
                if (fleet.regions?.FirstOrDefault(r => sectors.All(s => s.id != r)) is string unknown)
                    throw new InvalidDataException($"{FilePath}: fleet \"{fleet.id}\" has unknown sea region \"{unknown}\".");
            foreach (SectorDefinition sector in sectors)
            {
                if (!Id(sector.id) || string.IsNullOrWhiteSpace(sector.name))
                    throw new InvalidDataException($"{FilePath}: a sector needs an \"id\" (letters, digits, '_' and '-') and a \"name\".");
                if (fleets.All(f => f.id != sector.fleet))
                    throw new InvalidDataException($"{FilePath}: sector \"{sector.id}\" has unknown fleet \"{sector.fleet}\" (every sector in a fleet).");
                if (sector.areas == null || sector.areas.Count == 0 || sector.areas.Any(a => a == null || a.Count < 3 || a.Any(p => p == null || p.Length != 2)))
                    throw new InvalidDataException($"{FilePath}: sector \"{sector.id}\" needs \"areas\": polygons of three [lat, lon] points or more.");
            }
            if (fleets.GroupBy(f => f.id).FirstOrDefault(g => g.Count() > 1) is IGrouping<string, FleetDefinition> fleetTwice)
                throw new InvalidDataException($"{FilePath}: fleet id \"{fleetTwice.Key}\" is used twice.");
            if (sectors.GroupBy(s => s.id).FirstOrDefault(g => g.Count() > 1) is IGrouping<string, SectorDefinition> sectorTwice)
                throw new InvalidDataException($"{FilePath}: sector id \"{sectorTwice.Key}\" is used twice.");
            if (fleets.FirstOrDefault(f => sectors.All(s => !s.Fleets.ContainsValue(f.id))) is FleetDefinition empty)
                throw new InvalidDataException($"{FilePath}: fleet \"{empty.id}\" has no sector.");
            if (sectors.Count > Core.Sim.SectorMap.MostSectors)
                throw new InvalidDataException($"{FilePath}: {sectors.Count} sectors; at most {Core.Sim.SectorMap.MostSectors}.");
        }

        // (Rework H1; H1b-2) The land war and its division templates, at load: a template once per nation and type, its
        // numbers in range; the land war's countries (landNations' names), their land supply and garrison in range; its pools and each
        // region's reinforcements named once among all, of a known side, types with templates; its war-end rules of a known side and rule;
        // a region's id once (letters, digits, '_' and '-'), its area a polygon inside the bounds, its start line (two points or more, a
        // known side on each hand, its points between its ends inside the area), its pockets (a side's polygon inside the area), its cities
        // inside the area, its feeding ports ports or naval bases, its divisions each of a known side, a type with a template for its
        // nation, inside the area, a strength above 0 and at most 100, named once. Whether each lands on a cell of its side is the land
        // map's business (LandFronts puts it right as the campaign opens; the tests check it).
        private void ValidateFronts()
        {
            divisionTemplates ??= new List<DivisionTemplateDefinition>();
            foreach (DivisionTemplateDefinition t in divisionTemplates)
            {
                string at = $"{FilePath}: division template \"{t?.nation} {t?.type}\"";
                if (t == null || string.IsNullOrWhiteSpace(t.nation) || !DivisionTemplateDefinition.Types.Contains(t.type))
                    throw new InvalidDataException($"{at} needs a \"nation\" and a \"type\", one of {string.Join(", ", DivisionTemplateDefinition.Types)}.");
                if (!(t.attack >= 0) || !(t.defence >= 0) || !(t.attack + t.defence > 0) || !(t.armour >= 0 && t.armour <= 1)
                    || !(t.organisation > 0 && t.organisation <= DivisionTemplateDefinition.MostOrganisation))
                    throw new InvalidDataException($"{at} needs an \"attack\" and a \"defence\" of 0 or more (not both 0), an \"armour\" share of 0-1 and an "
                                                   + $"\"organisation\" above 0, at most {DivisionTemplateDefinition.MostOrganisation:0}.");
            }
            if (divisionTemplates.GroupBy(t => (t.nation, t.type)).FirstOrDefault(g => g.Count() > 1) is IGrouping<(string, string), DivisionTemplateDefinition> again)
                throw new InvalidDataException($"{FilePath}: division template \"{again.Key.Item1} {again.Key.Item2}\" is given twice.");
            if (landWar is LandWarDefinition war)
            {
                war.regions ??= new List<LandRegionDefinition>();
                war.countries ??= new Dictionary<string, LandCountryDefinition>();
                war.landSupply ??= new Dictionary<string, double>();
                war.pools ??= new List<FrontReinforcementDefinition>();
                war.ends ??= new List<LandEndDefinition>();
                war.startAreas ??= new List<FrontPocketDefinition>();
                war.startCells ??= new Dictionary<string, string>();
                foreach (var cell in war.startCells)
                    if (Side(cell.Value ?? "") == null)
                        throw new InvalidDataException($"{FilePath}: \"landWar\" start cell \"{cell.Key}\" needs a known side, not \"{cell.Value}\".");
                foreach (FrontPocketDefinition area in war.startAreas)
                    if (area == null || Side(area.side ?? "") == null || area.polygon == null || area.polygon.Count < 3
                        || area.polygon.Any(p => p == null || p.Length != 2 || !bounds.Contains(p[0], p[1])))
                        throw new InvalidDataException($"{FilePath}: \"landWar\" start area \"{area?.name}\" needs a known \"side\" and a \"polygon\" of at least three [lat, lon] points inside the bounds.");
                if (!(war.pocketKm >= 0 && war.pocketKm <= 300) || !(war.garrison >= 0))
                    throw new InvalidDataException($"{FilePath}: \"landWar\" needs a \"pocketKm\" of 0-300 and a \"garrison\" of 0 or more.");
                foreach (var supply in war.landSupply)
                    if (Side(supply.Key) == null || !(supply.Value >= 0 && supply.Value <= 1))
                        throw new InvalidDataException($"{FilePath}: \"landWar\" \"landSupply\" {supply.Key}: {supply.Value}; a known side and a share of 0-1.");
                foreach (var country in war.countries)
                {
                    string at = $"{FilePath}: \"landWar\" country \"{country.Key}\"";
                    if (LandSideOf(country.Key) == null || country.Value == null)
                        throw new InvalidDataException($"{at} is not a side's land in \"landNations\".");
                    if (country.Value.landSupply is double share && !(share >= 0 && share <= 1) || country.Value.garrison is double g && !(g >= 0)
                        || !(country.Value.tempo >= 1 && country.Value.tempo <= 365))
                        throw new InvalidDataException($"{at} needs a \"landSupply\" share of 0-1, a \"garrison\" of 0 or more and a \"tempo\" of 1-365 days.");
                    if (country.Value.islandSupply is double island && !(island >= 0 && island <= 1))
                        throw new InvalidDataException($"{at} has an \"islandSupply\" of {island}; a share of 0-1.");
                    if (country.Value.startOwner != null && Side(country.Value.startOwner) == null)
                        throw new InvalidDataException($"{at} has \"startOwner\": \"{country.Value.startOwner}\", an unknown side.");
                    if ((country.Value.supplyFrom ?? new List<double[]>()).Any(p => p == null || p.Length != 2 || !bounds.Contains(p[0], p[1])))
                        throw new InvalidDataException($"{at} has a \"supplyFrom\" that needs [lat, lon] points inside the campaign bounds.");
                    // ((Rework I1b) Its territorials: 0-MostTerritorials, of a nation with a template; its districts' names not blank.)
                    country.Value.territorialNames ??= new List<string>();
                    if (country.Value.territorials < 0 || country.Value.territorials > LandCountryDefinition.MostTerritorials)
                        throw new InvalidDataException($"{at} has \"territorials\": {country.Value.territorials}; 0-{LandCountryDefinition.MostTerritorials}.");
                    if (country.Value.territorials > 0 && TerritorialType(war.NationOf(country.Key)) == null)
                        throw new InvalidDataException($"{at} has \"territorials\" but its nation \"{war.NationOf(country.Key)}\" has no \"divisionTemplates\" entry (give it a \"nation\").");
                    if (country.Value.territorialNames.Any(string.IsNullOrWhiteSpace))
                        throw new InvalidDataException($"{at} has a blank \"territorialNames\" entry.");
                }
                void Pool(FrontReinforcementDefinition r, string at)
                {
                    if (r == null || string.IsNullOrWhiteSpace(r.name) || Side(r.side ?? "") == null || r.types == null || r.types.Count == 0
                        || !(r.everyDays > 0) || r.count < 1)
                        throw new InvalidDataException($"{at} has reinforcements \"{r?.name}\" that need a \"name\", a known \"side\", \"types\", an \"everyDays\" above 0 and a \"count\" of 1 or more.");
                    if (r.types.FirstOrDefault(t => DivisionTemplate(r.nation, t) == null) is string missing)
                        throw new InvalidDataException($"{at}: reinforcements \"{r.name}\" bring a {r.nation} {missing}, which has no \"divisionTemplates\" entry.");
                    // ((Fix) A wave: over "days" above 0.)
                    if (r.wave && !(r.days > 0))
                        throw new InvalidDataException($"{at}: reinforcements \"{r.name}\" are a \"wave\": they need \"days\" above 0.");
                    // ((Rework P8, package R2) Brought by troop convoys: a port to sail from, one or more to land at, all bases of the campaign.)
                    if (r.byConvoy && (Base(r.from ?? "") == null || r.to == null || r.to.Count == 0 || r.to.Any(id => Base(id ?? "") == null)))
                        throw new InvalidDataException($"{at}: reinforcements \"{r.name}\" come \"byConvoy\": they need a \"from\" base and \"to\" bases of this campaign.");
                    // ((1.0.1 package 5) A "from" alone (the sea lift's port, LandBattle.Lifted): a base of this campaign, and its "to" too.)
                    if (r.from != null && (Base(r.from) == null || r.to != null && r.to.Any(id => Base(id ?? "") == null)))
                        throw new InvalidDataException($"{at}: reinforcements \"{r.name}\" sail from \"{r.from}\": their \"from\" and \"to\" must be bases of this campaign.");
                }
                foreach (FrontReinforcementDefinition r in war.pools)
                {
                    Pool(r, $"{FilePath}: \"landWar\"");
                    bool front = r.front != null && (war.regions.Any(x => x.id == r.front) || LandSideOf(r.front) != null);
                    if ((r.country == null) == (r.front == null) || r.country != null && LandSideOf(r.country) != r.side || r.front != null && !front)
                        throw new InvalidDataException($"{FilePath}: \"landWar\" pool \"{r.name}\" needs either a \"country\" whose land is its side's (landNations) or a \"front\" (a region's id or a country's name).");
                }
                war.divisions ??= new List<DivisionDefinition>();
                war.mainland ??= new List<double[]>();
                if (war.mainland.Any(p => p == null || p.Length != 2 || !bounds.Contains(p[0], p[1])))
                    throw new InvalidDataException($"{FilePath}: \"landWar\" \"mainland\" needs [lat, lon] points inside the campaign bounds.");
                foreach (LandEndDefinition end in war.ends)
                {
                    string at = $"{FilePath}: \"landWar\" war end \"{end?.name}\"";
                    if (end == null || Side(end.loser ?? "") == null || string.IsNullOrWhiteSpace(end.name)
                        || end.rule != LandEndDefinition.NoLand && end.rule != LandEndDefinition.AllLand && end.rule != LandEndDefinition.Capital)
                        throw new InvalidDataException($"{at} needs a \"name\", a known \"loser\" and a \"rule\": \"{LandEndDefinition.NoLand}\", \"{LandEndDefinition.AllLand}\" or \"{LandEndDefinition.Capital}\".");
                    if (end.rule != LandEndDefinition.Capital && (end.countries == null || end.countries.Count == 0 || end.countries.Any(c => LandSideOf(c) == null)))
                        throw new InvalidDataException($"{at} needs \"countries\", each a side's land in \"landNations\".");
                    if (end.rule == LandEndDefinition.Capital && (LandSideOf(end.country ?? "") == null || !AllKeyCities().Any(c => c.name == end.city) || !(end.share >= 0 && end.share <= 1)))
                        throw new InvalidDataException($"{at} needs a \"country\" (a side's land), a key \"city\" and a \"share\" of 0-1.");
                }
                var poolNames = new HashSet<string>(war.pools.Select(p => p.name));
                if (war.pools.Count != poolNames.Count)
                    throw new InvalidDataException($"{FilePath}: \"landWar\" names a pool twice.");
                foreach (LandRegionDefinition f in war.regions)
                {
                    string at = $"{FilePath}: land region \"{f?.id}\"";
                    if (f == null || string.IsNullOrWhiteSpace(f.id) || f.id.Any(c => !char.IsLetterOrDigit(c) && c != '_' && c != '-') || string.IsNullOrWhiteSpace(f.name))
                        throw new InvalidDataException($"{FilePath}: a land region needs an \"id\" (letters, digits, '_' and '-') and a \"name\".");
                    if (f.area == null || f.area.Count < 3 || f.area.Any(p => p == null || p.Length != 2 || !bounds.Contains(p[0], p[1])))
                        throw new InvalidDataException($"{at} needs an \"area\" of at least three [lat, lon] points inside the campaign bounds.");
                    if (f.startLine is FrontLineDefinition line
                        && (line.points == null || line.points.Count < 2 || line.points.Any(p => p == null || p.Length != 2)
                            || Side(line.left ?? "") == null || Side(line.right ?? "") == null || line.left == line.right))
                        throw new InvalidDataException($"{at} has a \"startLine\" that needs two [lat, lon] points or more, and a known side on its \"left\" and "
                                                       + "another on its \"right\" (facing along it from its first point).");
                    // (Its points between its ends inside the area; its two ends may lie past it, the line carried on to them.)
                    if (f.startLine is FrontLineDefinition through && through.points.Skip(1).Take(through.points.Count - 2).FirstOrDefault(p => !f.Contains(p[0], p[1])) is double[] off)
                        throw new InvalidDataException($"{at} has a \"startLine\" point [{off[0]}, {off[1]}] outside its \"area\" (only its two ends may be).");
                    foreach (FrontPocketDefinition pocket in f.pockets ?? new List<FrontPocketDefinition>())
                        if (pocket == null || Side(pocket.side ?? "") == null || pocket.polygon == null || pocket.polygon.Count < 3
                            || pocket.polygon.Any(p => p == null || p.Length != 2 || !f.Contains(p[0], p[1])))
                            throw new InvalidDataException($"{at} has a pocket \"{pocket?.name}\" that needs a known \"side\" and a \"polygon\" of at least three [lat, lon] points inside its \"area\".");
                    foreach (KeyCityDefinition city in f.cities ?? new List<KeyCityDefinition>())
                        if (city == null || string.IsNullOrWhiteSpace(city.name) || !f.Contains(city.lat, city.lon) || !(city.weight >= 0))
                            throw new InvalidDataException($"{at} has a city \"{city?.name}\" that needs a name, a place inside its \"area\" and a \"weight\" of 0 or more.");
                        else if (city.tier != null && city.Tier != city.tier)
                            throw new InvalidDataException($"{at}: city \"{city.name}\" has \"tier\": \"{city.tier}\"; \"capital\", \"major\" or \"minor\" (left out: from its weight).");
                    if ((f.cities ?? new List<KeyCityDefinition>()).GroupBy(c => c.name).FirstOrDefault(g => g.Count() > 1) is IGrouping<string, KeyCityDefinition> city2)
                        throw new InvalidDataException($"{at} names the city \"{city2.Key}\" twice.");
                    foreach (var ports in f.ports ?? new Dictionary<string, List<string>>())
                    {
                        if (Side(ports.Key) == null)
                            throw new InvalidDataException($"{at} has \"ports\" of unknown side \"{ports.Key}\".");
                        foreach (string id in ports.Value ?? new List<string>())
                            if (Base(id ?? "") is not BaseDefinition port || port.kind == BaseKind.AirBase)
                                throw new InvalidDataException($"{at} has \"ports\" {ports.Key}: \"{id}\", which must be a port or naval base.");
                    }
                    foreach (DivisionDefinition d in f.divisions ?? new List<DivisionDefinition>())
                    {
                        if (d == null || string.IsNullOrWhiteSpace(d.name) || Side(d.side ?? "") == null)
                            throw new InvalidDataException($"{at} has a division \"{d?.name}\" that needs a \"name\" and a known \"side\".");
                        if (DivisionTemplate(d.nation, d.type) == null)
                            throw new InvalidDataException($"{at}: division \"{d.name}\" is a {d.nation} {d.type}, which has no \"divisionTemplates\" entry.");
                        // ((H1b-2) Anywhere on the map: Hold the Gap's Norwegian brigades start round Oslo, outside North Norway.)
                        if (d.at == null || d.at.Length != 2 || !bounds.Contains(d.at[0], d.at[1]))
                            throw new InvalidDataException($"{at}: division \"{d.name}\" needs an \"at\" [lat, lon] inside the campaign bounds.");
                        if (!(d.strength > 0 && d.strength <= 100))
                            throw new InvalidDataException($"{at}: division \"{d.name}\" has a \"strength\" of {d.strength}; above 0, at most 100 (%).");
                    }
                    if ((f.divisions ?? new List<DivisionDefinition>()).GroupBy(d => d.name).FirstOrDefault(g => g.Count() > 1) is IGrouping<string, DivisionDefinition> twice)
                        throw new InvalidDataException($"{at} names the division \"{twice.Key}\" twice.");
                    // ((Rework H2) Its tempo, its attacker, its reinforcements.)
                    if (!(f.tempo >= 1 && f.tempo <= 365))
                        throw new InvalidDataException($"{at} has a \"tempo\" of {f.tempo}; the days (1-365) a clearly superior side takes to overrun it.");
                    if (f.attacker != null && Side(f.attacker) == null)
                        throw new InvalidDataException($"{at} has \"attacker\": \"{f.attacker}\", an unknown side.");
                    f.reinforcements ??= new List<FrontReinforcementDefinition>();
                    foreach (FrontReinforcementDefinition r in f.reinforcements)
                    {
                        Pool(r, at);
                        if (!poolNames.Add(r.name))
                            throw new InvalidDataException($"{at} names the reinforcements \"{r.name}\" twice (pools and regions' reinforcements together).");
                    }
                }
                if (war.regions.GroupBy(f => f.id).FirstOrDefault(g => g.Count() > 1) is IGrouping<string, LandRegionDefinition> same)
                    throw new InvalidDataException($"{FilePath}: land region id \"{same.Key}\" is used twice.");
                foreach (DivisionDefinition d in war.divisions)
                    if (d == null || string.IsNullOrWhiteSpace(d.name) || Side(d.side ?? "") == null || DivisionTemplate(d.nation, d.type) == null
                        || d.at == null || d.at.Length != 2 || !bounds.Contains(d.at[0], d.at[1]) || !(d.strength > 0 && d.strength <= 100))
                        throw new InvalidDataException($"{FilePath}: \"landWar\" division \"{d?.name}\" needs a \"name\", a known \"side\", a template for its nation and type, "
                                                       + "an \"at\" inside the bounds and a \"strength\" above 0, at most 100.");
                if (OrderOfBattle().GroupBy(d => d.name).FirstOrDefault(g => g.Count() > 1) is IGrouping<string, DivisionDefinition> named2)
                    throw new InvalidDataException($"{FilePath}: the division \"{named2.Key}\" is named twice (the regions' and \"landWar\" \"divisions\" together).");
                // ((Rework I1c) Its corps: an id once (letters, digits, '_' and '-'), a name, a known side, an echelon; each
                // division's "corps" one of them, of its own side.)
                war.corps ??= new List<CorpsDefinition>();
                foreach (CorpsDefinition c in war.corps)
                    if (c == null || string.IsNullOrWhiteSpace(c.id) || !c.id.All(ch => char.IsLetterOrDigit(ch) || ch == '_' || ch == '-') || string.IsNullOrWhiteSpace(c.name)
                        || Side(c.side ?? "") == null || c.echelon != CorpsDefinition.Corps && c.echelon != CorpsDefinition.Army)
                        throw new InvalidDataException($"{FilePath}: \"landWar\" corps \"{c?.id}\" needs an \"id\" (letters, digits, '_' and '-'), a \"name\", a known \"side\" "
                                                       + $"and an \"echelon\": \"{CorpsDefinition.Corps}\" or \"{CorpsDefinition.Army}\".");
                if (war.corps.GroupBy(c => c.id).FirstOrDefault(g => g.Count() > 1) is IGrouping<string, CorpsDefinition> corpsTwice)
                    throw new InvalidDataException($"{FilePath}: \"landWar\" corps id \"{corpsTwice.Key}\" is used twice.");
                foreach (DivisionDefinition d in OrderOfBattle().Where(d => d.corps != null))
                    if (war.Corps(d.corps) is not CorpsDefinition its || its.side != d.side)
                        throw new InvalidDataException($"{FilePath}: the division \"{d.name}\" has \"corps\": \"{d.corps}\", which needs to be a \"landWar\" corps of its side ({d.side}).");
            }
            // ((Rework H1b) The whole map's land: each country a side or neutral, the grid's origin inside the bounds, the key cities outside
            // the regions named once among all the key cities, inside the bounds, with a tier.)
            landNations ??= new Dictionary<string, string>();
            keyCities ??= new List<KeyCityDefinition>();
            foreach (var land in landNations)
                if (string.IsNullOrWhiteSpace(land.Key) || land.Value != NeutralLand && Side(land.Value ?? "") == null)
                    throw new InvalidDataException($"{FilePath}: \"landNations\" {land.Key}: \"{land.Value}\"; a side's id or \"{NeutralLand}\".");
            if (landNations.Count > 0 && (landGridOrigin == null || landGridOrigin.Length != 2 || !bounds.Contains(landGridOrigin[0], landGridOrigin[1])))
                throw new InvalidDataException($"{FilePath}: \"landNations\" needs a \"landGridOrigin\" [lat, lon] inside the campaign bounds.");
            ValidateRail();
            foreach (KeyCityDefinition city in keyCities)
                if (city == null || string.IsNullOrWhiteSpace(city.name) || !bounds.Contains(city.lat, city.lon) || city.tier == null || city.Tier != city.tier)
                    throw new InvalidDataException($"{FilePath}: key city \"{city?.name}\" needs a name, a place inside the bounds and a \"tier\": \"capital\", \"major\" or \"minor\".");
            if (AllKeyCities().GroupBy(c => c.name).FirstOrDefault(g => g.Count() > 1) is IGrouping<string, KeyCityDefinition> named)
                throw new InvalidDataException($"{FilePath}: the key city \"{named.Key}\" is named twice (\"keyCities\" and the regions' \"cities\" together).");
        }

        // (0.23, airbases in battles) A base's "field": an air base's only (a port's field is its airfield's); its unit one of the
        // game's airbases (FieldDefinition.Airbases: a battle with another would place none), its heading a bearing, its place
        // both lat and lon, by the base.
        private void ValidateField(BaseDefinition b)
        {
            FieldDefinition field = b.field;
            if (field == null)
                return;
            if (b.kind != BaseKind.AirBase)
                throw new InvalidDataException($"{FilePath}: base \"{b.id}\" has a \"field\", which only an air base can have.");
            if (field.unit != null && !FieldDefinition.Airbases.ContainsKey(field.unit))
                throw new InvalidDataException($"{FilePath}: base \"{b.id}\" has a \"field\" \"unit\": \"{field.unit}\", which is none of the game's airbases "
                                               + $"({string.Join(", ", FieldDefinition.Airbases.Keys)}).");
            if (field.variant != null && string.IsNullOrWhiteSpace(field.variant))
                throw new InvalidDataException($"{FilePath}: base \"{b.id}\" has an empty \"field\" \"variant\" (Default, Variant1, ...).");
            // ((0.23) 360 too, as the message says: BattleFields.HeadingOf takes it as 0.)
            if (field.heading is double heading && !(heading >= 0 && heading <= 360))
                throw new InvalidDataException($"{FilePath}: base \"{b.id}\" has a \"field\" \"heading\" of {heading}; its runway's true bearing, 0 to 360.");
            if (field.lat.HasValue != field.lon.HasValue
                || field.lat is double lat && field.lon is double lon
                   && (!bounds.Contains(lat, lon) || Geo.GeoPoint.DistanceNm(new Geo.GeoPoint(lat, lon), new Geo.GeoPoint(b.lat, b.lon)) > FieldDefinition.MostOffNm))
                throw new InvalidDataException($"{FilePath}: base \"{b.id}\" has a \"field\" place; both \"lat\" and \"lon\", within {FieldDefinition.MostOffNm:0} nm of the base.");
        }
    }

    // A country as a simplified outline: [lat, lon] points in order (longitudes continuous, as the bases'), closed.
    public class TerritoryDefinition
    {
        public string name;
        public List<double[]> polygon = new List<double[]>();
        private double _south = double.NaN, _north, _west, _east;

        // Inside the outline (ray casting on lat/lon, a bounding-box test first).
        public bool Contains(double lat, double lon)
        {
            if (polygon.Count < 3)
                return false;
            if (double.IsNaN(_south))
            {
                _south = polygon.Min(p => p[0]);
                _north = polygon.Max(p => p[0]);
                _west = polygon.Min(p => p[1]);
                _east = polygon.Max(p => p[1]);
            }
            if (lat < _south || lat > _north || lon < _west || lon > _east)
                return false;
            bool inside = false;
            for (int i = 0, j = polygon.Count - 1; i < polygon.Count; j = i++)
            {
                double yi = polygon[i][0], xi = polygon[i][1], yj = polygon[j][0], xj = polygon[j][1];
                if ((yi > lat) != (yj > lat) && lon < (xj - xi) * (lat - yi) / (yj - yi) + xi)
                    inside = !inside;
            }
            return inside;
        }
    }

    // (Rework H1b-2) The land war over the whole map, campaign.json "landWar": the baked land
    // cells (Sim/Fronts/LandMap) are the ground; this is what the war on them starts from and runs by (Sim/Fronts/LandFronts, LandBattle,
    // FrontOutcomes).
    // - "regions": H1's fronts, kept for what is still theirs: their start lines and pockets (applied on the land map's cells inside
    //   their "area"), their order of battle, "tempo" and "attacker", their reinforcements, the ports feeding them across the sea
    //   ("ports": Sasebo for Korea, Ominato for Hokkaido) and their key cities. A front is wherever enemy cells touch; a
    //   region names the front inside it, and a contact outside every region is its country's front ("Japan", "France").
    // - "pocketKm": (H1b-2) the pocket round each base taken at the start (BaseDefinition.captured): the cells within this many km of
    //   its cell, by land, start with the base's side.
    // - "landSupply": by side, the share (0-1) of full supply a country's army gets over land from its rear (its capital, or "supplyFrom"),
    //   whatever the sea; "countries" may give a country its own (South Korea 0, North Norway 0.3, West Germany, France and the
    //   Benelux 0.5, red 1). The lanes into the ports serving a group's coast add to it, at most 1.
    // - "garrison": (H1b-2: divisions + garrisons) the light garrison's defence in each cell of a country away from where the war
    //   starts ("startFront" regions), not a counter: it slows a landing or an advance inland and is used up when attacked; "countries"
    //   may change it.
    // - "pools": the countries' own reinforcements ("country"), sent when an enemy division stands on the country's ground.
    // - (Rework I1b: just fill the fronts) "countries" "territorials": a country's territorial reserve, second-line divisions raised
    //   on the spot where its side's line is not held even thinly and no rear division can come (LandCountryDefinition); 0, left out, none.
    // - "ends": how the war ends on land (LandEndDefinition).
    public class LandWarDefinition
    {
        public const double DefaultPocketKm = 50, DefaultGarrison = 3;

        public double pocketKm = DefaultPocketKm;
        public double garrison = DefaultGarrison;
        public Dictionary<string, double> landSupply = new Dictionary<string, double>();
        public Dictionary<string, LandCountryDefinition> countries = new Dictionary<string, LandCountryDefinition>();
        public List<FrontReinforcementDefinition> pools = new List<FrontReinforcementDefinition>();
        public List<LandEndDefinition> ends = new List<LandEndDefinition>();
        public List<LandRegionDefinition> regions = new List<LandRegionDefinition>();
        // (H1b-2) "startAreas": a side's polygons holding the land inside them at the start, over the countries' sides and "startOwner"
        // (a region's own line and pockets still first): Hold the Gap's Oslo fjord (blue in a red Norway), Thrace and Macedonia (red).
        public List<FrontPocketDefinition> startAreas = new List<FrontPocketDefinition>();
        // (Campaign editor) "startCells": land cells by id, painted with a side in tools/CampaignEditor, over
        // every other start rule. An id the bake no longer has is ignored.
        public Dictionary<string, string> startCells = new Dictionary<string, string>();
        // (H1b-2: small armies for Greece, Turkey, Denmark and those opposite) The order of battle outside the regions
        // (Hold the Gap's Oslo fjord brigades, the Greek, Turkish, Danish, Bulgarian, Syrian and Warsaw Pact armies), as a region's "divisions".
        public List<DivisionDefinition> divisions = new List<DivisionDefinition>();
        // (H1b-2: any island gets port supply only) A place on each continental piece of the land map (one a piece the
        // neutrals cut apart: Portugal, the Malay peninsula, Alaska): the pieces holding one are the mainland, every other piece an island,
        // which has no land supply, only its ports' (LandFronts).
        public List<double[]> mainland = new List<double[]>();
        // (Rework I1c: real named corps) "corps": the corps and armies the divisions belong to (CorpsDefinition),
        // each division's "corps" one of their ids; drafted from the period's orders of battle (Corps). Left out: no
        // corps, every division attached at runtime to the nearest (Sim/Fronts/FrontCorps).
        public List<CorpsDefinition> corps = new List<CorpsDefinition>();
        // (Rework I2: the railway lines simple, with some nodes rather than the real data) "rail": the hand-placed rail
        // network the land war's supply flows along (RailDefinition, Sim/Fronts/LandRail). Left out: no rail, every cell on the H rule.
        public RailDefinition rail;

        public LandCountryDefinition Country(string name) => name != null && countries != null && countries.TryGetValue(name, out LandCountryDefinition c) ? c : null;

        // (Rework I1c) A corps by its id (null for none or an unknown id).
        public CorpsDefinition Corps(string id) => id == null || corps == null ? null : corps.FirstOrDefault(c => c?.id == id);

        // A country's land supply (its own, else its side's), 0 without either.
        public double LandSupplyOf(string country, string side) =>
            Country(country)?.landSupply ?? (side != null && landSupply != null && landSupply.TryGetValue(side, out double share) ? share : 0);

        // A country's garrison (its own, else the war's).
        public double GarrisonOf(string country) => Country(country)?.garrison ?? garrison;

        // (Rework I1b) A country's divisions' nation: its own "nation", else the nation of its first pool in "pools" (the first with its
        // "country"), else its name.
        public string NationOf(string country) =>
            Country(country)?.nation ?? (pools ?? new List<FrontReinforcementDefinition>()).FirstOrDefault(p => p != null && p.country == country)?.nation ?? country;
    }

    // (Rework H1b-2) A country's own numbers in the land war: its land supply, its garrison, its tempo (the days a clearly superior side takes
    // to overrun it: its fronts outside every region, LandBattle) and the places its land supply comes in besides its capital.
    // (H1b-2) "startOwner": the side holding all of the country at the start when it isn't its own side's (Pacific 1985: Malaysia,
    // Singapore and Indonesia, blue's land, have already fallen to red).
    // (Any island gets port supply only; Japan and Britain each get 0.3 land supply of their own) "islandSupply":
    // the land supply of the country's island cells (the home islands' production), where an island has none otherwise.
    public class LandCountryDefinition
    {
        public string startOwner;
        public double? landSupply, garrison, islandSupply;
        public double tempo = LandRegionDefinition.DefaultTempoDays;
        public List<double[]> supplyFrom = new List<double[]>();
        // (Rework I1b: the fronts are filled with divisions as in HoI4) Its territorial reserve: how many
        // second-line divisions it may raise on the spot where its side's line is not held even thinly and no rear division joined to it by
        // land can come (Sim/Fronts/LandBattle.ThinLine, Territorials), 0-MostTerritorials, 0 (left out) none; "territorialNames": its districts, the
        // prefixes taken in turn ("Hokkaido 1st Territorial Division", "Tohoku 1st ...", left out: the country's name); "nation": its
        // divisions' nation in "divisionTemplates" (left out: its pool's, else the country's own name), its infantry (else its first type).
        public const int MostTerritorials = 200;
        public int territorials;
        public List<string> territorialNames = new List<string>();
        public string nation;
    }

    // (Rework H1b-2: the war is lost on land when blue holds no land in continental Europe (Iberia not counted) or Japan
    // is completely invaded; red loses on land in the Atlantic only (Moscow and its core); in the Pacific red can only lose through war
    // will) One way the war ends on land, for "loser" (Sim/Fronts/FrontOutcomes.EndsTheWar, WarEndKind.Overrun), named "name" in the
    // papers:
    // - "noLand": it holds no cell of "countries" on a piece of land of "minPieceCells" or more (the islands aside);
    // - "allLand": the enemy holds every cell of "countries" and every base on them or inside its home "territory";
    // - "capital": the enemy holds "city" and "share" of the cells of "country".
    public class LandEndDefinition
    {
        public const string NoLand = "noLand", AllLand = "allLand", Capital = "capital";

        public string loser, rule, name;
        public List<string> countries = new List<string>();
        public int minPieceCells;
        public string city, country, territory;
        public double share = 0.5;
    }

    // (Rework H1; H1b-2) A region of the land war (H1's land fronts, campaign.json "landWar" "regions"): the land map's
    // cells whose centre is inside its "area" make it, the front there being named after it.
    // - "startLine": a polyline across it, "left" and "right" the sides holding the land on each hand facing along it from its first
    //   point (the line runs past the area at both ends): the cells inside the area start with that side, not their country's (the
    //   Central Front's Ems-Weser line, the Lyngen line, Korea's DMZ). "pockets": a side's polygons over that (the Chinhae beachhead).
    // - "cities": key cities, their war-will "weight" (H3).
    // - "ports": the bases across the sea feeding each side's army on its coast, besides those of its own coast (LandMap: Sasebo for
    //   Korea, Ominato for Hokkaido); a side is fed through those of them it holds.
    // - "startFront": (H1b-2) the war starts here: its armies are its divisions, no garrison (Korea, North Norway, the Central Front).
    // - "divisions": the order of battle at the start.
    // - (Rework H2: 6 cells in Korea are not the same as 6 cells in Europe) "tempo": the days a well-supplied, clearly
    //   superior side takes to overrun the region's depth (DefaultTempoDays, 30, left out); the hourly fighting there is scaled by it and
    //   by the region's own depth in cells (Sim/Fronts/LandBattle), so a big front and a small one fall in a like share of the war.
    // - (Rework H2: the side that attacks at the start pushes) "attacker": the side that pushes from the first hour; the other
    //   holds and counter-attacks where its local odds are best. Left out: the side on the other's ground pushes, else both hold.
    // - (Rework H2: new divisions arrive over time from each side's pool) "reinforcements": each side's pool, a division every
    //   "everyDays" at full supply (FrontReinforcementDefinition), while the region's front is open.
    public class LandRegionDefinition
    {
        public const double DefaultTempoDays = 30;

        public string id;
        public string name;
        public List<double[]> area = new List<double[]>();
        public FrontLineDefinition startLine;
        public List<FrontPocketDefinition> pockets = new List<FrontPocketDefinition>();
        public List<KeyCityDefinition> cities = new List<KeyCityDefinition>();
        public Dictionary<string, List<string>> ports = new Dictionary<string, List<string>>();
        public bool startFront;
        public List<DivisionDefinition> divisions = new List<DivisionDefinition>();
        public double tempo = DefaultTempoDays;
        public string attacker;
        public List<FrontReinforcementDefinition> reinforcements = new List<FrontReinforcementDefinition>();

        // (The area's polygon test, a territory's: ray casting, its bounding box first.)
        [JsonIgnore] private TerritoryDefinition _area;

        public bool Contains(double lat, double lon) => (_area ??= new TerritoryDefinition { name = id, polygon = area }).Contains(lat, lon);

        public List<string> PortsOf(string sideId) =>
            sideId != null && ports != null && ports.TryGetValue(sideId, out List<string> list) && list != null ? list : new List<string>();
    }

    // A front's start line: its points, and the side on each hand of it facing along it from the first point.
    public class FrontLineDefinition
    {
        public List<double[]> points = new List<double[]>();
        public string left, right;
    }

    // A side's pocket at the start, over the line's owners: a polygon (a territory's) and its side.
    public class FrontPocketDefinition : TerritoryDefinition
    {
        public string side;
    }

    // A key city of a front (H3: holding it moves war will by its weight).
    // (Rework H3: a capital costs its owner -15 and gives the taker +10; a major city -6/+4; a minor one -2/+1) Its
    // "tier": "capital", "major" or "minor"; left out, from its weight (Tier: 4 or more a capital, Seoul, Pyongyang, Taipei, Bonn; 2 or 3
    // major; less, minor).
    public class KeyCityDefinition
    {
        public const string Capital = "capital", Major = "major", Minor = "minor";
        public const double CapitalWeight = 4, MajorWeight = 2;

        public string name;
        public double lat, lon;
        public double weight = 1;
        public string tier;

        [JsonIgnore] public string Tier => tier == Capital || tier == Major || tier == Minor ? tier : weight >= CapitalWeight ? Capital : weight >= MajorWeight ? Major : Minor;

        // (Rework H1b-2) Its weight for a front's blow (FrontOutcomes.Blow): its own, at least its tier's (a "keyCities" city has a tier and
        // no weight).
        [JsonIgnore] public double Weight => Math.Max(weight, Tier == Capital ? CapitalWeight : Tier == Major ? MajorWeight : 1);
    }

    // A division (or a brigade) of a front's order of battle at the start: its side and nation, its type (a template of its nation), where
    // it stands, its strength (% of its establishment; 100 left out). A "brigade" fights at BrigadeShare of a division of its template
    // (H1's divisions are counters; North Norway's and Taiwan's armies were brigades).
    // (Rework I1c) "corps": the id of its corps or army in "landWar" "corps" (a corps of its side); left out, none (attached at
    // runtime to the nearest corps of its side on its front: Sim/Fronts/FrontCorps).
    public class DivisionDefinition
    {
        public string name, side, nation, type, corps;
        public double[] at;
        public double strength = 100;
        public bool brigade;
    }

    // (Rework I1c: real named corps, drafted from the period's orders of battle) A real corps or army of the period,
    // the formation its divisions are drawn as when the map is zoomed out (Sim/Fronts/FrontCorps): "id" (letters, digits, '_' and '-', once
    // in the campaign), "name" its short display name in the counters' capitals ("V CORPS (US)", "8th GUARDS ARMY"), "side", "nation" (its
    // headquarters' nation: a template nation, "US" for the ROK/US I Corps Group), "echelon" "corps" (XXX) or "army" (XXXX: a Pact or KPA
    // army, a Japanese regional army, a military district or group of forces), "parent" the command above it as the tooltip names it
    // ("CENTAG", "Third ROK Army"; left out, none).
    public class CorpsDefinition
    {
        public const string Corps = "corps", Army = "army";
        public string id, name, side, nation, parent;
        public string echelon = Corps;
        // ((Rework I1c) "support": a command that is no field army (special forces, marines and naval infantry, the airborne
        // troops): far out, at the army step, its divisions go with the nearest field army of its side on its front, Sim/Fronts/FrontCorps.)
        public bool support;

        public bool IsArmy => echelon == Army;
    }

    // (Rework I2: rail nodes hand-placed per campaign, joined by straight lines along the main real routes) A campaign's
    // rail network: its "nodes" (RailNodeDefinition), its "links" ([a, b] node id pairs, a straight track over land) and its "crossings"
    // (RailCrossingDefinition: a tunnel, bridge, causeway or rail ferry joining two pieces of land, carrying supply while both
    // its ends are the side's). Drafted from the period's main lines: 2-5 nodes a theatre.
    public class RailDefinition
    {
        public List<RailNodeDefinition> nodes = new List<RailNodeDefinition>();
        public List<string[]> links = new List<string[]>();
        public List<RailCrossingDefinition> crossings = new List<RailCrossingDefinition>();

        public RailNodeDefinition Node(string id) => id == null || nodes == null ? null : nodes.FirstOrDefault(n => n?.id == id);
    }

    // (Rework I2) A rail node: "id" (letters, digits, '_' and '-', once), "name", "lat"/"lon", "kind" (city, junction, port or
    // depot), "country" (a "landNations" key), "theatre" (the draft's grouping, shown nowhere); "baseId" the campaign base it stands at (a
    // port or naval base there lands sea supply on the rail); "source" a source of its country's land supply (a capital-tier city, a
    // "supplyFrom" place, an island country's heartland); "bend" a minor station that only lets a line follow a coast: drawn without a dot,
    // no strike target, still taken with its ground. (Junctions and depots are strike targets: IsTarget.)
    public class RailNodeDefinition
    {
        public const string City = "city", Junction = "junction", Port = "port", Depot = "depot";
        public static readonly string[] Kinds = { City, Junction, Port, Depot };

        public string id, name, kind = City, country, theatre, baseId;
        public double lat, lon;
        public bool source, bend;
    }

    // (Rework I2) A crossing over water between two nodes: "kind" tunnel, bridge, causeway (a fixed link) or ferry (carries
    // supply as a track, drawn dotted, never a strike target or a junction's link), "name" as the tooltip names it.
    public class RailCrossingDefinition
    {
        public const string Ferry = "ferry";
        public static readonly string[] Kinds = { "tunnel", "bridge", "causeway", Ferry };

        public string a, b, kind, name;

        public bool Fixed => kind != Ferry;
    }

    // (Rework H2) A side's reinforcements on a front: "count" divisions of "nation", one every "everyDays" at full supply (slower
    // as its supply falls, none out of supply), their types taken in turn from "types", named "<name> 1st Infantry Division" and on
    // ("brigade": brigades). Each entry's "name" is its key in the save (FrontState.Reinforcements): once among all.
    // (Rework H1b-2) In "landWar" "pools": a country's own ("country"), sent while an enemy division stands on that country's front; or
    // one for a front ("front": a region's id or a country's name), sent while both sides' divisions stand in its theatre
    // (the Bulgarian army into Greece's front, the Syrian into Turkey's).
    // ((Rework P8, package R2: troop convoys) "byConvoy": brought by troop convoys the game master sails (AI/TroopConvoys)
    // from the port "from" to the first of "to" its side holds, one every "everyDays" while the game master runs the side; each that arrives
    // lands its division at the share of its merchants still afloat, one sunk brings nothing. Without the game master, the timer as before.)
    // ((Fix: no pool, divisions made at a standard rate and sent; REFORGER is one exception built on top as a feature of
    // that campaign, none after week 1) No longer schedules: every side's
    // divisions come from the standard production (Sim/Fronts/LandBattle.Production.cs) and an entry without "wave" is ignored. "wave": true,
    // in a region's "reinforcements": a finite wave, "count" divisions over the first "days" from its front's opening, straight into that
    // front's theatre (the Atlantic campaigns' US REFORGER only).
    public class FrontReinforcementDefinition
    {
        public string name, side, nation, country, front;
        public List<string> types = new List<string>();
        public double everyDays = 4;
        public int count;
        public bool wave;
        public double days;
        public bool brigade;
        public bool byConvoy;
        public string from;
        public List<string> to = new List<string>();
    }

    // (Rework H1) A nation's division of a type: its attack and defence at full strength and organisation (a division of
    // the mid-1970s/80s about 6-14), its armour (the share of hard targets in it, 0-1: what anti-tank weapons and HoI4's piercing will
    // read in H2) and its organisation at full (0-100: what breaks first, and its readiness to fight on).
    public class DivisionTemplateDefinition
    {
        public static readonly string[] Types = { "infantry", "mechanised", "armour", "marines", "airborne" };
        public const double MostOrganisation = 100, BrigadeShare = 1.0 / 3;

        public string nation, type;
        public double attack, defence, armour;
        public double organisation = 60;
    }

    // The theatre. Longitudes run on past 180 across the date line (lonMax 210 = 150W; see GeoPoint.Lon180).
    public class GeoBounds
    {
        public double latMin, latMax, lonMin, lonMax;

        public bool Contains(double lat, double lon) =>
            lat >= latMin && lat <= latMax && lon >= lonMin && lon <= lonMax;

        // A longitude from the game (-180..180) as the campaign counts it: of lon and lon ± 360, the one nearest
        // the theatre's middle.
        public double Continuous(double lon)
        {
            double middle = (lonMin + lonMax) / 2, best = lon;
            foreach (double other in new[] { lon - 360, lon + 360 })
            {
                if (Math.Abs(other - middle) < Math.Abs(best - middle))
                    best = other;
            }
            return best;
        }
    }

    public class MapViewDefinition
    {
        public double lat, lon, pixelsPerDegree;
    }

    public class SideDefinition
    {
        public string id;
        public string name;
        public List<string> nations = new List<string>();
        // Its headquarters as a message designator, for briefings ("CINCPACFLT"); none: "COMMANDER, <NAME>".
        public string hq;
        // Where the Admiralty's orders come from, for their briefings ("CNO WASHINGTON DC"); none: "ADMIRALTY".
        public string command;
        // ((Rework Q4.4) The newspaper of the end of the war's front page ("The Pacific Stars and Stripes"); none: WarEndPage.NoNewspaper.)
        public string newspaper;
        // "#RRGGBB"
        public string color;
        // Campaign points at the start (income from held bases is added every day).
        public int startingPoints;
        // Not playable yet: its start screen card says "Coming soon" (the AI still commands it).
        public bool comingSoon;
        // (0.25: red is played in its own campaign) Never played in this campaign: the AI commands it, and the start screen
        // doesn't show it at all (not even as a "Coming soon" card).
        public bool aiOnly;
        // ((Rework N2) Its merchant tonnage at the start, a share of what its lanes need (Sim/Lanes/LaneFlow.NeedOf: the
        // tonnage that carries a day's depot production to every base over each lane's round trip): Pacific 1985 0.6, Red Tide 0.95,
        // Atlantic 1972 0.65; one figure a campaign, on both sides, for whichever is played). Only the player's side uses it: the AI's
        // starts at 100 % (LaneFlow.StartShareOf). None (0): LaneFlow.DefaultPoolShare.)
        public double merchantPool;

        // The player may choose it on the start screen.
        [JsonIgnore] public bool Playable => !aiOnly && !comingSoon;
    }

    [JsonConverter(typeof(StringEnumConverter))]
    public enum BaseKind
    {
        NavalBase,
        Port,
        AirBase,
    }

    public class BaseDefinition
    {
        public string id;
        public string name;
        public string side;
        // Game nation (nations_reference.ini: US, Japan, Soviet, China, ...), used for the flag.
        public string nation;
        public BaseKind kind;
        public double lat, lon;
        // Campaign points per day while the base is held.
        public int income;
        // Can build ships: shown with a yard badge. Since 0.22 (Tsoying, Qingdao and Huangpu showed one and
        // built nothing) the "yards" list decides (Load sets it from IsYard).
        public bool shipyard;
        // Aircraft the base can hold (air bases); 0 = no limit shown.
        public int aircraftCapacity;
        // An air base's supply port: its fuel and weapons come in there and go on overland. None: the airfield is
        // supplied by sea itself (an island such as Wake or Midway).
        public string port;
        // Shown with its port on the map as one base, however far apart (ColocatedPort).
        public bool colocated;
        // A depot: makes fuel and weapons for its side and sends them out in convoys (Pearl Harbor, Yokosuka, ...).
        public bool depot;
        // A depot's convoys (Sim/SupplyFleet.MerchantsPerConvoy merchants each) and escort frigates, for whichever side
        // holds it (0.19); 0: SupplyFleet.DefaultConvoys, and half as many escorts.
        public int convoys, escorts;
        // The depot this base's convoys come from while its side holds both (the player may choose another: the Convoys
        // panel); none: the nearest.
        public string supplyFrom;
        // A depot's airlift flights (0.20, Sim/Airlift: Airlift.FlightSize transports each, at its airfield); 0: one.
        public int airlifts;
        // Taken by the enemy in the war's first days (0.19): half a garrison and low stocks at the start.
        public bool captured;
        // Stocks beyond what its forces give it (0.19.1: Darwin and Apra, especially for Harpoons): rounds by supply
        // class (Data/SupplyClass: "AntiShip", "Torpedo"...), in its target too, so supply keeps them up; and the share of
        // its target it holds at war's outbreak (0: Sim/Supply.StartShareOf's).
        public Dictionary<string, int> stores = new Dictionary<string, int>();
        public double startShare;
        // On its side's home soil (0.21, Sim/Victory): mainland Russia and China, mainland Australia. The enemy wins without
        // taking it; islands (Sakhalin, Hainan, Zhoushan, Taiwan) are not.
        public bool homeland;
        // (Atlantic 1972) The AI's line between its northern and southern fronts here (campaign.json ai.frontLat: AI/AiFronts.North).
        [JsonIgnore] public double FrontLat = AiDefinition.DefaultFrontLat;
        // Sides for which it isn't an objective though not home soil (0.22: Hawaii exempt: Pearl Harbor and Hickam for
        // red, Sim/Victory); its own side must still hold it.
        public List<string> notObjectiveFor = new List<string>();
        // A depot's share of its side's daily production (0.22: each depot a fixed daily production; Sim/Supply), as a
        // weight against its side's other depots in campaign.json: each makes weight ÷ (their weights together) of the side's
        // day, held or not, so taking one cuts the side's supply by its share. 0: 1, every depot the same (as before).
        public double production;
        // (Rework N1: Norfolk and Halifax top up Faslane and Naples across the Atlantic; F18: Norfolk alone) The other depots of its side this
        // depot keeps topped up by sea: a transatlantic trunk lane each (Sim/Lanes: drawn with its quality from N1, its flow from N2), so
        // cutting the GIUK gap or the mid-Atlantic starves Europe. Only a depot may have it, each a depot of its own side, not itself.
        public List<string> topsUp = new List<string>();
        // (0.23: airbases in battles) An air base as it stands in a played battle (Sim/BattleFields.ModelOf): the game's
        // airbase unit, its variant, its runway's heading and its place; null, or a part left out: its nation's default.
        public FieldDefinition field;
        // (Rework D1: each base gets a weight (key/major/minor) in campaign.json; the bases themselves don't change) What losing it
        // costs its holder's war will (Sim/WarWill: key 15, major 6, minor 2 by default; its own side retaking it gets some back). Left out
        // (a campaign that has none yet): Weight's guess, a depot key, a naval base major, any other minor.
        public BaseWeight? weight;

        [JsonIgnore] public BaseWeight Weight => weight ?? (depot ? BaseWeight.Key : kind == BaseKind.NavalBase ? BaseWeight.Major : BaseWeight.Minor);

        public bool IsObjectiveExemptFor(string sideId) => notObjectiveFor != null && notObjectiveFor.Contains(sideId);
    }

    // (Rework D1) A base's weight in the war (BaseDefinition.weight): campaign.json "key", "major" or "minor".
    public enum BaseWeight
    {
        Minor,
        Major,
        Key,
    }

    // (Rework D1) The war will's numbers (campaign.json "warWill"; Sim/WarWill), in
    // points of a meter from 0 to 400 (Most), losses as positive numbers (taken off the side that suffers them):
    // - each side's meter at the start ((F9) by side in `starts`, "blue": 112; a side not named there: `start`, 200);
    // - a base lost, by its weight; given back to the side whose own base it is when it retakes it (+7/+3/+1);
    // - ships sunk: a carrier (CarrierAir.IsCarrier: a Kiev too), a capital ship (CommanderGroups.CapitalTonnes and more), any other
    //   warship (a convoy's escort and an auxiliary too; never a merchant: its convoy counts), a nuclear submarine, any other
    //   submarine; aircraft one point an `aircraftPerPoint` lost, the remainder carried;
    // - a convoy lost, once, when `convoyLostShare` or more of its merchants are sunk;
    // - an operation of the player's done or failed (an Admiralty operation, a war-plan objective), an AI landing beaten or called off;
    // - an airliner shot down, to the side that fired;
    // - war weariness, both sides, `wearinessPerDay` (2 a day), `behindFactor` times as much for a side `behindBy` points or
    //   more behind the other, a gap it started with not counted (WarWill.Behind);
    // - a change of `messageAt` or more told to the player (smaller ones gathered until together they reach it);
    // - (rework D2, Sim/WarEnding) the thresholds: `pressureAt` (50) a staff message, once a side; `talksAt` (25) the talks open, the side
    //   ahead by `termsLead` (10) or more may end the war on terms, within it an armistice is offered; an offer again every
    //   `offerEveryDays` (3) while the talks hold, another kind `switchHours` (12) after the last at the soonest. 0 is collapse.
    //   ((F9) Pressure doubled to 100 with the start values above 100; talks stay at 25.)
    //   ((1.0.1: top 1000, starts scaled x2.5 too) Every start x2.5; pressure and talks stay 100 and 25, the meter
    //   looks as before; the points (bases, ships, aircraft, weariness ...) unchanged. A save begun on the 400 scale keeps it (Sim/WarWill.Scale).)
    public class WarWillDefinition
    {
        // ((400, each start doubled, pressure and talks where they were) Every meter's top, 400: the campaign's values are only where each side starts; victories, bases
        // retaken and operations can raise it to this (Sim/WarWill.Max). An older save's top stays 100.)
        // ((1.0.1: the max war will raised to 1000) 1000; a save begun on 400 keeps its 400 (WarWillState.Top).)
        public const double Most = 1000;
        public double start = 1000;
        public Dictionary<string, double> starts = new Dictionary<string, double>();
        // ((Rebalance trial) Objectives up, the body count down: bases
        // 15/6/2 -> 50/20/6, retaken 7/3/1 -> 25/10/3, carrier 10 -> 20, capital ship 5 -> 8, warship and submarine 1 -> 0.5, nuclear
        // submarine 2 -> 1, an AI landing beaten off 5 -> 15, a lane cut 1 -> 3 a day (lanePerDay); an operation failed in a commander's
        // hands 5 -> 1 (operationHandedFailed: "removing or diminishing the war will penalty ... when it's the AI performing it").)
        public double keyBase = 50, majorBase = 20, minorBase = 6;
        public double keyRetaken = 25, majorRetaken = 10, minorRetaken = 3;
        public double carrier = 20, capitalShip = 8, warship = 0.5, nuclearSubmarine = 1, submarine = 0.5;
        public int aircraftPerPoint = 10;
        public double convoy = 3, convoyLostShare = 0.5;
        public double operation = 5, aiLanding = 15;
        public double operationHandedFailed = 1, lanePerDay = 3;
        public double airliner = 8;
        public double wearinessPerDay = 2, behindBy = 15, behindFactor = 1.5;
        public double messageAt = 3;
        public double pressureAt = 100, talksAt = 25, termsLead = 10, offerEveryDays = 3;
        // ((Rework D2) An offer of another kind, the situation changed, comes at once only this long after the last.)
        public double switchHours = 12;

        // ((1.0.1: campaigns written for 1.0's 400) A campaign.json "warWill" that leaves pressure or talks out, with a side starting at
        // any start: 1.0's 100 and 25. Left out is told by the NaN put
        // in before reading. A campaign is never scaled: its starts are its own.)
        public const double OldPressureAt = 100, OldTalksAt = 25;

        [System.Runtime.Serialization.OnDeserializing]
        private void BeforeReading(System.Runtime.Serialization.StreamingContext context) => pressureAt = talksAt = double.NaN;

        [System.Runtime.Serialization.OnDeserialized]
        private void AfterReading(System.Runtime.Serialization.StreamingContext context)
        {
            if (double.IsNaN(pressureAt))
                pressureAt = OldPressureAt;
            if (double.IsNaN(talksAt))
                talksAt = OldTalksAt;
        }

        public double Lost(BaseWeight weight) => weight == BaseWeight.Key ? keyBase : weight == BaseWeight.Major ? majorBase : minorBase;
        public double Retaken(BaseWeight weight) => weight == BaseWeight.Key ? keyRetaken : weight == BaseWeight.Major ? majorRetaken : minorRetaken;

        // A side's meter at the start of a new campaign: its `starts` entry, else `start`.
        public double StartOf(string sideId) => sideId != null && starts != null && starts.TryGetValue(sideId, out double value) ? value : start;

        // Why the block can't be used, or null (CampaignDefinition.Validate); `sideIds`: the campaign's sides, which `starts` may name only.
        public string Refused(IEnumerable<string> sideIds = null)
        {
            if (!(start > 0 && start <= Most))
                return $"\"start\" is {start}; above 0, at most {Most:0}";
            var sides = sideIds == null ? null : new HashSet<string>(sideIds);
            foreach (var side in starts ?? new Dictionary<string, double>())
            {
                if (sides != null && !sides.Contains(side.Key))
                    return $"\"starts\" names \"{side.Key}\", no side of the campaign";
                if (!(side.Value > 0 && side.Value <= Most))
                    return $"\"starts\" gives {side.Key} {side.Value}; above 0, at most {Most:0}";
            }
            // (The thresholds are bounded by the starts below, and the top: not by the points' 0 to 100.)
            double[] points = { keyBase, majorBase, minorBase, keyRetaken, majorRetaken, minorRetaken, carrier, capitalShip, warship, nuclearSubmarine, submarine,
                                convoy, operation, aiLanding, airliner, wearinessPerDay, behindBy, messageAt, termsLead };
            if (points.Any(p => double.IsNaN(p) || p < 0 || p > 100))
                return "every number of points is 0 to 100";
            if (double.IsNaN(pressureAt) || double.IsNaN(talksAt) || pressureAt > Most)
                return $"\"pressureAt\" {pressureAt} and \"talksAt\" {talksAt}: numbers, at most {Most:0}";
            if (aircraftPerPoint < 1)
                return $"\"aircraftPerPoint\" is {aircraftPerPoint}; 1 or more";
            if (!(convoyLostShare > 0 && convoyLostShare <= 1))
                return $"\"convoyLostShare\" is {convoyLostShare}; above 0, at most 1";
            if (!(behindFactor >= 1 && behindFactor <= 10))
                return $"\"behindFactor\" is {behindFactor}; 1 to 10";
            double lowest = starts == null || starts.Count == 0 ? start : Math.Min(start, starts.Values.Min());
            if (!(talksAt > 0 && talksAt < pressureAt && pressureAt < lowest))
                return $"\"talksAt\" {talksAt} and \"pressureAt\" {pressureAt}: above 0, talks below pressure, pressure below every start";
            if (!(offerEveryDays > 0 && offerEveryDays <= 30))
                return $"\"offerEveryDays\" is {offerEveryDays}; above 0, at most 30";
            if (!(switchHours >= 0 && switchHours <= 240))
                return $"\"switchHours\" is {switchHours}; 0 to 240";
            return null;
        }
    }

    // (0.23) An air base's field in a battle (BaseDefinition.field): the game's land unit (airfield_small_1, wp_airbase_4, ...),
    // its variant, its runway's true bearing (degrees, 0-360) and where it stands (its runway's middle, within MostOffNm of the
    // base); each null: the default.
    public class FieldDefinition
    {
        public string unit;
        public string variant;
        public double? heading;
        public double? lat, lon;

        public const double MostOffNm = 10;

        // (0.23: the game has assets for it) The game's airbase land units a field can stand as (the 13 whose [General]
        // LandUnitSubType is Airbase), each with whether it takes large aircraft (a Tu-16,
        // a P-3, a B-52: wp_airbase_3, the small fighter field, doesn't, "too small for large aircraft" in its file) and how far
        // its runway is turned from north-south at Heading=0 (wp_large_pvo_airbase's and is_airbase_keflavik's run east-west).
        // (0.23: defences move off the runway) And how far it reaches from its point, in metres, along its Heading
        // and across it: the farthest of its flight deck's pads, launch, recovery and taxi points (Sim/BattleFields.OnField).
        public static readonly IReadOnlyDictionary<string, (bool TakesLarge, double RunwayTurnDeg, double AlongM, double AcrossM)> Airbases =
            new Dictionary<string, (bool, double, double, double)>(StringComparer.Ordinal)
            {
                ["airfield_small_1"] = (true, 0, 658, 184), ["nato_small_airbase"] = (true, 0, 690, 101), ["nato_very_small_airbase"] = (true, 0, 729, 98),
                ["wp_airbase_1"] = (true, 0, 1660, 1423), ["wp_airbase_2"] = (true, 0, 1519, 884), ["wp_airbase_3"] = (false, 0, 605, 202),
                ["wp_airbase_4"] = (true, 0, 662, 168), ["wp_airbase_5"] = (true, 0, 1344, 646), ["wp_large_pvo_airbase"] = (true, 90, 433, 1466),
                ["is_airbase_akureyri"] = (true, 0, 690, 101), ["is_airbase_isafjordur"] = (true, 0, 729, 98), ["is_airbase_keflavik"] = (true, 90, 420, 1445),
                ["is_airbase_reykjavik"] = (true, 0, 903, 331),
            };

        public static bool TakesLarge(string unit) => unit != null && Airbases.TryGetValue(unit, out var model) && model.TakesLarge;
    }

    public class StraitDefinition
    {
        public string name;
        public List<double[]> points = new List<double[]>();
        // ((1.0.1 package 7: the Kanmon Strait is navigable for ships but must not cut the Kyushu-Honshu land
        // link (there is a rail tunnel, and the land war must not change)) A sea passage the land is linked across (a tunnel, a bridge):
        // carved for ships (the sailing grid, the sectors, the SEAL spots), never for the land war's cells (tools/LandBake carves ForLand only,
        // and LandMap.CampaignInputsHash hashes only those).
        public bool landLink;

        // The straits the land war's cells are cut by: those with no land link.
        public static IEnumerable<StraitDefinition> ForLand(IEnumerable<StraitDefinition> straits) =>
            (straits ?? Enumerable.Empty<StraitDefinition>()).Where(s => s != null && !s.landLink);
    }

    // (Rework F3) One of the player's side's fleets: its fleet base ("base": a base id, the player's side's where it can be; the
    // depot chain of F3b supplies the fleet's ports from it) and the theatre's sea regions the campaign gives it ("regions", fixed in play).
    // ((Rework F3b: both sides use the chain) Any side's fleets: the command tree is the player's side's (CommandSideId), the
    // enemy's only feed its supply chain (its AI stays one commander). "side": its side (none: its base's side in campaign.json); "depot": the
    // depot its fleet base draws from (Sim/Lanes/SupplyChain: a fleet base that is a depot itself feeds its own fleet; none, or that depot
    // lost: the nearest depot still its side's).)
    public class FleetDefinition
    {
        public string id, name;
        public string @base;
        public string side, depot;
        public List<string> regions = new List<string>();
        // ((Rework F4: each fleet's navy set explicitly in campaign.json; sectors follow their fleet unless set) The navy its
        // commanders come from (Data/navies.json id), for the fleet and its sectors; a sector of another navy by its region id (sectorNavies).
        // Left out: its fleet base's nation's navy.)
        public string navy;
        public Dictionary<string, string> sectorNavies = new Dictionary<string, string>();
    }

    // (Rework F3: one fixed map of sea regions per theatre, the same regions for both sides) A theatre's sea regions file
    // (mod/dynamic_campaigns/sea_regions_*.json), shared by its campaigns.
    public class SeaRegionsDefinition
    {
        public string name;
        public List<SeaRegionDefinition> regions = new List<SeaRegionDefinition>();
    }

    // ((Rework G11, Ivy Bells) A cable to tap: its name as the order says it ("Okhotsk": "Tap the Okhotsk cable"), the sea it lies in, its place, and the sentence the order's
    // SITUATION opens with.)
    public class CableTapDefinition
    {
        public string name, sea, story;
        public double lat, lon;
    }

    // One sea region: named by geography, its areas the polygons the bake starts from.
    public class SeaRegionDefinition
    {
        public string id, name;
        public List<List<double[]>> areas = new List<List<double[]>>();
    }

    // (Rework F3) One sector, as the mod uses it: a sea region with the fleet the campaign gives it (CampaignDefinition.ValidateSectors), and
    // the areas the bake starts from ([lat, lon] polygons, the campaign's longitudes, continuous past 180 as the bounds'; land inside them is
    // not taken from them but from the nearest sea, so they may cross it freely).
    public class SectorDefinition
    {
        public string id, name, fleet;
        public List<List<double[]>> areas = new List<List<double[]>>();
        // ((Rework F3b) Its fleet on each side that has fleets (by side id): `fleet` is the command side's (CampaignDefinition.CommandSideId).)
        [JsonIgnore] public Dictionary<string, string> Fleets = new Dictionary<string, string>();

        public string FleetOf(string sideId) => sideId != null && Fleets.TryGetValue(sideId, out string id) ? id : null;
    }

    public class MapLabelDefinition
    {
        public string text;
        public double lat, lon;
        public int fontSize = 28;
    }

    public class TrafficDefinition
    {
        // Busy sea routes; merchant traffic is densest along them.
        public List<ShippingLane> lanes = new List<ShippingLane>();
        // Unit files for merchants, for fishing boats by the nation of the nearest coast ("default" for any
        // other), and for marine life.
        public List<string> merchants = new List<string>();
        public Dictionary<string, List<string>> fishing = new Dictionary<string, List<string>>();
        public List<string> marineLife = new List<string>();
        // Civil air traffic: airways between the region's airports (weighted as the lanes), and the airliners flying them
        // ("unit/SquadronN": the unit file and its airline, a squadron of its _squadrons.ini; repeats weight it).
        public List<ShippingLane> airways = new List<ShippingLane>();
        public List<string> airliners = new List<string>();
    }

    // Supply convoys by nation: the merchants they sail (unit files; each under a variant of the nation's flag) and
    // the frigate escorting them. A nation with none uses the first of its side's nations that has some.
    public class ConvoyDefinition
    {
        public Dictionary<string, List<string>> merchants = new Dictionary<string, List<string>>();
        public Dictionary<string, string> escorts = new Dictionary<string, string>();
        // The transport type of a nation's airlift flights (0.20: Sim/Airlift, kept at its side's depots' airfields).
        public Dictionary<string, string> airlifts = new Dictionary<string, string>();
    }

    // Ground forces (Sim/Invasions):
    // - units: the landing forces a side raises and carries in assault ships (a battalion: its strength, and the game's
    //   land units that stand for it, "unit x n");
    // - garrisons: the land units defending a base, by its nation ("unit x n"); since 0.22 (coastal units in the
    //   battle, garrison size based on the amount of supplies, anti-ship batteries 0-4 by stock %,
    //   plus some ground troops and air defence to populate the battle) its
    //   anti-ship batteries in the order they stand (coastal missiles, else guns), as many of the first as its stock level
    //   gives it (Invasions.Batteries: 0-4);
    // - airDefence and troops (0.22): its SAM sites, and its ground troops (armour, infantry carriers, anti-aircraft guns), by
    //   nation, as many of each list's first as garrisonSize gives its kind (NavalBase, Port, AirBase; Depot for a depot when
    //   given), whatever its stocks;
    //   garrisonStrength (NavalBase, Port, AirBase) is the older garrisons' strength, kept for the landing battle unused;
    // - lift: battalions each assault ship class carries.
    public class GroundDefinition
    {
        public List<GroundUnitTemplate> units = new List<GroundUnitTemplate>();
        public Dictionary<string, List<string>> garrisons = new Dictionary<string, List<string>>();
        public Dictionary<string, List<string>> airDefence = new Dictionary<string, List<string>>();
        public Dictionary<string, List<string>> troops = new Dictionary<string, List<string>>();
        // (What a nation's bases can buy (the Defences tab, Sim/Invasions.Defences.cs), fitted to the campaign's year by hand: the land files have no
        // in-service key.)
        public Dictionary<string, List<DefenceOffer>> defences = new Dictionary<string, List<DefenceOffer>>();
        public Dictionary<string, GarrisonSize> garrisonSize = new Dictionary<string, GarrisonSize>
        {
            ["NavalBase"] = new GarrisonSize { airDefence = 2, troops = 3 },
            ["Port"] = new GarrisonSize { airDefence = 1, troops = 2 },
            ["AirBase"] = new GarrisonSize { airDefence = 2, troops = 2 },
        };
        public Dictionary<string, double> garrisonStrength = new Dictionary<string, double> { ["NavalBase"] = 6, ["Port"] = 3, ["AirBase"] = 3 };
        public Dictionary<string, int> lift = new Dictionary<string, int>();
    }

    // (A defence for sale: the game's land unit, the name it goes by, and its tier: "long" (long-range SAM), "hawk", "short" (short-range SAM),
    // "radar", "aa" (anti-aircraft gun), "coastal" (coastal gun), "antiship" (coastal missile battery). The tier sets its price and days, Invasions.PriceOf.)
    public class DefenceOffer
    {
        public string unit;
        public string name;
        public string tier;
    }

    // A base's fixed garrison by its kind (0.22): its SAM sites and its ground troops.
    public class GarrisonSize
    {
        public int airDefence;
        public int troops;
    }

    public class GroundUnitTemplate
    {
        public string id;
        public string name;
        public string side;
        public string nation;
        public double strength = 4;
        public List<string> landUnits = new List<string>();
    }

    public class ShippingLane
    {
        public string name;
        // Relative traffic: 1 = an ordinary route, 3 = one of the world's busiest (Taiwan Strait).
        public double weight = 1;
        // [lat, lon] points along the route.
        public List<double[]> points = new List<double[]>();
        // An airway's airlines ("unit/SquadronN", as traffic.airliners), when not any of the list.
        public List<string> airliners = new List<string>();
        // A shipping lane closed while the war lasts (CarrierSearch leaves it out). ((0.25.1) Not for airways any more:
        // none is suspended; each flies AirTraffic.WartimeShare of its traffic at the front.)
        public bool suspended;
    }

    public class RankDefinition
    {
        public string name;
        // Renown needed.
        public int renown;
    }

    // A class a side can order: a ship built at a shipyard of its nation, or aircraft delivered to an air base of its
    // nation. Unlocked from the rank with the same index as its tier (0: from the start). Cost (points) and build
    // time (days) default from the game's own rating of the unit (Sim/Shipyards).
    // A replenishment ship's load (campaign.json "replenishment"): fuel for other ships' bunkers, and weapons, by weight.
    public class ReplenishmentDefinition
    {
        public double fuelT;
        public double ammoT;
    }

    // (0.22 R5) A tanker's load (campaign.json "tankers"): the jet fuel it carries for other aircraft (t), on top of its own tanks.
    public class TankerDefinition
    {
        public double fuelT;
    }

    // (0.22 R4) Spy ships (AGIs) as a battle's extra, not campaign units (Sim/SpyShips): their unit files, the side and flag they
    // sail for, the chance of one at a battle on a shipping lane (traffic.lanes), none beyond laneNm of one, and how far off
    // the battle one starts (minNm-maxNm).
    public class SpyShipsDefinition
    {
        public List<string> units = new List<string>();
        public string side, nation;
        public double chance = 0.25, laneNm = 60, minNm = 10, maxNm = 25;
    }

    public class CatalogueEntry
    {
        public string unit;
        public string side;
        public string nation;
        public int tier;
        public bool aircraft;
        // A landing force (unit: a "ground.units" id), raised at a depot.
        public bool ground;
        public int cost;
        // (0.22: the carriers' prices doubled, without
        // shortening every other ship's build) The cost its build time goes by (Sim/Shipyards.RawShipDays) when
        // not its price; 0: its price. (0.23.1: unused in East Asia, whose carriers have their own days.)
        public int buildCost;
        public int days;
        // (Rework A4: historical class caps) A ship class's historical limit, for the player and the AI alike: no more of it on
        // the side, afloat and on order, than this many hulls of the class in service navy-wide in the campaign's year; a
        // sunk one frees its slot; only hulls flying the entry's nation count, never a named stand-in (Sim/ClassLimits). Null: none.
        // With a "pool" (variants of one class the game splits: the Perrys' short and long hulls, the Spruances' ASROC and ABL), the
        // pool's total, the same on each of its entries, caps them all together; "poolAlso": units of the pool outside the catalogue
        // whose hulls count too (the start-only Adams Mk-11 and Kashin of the Pacific).
        public int? limit;
        public string pool;
        public List<string> poolAlso;
        // (Deprecated: the AI's own cap of 0.20, Kirovs and Orels limited to 3 each at a time; rework A4 replaced it with
        // "limit".) An older or a third party's campaign.json "max" is read as its limit (Limit), for the player too now; 0: none.
        public int max;

        // Its limit: "limit", else an old "max"; null for none.
        [JsonIgnore] public int? Limit => limit ?? (max > 0 ? max : (int?)null);
    }

    // (Rework A4: our own name lists) hull_names.json: by ship class (unit id), the flag its names are for (a hull of another
    // flag takes none of them: the DDR's Osas have their own list, a Soviet Osa none) and its names in the order new ships take them,
    // the game's own first (as vessel_names.ini writes them), then hulls the game lacks; of the campaign's year ("year", checked at
    // load; 0: not said). Sim/HullNames.
    public class HullNamesDefinition
    {
        public int year;
        public Dictionary<string, ClassNames> classes = new Dictionary<string, ClassNames>();
        // ((Rework P7, package F: plausible names of extra hulls after the real ones are used) By navy (a side's
        // nation) and ship kind (Kinds: Sim/HullNames.KindOf), names in that navy's style that no ship of it bore, for the sides he doesn't
        // command once a class's real names are used up (Shipyards.NameHull), shared by every class of that kind. Checked at load: none empty or
        // twice in its navy, none a real name of that navy's classes listed here. Absent in a file: none, as before.)
        public Dictionary<string, Dictionary<string, List<string>>> extras = new Dictionary<string, Dictionary<string, List<string>>>();

        // ((Rework P7) "carrier": a navy may name its carriers apart from its other capital ships (a battleship); a navy
        // with no "carrier" list names its carriers from "capital" (Sim/HullNames.ExtrasFor).)
        public static readonly string[] Kinds = { "capital", "carrier", "escort", "patrol", "submarine", "ballistic", "landing", "auxiliary" };

        // A navy's extra names of a kind, or null.
        public List<string> ExtrasFor(string nation, string kind) =>
            extras != null && nation != null && kind != null && extras.TryGetValue(nation, out var kinds) && kinds != null
            && kinds.TryGetValue(kind, out List<string> names) && names != null && names.Count > 0 ? names : null;

        public class ClassNames
        {
            public string nation;
            public List<string> names = new List<string>();
        }

        // A class's names for a hull flying `nation`, or null (none listed, or not for that flag).
        public List<string> For(string unit, string nation) =>
            classes != null && unit != null && classes.TryGetValue(unit, out ClassNames named) && named?.names != null && (nation == null || named.nation == nation)
                ? named.names : null;
    }

    public class AiDefinition
    {
        // ((Rework P2: the AI no longer builds ships or aircraft) The AI's yard tiers went with its orders: no campaign.json gives
        // "startTier" or "daysPerTier" any more and nothing checks them. The two fields stay only for the in-game Guide's old line on the
        // enemy (UI/Strategy/GuideEntries), rewritten in its own pass; they go with it.)
        public int startTier;
        public double daysPerTier = 10;
        // (Atlantic 1972: at 25°N the whole North Atlantic was one front, 4 landing ships for three seas) The latitude between
        // the AI's northern and southern fronts (AI/AiFronts.North: its landing ships, landings and air arm kept on each): Pacific 1985's
        // 25°N (Taiwan and the north, the Philippines and the south); the Atlantic's 47°N (the Norwegian Sea and the Baltic, the
        // Mediterranean and the Black Sea).
        public const double DefaultFrontLat = 25;
        public double frontLat = DefaultFrontLat;
        // ((Rework P2: the tutorial gets a special version of the GM that serves the tutorial engine)
        // Whether the game master (AI/Cast, the rhythm) runs for the sides the player does not command: true unless campaign.json says
        // "gameMaster": false. Off, the enemy has its starting fleet and nothing else.)
        public bool gameMaster = true;
        // ((Rework P8, package H: scripted, then a gentle game master) The enemy held at the start (the Black Sea tutorial: "ai":
        // { "gameMaster": true, "hold": true }): a new game starts Held (CampaignState.Hold), the enemy attacking nothing and still defending, the
        // fronts it opened waiting; the game master runs for it only once the hold is lifted (for now F7's row only, AI/Hold.Lift), on Easy.)
        public bool hold;
        // ((Rework P8, package R1: full, plus the Atlantic reinforcements) Red Storm Rising's crossings: the big new groups (capital
        // and surface action templates) of the navies of the "crossFrom" ports, drawn for a "crossTo" sea region, are never placed there; they
        // are made in port at the first "crossFrom" port that passes the cast's port test and sail across to a naval base of their side in those
        // regions (AI/Crossings). Empty: no crossings (every other campaign).
        public List<string> crossFrom = new List<string>();
        public List<string> crossTo = new List<string>();
    }

    // A campaign's story: the opening SITREP's text for each side (by side id), in paragraphs, each part optional:
    // - situation: how the war came, and how it has gone so far;
    // - enemy: what is believed of the enemy, and of his intentions;
    // - intent: the commander's intent, what the side is to do.
    // The SITREP adds the live facts to each part (Sim/Story.Opening): bases in enemy hands, the enemy groups tracked and
    // the landings under way, our forces and where they are, our depots. Without a story it has those alone.
    public class StoryDefinition
    {
        public Dictionary<string, OpeningStory> opening = new Dictionary<string, OpeningStory>();
    }

    public class OpeningStory
    {
        public List<string> situation = new List<string>();
        public List<string> enemy = new List<string>();
        public List<string> intent = new List<string>();
    }

    public class InvasionDefinition
    {
        // The landing force (a surface force at sea: "at"), the ground forces it carries, the force that escorts it (its
        // ships join the landing force, as the AI's escorts do), the base it lands at, and how many hours it holds where it
        // is before it sails for it (so that two landings go in together).
        public string landing, escort, target;
        public List<string> troops = new List<string>();
        public double sailHours;
    }

    // ((Rework P6, package A1) One entry of campaign.json "enemyLandings": a big
    // landing of the game master's, taken in the list's order (the side's entries, those with "opening" left out). "side": the side that
    // lands. "target": the base it lands on (a port, a naval base, or an island airfield with no port), and/or "beach": a beach as a named
    // point of a land war region (with a target too, the beach is that port's alternative: package A2 lands there when its garrison is at
    // most half the port's). "once": "his" for a counter-landing (the place is the lander's own at the start; the entry lives only while the
    // other side holds it). "from": the starting ports in order, the first preferred, then the fallbacks (each must pass the cast's 300 nm test
    // when the force is made). "opening": true for an opening landing's retry: not a list entry, only the ports and the target
    // the retry of a failed opening on that target takes. Checked at load: an entry that can't be used is logged (LoadNotes) and left out,
    // never thrown; a beach is checked against the land cells when they load (CampaignSim: Refused).
    public class EnemyLandingDefinition
    {
        public const string His = "his";

        public string side, name, target, once;
        public EnemyBeachDefinition beach;
        public List<string> from = new List<string>();
        public bool opening;

        // (Set as the land cells load: why its beach can't be used; null: usable, or not checked yet.)
        [JsonIgnore] public string Refused;
    }

    // ((Rework P6, A1) A beach of "enemyLandings" or "enemyDistractions": its name, a point on its coast (lat, lon) and the land war region it
    // lies in ("landWar" "regions" id). The landing comes ashore on the coastal cell nearest the point (EnemyLandingPlaces.BeachCell).
    public class EnemyBeachDefinition
    {
        public string name, region;
        public double lat, lon;

        // ((P6, package C) Its land cell, found once as the land cells load (EnemyLandings.CheckBeaches): the plan reads it, never walks the
        // cells again. Null: none, or not loaded yet.)
        [JsonIgnore] public string CellId;
    }

    // ((Rework P6, A1) One place of campaign.json "enemyDistractions": "kind" "landing" (a small real
    // landing on a minor place: a "target" that is a minor port or an island airfield with no port, or a "beach"; never a depot, a yard or a
    // naval base), "feint" (a landing force made exactly as a landing that turns back: its decoy "target", any base of the other side) or
    // "demonstration" (a surface group off a coast: "point" [lat, lon] at sea). "once": "his" as for "enemyLandings". "homeland": the place
    // lies in the other side's homeland (only where its homeland is spared, a campaign with "outposts" for it, and only for a
    // small landing); checked against its territories at load. "weekly": too far to show itself one or two days before a big landing, so
    // only the game master's own weekly distraction. "from": the starting ports in order. The lane and depot offensive needs no place
    // (package D picks the lane and the depot as it runs).
    public class EnemyDistractionDefinition
    {
        public const string Landing = "landing", Feint = "feint", Demonstration = "demonstration";
        public static readonly string[] Kinds = { Landing, Feint, Demonstration };

        public string side, kind, name, target, once;
        public EnemyBeachDefinition beach;
        public double[] point;
        public bool homeland, weekly;
        public List<string> from = new List<string>();

        [JsonIgnore] public string Refused;
    }

    // (0.25) An order of a war plan (campaign.json "warPlan"): the side whose staff gives it (to the player of that side only), the base
    // to take, from when (hours from the start, unless the entry before it falls first), the days to do it in once accepted, what it
    // pays (points and renown, the Admiralty's RewardMultiplier on top, as every order's) and the renown a failure costs; "name" for
    // its title ("Taiwan": "War plan, Taiwan: take Tsoying"), none: the base's.
    public class WarPlanEntry
    {
        public string side, target, name;
        public double hours;
        public double days = 10;
        public int points, renown, penalty;

        // (0.25, audit F50: a save kept entries by their index, and campaign.json is read again on loading, so an update inserting an
        // entry shifted them all) What a save knows the entry by: its side, target and name, "red/tsoying/Taiwan" (unique: Validate).
        [JsonIgnore]
        public string Key => $"{side}/{target}/{name?.Trim()}";
    }

    // (Rework B1: named group templates per navy as data in each campaign.json) A kind of task force a navy forms (campaign.json
    // "groupTemplates"; AI/GroupTemplates): its id (kept by a group formed on it, TaskForce.TemplateId), its side and nations (who forms
    // it: a group of another flag's ships may still take it, nations mix freely; a seed ship of one of them prefers it), its coarse
    // kind for the AI's older rules ("capital", "surfaceAction", "asw", "patrol", "submarine": Commander.GroupKind), its names ("name"
    // with "{n}", numbered: "KPUG-{n}", "Missile Boat Division {n}", or "{nth}", an ordinal: "{nth} Frigate Squadron"; "leader" with "{leader}", for a leader with a name of her own: "{leader}
    // Group", "CVBG {leader}"; none, always numbered), its size range (drawn in it, seeded, when a group forms: rework B),
    // its slots (the first its core, the leader's: "core: 1 of [Kiev, Moskva]"), coastal (near its bases: for B3), the missions it suits
    // (B3: the AI prefers a matching group) and how often it is chosen among others that fit ("weight", 1).
    public class GroupTemplateDefinition
    {
        public static readonly string[] Kinds = { "capital", "surfaceAction", "asw", "patrol", "submarine" };
        public static readonly string[] MissionTags = { "strike", "asw", "aaw", "escort", "coastal", "patrol", "raid", "hunt", "blockade", "scout", "landing" };

        public string id;
        public string side;
        public List<string> nations = new List<string>();
        public string kind;
        public string name;
        public string leader;
        public int[] size;
        public bool coastal;
        public List<string> missions = new List<string>();
        public double weight = 1;
        public List<GroupSlotDefinition> slots = new List<GroupSlotDefinition>();

        [JsonIgnore] public int Least => size[0];
        [JsonIgnore] public int Most => size[1];
    }

    // A slot of a group template: its role ("core", "aaw", "asw", "escort", "sub", ...; an "aaw" slot also takes any escort rated AAW 5
    // or more: AI/GroupTemplates.WeightIn), how many ships ([least, most]) and which classes, each with its weight (how
    // often it is picked when several are to hand: "asw: 2-3 of [Udaloy 2, Krivak II 1, Krivak I 1]").
    public class GroupSlotDefinition
    {
        public string role;
        public int[] count;
        public Dictionary<string, double> classes = new Dictionary<string, double>();

        [JsonIgnore] public int Least => count[0];
        [JsonIgnore] public int Most => count[1];
    }

    public class PatrolDefinition
    {
        // Name of a surface force.
        public string force;
        // [lat, lon] points at sea, sailed in order and then again from the first.
        public List<double[]> points = new List<double[]>();
        // The force does nothing else (the enemy AI never sends it on another task): an SSBN bastion.
        public bool hold;
    }

    [JsonConverter(typeof(StringEnumConverter))]
    public enum ForceType
    {
        Surface,
        Air,
        // Landing forces at a base: units are ground unit templates ("ground.units" ids).
        Ground,
    }

    // A group that starts the campaign in port or at an air base (a surface force: or at sea, `at`).
    public class ForceDefinition
    {
        public string name;
        public string side;
        public string @base;
        public ForceType type;
        // An air force of transports (Sim/Airlift).
        public bool airlift;
        // A surface force deployed at the start: at sea there, [lat, lon] (its home port still `base`).
        public double[] at;
        // "unit_ini_name" or "unit_ini_name x12" (unit files under vessels/, submarines/, aircraft/); ships may be named,
        // one name each, after "named" and separated by ";": "usn_ff_knox_84 x2 named Kirk FF-1087; Knox FF-1052" (a
        // named hull of the class if it has one of that name, else the next free hull under that name: StateFactory).
        public List<string> units = new List<string>();
        // (0.22 R4: a few supply ships for the blue side) Its replenishment ships' load at the start: "full" (fuel and a
        // weapon mix for its side's ships, Sim/Replenishment.Full: StateFactory), or none (empty, loading in port as ever).
        public string cargo;
        public const string FullCargo = "full";
        // (0.25, the red campaign's allied air forces) An air force's flag when not its aircraft type's (one of its side's nations: "RoC" for the
        // F-5Es at Ching Chuan Kang, which the catalogue gives the US); none: its type's (Sim/Flags.OfSquadron).
        // (Atlantic 1972: the allies' stand-in hulls) A surface force's too: the flag its ships fly when not their class's (HMS Fife, a
        // Perth-class hull, "UK"; the Egyptian Osas, "Egypt"; Hull.Nation, Sim/Flags.OfShip); none: each ship its class's.
        public string nation;

        public static (string Unit, int Count) ParseUnit(string spec)
        {
            var (unit, count, _) = ParseNamed(spec);
            return (unit, count);
        }

        public static (string Unit, int Count, List<string> Names) ParseNamed(string spec)
        {
            int named = spec.IndexOf(" named ", StringComparison.Ordinal);
            var names = named < 0 ? new List<string>()
                : spec.Substring(named + 7).Split(';').Select(n => n.Trim()).Where(n => n.Length > 0).ToList();
            string[] parts = (named < 0 ? spec : spec.Substring(0, named)).Split(new[] { " x" }, StringSplitOptions.RemoveEmptyEntries);
            int count = parts.Length > 1 && int.TryParse(parts[1].Trim(), out int n) && n > 0 ? n : 1;
            return (parts[0].Trim(), count, names);
        }
    }

    // ((Rework M1c) campaign.json "careerStarts": the list of Career starts and the campaign's one
    // points budget (one points budget for every start of a campaign, whatever its difficulty; Pacific 1985 and Red Tide
    // 450, Hold the Gap 245). A task force start composes ships and submarines of the nation's start catalogue (Sim/CareerStarts.Catalogue), as
    // many as the budget buys (no count cap); a submarine start 1 to "subsMost" boats (1 on the blue side, 1-3 on the red),
    // with no budget (the player chooses without points, Sim/CareerStarts.Free);
    // an air start squadrons of the nation's aircraft types at half price, as many as the budget buys, which its field then holds.)
    public class CareerStartsDefinition
    {
        public int budget;
        public int subsMost = 1;
        public List<CareerStartDefinition> starts = new List<CareerStartDefinition>();
        // (Never more boats in one submarine start than this, whatever campaign.json says.)
        public const int SubsCap = 3;

        public CareerStartDefinition Start(string id) => id == null ? null : starts?.FirstOrDefault(s => s.id == id);
    }

    // ((Rework M1c) One Career start: a named sea area (lat, lon: the task force or submarine already there at the start) or a
    // smaller airfield (base), offered to the nations listed (Tsuiki to the US and Japan), of a kind and a difficulty
    // (easy / medium / hard, only the situation: the budget is the campaign's). No home port.)
    public class CareerStartDefinition
    {
        public string id, name;
        public List<string> nations = new List<string>();
        public CareerStartKind? kind;
        public CareerDifficulty? difficulty;
        public double? lat, lon;
        public string @base;
        // ((Rework G4b: a custom order based on the current start and context) The start's first order, written for its place and
        // situation; its details filled from the live situation as the game starts (Sim/Admiralty.FirstOrder). Null: none.
        public FirstOrderDefinition firstOrder;

        [JsonIgnore] public bool AtSea => kind != CareerStartKind.Air;
    }

    // ((Rework G4b) A Career start's first order (CareerStartDefinition.firstOrder): its kind ("hold" a sea area, "intercept" the nearest enemy
    // surface group, "hunt" the nearest enemy submarine, "coverLane" the nearest lane of ours, "defend" a base of ours, "raid" the lanes into an
    // enemy port), its title and briefing as written, where (a point, by default the start's own; a base for "defend" and "raid"), the radius
    // round it, the hours on station a hold, defence or lane cover needs, the days allowed. Intercept, hunt, cover and raid find their object
    // at the start within the radius; none there, the order is a hold of the area instead.
    public class FirstOrderDefinition
    {
        public string kind, title, briefing, @base;
        public double? lat, lon;
        public double radiusNm = 60, hours = 12, days = 2;

        public static readonly string[] Kinds = { "hold", "intercept", "hunt", "coverLane", "defend", "raid" };
    }

    // ("TF", "sub only", an air base.)
    [JsonConverter(typeof(StringEnumConverter))]
    public enum CareerStartKind
    {
        Tf,
        Sub,
        Air,
    }

    [JsonConverter(typeof(StringEnumConverter))]
    public enum CareerDifficulty
    {
        Easy,
        Medium,
        Hard,
    }
}
