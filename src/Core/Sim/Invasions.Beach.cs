using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Intel;
using DynamicCampaignMod.Core.State;

namespace DynamicCampaignMod.Core.Sim
{
    // (Rework I5) Beach landings, the player's (AI beach landings wait for
    // P; the AI's and an older save's coast landings keep H's rule, FrontOutcomes.UpdateLandings):
    // - THE ORDER (the player picks a beach by right-clicking an enemy coastal cell with a landing group selected ('Land on
    //   this beach': terrain, defenders as the fog allows, unloading 8 h)): UI/Map/OrdersMenu, Missions.LandBeach. A beach is any enemy coastal
    //   cell of the land war (terrain counts), its beach the land of it next to navigable water nearest the click (BeachOf); only
    //   landing ships unload over a beach, so only a group with some (Invasions.LiftOf) and battalions aboard (BeachRefused, the
    //   reasons said). One of our own beachheads takes a landing too: a reinforcement (FrontOutcomes.Beachheads).
    // - THE DEFENCE (a small coastal garrison by terrain (1-3 battalions, more on a front line or near a city) plus the land war's
    //   division in that cell if one is there, capped for playability): CoastalGarrison, plains 1, hills 2, mountains 3, one more on a front
    //   line (the cell next to its enemy's ground: LandFronts.Contact) and one more near a city (a key city in it or next to it, or an urban
    //   cell), of its holder's battalion mix (Data/PortAssaultTables, its country's nation where it is its own); then each division of its holder
    //   in the cell as DivisionBattalions of its nation's mix (a division PortBattalions at full, a brigade BrigadeBattalions, by strength), the
    //   whole BeachMostBattalions at most (the garrison first). The garrison's vehicles destroyed stay down LandLossHours (as a base's: the
    //   loss kept under BeachLossKey); a division's battalions lost cost it their share of its strength (LandFronts.Beaten).
    // - THE BATTLE (the beach landing is a battle, as at ports: the contact on closing (batteries, SAMs, ships, aircraft), then the
    //   fight ashore; the battle starts within the landing distance): a landing group on its LandBeach mission within BeachNm (H's
    //   landing distance, FrontOutcomes.LandingNm) of its beach makes one contact (BeachApproaches, BeachAssault: Landing.Ashore and Beach, its
    //   BeachCellId and BeachPoint), at most every BeachContactHours: the bases' batteries and SAM sites within BattleDefencesNm of it, the
    //   enemy's ships in reach and his fields' aircraft come as to any contact (Battles), and the battle ashore as at a port (Battles.AddBeach:
    //   the troops ashore from the start, on the game's DEM, PortAssault.Place round the beach's defence point, BeachPoint, a little
    //   inland of the beach, BeachInlandNm). Fought or auto-resolved with the same rules (FightAshore: the naval exchange, then the ground
    //   exchange with the gunfire support of the landing group and its escorts); the beach is won once every one of its defenders is
    //   destroyed (the TakeBeach objective and its trigger in the game on the same units as the campaign's rule, BeachAshoreFought).
    // - THE 8 H (only landing ships unload over a beach, in 8 h; ports 4 h): the troops being ashore from the start, the battle
    //   comes on arrival and the 8 h follow it: the landing group unloads the beachhead's stores over the beach for BeachUnloadHours (its
    //   mission holds it off the beach, Missions; FrontOutcomes.Beachheads), only then is the beachhead established (its line over the beach
    //   running, no starting stock) and its landing ships free. Ordered away first, it leaves the beachhead unestablished until
    //   another landing unloads there. A reinforcement unloads its 8 h first, its battalions ashore after them.
    // - WON (a beachhead joins the land war; 5 surviving battalions make one division): the survivors ashore in the
    //   cell as so many divisions or a brigade (FrontOutcomes.LandAshore, as a port's), attached to a corps, the cell handed over,
    //   the front opened, the beachhead its side's entry there (BeachTaken). Not won: the battalions left keep their strength aboard (WornLift),
    //   and go in again after BeachContactHours while any are left.
    internal sealed partial class Invasions
    {
        // Hours a landing unloads over a beach; the landing distance (H's, FrontOutcomes.LandingNm); the defence's
        // battalions at most (capped for playability: a full division and a garrison of one, about 30 vehicles against a landing's
        // 22); a division's and a brigade's battalions at full strength; a beach's defence point inland of its beach; the beach's search round
        // the point clicked.
        public const double BeachUnloadHours = 8, BeachNm = 12, BeachInlandNm = 1.5, BeachSearchNm = 30;
        public const int BeachMostBattalions = 6, BrigadeBattalions = 2;

        // (Rework I5) The land war (CampaignSim; null: none, nothing of this runs).
        public LandFronts Fronts;

        // (Rework I5) The battle for a beach won (FrontOutcomes lands the survivors as divisions and makes the beachhead): its cell, the side,
        // the landing (CellId set, BaseId null).
        public event Action<LandCell, string, AshoreLanding> BeachTaken;

        // --- The beach -------------------------------------------------------------------------------------------------------------

        // A land cell's beach nearest `near`: a land point of the cell (the heightmap's land, the cell's own raster) with navigable water next
        // to it (NavGrid.IsNavigable one pixel off), within BeachSearchNm of `near`; and that water. Null with none (inland, or only a lake).
        public (GeoPoint Beach, GeoPoint Sea)? BeachOf(LandCell cell, GeoPoint near)
        {
            if (Fronts?.Map == null || cell == null || !cell.Coast)
                return null;
            NavGrid nav = _orders.Nav;
            double step = LandMap.PixelDeg, lon = _state.Definition.bounds.Continuous(near.Lon);
            var at = new GeoPoint(near.Lat, lon);
            int rows = (int)Math.Ceiling(BeachSearchNm / 60 / step), cols = (int)Math.Ceiling(rows / Math.Max(0.1, Math.Cos(near.Lat * Math.PI / 180)));
            (GeoPoint, GeoPoint)? best = null;
            double bestNm = double.MaxValue;
            for (int dr = -rows; dr <= rows; dr++)
                for (int dc = -cols; dc <= cols; dc++)
                {
                    var p = new GeoPoint(near.Lat + dr * step, lon + dc * step);
                    double nm = GeoPoint.DistanceNm(at, p);
                    if (nm > BeachSearchNm || nm >= bestNm || Fronts.Map.CellAt(p.Lat, p.Lon) != cell || nav.IsWater(p))
                        continue;
                    for (int k = 0; k < 8; k++)
                    {
                        int dy = k < 3 ? -1 : k < 5 ? 0 : 1, dx = k == 0 || k == 5 ? -1 : k == 2 || k == 7 ? 1 : k == 3 ? -1 : k == 4 ? 1 : 0;
                        var q = new GeoPoint(p.Lat + dy * step, p.Lon + dx * step);
                        if (!nav.IsNavigable(q))
                            continue;
                        best = (p, q);
                        bestNm = nm;
                        break;
                    }
                }
            return best;
        }

        // Where a beach's defenders stand (Landing.BeachPoint): BeachInlandNm inland of the beach, away from its water, as far as the land goes
        // that way (the beach itself with none).
        public GeoPoint DefencePoint(GeoPoint beach, GeoPoint sea)
        {
            NavGrid nav = _orders.Nav;
            double inland = GeoPoint.DistanceNm(sea, beach) < 1e-6 ? 0 : GeoPoint.BearingDeg(sea, beach);
            GeoPoint last = beach;
            for (double nm = 0.25; nm <= BeachInlandNm + 1e-9; nm += 0.25)
            {
                GeoPoint p = GeoPoint.Offset(beach, inland, nm);
                if (nav.IsWater(p))
                    break;
                last = p;
            }
            return last;
        }

        // A beachhead of `side`'s on `cell` (FrontState.Beachheads); null if none.
        public Beachhead BeachheadAt(LandCell cell, string side) =>
            cell == null || _state.Fronts.Beachheads.Count == 0 ? null : _state.Fronts.Beachheads.FirstOrDefault(h => h.CellId == cell.Id && h.SideId == side);

        // A beach's name for the texts: its cell's (FrontOutcomes.PlaceName: its key city, its base, "near" the nearest key city).
        public Func<LandCell, string> BeachName = cell => cell?.Id;

        // A place in a text after a noun: "at Hamhung", "near Hamhung" (FrontOutcomes.PlaceName's "near" kept, never "at near").
        public static string At(string place) => place != null && place.StartsWith("near ", StringComparison.Ordinal) ? place : $"at {place}";

        // (Rework I5; moved here from Missions for audit M15: a retreat after a battle cuts it too, Battles.CallOffBeaten)
        // A landing group's unloading over a beach (`before`, its LandBeach mission with HoldSince set) cut short: its player warned, an alert (the
        // game's toast), what it costs: the hours done lost, the beachhead not established (or not reinforced) until a landing unloads there in full.
        public void TellUnloadingCut(Mover mover, GroupMission before)
        {
            if (before?.Kind != MissionKind.LandBeach || before.HoldSince is not DateTime since)
                return;
            LandCell cell = Fronts?.Map?.Cell(before.CellId);
            Beachhead head = cell != null ? BeachheadAt(cell, mover.SideId) : null;
            string costs = head != null && !head.Established ? "the beachhead stays unestablished, with no supply, until landing ships unload there in full"
                : "its battalions stay aboard";
            // ((1.0.3, C4) At a supply harbour, said so.)
            string where = head != null && head.Harbour ? "at the supply harbour" : "over the beach";
            _state.Tell(mover.SideId, $"{mover.Name} stops unloading {where} {At(BeachName(cell))} ({(_state.Now - since).TotalHours:0} of "
                                      + $"{BeachUnloadHours:0} h done, lost): {costs}.", MessageKind.Landing, MessageLevel.Alert, mover.Position, mover.Id);
        }

        // Why a group can't land on `cell`'s beach (null: it can): no land war or no cell there; a convoy; no landing ships (only
        // landing ships unload over a beach); no battalions aboard (landed, consolidating); a cell with no coast, or no navigable
        // water by its land near `near`; a cell of its own side that is no beachhead of its (a beachhead takes reinforcements).
        // ((Performance first) `findBeach` false: the beach already found (a mission's, each step), not looked for again.)
        public string BeachRefused(TaskForce group, LandCell cell, GeoPoint near, bool findBeach = true)
        {
            if (Fronts?.On != true || cell == null)
                return "No land of the land war there.";
            string place = BeachName(cell);
            if (group.Convoy != null)
                return $"{group.Name} is a convoy.";
            if (LiftOf(group) <= 0)
                return $"{group.Name} has no landing ships: only landing ships unload over a beach.";
            if (!cell.Coast)
                return $"The land {At(place)} has no coast: a landing needs a coastal cell.";
            string owner = Fronts.OwnerOf(cell);
            if (owner == group.SideId && BeachheadAt(cell, group.SideId) == null)
                return $"The land {At(place)} is ours: a landing goes on an enemy coast, or to one of our beachheads or supply harbours.";
            // ((1.0.3, C4: troops too) A supply harbour of ours takes troops only once it is set up (then as a beachhead's
            // reinforcement, battalions aboard); before, only its own group unloads there, under its order.)
            if (owner == group.SideId && BeachheadAt(cell, group.SideId) is Beachhead harbour && harbour.Harbour && !harbour.Established)
                return $"The supply harbour {At(place)} is not set up yet: only its own group unloads there now. Troops can land there once it is.";
            if (owner == null)
                return $"The land {At(place)} is no side's ground.";
            // (An enemy port in the cell: its own battle ashore, I4's, with its garrison by port size (Invade); a beach
            // there would skip it and the port fall a day later.)
            if (owner != group.SideId && cell.BaseIds.Select(_state.Base).FirstOrDefault(b => b != null && b.kind != BaseKind.AirBase && Invadable(b, group.SideId)) is BaseDefinition port)
                return $"The land {At(place)} holds {port.name}, a port: invade it instead (right-click the port).";
            // ((Only landing ships unload over a beach.) A beachhead of ours not yet established: any landing
            // ships unload its stores there, battalions aboard or not (Unloading), so one whose landing group was driven off still can be.)
            if (owner == group.SideId && BeachheadAt(cell, group.SideId) is Beachhead unestablished && !unestablished.Established && !unestablished.Harbour)
                return findBeach && BeachOf(cell, near) == null ? $"The land {At(place)} has no beach there: no navigable water by its land." : null;
            if (Battalions(group) <= 0)
            {
                if (group.Ships.Any(Empty))
                    return $"{group.Name}'s landing ships landed their battalions: they embark again in any port of ours ({ReembarkHours:0} h at a depot or naval base, {ReembarkPortHours:0} h at another).";
                return $"{group.Name} carries no battalions.";
            }
            if (findBeach && BeachOf(cell, near) == null)
                return $"The land {At(place)} has no beach there: no navigable water by its land.";
            return null;
        }

        // --- The staff's beach (rework G3) ----------------------------------------------------------------------------------------------

        // ((Rework G3) The cells the staff looks at for a beach, the likeliest first: a beach is found in most, and this is an offer's cost only.)
        public const int BeachTries = 12;

        // ((Rework G3, the Amphibious operation's beach variant) The enemy beaches the staff would land on, the best first (Admiralty takes the
        // first it can reach): while one of our groups carries battalions (any: the fronts punish a thin landing, no
        // minimum), of the enemy's coastal cells within CaptureReachNm of our naval bases, with no
        // port to invade instead (BeachRefused) and allowed by `free`, on a front being fought first (a landing behind its line, not an empty
        // island), then the lightest coastal garrison (a rule, always known: no division counted, the fog keeps those), then the nearest.)
        public IEnumerable<(LandCell Cell, GeoPoint Beach, GeoPoint Sea)> BeachOffers(SideView view, Func<LandCell, bool> free)
        {
            if (Fronts?.On != true || !AshoreRules(view.SideId))
                yield break;
            if (_state.TaskForces.Where(t => t.SideId == view.SideId && t.Convoy == null).Select(Battalions).DefaultIfEmpty(0).Max() <= 0)
                yield break;
            foreach (var found in BeachRanking(view.SideId, view.Bases.Where(b => b.kind == BaseKind.NavalBase).Select(b => _state.Position(b)).ToList(), free))
                yield return found;
        }

        // ((Rework P6, package C, C1: "the ranking split out so it works before any group is afloat") The staff's ranking of the enemy beaches
        // `side` could land on, the best first: the other side's coastal cells within CaptureReachNm of `ports` (the staff's naval bases, or the
        // game master's starting ports), no port in them to invade instead, allowed by `free`, on a front being fought first, then the lightest
        // defence, then the nearest; BeachTries of them looked at for a beach (BeachOf). No "a group already carries battalions" check (the
        // game master's force is made after its beach is chosen). `omniscient` (the game master: P's base rule, it knows everything): the
        // defence counted whole, the divisions there with the garrison (DefenceOf); else the coastal garrison alone, a rule always known (the
        // staff's, as before). On a plan or an offer only: never per step.
        public IEnumerable<(LandCell Cell, GeoPoint Beach, GeoPoint Sea)> BeachRanking(string side, IReadOnlyList<GeoPoint> ports, Func<LandCell, bool> free, bool omniscient = false)
        {
            if (Fronts?.On != true || ports == null || ports.Count == 0)
                yield break;
            var fighting = new HashSet<string>(Fronts.Map.Cells.Where(c => Fronts.Contact[c.Index]).Select(Fronts.FrontOf));
            IEnumerable<LandCell> cells = Fronts.Map.Cells
                .Where(c => c.Coast && c.Neighbours.Length > 0 && Fronts.OwnerOf(c) is string owner && owner != side
                            && !c.BaseIds.Any(id => _state.Base(id) is BaseDefinition b && b.kind != BaseKind.AirBase && Invadable(b, side)) && free(c))
                .Select(c => (Cell: c, Nm: ports.Min(p => GeoPoint.DistanceNm(p, c.Centre))))
                .Where(x => x.Nm <= CaptureReachNm)
                .Select(x => (x.Cell, Garrison: omniscient ? DefenceOf(x.Cell).Battalions : GarrisonRule(x.Cell), x.Nm))
                .OrderBy(x => fighting.Contains(Fronts.FrontOf(x.Cell)) ? 0 : 1).ThenBy(x => x.Garrison).ThenBy(x => x.Nm).ThenBy(x => x.Cell.Id, StringComparer.Ordinal)
                .Take(BeachTries).Select(x => x.Cell);
            foreach (LandCell cell in cells)
                if (BeachOf(cell, cell.Centre) is (GeoPoint Beach, GeoPoint Sea) found)
                    yield return (cell, found.Beach, found.Sea);
        }

        // A beach's coastal garrison at full (CoastalGarrison, on its cell as it stands).
        private int GarrisonRule(LandCell cell) =>
            CoastalGarrison(cell.Terrain, Fronts.Contact[cell.Index], cell.Urban || cell.Cities.Length > 0 || cell.Neighbours.Any(n => n.Cities.Length > 0));

        // What the staff can say of a beach: its terrain and its coastal garrison; the divisions there are the land fog's.
        public string BeachOutlook(LandCell cell)
        {
            int garrison = Math.Min(GarrisonRule(cell), BeachMostBattalions);
            return $"{cell.Terrain.ToString().ToLowerInvariant()}{(cell.Urban ? ", urban" : "")}, a coastal garrison of {garrison} battalion{(garrison == 1 ? "" : "s")}";
        }

        // "at Hamhung", "near Hamhung".
        public string BeachPlace(string cellId) => At(BeachName(Fronts?.Map?.Cell(cellId)) ?? "a beach");

        // Whether a beachhead `side` landed stands on a cell: its ground, and its stores unloaded (the record gone: joined to our supply, so the
        // caller must know a landing went in: AdmiraltyOrder.BeachLanded).
        public bool BeachHeld(string cellId, string side)
        {
            if (Fronts?.Map?.Cell(cellId) is LandCell cell && Fronts.OwnerOf(cell) == side)
                return BeachheadAt(cell, side)?.Established ?? true;
            return false;
        }

        // Whether a cell is `side`'s ground, however it came to be.
        public bool BeachOurs(string cellId, string side) => Fronts?.Map?.Cell(cellId) is LandCell cell && Fronts.OwnerOf(cell) == side;

        // Whether a group is within BeachNm of its beach, at sea (where the battle for it comes, or a reinforcement unloads).
        public static bool InBeachReach(TaskForce group, GeoPoint beach) => group.AtSea && GeoPoint.DistanceNm(group.Position, beach) <= BeachNm;

        // --- The defence -----------------------------------------------------------------------------------------------------------

        // (1-3 battalions, more on a front line or near a city.) A beach's coastal garrison in battalions: plains 1, hills 2,
        // mountains 3, one more on a front line, one more near a city. Pure.
        public static int CoastalGarrison(FrontTerrain terrain, bool frontLine, bool nearCity) =>
            (terrain == FrontTerrain.Mountains ? 3 : terrain == FrontTerrain.Hills ? 2 : 1) + (frontLine ? 1 : 0) + (nearCity ? 1 : 0);

        // A division's battalions in a battle for a beach: PortBattalions at full (a brigade BrigadeBattalions) by its strength, one at least.
        public static int DivisionBattalions(DivisionState d) =>
            Math.Max(1, (int)Math.Round((d.Brigade ? BrigadeBattalions : PortBattalions) * Math.Max(0, Math.Min(100, d.Strength)) / 100, MidpointRounding.AwayFromZero));

        // (Capped for playability.) The garrison first, then each division's, BeachMostBattalions in all at most: how many of each
        // fight. Pure.
        public static (int Garrison, List<int> Divisions) Capped(int garrison, IReadOnlyList<int> divisions)
        {
            int left = BeachMostBattalions, g = Math.Min(garrison, left);
            left -= g;
            var each = new List<int>();
            foreach (int n in divisions)
            {
                int take = Math.Min(n, left);
                each.Add(take);
                left -= take;
            }
            return (g, each);
        }

        // A beach's defence: its holder, its terrain-bound garrison (whether on a front line, near a city), the holder's divisions in the cell
        // (each with the battalions it fights with, capped).
        internal sealed class BeachDefence
        {
            public string Holder;
            public int Garrison, GarrisonFull;
            public bool FrontLine, NearCity;
            public readonly List<(DivisionState Division, int Battalions)> Divisions = new List<(DivisionState, int)>();
            public int Battalions => Garrison + Divisions.Sum(d => d.Battalions);
        }

        public BeachDefence DefenceOf(LandCell cell)
        {
            var defence = new BeachDefence();
            if (Fronts?.On != true || cell == null)
                return defence;
            defence.Holder = Fronts.OwnerOf(cell);
            defence.FrontLine = Fronts.Contact[cell.Index];
            defence.NearCity = cell.Urban || cell.Cities.Length > 0 || cell.Neighbours.Any(n => n.Cities.Length > 0);
            defence.GarrisonFull = GarrisonRule(cell);
            List<DivisionState> there = _state.Fronts.Divisions.Where(d => d.CellId == cell.Id && d.SideId == defence.Holder && d.MovingTo == null)
                .OrderBy(d => d.Id, StringComparer.Ordinal).ToList();
            var (garrison, each) = Capped(defence.GarrisonFull, there.Select(DivisionBattalions).ToList());
            defence.Garrison = garrison;
            for (int i = 0; i < there.Count; i++)
                if (each[i] > 0)
                    defence.Divisions.Add((there[i], each[i]));
            return defence;
        }

        // The garrison's nation: its cell's country's where its holder holds its own ground (North Korea's "North_Korea"), else its holder's
        // first (PortAssaultTables.GarrisonMixOf falls back by side).
        private string BeachNation(LandCell cell, string holder) =>
            holder == cell.StartSide ? cell.Country?.Replace(' ', '_') : _state.Definition.Side(holder)?.nations.FirstOrDefault();

        // The key a beach's garrison losses are kept under (CampaignState.LandUnitsLost: LandLossHours, as a base's).
        public static string BeachLossKey(LandCell cell) => "beach:" + cell.Id;

        // A beach's defenders in the battle: its garrison's vehicles (its holder's mix, with their support; less those destroyed
        // within LandLossHours) and each division's battalions as its nation's mix, with the nation each stands as, the division it is of
        // (null: the garrison) and its battalion's place in it.
        public List<(string Unit, string Nation, string DivisionId, int Battalion)> BeachDefenders(LandCell cell)
        {
            var units = new List<(string, string, string, int)>();
            BeachDefence defence = DefenceOf(cell);
            if (defence.Holder == null)
                return units;
            IReadOnlyList<string> nations = _state.Definition.Side(defence.Holder)?.nations;
            string nation = BeachNation(cell, defence.Holder);
            string standAs = _state.NationOf(defence.Holder, nation);
            var lost = new Dictionary<string, int>();
            string key = BeachLossKey(cell);
            foreach (LandUnitLoss loss in _state.LandUnitsLost.Where(l => l.BaseId == key && l.Until > _state.Now))
                lost[loss.UnitIni] = (lost.TryGetValue(loss.UnitIni, out int n) ? n : 0) + 1;
            List<string> garrison = PortAssaultTables.Force(PortAssaultTables.GarrisonMixOf(nation, nations), defence.Garrison, _state.Now.Year).SelectMany(u => u).ToList();
            units.AddRange(Survivors(garrison, lost).Select(u => (u, standAs, (string)null, 0)));
            foreach (var (d, battalions) in defence.Divisions)
            {
                List<List<string>> force = PortAssaultTables.Force(PortAssaultTables.GarrisonMixOf(d.Nation, nations), battalions, _state.Now.Year);
                string flag = _state.NationOf(defence.Holder, d.Nation);
                for (int i = 0; i < force.Count; i++)
                    units.AddRange(force[i].Select(u => (u, flag, d.Id, i)));
            }
            return units;
        }

        // (Terrain, defenders as the fog allows, unloading 8 h.) What the order says of a beach: its terrain, its coastal garrison
        // (a rule: always known), the division there if `seen` (the land fog, FrontFog: else "unseen"), the 8 h; or, at one of our beachheads,
        // the reinforcement.
        public string BeachPreview(TaskForce group, LandCell cell, bool seen)
        {
            string place = BeachName(cell);
            string terrain = cell.Terrain.ToString().ToLowerInvariant() + (cell.Urban ? ", urban" : "");
            int battalions = Battalions(group);
            Beachhead head = BeachheadAt(cell, group.SideId);
            // ((1.0.3, C4, "2. Troops too") Through a supply harbour of ours, set up (BeachRefused keeps landings off one that isn't).)
            if (head != null && head.Harbour)
                return $"Land troops at our supply harbour {At(place)} ({terrain}): {group.Name}'s {battalions} battalion{(battalions == 1 ? "" : "s")} unload there in "
                       + $"{BeachUnloadHours:0} h once within {BeachNm:0} nm, then go ashore in the pocket: every {PortBattalions} a new division, the rest strengthen our divisions there.";
            if (head != null && battalions == 0)
                return $"Unload over the beach {At(place)} ({terrain}): {group.Name}'s landing ships unload the beachhead's stores in {BeachUnloadHours:0} h once within "
                       + $"{BeachNm:0} nm; then the beachhead is established, supplied over the beach from our nearest port.";
            if (head != null)
                return $"Reinforce our beachhead {At(place)} ({terrain}): {group.Name}'s {battalions} battalion{(battalions == 1 ? "" : "s")} unload over the beach in "
                       + $"{BeachUnloadHours:0} h once within {BeachNm:0} nm, then go ashore: every {PortBattalions} a new division, the rest strengthen its divisions there.";
            BeachDefence d = DefenceOf(cell);
            string why = d.FrontLine && d.NearCity ? ", on a front line and near a city" : d.FrontLine ? ", on a front line" : d.NearCity ? ", near a city" : "";
            string garrison = $"a coastal garrison of {d.Garrison} battalion{(d.Garrison == 1 ? "" : "s")} ({terrain}{why})";
            string division = !seen ? "; the land war's troops there unseen (fog)"
                : d.Divisions.Count == 0 ? "; no division there"
                : $"; {Story.Join(d.Divisions.Select(x => $"the {x.Division.Name} ({x.Battalions} battalion{(x.Battalions == 1 ? "" : "s")})").ToList())}";
            return $"Land on the beach {At(place)} ({terrain}): {group.Name}'s {battalions} battalion{(battalions == 1 ? "" : "s")} against {garrison}{division}, "
                   + $"{BeachMostBattalions} battalions at most. Within {BeachNm:0} nm the battle for the beach: its batteries, SAM sites, ships and aircraft as any contact, "
                   + $"the troops ashore from the start; won once every defender ashore is destroyed. Then {BeachUnloadHours:0} h unloading over the beach before the "
                   + "beachhead is established (supplied over the beach from our nearest port) and the landing ships are free.";
        }

        // --- The battle (it starts within the landing distance) -----------------------------------------------------------------

        private static string BeachKey(TaskForce group, LandCell cell) => $"{group.Id}>beach:{cell.Id}";

        // Each step with the contacts (Approaches): the player's landing groups on a LandBeach mission within BeachNm of an enemy beach, with
        // battalions aboard: the battle for it, at most every BeachContactHours; nothing left to defend it (its garrison destroyed lately, no
        // division), the beach won at once.
        private void BeachApproaches()
        {
            if (Fronts?.On != true)
                return;
            foreach (TaskForce group in _state.TaskForces.Where(t => t.AtSea && t.Mission?.Kind == MissionKind.LandBeach && t.Mission.HoldSince == null && AshoreRules(t)).ToList())
            {
                if (_state.PendingEngagement != null)
                    return;
                GroupMission m = group.Mission;
                LandCell cell = Fronts.Map.Cell(m.CellId);
                if (cell == null || Fronts.OwnerOf(cell) == group.SideId || !InBeachReach(group, m.Point) || BeachRefused(group, cell, m.Point, findBeach: false) != null)
                    continue;
                string key = BeachKey(group, cell);
                if (_state.BeachContacts.TryGetValue(key, out DateTime last) && (_state.Now - last).TotalHours < BeachContactHours)
                    continue;
                if (BeachDefenders(cell).Count == 0)
                {
                    WinBeach(group, cell, BattalionsAboard(group).Select(x => x.Strength).ToList(), $"{group.Name} lands on the beach {At(BeachName(cell))}: nothing ashore is left to stand against it.", m.Point);
                    continue;
                }
                BeachAssault(group, cell, m.Point, key);
            }
        }

        // The battle for a beach (see the class): the landing group against what defends it and whatever of the enemy is in reach, halfway
        // between the group and its beach; an alert, the clock stopped, as any contact.
        // ((Rework P6, package C, C2: "the beach battle with the player as defender") A game master's keyed landing on a beach of his: the same
        // battle, the player the defender (EnemySideId the landing's side, EnemyAttacks), his groups at sea in reach in it (not his convoys:
        // he chooses, as at a port); its first contact with him kept (EnemyLandings.Contact); he reads the existing enemy line at the beach
        // ("goes for our defences ashore ... can't fall while they stand", Assault's), never the attacker's "is ours once".)
        private void BeachAssault(TaskForce group, LandCell cell, GeoPoint beach, string key)
        {
            string defender = Fronts.OwnerOf(cell), player = _state.PlayerSideId;
            bool enemy = group.SideId != player;
            var (_, sea) = BeachOf(cell, beach) ?? (beach, beach);
            GeoPoint point = DefencePoint(beach, sea);
            var engagement = new Engagement
            {
                Point = GeoPoint.Midpoint(group.Position, beach),
                At = _state.Now,
                PlayerSideId = player,
                EnemySideId = enemy ? group.SideId : defender,
                Landing = new Landing { TaskForceId = group.Id, AttackerSideId = group.SideId, Beach = true, Ashore = true, BeachCellId = cell.Id, BeachPoint = point },
                EnemyAttacks = enemy,
            };
            engagement.Ranges = _battles.RangesAt(engagement.Point);
            engagement.Contacts.Add(group);
            foreach (Mover atSea in _state.Movers.Where(m => m.SideId == defender && !(m is Flight { Unarmed: true }) && GeoPoint.DistanceNm(m.Position, engagement.Point) <= engagement.Ranges.ContactNm
                                                         && !(enemy && m is TaskForce { Convoy: not null })))
                engagement.Contacts.Add(atSea);
            engagement.Id = _state.NextId();
            if (enemy)
                AI.EnemyLandings.Contact(_state, engagement);
            // ((1.0.4 contact rings, S4) Who is pulled in, ringed round the landing group and its beach: Battles.RingLanding.)
            _battles.RingLanding(engagement, group, beach);
            _battles.Link(engagement);
            _state.BeachContacts[key] = _state.Now;
            _state.PendingEngagement = engagement;
            int battalions = Battalions(group), vehicles = LandingForce(group).Sum(f => f.Units.Count), defenders = BeachDefenders(cell).Count;
            BeachDefence d = DefenceOf(cell);
            double nm = GeoPoint.DistanceNm(group.Position, beach);
            if (enemy)
                _state.Tell(player, $"The enemy landing group {nm:0} nm off the beach {At(BeachName(cell))} goes for our defences ashore ({d.Battalions} defending battalion{(d.Battalions == 1 ? "" : "s")}, "
                                    + $"{defenders} vehicles). The battle for the beach: it can't fall while they stand.",
                            MessageKind.Contact, MessageLevel.Alert, engagement.Point);
            else
                _state.Tell(player, $"{group.Name}, {nm:0} nm off the beach {At(BeachName(cell))}, lands its {battalions} battalion{(battalions == 1 ? "" : "s")} ({vehicles} vehicles) "
                                    + $"against the beach's {d.Battalions} defending battalion{(d.Battalions == 1 ? "" : "s")} ({defenders} vehicles): the battle for the beach. "
                                    + "The beach is ours once every one of them is destroyed.",
                            MessageKind.Contact, MessageLevel.Alert, engagement.Point, group.Id);
        }

        // (See the class) After the battle for a beach: won (every defender destroyed, some of the landing still ashore) or not; the garrison's
        // losses kept down LandLossHours, each division's battalions lost off its strength (LandFronts.Beaten).
        private void BeachAshoreFought(BattlePlan plan, Landing landing, ICollection<string> destroyed)
        {
            LandCell cell = Fronts?.Map?.Cell(landing.BeachCellId);
            // ((Audit L24) `lead`: the group as it went in, sunk whole or not (LeadOf): a beach its troops won ashore is won.)
            TaskForce group = _state.TaskForces.FirstOrDefault(t => t.Id == landing.TaskForceId), lead = group ?? LeadOf(plan, landing);
            string attacker = landing.AttackerSideId;
            List<BattleUnit> defenders = plan.Units.Where(u => u.Kind == BattleUnitKind.Land && u.SideId != attacker && u.Objective && u.Ashore).ToList();
            if (cell != null)
                foreach (BattleUnit u in defenders.Where(u => u.AshoreDivisionId == null && destroyed.Contains(u.Tag)))
                    _state.LandUnitsLost.Add(new LandUnitLoss { BaseId = BeachLossKey(cell), UnitIni = u.UnitIni, Until = _state.Now.AddHours(LandLossHours) });
            foreach (var division in defenders.Where(u => u.AshoreDivisionId != null).GroupBy(u => u.AshoreDivisionId))
                if (_state.Fronts.Division(division.Key) is DivisionState d)
                {
                    // (Its battalions in the battle are their share of it, of the DivisionBattalions it has at its strength: the share of their
                    // vehicles lost, that share of its strength.)
                    double lostShare = (double)division.Count(u => destroyed.Contains(u.Tag)) / division.Count();
                    int inBattle = division.Select(u => u.AshoreBattalion).Distinct().Count();
                    Fronts.Beaten(d, lostShare * Math.Min(1, (double)inBattle / DivisionBattalions(d)), "destroyed in the battle for the beach");
                }
            var (ours, standing, strengths, survivors) = CameOut(plan, landing, group, destroyed);
            double left = survivors.Sum();
            string place = cell != null ? BeachName(cell) : "a beach";
            bool won = cell != null && lead != null && Fronts.OwnerOf(cell) != attacker && ours.Count > 0 && standing == 0 && left > 0 && ours.Any(u => !destroyed.Contains(u.Tag));
            BattleReport report = _state.Reports.LastOrDefault(r => r.EngagementId == plan.Engagement.Id);
            string ground = landing.GroundText != null ? $" ({landing.GroundText})" : "";
            string Bn() => survivors.Count == 0 ? "no battalions" : $"{survivors.Count} battalion{(survivors.Count == 1 ? "" : "s")} (at {100 * left / survivors.Count:0} % on average)";
            if (group != null)
                SetWorn(group, strengths);
            if (won)
            {
                if (report != null)
                    report.Landing = $"The beach {At(place)} won: every defender ashore destroyed{ground}; the landing has {Bn()} left.";
                WinBeach(lead, cell, survivors, $"The beach {At(place)}: every defender ashore is destroyed. {lead.Name}'s {Bn()} hold the beachhead.", landing.BeachPoint);
                return;
            }
            bool coming = group != null && cell != null && group.Mission?.Kind == MissionKind.LandBeach && group.Mission.CellId == cell.Id && Battalions(group) > 0;
            if (!coming && group?.Mission?.Kind == MissionKind.LandBeach)
                group.Mission = null;
            // ((Rework P6, package C, C2) A game master's keyed landing, as at a port (AshoreFought): stalled with battalions left, it goes in
            // again after BeachContactHours, the battle counted fruitless when no defender fell (AshoreGivenUp); thrown back or with none left to
            // go in, beaten (InvasionTask.TurnedBackInBattle: at its next step it goes home and leaves). Not named to the player.)
            bool enemy = !_state.IsPlayerSide(attacker);
            string holder = cell != null ? Fronts.OwnerOf(cell) : null;
            if (group != null && AI.EnemyLandings.TaskOf(_state, group) is AI.InvasionTask keyed)
            {
                if (coming)
                    keyed.FruitlessBeaches = defenders.Any(u => !u.Part && destroyed.Contains(u.Tag)) ? 0 : keyed.FruitlessBeaches + 1;
                else if (!keyed.Landed)
                {
                    keyed.TurnedBackInBattle ??= ours.Count == 0 ? "never got ashore" : "thrown back ashore";
                    keyed.Homeward = true;
                }
            }
            string name = enemy ? "the enemy landing group" : lead?.Name ?? "the landing group";
            string result = ours.Count == 0
                ? $"The landing {At(place)} never got ashore."
                : left <= 0 || ours.All(u => destroyed.Contains(u.Tag))
                    ? $"The landing {At(place)} is thrown back: none of {name}'s battalions are left ashore{ground}."
                    : $"The landing {At(place)} stalls: {standing} of its defenders still stand{ground}; {name} has {Bn()} left"
                      + (coming ? $", and goes in again in {BeachContactHours:0} h (the garrison's vehicles destroyed stay down {LandLossHours:0} h)." : ".");
            if (report != null)
                report.Landing = result;
            SideMessage told = _state.Tell(attacker, result, MessageKind.Landing, MessageLevel.Notice, cell?.Centre ?? plan.Engagement.Point);
            if (!coming)
                told.Stops(FastForwardStop.LandingBeaten);
            // ((P6, C2, as B4 at a port) The defender told how it stands, in the report's own line: an enemy landing on a beach of his.)
            if (enemy && holder != null && _state.IsPlayerSide(holder))
                _state.Tell(holder, result, MessageKind.Landing, MessageLevel.Notice, cell?.Centre ?? plan.Engagement.Point);
        }

        // The beach won by `group` (its battalions as they came out, `strengths`): BeachTaken raised (FrontOutcomes: the survivors ashore as
        // divisions, the beachhead made, the group set unloading); its side told.
        private void WinBeach(TaskForce group, LandCell cell, List<double> strengths, string told, GeoPoint beach)
        {
            _state.BeachContacts.Remove(BeachKey(group, cell));
            var landed = new AshoreLanding { CellId = cell.Id, SideId = group.SideId, Beach = beach };
            landed.Strengths.AddRange(strengths);
            landed.Groups.Add(group);
            _state.Tell(group.SideId, told, MessageKind.Landing, MessageLevel.Notice, cell.Centre, group.Id);
            BeachTaken?.Invoke(cell, group.SideId, landed);
        }
    }
}
