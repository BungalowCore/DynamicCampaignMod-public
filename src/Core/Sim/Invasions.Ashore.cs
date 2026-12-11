using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.State;

namespace DynamicCampaignMod.Core.Sim
{
    // (Rework I4) The battle ashore at a port, for the player's landings
    // (AshoreRules; the AI's keep 0.22's approach, beach and hold until package P: AI landings wait for P):
    // - (reaching the port is a battle like any contact) a landing group on an Invade mission within InvadeNm of its port,
    //   with the battalions it needs (AssaultRefused), makes a contact (Approaches: Landing.Ashore, also a Beach for the battle's exit and
    //   break-off rules), at most every BeachContactHours, once the 50 nm approach's contact is met (CampaignState.AssaultsMet; or found
    //   undefended: ApproachesUndefended), else that contact first, as before. Fought or auto-resolved, as any contact. No hold any more:
    //   the battle decides it (Missions.Invade holds the group there meanwhile). A hold already under way (an older
    //   save's, from before the battle ashore) finishes under the old rule. ((The two battles kept separate,
    //   with a 4 h timer in between like the old system.) The battle ashore no sooner than InvadeHours after the approach's contact:
    //   CampaignState.AshoreWaits, Invasions.GoesAshoreAt; the player's side's landings alone (WaitsAshore: only the player
    //   waits), a game master's keyed landing ashore at once after its approach.)
    // - (The troops are ashore from the start of the battle; a battalion is a vehicle mix by nation.) In it, its battalions
    //   stand ashore as their nation's vehicles (LandingForce, Data/PortAssaultTables: a US Marine battalion 2 AAV7, an M60, an HMMWV TOW,
    //   an M109 every 2 battalions), each landing ship's lift its battalions (a worn one fields its share of its vehicles: WornLift), on the
    //   beach on the port's sea side (PortAssault.Place, Sim/Battles.AddAshore); (a fixed garrison by port size, whatever the
    //   land war has there) against the port's coastal batteries and SAM sites and its garrison of its holder's battalions by the port's size
    //   (AssaultDefenders: minor 2, major 3, depot 5), round the port; the player commands his units ashore like his ships (the game's land
    //   AI fights by itself when they aren't ordered). The defenders lost stay down LandLossHours as every base's (CampaignState.LandUnitsLost).
    // - (A capture needs every defender land unit destroyed.) After it (AshoreFought): the port is taken once every one of its
    //   defenders in it is destroyed and some of the landing still stands; (auto-resolve plays the same rules) the auto-resolve's
    //   naval exchange is followed by the ground exchange of the land units both sides still have ashore (FightAshore, Battles.Apply:
    //   PortAssault.Ground, with each side's gunfire support: Support), and so is a played battle left with both sides still standing ashore
    //   (the fight ashore settled as a battle's rest is; the briefing and the result say so). The defenders are the
    //   port's place's alone (AssaultDefenders: every one of them the battle's objective and its TakePort trigger's); an airfield its port
    //   supplies elsewhere still falls with it (Capture), its own defenders no part of the assault. With no defender left standing at all (all destroyed lately), the landing takes it on
    //   reaching it, no battle.
    // - (The number of divisions is based on the strength of the landing: 5 surviving battalions make one division.)
    //   Taken: each battalion's strength from its vehicles left (PortAssault.StrengthAfter; one left out of the battle for want of room at its
    //   strength as it came); the survivors' battalions go ashore in the port's land cell as so many divisions, or a brigade
    //   (Landed: Sim/Fronts/FrontOutcomes.LandAshore, PortAssault.Formations), attached to a corps by the land war's corps, the
    //   port their side's entry there; the landing ships empty until they embark again (Reembark). A port on no land cell (an atoll) or with
    //   no land war: they hold it as before (Consolidating), their ships' lift as they came out (WornLift).
    // - Not taken: the battalions left keep their strength aboard (WornLift, by ship: one under PortAssault.BrokenShare is gone), until their
    //   ships have lain in a friendly port ReembarkHoursAt (Reembark); with fewer than the port needs, the landing can no longer take it.
    internal sealed partial class Invasions
    {
        // Whether a side's landings fight the battle ashore: the player's. ((Rework G3b) On the
        // classic rules too (an older save's): invasions work one way only; that save has no land war, so a port taken is held as on no land
        // cell, and a hold already under way finishes as it began.)
        public bool AshoreRules(string sideId) => sideId != null && _state.IsPlayerSide(sideId);

        // ((Rework P6, package B, B1: "package I's rules switch on PER LANDING, not per side") Whether a landing group fights the battle ashore:
        // one of the player's side, or a game master's keyed landing (its InvasionTask's EnemyLandingKey: AI/EnemyLandings). Every caller with
        // the landing group in hand asks this; the side form above stays for the player's side alone (his staff's beach offers). So an
        // opening landing, an older save's ready-when-able one at sea and any stray group with a battalion keep the approach and the 4-hour
        // hold to their end.
        public bool AshoreRules(TaskForce group) => group != null && (AshoreRules(group.SideId) || AI.EnemyLandings.TaskOf(_state, group) != null);

        // ((Rework P6, B6: all battalions fight on the field; one named constant for a field cap, set so that it does not
        // bind, as the fallback for a PC that cannot take it) The most battalions of an enemy landing that stand on the field in one battle
        // ashore: above the largest the game master lands (a depot's retry, 15), so none is ever left out. Lowered, the battalions beyond it stay aboard at their strength (LandingForce: as any left out for want of room, CameOut) and go in at
        // the next battle ashore.
        public static int EnemyAshoreFieldMost = 16;

        // ((The port held by two tanks nobody could see, the game showing a land unit only from close by with a clear line
        // of sight, or from the air: the last three defenders are revealed) In the player's battle ashore at a port, played: once this
        // many or fewer of the port's defenders (the TakePort objective's units) still stand, their positions are given to him, and they stay
        // known (BattleObjective.RevealLast, Game/Battle/MissionWriter.WriteReveals). The auto-resolve has no hidden defenders: its ground
        // exchange fights every one (PortAssault.Ground).
        public const int LastDefendersKnown = 3;

        // A landing ship's worn battalions (null: its lift whole).
        public WornLift Worn(Hull ship) => _state.WornLifts.Count == 0 ? null : _state.WornLifts.FirstOrDefault(w => w.ShipId == ship.Id);

        // One battalion aboard a landing ship: its ship, its place in the ship's lift, its strength (0-1).
        internal readonly struct Battalion
        {
            public readonly int ShipId, Index;
            public readonly double Strength;

            public Battalion(int shipId, int index, double strength)
            {
                ShipId = shipId;
                Index = index;
                Strength = strength;
            }
        }

        // A group's battalions aboard (Battalions' count), ship by ship in the group's order, each at its strength.
        public List<Battalion> BattalionsAboard(TaskForce group)
        {
            var aboard = new List<Battalion>();
            foreach (Hull ship in group.Ships)
            {
                int n = BattalionsOf(ship);
                WornLift worn = Worn(ship);
                for (int i = 0; i < n; i++)
                    aboard.Add(new Battalion(ship.Id, i, worn != null && i < worn.Strengths.Count ? worn.Strengths[i] : 1));
            }
            return aboard;
        }

        // The nation whose troops hold a base's garrison: its own while its side has it, else its holder's first (CampaignState.NationOf).
        public string GarrisonNation(BaseDefinition b) => _state.NationOf(_state.OwnerOf(b.id), b.nation);

        // A port's garrison in the battle ashore: its size's battalions (PortAssaultTables.GarrisonBattalions: by its place's port,
        // a depot working for its holder the largest) of its holder's mix, with their support, in the campaign's year.
        public List<string> GarrisonUnits(BaseDefinition b)
        {
            string holder = b == null ? null : _state.OwnerOf(b.id);
            if (holder == null)
                return new List<string>();
            BaseDefinition main = _state.Definition.ColocatedPort(b) ?? b;
            BattalionMix mix = PortAssaultTables.GarrisonMixOf(GarrisonNation(main), _state.Definition.Side(holder)?.nations);
            int battalions = PortAssaultTables.GarrisonBattalions(main.kind, _state.IsDepot(main));
            return PortAssaultTables.Force(mix, battalions, _state.Now.Year).SelectMany(u => u).ToList();
        }

        // (Round I-4: "a capture needs every defender land unit destroyed") A port's defenders in the battle ashore: its coastal batteries and
        // SAM sites (as DefendersOf has them; its ground troops there are the garrison's now) and its garrison (GarrisonUnits), less those of
        // its place destroyed within LandLossHours.
        public List<string> AssaultDefenders(BaseDefinition b)
        {
            if (b == null || _state.OwnerOf(b.id) == null)
                return new List<string>();
            // (Its stored units as they stand, batteries first (left derived, a capture would count ghosts); only the garrison comes back.)
            var (batteries, sams, others, _) = Standing(b);
            return batteries.Concat(sams).Concat(others).Concat(Survivors(GarrisonUnits(b), LostAt(b))).ToList();
        }

        // (Round I-4) A landing group's force ashore: each of its battalions (BattalionsAboard) with the vehicles it fields, of its nation's
        // landing mix (PortAssaultTables.LandingMixOf: the US Marines for the US), the support ones with the first of each pair; a worn one its
        // share of them (PortAssault.Fielded), the first of its list.
        public List<(Battalion Battalion, List<string> Units)> LandingForce(TaskForce group)
        {
            List<Battalion> aboard = BattalionsAboard(group);
            // ((P6, B6) An enemy landing's first EnemyAshoreFieldMost on the field, the rest aboard.)
            if (aboard.Count > EnemyAshoreFieldMost && !_state.IsPlayerSide(group.SideId))
                aboard = aboard.Take(EnemyAshoreFieldMost).ToList();
            BattalionMix mix = PortAssaultTables.LandingMixOf(group.Nation, _state.Definition.Side(group.SideId)?.nations);
            List<List<string>> force = PortAssaultTables.Force(mix, aboard.Count, _state.Now.Year);
            return aboard.Select((b, i) => (b, force[i].Take(PortAssault.Fielded(force[i].Count, b.Strength)).ToList())).ToList();
        }

        // The mix a group's battalions land as (for the texts).
        public BattalionMix LandingMix(TaskForce group) => PortAssaultTables.LandingMixOf(group.Nation, _state.Definition.Side(group.SideId)?.nations);

        // A landing taken ashore, for Sim/Fronts/FrontOutcomes as the capture it makes goes through (Captured): the base, the side,
        // the survivors' battalions (their strengths summed), the groups that landed them; Ashore set once they are ashore as divisions. Not
        // saved: it lives only through the capture.
        internal sealed class AshoreLanding
        {
            // ((Rework I5) CellId: a beach's land cell, BaseId null.)
            public string BaseId, SideId, CellId;
            // ((Rework G3) A beach's point, where the battle was: the landing group may end far from it.)
            public GeoPoint? Beach;
            // The surviving battalions' strengths (0-1), in their order.
            public readonly List<double> Strengths = new List<double>();
            public double Battalions => Strengths.Sum();
            public readonly List<TaskForce> Groups = new List<TaskForce>();
            public bool Ashore;
        }

        public AshoreLanding Landed { get; private set; }

        // The contact's text for the player (the approach's Assault, `ashore`): what stands against it.
        private string AshoreText(TaskForce landing, BaseDefinition b, double nm)
        {
            int battalions = Battalions(landing), vehicles = LandingForce(landing).Sum(f => f.Units.Count);
            return $"{landing.Name}, {nm:0} nm off {b.name}, lands its {battalions} battalion{(battalions == 1 ? "" : "s")} ({vehicles} vehicles) against its defenders ashore "
                   + $"({DescribeAshore(b)}): the battle ashore. {b.name} is ours once every one of them is destroyed.";
        }

        // "2 anti-ship batteries, 1 SAM site and a garrison of 9 vehicles (2 battalions)".
        public string DescribeAshore(BaseDefinition b)
        {
            if (b == null || _state.OwnerOf(b.id) == null)
                return "nothing ashore";
            // (Its stored units as they stand, its radars and guns among them when it has any.)
            var (batteries, sams, others, _) = Standing(b);
            int garrison = Survivors(GarrisonUnits(b), LostAt(b)).Count;
            BaseDefinition main = _state.Definition.ColocatedPort(b) ?? b;
            int battalions = PortAssaultTables.GarrisonBattalions(main.kind, _state.IsDepot(main));
            string Of(int n, string one, string many) => $"{n} {(n == 1 ? one : many)}";
            int radars = others.Count(LandRadar), aa = others.Count - radars;
            string more = (radars > 0 ? $", {Of(radars, "radar", "radars")}" : "") + (aa > 0 ? $", {Of(aa, "anti-aircraft gun", "anti-aircraft guns")}" : "");
            return $"{Of(batteries.Count, "anti-ship battery", "anti-ship batteries")}, {Of(sams.Count, "SAM site", "SAM sites")}{more} and a garrison of {garrison} vehicle{(garrison == 1 ? "" : "s")} "
                   + $"({battalions} battalion{(battalions == 1 ? "" : "s")})";
        }

        // The landing takes the port on reaching it, with nothing ashore left to fight (its defenders all destroyed lately): its
        // battalions as they are.
        private void TakeUnopposed(TaskForce landing, BaseDefinition b)
        {
            Take(b, landing, BattalionsAboard(landing).Select(x => x.Strength).ToList(),$"{landing.Name} lands at {b.name}: nothing ashore is left to stand against it.");
        }

        // The capture by a landing ashore: Landed set through it (FrontOutcomes lands the battalions as divisions); where nothing took them
        // ashore so (no land cell, no land war), they hold it as Capture has them, their ships' lift as they came out.
        private void Take(BaseDefinition b, TaskForce landing, List<double> battalions, string told)
        {
            string side = landing.SideId;
            Landed = new AshoreLanding { BaseId = b.id, SideId = side };
            Landed.Strengths.AddRange(battalions);
            Landed.Groups.Add(landing);
            _state.Tell(side, told, MessageKind.Landing, MessageLevel.Notice, _state.Position(b), landing.Id);
            try
            {
                Capture(b, side, new List<GroundUnit>(), landing: landing);
            }
            finally
            {
                Landed = null;
            }
        }

        // (Round I-4, "auto-resolve plays the same rules") Before a battle ashore is applied (Battles.Apply): the ground exchange of the land
        // units both sides still have ashore after the battle (`destroyed`): those of the landing (BattleUnit.AshoreShipId set) and the port's
        // defenders (Objective), with each side's gunfire support from its gun-armed ships still afloat (Support). Nothing to do
        // when either side has none ashore left. The tags destroyed, the battle's and the exchange's; the exchange's said on the landing
        // (Landing.GroundText) for the report.
        // `fired`: the rounds each unit fired in the battle (played or auto-resolved), `ended`: where each was as a
        // played battle ended (null: auto-resolved, where it started), for Support.
        public ICollection<string> FightAshore(BattlePlan plan, ICollection<string> destroyed, IReadOnlyDictionary<string, Dictionary<string, int>> fired = null,
                                               IReadOnlyDictionary<string, GeoPoint> ended = null)
        {
            Landing landing = plan.Engagement.Landing;
            // ((Rework I5) A battle for a beach the same: its defenders are the beach's.)
            if (landing?.Ashore != true || AshoreTarget(landing) == null)
                return destroyed;
            string attacker = landing.AttackerSideId;
            // (A Hawk battery one fighter, BattleUnit.Part: its anchor; lost, all of it, below.)
            List<BattleUnit> ashore = plan.Units.Where(u => u.Kind == BattleUnitKind.Land && !u.Part && !destroyed.Contains(u.Tag)
                                                           && (u.SideId == attacker && u.AshoreShipId != 0 || u.SideId != attacker && u.Objective && u.Ashore)).ToList();
            if (!ashore.Any(u => u.SideId == attacker) || !ashore.Any(u => u.SideId != attacker))
                return destroyed;
            var fighters = ashore.Select(u => new PortAssault.Fighter { Tag = u.Tag, Attacker = u.SideId == attacker, Rating = PortAssaultTables.GroundRating(u.UnitIni) }).ToList();
            var (lost, taken, rounds) = PortAssault.Ground(fighters, Support(plan, destroyed, attacker, ours: true, fired, ended), Support(plan, destroyed, attacker, ours: false, fired, ended),
                                                           unchecked(plan.Engagement.Id * 7919 + 41));
            int ours = ashore.Count(u => u.SideId == attacker && lost.Contains(u.Tag)), theirs = lost.Count - ours;
            landing.GroundText = $"both sides still ashore as the battle ended, the fight ashore was settled after it: {rounds} round{(rounds == 1 ? "" : "s")}, {theirs} defender{(theirs == 1 ? "" : "s")} and {ours} of the landing's vehicles destroyed"
                                 + (taken ? "" : ", the attack stalled");
            var all = new HashSet<string>(destroyed);
            all.UnionWith(lost);
            var batteries = new HashSet<int>(ashore.Where(u => u.DefenderId != 0 && lost.Contains(u.Tag)).Select(u => u.DefenderId));
            all.UnionWith(plan.Units.Where(u => u.Part && batteries.Contains(u.DefenderId)).Select(u => u.Tag));
            return all;
        }

        // (Support once counted only ships within 14 nm of the port where the battle started them, while the landing holds
        // about 20 nm off, so it was nearly always none; then every ship of the battle counted, 80-140 nm off, any group that
        // joined maxing it) A side's gunfire support in the battle ashore (PortAssault.Support), by the anti-surface rating (AutoResolve.
        // RatingOf) of its surface ships still afloat with gun rounds left after the battle (aboard less `fired`):
        // - the attacker's: its landing group's and those of the groups escorting or covering it (an Escort, Cover, Cover landing or Follow
        //   mission on it), closing in to support wherever they started or ended;
        // - the defender's: its groups that sortied from the port for it (Landing.Sortied), and any other of its ships within GunRangeNm of
        //   the port, where a played battle ended it (`ended`) or, auto-resolved, where it started.
        // `ours`: the attacker's side, else the defender's.
        public double Support(BattlePlan plan, ICollection<string> destroyed, string attacker, bool ours,
                              IReadOnlyDictionary<string, Dictionary<string, int>> fired = null, IReadOnlyDictionary<string, GeoPoint> ended = null)
        {
            Landing landing = plan.Engagement.Landing;
            // ((Rework I5) At a beach, its defenders' place: Landing.BeachPoint.)
            if (AshoreTarget(landing) is not GeoPoint port)
                return 0;
            bool Supporting(BattleUnit u)
            {
                int group = u.TaskForce?.Id ?? 0;
                if (ours)
                    return group != 0 && (group == landing.TaskForceId
                                          || u.TaskForce.Mission is GroupMission m && m.TargetId == landing.TaskForceId
                                             && (m.Kind == MissionKind.Escort || m.Kind == MissionKind.Cover || m.Kind == MissionKind.CoverLanding || m.Kind == MissionKind.Follow));
                GeoPoint at = ended != null && ended.TryGetValue(u.Tag, out GeoPoint end) ? end : u.Position;
                return group != 0 && landing.Sortied.Contains(group) || GeoPoint.DistanceNm(at, port) <= GunRangeNm;
            }
            double asuw = 0;
            foreach (BattleUnit u in plan.Units.Where(u => u.Kind == BattleUnitKind.Ship && (u.SideId == attacker) == ours && !destroyed.Contains(u.Tag) && Supporting(u)))
            {
                IReadOnlyDictionary<string, int> aboard = u.Hull?.Ammo ?? (IReadOnlyDictionary<string, int>)_catalog.Ship(u.UnitIni).Ammo;
                Dictionary<string, int> shot = fired != null && fired.TryGetValue(u.Tag, out Dictionary<string, int> f) ? f : null;
                int Left(KeyValuePair<string, int> a) => a.Value - (shot != null && shot.TryGetValue(a.Key, out int n) ? n : 0);
                if (aboard.Any(a => Left(a) > 0 && _catalog.AmmoCategory(a.Key) == AmmoCategory.Gun))
                    asuw += AutoResolve.RatingOf(_catalog, u).Asuw;
            }
            return PortAssault.Support(asuw);
        }

        // (See the class) After a battle ashore: the port taken or not, the landing's battalions as they came out of it, the ships that
        // sortied for the port kept off it or sent back in (as an approach's).
        private void AshoreFought(BattlePlan plan, Landing landing, ICollection<string> destroyed)
        {
            // ((Rework I5) A battle for a beach: its own outcome, Invasions.Beach.cs.)
            if (landing.BeachCellId != null)
            {
                BeachAshoreFought(plan, landing, destroyed);
                return;
            }
            BaseDefinition b = _state.Base(landing.BaseId);
            TaskForce group = _state.TaskForces.FirstOrDefault(t => t.Id == landing.TaskForceId), lead = group ?? LeadOf(plan, landing);
            string attacker = landing.AttackerSideId, defender = b == null ? null : _state.OwnerOf(b.id);
            var (ours, standing, strengths, survivors) = CameOut(plan, landing, group, destroyed);
            double left = survivors.Sum();
            bool taken = b != null && defender != null && defender != attacker && lead != null && ours.Count > 0 && standing == 0 && left > 0
                         && ours.Any(u => !destroyed.Contains(u.Tag));
            BattleReport report = _state.Reports.LastOrDefault(r => r.EngagementId == plan.Engagement.Id);
            string ground = landing.GroundText != null ? $" ({landing.GroundText})" : "";
            string Bn(double n) => survivors.Count == 0 ? "no battalions" : $"{survivors.Count} battalion{(survivors.Count == 1 ? "" : "s")} (at {100 * left / survivors.Count:0} % on average)";
            if (taken)
            {
                // (Its ships still afloat: their battalions are those that came out of it.)
                if (group != null)
                    SetWorn(group, strengths);
                if (report != null)
                    report.Landing = $"{b.name} taken: every defender ashore destroyed{ground}; the landing has {Bn(left)} left.";
                Take(b, lead, survivors, $"{b.name}: every defender ashore is destroyed. {lead.Name}'s {Bn(left)} hold the port.");
                // (After the capture: the defender's groups that sortied have no port there to go back into.)
                SendBack(landing);
                return;
            }
            if (group != null)
                SetWorn(group, strengths);
            bool coming = group != null && b != null && StillComing(group, b);
            if (coming)
                Stand(landing);
            else
                SendBack(landing);
            // ((Rework P6, B3) A game master's keyed landing: stalled with battalions left, it goes in again after BeachContactHours, the battle
            // counted fruitless when no defender fell (AshoreGivenUp); thrown back or with none left to go in, beaten (InvasionTask.
            // TurnedBackInBattle: at its next step it goes home and leaves, InvasionTask.Keyed).)
            bool enemy = !_state.IsPlayerSide(attacker);
            if (group != null && AI.EnemyLandings.TaskOf(_state, group) is AI.InvasionTask keyed)
            {
                if (coming)
                {
                    bool hit = plan.Units.Any(u => u.Kind == BattleUnitKind.Land && !u.Part && u.SideId != attacker && u.Objective && u.Ashore && destroyed.Contains(u.Tag));
                    keyed.FruitlessBeaches = hit ? 0 : keyed.FruitlessBeaches + 1;
                }
                else if (!keyed.Landed)
                {
                    keyed.TurnedBackInBattle ??= ours.Count == 0 ? "never got ashore" : "thrown back ashore";
                    keyed.Homeward = true;
                }
            }
            // ((Audit L24) "Never got ashore" by its troops alone: a group sunk whole had some ashore.)
            // ((P6, B4) An enemy landing's not named: the player defends against "the enemy landing group", as the approach's lines call it.)
            string name = enemy ? "the enemy landing group" : lead?.Name ?? "the landing group";
            string result = ours.Count == 0
                ? $"The landing at {b?.name} never got ashore."
                : left <= 0 || ours.All(u => destroyed.Contains(u.Tag))
                    ? $"The landing at {b?.name} is thrown back: none of {name}'s battalions are left ashore{ground}."
                    : $"The assault on {b?.name} stalls: {standing} of its defenders still stand{ground}; {name} has {Bn(left)} left"
                      + (coming ? $", and goes in again in {BeachContactHours:0} h (the defenders destroyed stay down {LandLossHours:0} h)." : ", too few to take it.");
            if (report != null)
                report.Landing = result;
            SideMessage told = _state.Tell(attacker, result, MessageKind.Landing, MessageLevel.Notice, b != null ? _state.Position(b) : plan.Engagement.Point);
            if (!coming)
                told.Stops(FastForwardStop.LandingBeaten);
            // ((P6, B4) The defender told how it stands, in the same line as the report's: an enemy landing on a base of the player's side.)
            if (enemy && defender != null && _state.IsPlayerSide(defender))
                _state.Tell(defender, result, MessageKind.Landing, MessageLevel.Notice, b != null ? _state.Position(b) : plan.Engagement.Point);
        }

        // ((Rework P6, B3: "package I's BeachGivenUp limits (3 fruitless battles, 24 h) = beaten") Why a keyed landing off its port gives it up:
        // FruitlessBeachesMost battles ashore in a row that destroyed no defender (AshoreFought counts them), or BeachMostHours within reach of
        // it (InvasionTask.BeachSince); null: it holds on. (BeachGivenUp's third limit, nothing aboard that can hit ashore, isn't a battle
        // ashore's: its battalions fight there.)
        public string AshoreGivenUp(AI.InvasionTask task)
        {
            if (task.FruitlessBeaches >= FruitlessBeachesMost)
                return $"{task.FruitlessBeaches} battles ashore that destroyed no defender";
            if (task.BeachSince is DateTime since && (_state.Now - since).TotalHours >= BeachMostHours)
                return $"{BeachMostHours:0} h off the port, its defenders ashore still standing";
            return null;
        }

        // ((Audit L24) The landing's group as it went in: afloat, else as the battle's units had it, every ship of it sunk (Battles.ApplyLosses
        // removes an emptied group before the landing's outcome is read): its name, side and nation for a fight its troops won ashore.)
        private TaskForce LeadOf(BattlePlan plan, Landing landing) =>
            _state.TaskForces.FirstOrDefault(t => t.Id == landing.TaskForceId)
            ?? plan.Units.FirstOrDefault(u => u.TaskForce != null && u.TaskForce.Id == landing.TaskForceId)?.TaskForce;

        // How a battle ashore's landing came out of it (AshoreFought; (rework I5) the battle for a beach's too): its land units in it, its
        // targets' defenders still standing, each battalion's strength now by ship (in its lift's order; those gone left out;
        // one aboard that had no room ashore at its strength as it came, never taken for destroyed), and the survivors' strengths.
        private (List<BattleUnit> Ours, int Standing, Dictionary<int, List<double>> ByShip, List<double> Survivors) CameOut(BattlePlan plan, Landing landing, TaskForce group,
                                                                                                                         ICollection<string> destroyed)
        {
            string attacker = landing.AttackerSideId;
            List<BattleUnit> ours = plan.Units.Where(u => u.Kind == BattleUnitKind.Land && u.SideId == attacker && u.AshoreShipId != 0).ToList();
            int standing = plan.Units.Count(u => u.Kind == BattleUnitKind.Land && !u.Part && u.SideId != attacker && u.Objective && u.Ashore && !destroyed.Contains(u.Tag));
            var after = new SortedDictionary<(int Ship, int Index), double>();
            foreach (var battalion in ours.GroupBy(u => (u.AshoreShipId, u.AshoreBattalion)))
                after[battalion.Key] = PortAssault.StrengthAfter(battalion.First().AshoreStrength, battalion.Select(u => (u.UnitIni, !destroyed.Contains(u.Tag))));
            if (group != null)
                foreach (Battalion aboard in BattalionsAboard(group).Where(x => !after.ContainsKey((x.ShipId, x.Index))))
                    after[(aboard.ShipId, aboard.Index)] = aboard.Strength;
            var strengths = new Dictionary<int, List<double>>();
            foreach (var entry in after)
            {
                if (!strengths.TryGetValue(entry.Key.Ship, out List<double> list))
                    strengths[entry.Key.Ship] = list = new List<double>();
                if (entry.Value > 0)
                    list.Add(entry.Value);
            }
            return (ours, standing, strengths, after.Values.Where(s => s > 0).ToList());
        }

        // ((Rework I5) Where a battle ashore's defenders stand: its port's place, or a beach's (Landing.BeachPoint); null for any other contact.)
        public GeoPoint? AshoreTarget(Landing landing) =>
            landing == null ? null : landing.BeachCellId != null ? landing.BeachPoint : _state.Base(landing.BaseId) is BaseDefinition b ? _state.Position(b) : (GeoPoint?)null;

        // A group's battalions after a battle ashore (`strengths`, by ship: those still in it): kept worn on each of its ships with any
        // fielded (WornLift); a ship whose battalions are whole again, forgotten.
        private void SetWorn(TaskForce group, Dictionary<int, List<double>> strengths)
        {
            foreach (Hull ship in group.Ships)
            {
                if (!strengths.TryGetValue(ship.Id, out List<double> list))
                    continue;
                _state.WornLifts.RemoveAll(w => w.ShipId == ship.Id);
                if (list.Count == LiftOf(ship) && list.All(s => s >= 1 - 1e-9))
                    continue;
                var worn = new WornLift { ShipId = ship.Id };
                worn.Strengths.AddRange(list.Select(s => Math.Round(s, 3)));
                _state.WornLifts.Add(worn);
            }
        }

        // Each step: worn landing ships (WornLift) in a friendly port since ReembarkHoursAt are whole again (as Reembark's empty
        // ones); one sunk, forgotten.
        private void RefillWorn()
        {
            if (_state.WornLifts.Count == 0)
                return;
            foreach (WornLift worn in _state.WornLifts.ToList())
            {
                TaskForce group = _state.TaskForces.FirstOrDefault(t => t.Ships.Any(s => s.Id == worn.ShipId));
                if (group == null)
                {
                    _state.WornLifts.Remove(worn);
                    continue;
                }
                bool home = !group.AtSea && group.PortId != null && _state.OwnerOf(group.PortId) == group.SideId;
                if (!home)
                {
                    worn.InPortSince = default;
                    continue;
                }
                if (worn.InPortSince == default)
                    worn.InPortSince = _state.Now;
                if ((_state.Now - worn.InPortSince).TotalHours < ReembarkHoursAt(_state.Base(group.PortId)))
                    continue;
                _state.WornLifts.Remove(worn);
                _state.Tell(group.SideId, $"{group.Name}'s battalions are made up to strength again at {_state.Base(group.PortId)?.name}.", MessageKind.Landing, MessageLevel.Routine,
                            group.Position, group.Id);
            }
        }
    }
}
