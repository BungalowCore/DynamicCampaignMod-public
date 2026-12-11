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
    // (Rework P6, package A2, rules 1-4, 6, 9, 10, 16) The game master's big landings at its side's plan
    // (CampaignAI.Update, after the cast, before the commander; on the plan clock only, nothing per step):
    // - Next: one big landing open at a time; the next only once the last is settled. First a retry that is
    //   due (a beaten landing's place, once another big landing has been settled since and RetryWaitDays after its failure; the oldest first);
    //   then the campaign's list in its order (an entry not live, its target not his or its beach not landable, passed over and taken at the
    //   first plan it is); then the game master's own pick (OwnPick). A failed opening counts as the first try (OpeningRetries).
    // - (Package C) Beaches: a list entry's beach alone (LiveBeach), a listed port's alternative beach or, for an own pick, the best of the
    //   ranking in its region (Alternative: when held at most half as strongly as the port); decided here once (Prepare) and saved.
    // - Timing: until its force is made the landing re-times itself at each plan to the forecast peak
    //   (Rhythm.ForecastPeak; the first one far enough ahead for its sail and CreateAheadHours), its approach in the middle of the peak's 24 h;
    //   a counter-landing never sails within CounterLandingDays of his capture of its target.
    // - Create: CreateAheadHours before it sails, its WHOLE force made in its starting port (MakeForce: the first of the ports
    //   decided at its decision that passes the cast's test), keyed (InvasionTask.EnemyLandingKey), held in port until it sails; its peak anchored
    //   then (Rhythm.Anchor: Peak.FixedAt, around its target). No port passes: tried again at a later peak, LapseTries in a row and it lapses.
    // - Talks opening: its force called home at no cost (in port or at sea: InvasionTask.Keyed settles it called off); none is made meanwhile.
    // - Book: each settled big landing booked once in the list state (retries owed, places given up, lapsed ones taken up again).
    // Every roll is seeded by the side and the landing's number, and everything decided is saved on its record, so a reload replays it.
    internal static partial class EnemyLandings
    {
        // (Set: 4 hours, 3 days, a week. Proposed: the retry's half again and 2 escorts more
        // (stronger), lapsed after 2 tries with no starting port.)
        public const double CreateAheadHours = 4, CounterLandingDays = 3, RetryWaitDays = 7, RetryBattalionsTimes = 1.5;
        public const int RetryEscorts = 2, LapseTries = 2;

        // A big landing (the list's, an own pick, a retry) still open.
        public static bool OpenBig(EnemyLanding l) => l != null && l.Outcome == null && (l.Kind == EnemyLanding.Big || l.Kind == EnemyLanding.Retry);

        // The side's plan: see the class.
        public static void Plan(CampaignState state, CampaignAI cai, SideAiState ai)
        {
            // (Not in a world without sea regions (Rhythm.Paced: only the tests' frozen campaign): no peak to come with.)
            if (ai == null || cai == null || !Rhythm.RunsFor(state, ai.SideId) || !Rhythm.Paced(state))
                return;
            // ((Rework P8, package H: no landing list in the tutorial) None in a campaign whose data holds the enemy
            // (the tutorial), its hold lifted or not: no own pick either (AI/Hold).)
            if (Hold.InData(state))
                return;
            Book(state, ai);
            OpeningRetries(state, ai);
            if (state.WarWill.TalksOpen)
            {
                CallHome(ai);
                // ((P6, D) The distractions called off with it.)
                Distractions(state, cai, ai);
                return;
            }
            EnemyLanding open = ai.Landings.FirstOrDefault(OpenBig) ?? Next(state, cai, ai);
            if (open != null && open.GroupId == 0)
            {
                // (Not made yet: timed again to the peak; one whose making was missed (a plan skipped) timed afresh.)
                // ((Package D) Not timed again once its distraction has begun (made, or its arrivals decided), so that the
                // distraction shows itself 1-2 days before its approach as decided; its peak is anchored to its approach when its force is made.)
                bool held = state.Now < open.CreateAt && RecordOf(ai, open.DistractionKey) is EnemyLanding its && its.ForKey == open.Key && Begun(its);
                if (!held && (state.Now < open.CreateAt || state.Now > open.CreateAt.AddHours(1)))
                    Timing(state, cai, ai, open);
                if (state.Now >= open.CreateAt)
                    Create(state, cai, ai, open);
            }
            // ((P6, package D) Its distractions, once the big landing's timing is this plan's: EnemyLandings.Distractions.cs.)
            Distractions(state, cai, ai);
        }

        // --- What comes next --------------------------------------------------------------------------------------------------------

        private static EnemyLanding Next(CampaignState state, CampaignAI cai, SideAiState ai)
        {
            string side = ai.SideId;
            LandingListState list = ai.LandingList;
            List<EnemyLandingDefinition> entries = EnemyLandingPlaces.List(state.Definition, side);
            if (DueRetry(state, cai, ai, entries, settledSince: true) is EnemyLanding retried)
                return retried;
            if (TakeUp(state, cai, ai, entries, waited: true) is EnemyLanding again)
                return again;
            // (The list: those passed over that are live now first, in their order, then on from where it stands.)
            foreach (int i in list.PassedOver.ToList())
            {
                if (i < 0 || i >= entries.Count)
                {
                    list.PassedOver.Remove(i);
                    continue;
                }
                if (Entry(state, cai, ai, entries[i], i) is EnemyLanding made)
                {
                    list.PassedOver.Remove(i);
                    return made;
                }
            }
            while (list.Next < entries.Count)
            {
                int i = list.Next++;
                if (entries[i].Refused != null)
                    continue;
                if (Entry(state, cai, ai, entries[i], i) is EnemyLanding made)
                    return made;
                list.PassedOver.Add(i);
            }
            // (No end) The list used up: its own pick; none, a lapsed one taken up again even with nothing settled since; none,
            // a retry owed a week on even with no other landing since (P6 fix: nothing else to land on, so it never waits for good).
            return OwnPick(state, cai, ai) ?? TakeUp(state, cai, ai, entries, waited: false) ?? DueRetry(state, cai, ai, entries, settledSince: false);
        }

        // A retry due: a week gone by since its failure and (`settledSince`) another big landing come since (Book); the
        // oldest first. One whose place he no longer holds is dropped. A beach's alone by its cell.
        private static EnemyLanding DueRetry(CampaignState state, CampaignAI cai, SideAiState ai, List<EnemyLandingDefinition> entries, bool settledSince)
        {
            string side = ai.SideId;
            LandingListState list = ai.LandingList;
            foreach (LandingRetry retry in list.Retries.Where(r => !r.Lapsed).OrderBy(r => r.FailedAt).ToList())
            {
                bool due = (!settledSince || retry.SettledSince >= 1) && state.Now >= retry.FailedAt.AddDays(RetryWaitDays);
                // ((P6, C) A beach's alone: by its cell.)
                if (retry.TargetId == null)
                {
                    if (retry.CellId == null || BeachGone(state, cai, ai, retry.CellId))
                        list.Retries.Remove(retry);
                    else if (due && LiveBeach(state, cai, ai, retry.CellId, Listed(entries, retry.ListIndex)) is var (cell, at)
                             && Prepare(state, cai, ai, null, EnemyLanding.Retry, retry.ListIndex, 2, From(state, side, retry.ListIndex, null, entries), (cell, at)) is EnemyLanding retried)
                    {
                        list.Retries.Remove(retry);
                        return retried;
                    }
                    continue;
                }
                if (!(Live(state, ai, retry.TargetId) is BaseDefinition b))
                {
                    if (state.Base(retry.TargetId) == null || state.OwnerOf(retry.TargetId) == side || list.GivenUp.Contains(retry.TargetId))
                        list.Retries.Remove(retry);
                    continue;
                }
                if (!due)
                    continue;
                if (Prepare(state, cai, ai, b, EnemyLanding.Retry, retry.ListIndex, 2, From(state, side, retry.ListIndex, b.id, entries),
                            Alternative(state, cai, ai, b, Listed(entries, retry.ListIndex), retry.ListIndex)) is EnemyLanding made)
                {
                    list.Retries.Remove(retry);
                    return made;
                }
            }
            return null;
        }

        // A landing that lapsed or was called off, taken up again as it was (its kind and try): once another big landing is settled since
        // (`waited`), or with nothing else to land on.
        private static EnemyLanding TakeUp(CampaignState state, CampaignAI cai, SideAiState ai, List<EnemyLandingDefinition> entries, bool waited)
        {
            LandingListState list = ai.LandingList;
            foreach (LandingRetry retry in list.Retries.Where(r => r.Lapsed).OrderBy(r => r.FailedAt).ToList())
            {
                EnemyLanding was = RecordOf(ai, retry.FailedKey);
                // ((P6, C) A beach's alone: by its cell.)
                if (retry.TargetId == null)
                {
                    if (retry.CellId == null || BeachGone(state, cai, ai, retry.CellId))
                        list.Retries.Remove(retry);
                    else if (!(waited && retry.SettledSince < 1) && LiveBeach(state, cai, ai, retry.CellId, Listed(entries, retry.ListIndex)) is var (cell, at)
                             && Prepare(state, cai, ai, null, was?.Kind ?? EnemyLanding.Big, retry.ListIndex, was?.Attempt ?? 1, From(state, ai.SideId, retry.ListIndex, null, entries),
                                        (cell, at)) is EnemyLanding again)
                    {
                        list.Retries.Remove(retry);
                        return again;
                    }
                    continue;
                }
                if (!(Live(state, ai, retry.TargetId) is BaseDefinition b))
                {
                    if (state.Base(retry.TargetId) == null || state.OwnerOf(retry.TargetId) == ai.SideId || list.GivenUp.Contains(retry.TargetId))
                        list.Retries.Remove(retry);
                    continue;
                }
                if (waited && retry.SettledSince < 1)
                    continue;
                if (Prepare(state, cai, ai, b, was?.Kind ?? EnemyLanding.Big, retry.ListIndex, was?.Attempt ?? 1, From(state, ai.SideId, retry.ListIndex, b.id, entries),
                            Alternative(state, cai, ai, b, Listed(entries, retry.ListIndex), retry.ListIndex)) is EnemyLanding made)
                {
                    list.Retries.Remove(retry);
                    return made;
                }
            }
            return null;
        }

        // --- Beaches (package C) ---------------------------------------------------------------------------------------------------

        // (P6, C) A list entry taken now, if it is live: a port (Live), with its listed beach instead when that is held at most half as strongly
        // (Alternative); a beach alone (LiveBeach). Never a place owed a retry or given up. Null: not live, or no force or port for it.
        private static EnemyLanding Entry(CampaignState state, CampaignAI cai, SideAiState ai, EnemyLandingDefinition entry, int i)
        {
            LandingListState list = ai.LandingList;
            if (entry.Refused != null)
                return null;
            if (entry.target != null)
                return Live(state, ai, entry.target) is BaseDefinition b && !Owed(list, b.id)
                    ? Prepare(state, cai, ai, b, EnemyLanding.Big, i, 1, entry.from, Alternative(state, cai, ai, b, entry, i))
                    : null;
            string cellId = entry.beach?.CellId;
            return cellId != null && !OwedCell(list, cellId) && LiveBeach(state, cai, ai, cellId, entry) is var (cell, at)
                ? Prepare(state, cai, ai, null, EnemyLanding.Big, i, 1, entry.from, (cell, at))
                : null;
        }

        private static EnemyLandingDefinition Listed(List<EnemyLandingDefinition> entries, int i) => i >= 0 && i < entries.Count ? entries[i] : null;

        // (P6, C, my reading of "### The lists (P6)": "a beach entry [is skipped] while its region holds no port of his side"; and Ishikari Bay's
        // "no port of his on Hokkaido: its beachhead holds") A beach the side may land on now (EnemyLandings.BeachIn: his coastal cell, no port in
        // it to invade instead, a beach by the water there), not given up, and for a listed beach whose region held a port of his at the start,
        // only while he still holds one there (Hakata Bay's beachhead marches on Sasebo: skipped once Sasebo is lost); a region that held none
        // (Hokkaido) is landed on all the same, its beachhead holding. Its cell and beach; null: not live.
        private static (LandCell Cell, GeoPoint Beach)? LiveBeach(CampaignState state, CampaignAI cai, SideAiState ai, string cellId, EnemyLandingDefinition entry)
        {
            Invasions invasions = cai.Context.Invasions;
            LandCell cell = invasions?.Fronts?.On == true ? invasions.Fronts.Map?.Cell(cellId) : null;
            if (cell == null || ai.LandingList.GivenUp.Contains("cell:" + cellId))
                return null;
            CampaignDefinition definition = state.Definition;
            string defender = EnemyLandingPlaces.Defender(definition, ai.SideId);
            if (entry?.beach != null && definition.Region(entry.beach.region) is LandRegionDefinition region)
            {
                List<BaseDefinition> held = definition.bases.Where(b => b.kind != BaseKind.AirBase && b.side == defender && region.Contains(b.lat, b.lon)).ToList();
                if (held.Count > 0 && !held.Any(b => state.OwnerOf(b.id) == defender))
                    return null;
            }
            GeoPoint near = entry?.beach != null ? new GeoPoint(entry.beach.lat, entry.beach.lon) : cell.Centre;
            return BeachIn(state, invasions, ai.SideId, cell, near) is (GeoPoint beach, GeoPoint _) ? (cell, beach) : ((LandCell, GeoPoint)?)null;
        }

        // A beach retry's cell no longer worth keeping: gone, the lander's ground, or given up.
        private static bool BeachGone(CampaignState state, CampaignAI cai, SideAiState ai, string cellId)
        {
            LandFronts fronts = cai.Context.Invasions?.Fronts;
            LandCell cell = fronts?.On == true ? fronts.Map?.Cell(cellId) : null;
            return cell == null || fronts.OwnerOf(cell) == ai.SideId || ai.LandingList.GivenUp.Contains("cell:" + cellId);
        }

        // ((P6, C: "a beach instead of a listed port when the plan's rule says so": "a beach in the same region instead of a port when its
        // garrison is at most half the port's", proposed) For a landing on `port`: the beach it lands on instead, or null (the port): the listed
        // one (`entry`'s beach, its alternative), else the game master's own (an own pick, a retry of one: the best of Invasions.BeachRanking in
        // the port's land war region, from its starting ports, omniscient); taken when its whole defence (Invasions.DefenceOf: its coastal garrison
        // and the divisions there) is at most BeachOfPortShare of the port's garrison (PortAssaultTables.GarrisonBattalions). On a plan only.
        // (`listIndex`: only an own pick, OwnPick, looks for a beach of its own; a list entry without one, and an opening's retry (it fights the
        // battle ashore), land at the port.)
        private static (LandCell Cell, GeoPoint Beach)? Alternative(CampaignState state, CampaignAI cai, SideAiState ai, BaseDefinition port, EnemyLandingDefinition entry,
                                                                    int listIndex)
        {
            Invasions invasions = cai.Context.Invasions;
            LandFronts fronts = invasions?.Fronts;
            if (fronts?.On != true || port == null)
                return null;
            BaseDefinition main = state.Definition.ColocatedPort(port) ?? port;
            double most = BeachOfPortShare * PortAssaultTables.GarrisonBattalions(main.kind, state.IsDepot(main));
            (LandCell Cell, GeoPoint Beach)? found = null;
            if (entry?.beach != null)
            {
                if (entry.beach.CellId is string listed && LiveBeach(state, cai, ai, listed, entry) is var (cell, at))
                    found = (cell, at);
            }
            else if (entry == null && listIndex == EnemyLanding.OwnPick)
            {
                int portCell = fronts.PortCellOf(main.id);
                int region = portCell >= 0 ? fronts.RegionOf[portCell] : -1;
                double knots = LiftKnots(state, cai, ai.SideId);
                if (region < 0 || knots <= 0)
                    return null;
                List<GeoPoint> from = Ports(state, cai.Context.Orders?.Nav, ai.SideId, port, knots).Select(state.Position).ToList();
                string defender = EnemyLandingPlaces.Defender(state.Definition, ai.SideId);
                foreach (var (cell, beach, _) in invasions.BeachRanking(ai.SideId, from, c => fronts.RegionOf[c.Index] == region && fronts.OwnerOf(c) == defender
                                                                                                  && !ai.LandingList.GivenUp.Contains("cell:" + c.Id), omniscient: true))
                {
                    found = (cell, beach);
                    break;
                }
            }
            return found is var (c2, _) && invasions.DefenceOf(c2).Battalions <= most + 1e-9 ? found : null;
        }

        // A target the side may land on now: a base the other side holds, one a landing can take, not given up after a second defeat. Null: none
        // (a beach alone: LiveBeach).
        private static BaseDefinition Live(CampaignState state, SideAiState ai, string targetId)
        {
            if (targetId == null || !(state.Base(targetId) is BaseDefinition b) || !Invasions.Landable(b) || ai.LandingList.GivenUp.Contains(b.id))
                return null;
            string holder = state.OwnerOf(b.id);
            return holder != null && holder == EnemyLandingPlaces.Defender(state.Definition, ai.SideId) ? b : null;
        }

        // (The failed one is tried once more AFTER it, not sooner than a week.) A place owed a retry (or a lapsed landing's taking up):
        // no new landing on it but that one.
        private static bool Owed(LandingListState list, string targetId) => list.Retries.Any(r => r.TargetId == targetId);

        // ((P6, C) The same for a beach alone, by its cell.)
        private static bool OwedCell(LandingListState list, string cellId) => list.Retries.Any(r => r.TargetId == null && r.CellId == cellId);

        // The starting ports the data names for a list entry, an opening's retry, or none (an own pick).
        private static List<string> From(CampaignState state, string side, int listIndex, string targetId, List<EnemyLandingDefinition> entries) =>
            listIndex >= 0 && listIndex < entries.Count ? entries[listIndex].from
            : listIndex == EnemyLanding.OpeningRetry ? EnemyLandingPlaces.OpeningRetry(state.Definition, side, targetId)?.from : null;

        // (The game master's own pick after its list. East Asia and Hold the Gap: today's ranking (Commander.
        // Invade's): its own lost ports first (Lost, weighed by worth), then its objectives, then the rest, by the distance from its nearest
        // starting port x (1 + the defence it knows there) x luck; every base he holds that a landing can take from a port of the side's in reach,
        // never a "notObjectiveFor" one, never one given up. Red Tide and Red Storm Rising (his homeland spared: "outposts"): only the bases he
        // took (the side's own at the start) and his listed outposts, never his homeland. The first that a force can be made for.
        private static EnemyLanding OwnPick(CampaignState state, CampaignAI cai, SideAiState ai)
        {
            string side = ai.SideId;
            CampaignDefinition definition = state.Definition;
            string defender = EnemyLandingPlaces.Defender(definition, side);
            bool spared = EnemyLandingPlaces.Spared(definition, defender);
            NavGrid nav = cai.Context.Orders?.Nav;
            double knots = LiftKnots(state, cai, side);
            if (knots <= 0)
                return null;
            var objectives = new HashSet<string>(Victory.Objectives(state, side).Select(b => b.id));
            SideView view = cai.View(side);
            var rng = new Random(GroupTemplates.Seed($"{GroupTemplates.SeedOf(state)}:{side}:landing:{ai.Landings.Count + 1}:pick"));
            var ranked = new List<(BaseDefinition Base, int Rank, double Score)>();
            foreach (BaseDefinition b in definition.bases.OrderBy(b => b.id, StringComparer.Ordinal))
            {
                if (Live(state, ai, b.id) == null || b.IsObjectiveExemptFor(side) || Owed(ai.LandingList, b.id))
                    continue;
                if (spared && (!(b.side == side || EnemyLandingPlaces.Outpost(definition, defender, b)) || EnemyLandingPlaces.Homeland(definition, defender, b)))
                    continue;
                List<BaseDefinition> ports = Ports(state, nav, side, b, knots);
                if (ports.Count == 0)
                    continue;
                bool lost = b.side == side || ai.Conquered.Contains(b.id);
                int rank = lost ? 0 : objectives.Contains(b.id) ? 1 : 2;
                double nm = GeoPoint.DistanceNm(state.Position(ports[0]), state.Position(b));
                double luck = Commander.TargetLuckMin + (Commander.TargetLuckMax - Commander.TargetLuckMin) * rng.NextDouble();
                ranked.Add((b, rank, nm * (1 + cai.Commander.KnownDefence(view, b)) * (lost ? cai.Commander.WorthOf(b) : 1) * luck));
            }
            // ((P6 fix, performance) The beach (Alternative: a BeachRanking run) looked for only for the base whose force and port are
            // found at the port; a beach found, the landing decided again for it (the same key and rolls: the port's record dropped first), the
            // port's kept if none can be made for the beach.)
            foreach (var (b, _, _) in ranked.OrderBy(x => x.Rank).ThenBy(x => x.Score))
            {
                if (!(Prepare(state, cai, ai, b, EnemyLanding.Big, EnemyLanding.OwnPick, 1, null) is EnemyLanding made))
                    continue;
                (LandCell Cell, GeoPoint Beach)? beach = Alternative(state, cai, ai, b, null, EnemyLanding.OwnPick);
                if (beach == null)
                    return made;
                ai.Landings.Remove(made);
                return Prepare(state, cai, ai, b, EnemyLanding.Big, EnemyLanding.OwnPick, 1, null, beach)
                       ?? Prepare(state, cai, ai, b, EnemyLanding.Big, EnemyLanding.OwnPick, 1, null);
            }
            return null;
        }

        // The slowest speed of the side's landing ship classes (a landing sails at its landing ships'); 0: none.
        private static double LiftKnots(CampaignState state, CampaignAI cai, string side)
        {
            List<double> speeds = state.Definition.catalogue.Where(e => e.side == side && !e.aircraft && !e.ground && Lift(state, e.unit) > 0 && Exists(cai.Context.Catalog, e.unit))
                .Select(e => cai.Context.Catalog.ShipSpeedKnots(e.unit)).ToList();
            return speeds.Count > 0 ? speeds.Min() : 0;
        }

        // A big landing of `kind` on `target` decided now and saved (Decide: its key, twice his garrison, the warned roll): a retry stronger (half
        // again its battalions, RetryEscorts more escorts); its escorts by the defence the side knows there; its force's makeup (Compose: a navy
        // whose waters allow the target); its starting ports in order (PortsTried: those the data names first, in their order, then the side's
        // others in reach, those in its navy's waters first, the nearest first); its sail from the first to the approach; its timing. Null: no
        // force or no port for it (nothing kept).
        // ((P6, package C) `beach`: on that beach instead (a beach alone with `target` null, or the port's alternative: Alternative): its record
        // keeps its cell and beach and the port it stands in for (DecideBeach), its battalions twice the beach's defence, its escorts by the
        // defence near the beach (DefenceNear), its ports, sail and timing to the beach. The beach is decided here, on the plan, once.)
        private static EnemyLanding Prepare(CampaignState state, CampaignAI cai, SideAiState ai, BaseDefinition target, string kind, int listIndex, int attempt, List<string> from,
                                            (LandCell Cell, GeoPoint Beach)? beach = null)
        {
            string side = ai.SideId;
            Invasions invasions = cai.Context.Invasions;
            bool onBeach = beach != null && invasions != null;
            if (!onBeach && target == null)
                return null;
            EnemyLanding landing = onBeach ? DecideBeach(state, ai, invasions, beach.Value.Cell, beach.Value.Beach, target) : Decide(state, ai, target);
            landing.Kind = kind;
            landing.ListIndex = listIndex;
            landing.Attempt = attempt;
            bool stronger = kind == EnemyLanding.Retry;
            if (stronger)
                landing.Battalions = (int)Math.Ceiling(landing.Battalions * RetryBattalionsTimes);
            GeoPoint at = onBeach ? beach.Value.Beach : state.Position(target);
            string name = onBeach ? $"the beach {invasions.BeachPlace(beach.Value.Cell.Id)}" : target.name;
            BaseDefinition defence = onBeach ? DefenceNear(state, cai, side, at) : target;
            landing.Escorts = EscortsFor(defence != null ? cai.Commander.KnownDefence(cai.View(side), defence) : 0, stronger);
            Force force = Compose(state, cai, landing, side, at, name, defence, strict: true, out string refused);
            NavGrid nav = cai.Context.Orders?.Nav;
            List<BaseDefinition> ports = force == null ? new List<BaseDefinition>() : Ports(state, nav, side, at, force.Knots);
            if (force == null || ports.Count == 0)
            {
                ai.Landings.Remove(landing);
                return null;
            }
            var named = (from ?? new List<string>()).Select(id => ports.FirstOrDefault(p => p.id == id)).Where(p => p != null).Distinct().ToList();
            Cast cast = cai.Cast;
            bool Home(BaseDefinition p) => !cast.HomeWatersOn || cast.Home.Allows(side, force.Navy, state.Position(p));
            landing.PortsTried.AddRange(named.Concat(ports.Except(named).OrderBy(p => Home(p) ? 0 : 1)).Select(p => p.id));
            landing.SailHours = SailHours(state, nav, state.Base(landing.PortsTried[0]), at, force.Knots, onBeach);
            Timing(state, cai, ai, landing);
            return landing;
        }

        // (5 to 9 escorts by his defences) A big landing's escorts by the defence known there (Commander.Wanted); a retry's
        // RetryEscorts more, never above Commander.EscortMost (P6 fix: the 5 to 9 range holds for the retry too; its battalions carry the rest).
        internal static int EscortsFor(double knownDefence, bool retry) => Math.Min(Commander.EscortMost,Commander.Wanted(knownDefence) + (retry ? RetryEscorts : 0));

        // ((P6, C) Where a landing goes in: its beach, else its port's place.)
        internal static GeoPoint? Goal(CampaignState state, EnemyLanding landing) =>
            landing.CellId != null && landing.BeachPoint != null ? landing.BeachPoint : state.Base(landing.TargetId) is BaseDefinition b ? state.Position(b) : (GeoPoint?)null;

        // The hours on the map from a port to the approach of `target` (its sea route less Invasions.ApproachNm; (P6, C) a beach's, less
        // Invasions.BeachNm, where its battle comes) at `knots` (times the map's factor for ships, Movement.ShipMapFactor).
        private static double SailHours(CampaignState state, NavGrid nav, BaseDefinition port, GeoPoint to, double knots, bool beach)
        {
            GeoPoint from = state.Position(port);
            List<GeoPoint> route = nav?.FindPath(from, to);
            double nm = route != null && route.Count >= 2 ? NavGrid.LengthNm(route) : GeoPoint.DistanceNm(from, to);
            return Math.Max(0, nm - (beach ? Invasions.BeachNm : Invasions.ApproachNm)) / Math.Max(1, knots * Movement.ShipMapFactor);
        }

        // --- When ---------------------------------------------------------------------------------------------------------------------

        // Its sailing timed so that its approach falls in the middle of a peak: the forecast one (Rhythm.
        // ForecastPeak), or the first after it, a peak's interval on, that leaves its sail and CreateAheadHours from now, is no sooner than
        // CounterLandingDays after his capture of its target, and is a later peak than one whose port test failed (TriedPeakDue).
        private static void Timing(CampaignState state, CampaignAI cai, SideAiState ai, EnemyLanding landing)
        {
            DateTime earliest = state.Now.AddHours(CreateAheadHours);
            if (state.Base(landing.TargetId) is BaseDefinition target && state.CapturedAt.TryGetValue(target.id, out DateTime taken)
                && state.OwnerOf(target.id) == EnemyLandingPlaces.Defender(state.Definition, ai.SideId) && taken.AddDays(CounterLandingDays) > earliest)
                earliest = taken.AddDays(CounterLandingDays);
            DateTime sail = earliest;
            DateTime peak = cai.Rhythm.ForecastPeak(ai.SideId, ai);
            double every = Rhythm.Of(state).PeakEveryDays;
            for (int n = 0; n < 400; n++)
            {
                sail = peak.AddHours(Rhythm.PeakHours / 2 - landing.SailHours);
                if (sail >= earliest && (landing.TriedPeakDue == default || peak > landing.TriedPeakDue.AddHours(Rhythm.PeakHours)))
                    break;
                peak = peak.AddDays(every);
            }
            landing.PeakDue = peak;
            landing.SailAt = sail;
            landing.CreateAt = sail.AddHours(-CreateAheadHours);
        }

        // Its force made whole now in the first of its starting ports that passes the cast's test, sailing at SailAt; its sail
        // from that port measured again and its peak anchored to its approach (Rhythm.Anchor). None passes: a later peak; LapseTries in a row,
        // lapsed (taken up again once another is settled: Book).
        private static void Create(CampaignState state, CampaignAI cai, SideAiState ai, EnemyLanding landing)
        {
            TaskForce group = MakeForce(state, cai, landing, landing.SailAt, force: false, out string refused);
            if (group == null)
            {
                landing.PortTries++;
                landing.TriedPeakDue = landing.PeakDue;
                if (landing.PortTries >= LapseTries)
                {
                    landing.Outcome = EnemyLanding.Lapsed;
                    landing.Why = refused;
                    landing.SettledAt = state.Now;
                    return;
                }
                Timing(state, cai, ai, landing);
                return;
            }
            GeoPoint goal = Goal(state, landing) ?? group.Position;
            landing.SailHours = SailHours(state, cai.Context.Orders?.Nav, state.Base(landing.PortId), goal, Logistics.SpeedOf(group, cai.Context.Catalog), landing.CellId != null);
            cai.Rhythm.Anchor(ai.SideId, ai, landing, landing.SailAt.AddHours(landing.SailHours), goal);
        }

        // --- Talks, the books ---------------------------------------------------------------------------------------------------------

        // (Talks open) Each made landing's force called home at no cost: InvasionTask.Keyed settles it called off and sends it home (in port, it
        // stays and leaves by the cast's rules).
        private static void CallHome(SideAiState ai)
        {
            foreach (AiTask task in ai.Tasks)
                if (task is InvasionTask { EnemyLandingKey: string key, Homeward: false } keyed && RecordOf(ai, key) is EnemyLanding landing && landing.Outcome == null)
                    keyed.Homeward = true;
        }

        // At its first plan after the takeover: each opening landing of the side whose target the other side still holds counts
        // as the first try: one retry owed for it (ListIndex OpeningRetry), due by the rule of any retry.
        private static void OpeningRetries(CampaignState state, SideAiState ai)
        {
            LandingListState list = ai.LandingList;
            if (list.OpeningsChecked)
                return;
            list.OpeningsChecked = true;
            CampaignDefinition definition = state.Definition;
            foreach (string target in definition.invasions.Where(i => definition.forces.FirstOrDefault(f => f.name == i.landing)?.side == ai.SideId).Select(i => i.target).Distinct())
                if (state.Base(target) is BaseDefinition b && state.OwnerOf(b.id) is string holder && holder != ai.SideId && list.Retries.All(r => r.TargetId != b.id))
                    list.Retries.Add(new LandingRetry { TargetId = b.id, ListIndex = EnemyLanding.OpeningRetry, FailedAt = ai.TakeoverAt == default ? state.Now : ai.TakeoverAt });
        }

        // Each big landing settled since the last plan booked once: one more settled for every retry owed; beaten on its first try, a retry
        // owed; beaten on its second, its place given up for good; lapsed or called off, taken up again once another is settled.
        private static void Book(CampaignState state, SideAiState ai)
        {
            LandingListState list = ai.LandingList;
            foreach (EnemyLanding landing in ai.Landings)
            {
                if (landing.Booked || landing.Outcome == null || !(landing.Kind == EnemyLanding.Big || landing.Kind == EnemyLanding.Retry))
                    continue;
                landing.Booked = true;
                // ((P6 fix: next entry first, then the failed one) Only a landing that came counts as one since: fought (taken or
                // beaten) or turned home after it sailed; never one that lapsed for want of a port or was called off in port.)
                bool came = landing.Outcome == EnemyLanding.Taken || landing.Outcome == EnemyLanding.Beaten
                            || landing.Outcome == EnemyLanding.CalledOff && landing.GroupId != 0 && landing.SettledAt >= landing.SailAt;
                if (came)
                    foreach (LandingRetry owed in list.Retries)
                        owed.SettledSince++;
                string place = landing.Place();
                switch (landing.Outcome)
                {
                    case EnemyLanding.Beaten when landing.Attempt >= 2:
                        if (place != null && !list.GivenUp.Contains(place))
                            list.GivenUp.Add(place);
                        break;
                    case EnemyLanding.Beaten:
                        list.Retries.Add(new LandingRetry { FailedKey = landing.Key, TargetId = landing.TargetId, CellId = landing.CellId, ListIndex = landing.ListIndex, FailedAt = landing.SettledAt });
                        break;
                    case EnemyLanding.Lapsed:
                    case EnemyLanding.CalledOff:
                        list.Retries.Add(new LandingRetry
                        {
                            FailedKey = landing.Key, TargetId = landing.TargetId, CellId = landing.CellId, ListIndex = landing.ListIndex, FailedAt = landing.SettledAt, Lapsed = true,
                        });
                        break;
                }
            }
        }
    }
}
