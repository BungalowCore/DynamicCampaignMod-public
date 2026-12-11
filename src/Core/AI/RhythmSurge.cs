using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

namespace DynamicCampaignMod.Core.AI
{
    // (Rework P9, package F, the war around the player: about once a fortnight an enemy push falls on an allied fleet away from him, with the
    // usual intelligence warning; he reads of a big battle elsewhere, sees its losses, and may be asked to join if in reach) The battle elsewhere: Career only, below the theatre post (AlliedWar.On). Not a second peak: his peak
    // (RhythmState.Peak, Anchored and their ~40 readers) is untouched; the surge is its own small record (RhythmState.Surge).
    // - When (F1): due SurgeEveryDays (about once a fortnight) after the last one's due, give or take BeatSlackDays (seeded by the game, the
    //   side and its number), the first that long after P9 first ran for the side (the takeover; an older save: its load). Planned PlanAheadHours
    //   ahead, its warned roll made then (the difficulty's Pace.Warned) and saved. Its 24 hours keep SurgeClearDays (1) from
    //   his own peak's 24 hours and from a landing's peak (the peak planned or under way, the anchored one, the forecast one, the last one, every
    //   open landing's PeakDue: read, never written: Rhythm.ForecastPeak only once Peaks has run this plan), put off a day when they would not;
    //   after SurgePutOffMost put-offs it waits for the next fortnight (counted: RhythmState.SurgesSkipped). None while talks are open (one not
    //   begun is dropped). Checked again when it is aimed and at its due time.
    // - Where (F2): fixed when it is aimed (a warned one WarnAheadHours before its due time, as a warned peak: the warning names its place; an
    //   unwarned one at its due time): the sea region with the largest allied strength at sea (his side's groups outside his command, the group
    //   sent to follow him left out) lying SurgeAwayNm or more from every group of his command, holding no group of his command, and outside his
    //   command as P7's warnings judge it (IntelWarnings.OutsideHisCommand: its sector not in his post nor the sector his post lies in). None: put
    //   off a day, as above.
    // - How strong (F3): for its 24 hours the allied part of its region at the difficulty's peak factor times the brake (Measure); the
    //   everyday arrivals and the free groups fill it as any share (Everyday, Commander.SendToShare); Back's quiet does not stop it there (Allows,
    //   Everyday: a first lost fight does not end it). No timed attack, doorstep or extra strikes: those are his peak's (P4).
    // - His peak never moved by it (F4): a battle in its region during it sets no last battle (the lull) and no heavy loss of his for the allies'
    //   forces (AfterBattle); his own command's, if he joins, as ever.
    // - Warned (F5): Intel/IntelReports.SurgeWarnings, PeakWarnings' twin, through P7's rule for a place outside his command (a Routine "Outside
    //   your command" line, no alert, no stop); a wrong report names a neighbouring region outside his command too.
    // - Told (F6): when it is over, one Routine line (MessageKind.Battle), the losses counted from its battles (AfterBattle:
    //   his side's ships sunk there by fleet, his own command's left out, the fleet that lost most named; the enemy's ships sunk): "Heavy
    //   fighting in the <sea area>: the <fleet> lost <n> ships, the enemy <m>." No ship sunk on either side (or no battle fought): no line.
    // On the plan clock only (Run), its record saved; a reload replays it.
    internal sealed partial class Rhythm
    {
        // (About once a fortnight; 1 clear day from his peak and from a landing's (3 made the battle elsewhere come every other fortnight on
        // Easy and never on Normal or Hard). Proposed: put off at most 3 times, 500 nm from his command for the far pick.)
        public const double SurgeEveryDays = 14, SurgeClearDays = 1, SurgeAwayNm = 500;
        public const int SurgePutOffMost = 3;

        // (Sometimes the battle elsewhere is picked near him: an allied group within SurgeNearNm of
        // a group of his at sea, in a sea area holding no group of his and outside his command (the far pick's other rules kept). Rolled once
        // when it is planned (seed "{seed}:{side}:surge:{n}:near"), saved (Surge.Near). Proposed: about 1 in 3, 200 nm.)
        public const double SurgeNearShare = 1.0 / 3, SurgeNearNm = 200;

        // ((Tests) Off: never near (the far pick only), to show its tests fail.)
        internal static bool SurgeSometimesNear = true;

        // ((Tests) Off: the battle elsewhere may fall in a sea area where a group of his sails or lies
        // (SurgeRegion's "never where he sails"), to show the guard on what he meets (ANearSurgeLeavesWhatHeMeetsAlone) fail.)
        internal static bool SurgeNeverWhereHeSails = true;

        // ((Tests) Off: no surge (the rule switched off), to show its tests fail. And its parts, one by one.)
        internal static bool SurgesOn = true, SurgeClearOfPeaks = true, SurgeAwayFromHim = true, SurgePassesQuiet = true, SurgeKeepsHisPeak = true;

        // ((P9) The end line only when a ship was sunk on either side ("Heavy fighting ... lost 0 ships, the enemy 0" is odd), and its
        // allied losses only from groups outside his command (when he joins, his own losses never make the line name his fleet). Tests: off.)
        internal static bool SurgeToldOnlyOnLosses = true, SurgeCountsOnlyAllies = true;

        // ((P9) Not in the sector his post lies in, nor his post's own (F2). Tests: off, to show its test fails.)
        internal static bool SurgeOutsideHisSector = true;

        // The surge under way now in `region` (its 24 h from its due time, begun, talks not open), or null.
        public static Surge SurgeUnderWay(CampaignState state, SideAiState ai) =>
            ai?.Rhythm?.Surge is Surge s && s.Begun && state.Now >= s.Due && state.Now < s.Due.AddHours(PeakHours) && !state.WarWill.TalksOpen ? s : null;

        public static bool SurgeOn(CampaignState state, SideAiState ai, string region) =>
            SurgesOn && SurgeUnderWay(state, ai) is Surge s && s.Region == (region ?? "");

        // The plan's look at the surge (Run, after Peaks): over, told; none, planned when due within PlanAheadHours; put off, aimed, begun.
        private void Surges(string sideId, SideAiState ai)
        {
            RhythmState r = ai.Rhythm;
            if (!SurgesOn || !AlliedWar.On(_state))
            {
                // (Not Career below the theatre post any more: one not over is dropped, untold.)
                r.Surge = null;
                return;
            }
            if (r.SurgeFrom == default)
                r.SurgeFrom = _state.Now;
            if (r.Surge is Surge over && over.Begun && _state.Now >= over.Due.AddHours(PeakHours))
            {
                Told(over);
                r.LastSurgeDue = over.Due;
                r.Surge = null;
            }
            if (_state.WarWill.TalksOpen)
            {
                // ("none during talks") One not begun dropped; the next planned once they close, from the one before.
                if (r.Surge != null && !r.Surge.Begun)
                    r.Surge = null;
                return;
            }
            Pace pace = Of(_state);
            if (r.Surge == null)
            {
                int n = r.Surges;
                var rng = new Random(GroupTemplates.Seed($"{GroupTemplates.SeedOf(_state)}:{sideId}:surge:{n}"));
                DateTime from = r.LastSurgeDue != default ? r.LastSurgeDue : r.SurgeFrom;
                DateTime due = from.AddDays(SurgeEveryDays + BeatSlackDays * (2 * rng.NextDouble() - 1));
                if ((due - _state.Now).TotalHours > PlanAheadHours)
                    return;
                bool warned = new Random(GroupTemplates.Seed($"{GroupTemplates.SeedOf(_state)}:{sideId}:surge:{n}:warned")).NextDouble() < pace.Warned;
                // (Near him this time? Its own seed, so no other draw moves.)
                bool near = new Random(GroupTemplates.Seed($"{GroupTemplates.SeedOf(_state)}:{sideId}:surge:{n}:near")).NextDouble() < SurgeNearShare;
                r.Surge = new Surge { N = n, PlannedAt = _state.Now, Due = due < _state.Now ? _state.Now : due, Warned = warned, Near = near };
                r.Surges++;
            }
            Surge s = r.Surge;
            if (s.Begun)
                return;
            // (Its 24 h clear of his peaks and a landing's, at every look until it begins.)
            if (!ClearOfPeaks(sideId, ai, s.Due))
            {
                PutOff(r, s);
                return;
            }
            if (s.AimedAt == default && _state.Now >= s.Due.AddHours(s.Warned ? -WarnAheadHours : 0))
            {
                var (region, nearHim) = SurgeRegion(ai, s.Near && SurgeSometimesNear);
                if (region == null)
                {
                    PutOff(r, s);
                    return;
                }
                s.Region = region;
                s.NearHim = nearHim;
                s.AimedAt = _state.Now;
                // (A warned one keeps its warning's lead.)
                if (s.Warned && s.Due < _state.Now.AddHours(WarnAheadHours))
                    s.Due = _state.Now.AddHours(WarnAheadHours);
                if (!ClearOfPeaks(sideId, ai, s.Due))
                {
                    PutOff(r, s);
                    return;
                }
            }
            if (s.AimedAt != default && _state.Now >= s.Due)
            {
                s.Begun = true;
                // (Measured again now it is under way: its region's allied share is the surge's from this round.)
                Measure(sideId, ai);
            }
        }

        // Put off a day (its place kept once aimed); after SurgePutOffMost, dropped: the next fortnight's from its due (counted).
        private void PutOff(RhythmState r, Surge s)
        {
            if (s.PutOff >= SurgePutOffMost)
            {
                r.LastSurgeDue = s.Due;
                r.SurgesSkipped++;
                r.Surge = null;
                return;
            }
            s.Due = (s.Due > _state.Now ? s.Due : _state.Now).AddDays(1);
            s.PutOff++;
        }

        // Whether a surge due at `due` keeps its 24 h SurgeClearDays from every peak of his and every landing's peak the side has in view: the one
        // planned or under way, the anchored one, the last one, the next forecast (only when none is planned: read after Peaks this plan, so the
        // forecast's own memory, RhythmState.OffensiveAt, is as Peaks left it), and each open landing's peak.
        internal bool ClearOfPeaks(string sideId, SideAiState ai, DateTime due)
        {
            if (!SurgeClearOfPeaks)
                return true;
            RhythmState r = ai.Rhythm;
            var peaks = new List<DateTime>();
            if (r.Peak != null)
                peaks.Add(r.Peak.Due);
            else
            {
                // (The forecast's beat or his offensive; not a lull's: a lull is always "72 hours after the last battle", so as forecast it
                // moves on with every hour and would keep every surge off for ever; a lull peak really planned is in r.Peak, a day ahead.)
                var (next, why) = NextPeak(sideId, ai);
                if (why != "a lull")
                    peaks.Add(next);
            }
            if (r.Anchored != null)
                peaks.Add(r.Anchored.Due);
            if (r.LastPeakDue != default)
                peaks.Add(r.LastPeakDue);
            foreach (EnemyLanding landing in ai.Landings)
                if (landing.Outcome == null && landing.PeakDue != default)
                    peaks.Add(landing.PeakDue);
            DateTime end = due.AddHours(PeakHours);
            foreach (DateTime p in peaks)
                if (end.AddDays(SurgeClearDays) > p && due < p.AddHours(PeakHours).AddDays(SurgeClearDays))
                    return false;
            return true;
        }

        // (F2) The surge's region now, from this plan's measure (RhythmState.Pace): see the class. Null: none.
        // (`near`: first the region with the most allied strength at sea from groups within SurgeNearNm of a group of his at sea,
        // under every other rule of the far pick (no group of his in it, in port or at sea, so the brake's "never where he sails" holds and his
        // region is measured as ever; outside his command and his post's sector, so the warning stays the Routine "Outside your command" line).
        // None qualifies: the far pick, as before (no battle lost, none added). NearHim: whether the near pick was taken.)
        internal (string Region, bool NearHim) SurgeRegion(SideAiState ai, bool near = false)
        {
            CommandTree tree = _state.Command;
            if (tree?.PlayerNode == null)
                return (null, false);
            var his = new List<GeoPoint>();
            var hisAtSea = new List<GeoPoint>();
            var hisRegions = new HashSet<string>();
            foreach (TaskForce t in _state.TaskForces)
                if (_state.IsPlayerSide(t.SideId) && t.Ships.Count > 0 && tree.NodeOf(t.Id) is CommandNode node && tree.Inside(node))
                {
                    GeoPoint at = !t.AtSea && t.PortId != null && _state.Base(t.PortId) is BaseDefinition port ? _state.Position(port) : t.Position;
                    his.Add(at);
                    if (t.AtSea)
                        hisAtSea.Add(at);
                    hisRegions.Add(RegionKey(_state, at));
                }
            int helper = tree.Help?.HelperId ?? 0;
            CommandNode postSector = tree.SectorOf(tree.PlayerNode);
            string Best(Func<HisGroup, bool> counts)
            {
                string best = null;
                double most = 0;
                foreach (RegionPace p in ai.Rhythm.Pace.Values.OrderBy(p => p.Region, StringComparer.Ordinal))
                {
                    if (p.Region == "" || SurgeNeverWhereHeSails && (hisRegions.Contains(p.Region) || p.Mine > 0) ||!(tree.SectorNode(p.Region) is CommandNode sector) || SurgeOutsideHisSector && (tree.Inside(sector) || sector == postSector))
                        continue;
                    double allied = 0;
                    foreach (HisGroup g in p.Groups)
                        if (!g.Mine && g.Id != helper && counts(g))
                            allied += g.Counted;
                    if (allied > most + 1e-9)
                        (best, most) = (p.Region, allied);
                }
                return best;
            }
            if (near && hisAtSea.Count > 0 && Best(g => hisAtSea.Any(h => GeoPoint.DistanceNm(h, g.At) <= SurgeNearNm)) is string close)
                return (close, true);
            return (Best(g => !SurgeAwayFromHim || his.All(h => GeoPoint.DistanceNm(h, g.At) >= SurgeAwayNm)), false);
        }

        // (F6) The surge over: one Routine line when a battle was fought in it.
        private void Told(Surge s)
        {
            if (s.Battles <= 0 || s.Told || SurgeToldOnlyOnLosses && s.EnemyLost <= 0 && s.Lost.Values.All(n => n <= 0))
                return;
            s.Told = true;
            string fleet = s.Lost.Where(l => l.Value > 0).OrderByDescending(l => l.Value).ThenBy(l => l.Key, StringComparer.Ordinal).Select(l => l.Key).FirstOrDefault()
                           ?? _state.Command?.FleetOf(_state.Command.SectorNode(s.Region))?.FleetId;
            int lost = fleet != null && s.Lost.TryGetValue(fleet, out int n) ? n : 0;
            string name = _state.Definition.fleets?.FirstOrDefault(f => f.id == fleet)?.name ?? "fleet";
            int index = _state.Sectors?.Index(s.Region) ?? -1;
            GeoPoint? at = index >= 0 ? _state.Sectors.Labels[index] : (GeoPoint?)null;
            _state.Tell(_state.PlayerSideId, SurgeLine(_state.Definition.sectors?.FirstOrDefault(x => x.id == s.Region)?.name ?? s.Region, name, lost, s.EnemyLost), MessageKind.Battle, MessageLevel.Routine, at, 0);
        }

        // (The line) "Heavy fighting in the Philippine Sea: the 7th Fleet South lost 2 ships, the enemy 3."
        public static string SurgeLine(string sea, string fleet, int lost, int enemy)
        {
            string bare = sea.StartsWith("the ", StringComparison.OrdinalIgnoreCase) ? sea.Substring(4) : sea;
            return $"Heavy fighting in the {bare}: the {fleet} lost {lost} ship{(lost == 1 ? "" : "s")}, the enemy {enemy}.";
        }

        // (F4, F6, from AfterBattle) A battle in the surge's region during it: counted (his side's ships sunk by fleet, the enemy's); true when it
        // was one, so that AfterBattle keeps it from his peak.
        private static bool SurgeBattle(CampaignState state, SideAiState ai, string enemySide, string region, BattlePlan plan, ICollection<string> destroyed)
        {
            if (!SurgeOn(state, ai, region) || !(SurgeUnderWay(state, ai) is Surge s))
                return false;
            s.Battles++;
            if (plan == null || destroyed == null)
                return true;
            CommandTree tree = state.Command;
            foreach (BattleUnit u in plan.Units)
            {
                if (u.Hull == null || u.Kind != BattleUnitKind.Ship && u.Kind != BattleUnitKind.Submarine || !destroyed.Contains(u.Tag))
                    continue;
                if (u.SideId == enemySide)
                    s.EnemyLost++;
                else if (state.IsPlayerSide(u.SideId) && !(SurgeCountsOnlyAllies && u.TaskForce != null && HisCommands(state, u.TaskForce)))
                {
                    string fleet = (u.TaskForce != null ? tree?.FleetOf(tree.NodeOf(u.TaskForce.Id))?.FleetId : null) ?? tree?.FleetOf(tree.SectorNode(region))?.FleetId ?? "";
                    s.Lost.TryGetValue(fleet, out int n);
                    s.Lost[fleet] = n + 1;
                }
            }
            return true;
        }

        // (F4) Whether a force of his side in a surge battle is his own command's (its heavy loss puts off his peak as ever).
        private static bool HisCommands(CampaignState state, TaskForce t) =>
            state.Command is CommandTree tree && tree.NodeOf(t.Id) is CommandNode node && tree.HasPost && tree.Inside(node);
    }

    // ((Rework P9, F) The battle elsewhere (AI/RhythmSurge): its number, when it was planned, its due time (its 24 h from then), whether it is
    // warned (rolled when planned), when it was aimed and its region (fixed then), its put-offs, whether it has begun; the losses of its battles
    // (Lost: his side's ships sunk by fleet id; EnemyLost; Battles fought) and whether its line was told. Null in an older save.)
    internal sealed class Surge
    {
        public int N, PutOff, Battles, EnemyLost;
        public DateTime PlannedAt, Due, AimedAt;
        public string Region;
        public bool Warned, Begun, Told;
        // (Near: rolled when planned (about 1 in 3), the near pick tried; NearHim: the near pick taken when aimed. False in an
        // older save: the far pick, as before.)
        public bool Near, NearHim;
        public readonly SortedDictionary<string, int> Lost = new SortedDictionary<string, int>(StringComparer.Ordinal);
    }
}
