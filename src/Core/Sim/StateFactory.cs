using System.Collections.Generic;
using System.IO;
using System.Linq;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.State;

namespace DynamicCampaignMod.Core.Sim
{
    // The state at the start of a campaign: bases owned as defined, surface forces in port or deployed at sea (`at`:
    // sailed two days before) (each ship a named hull of its class, the one campaign.json names if any, fully loaded; 0.25: a carrier
    // its "startingWingStrength" names with that share of her air wing aboard), air forces as squadrons with every airframe ready, landing forces ashore at
    // their base, the bases' stocks (Logistics) and garrisons (Invasions).
    internal static class StateFactory
    {
        // A force deployed at the start sailed this long before.
        public const double DeployedDays = 2;
        // Their bunkers (conventional ships) after those days out.
        public const double DeployedFuel = 0.85;

        // The landings already under way (campaign.json "invasions", 0.19): each landing force's troops aboard (as many as
        // its ships lift), its escort's ships joined to it (as the AI's escorts do), and, for the AI's side, the landing to
        // carry out, sailing for its target once "sailHours" have passed (InvasionTask.NotBefore; Opening: the Admiralty
        // learns of it at once). The player's own (0.25) have their troops aboard and no task: they wait for the player's order.
        // (Rework B2) An AI landing's escort holding a capital ship isn't joined to it: it covers it as its own group (AI.CoverLandingTask).
        public const double EscortRingNm = 3;

        private static void OpeningInvasions(CampaignState state, IUnitCatalog catalog)
        {
            Dictionary<string, int> lift = state.Definition.ground.lift;
            int LiftOf(Hull s) => lift.TryGetValue(s.UnitIni, out int n) ? n : 0;
            foreach (InvasionDefinition invasion in state.Definition.invasions)
            {
                TaskForce landing = state.TaskForces.FirstOrDefault(t => t.Name == invasion.landing);
                if (landing == null)
                    continue;
                foreach (GroundUnit unit in state.GroundUnits.Where(g => g.SideId == landing.SideId && invasion.troops.Any(t => g.Name == t || g.Name.StartsWith(t + " "))).ToList())
                {
                    Hull ship = landing.Ships.FirstOrDefault(s => LiftOf(s) > state.GroundUnits.Count(g => g.ShipId == s.Id));
                    if (ship == null)
                        break;
                    unit.ShipId = ship.Id;
                    unit.BaseId = null;
                }
                TaskForce escort = invasion.escort == null ? null : state.TaskForces.FirstOrDefault(t => t.Name == invasion.escort && t != landing);
                // ((Rework B2, package B: a capital group is never broken up for a landing; it covers the landing as a whole group)
                // An AI side's escort holding a capital ship (Hold the Gap's Moskva Group, East Asia's Minsk Group) isn't joined to it: it
                // keeps its ships and name and covers the landing (AI.CoverLandingTask, given below, after the landing's task), sailing with
                // it, tracked at the start as the landing is (Deployed). The other escorts join it as authored (the Kresta I Group, the East
                // Sea Fleet Destroyer Flotilla), and the player's own landings keep theirs as authored (Red Tide's: his to split).)
                bool covers = escort != null && !state.IsPlayerSide(landing.SideId)
                              && escort.Ships.Any(s => AI.Commander.RoleOf(state, catalog, s) == AI.Commander.ShipRole.Capital);
                if (escort != null && !covers)
                {
                    // Round the landing ships, in a ring EscortRingNm out.
                    for (int i = 0; i < escort.Ships.Count; i++)
                    {
                        Hull ship = escort.Ships[i];
                        double bearing = 2 * System.Math.PI * (i + 0.5) / escort.Ships.Count;
                        landing.Ships.Add(ship);
                        landing.Stations[ship.Id] = new Station { Right = EscortRingNm * System.Math.Sin(bearing), Ahead = EscortRingNm * System.Math.Cos(bearing) };
                    }
                    state.TaskForces.Remove(escort);
                    // (0.25: the group sails at the pace of its slowest ship, the escort's now among them; it was the landing ships' alone.)
                    landing.SpeedKnots = Logistics.SpeedOf(landing, catalog);
                }
                if (!state.IsPlayerSide(landing.SideId))
                {
                    if (!state.AiSides.TryGetValue(landing.SideId, out AI.SideAiState ai))
                        state.AiSides[landing.SideId] = ai = new AI.SideAiState { SideId = landing.SideId };
                    ai.Tasks.Add(new AI.InvasionTask
                    {
                        Id = state.NextId(), MoverId = landing.Id, BaseId = invasion.target, Since = state.Now,
                        NotBefore = state.Now.AddHours(invasion.sailHours), Opening = true,
                    });
                    if (covers)
                        ai.Tasks.Add(new AI.CoverLandingTask { Id = state.NextId(), MoverId = escort.Id, LandingId = landing.Id, Since = state.Now });
                    ai.LastInvasion = state.Now;
                }
            }
        }

        // Forces deployed at the start: their conventional ships' bunkers part used (DeployedFuel); the player's
        // intelligence holds the enemy's landing forces at sea for the opening invasions (campaign.json "invasions"), identified,
        // where they are (peacetime tracking), told in a message; the rest of the enemy at sea has to be found (0.21: too many
        // enemy contacts were seen at the start; only the invasion groups now). Then the opening SITREP (0.19.1: more story
        // telling; Story.Opening): the story of the war's first weeks and where everyone stands, kept in the Messages panel
        // (Admiralty), the notice pointing to it.
        private static void Deployed(CampaignState state, IUnitCatalog catalog)
        {
            foreach (Hull ship in state.TaskForces.Where(t => t.AtSea).SelectMany(t => t.Ships).Where(s => !catalog.Ship(s.UnitIni).Nuclear))
                ship.Fuel = DeployedFuel;
            // ((Rework B2) And a capital group covering one, its campaign.json escort kept apart: OpeningInvasions.)
            List<TaskForce> tracked = state.TaskForces.Where(t => t.SideId != state.PlayerSideId && t.AtSea && t.Ships.Any(s => !catalog.IsSubmarine(s.UnitIni))
                                                                  && state.Definition.invasions.Any(i => i.landing == t.Name || i.escort == t.Name)).ToList();
            if (state.Definition.fogOfWar)
                foreach (TaskForce group in tracked)
                {
                    var contact = new Contact
                    {
                        MoverId = group.Id, Kind = ContactKind.Surface, Position = group.Position, LastSeen = state.Now,
                        Count = group.Ships.Count(s => !catalog.IsSubmarine(s.UnitIni)),
                        Identified = true, Source = "peacetime tracking", FixPosition = group.Position, FixTime = state.Now,
                    };
                    // (0.25, audit F59: what it is, as a sighting's.)
                    contact.Remember(group);
                    state.IntelOf(state.PlayerSideId).Contacts[group.Id] = contact;
                }
            Story.TellOpening(state, catalog);
            SideDefinition side = state.Definition.Side(state.PlayerSideId);
            string sitrep = $"SITREP 001 from {(!string.IsNullOrWhiteSpace(side?.hq) ? side.hq.ToUpperInvariant() : "fleet headquarters")}, the situation at the outbreak, "
                            + "is in the Messages panel (Admiralty).";
            // (0.25) And our own landings at sea, the red campaign's (their troops are aboard; the order to go in is the player's).
            List<(TaskForce Force, BaseDefinition Target)> own = Story.OwnLandings(state);
            string landings = own.Count > 0 ? $"Our landing groups at sea: {string.Join("; ", own.Select(l => $"{l.Force.Name} for {l.Target.name}"))}. " : "";
            state.Tell(state.PlayerSideId, tracked.Count > 0 ? $"Intelligence at the outbreak: at sea, {string.Join("; ", tracked.Select(t => t.Name))}. {landings}{sitrep}" : landings + sitrep,
                       MessageKind.Other, MessageLevel.Notice);
        }

        // `options`: the start screen's choices (none: the first side, Normal).
        public static CampaignState Create(CampaignDefinition definition, IUnitCatalog catalog, StartOptions options = null)
        {
            options ??= new StartOptions();
            // (0.25) A campaign not playable yet ("comingSoon", the Atlantic 1970 placeholders: a header and nothing to play) never starts;
            // the start screen doesn't offer it, this is the last word.
            if (definition.comingSoon)
                throw new InvalidDataException($"'{definition.name}' is coming soon: it can't be played yet.");
            // (Not a side that isn't playable: "comingSoon" for now, "aiOnly" for good, 0.25; or none such: the first one playable.)
            string player = definition.PlayerSide(options.PlayerSideId).id;
            var state = new CampaignState
            {
                Definition = definition,
                Now = definition.start,
                IncomePaidThrough = definition.start.Date,
                // The Admiralty: its first intelligence a few hours in, its first operation a day in.
                NextAdmiraltyOrder = definition.start.AddHours(Admiralty.FirstIntelHours),
                NextOperation = definition.start.AddHours(Admiralty.FirstOperationHours),
                PlayerSideId = player,
                Difficulty = options.Difficulty,
                // ((Rework P8, package H) The enemy held from the start where campaign.json's "ai" says "hold" (the tutorial): AI/Hold.)
                Hold = AI.Hold.AtStart(definition),
                // (Rework B1: a new draw each game) This game's group-template draws (0: the campaign seed's).
                GroupSeed = options.GroupSeed,
                // (Rework D1) The rules chosen on the start screen, fixed for the campaign.
                NewRules = options.NewRules || options.Mode == CampaignMode.Career,
                // ((Rework M1a) The mode, fixed for the campaign; Career always plays the war-will rules (above).)
                Mode = options.Mode,
                // ((Rework M1d) A Career start chosen on the setup screen, taken right after (Sim/GameStart.Apply): no default post meanwhile.)
                CareerStartPending = options.Mode == CampaignMode.Career && options.CareerStartId != null,
            };
            // ((Rework M1d) The player's commander from the setup screen (a copy: the screen keeps its choices for another
            // start), his title's floor by the mode (Theatre Commander's Admiral); none chosen (a test, a tool): the default.)
            if (options.Commander is PlayerCharacter chosen)
                state.Player = new PlayerCharacter
                {
                    Name = PlayerCommander.CleanName(chosen.Name), Nation = chosen.Nation, Navy = chosen.Navy ?? PlayerCommander.NavyOf(definition, chosen.Nation).id,
                    Background = chosen.Background, Trait = chosen.Trait, Flaw = chosen.Flaw, Portrait = chosen.Portrait,
                    RankFloor = options.Mode == CampaignMode.Career ? 0 : PlayerCommander.AdmiralRank,
                    // ((1.0.1 package 7, item 6) The setup's "Use my pictures for the other commanders".)
                    PicturesForCommanders = chosen.PicturesForCommanders,
                };
            foreach (BaseDefinition b in definition.bases)
                state.BaseOwner[b.id] = b.side;
            // (Rework H1) The land fronts and their order of battle, new rules (a new campaign's only: an older save has none).
            LandFronts.Start(state);
            // (Rework D1) Each side's war will at the start, new rules.
            WarWill.Start(state);
            foreach (SideDefinition side in definition.sides)
                state.Points[side.id] = side.id == player ? options.StartingPoints(side) : side.startingPoints;

            var names = new ShipNames(catalog, state);
            names.Reserve(definition);
            // (0.22 R4) The groups whose replenishment ships start loaded (campaign.json "cargo": "full").
            var loaded = new List<TaskForce>();
            foreach (ForceDefinition force in definition.forces)
            {
                BaseDefinition home = definition.Base(force.@base);
                if (force.type == ForceType.Surface)
                {
                    var taskForce = new TaskForce
                    {
                        Id = state.NextId(),
                        Name = force.name,
                        SideId = force.side,
                        Nation = home.nation,
                        PortId = force.at == null ? home.id : null,
                        Position = force.at == null ? state.Position(home) : new Geo.GeoPoint(force.at[0], force.at[1]),
                        SailedAt = force.at == null ? default : definition.start.AddDays(-DeployedDays),
                        SailedFrom = force.at == null ? null : home.id,
                    };
                    foreach (string spec in force.units)
                    {
                        var (unit, count, named) = ForceDefinition.ParseNamed(spec);
                        for (int i = 0; i < count; i++)
                        {
                            var ship = new Hull { Id = state.NextShipId(), UnitIni = unit, HomeId = home.id, Nation = force.nation };
                            names.Name(ship, force.side, taskForce.Ships.Count == 0 ? force.name : null, i < named.Count ? named[i] : null);
                            Shipyards.HullLoadout(catalog, ship, definition.start.Year);
                            // (0.25: Midway at about 50 % strength, Constellation at about 40 %) A carrier campaign.json starts
                            // understrength (CarrierWings.StartShort): only here, at a new campaign's start; never a ship bought later.
                            if (definition.StartingWingStrength(unit, i < named.Count ? named[i] : null) is double share)
                            {
                                ShipSpec shipSpec = catalog.Ship(unit);
                                if (!shipSpec.HasRole("Carrier") && !shipSpec.HasRole("CVS"))
                                    throw new InvalidDataException($"{definition.FilePath}: \"startingWingStrength\" names {ship.Name} ({unit}), which is no carrier.");
                                CarrierWings.StartShort(shipSpec, ship, share);
                                // ((1.0.1) Her helicopters whole: helicopters are always back aboard.)
                                CarrierWings.HelicoptersBack(state, catalog, shipSpec, ship);
                            }
                            taskForce.Ships.Add(ship);
                        }
                    }
                    // A task force sails at the pace of its slowest ship.
                    taskForce.SpeedKnots = Logistics.SpeedOf(taskForce, catalog);
                    taskForce.Nation = Flags.OfTaskForce(state, catalog, taskForce, home.nation);
                    state.TaskForces.Add(taskForce);
                    if (force.cargo == ForceDefinition.FullCargo)
                        loaded.Add(taskForce);
                }
                else if (force.type == ForceType.Ground)
                {
                    foreach (string spec in force.units)
                    {
                        var (templateId, count) = ForceDefinition.ParseUnit(spec);
                        GroundUnitTemplate template = definition.GroundTemplate(templateId);
                        for (int i = 0; i < count; i++)
                            state.GroundUnits.Add(Invasions.Raise(state, template, force.side, home.id, count == 1 ? force.name : $"{force.name} {i + 1}"));
                    }
                }
                else
                {
                    var squadron = new Squadron { Id = state.NextId(), Name = force.name, SideId = force.side, BaseId = home.id, Nation = force.nation };
                    foreach (string spec in force.units)
                    {
                        var (unit, count) = ForceDefinition.ParseUnit(spec);
                        // (0.22 R5) A tanker starts loaded (Sim/Tankers), as the Allies' replenishment ships do: its field keeps half its
                        // stock, and may open below it.
                        for (int i = 0; i < count; i++)
                            squadron.Airframes.Add(new Airframe { Id = state.NextId(), UnitIni = unit, Status = AirframeStatus.Ready,
                                TankerFuelT = Tankers.Capacity(definition, unit)?.fuelT ?? 0 });
                    }
                    state.Squadrons.Add(squadron);
                }
            }
            Logistics.SetUp(state, catalog);
            // (0.22 R4: a few supply ships for the blue side, 2 in Darwin and one in Pearl) Loaded at the start: a port
            // keeps half its stock (Replenishment.ReserveShare), and Darwin's opens near it, so they couldn't load there at first.
            foreach (Hull ship in loaded.SelectMany(t => Replenishment.ShipsOf(definition, t)))
                ship.Cargo = Replenishment.Full(state, catalog, ship);
            Supply.SetUp(state);
            Invasions.SetUp(state);
            // (Each place's automatic set stored, by the stock level of the war's first day (Logistics.SetUp above).)
            Invasions.SeedDefenders(state);
            state.DefendersSeeded = true;
            OpeningInvasions(state, catalog);
            // (Rework B1) The AI's starting groups re-formed by its group templates (the scripted ones kept: its standing
            // patrols, the opening landings just made up, landing and ballistic groups), before the opening intelligence and story see them.
            AI.GroupTemplates.FormAtStart(state, catalog);
            Deployed(state, catalog);
            // ((Tutorial lessons) The lessons from lesson 1 where campaign.json has them, the units they name found now: Sim/Lessons.)
            Lessons.Begin(state);
            return state;
        }

        // A save written before campaign.json gained a base (a Workshop update): the base held by its side, with the garrison,
        // stocks and stock target a new campaign gives it (0.22: it was nobody's, with nothing, and Sim/Victory counted it, so
        // neither side could ever win). Its forces aren't added. The player is told. Returns the bases added.
        public static List<BaseDefinition> AddMissingBases(CampaignState state, IUnitCatalog catalog)
        {
            List<BaseDefinition> missing = state.Definition.bases.Where(b => !state.BaseOwner.ContainsKey(b.id)).ToList();
            if (missing.Count == 0)
                return missing;
            CampaignState fresh = Create(state.Definition, catalog, new StartOptions { PlayerSideId = state.PlayerSideId, Difficulty = state.Difficulty });
            foreach (BaseDefinition b in missing)
            {
                // (An airfield supplied by a port, or next to one, has its port's holder now: before, it went to
                // its campaign.json side though the enemy held the port.)
                BaseDefinition port = b.kind == BaseKind.AirBase ? (b.port != null ? state.Definition.Base(b.port) : null) ?? state.Definition.ColocatedPort(b) : null;
                state.BaseOwner[b.id] = port != null && state.OwnerOf(port.id) != null ? state.OwnerOf(port.id) : b.side;
                state.Stocks[b.id] = fresh.StockOf(b.id).Copy();
                state.Targets[b.id] = fresh.TargetOf(b.id).Copy();
                state.Garrisons[b.id] = fresh.GarrisonOf(b.id);
            }
            // (Its automatic set stored, by the stocks just given it; a place that has its store already keeps it.)
            foreach (BaseDefinition b in missing)
                Invasions.SeedPlace(state, b);
            state.Tell(state.PlayerSideId, $"New on the campaign's map since this save: {string.Join(", ", missing.Select(b => b.name))}.", MessageKind.Other, MessageLevel.Notice);
            return missing;
        }

        // Each ship a different hull of its class (per side): the one campaign.json names for it (reserved before
        // any other is given out), else a task force's first ship the one it is named after if there is one (CVBG
        // Kitty Hawk sails Kitty Hawk), else the next free one. Without named hulls (or when they run out), the class
        // name with a number. A name its class has no hull of: the class's default hull under that name (Hull.Renamed).
        private sealed class ShipNames
        {
            private readonly IUnitCatalog _catalog;
            private readonly HashSet<(string Side, string Unit, string Variant)> _used = new HashSet<(string, string, string)>();
            private readonly Dictionary<(string Side, string Unit), int> _unnamed = new Dictionary<(string, string), int>();
            // The hulls campaign.json names, by side, class and name.
            private readonly Dictionary<(string Side, string Unit, string Name), (string Variant, string Name, string Short)> _named =
                new Dictionary<(string, string, string), (string, string, string)>();

            private readonly CampaignState _state;
            // (Rework A4) The names given or set aside, by side, class and name without its hull number (Hull.ShortName, lower case):
            // our lists' names (HullNames) are given once each.
            private readonly HashSet<(string Side, string Unit, string Name)> _usedNames = new HashSet<(string, string, string)>();

            public ShipNames(IUnitCatalog catalog, CampaignState state)
            {
                _catalog = catalog;
                _state = state;
            }

            private static string NameKey(string name) => Hull.ShortName((name ?? "").Trim()).ToLowerInvariant();

            // A named hull of its class for each name campaign.json gives ("Kirk" or "Kirk FF-1087"), set aside.
            public void Reserve(CampaignDefinition definition)
            {
                foreach (ForceDefinition force in definition.forces.Where(f => f.type == ForceType.Surface))
                    foreach (string spec in force.units)
                    {
                        var (unit, _, names) = ForceDefinition.ParseNamed(spec);
                        // ((Rework A4) Every name campaign.json gives is set aside from our lists too, the renamed ones as well.)
                        foreach (string name in names)
                            _usedNames.Add((force.side, unit, NameKey(name)));
                        // (A force of another flag than the class's Default: none of that navy's named hulls, Name.)
                        if (force.nation != null && _catalog.Ship(unit).Flags.Where(f => f.Variant == "Default").Select(f => f.Nation).FirstOrDefault() is string home
                            && home != force.nation)
                            continue;
                        foreach (string name in names)
                        {
                            var hull = _catalog.Ship(unit).Hulls.FirstOrDefault(h => !_used.Contains((force.side, unit, h.Variant)) && Matches(h, name));
                            if (hull.Variant == null)
                                continue;
                            _used.Add((force.side, unit, hull.Variant));
                            _usedNames.Add((force.side, unit, NameKey(hull.Name)));
                            _named[(force.side, unit, name)] = hull;
                        }
                    }
            }

            // The game's name ("Admiral Fokin RKR-118") or short name ("Fokin"), or the name without its hull number ("Admiral
            // Fokin") or its type ("Minsk" for "TAVKR Minsk"). ((1.0.1) The rule shared: CampaignDefinition.ShipNamed.)
            public static bool Matches((string Variant, string Name, string Short) hull, string name) => CampaignDefinition.ShipNamed(hull.Name, hull.Short, name);

            // (Rework A4) Each start ship's name remembered as given on its side (HullNames.Given: the yards give none of them again).
            public void Name(Hull ship, string side, string groupName, string wanted = null)
            {
                NameOnly(ship, side, groupName, wanted);
                _usedNames.Add((side, ship.UnitIni, NameKey(ship.Name)));
                HullNames.Given(_state, side, ship);
            }

            private void NameOnly(Hull ship, string side, string groupName, string wanted)
            {
                if (wanted != null && _named.TryGetValue((side, ship.UnitIni, wanted), out var reserved))
                {
                    ship.Variant = reserved.Variant;
                    ship.Name = reserved.Name;
                    return;
                }
                // (Atlantic 1972: the Egyptian Osas sailed as Soviet hulls, the German S-boats as Israeli) A ship flying a
                // flag other than its class Default's (Hull.Nation) takes none of the class's named hulls, which are the Default navy's
                // (UnitCatalog.Hulls): numbered, it sails one of its own flag's in battle (Battles.FlagVariant), under that hull's name.
                ShipSpec spec = _catalog.Ship(ship.UnitIni);
                bool foreign = ship.Nation != null && spec.Flags.Where(f => f.Variant == "Default").Select(f => f.Nation).FirstOrDefault() is string home && home != ship.Nation;
                List<(string Variant, string Name, string Short)> hulls = foreign ? new List<(string, string, string)>()
                    : spec.Hulls.Where(h => !_used.Contains((side, ship.UnitIni, h.Variant))).ToList();
                if (wanted != null)
                {
                    // (A name the class has no hull of: the class's default hull, under that name; no named hull taken.)
                    ship.Variant = null;
                    ship.Name = wanted;
                    ship.Renamed = true;
                    return;
                }
                // (Rework A4, the mod's own name lists; Sim/HullNames) A class with a list for the ship's flag (hull_names.json): its
                // names in order (the game's Prj 1124M boats no longer Grisha IIIs in 1985), a group's first ship the one it is named
                // after if listed; a name the game has sails its variant (any year's), one it lacks the Default under that name (Renamed).
                if (HullNames.ListFor(_state, _catalog, side, ship) is List<string> ours)
                {
                    var listed = ours.Select(n => (Variant: HullNames.VariantOf(spec, n), Name: n.Trim()))
                        .Where(h => !_usedNames.Contains((side, ship.UnitIni, NameKey(h.Name))) && (h.Variant == null || !_used.Contains((side, ship.UnitIni, h.Variant))))
                        .ToList();
                    var mine = groupName == null ? default : listed.FirstOrDefault(h => groupName.Contains(Hull.ShortName(h.Name)));
                    if (mine.Name == null)
                        mine = listed.FirstOrDefault();
                    if (mine.Name != null)
                    {
                        if (mine.Variant != null)
                            _used.Add((side, ship.UnitIni, mine.Variant));
                        ship.Variant = mine.Variant;
                        ship.Name = mine.Name;
                        ship.Renamed = mine.Variant == null;
                        return;
                    }
                    hulls.Clear();
                }
                (string Variant, string Name, string Short) hull = default;
                if (groupName != null)
                    hull = hulls.FirstOrDefault(h => !string.IsNullOrEmpty(h.Short) && groupName.Contains(h.Short));
                if (hull.Variant == null)
                    hull = hulls.FirstOrDefault();
                if (hull.Variant != null)
                {
                    _used.Add((side, ship.UnitIni, hull.Variant));
                    ship.Variant = hull.Variant;
                    ship.Name = hull.Name;
                    return;
                }
                _unnamed.TryGetValue((side, ship.UnitIni), out int n);
                _unnamed[(side, ship.UnitIni)] = ++n;
                ship.Name = n == 1 ? _catalog.DisplayName(ship.UnitIni) : $"{_catalog.DisplayName(ship.UnitIni)} {n}";
            }
        }
    }
}
