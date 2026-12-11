using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Intel;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

namespace DynamicCampaignMod.Core.AI
{
    // (Rework F2) The player's base commanders, and his carrier task forces' commanders for
    // their air wings (a carrier's air wing is run by its task force's commander with the same air logic): the side AI's air rules
    // (Commander: Launch, LoadoutFor, RaidSize, Worth, AirThreat, Closing, Costly, StrikeCostly, KnownAircraft, SendSpotter, KeepSpotter), each
    // commander flying only its own aircraft (a base's squadrons at its field; a carrier's wing off her deck, Sim/CarrierAir), from what the side
    // knows (SideView: the fog respected), with the commanders' own memory (CommandTree.Memory, never AiSides). None of the enemy's side-wide jobs.
    // Every planning round (CampaignAI.UpdateCommand, every CampaignAI.PlanEveryHours), each base node on Automatic and not lost, and each task
    // force node on Automatic with a carrier at sea:
    // - interceptions (also between rounds, every Commander.ReactEveryMinutes: CommandReact): an enemy flight seen twice closing (Commander.Closing:
    //   two sweeps apart, so a passing track scrambles nothing) within Commander.InterceptAirNm (250 nm) of one of these bases or carriers or of
    //   any group of ours at sea, met by 2 to Commander.MaxInterceptors fighters of the nearest that reaches it; one an alert line or another
    //   commander already meets is left to it; across sector borders; ((1.0.5, B1) a raid on one of these bases (its strike's
    //   target: at first sight; closing on it: two sweeps) met in strength from every source in reach, and told: MeetRaidOnBase);
    // - standing CAP (Caps): a pair from 4 fighters (CapLeastFighters), two pairs when an air threat is known within CapThreatNm (300 nm), never
    //   more than half its fighters up (a pair for every 4); a base's stations Commander.CapForwardNm out towards the enemy, one where a pair was
    //   lost left alone 24-48 h (Commander.Costly, CapLossHours); a carrier's over her own group (AirMission.Cover), following her;
    // - strikes by stance (Strike): Defend none; Hold at an enemy surface group threatening (within Commander.ThreatNm of) the base, the carrier
    //   or any group of ours at sea, assisting a group in contact or threatened; Attack at any enemy group in its radius and at enemy bases
    //   (Bases priority); the ranked priorities weigh them (CommandRules.Weight) with the distance; one strike a round, a target once in
    //   Commander.StrikeRespiteHours (24 h, side-wide among the player's commanders), sized to it (Commander.RaidSize), only at one a spotter
    //   holds (a recon aircraft sent first otherwise), its escort sweeping ahead when fighters reach; ((1.0.5, B2) an enemy landing on a base
    //   of his side within ThreatNm of it first of all, on any stance, with no respite: AI/AlliedLandingDefence); ((1.0.5, B4) on Hold and
    //   Defend a field strikes an enemy warship group coming at it (its planned route passing within ThreatNm of it) as far out as its strike
    //   aircraft reach: ComingAtField);
    // - submarines (Hunt): maritime patrol aircraft on each enemy submarine datum in reach; a search every AirLookHours (12 h) towards the known
    //   threat, else the approaches (the nearest enemy naval base);
    // - recon (Recon): every AirLookHours, when it knows of fewer than Commander.FewContacts enemy ships within ReconNm (500 nm), a search
    //   towards the nearest enemy base;
    // - support for our groups at sea (Support), from the nearest base or carrier whose aircraft reach them, direct
    //   control or not: fighter cover (Commander.CoverFighters, 2) over one with an air threat known near it, once in Commander.CoverRespiteHours
    //   (6 h); an AEW aircraft over it then too when one can; a recon or patrol aircraft scouting ahead on its way, and a maritime patrol aircraft
    //   screening ahead of it, each every AirLookHours;
    // - its notices (Watch): out of weapons for a kind of mission it flies, or half its fighters lost, told once to its superior (CommandTree.
    //   HandlerOf: the player, as a notice, no fast-forward stop, when every superior up to him is under his direct control); ((1.0.5, B4) a
    //   base's out-of-weapons notice handled by another commander said to him too, a routine line (Report); its supply priority High under
    //   AwayReport.LowStock of its stock (Settings)).
    // Flights the player takes over (a mission, a course or an order of his: CommandTree.Detach; a mission given in AIR OPS: TakenOver) are his.
    // Every launch and its costs are the player's (his stocks, his wings, renown in full).
    internal sealed partial class Commander
    {
        // Standing CAP: a pair from CapLeastFighters fighters, two pairs with an air threat known within CapThreatNm; a pair per 4.
        public const int CapLeastFighters = 4, FightersPerPair = 4, MaxCapPairs = 2;
        public const double CapThreatNm = 300;
        // Searches, recon and the support's scouting and screening: once every AirLookHours each; recon only while it knows little
        // within ReconNm. A search flown at most SearchOutNm out (as far as the aircraft reach), at most SearchShare of the way to the enemy.
        public const double AirLookHours = ScoutEveryHours, ReconNm = 500, SearchOutNm = 300, SearchShare = 0.7, SupportScoutNm = 150, ScreenAheadNm = 60;

        // (Set at each round: the carriers' decks; (Rework F4) the weather, for a weather-wise commander.)
        private CarrierAir _deck;
        private Func<GeoPoint, DateTime, WeatherSample> _weather;

        // (The player's commanders' instance only, CampaignAI) A patrol, recon or AEW squadron flies its searches and watches with any of its
        // aircraft free (Launch), not one mission at a time as the side AI's squadrons: a base supports several groups.
        internal bool ManyLooks;

        // (Stations pulled back 24-48 h after losing a pair.) A pair whose forward stations were all lost on lately flies over its
        // field instead (pulled back), unless one was lost within PullBackNm of the field itself.
        public const double PullBackNm = 10;

        // ((F2a) A strike's target threatening the base, the carrier or a group of ours weighs this much more than one
        // that threatens nothing (Attack's other targets), on top of the ranked priorities.)
        public const double ThreatWeight = 2;

        // One base's or carrier's aircraft under its commander.
        internal sealed class AirSource
        {
            public CommandNode Node;
            public BaseDefinition Base;
            public Hull Hull;
            public TaskForce Group;
            public GeoPoint At;
            public string Name;
            public string Key => Base != null ? Base.id : $"cv{Hull.Id}";
            // ((Audit M12) Its view (ViewOf), made once from the round's.)
            public SideView Scoped, ScopedFrom;
            // ((Audit M12) Its reach for each role this round (Reach), worked out once when first asked.)
            public Dictionary<AirRole, double> Reaches;
        }

        // --- The round -------------------------------------------------------------------------------------------------

        // (Rework F2) The base and carrier commanders' round (Command, every planning round).
        // ((F2b) `only`: that base's or task force's commander alone (Replan's round, CampaignAI.Replan), the others left
        // to their own rounds.)
        internal void CommandAir(SideView view, SideAiState ai, AiContext context, CommandTree tree, CommandNode only = null)
        {
            _deck = context?.Air?.Deck;
            _weather = context?.Air?.Weather?.Sample;
            TakenOver(ai, tree);
            foreach (string old in ai.AirLooks.Where(l => (_state.Now - l.Value).TotalHours >= 2 * AirLookHours).Select(l => l.Key).ToList())
                ai.AirLooks.Remove(old);
            List<AirSource> sources = Sources(view, tree).Where(s => only == null || s.Node == only).ToList();
            if (sources.Count == 0)
                return;
            view = AirView(view, sources);
            foreach (AirSource source in sources)
            {
                // ((Rework F2b) A base's settings first: a port with no aircraft only sets these.)
                if (source.Base != null)
                    Settings(view, source, context);
                Watch(tree, source);
            }
            CommandReact(view, ai, tree, context);
            // ((Audit M12: every port and field went through every look below, none of which a base flies without a squadron there) Only a
            // carrier, or a base with squadrons (those Fly launches from: ViewOf), from here on: the others' looks could only fail.)
            List<AirSource> flying = sources.Where(s => s.Hull != null || ViewOf(view, s).Squadrons.Count > 0).ToList();
            if (flying.Count == 0)
                return;
            foreach (AirSource source in flying)
                Caps(view, ai, source);
            List<TaskForce> ours = OurGroupsAtSea();
            foreach (AirSource source in flying)
                Strike(view, ai, source, ours);
            GroundPounders(view, ai, flying, context);
            foreach (AirSource source in flying)
                Datums(view, ai, source);
            Support(view, ai, flying, ours);
            foreach (AirSource source in flying)
            {
                Search(view, ai, source);
                Recon(view, ai, source);
            }
        }

        // ((1.0.5, A1: the allied commanders plan on the truth) The picture the air commanders plan on: every source is
        // a base or carrier task force on Automatic (Sources), so the truth view for all (Commander.ViewFor), with AlliesBlind his side's fog.
        // A raid on a group at sea still waits for a spotter holding it (KnownEnemy.Spotted, from his side's sweep: StrikeGroup sends one first).)
        // (`flightsOnly`: the look between rounds, the enemy's flights alone on the truth (Commander.AirViewFor).)
        private SideView AirView(SideView view, List<AirSource> sources, bool flightsOnly = false)
        {
            foreach (AirSource source in sources)
                if ((flightsOnly ? AirViewFor(view, source.Node) : ViewFor(view, source.Node)) is SideView picked && !ReferenceEquals(picked, view))
                    return picked;
            return view;
        }

        // The bases and carriers whose commanders run their aircraft now: a base node on Automatic, not lost, still ours; a task force node on
        // Automatic whose group is at sea with a carrier that flies on the map (CarrierAir.IsCarrier), one source for each carrier.
        // ((1.0.1 package 5: the AI launched from a base even in the short window of its post being vacant) Not a base whose post
        // is vacant (Commanders.Vacant): nobody there to plan its sorties until its new commander takes over. A task force's carries on, as a
        // flagship's loss leaves its group running.)
        internal List<AirSource> Sources(SideView view, CommandTree tree)
        {
            var sources = new List<AirSource>();
            foreach (CommandNode node in tree.Nodes.Where(n => n.Level == CommandLevel.Base && !n.Lost && tree.Automatic(n) && !Commanders.Vacant(_state, n)).OrderBy(n => n.Id))
                if (view.Bases.FirstOrDefault(b => b.id == node.BaseId) is BaseDefinition b)
                    sources.Add(new AirSource { Node = node, Base = b, At = _state.Position(b), Name = b.name });
            foreach (CommandNode node in tree.Nodes.Where(n => n.Level == CommandLevel.TaskForce && tree.Automatic(n)).OrderBy(n => n.Id))
                if (_state.TaskForces.FirstOrDefault(t => t.Id == node.MoverId) is TaskForce group && group.AtSea)
                    foreach (Hull hull in group.Ships.Where(h => CarrierAir.IsCarrier(_catalog, _catalog.Ship(h.UnitIni), h)))
                        sources.Add(new AirSource { Node = node, Hull = hull, Group = group, At = group.Position, Name = hull.Name });
            return sources;
        }

        // ((F2a) Every step (CampaignAI.UpdateCommand): a mission not yet up whose base or carrier task force is no longer
        // its commander's (back under the player's direct control, lost): dropped, its aircraft stood down if arming (their weapons back:
        // AirOperations.Cancel, a carrier's too), so nothing takes off on a commander's mission from a base the player runs. One taking off
        // this very step (armed, its flight not yet found) flies its mission out, as a carrier's flights up do.)
        // ((1.0.3, A2: recalled: they break off and fly home at once, strikes too) A base back under his direct
        // control by any way (its Command tab, a preset, the organigram, a promotion that brings it to him: CommandTree.Effective, read here
        // every step) has its commander's flights already up recalled too, and one taking off this very step (found by its squadron and
        // callsign, as AirMissionTask finds it): off their missions, strikes and escorts included, home at once (AirOperations.ReturnToBase),
        // the player's at once (no commander's task drives them), their tasks dropped. One line a base, "Andersen AFB: 3 of its commander's
        // flights recalled", counting those up and those stood down while arming; none when there were none. A lost base's flights fly theirs
        // out as before (no field to call them home to), and a carrier's task force taken back keeps today's rule. (Every task
        // dropped forgets its cover respite and its look, as Replan does, so that another commander covers or scouts at once.)
        // ((1.0.3, A1) How many it recalled a base: the Command tab's message line, its row switched to Direct control there, CampaignAI.RecallNow.)
        internal Dictionary<CommandNode, int> DropUncommanded(AiContext context, CommandTree tree)
        {
            var recalled = new Dictionary<CommandNode, int>();
            if (tree.Memory == null)
                return recalled;
            void Count(CommandNode n) => recalled[n] = (recalled.TryGetValue(n, out int c) ? c : 0) + 1;
            void Drop(AirMissionTask t)
            {
                tree.Memory.Tasks.Remove(t);
                if (t.Mission == AirMission.Cover && t.TargetId != 0)
                    tree.Memory.Covered.Remove(t.TargetId);
                if (t.Look != null)
                    tree.Memory.AirLooks.Remove(t.Look);
            }
            foreach (AirMissionTask task in tree.Memory.Tasks.OfType<AirMissionTask>().ToList())
            {
                CommandNode node = tree.NodeOfTask(_state, task);
                if (node != null && !node.Lost && tree.Automatic(node))
                    continue;
                bool baseTakenBack = node != null && !node.Lost && node.Level == CommandLevel.Base;
                Flight up = task.MoverId != 0 ? _state.Flights.FirstOrDefault(f => f.Id == task.MoverId) : null;
                if (task.MoverId == 0 && task.Launched && baseTakenBack && !_state.PendingFlights.Any(p => p.Id == task.PendingId))
                    up = _state.Flights.FirstOrDefault(f => f.SquadronId == task.SquadronId && f.CarrierHullId == 0 && f.Name == task.Callsign);
                if (task.MoverId != 0 || up != null)
                {
                    if (!baseTakenBack)
                        continue;
                    if (up != null && !up.Returning)
                    {
                        context.Air.ReturnToBase(up, RecalledReason, quiet: true);
                        Count(node);
                    }
                    Drop(task);
                    continue;
                }
                if (task.Launched)
                {
                    if (!(_state.PendingFlights.FirstOrDefault(p => p.Id == task.PendingId) is PendingFlight arming))
                        continue;
                    context.Air.Cancel(arming);
                    if (baseTakenBack)
                        Count(node);
                }
                Drop(task);
            }
            foreach (KeyValuePair<CommandNode, int> taken in recalled.OrderBy(r => r.Key.Id))
            {
                BaseDefinition b = _state.Base(taken.Key.BaseId);
                _state.Tell(_state.PlayerSideId, RecalledLine(b?.name ?? taken.Key.Commander, taken.Value), MessageKind.Air, MessageLevel.Notice,
                    b != null ? _state.Position(b) : (GeoPoint?)null);
            }
            return recalled;
        }

        // ((1.0.3, A2) The reason a recalled flight flies home with, and the one line a base: "Andersen AFB: 3 of its commander's flights recalled.")
        internal const string RecalledReason = "recalled";

        internal static string RecalledLine(string baseName, int flights) => $"{baseName}: {flights} of its commander's flights recalled.";

        // The player's groups at sea (not convoys): those the bases support and whose threats count.
        private List<TaskForce> OurGroupsAtSea() =>
            _state.TaskForces.Where(t => _state.IsPlayerSide(t.SideId) && t.AtSea && t.Convoy == null && t.Ships.Count > 0).ToList();

        // A flight one of the commanders flies that the player has given a mission of his own (AIR OPS, the MISSION panel): his now, its task
        // dropped (CommandTree.Detach does the same for the map's orders). A base strike's mission is its commander's own (Missions.StrikeBase); ((Rework G10) a strike on the rail's too.)
        private void TakenOver(SideAiState ai, CommandTree tree)
        {
            foreach (AirMissionTask task in ai.Tasks.OfType<AirMissionTask>().Where(t => t.MoverId != 0).ToList())
                if (_state.Flights.FirstOrDefault(f => f.Id == task.MoverId) is Flight flight && flight.Mission != null && flight.Mission.Kind != MissionKind.StrikeBase && flight.Mission.Kind != MissionKind.StrikeRail)
                    tree.Detach(_state, flight.Id);
        }

        // The view of one source: its own aircraft only (Launch picks among a view's squadrons), the side's knowledge as it is.
        // ((Audit M12) Made once per source and view: no squadron changes field or joins an airlift within a round.)
        private SideView ViewOf(SideView view, AirSource source)
        {
            if (source.Scoped != null && ReferenceEquals(source.ScopedFrom, view))
                return source.Scoped;
            source.ScopedFrom = view;
            return source.Scoped = new SideView
            {
                SideId = view.SideId, Now = view.Now, FogOfWar = view.FogOfWar, Own = view.Own, InPort = view.InPort, Bases = view.Bases, Enemies = view.Enemies,
                // ((1.0.5, A1) A truth view's fog companion with it: the bases' holdings as seen.)
                Seen = view.Seen,
                // ((Rework G10) Not one on a land front: it is the player's, flying by itself. ((1.0.1 frontSupport)
                // Only the aircraft it flies are held: the squadron stays, Commander.Untaken leaving those out, Sim/FrontSupports.Reserved.)
                // ((1.0.3, A6: fly home only) Nor, in Career, the player's own aircraft landed at this field from his
                // post (Sim/Career.Away): this field's command, his only to fly home, never its commander's to fly.)
                Squadrons = view.Squadrons.Where(s => s.BaseId == source.Base?.id && s.AirliftOf == null && !Career.Away(_state, s)).ToList(),
            }.InPortOf(view);
        }

        // Flies a mission from one source (Commander.Launch's rules: its radius, a pair at least for fighters, four for a standing patrol, as many
        // as its stocks arm), a base's through Launch itself, a carrier's off her deck (FlyDeck).
        private bool Fly(SideView view, SideAiState ai, AirSource source, AirRole role, GeoPoint point, int count, AirMission mission, int targetId, bool standing = false,
                         Func<LoadoutSpec, bool> fits = null, string baseId = null, int least = 0, Func<GeoPoint, LoadoutSpec, GeoPoint> launchFrom = null, bool probe = false)
        {
            bool flown = source.Hull != null
                ? FlyDeck(ai, source, role, point, count, mission, targetId, standing, fits, baseId, least, launchFrom, probe)
                : Launch(ViewOf(view, source), ai, role, point, count, mission, targetId, standing, fits, baseId, least, launchFrom, probe);
            return flown;
        }

        // Launch off a carrier's deck (as Launch for a field): a type of her wing with a loadout for the role her magazine holds the stores of,
        // the point within a third of its range off her deck (CarrierAir.DeckRangeNm), as many as are launchable and not taken by a mission not
        // yet armed, the deck cycle has places for and her magazine arms; never a tanker. A field's refusal key by the hull, negative.
        private bool FlyDeck(SideAiState ai, AirSource source, AirRole role, GeoPoint point, int count, AirMission mission, int targetId, bool standing,
                             Func<LoadoutSpec, bool> fits, string baseId, int least, Func<GeoPoint, LoadoutSpec, GeoPoint> launchFrom, bool probe)
        {
            Hull hull = source.Hull;
            if (_deck == null || _deck.LaunchRefused(hull) != null
                || ai.AirRefused.TryGetValue(RefusedKey(-hull.Id, mission), out DateTime refused) && (_state.Now - refused).TotalHours < AirRefusedHours)
                return false;
            ShipSpec deck = _catalog.Ship(hull.UnitIni);
            bool fighters = role == AirRole.AirSuperiority;
            int fewest = Math.Max(least, standing ? 4 : fighters ? 2 : 1);
            List<AirMissionTask> waiting = ai.Tasks.OfType<AirMissionTask>().Where(t => !t.Launched && t.CarrierHullId == hull.Id).ToList();
            int places = _deck.CycleLeft(hull) - waiting.Sum(t => t.Count);
            // ((Rework G10) Not a type of hers on a land front: its launch would be refused, the turn lost. ((1.0.1 frontSupport) Only
            // the aircraft the front flies: the rest of her type launch, Sim/FrontSupports.Reserved.)
            foreach (CarrierAir.DeckType type in _deck.Wing(hull).Where(w => w.Flies && w.Launchable > FrontSupports.Reserved(_state, hull, w.Type)).OrderBy(w => w.Type, StringComparer.Ordinal))
            {
                if (Sim.Tankers.IsTanker(_state.Definition, type.Type))
                    continue;
                AircraftSpec spec = _catalog.Aircraft(type.Type);
                // ((1.0.1 loadouts) Only those in service by the campaign's date, as AIR OPS lists them.)
                List<LoadoutSpec> loadouts = CarrierAir.Loadouts(_catalog, type.Type, deck, _state.Now.Year).Where(l => CarrierAir.StoresMissing(_catalog, deck, hull, l).Count == 0).ToList();
                // ((1.0.1 d2-loadouts) An anti-ship one the longest-reaching: AirRoles.Pick; (among those whose radius reaches
                // the mission's point, the test below.)
                bool Reaches(LoadoutSpec l) => GeoPoint.DistanceNm(source.At, launchFrom == null ? point : launchFrom(source.At, l)) <= _deck.DeckRangeNm(hull, type.Type, l) / 3;
                LoadoutSpec loadout = AirRoles.Pick(loadouts, role, _catalog, role == AirRole.AntiShip ? l => (fits == null || fits(l)) && Reaches(l) : fits);
                if (loadout == null && role == AirRole.Recon && spec.Roles.Any(r => r.Equals("MPA", StringComparison.OrdinalIgnoreCase)))
                    loadout = loadouts.FirstOrDefault();
                if (loadout == null)
                    continue;
                int free = type.Launchable - waiting.Where(t => t.UnitIni == type.Type).Sum(t => t.Count) - FrontSupports.Reserved(_state, hull, type.Type);
                GeoPoint aim = launchFrom == null ? point : launchFrom(source.At, loadout);
                if (free < fewest || GeoPoint.DistanceNm(source.At, aim) > _deck.DeckRangeNm(hull, type.Type, loadout) / 3)
                    continue;
                int arms = 0;
                for (int n = Math.Min(Math.Min(count, free), places); n >= 1 && arms == 0; n--)
                    if (CarrierWings.CanArmAircraft(_catalog, deck, hull, loadout, n, out _))
                        arms = n;
                if (arms < Math.Min(fewest, count))
                    continue;
                if (probe)
                    return true;
                var taken = new HashSet<string>(ai.Tasks.OfType<AirMissionTask>().Where(t => t.MoverId == 0).Select(t => t.Callsign));
                Assign(ai, new AirMissionTask
                {
                    Mission = mission, CarrierHullId = hull.Id, UnitIni = type.Type, LoadoutName = loadout.Name,
                    Callsign = Callsigns.Available(_state, source.Group.SideId, taken.Count + 1).FirstOrDefault(c => !taken.Contains(c)) ?? $"Flight {_state.NextId()}",
                    Count = arms, TargetId = targetId, Point = point, Standing = standing, BaseId = baseId,
                });
                return true;
            }
            return false;
        }

        // The commanders' missions flown from one source (its squadrons' or her deck's).
        private List<AirMissionTask> MissionsOf(SideAiState ai, AirSource source) =>
            ai.Tasks.OfType<AirMissionTask>().Where(t => source.Hull != null ? t.CarrierHullId == source.Hull.Id
                                                          : t.CarrierHullId == 0 && _state.Squadron(t.SquadronId)?.BaseId == source.Base.id).ToList();

        // Up and not turning home, or still arming.
        private bool OnStation(AirMissionTask t) => t.MoverId == 0 || _state.Flights.FirstOrDefault(f => f.Id == t.MoverId) is Flight f && !f.Returning;

        // What it is doing, for the Command tab (the latest of its round's actions).
        // ((1.0.5, A4) A carrier keeping clear (AI/AlliedCapital.KeepClear) keeps that reason first: "keeping clear of the air base at Knevichi;
        // Kitty Hawk's air wing: ...".)
        private void Doing(AirSource source, string what)
        {
            string doing = source.Hull != null ? $"{source.Name}'s air wing: {what}" : what;
            if (source.Hull != null && source.Group != null && _state.Command?.Memory?.TaskOf(source.Group.Id) is CommandMoveTask { KeepingClear: true } clear)
                doing = $"{clear.Why}; {doing}";
            source.Node.Doing = doing;
        }

        // --- Fighters --------------------------------------------------------------------------------------------------

        // A fighter type: one with an air-to-air loadout (AirRoles: missiles aboard), not an early-warning, patrol or large aircraft (a bomber).
        private bool FighterType(string unitIni) =>
            _catalog.Aircraft(unitIni) is AircraftSpec spec && !CarrierAir.IsAew(spec) && !spec.Large && !spec.Roles.Any(r => r.Equals("MPA", StringComparison.OrdinalIgnoreCase))
            && spec.Loadouts.Any(l => AirRoles.For(l, AirRole.AirSuperiority, _catalog));

        // Its fighters: ready on the ground (or launchable off her deck) and those up on its CAP (`ready`), or all it has, whatever they are
        // doing (`all`: a base's squadrons' airframes, a carrier's wing aboard and aloft).
        internal (int Ready, int All) Fighters(SideAiState ai, AirSource source)
        {
            int capUp = MissionsOf(ai, source).Where(t => t.Standing && t.MoverId != 0 && OnStation(t))
                .Sum(t => _state.Flights.FirstOrDefault(f => f.Id == t.MoverId)?.Airframes.Count ?? 0);
            if (source.Hull != null)
            {
                if (_deck == null)
                    return (0, 0);
                List<CarrierAir.DeckType> wing = _deck.Wing(source.Hull).Where(w => w.Flies && FighterType(w.Type)).ToList();
                return (wing.Sum(w => w.Launchable) + capUp, wing.Sum(w => w.Aboard + w.Aloft));
            }
            List<Airframe> frames = _state.Squadrons.Where(s => _state.IsPlayerSide(s.SideId) && s.BaseId == source.Base.id && s.AirliftOf == null)
                .SelectMany(s => s.Airframes).Where(a => FighterType(a.UnitIni)).ToList();
            return (frames.Count(a => a.Status == AirframeStatus.Ready) + capUp, frames.Count);
        }

        // The standing CAP it keeps up: none under CapLeastFighters fighters, a pair, two with an air threat known within CapThreatNm;
        // a pair for every FightersPerPair (never more than half its fighters up). Short of them, more launched (as the side AI's
        // StandingPatrols: a squadron with a pair more ready than it sends) at its stations not lost on lately.
        private void Caps(SideView view, SideAiState ai, AirSource source)
        {
            int fighters = Fighters(ai, source).Ready;
            // ((Rework F4) A missile adherent keeps a pair fewer, a flight deck manager one more: AI/CommanderTraits.)
            int wanted = CommanderTraits.CapPairs(_state, source.Node, CapPairs(fighters, AirThreat(view, source.At, nm: CapThreatNm)), fighters);
            List<AirMissionTask> up = MissionsOf(ai, source).Where(t => t.Standing && OnStation(t)).ToList();
            var taken = up.Select(t => t.Point).ToList();
            // ((1.0.1 package 7: a third of the missions) Launched and relieved only inside its window of the day: AirPace.PatrolHour.)
            if (up.Count < wanted && !AirPace.PatrolHour(_state, view.SideId, source.Name, _state.Now))
                return;
            for (int pair = up.Count; pair < wanted; pair++)
            {
                if (source.Hull != null)
                {
                    if (!Fly(view, ai, source, AirRole.AirSuperiority, source.Group.Position, 2, AirMission.Cover, source.Group.Id, standing: true))
                        return;
                    Doing(source, "combat air patrol over its group");
                    continue;
                }
                GeoPoint? station = CapStation(view, ai, source, taken);
                if (station == null || !Fly(view, ai, source, AirRole.AirSuperiority, station.Value, 2, AirMission.Cap, 0, standing: true))
                    return;
                taken.Add(station.Value);
                Doing(source, "combat air patrol up");
            }
        }

        // The pairs wanted of `fighters` ready: see Caps.
        public static int CapPairs(int fighters, bool threat) =>
            fighters < CapLeastFighters ? 0 : Math.Min(threat ? MaxCapPairs : 1, fighters / FightersPerPair);

        // A base's next CAP station: CapForwardNm out towards the nearest enemy base, then towards the nearest known air threat (else abeam),
        // then the other beam, each at least CapForwardNm / 2 from those taken and none lost on lately (Costly, the side AI's rule); else, pulled
        // back, over its field (PullBackNm); null when that was lost on too.
        private GeoPoint? CapStation(SideView view, SideAiState ai, AirSource source, List<GeoPoint> taken)
        {
            GeoPoint at = source.At;
            List<GeoPoint> enemy = _state.Definition.bases.Where(b => _state.OwnerOf(b.id) is string o && o != view.SideId).Select(At).ToList();
            double bearing = enemy.Count == 0 ? 0 : GeoPoint.BearingDeg(at, enemy.OrderBy(e => GeoPoint.DistanceNm(at, e)).First());
            KnownEnemy threat = view.Enemies.Where(e => e.Kind == ContactKind.Air && (view.Now - e.Seen).TotalHours <= CoverThreatHours).OrderBy(e => GeoPoint.DistanceNm(e.Position, at)).FirstOrDefault();
            bool Free(GeoPoint p) => !taken.Any(t => GeoPoint.DistanceNm(t, p) < CapForwardNm / 2);
            foreach (GeoPoint point in new[]
                     {
                         GeoPoint.Offset(at, bearing, CapForwardNm),
                         GeoPoint.Offset(at, threat != null ? GeoPoint.BearingDeg(at, threat.Position) : bearing + 90, CapForwardNm),
                         GeoPoint.Offset(at, bearing - 90, CapForwardNm),
                     })
                if (Free(point) && !Costly(ai, point))
                    return point;
            return Free(at) && !Costly(ai, at, PullBackNm) ? at : (GeoPoint?)null;
        }

        // (Interceptions within 250 nm of the base or a supported group, two sightings, up to 4 fighters, across sector borders.) Every
        // planning round and, between them, every ReactEveryMinutes (CampaignAI.UpdateCommand): see the class's comment.
        public void CommandReact(SideView view, SideAiState ai, CommandTree tree, AiContext context)
        {
            _deck = context?.Air?.Deck ?? _deck;
            ai.NextReact = _state.Now.AddMinutes(ReactEveryMinutes);
            List<AirSource> sources = Sources(view, tree);
            // ((1.0.5, A1) Raids met as they come, on the picture its commanders plan on: AirView; in a round, the round's truth view, between
            // rounds the enemy's flights alone on the truth.)
            view = AirView(view, sources, flightsOnly: true);
            List<KnownEnemy> raids = view.Enemies.Where(e => e.Kind == ContactKind.Air && (view.Now - e.Seen).TotalHours <= AirMissionTask.InterceptLostHours).ToList();
            foreach (int gone in ai.RaidSeen.Keys.Where(id => raids.All(r => r.MoverId != id)).ToList())
            {
                ai.RaidSeen.Remove(gone);
                ai.RaidClosing.Remove(gone);
            }
            ai.RaidsTold.RemoveWhere(id => !_state.Flights.Any(f => f.Id == id));
            ai.RaidsUnmetTold.RemoveWhere(id => !_state.Flights.Any(f => f.Id == id));
            if (sources.Count == 0)
                return;
            List<GeoPoint> guarded = sources.Select(s => s.At).Concat(OurGroupsAtSea().Select(t => t.Position)).ToList();
            foreach (KnownEnemy raid in raids)
            {
                bool closing = Closing(ai, raid, guarded);
                // ((Rework F4, traits.json "fighter_director") 50 nm farther out when one of its commanders directs fighters.)
                double reach = InterceptAirNm + sources.Max(s => CommanderTraits.InterceptExtraNm(_state, s.Node));
                if (_state.AlertRaidsMet.Contains(raid.MoverId)
                    || ai.Tasks.OfType<AirMissionTask>().Any(t => t.Mission == AirMission.Intercept && t.TargetId == raid.MoverId)
                    || _state.AlertSorties.Any(s => s.TargetId == raid.MoverId))
                    continue;
                // ((1.0.5, B1: met in strength) A raid on one of these bases: met at first sight, in strength, told.)
                if (RaidOnBase(raid, sources, guarded, closing, reach) is AirSource attacked)
                {
                    MeetRaidOnBase(view, ai, sources, raid, attacked);
                    continue;
                }
                if (!closing || guarded.Min(p => GeoPoint.DistanceNm(p, raid.Position)) > reach)
                    continue;
                int count = Math.Max(2, Math.Min(raid.Count, MaxInterceptors));
                foreach (AirSource source in sources.OrderBy(s => GeoPoint.DistanceNm(s.At, raid.Position)))
                    if (Fly(view, ai, source, AirRole.AirSuperiority, raid.Position, count, AirMission.Intercept, raid.MoverId))
                    {
                        Doing(source, "intercepting a raid");
                        // ((F2a) Met: the player's alert lines leave it to this interception, AlertLines.Look.)
                        _state.AlertRaidsMet.Add(raid.MoverId);
                        break;
                    }
            }
        }

        // ((1.0.5, B1: a raid seen within 250 nm of a base is met at first sight, by as many fighters as
        // the raid has aircraft, from every allied field and carrier whose fighters reach it, nearest first) The base of these sources a raid is
        // on, within `reach` (InterceptAirNm, the fighter director's 50 nm with it) of it: the one its strike flies at (a base strike's target, as
        // BaseStrikes.WarnRaids reads it: known at first sight), else, once seen closing (Closing: two sweeps), the base it is closing on when that
        // is the nearest of what the commanders guard. Null: no base's (one closing on a group at sea keeps the rule before it).
        private AirSource RaidOnBase(KnownEnemy raid, List<AirSource> sources, List<GeoPoint> guarded, bool closing, double reach)
        {
            AirSource attacked = null;
            Flight flight = _state.Flights.FirstOrDefault(f => f.Id == raid.MoverId);
            if (flight != null && flight.Mission?.Kind == MissionKind.StrikeBase && !flight.Returning)
            {
                attacked = sources.FirstOrDefault(s => s.Base != null && s.Base.id == flight.Mission.BaseId);
                // ((B1) A base of theirs that is no source now (its post vacant, or its node lost) is met by its
                // neighbours all the same, named as the base attacked; it flies nothing itself (not a source).)
                CommandTree tree = _state.Command;
                if (attacked == null && tree != null && _state.Base(flight.Mission.BaseId) is BaseDefinition b && _state.IsPlayerSide(_state.OwnerOf(b.id))
                    && tree.NodeOfBase(b.id) is CommandNode node && tree.Automatic(node) && (node.Lost || Commanders.Vacant(_state, node)))
                    attacked = new AirSource { Node = node, Base = b, At = _state.Position(b), Name = b.name };
            }
            // (A strike at a base the player runs himself is no raid on the field it passes near.)
            else if (closing)
            {
                double nearest = guarded.Min(p => GeoPoint.DistanceNm(p, raid.Position));
                attacked = sources.Where(s => s.Base != null && GeoPoint.DistanceNm(s.At, raid.Position) <= nearest + 1e-6).OrderBy(s => s.Node.Id).FirstOrDefault();
            }
            return attacked != null && GeoPoint.DistanceNm(attacked.At, raid.Position) <= reach ? attacked : null;
        }

        // ((1.0.5, B1) A raid on `attacked` met in strength: as many fighters as it has aircraft (its count as the commanders know it; a pair at
        // least, as every interception), from each source in turn, nearest the raid first, until that many are sent or the sources are used up;
        // each source's own rules as for any interception (Fly: its fighters ready and not taken, its reach, its stocks above his reserve, its
        // deck), one interception a source (its best-placed squadron, or her deck), no MaxInterceptors. Then a line to him, wherever the base: who went
        // and how many (once a raid, RaidsTold), or why nobody could (once, RaidsUnmetTold, and never after a scramble line); a raid his side does not see (BaseStrikes.RaidSeen, as the raid notice)
        // with no number and no position (the base's own): "Kadena AB scrambles fighters on an intelligence report of a raid on Kadena AB.")
        private void MeetRaidOnBase(SideView view, SideAiState ai, List<AirSource> sources, KnownEnemy raid, AirSource attacked)
        {
            int Sent() => ai.Tasks.OfType<AirMissionTask>().Where(t => t.Mission == AirMission.Intercept && t.TargetId == raid.MoverId).Sum(t => t.Count);
            var went = new List<AirSource>();
            foreach (AirSource source in sources.OrderBy(s => GeoPoint.DistanceNm(s.At, raid.Position)).ThenBy(s => s.Node.Id))
            {
                int sent = Sent();
                if (sent >= raid.Count)
                    break;
                if (!Fly(view, ai, source, AirRole.AirSuperiority, raid.Position, Math.Max(2, raid.Count - sent), AirMission.Intercept, raid.MoverId))
                    continue;
                went.Add(source);
                Doing(source, "intercepting a raid");
            }
            if (went.Count > 0)
                // ((F2a) Met: the player's alert lines leave it to this interception, AlertLines.Look.)
                _state.AlertRaidsMet.Add(raid.MoverId);
            // ((B1) At most two lines a raid: "no fighters" once, then the scramble line once if fighters go at it later.)
            if (went.Count > 0 ? !ai.RaidsTold.Add(raid.MoverId) : ai.RaidsTold.Contains(raid.MoverId) || !ai.RaidsUnmetTold.Add(raid.MoverId))
                return;
            bool seen = BaseStrikes.RaidSeen(_state, _state.PlayerSideId, raid.MoverId, out _);
            string text;
            if (went.Count == 0)
                text = seen ? $"{attacked.Name}: no fighters to meet the raid ({NoFightersWhy(view, ai, sources, raid.Position)})."
                    : $"{attacked.Name}: no fighters to meet a raid reported by intelligence ({NoFightersWhy(view, ai, sources, raid.Position)}).";
            else
            {
                List<string> names = went.Select(s => s.Name).Distinct().ToList();
                string who = names.Count == 1 ? names[0] : $"{string.Join(", ", names.Take(names.Count - 1))} and {names.Last()}";
                string scramble = names.Count == 1 ? "scrambles" : "scramble";
                text = seen ? $"{who} {scramble} {Sent()} fighters at the raid on {attacked.Name}."
                    : $"{who} {scramble} fighters on an intelligence report of a raid on {attacked.Name}.";
            }
            _state.Tell(_state.PlayerSideId, text, MessageKind.Air, MessageLevel.Routine, seen ? raid.Position : attacked.At);
        }

        // ((1.0.5, B1) Why none of the sources' fighters went at a raid at `at`, in plain words for MeetRaidOnBase's line, read from what stops
        // Fly at the nearest source whose fighters reach it: "runway out", "field closed by the weather", "all already in the air", "none ready",
        // "out of jet fuel", "out of air-to-air weapons"; "none in reach" when no source's do. Reads the state, changes nothing;
        // "none ready" also stands for the causes it does not name (a field that refused lately, a full deck, the lessons' grounding), only
        // when no source in reach names one.)
        internal const string NoneInReach = "none in reach", NoneReady = "none ready", AllUp = "all already in the air", NoJetFuel = "out of jet fuel",
                              NoAirToAir = "out of air-to-air weapons", RunwayOut = "runway out", FieldClosed = "field closed by the weather";

        private string NoFightersWhy(SideView view, SideAiState ai, List<AirSource> sources, GeoPoint at)
        {
            // ((B1) A source in reach none of these name a cause for (fighters ready, armed, fuelled, yet Fly
            // refused: a field that refused lately, a full deck, the lessons) is passed over for the next one's named cause; "none ready" only
            // when none names one.)
            bool reached = false;
            foreach (AirSource source in sources.OrderBy(s => GeoPoint.DistanceNm(s.At, at)).ThenBy(s => s.Node.Id))
            {
                double nm = GeoPoint.DistanceNm(source.At, at);
                if (source.Hull != null)
                {
                    if (_deck == null)
                        continue;
                    ShipSpec deck = _catalog.Ship(source.Hull.UnitIni);
                    var types = _deck.Wing(source.Hull).Where(w => w.Flies && FighterType(w.Type))
                        .Select(w => (Row: w, Loadout: AirRoles.Pick(CarrierAir.Loadouts(_catalog, w.Type, deck, _state.Now.Year), AirRole.AirSuperiority, _catalog, null)))
                        .Where(x => x.Loadout != null && nm <= _deck.DeckRangeNm(source.Hull, x.Row.Type, x.Loadout) / 3).ToList();
                    if (types.Count == 0)
                        continue;
                    if (types.Sum(x => x.Row.Launchable) < 2)
                        return types.Any(x => x.Row.Aloft > 0) ? AllUp : NoneReady;
                    if (types.Any(x => CarrierWings.CanArmAircraft(_catalog, deck, source.Hull, x.Loadout, 2, out _)))
                    {
                        reached = true;
                        continue;
                    }
                    return NoAirToAir;
                }
                var reaching = new List<(Squadron Squadron, string Unit, LoadoutSpec Loadout)>();
                foreach (Squadron squadron in ViewOf(view, source).Squadrons)
                    foreach (string unit in squadron.Airframes.Select(a => a.UnitIni).Distinct().Where(FighterType))
                        if (_catalog.Aircraft(unit) is AircraftSpec spec && AirRoles.Pick(spec.LoadoutsIn(_state.Now.Year), AirRole.AirSuperiority, _catalog, null) is LoadoutSpec loadout
                            && nm <= spec.RangeNm(loadout) / 3)
                            reaching.Add((squadron, unit, loadout));
                if (reaching.Count == 0)
                    continue;
                if (BaseStrikes.Grounded(_state, source.Base.id))
                    return BaseStrikes.RunwayOut(_state, source.Base.id) ? RunwayOut : FieldClosed;
                if (reaching.Sum(x => Math.Max(0, Untaken(ai, x.Squadron, x.Unit))) < 2)
                {
                    var ids = new HashSet<int>(reaching.Select(x => x.Squadron.Id));
                    return _state.Flights.Any(f => ids.Contains(f.SquadronId) && f.CarrierHullId == 0) || _state.PendingFlights.Any(p => ids.Contains(p.SquadronId)) ? AllUp : NoneReady;
                }
                BaseStock stock = StockFor(source.Base.id);
                if (reaching.Any(x => Logistics.CanArm(stock, _catalog, x.Loadout, 2) >= 2))
                {
                    reached = true;
                    continue;
                }
                return reaching.Any(x => stock.JetFuelT < 2 * x.Loadout.FuelKg / 1000) ? NoJetFuel : NoAirToAir;
            }
            return reached ? NoneReady : NoneInReach;
        }

        // --- Strikes ---------------------------------------------------------------------------------------------------

        // (A base's defaults: surface groups, bases, convoys, submarines; a carrier's her task force's, PlayerCommand.Ranked.)
        public static List<CommandPriority> BasePriorities() =>
            new List<CommandPriority> { CommandPriority.Surface, CommandPriority.Bases, CommandPriority.Lanes, CommandPriority.Submarines };

        private List<CommandPriority> RankedFor(AirSource source) =>
            source.Hull != null ? Ranked(_state, _catalog, source.Node, source.Group)
            : source.Node.Steering.Priorities is List<CommandPriority> own && own.Count > 0 ? own : BasePriorities();

        // Whether an enemy group threatens what the commanders guard: within ThreatNm of the source or of any group of ours at sea.
        private bool Threatens(KnownEnemy e, AirSource source, List<TaskForce> ours) =>
            GeoPoint.DistanceNm(e.Position, source.At) <= ThreatNm || ours.Any(t => GeoPoint.DistanceNm(t.Position, e.Position) <= ThreatNm);

        // ((1.0.5, B4: strike what closes on the base: a group that is closing on it is struck from
        // as far as its aircraft reach; coming at it means its route passes the base) A field's commander
        // (a land base; a carrier has A4's stand-off), on Hold or Defend, takes an enemy warship group (on the surface, not a convoy, not all
        // submarines) its strike aircraft reach (Reach, AntiShip) as coming at the field when the nearest point of its remaining planned route
        // (from where it is through its Route's points: the commanders read its real orders, as they read its position, A1) lies within
        // ThreatNm (300 nm) of the field; a group with no route by where it is. Such a group is a threat to the field, struck by the strike
        // rules as any threat (Strike). Nothing new on Attack, which strikes any group in reach already. Nothing saved. ComingStrikes: the
        // rule, for the tests.
        internal static bool ComingStrikes = true;

        // ((B4) For the tests' measurement only: each strike on a group flown by a commander (when, the field's id or null for a carrier, the
        // target, its distance, whether as coming at the field). Null: nothing kept.)
        internal static List<(DateTime At, string BaseId, int TargetId, double Nm, bool Coming)> FieldStrikes;
        // ((B4) Likewise each group a field's look found coming at it.)
        internal static List<(DateTime At, string BaseId, int TargetId, double Nm)> FieldComing;

        // ((1.0.5, B4: why no allied field strikes a ship group) For the tests' diagnostic only, never set in the
        // game: at each field's strike look, for each enemy warship group within its anti-ship reach or ThreatNm, the first thing that stops
        // a strike at it (WhyNoStrikes): (when, field id, group id, nm, cause). Null: nothing worked out.)
        internal static Action<DateTime, string, int, double, string> StrikeWhy;

        // Strike's own gates in its order (weather, fresh, worth, stance and threat, respite, a strike already at it), then the raid's launch
        // (LaunchWhy: a-d) and, for a group no spotter holds, the spotter's (SpotWhy). Reads only.
        private void WhyNoStrikes(SideView view, SideAiState ai, AirSource source, List<TaskForce> ours, Stance stance, HashSet<int> closing,
                                  Dictionary<int, BaseDefinition> landings, bool grounded)
        {
            if (source.Base == null)
                return;
            double reach = Reach(view, source, AirRole.AntiShip);
            bool airDay = AirPace.Day(_state, view.SideId, "raids:" + source.Name, _state.Now);
            foreach (KnownEnemy e in view.Enemies.Where(e => e.Kind == ContactKind.Surface))
            {
                if (!(_state.Mover(e.MoverId) is TaskForce group) || group.Convoy != null || group.Ships.Count == 0 || group.Ships.All(h => _catalog.IsSubmarine(h.UnitIni)))
                    continue;
                double nm = GeoPoint.DistanceNm(source.At, e.Position);
                if (nm > Math.Max(reach, ThreatNm))
                    continue;
                bool landing = landings.ContainsKey(e.MoverId), closes = closing.Contains(e.MoverId), converge = ConvergeRaidDue(ai, e.MoverId) != null;
                bool convoy = KnownConvoy(e), oldThreat = !convoy && Threatens(e, source, ours), threat = landing || closes || oldThreat;
                string why;
                if (grounded)
                    why = "weather";
                else if (!Fresh(view, e))
                    why = "not fresh";
                else if (!Worth(e))
                    why = "not worth a strike";
                else if (stance == Stance.Defend && !landing && !closes)
                    why = "e: stance Defend";
                else if (!landing && !converge && stance == Stance.Hold && !threat)
                    why = "e: stance Hold, not a threat";
                else if (!landing && !converge && !threat && !airDay)
                    why = "e: not a threat, not an air day";
                else if (!landing && ai.Struck.TryGetValue(e.MoverId, out DateTime last) && (_state.Now - last).TotalHours < StrikeRespiteHours)
                    why = "f: 24 h respite";
                else if (ai.Tasks.OfType<AirMissionTask>().Any(t => t.Mission == AirMission.Strike && t.TargetId == e.MoverId))
                    why = "a strike already at it";
                else
                {
                    string raid = LaunchWhy(view, ai, source, AirRole.AntiShip, AirMission.Strike, e.Position, RaidSize(e), StrikeLeast);
                    why = e.Spotted ? raid ?? "h: passed"
                        : raid != null ? $"g: not spotted; the raid could not follow ({raid})"
                        : $"g: not spotted; {SpotWhy(view, ai, source, e)}";
                    if (why.StartsWith("h") && closes && !oldThreat && !landing)
                        why = "h: passed (let through by rule 1)";
                }
                if (why.StartsWith("e: stance Hold") || why.StartsWith("e: stance Defend"))
                    why += closes ? " (rule 1 would pass)" : "";
                StrikeWhy(_state.Now, source.Base.id, e.MoverId, nm, why);
            }
        }

        // Launch's test for one field and role, its order (the field's anti-ship types and reach first, being facts), the first failing as
        // "a: ...", "b: ...", "d: ...", "c: ..."; null: it could fly.
        private string LaunchWhy(SideView view, SideAiState ai, AirSource source, AirRole role, AirMission mission, GeoPoint point, int count, int least)
        {
            if (BaseStrikes.Grounded(_state, source.Base.id))
                return "d: runway out";
            List<Squadron> squadrons = ViewOf(view, source).Squadrons.Where(s => _state.OwnerOf(s.BaseId) == view.SideId).ToList();
            double nm = GeoPoint.DistanceNm(source.At, point);
            bool Fits(AircraftSpec spec, LoadoutSpec l) => AirRoles.For(l, role, _catalog) || role == AirRole.Recon && spec.Roles.Any(r => r.Equals("MPA", StringComparison.OrdinalIgnoreCase));
            var capable = squadrons.Where(s => s.Airframes.Select(a => a.UnitIni).Distinct().Where(u => !Sim.Tankers.IsTanker(_state.Definition, u))
                                                 .Any(u => _catalog.Aircraft(u) is AircraftSpec spec && spec.LoadoutsIn(_state.Now.Year).Any(l => Fits(spec, l)))).ToList();
            if (capable.Count == 0)
                return role == AirRole.Recon ? "no recon or patrol squadron" : "a: no anti-ship loadout";
            bool Reaches(Squadron s) => s.Airframes.Select(a => a.UnitIni).Distinct().Any(u => _catalog.Aircraft(u) is AircraftSpec spec
                                                                                               && spec.LoadoutsIn(_state.Now.Year).Any(l => Fits(spec, l) && nm <= spec.RangeNm(l) / 3));
            var reaching = capable.Where(Reaches).ToList();
            if (reaching.Count == 0)
                return $"b: out of reach ({nm:0} nm)";
            bool fighters = role == AirRole.AirSuperiority;
            int fewest = Math.Max(least, fighters ? 2 : 1);
            var free = reaching.Where(s => !(ai.AirRefused.TryGetValue(RefusedKey(s.Id, mission), out DateTime when) && (_state.Now - when).TotalHours < AirRefusedHours)).ToList();
            if (free.Count == 0)
                return "d: refused lately";
            var idle = free.Where(s => fighters || Rested(ai, s) && !ai.Tasks.OfType<AirMissionTask>().Any(t => t.SquadronId == s.Id)).ToList();
            if (idle.Count == 0)
            {
                AirMissionTask busy = free.Select(s => ai.Tasks.OfType<AirMissionTask>().FirstOrDefault(t => t.SquadronId == s.Id)).FirstOrDefault(t => t != null);
                return busy != null ? $"d: busy ({busy.Mission})" : "d: resting";
            }
            var picks = idle.Select(s => (Squadron: s, Pick: LoadoutFor(s, role, null, (spec, l) => nm <= spec.RangeNm(l) / 3))).Where(x => x.Pick.Loadout != null).ToList();
            if (picks.Count == 0)
                return "d: no ready aircraft";
            if (mission == AirMission.Spot && !picks.Any(x => SpotterInTime(_catalog.Aircraft(x.Pick.Unit), nm)))
                return "SpotterInTime fails";
            var enough = picks.Where(x => Untaken(ai, x.Squadron, x.Pick.Unit) >= fewest).ToList();
            if (enough.Count == 0)
                return $"d: too few free aircraft (fewer than {fewest})";
            foreach (var x in enough)
            {
                LoadoutSpec loadout = _catalog.Aircraft(x.Pick.Unit).Loadout(x.Pick.Loadout);
                BaseStock stock = StockFor(x.Squadron.BaseId);
                if (Logistics.CanArm(stock, _catalog, loadout, Math.Min(count, Untaken(ai, x.Squadron, x.Pick.Unit))) >= Math.Min(fewest, count))
                    return null;
            }
            var first = enough[0];
            LoadoutSpec need = _catalog.Aircraft(first.Pick.Unit).Loadout(first.Pick.Loadout);
            BaseStock have = StockFor(first.Squadron.BaseId);
            var shortOf = SupplyClasses.ByClass(_catalog, need.Weapons, aircraft: true).Where(w => w.Value > 0 && have.AmmoOf(w.Key) < w.Value * Math.Min(fewest, count))
                .Select(w => $"{w.Key} {have.AmmoOf(w.Key)} of {w.Value * Math.Min(fewest, count)}").ToList();
            if (need.FuelKg > 0 && have.JetFuelT < need.FuelKg / 1000 * Math.Min(fewest, count))
                shortOf.Add($"jet fuel {have.JetFuelT:0.#} t");
            return $"c: short of {(shortOf.Count == 0 ? "stores" : string.Join(", ", shortOf))} above the reserve";
        }

        // SendSpotter's and Launch's tests for a spotter from this field at `enemy`; "a spotter can go" when all pass.
        private string SpotWhy(SideView view, SideAiState ai, AirSource source, KnownEnemy enemy)
        {
            var spotters = ai.Tasks.OfType<AirMissionTask>().Where(t => t.Mission == AirMission.Spot).ToList();
            if (spotters.Any(t => t.TargetId == enemy.MoverId))
                return "a spotter already on it";
            if (spotters.Count >= MaxSpotters)
                return "MaxSpotters";
            if ((view.Now - enemy.Seen).TotalHours > SpotterFreshHours)
                return "seen too long ago";
            return "spotter: " + (LaunchWhy(view, ai, source, AirRole.Recon, AirMission.Spot, enemy.Position, 1, 0) ?? "one can go");
        }

        private HashSet<int> ComingAtField(SideView view, AirSource source, Stance stance)
        {
            var coming = new HashSet<int>();
            if (source.Base == null || !ComingStrikes || stance == Stance.Attack)
                return coming;
            double reach = Reach(view, source, AirRole.AntiShip);
            foreach (KnownEnemy e in view.Enemies.Where(e => e.Kind == ContactKind.Surface))
            {
                double nm = GeoPoint.DistanceNm(e.Position, source.At);
                if (nm > reach || !(_state.Mover(e.MoverId) is TaskForce group) || group.Convoy != null || group.Ships.All(h => _catalog.IsSubmarine(h.UnitIni)))
                    continue;
                if (RouteNearestNm(group, e.Position, source.At) > ThreatNm)
                    continue;
                coming.Add(e.MoverId);
                FieldComing?.Add((_state.Now, source.Base.id, e.MoverId, nm));
            }
            return coming;
        }

        // ((B4) How near `at` a group's remaining route passes: from `from` (where the commanders place it) through its Route's points; with
        // no route, its distance from `from`.)
        private static double RouteNearestNm(TaskForce group, GeoPoint from, GeoPoint at)
        {
            double nearest = GeoPoint.DistanceNm(from, at);
            GeoPoint last = from;
            foreach (RoutePoint point in group.Route)
            {
                nearest = Math.Min(nearest, Cast.SegmentNm(at, last, point.Point));
                last = point.Point;
            }
            return nearest;
        }

        // (Strikes by stance: Defend none; Hold strikes enemy surface groups threatening the base or our groups within strike radius;
        // Attack also any enemy group in radius and enemy bases (Bases priority). 24 h per target, one strike a plan, sized to the target.)
        private void Strike(SideView view, SideAiState ai, AirSource source, List<TaskForce> ours)
        {
            // ((Rework F4) Its commander's stance (AI/CommanderTraits: an aggressive one's bolder), and none planned in a storm by a weather-wise
            // one.)
            Stance stance = CommanderTraits.StanceOf(_state, source.Node);
            // ((1.0.5, B4) The enemy groups coming at its field (ComingAtField).)
            HashSet<int> coming = ComingAtField(view, source, stance);
            bool grounded = CommanderTraits.Grounded(_state, source.Node, _weather, source.At);
            // ((1.0.5, B2: everything turns on it) An enemy landing on a base of his side within ThreatNm of it
            // (AlliedLandingDefence.LandingsOnUs): the first target, on any stance (Defend too, which strikes nothing else), with no respite nor
            // air day.)
            Dictionary<int, BaseDefinition> landings = LandingsOnUs(view);
            if (StrikeWhy != null)
                WhyNoStrikes(view, ai, source, ours, stance, coming, landings, grounded);
            if (grounded)
                return;
            if (stance == Stance.Defend && landings.Count == 0 && coming.Count == 0)
                return;
            List<CommandPriority> ranked = RankedFor(source);
            bool airDay = AirPace.Day(_state, view.SideId, "raids:" + source.Name, _state.Now);
            var targets = new List<(double Score, KnownEnemy Group, BaseDefinition Base, bool Landing)>();
            foreach (KnownEnemy e in view.Enemies.Where(e => e.Kind == ContactKind.Surface && Fresh(view, e) && Worth(e)))
            {
                bool landing = landings.ContainsKey(e.MoverId);
                // ((1.0.5, B4: strike what closes on the base, its route passing the base) A warship group
                // coming at this field, on Hold or Defend: a threat to it as far out as its strike aircraft reach (ComingAtField); on Defend the
                // only other target.)
                bool closes = coming.Contains(e.MoverId);
                if (stance == Stance.Defend && !landing && !closes)
                    continue;
                bool convoy = KnownConvoy(e), threat = landing || closes || !convoy && Threatens(e, source, ours);
                // ((1.0.5, A3: a timed air raid from bases and carriers in reach arrives with the contact, if the existing air rules
                // allow it) A converge's raid due on him (ConvergeRaidDue: its timing, AttackRaid's): first, on any stance but Defend and any day;
                // its respite, its spotter and its reach as every strike's.)
                bool converge = ConvergeRaidDue(ai, e.MoverId) != null;
                if (!landing && !converge && (stance == Stance.Hold && !threat
                    // ((1.0.1 package 7, "a third of the missions") A raid but at a threat only on its air days: AirPace.)
                    || !threat && !airDay)
                    // ((1.0.5: withdraws the player's way, keeps striking) A kept-safe carrier standing
                    // off this enemy (AlliedCapital.StandsOff) waits no respite on him; every other rule as before. ((B2) Nor any source on a
                    // landing.)
                    || !landing && ai.Struck.TryGetValue(e.MoverId, out DateTime last) && (_state.Now - last).TotalHours < StrikeRespiteHours
                       && !(source.Hull != null && StandsOff(ai, source.Node, source.Group, e))
                    // ((B2) A landing: struck by every source in reach, each with one strike of its own at it at a time; any other target one
                    // strike at a time, side-wide, as before.)
                    || ai.Tasks.OfType<AirMissionTask>().Any(t => t.Mission == AirMission.Strike && t.TargetId == e.MoverId && (!landing || StrikeOfItsOwn(t, source))))
                    continue;
                double nm = GeoPoint.DistanceNm(source.At, e.Position);
                // ((F2a) A threat to the base or our groups first, ThreatWeight, under Attack too.)
                targets.Add((converge ? double.MaxValue / 2 : CommandRules.Weight(ranked, convoy ? CommandPriority.Lanes : CommandPriority.Surface) * (threat ? ThreatWeight : 1) / (1 + nm / ThreatNm), e, null, landing));
            }
            if (stance == Stance.Attack)
                foreach (BaseDefinition b in _state.Definition.bases.Where(b => _state.OwnerOf(b.id) is string owner && owner != view.SideId))
                {
                    bool worth = b.kind == BaseKind.AirBase ? KnownAircraft(view, b) > 0 : KnownGroups(view, b) > 0;
                    if (!worth || ai.StruckBases.TryGetValue(b.id, out DateTime last) && (_state.Now - last).TotalHours < BaseStrikeRespiteHours || StrikeCostly(ai, b) || !airDay
                        || ai.Tasks.OfType<AirMissionTask>().Any(t => t.Mission == AirMission.StrikeBase && t.BaseId == b.id))
                        continue;
                    targets.Add((CommandRules.Weight(ranked, CommandPriority.Bases) / (1 + GeoPoint.DistanceNm(source.At, At(b)) / ThreatNm), null, b, false));
                }
            // ((Rework G9-5) A land strike on a base handed down to the fleet or sector it serves: first, whatever else there is; one every FleetStrikeHours at most, its ships'
            // among them: CommandHandedStrikes. A land site's waits for package P's AI strikes on them: ships' missiles only.)
            // ((B2) Not on Defend, as before: it flew nothing but a landing's strikes.)
            AdmiraltyOperation handed = HandedStrikeOn(source.Node, out CommandNode striker, out BaseDefinition ordered);
            if (stance == Stance.Defend)
                handed = null;
            if (handed != null && !ai.Tasks.OfType<AirMissionTask>().Any(t => t.Mission == AirMission.StrikeBase && t.BaseId == ordered.id))
                targets.Add((double.MaxValue, null, ordered, false));
            // ((B2) A landing before anything else, a handed strike and a converge's raid included.)
            foreach (var target in targets.OrderByDescending(t => t.Landing).ThenByDescending(t => t.Score).ThenBy(t => t.Group?.MoverId ?? 0).ThenBy(t => t.Base?.id, StringComparer.Ordinal))
                if (target.Group != null ? StrikeGroup(view, ai, source, target.Group, coming.Contains(target.Group.MoverId)) : StrikeBase(view, ai, source, target.Base))
                {
                    // ((1.0.5, A3) A converge's raid flown.)
                    if (target.Group != null && ConvergeRaidDue(ai, target.Group.MoverId) is TimedAttack raid)
                        raid.RaidFlown = _state.Now;
                    if (handed != null && target.Base == ordered)
                    {
                        striker.LastStrike = _state.Now;
                        handed.HandedStruckAt = _state.Now;
                    }
                    return;
                }
        }

        // The operation handing a land strike on a base down to the fleet or sector over this source, its last strike FleetStrikeHours ago, with that commander and the base; null with none.
        private AdmiraltyOperation HandedStrikeOn(CommandNode source, out CommandNode striker, out BaseDefinition target)
        {
            striker = null;
            target = null;
            CommandTree tree = _state.Command;
            foreach (AdmiraltyOperation operation in _state.Operations)
            {
                if (operation.HandedTo == 0 || operation.Status != OrderStatus.Active || !(Sim.Admiralty.PhaseUnderWay(_state, operation) is AdmiraltyOrder phase) || phase.Kind != OrderKind.LandStrike || phase.IsSite)
                    continue;
                CommandNode holder = tree.Node(operation.HandedTo);
                if (holder == null || tree.FleetOf(source) != holder && tree.SectorOf(source) != holder || (_state.Now - holder.LastStrike).TotalHours < FleetStrikeHours || !(_state.Base(phase.BaseId) is BaseDefinition b))
                    continue;
                target = b;
                striker = holder;
                return operation;
            }
            return null;
        }

        // A raid on a group from one source, as the side AI's StrikeAt without its daily pacing (24 h per target, one a round): only
        // at one a spotter holds, else a recon aircraft sent to it first (when the raid could follow); escorted when fighters reach.
        // ((1.0.5, B4) `closes`: struck as a group coming at its field (ComingAtField), its Doing saying so.)
        private bool StrikeGroup(SideView view, SideAiState ai, AirSource source, KnownEnemy enemy, bool closes = false)
        {
            if (!enemy.Spotted)
            {
                if (Fly(view, ai, source, AirRole.AntiShip, enemy.Position, RaidSize(enemy), AirMission.Strike, enemy.MoverId, least: StrikeLeast, probe: true))
                    Spot(view, ai, source, enemy);
                return false;
            }
            // ((Rework F4, traits.json "aviation_enthusiast") Its raid half as large again under an aviation enthusiast.)
            if (!Fly(view, ai, source, AirRole.AntiShip, enemy.Position, CommanderTraits.RaidSize(_state, source.Node, RaidSize(enemy)), AirMission.Strike, enemy.MoverId, least: StrikeLeast))
                return false;
            ai.Struck[enemy.MoverId] = _state.Now;
            // ((Rework F4, traits.json "air_controller") A strike its commander flew.)
            Commanders.StrikeFlown(_state, source.Node);
            KeepSpotter(ai, enemy);
            Fly(view, ai, source, AirRole.AirSuperiority, enemy.Position, EscortFighters, AirMission.Escort, enemy.MoverId);
            // ((1.0.5, A1) Named and placed as his side holds it (NamedFor, its contact): a truth view knows every group's name and place.)
            string name = NamedFor(view, enemy) && _state.TaskForces.FirstOrDefault(t => t.Id == enemy.MoverId) is TaskForce known ? known.Name : "an enemy group";
            GeoPoint? told = view.FogOfWar ? enemy.Position : _state.IntelOf(view.SideId).Contacts.TryGetValue(enemy.MoverId, out Contact seen) ? seen.Position : source.At;
            // ((1.0.5, A4: she fights with her aircraft and missiles from range) A carrier her commander keeps safe
            // standing off this enemy (AlliedCapital.StandsOff): "standing off <enemy>; her air wing strikes." on her stand-off's first strike
            // (StandingStrike), the plain line after.)
            bool standing = source.Hull != null && StandsOff(ai, source.Node, source.Group, enemy) && StandingStrike(source.Node, enemy);
            if (standing)
                source.Node.Doing = $"standing off {name}; her air wing strikes";
            else
                Doing(source, closes ? $"strike on {name}: coming at {source.Name}" : $"strike on {name}");
            FieldStrikes?.Add((_state.Now, source.Base?.id, enemy.MoverId, GeoPoint.DistanceNm(source.At, enemy.Position), closes));
            _state.Tell(view.SideId, standing ? $"{source.Name} ({Commanders.TitleOr(_state, source.Node)}): standing off {name}; her air wing strikes."
                : $"{source.Name} ({Commanders.TitleOr(_state, source.Node)}): air strike on {name}.", MessageKind.Air, MessageLevel.Routine, told).Sent(source.Name);
            return true;
        }

        // A spotter sent from this source (the side AI's SendSpotter, from its own aircraft).
        private void Spot(SideView view, SideAiState ai, AirSource source, KnownEnemy enemy)
        {
            if (source.Hull == null)
            {
                SendSpotter(ViewOf(view, source), ai, enemy);
                return;
            }
            var spotters = ai.Tasks.OfType<AirMissionTask>().Where(t => t.Mission == AirMission.Spot).ToList();
            if (spotters.Count >= MaxSpotters || spotters.Any(t => t.TargetId == enemy.MoverId) || (view.Now - enemy.Seen).TotalHours > SpotterFreshHours)
                return;
            Fly(view, ai, source, AirRole.Recon, enemy.Position, 1, AirMission.Spot, enemy.MoverId);
        }

        // A strike on an enemy base (Attack only), as the side AI's StrikeBases flies one: a strike loadout with weapons for targets ashore, its
        // launch point in reach, StrikeBaseLeast to StrikeBaseFlight aircraft, fighters sweeping to its launch point when they reach.
        private bool StrikeBase(SideView view, SideAiState ai, AirSource source, BaseDefinition field)
        {
            GeoPoint LaunchAt(GeoPoint home, LoadoutSpec l)
            {
                var (release, nearest) = BaseStrikes.ReleaseOf(l.Weapons, _catalog);
                return BaseStrikes.LaunchPoint(At(field), home, release, nearest);
            }
            // ((1.0.1 package 7, S3: the allied commanders' base strikes estimate too) The base's known SAM sites reckoned for its own
            // squadrons (StrikePlanAgainst): stand-off loads only, more aircraft, or not this base now. A carrier's: as before.)
            (bool StandOffOnly, int Count)? plan = source.Base != null ? StrikePlanAgainst(view, field, s => s.BaseId == source.Base.id) : (false, StrikeBaseFlight);
            if (!(plan is var (standOffOnly, count)))
                return false;
            if (!Fly(view, ai, source, AirRole.Strike, At(field), count, AirMission.StrikeBase, 0,
                     fits: l => BaseStrikes.StrikeLoadout(l.Name) && l.Weapons.Any(w => w.Value > 0 && _catalog.Weapon(w.Key)?.Land == true)
                                && (!standOffOnly || BaseStrikes.ReleaseOf(l.Weapons, _catalog).Release > BaseStrikes.OverNm), baseId: field.id,
                     least: StrikeBaseLeast, launchFrom: LaunchAt))
                return false;
            ai.StruckBases[field.id] = _state.Now;
            Commanders.StrikeFlown(_state, source.Node);
            AirMissionTask strike = ai.Tasks.OfType<AirMissionTask>().LastOrDefault(t => t.Mission == AirMission.StrikeBase && t.BaseId == field.id);
            GeoPoint sweep = strike == null ? At(field) : LaunchAt(source.At, _catalog.Aircraft(strike.UnitIni).Loadout(strike.LoadoutName));
            if (GeoPoint.DistanceNm(sweep, source.At) > BaseStrikes.ReleaseSlackNm)
                Fly(view, ai, source, AirRole.AirSuperiority, sweep, EscortFighters, AirMission.Escort, 0, baseId: field.id);
            Doing(source, $"strike on {field.name}");
            _state.Tell(view.SideId, $"{source.Name} ({Commanders.TitleOr(_state, source.Node)}): air strike on {field.name}.", MessageKind.Air, MessageLevel.Routine, At(field)).Sent(source.Name);
            return true;
        }

        // ((Rework G10, the trait "ground_pounder") A base or carrier commander with it, on Automatic and not on Defend, flies one strike a day of their own at the enemy
        // rail junction that most starves a fought front in reach: the AI's rail strike (Commander.StrikeRail's flight, Missions.StrikeRail), the first of LandRail.TargetsFeeding its aircraft reach, none
        // struck within BaseStrikeRespiteHours. Traits are read for the player's commanders only, and his own post has no named commander: only those under him. The rail is recounted once per candidate
        // node: at most once a game hour (RailLooked, saved), and only with a commander due, never each step.
        public const double PounderEveryHours = 24;

        // (The commander's, not the deck's: one strike a day from a group with two carriers.)
        private static string PounderLook(AirSource source) => $"pounder:{source.Node.Id}";

        // ((1.0.1, basesFront option A: every allied base may fly the existing rail strike in Career, one a day per fleet) In Career,
        // a base outside his post, on Automatic as every node there is and not on Defend, flies the same strike without the trait; one a day for
        // its whole fleet (FleetPounderLook), a ground pounder's own day apart.)
        internal static bool AlliedRailStrikes = true;

        private bool AlliedPounder(AirSource source) =>
            AlliedRailStrikes && source.Base != null && source.Node != null && Career.On(_state) && _state.Command is CommandTree tree && tree.HasPost
            && !tree.Inside(source.Node) && (source.Node.Steering?.Stance ?? Stance.Hold) != Stance.Defend;

        private string FleetPounderLook(AirSource source) => $"pounder:fleet:{_state.Command.FleetOf(source.Node)?.FleetId ?? source.Node.Id.ToString()}";

        // The look a strike of this source's counts against: its commander's own day (the trait), else its fleet's.
        private string RailLookOf(AirSource source) => CommanderTraits.PoundsTheRail(_state, source.Node) ? PounderLook(source) : FleetPounderLook(source);

        private void GroundPounders(SideView view, SideAiState ai, List<AirSource> flying, AiContext context)
        {
            LandFronts fronts = context?.Missions?.Strikes?.Fronts;
            LandRail rail = fronts?.On == true ? fronts.Rail : null;
            if (rail == null || !rail.On)
                return;
            List<AirSource> pounders = flying.Where(s => CommanderTraits.PoundsTheRail(_state, s.Node) || AlliedPounder(s)).ToList();
            if (pounders.Count == 0)
                return;
            // (The other lines: what its commander is about, for as long as it flies.)
            foreach (IGrouping<CommandNode, AirSource> post in pounders.GroupBy(s => s.Node))
                if (post.SelectMany(s => MissionsOf(ai, s)).FirstOrDefault(t => t.Mission == AirMission.StrikeRail && t.RailNodeId != null && OnStation(t)) is AirMissionTask up && rail.Node(up.RailNodeId) is RailNodeDefinition struck)
                    post.Key.Doing = PounderDoing(struck);
                else if (post.Key.Doing?.StartsWith(PounderDoingStem, StringComparison.Ordinal) == true)
                    post.Key.Doing = null;
            bool Due(AirSource s) => !(ai.AirLooks.TryGetValue(RailLookOf(s), out DateTime last) && (_state.Now - last).TotalHours < PounderEveryHours);
            List<AirSource> due = pounders.Where(s => Due(s) && !CommanderTraits.Grounded(_state, s.Node, _weather, s.At)).ToList();
            if (due.Count == 0 || (_state.Now - ai.RailLooked).TotalHours < 1)
                return;
            ai.RailLooked = _state.Now;
            var targets = rail.TargetsFeeding(view.SideId, fronts.Battle.FoughtFronts(), n => rail.NodeCell[n] >= 0);
            foreach (AirSource source in due)
                // (Asked again: the other carrier of its group may have flown the commander's strike a moment ago.)
                if (Due(source))
                    foreach (var (node, _, _, _) in targets)
                        if (PoundRail(view, ai, source, node))
                            break;
        }

        private const string PounderDoingStem = "flying a strike of their own";

        private static string PounderDoing(RailNodeDefinition node) => $"{PounderDoingStem} at the rail at {node.name}";

        // One commander's strike on this junction (as Commander.StrikeRail's by air): whether it flies.
        private bool PoundRail(SideView view, SideAiState ai, AirSource source, RailNodeDefinition node)
        {
            string key = RailStrike + ":" + node.id;
            if (ai.StruckBases.TryGetValue(key, out DateTime last) && (_state.Now - last).TotalHours < BaseStrikeRespiteHours
                || ai.Tasks.OfType<AirMissionTask>().Any(t => t.Mission == AirMission.StrikeRail && t.RailNodeId == node.id))
                return false;
            var at = new GeoPoint(node.lat, node.lon);
            GeoPoint LaunchFrom(GeoPoint home, LoadoutSpec l)
            {
                var (release, nearest) = BaseStrikes.ReleaseOf(l.Weapons, _catalog);
                return BaseStrikes.LaunchPoint(at, home, release, nearest);
            }
            if (!Fly(view, ai, source, AirRole.Strike, at, StrikeBaseFlight, AirMission.StrikeRail, 0,
                     fits: l => BaseStrikes.StrikeLoadout(l.Name) && l.Weapons.Any(w => w.Value > 0 && _catalog.Weapon(w.Key)?.Land == true),
                     least: StrikeBaseLeast, launchFrom: LaunchFrom))
                return false;
            if (ai.Tasks.OfType<AirMissionTask>().LastOrDefault(t => t.Mission == AirMission.StrikeRail && t.RailNodeId == null) is AirMissionTask task)
                task.RailNodeId = node.id;
            ai.StruckBases[key] = _state.Now;
            Mark(ai, RailLookOf(source));
            Commanders.StrikeFlown(_state, source.Node);
            source.Node.Doing = PounderDoing(node);
            _state.Tell(view.SideId, $"{source.Name} ({Commanders.TitleOr(_state, source.Node)}): air strike on the rail at {node.name}.", MessageKind.Air, MessageLevel.Routine, at).Sent(source.Name);
            return true;
        }

        // --- Submarines and recon --------------------------------------------------------------------------------------

        // (Patrol aircraft on submarine datums and a search every 12 h.) Each enemy submarine it knows of lately, two patrol aircraft
        // searching there (none where a search already is); every AirLookHours a search towards the nearest known submarine, else the
        // approaches (towards the nearest enemy naval base).
        private List<KnownEnemy> Boats(SideView view) =>
            view.Enemies.Where(e => e.Kind == ContactKind.Submarine && Fresh(view, e) && AirHunts(view, e.MoverId)).ToList();

        private void Datums(SideView view, SideAiState ai, AirSource source)
        {
            // ((Rework F4, traits.json "weather_wise") No searches in a storm under a weather-wise commander.)
            if (CommanderTraits.Grounded(_state, source.Node, _weather, source.At))
                return;
            foreach (KnownEnemy boat in Boats(view).OrderBy(b => GeoPoint.DistanceNm(b.Position, source.At)))
            {
                if (ai.Tasks.Any(t => t is AirMissionTask a && a.Mission == AirMission.Search && GeoPoint.DistanceNm(a.Point, boat.Position) < 60))
                    continue;
                if (Fly(view, ai, source, AirRole.Asw, boat.Position, 2, AirMission.Search, 0))
                    Doing(source, "patrol aircraft on a submarine datum");
            }
        }

        private void Search(SideView view, SideAiState ai, AirSource source)
        {
            List<KnownEnemy> boats = Boats(view);
            string key = $"asw:{source.Key}";
            if (Looked(ai, key, source) || CommanderTraits.Grounded(_state, source.Node, _weather, source.At))
                return;
            GeoPoint? toward = boats.OrderBy(b => GeoPoint.DistanceNm(b.Position, source.At)).Select(b => (GeoPoint?)b.Position).FirstOrDefault();
            // ((1.0.5, B3: patrol aircraft from bases in reach search that stretch) No submarine known: the nearest raided
            // lane stretch of a sector its commander runs that its patrol aircraft reach (AlliedLanes.StretchToSearch), at its place, with a
            // datum's two aircraft (Datums), before the enemy's naval base.)
            if (toward == null && StretchToSearch(view, _state.Command, source) is var (stretch, place))
            {
                if (Fly(view, ai, source, AirRole.Asw, place, 2, AirMission.Search, 0))
                {
                    Mark(ai, key);
                    Doing(source, $"searching {StretchLaneName(stretch.Segment)}");
                }
                return;
            }
            toward ??= NearestEnemyBase(view, source.At, naval: true);
            if (toward is GeoPoint at && Fly(view, ai, source, AirRole.Asw, Out(source.At, at), 1, AirMission.Search, 0))
            {
                Mark(ai, key);
                Doing(source, "a maritime patrol search");
            }
        }

        // (Recon every 12 h when it knows little within 500 nm.) Fewer than FewContacts enemy ships known within ReconNm: a recon (or
        // patrol) aircraft searching towards the nearest enemy base.
        private void Recon(SideView view, SideAiState ai, AirSource source)
        {
            string key = $"recon:{source.Key}";
            // ((1.0.5, A1) "Knows little" is what its units hold (Picture, as the game master's own recon reads it), not the plan's truth: a
            // fog view's own contacts, as before.)
            if (Looked(ai, key, source) || CommanderTraits.Grounded(_state, source.Node, _weather, source.At)
                || Picture(view).Count(e => e.Kind != ContactKind.Air && Holds(view, e) && GeoPoint.DistanceNm(e.Position, source.At) <= ReconNm) >= FewContacts)
                return;
            if (NearestEnemyBase(view, source.At, naval: false) is GeoPoint toward && Fly(view, ai, source, AirRole.Recon, Out(source.At, toward), 1, AirMission.Search, 0))
            {
                Mark(ai, key);
                Doing(source, "a reconnaissance flight");
            }
        }

        // ((Rework F4, traits.json "search_pattern_expert") A source's own looks every 8 h under a search pattern expert.)
        private bool Looked(SideAiState ai, string key, AirSource source = null) =>
            ai.AirLooks.TryGetValue(key, out DateTime last) && (_state.Now - last).TotalHours < (source == null ? AirLookHours : CommanderTraits.LookHours(_state, source.Node, AirLookHours));

        // A look flown now: remembered for AirLookHours, and ((F2b) on the mission just planned for it (AirMissionTask.Look:
        // Replan forgets it with the mission, so it is flown again at once).
        private void Mark(SideAiState ai, string key)
        {
            ai.AirLooks[key] = _state.Now;
            if (ai.Tasks.LastOrDefault() is AirMissionTask planned)
                planned.Look = key;
        }

        private GeoPoint? NearestEnemyBase(SideView view, GeoPoint from, bool naval) =>
            _state.Definition.bases.Where(b => _state.OwnerOf(b.id) is string o && o != view.SideId && (!naval || b.kind != BaseKind.AirBase))
                .OrderBy(b => GeoPoint.DistanceNm(At(b), from)).Select(b => (GeoPoint?)At(b)).FirstOrDefault();

        // A search's point: towards `toward`, SearchShare of the way, SearchOutNm at most.
        private static GeoPoint Out(GeoPoint from, GeoPoint toward) =>
            GeoPoint.Offset(from, GeoPoint.BearingDeg(from, toward), Math.Min(SearchOutNm, GeoPoint.DistanceNm(from, toward) * SearchShare));

        // --- Support for our groups at sea ------------------------------------------------------

        // See the class's comment. Each group from the nearest source whose aircraft reach it (Fly: within their radius); a carrier's group
        // under its commander keeps its own CAP (Caps) and gets no fighter cover from the bases.
        private void Support(SideView view, SideAiState ai, List<AirSource> sources, List<TaskForce> ours)
        {
            var ownCap = new HashSet<int>(sources.Where(s => s.Hull != null).Select(s => s.Group.Id));
            foreach (TaskForce group in ours.OrderBy(t => t.Id))
            {
                // ((Allied aircraft provide no CAP to submarines, since that would just reveal their location)
                // Nothing of the bases' own over or ahead of a group of submarines: no fighters, no early warning, no scout, no screen; only
                // the cover he asked for himself (Admiralty.AskAirCover), which is his call.)
                bool boats = Submarines(group);
                if (boats && group.AirCoverUntil <= _state.Now)
                    continue;
                List<AirSource> near = sources.OrderBy(s => GeoPoint.DistanceNm(s.At, group.Position)).ToList();
                // ((Rework G6) Air cover asked for: as a threat, even with none known.)
                bool threat = AirThreat(view, group.Position) || group.AirCoverUntil > _state.Now;
                if (threat && !ownCap.Contains(group.Id) && !ai.Tasks.OfType<AirMissionTask>().Any(t => t.Mission == AirMission.Cover && t.TargetId == group.Id && OnStation(t))
                    && !(ai.Covered.TryGetValue(group.Id, out DateTime covered) && (_state.Now - covered).TotalHours < CoverRespiteHours))
                    foreach (AirSource source in near.Where(s => s.Group != group))
                        if (InReach(view, source, AirRole.AirSuperiority, group.Position)
                            && Fly(view, ai, source, AirRole.AirSuperiority, group.Position, CoverFighters, AirMission.Cover, group.Id))
                        {
                            ai.Covered[group.Id] = _state.Now;
                            Doing(source, $"fighter cover over {group.Name}");
                            break;
                        }
                string aew = $"aew:{group.Id}";
                if (threat && !Looked(ai, aew))
                    foreach (AirSource source in near)
                        if (InReach(view, source, AirRole.Support, group.Position)
                            && Fly(view, ai, source, AirRole.Support, group.Position, 1, AirMission.Cover, group.Id, fits: l => l.Name.StartsWith("AEW", StringComparison.OrdinalIgnoreCase)))
                        {
                            Mark(ai, aew);
                            Doing(source, $"early warning over {group.Name}");
                            break;
                        }
                GeoPoint ahead = Ahead(group, SupportScoutNm), screen = Ahead(group, ScreenAheadNm);
                string scout = $"scout:{group.Id}";
                // (Nothing ahead of a group holding where it is: its sources' own searches look round it.)
                if (!Looked(ai, scout) && GeoPoint.DistanceNm(ahead, group.Position) > 1)
                    foreach (AirSource source in near)
                        if (InReach(view, source, AirRole.Recon, ahead) && Fly(view, ai, source, AirRole.Recon, ahead, 1, AirMission.Search, 0))
                        {
                            Mark(ai, scout);
                            Doing(source, $"scouting ahead of {group.Name}");
                            break;
                        }
                string asw = $"screen:{group.Id}";
                if (!Looked(ai, asw))
                    foreach (AirSource source in near)
                        if (InReach(view, source, AirRole.Asw, screen) && Fly(view, ai, source, AirRole.Asw, screen, 1, AirMission.Search, 0))
                        {
                            Mark(ai, asw);
                            Doing(source, $"an ASW screen ahead of {group.Name}");
                            break;
                        }
            }
        }

        // ((Rework G6) Whether fighter cover could fly over `group` now, by Support's own test (Sources, InReach, Fly as a probe:
        // a field or carrier on Automatic, its fighters ready, armed, in their radius), so that what a superior promises (Admiralty.AskAirCover)
        // is what the bases fly. A carrier of the group's own counts: her CAP (Caps) is its cover.)
        internal bool CanCover(SideView view, SideAiState ai, AiContext context, CommandTree tree, TaskForce group)
        {
            if (!group.AtSea || group.Convoy != null)
                return false;
            // (Fighters already over it are the cover he asks for.)
            if (ai.Tasks.OfType<AirMissionTask>().Any(t => t.Mission == AirMission.Cover && t.TargetId == group.Id && OnStation(t)))
                return true;
            _deck = context?.Air?.Deck;
            _weather = context?.Air?.Weather?.Sample;
            foreach (AirSource source in Sources(view, tree))
                if ((source.Hull != null || ViewOf(view, source).Squadrons.Count > 0) && InReach(view, source, AirRole.AirSuperiority, group.Position)
                    && Fly(view, ai, source, AirRole.AirSuperiority, group.Position, CoverFighters, AirMission.Cover, group.Id, probe: true))
                    return true;
            return false;
        }

        // ((Audit M12: every group asked every source, nearest first, through Fly's whole look at its squadrons or
        // deck) A point a source's aircraft can't reach in the role (Reach) is one its Fly could only refuse, so it isn't asked: the same
        // missions from the same sources as before, fewer looks.
        private bool InReach(SideView view, AirSource source, AirRole role, GeoPoint point) =>
            GeoPoint.DistanceNm(source.At, point) <= Reach(view, source, role);

        // The farthest a source's aircraft could fly a role this round: a third of the longest range of any loadout for the role (AirRoles)
        // of any type it could launch (a field's ready airframes, Commander.LoadoutFor, none from a field whose runway is out; her deck's
        // flying types, FlyDeck; never a tanker), a maritime patrol type's any for a search; 0: none. Never less than Launch's or FlyDeck's
        // own radius test (its stocks, her magazine and what is free not asked: those only refuse more).
        private double Reach(SideView view, AirSource source, AirRole role)
        {
            source.Reaches ??= new Dictionary<AirRole, double>();
            if (source.Reaches.TryGetValue(role, out double reach))
                return reach;
            reach = 0;
            var types = new HashSet<string>(StringComparer.Ordinal);
            if (source.Hull != null)
            {
                if (_deck != null)
                    foreach (CarrierAir.DeckType type in _deck.Wing(source.Hull))
                        if (type.Flies)
                            types.Add(type.Type);
            }
            else if (!BaseStrikes.Grounded(_state, source.Base.id))
                foreach (Squadron squadron in ViewOf(view, source).Squadrons)
                    foreach (Airframe airframe in squadron.Airframes)
                        if (airframe.Status == AirframeStatus.Ready)
                            types.Add(airframe.UnitIni);
            foreach (string type in types)
            {
                if (Sim.Tankers.IsTanker(_state.Definition, type))
                    continue;
                AircraftSpec spec = _catalog.Aircraft(type);
                bool any = role == AirRole.Recon && spec.Roles.Any(r => r.Equals("MPA", StringComparison.OrdinalIgnoreCase));
                foreach (LoadoutSpec loadout in spec.LoadoutsIn(_state.Now.Year))
                    if (any || AirRoles.For(loadout, role, _catalog))
                        reach = Math.Max(reach, spec.RangeNm(loadout) * Math.Max(1, spec.VtolRangeFactor) / 3);
            }
            return source.Reaches[role] = reach;
        }

        // Where a group is going, `nm` ahead of it on its way (its route, else its mission's point, else where it is).
        internal static GeoPoint Ahead(TaskForce group, double nm)
        {
            GeoPoint? to = group.Route.Select(p => (GeoPoint?)p.Point).FirstOrDefault(p => GeoPoint.DistanceNm(p.Value, group.Position) > 1) ?? group.Mission?.Point;
            if (!(to is GeoPoint toward) || GeoPoint.DistanceNm(group.Position, toward) < 1)
                return group.Position;
            return GeoPoint.Offset(group.Position, GeoPoint.BearingDeg(group.Position, toward), Math.Min(nm, GeoPoint.DistanceNm(group.Position, toward)));
        }

        // --- Notices ---------------------------------------------------------------------------------------------------

        // (It never needs orders but tells its superior when out of a weapon or half its fighters lost.) Each told once (until it
        // has more than half again; until it can arm that kind again), to its superior (CommandTree.HandlerOf): the player as a notice when he
        // is (no fast-forward stop), else in its line for that commander (Doing).
        private void Watch(CommandTree tree, AirSource source)
        {
            CommandNode node = source.Node;
            var (_, all) = Fighters(tree.Memory, source);
            int lost = FightersLost(source);
            if (lost + all >= CapLeastFighters && lost >= all && lost > 0)
            {
                if (!node.HalfLostTold)
                {
                    node.HalfLostTold = true;
                    Report(tree, source, $"half its fighters are lost ({all} of {all + lost} left)");
                }
            }
            else
                node.HalfLostTold = false;
            // ((1.0.5, B4: running out of jet fuel is not told as running out of weapons) A role it could arm but
            // for its jet fuel (OutOf's byFuel): no weapons line for it; one fuel line for the base instead, once (OutTold's JetFuelCause).)
            bool outOfFuel = false;
            foreach (var (role, what) in new[] { (AirRole.AirSuperiority, "air-to-air"), (AirRole.AntiShip, "anti-ship"), (AirRole.Asw, "anti-submarine") })
            {
                bool? out_ = OutOf(source, role, out bool byReserve, out bool byFuel);
                if (out_ == true && byFuel)
                {
                    outOfFuel = true;
                    continue;
                }
                if (out_ == true && !node.OutTold.Contains(what))
                {
                    node.OutTold.Add(what);
                    // ((Rework F2b: the player is told when a base can't do its work for low stocks, with a link to change the
                    // reserve) Its stocks down to the reserve he keeps: said so, the message opening the base's Command tab (SideMessage.BaseId).)
                    // ((1.0.5, B4: a base running dry is told) A base outside his post (Career): the
                    // reserve its commander keeps, not his to set.)
                    bool his = !AlliedRunningDry || !(tree.HasPost && !tree.Inside(node));
                    Report(tree, source, byReserve
                        ? his ? $"can't fly {what} missions: its stocks are down to the reserve you keep ({node.Reserve * 100:0} %). Show opens the base, its Command tab sets the reserve"
                              : $"can't fly {what} missions: its stocks are down to the reserve its commander keeps ({node.Reserve * 100:0} %)"
                        : $"out of {what} weapons: it can't fly those missions until restocked", runningDry: true);
                }
                else if (out_ == false)
                    node.OutTold.Remove(what);
            }
            if (outOfFuel && !node.OutTold.Contains(JetFuelCause))
            {
                node.OutTold.Add(JetFuelCause);
                Report(tree, source, "out of jet fuel: it can't fly until restocked", runningDry: true);
            }
            else if (!outOfFuel)
                node.OutTold.Remove(JetFuelCause);
        }

        // ((B4, must-fix 1) The fuel cause's mark in CommandNode.OutTold, beside the weapons' kinds.)
        internal const string JetFuelCause = "jet fuel";

        // Its fighters lost since its commander took it: a carrier's, her wing's own count (CarrierAir.DeckType.Lost); a base's, those of its
        // last look gone from every squadron, flight and arming (shot down, crashed), not those moved to another field (CommandNode.FighterIds).
        internal int FightersLost(AirSource source)
        {
            if (source.Hull != null)
                return _deck == null ? 0 : _deck.Wing(source.Hull).Where(w => w.Flies && FighterType(w.Type)).Sum(w => w.Lost);
            CommandNode node = source.Node;
            List<int> now = _state.Squadrons.Where(s => _state.IsPlayerSide(s.SideId) && s.BaseId == source.Base.id && s.AirliftOf == null)
                .SelectMany(s => s.Airframes).Where(a => FighterType(a.UnitIni)).Select(a => a.Id).ToList();
            List<int> gone = node.FighterIds.Except(now).ToList();
            if (gone.Count > 0)
            {
                var anywhere = new HashSet<int>(_state.Squadrons.SelectMany(s => s.Airframes).Concat(_state.Flights.SelectMany(f => f.Airframes))
                    .Concat(_state.PendingFlights.SelectMany(p => p.Airframes)).Select(a => a.Id));
                node.FightersLost += gone.Count(id => !anywhere.Contains(id));
            }
            node.FighterIds.Clear();
            node.FighterIds.AddRange(now);
            return node.FightersLost;
        }

        // Whether it is out of weapons for a kind of mission: true when it has aircraft with loadouts for it and can arm none of them (its
        // field's stocks; her magazine); false when it can; null when it has no such aircraft.
        // ((Rework F2b) A base's against the stock above its reserve (BaseOrders.Usable); `byReserve`: its whole stock would arm one.)
        // ((B4, must-fix 1) `byFuel`: a base's, out though the stock above its reserve holds a loadout's weapons: its jet fuel is what fails
        // (Logistics.CanArm asks both). Never for a carrier.)
        internal bool? OutOf(AirSource source, AirRole role, out bool byReserve, out bool byFuel)
        {
            byReserve = false;
            byFuel = false;
            if (source.Hull != null)
            {
                if (_deck == null)
                    return null;
                ShipSpec deck = _catalog.Ship(source.Hull.UnitIni);
                var loadouts = _deck.Wing(source.Hull).Where(w => w.Flies && w.Aboard > 0)
                    .SelectMany(w => CarrierAir.Loadouts(_catalog, w.Type, deck, _state.Now.Year).Where(l => AirRoles.For(l, role, _catalog))).ToList();
                return loadouts.Count == 0 ? (bool?)null : !loadouts.Any(l => CarrierWings.CanArmAircraft(_catalog, deck, source.Hull, l, 1, out _));
            }
            var types = _state.Squadrons.Where(s => s.BaseId == source.Base.id && s.AirliftOf == null).SelectMany(s => s.Airframes).Select(a => a.UnitIni).Distinct()
                .Select(u => _catalog.Aircraft(u)).Where(a => a != null).SelectMany(a => a.LoadoutsIn(_state.Now.Year).Where(l => AirRoles.For(l, role, _catalog))).ToList();
            if (types.Count == 0)
                return null;
            BaseStock usable = BaseOrders.Usable(_state, source.Base.id), stock = _state.StockOf(source.Base.id);
            if (types.Any(l => Logistics.CanArm(usable, _catalog, l, 1) > 0))
                return false;
            byReserve = types.Any(l => Logistics.CanArm(stock, _catalog, l, 1) > 0);
            byFuel = !byReserve && types.Any(l => SupplyClasses.ByClass(_catalog, l.Weapons, aircraft: true).Where(w => w.Value > 0).All(w => usable.AmmoOf(w.Key) >= w.Value));
            return true;
        }

        // (Rework F2b) The stock a commander arms from: the player's base commanders' above his reserve (BaseOrders.Usable), the side AI's whole.
        private BaseStock StockFor(string baseId) => ForPlayer ? BaseOrders.Usable(_state, baseId) : _state.StockOf(baseId);

        // (The player's commanders' instance only, CampaignAI.)
        internal bool ForPlayer;

        // ((1.0.5, B4: a base running dry is told: an allied base out of weapons or fuel outside his post
        // gets one line) `runningDry`: a base's out-of-weapons notice (Watch, once per base and cause as before):
        // when another commander handles it (anywhere outside what he handles himself), said to him too as a routine line, no fast-forward
        // stop, "<base> (<its commander>): <what>."; the one he handles himself stays the notice it was. AlliedRunningDry: the rule, for the
        // tests.)
        internal static bool AlliedRunningDry = true;

        private void Report(CommandTree tree, AirSource source, string what, bool runningDry = false)
        {
            CommandNode handler = tree.HandlerOf(source.Node);
            if (handler != null)
            {
                Doing(source, $"{what} (reported to {handler.Commander})");
                if (runningDry && AlliedRunningDry && source.Base != null)
                    _state.Tell(_state.PlayerSideId, $"{source.Name} ({Commanders.TitleOr(_state, source.Node)}): {what}.", MessageKind.Air, MessageLevel.Routine, source.At).Sent(source.Name).BaseId = source.Base.id;
                return;
            }
            Doing(source, what);
            SideMessage told = _state.Tell(_state.PlayerSideId, $"{source.Name} (commander): {what}.", MessageKind.Air, MessageLevel.Notice, source.At, source.Group?.Id ?? 0).Sent(source.Name);
            // ((Rework F2b) A base's opens its screen at the Command tab (UI: CampaignUI.ShowMessage).)
            told.BaseId = source.Base?.id;
        }

        // --- The base's settings (Rework F2b) ------------------------------------------------------------------

        // On Automatic, the settings the player hasn't set himself (BaseOrders.Locked): its supply priority by the side AI's rule (PriorityFor:
        // High threatened or staging, Low in the far rear, else Medium), its weapons and fuel sliders by it (BaseOrders.SliderFor). Changed
        // only when they differ (the lanes' flow worked out again then).
        private void Settings(SideView view, AirSource source, AiContext context)
        {
            BaseDefinition b = source.Base;
            List<GeoPoint> enemyBases = _state.Definition.bases.Where(x => _state.OwnerOf(x.id) is string o && o != view.SideId).Select(At).ToList();
            SupplyPriority priority = PriorityFor(view, b, enemyBases);
            // ((1.0.5, B4: the commanders raise its supply priority before it runs dry) High while its
            // fuel or its weapons are under AwayReport.LowStock (30 %) of what it should hold (AwayReport.Levels, the report's own measure),
            // enemy near or not; once raised so (CommandNode.RaisedForStock), High until both are back to Admiralty.LowStock (40 %,
            // the staff's warning mark), so that a delivery lifting it just past 30 % does not drop it at once; then the rule above again.)
            if (AlliedRunningDry)
            {
                var (fuelLevel, weaponsLevel) = AwayReport.Levels(_state, b.id);
                // ((An airfield with empty jet tanks and full ship tanks is low) For this raise only:
                // an air base's fuel its jet fuel alone; a port or naval base that should hold jet fuel too, the lower of its jet and its ship
                // fuel; one that should hold none, as the report reads it.)
                BaseStock held = _state.StockOf(b.id), should = Logistics.TargetFor(_state, b.id);
                double jet = should.JetFuelT > 0 ? Math.Min(1, held.JetFuelT / should.JetFuelT) : 1, ship = should.ShipFuelT > 0 ? Math.Min(1, held.ShipFuelT / should.ShipFuelT) : 1;
                if (b.kind == BaseKind.AirBase)
                    fuelLevel = jet;
                else if (should.JetFuelT > 0)
                    fuelLevel = Math.Min(jet, ship);
                double level = Math.Min(fuelLevel, weaponsLevel);
                source.Node.RaisedForStock = level < AwayReport.LowStock || source.Node.RaisedForStock && level < Sim.Admiralty.LowStock;
                if (source.Node.RaisedForStock)
                    priority = SupplyPriority.High;
            }
            LaneFlow flow = context?.Flow;
            if (!BaseOrders.Locked(_state, b.id, BaseOrders.Priority) && _state.PriorityOf(b.id) != priority)
            {
                _state.SupplyPriorities[b.id] = priority;
                flow?.Invalidate();
            }
            if (flow == null)
                return;
            SupplyLimits now = flow.LimitsOf(b.id);
            double share = BaseOrders.SliderFor(_state.PriorityOf(b.id));
            double weapons = BaseOrders.Locked(_state, b.id, BaseOrders.Weapons) ? now.Weapons : share;
            double fuel = BaseOrders.Locked(_state, b.id, BaseOrders.Fuel) ? now.Fuel : share;
            if (Math.Abs(weapons - now.Weapons) > 1e-9 || Math.Abs(fuel - now.Fuel) > 1e-9)
                flow.SetLimits(b.id, weapons, fuel);
        }

        // --- Replan (Rework F2b: a Replan button lets it redo them) ---------------------------------------------

        // Its commander's own standing missions done again: its standing patrols and support covers, searches and recon arming or not yet up
        // dropped (the arming stood down), those up sent home, its looks forgotten (its searches and recon flown again), and a round at once
        // (CampaignAI.Replan). Its strikes and interceptions fly on; the player's own missions, alert lines and relieved patrols are never its.
        internal int Replan(AiContext context, CommandTree tree, CommandNode node)
        {
            if (tree.Memory == null || node == null)
                return 0;
            int redone = 0;
            foreach (AirMissionTask task in tree.Memory.Tasks.OfType<AirMissionTask>()
                         .Where(t => t.Mission is AirMission.Cap or AirMission.Cover or AirMission.Search && tree.NodeOfTask(_state, t) == node).ToList())
            {
                if (task.MoverId != 0 && _state.Flights.FirstOrDefault(f => f.Id == task.MoverId) is Flight up && !up.Returning)
                    context.Air.ReturnToBase(up, "replanned");
                else if (task.MoverId == 0 && task.Launched && _state.PendingFlights.FirstOrDefault(p => p.Id == task.PendingId) is PendingFlight arming)
                    context.Air.Cancel(arming);
                tree.Memory.Tasks.Remove(task);
                // ((F2b) Its respite and its look forgotten with it: a group it covered, scouted or screened is seen to
                // again in the same round, not 6 or 12 h on.)
                if (task.Mission == AirMission.Cover && task.TargetId != 0)
                    tree.Memory.Covered.Remove(task.TargetId);
                if (task.Look != null)
                    tree.Memory.AirLooks.Remove(task.Look);
                redone++;
            }
            string key = node.BaseId;
            var keys = new List<string>();
            if (key != null)
                keys.AddRange(new[] { $"recon:{key}", $"asw:{key}" });
            else if (_state.TaskForces.FirstOrDefault(t => t.Id == node.MoverId) is TaskForce group)
                foreach (Hull hull in group.Ships)
                    keys.AddRange(new[] { $"recon:cv{hull.Id}", $"asw:cv{hull.Id}" });
            foreach (string k in keys)
                tree.Memory.AirLooks.Remove(k);
            node.Doing = "replanning its standing missions";
            return redone;
        }
    }
}
