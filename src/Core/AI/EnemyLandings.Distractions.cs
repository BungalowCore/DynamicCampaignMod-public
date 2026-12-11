using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

namespace DynamicCampaignMod.Core.AI
{
    // (Rework P6, package D, rules 8, 12-14) The game master's
    // distractions, at its side's plan (EnemyLandings.Plan, after its big landing's timing; on the plan clock only), each decided once, seeded
    // and saved (SideAiState.Distractions, apart from the big landings):
    // - When (D1): at most one open. Each big landing brings one, decided as soon as the landing is (DistractionKey on it), showing itself
    //   (ShowAt: a landing's or a feint's approach, the offensive's first day, the demonstration on its box) DistractionLeastHours to
    //   DistractionMostHours (seeded) before the landing's approach, in another area (DistractionAwayNm from its target); only places that can
    //   make it in time qualify, and it is made as early as that needs; until made it moves with its landing (ShowBeforeHours). It replaces a
    //   week's own not yet begun. In a week with no big landing (none open whose approach is within WeeklyDays): one, WeeklyDays on from the last
    //   one's ShowAt (the takeover's for the first), the weekly-only places (the far ones) too. The kind by a seeded roll among those possible
    //   (equal shares), the place by a seeded roll within it; in Career his own command's places first.
    // - (D2) A small real landing (SmallBattalions; package B's battle ashore, package C's beach with a beachhead that only holds): only a listed
    //   minor place (a beach, a minor port, an island airfield; his homeland's in Red Tide and Red Storm Rising), never one with a group of his in
    //   port at the decision; one there when it is at sea turns it home at no cost. Beaten: -5 (InvasionTask.Keyed); no retry.
    // - (D3) A feint at a listed decoy, made exactly as a big landing there (twice his garrison, its escorts by his defences, landing ships with
    //   the troops aboard, made whole in port 4 h before it sails): from FeintCheckNm out it turns home once a warship group of his that lay in
    //   port at its sailing is at sea within FeintFleetNm of it, or he has held a contact on it FeintSeenHours, and at FeintTurnNm with neither
    //   (TurnedBack, no war will; HisCause for the Admiralty). It never goes in (InvasionTask.Feint). Met and beaten or sunk: -5 as any landing,
    //   before its turn or on its way home after it (FeintCaught, once).
    // - (D4) A lane or depot offensive, OffensiveLeastDays-OffensiveMostDays (seeded) on his busiest trunk in the other area: up to
    //   OffensiveRaiders raiders on it (with an ordinary one there) and OffensiveBoats more boats, the cast's arrivals given their boxes once
    //   placed (Commander.Distractions); and one strike, in the day's base strike (Commander.StrikeBases: OffensiveDepot), at his depot in reach
    //   more than OffensiveDepotNm from the landing's target, none in reach: his farthest supplied naval base in reach. Never on a peak's day: one
    //   that would reach into a peak is shortened to end before it (not chosen under OffensiveShortestHours); a peak under way ends it.
    // - (D5) A fleet demonstration: a capital group by the cast's arrival rules (its approach from its port: the goal its box) to a listed box
    //   off a coast of his that a base of his sees (DemonstrationSeenNm), DemonstrationHours there; it fires only in its own defence (BattleOrders:
    //   it breaks away) and withdraws (home, then the removal rules) when a warship group of his comes within DemonstrationChallengeNm or it is hit.
    // Distractions come on top of the usual strength: their groups are never counted in a region's share nor a peak's (ArrivalPurpose.
    // Distraction, LaneTask.Distraction). Removal afterwards by the existing rules (a group he holds stays).
    internal static partial class EnemyLandings
    {
        // (Set: 1-2 days, a week, 4 battalions, 2-3 days, 48 h. Proposed: the 500 nm,
        // the feint's 120 nm, 300 nm, 6 h and 75 nm, the offensive's 2 raiders and 2 boats, its 1,000 nm, its 24 h lead and 12 h shortest, the
        // demonstration's 100 nm and 200 nm, its 24 h lead, the week's own decided 48 h ahead, looked for again after 12 h.)
        public const double DistractionLeastHours = 24, DistractionMostHours = 48, WeeklyDays = 7, DistractionAwayNm = 500, WeeklyAheadHours = 48, DistractionRetryHours = 12;
        public const int SmallBattalions = 4;
        public const double FeintCheckNm = 120, FeintFleetNm = 300, FeintSeenHours = 6, FeintTurnNm = 75;
        public const double OffensiveLeastDays = 2, OffensiveMostDays = 3, OffensiveDepotNm = 1000, OffensiveLeadHours = 24, OffensiveShortestHours = 12;
        // ((1.0.4: fewer lane raids and spawns far away, a lane offensive 1 boat) One boat, two before.)
        public const int OffensiveRaiders = 2, OffensiveBoats = 1;
        public const double DemonstrationHours = 48, DemonstrationChallengeNm = 100, DemonstrationSeenNm = 200, DemonstrationLeadHours = 24;

        // ((Package F: why no small landing came) Why a place of a distraction was not had (its kind, its place, why): the long run's
        // count only (GameMasterLongRunTests); nothing listens in the game.)
        internal static Action<string, string, string> DistractionRefused { get; set; }

        private static readonly string[] DistractionKinds = { EnemyLanding.SmallLanding, EnemyLanding.Feint, EnemyLanding.Offensive, EnemyLanding.Demonstration };

        public static bool IsDistraction(EnemyLanding d) => d != null && Array.IndexOf(DistractionKinds, d.Kind) >= 0;

        // Something of it made: its force, or its arrivals decided.
        private static bool Begun(EnemyLanding d) => d.GroupId != 0 || d.ArrivalIds.Count > 0;

        // ((P6, package E, the bait) Its lure point while it is open and something of it is made (Begun): a demonstration's box or an offensive's
        // lane middle (Point), else its landing's goal (a small landing's port or beach, a feint's decoy: Goal). Null otherwise. From saved fields
        // only, so nothing new is saved.)
        // ((Package E: the bait must not start too early) Only once something of it can be seen: a small landing's or a feint's force at
        // sea (made in port 4 h before it sails, out of his sight), an offensive or a demonstration from its ShowAt (its arrivals decided a day
        // before they show).)
        internal static GeoPoint? Lure(CampaignState state, EnemyLanding d)
        {
            if (d == null || d.Outcome != null || !IsDistraction(d) || !Begun(d))
                return null;
            bool shows = d.Kind == EnemyLanding.SmallLanding || d.Kind == EnemyLanding.Feint
                ? state.TaskForces.FirstOrDefault(t => t.Id == d.GroupId) is TaskForce force && force.AtSea
                : state.Now >= d.ShowAt;
            return shows ? d.Point ?? Goal(state, d) : null;
        }

        // The side's distractions at its plan: see the class.
        internal static void Distractions(CampaignState state, CampaignAI cai, SideAiState ai)
        {
            // (A turned feint home in port: its watch over, FeintCaught. One gone is left to FeintCaught: its sinking is seen where its task goes.)
            foreach (EnemyLanding d in ai.Distractions)
                if (d.Kind == EnemyLanding.Feint && d.Outcome == EnemyLanding.TurnedBack && !d.CaughtOrHome
                    && state.TaskForces.FirstOrDefault(t => t.Id == d.GroupId) is TaskForce home && !home.AtSea)
                    d.CaughtOrHome = true;
            foreach (EnemyLanding d in ai.Distractions.Where(d => d.Outcome == null).ToList())
                Advance(state, cai, ai, d);
            if (state.WarWill.TalksOpen)
                return;
            EnemyLanding open = ai.Distractions.FirstOrDefault(d => d.Outcome == null);
            EnemyLanding big = ai.Landings.FirstOrDefault(OpenBig);
            if (big != null && big.DistractionKey == null && big.SailAt != default)
            {
                // (The landing's own replaces the week's not yet begun; one under way is let run, the landing's then looked for at each plan.)
                if (open != null && open.ForKey == null && !Begun(open))
                {
                    End(state, ai, open, EnemyLanding.Lapsed, "the landing's own instead");
                    open = null;
                }
                if (open == null)
                    big.DistractionKey = DecideDistraction(state, cai, ai, big, default)?.Key ?? EnemyLanding.NoDistraction;
                return;
            }
            if (open != null || big != null && Approach(big) <= state.Now.AddDays(WeeklyDays))
                return;
            // (A week with no big landing: one, a week on from the last one shown.)
            DateTime last = ai.Distractions.Where(d => d.ShowAt != default && (Begun(d) || d.Outcome == null)).Select(d => d.ShowAt).DefaultIfEmpty(ai.TakeoverAt).Max();
            DateTime due = last.AddDays(WeeklyDays);
            if (state.Now < due.AddHours(-WeeklyAheadHours) || ai.LandingList.WeeklyTriedAt != default && state.Now < ai.LandingList.WeeklyTriedAt.AddHours(DistractionRetryHours))
                return;
            if (DecideDistraction(state, cai, ai, null, due) == null)
                ai.LandingList.WeeklyTriedAt = state.Now;
        }

        // A big landing's approach as timed now (its sail from its first port, or from its port once made).
        private static DateTime Approach(EnemyLanding big) => big.SailAt.AddHours(big.SailHours);

        // --- The decision (D1) ------------------------------------------------------------------------------------------------------------

        // One place a distraction may go (its kind, its listed entry's index (-1: the offensive's lane), its base, beach, point or lane).
        private sealed class Place
        {
            public string Kind;
            public int Index = -1;
            public BaseDefinition Target;
            public LandCell Cell;
            public GeoPoint Beach, At;
            public Commander.Lane Lane;
            public List<string> From;
            public bool Mine;
        }

        // A distraction decided now for `big` (shown DistractionLeastHours-DistractionMostHours before its approach, DistractionAwayNm from its
        // target), or for the week (`weeklyDue`: shown then or as soon after as it can be): the kinds in a seeded order among those with a place,
        // in Career his command's places first (the side's others when none of them can be had), each kind's places in a seeded order; the first
        // that can be had. Null: none.
        // (`kind`, `index`: only that kind, only that listed place (the tests'; F7 has no row for it).)
        internal static EnemyLanding DecideDistraction(CampaignState state, CampaignAI cai, SideAiState ai, EnemyLanding big, DateTime weeklyDue, string kind = null, int index = int.MinValue)
        {
            string side = ai.SideId;
            int n = ai.Distractions.Count + 1;
            var rng = new Random(GroupTemplates.Seed($"{GroupTemplates.SeedOf(state)}:{side}:distraction:{n}:pick"));
            GeoPoint? away = big != null ? Goal(state, big) : null;
            double before = big != null ? DistractionLeastHours + (DistractionMostHours - DistractionLeastHours) * rng.NextDouble() : 0;
            DateTime show = big != null ? Approach(big).AddHours(-before) : weeklyDue;
            if (big != null && show < state.Now)
                return null;
            List<Place> all = Places(state, cai, ai, big != null, away).Where(p => (kind == null || p.Kind == kind) && (index == int.MinValue || p.Index == index)).ToList();
            // ((Package D: "first" falls back) His own command's places first; none of them to be had in time, the side's others.)
            foreach (List<Place> places in new[] { all.Where(p => p.Mine).ToList(), all.Where(p => !p.Mine).ToList() })
            {
                List<string> kinds = DistractionKinds.Where(k => places.Any(p => p.Kind == k)).OrderBy(k => rng.Next()).ToList();
                // ((Rework P8, package T2 (g)) Each kind's places in their seeded order, drawn in the kinds' seeded order as before (nothing is
                // drawn after them: the same draws as when a kind's places were drawn only once it was tried).
                var ordered = new Dictionary<string, List<Place>>();
                foreach (string k in kinds)
                    ordered[k] = places.Where(p => p.Kind == k).OrderBy(p => rng.Next()).ToList();
                IEnumerable<string> styled = StyledKinds(state, cai, ai, big, kinds, ordered, out EnemyStyle.Kind style);
                // ((The guard: EnemyStyle.Stands) Count-neutral by its making: the same places in another order, the first that can be
                // had made, so one distraction is made with the style exactly where one is made without it, and nothing else.)
                if (style != EnemyStyle.Kind.None && !EnemyStyle.Stands(side, style, EnemyStyle.Move.Distraction, EnemyStyle.Move.Distraction, certain: true,
                                                                        "a distraction's kind", $"distraction:{n}", tell: false))
                    styled = kinds;
                var tried = new HashSet<string>();
                foreach (string k in styled)
                {
                    foreach (Place place in ordered[k])
                        if (Try(state, cai, ai, place, show, big == null, big, n) is EnemyLanding made)
                        {
                            made.ForKey = big?.Key;
                            made.ShowBeforeHours = before;
                            // ((Package L) The long run's count: a kind the style put ahead of the seeded order's first. (Only where the seeded order would really have made another kind: PlainPick.))
                            if (EnemyStyle.Turned != null && style != EnemyStyle.Kind.None && PlainPick(state, cai, ai, kinds, ordered, tried, k, made, show, big, n) != k)
                                EnemyStyle.Told(ai.SideId, style, $"a distraction's kind ({k})", $"distraction:{made.Key}");
                            return made;
                        }
                    tried.Add(k);
                }
            }
            return null;
        }

        // ((The distraction tally) The kind the seeded order without the style would have made, given that the
        // styled order made `made` and found every place of the kinds in `tried` refused: the first kind of `kinds` with a place to be had (a
        // kind already refused is passed; one not yet tried is tried here, its distraction taken back at once and the refusals' hook silent).
        // Asked only while the long run listens (EnemyStyle.Turned): nothing is kept, nothing changes in the game.
        private static string PlainPick(CampaignState state, CampaignAI cai, SideAiState ai, List<string> kinds, Dictionary<string, List<Place>> ordered, HashSet<string> tried,
                                        string made, EnemyLanding styled, DateTime show, EnemyLanding big, int n)
        {
            // (The styled distraction `styled` taken out of the side's list for the trial and put back at its place
            // after, so that the plain kinds are tried against the world as it stood before the styled one was made (nothing in the trial can
            // be refused only because of it).)
            int at = ai.Distractions.IndexOf(styled);
            if (at >= 0)
                ai.Distractions.RemoveAt(at);
            // ((The trial writes no other state) Try writes only its own new record (taken
            // back below) and the refusals' hook (silent here): LandingKind and Compose fill the trial record alone, KnownDefence, Ports and
            // SailHours only read; the one write outside it is Rhythm.NextPeak's r.OffensiveAt (an offensive's peak forecast, PeakDues), kept
            // and put back here, so the long run's game stays the real one.)
            var refused = DistractionRefused;
            DateTime offensiveAt = ai.Rhythm.OffensiveAt;
            DistractionRefused = null;
            try
            {
                foreach (string k in kinds)
                {
                    if (k == made)
                        return k;
                    if (tried.Contains(k))
                        continue;
                    foreach (Place place in ordered[k])
                        if (Try(state, cai, ai, place, show, big == null, big, n) is EnemyLanding trial)
                        {
                            if (ai.Distractions.Count > 0 && ReferenceEquals(ai.Distractions[ai.Distractions.Count - 1], trial))
                                ai.Distractions.RemoveAt(ai.Distractions.Count - 1);
                            return k;
                        }
                }
                return made;
            }
            finally
            {
                DistractionRefused = refused;
                ai.Rhythm.OffensiveAt = offensiveAt;
                if (at >= 0)
                    ai.Distractions.Insert(Math.Min(at, ai.Distractions.Count), styled);
            }
        }

        // ((Rework P8, package T2 (g): "the kind of P6's distraction by style among the kinds possible there") The kinds in their seeded order,
        // the area's admiral's half first, keeping that order inside each half: bold the small landing and the lane offensive, careful the feint
        // and the demonstration, a submariner the lane offensive; None as drawn. The area: the big landing's target's sector, else (the week's own)
        // the sector of the first place the seeded order would try.
        private static IEnumerable<string> StyledKinds(CampaignState state, CampaignAI cai, SideAiState ai, EnemyLanding big, List<string> kinds, Dictionary<string, List<Place>> ordered,
                                                       out EnemyStyle.Kind style)
        {
            style = EnemyStyle.Kind.None;
            if (kinds.Count < 2)
                return kinds;
            GeoPoint? at = big != null ? Goal(state, big) : ordered[kinds[0]].Count > 0 ? ordered[kinds[0]][0].At : (GeoPoint?)null;
            if (at == null)
                return kinds;
            style = EnemyStyle.Of(state, cai.Context.Catalog, ai.SideId, Rhythm.RegionKey(state, at.Value));
            string[] first = style switch
            {
                EnemyStyle.Kind.Bold => new[] { EnemyLanding.SmallLanding, EnemyLanding.Offensive },
                EnemyStyle.Kind.Careful => new[] { EnemyLanding.Feint, EnemyLanding.Demonstration },
                EnemyStyle.Kind.Submariner => new[] { EnemyLanding.Offensive },
                _ => null,
            };
            return first == null ? kinds : kinds.Where(first.Contains).Concat(kinds.Where(k => !first.Contains(k))).ToList();
        }

        // The places of every kind that pass the cheap tests now (no route searched): the listed small landings (a minor place or beach of
        // his, no group of his in port there; the weekly-only far ones only for the week's own), the listed feints' decoys he holds, his trunks
        // (the offensive), the listed demonstration boxes a base of his sees; for a big landing's, each DistractionAwayNm from its target.
        private static List<Place> Places(CampaignState state, CampaignAI cai, SideAiState ai, bool forLanding, GeoPoint? away)
        {
            string side = ai.SideId;
            CampaignDefinition definition = state.Definition;
            string defender = EnemyLandingPlaces.Defender(definition, side);
            Invasions invasions = cai.Context.Invasions;
            bool Far(GeoPoint p) => away == null || GeoPoint.DistanceNm(p, away.Value) >= DistractionAwayNm;
            var places = new List<Place>();
            List<EnemyDistractionDefinition> listed = EnemyLandingPlaces.Distractions(definition, side);
            for (int i = 0; i < listed.Count; i++)
            {
                EnemyDistractionDefinition e = listed[i];
                if (e.Refused != null || e.weekly && forLanding)
                {
                    if (e.kind == EnemyDistractionDefinition.Landing)
                        DistractionRefused?.Invoke(EnemyLanding.SmallLanding, e.name, e.Refused != null ? "refused at load" : "weekly only");
                    continue;
                }
                switch (e.kind)
                {
                    case EnemyDistractionDefinition.Landing:
                        if (e.target != null)
                        {
                            if (Live(state, ai, e.target) is BaseDefinition b && EnemyLandingPlaces.MinorPlace(definition, b) && !HisShipsIn(state, b) && Far(state.Position(b)))
                                places.Add(new Place { Kind = EnemyLanding.SmallLanding, Index = i, Target = b, At = state.Position(b), From = e.from, Mine = Mine(state, state.Position(b), b) });
                            else if (DistractionRefused != null)
                                DistractionRefused(EnemyLanding.SmallLanding, e.name, !(Live(state, ai, e.target) is BaseDefinition live) ? "not live" : !EnemyLandingPlaces.MinorPlace(definition, live)
                                                       ? "not a minor place" : HisShipsIn(state, live) ? "his ships in port" : "near the landing");
                        }
                        else if (e.beach?.CellId is string cellId && invasions?.Fronts?.On == true && invasions.Fronts.Map?.Cell(cellId) is LandCell cell
                                 && BeachIn(state, invasions, side, cell, new GeoPoint(e.beach.lat, e.beach.lon)) is (GeoPoint beach, GeoPoint _) && Far(beach))
                            places.Add(new Place { Kind = EnemyLanding.SmallLanding, Index = i, Cell = cell, Beach = beach, At = beach, From = e.from, Mine = Mine(state, beach) });
                        else
                            DistractionRefused?.Invoke(EnemyLanding.SmallLanding, e.name, "its beach not to be had");
                        break;
                    case EnemyDistractionDefinition.Feint:
                        if (state.Base(e.target) is BaseDefinition decoy && state.OwnerOf(decoy.id) == defender && Far(state.Position(decoy)))
                            places.Add(new Place { Kind = EnemyLanding.Feint, Index = i, Target = decoy, At = state.Position(decoy), From = e.from, Mine = Mine(state, state.Position(decoy), decoy) });
                        break;
                    case EnemyDistractionDefinition.Demonstration:
                        if (e.point?.Length == 2 && new GeoPoint(e.point[0], e.point[1]) is GeoPoint box && Far(box) && SeenFrom(state, defender, box) != null
                            && GroupTemplates.Of(state, side).Any(cai.Rhythm.CapitalTemplate))
                            places.Add(new Place { Kind = EnemyLanding.Demonstration, Index = i, At = box, Mine = Mine(state, box) });
                        break;
                }
            }
            foreach (Commander.Lane lane in cai.Commander.TrunksFor(cai.View(side), cai.Context) ?? new List<Commander.Lane>())
                if (Far(lane.Center))
                    places.Add(new Place { Kind = EnemyLanding.Offensive, Lane = lane, At = lane.Center, Mine = Mine(state, lane.Center) });
            return places;
        }

        // A distraction of `place`'s kind made there, shown at `show` (`weekly`: then or as soon after as it can be; else exactly then, or not
        // at all when it can't be had in time). Kept on the side and returned; null: none (nothing kept).
        private static EnemyLanding Try(CampaignState state, CampaignAI cai, SideAiState ai, Place place, DateTime show, bool weekly, EnemyLanding big, int n)
        {
            string side = ai.SideId;
            var rng = new Random(GroupTemplates.Seed($"{GroupTemplates.SeedOf(state)}:{side}:distraction:{n}:warned"));
            var d = new EnemyLanding
            {
                Key = $"{side}:distraction:{n}", Kind = place.Kind, ListIndex = place.Index, DecidedAt = state.Now, Warned = rng.NextDouble() < Rhythm.Of(state).Warned,
            };
            switch (place.Kind)
            {
                case EnemyLanding.SmallLanding:
                case EnemyLanding.Feint:
                    if (LandingKind(state, cai, ai, d, place, ref show, weekly) is string why)
                    {
                        DistractionRefused?.Invoke(place.Kind, place.Target?.name ?? place.Cell?.Id, why);
                        return null;
                    }
                    break;
                case EnemyLanding.Offensive:
                    if (!Offensive(state, cai, ai, d, place, ref show, weekly, big))
                    {
                        DistractionRefused?.Invoke(place.Kind, place.Lane?.Name, "a peak's day, too short or too late");
                        return null;
                    }
                    break;
                case EnemyLanding.Demonstration:
                    DateTime earliest = state.Now.AddHours(DemonstrationLeadHours);
                    if (weekly && show < earliest)
                        show = earliest;
                    if (show < earliest)
                    {
                        DistractionRefused?.Invoke(place.Kind, place.Index.ToString(), "too late");
                        return null;
                    }
                    d.Point = place.At;
                    d.LaneName = SeenFrom(state, EnemyLandingPlaces.Defender(state.Definition, side), place.At)?.name;
                    d.CreateAt = show.AddHours(-DemonstrationLeadHours);
                    d.EndAt = show.AddHours(DemonstrationHours);
                    break;
            }
            d.ShowAt = show;
            ai.Distractions.Add(d);
            return d;
        }

        // (D2, D3) A small landing or a feint decided as a big landing is (its size, its escorts by his defences, its force's makeup with a navy
        // whose waters allow it, its starting ports in order, its sail): a small landing SmallBattalions, a feint twice his
        // garrison at its decoy as a big landing there. Timed so that its approach is `show`; null when had, else why not: no force, no port, or
        // too late.
        private static string LandingKind(CampaignState state, CampaignAI cai, SideAiState ai, EnemyLanding d, Place place, ref DateTime show, bool weekly)
        {
            string side = ai.SideId;
            Invasions invasions = cai.Context.Invasions;
            bool onBeach = place.Cell != null;
            if (onBeach)
            {
                d.CellId = place.Cell.Id;
                d.BeachPoint = place.Beach;
            }
            else
                d.TargetId = place.Target.id;
            d.Battalions = d.Kind == EnemyLanding.Feint ? BigBattalions(state, place.Target) : SmallBattalions;
            GeoPoint at = place.At;
            string name = onBeach ? $"the beach {invasions?.BeachPlace(place.Cell.Id)}" : place.Target.name;
            BaseDefinition defence = onBeach ? DefenceNear(state, cai, side, at) : place.Target;
            d.Escorts = EscortsFor(defence != null ? cai.Commander.KnownDefence(cai.View(side), defence) : 0, retry: false);
            Force force = Compose(state, cai, d, side, at, name, defence, strict: true, out string refused);
            if (force == null)
                return $"no force ({refused})";
            NavGrid nav = cai.Context.Orders?.Nav;
            List<BaseDefinition> ports = Ports(state, nav, side, at, force.Knots);
            if (ports.Count == 0)
                return "no starting port in reach";
            var named = (place.From ?? new List<string>()).Select(id => ports.FirstOrDefault(p => p.id == id)).Where(p => p != null).Distinct().ToList();
            Cast cast = cai.Cast;
            bool Home(BaseDefinition p) => !cast.HomeWatersOn || cast.Home.Allows(side, force.Navy, state.Position(p));
            d.PortsTried.AddRange(named.Concat(ports.Except(named).OrderBy(p => Home(p) ? 0 : 1)).Select(p => p.id));
            d.SailHours = SailHours(state, nav, state.Base(d.PortsTried[0]), at, force.Knots, onBeach);
            DateTime earliest = state.Now.AddHours(CreateAheadHours + d.SailHours);
            if (weekly && show < earliest)
                show = earliest;
            if (show < earliest)
                return $"too late ({d.SailHours:0} h at sea)";
            d.SailAt = show.AddHours(-d.SailHours);
            d.CreateAt = d.SailAt.AddHours(-CreateAheadHours);
            return null;
        }

        // (D4) An offensive on `place`'s trunk: its days (seeded), its depot (or his farthest supplied naval base) in reach, shortened to end
        // before a peak it would reach into; false: on a peak's day, too short, or too late.
        private static bool Offensive(CampaignState state, CampaignAI cai, SideAiState ai, EnemyLanding d, Place place, ref DateTime show, bool weekly, EnemyLanding big)
        {
            DateTime earliest = state.Now.AddHours(OffensiveLeadHours);
            if (weekly && show < earliest)
                show = earliest;
            if (show < earliest)
                return false;
            var rng = new Random(GroupTemplates.Seed($"{GroupTemplates.SeedOf(state)}:{ai.SideId}:{d.Key}:days"));
            DateTime end = show.AddDays(rng.Next((int)OffensiveLeastDays, (int)OffensiveMostDays + 1));
            foreach (DateTime peak in PeakDues(state, cai, ai, big))
            {
                if (peak <= show && show < peak.AddHours(Rhythm.PeakHours))
                    return false;
                if (show < peak && peak < end)
                    end = peak;
            }
            if ((end - show).TotalHours < OffensiveShortestHours)
                return false;
            Commander.Lane lane = place.Lane;
            d.Point = lane.Center;
            d.LaneKey = lane.Key;
            d.LaneName = lane.Name;
            d.LanePoints.AddRange(lane.Barrier ?? new List<GeoPoint> { lane.Center });
            d.DepotId = OffensiveTarget(state, cai, ai, big != null ? Goal(state, big) : null, lane.Center)?.id;
            d.CreateAt = show.AddHours(-OffensiveLeadHours);
            d.EndAt = end;
            return true;
        }

        // The peaks the side knows of now: the one planned or under way, a landing's anchored one waiting, the big landing's, the next forecast.
        private static IEnumerable<DateTime> PeakDues(CampaignState state, CampaignAI cai, SideAiState ai, EnemyLanding big)
        {
            RhythmState r = ai.Rhythm;
            var dues = new List<DateTime>();
            if (r.Peak != null)
                dues.Add(r.Peak.Due);
            if (r.Anchored != null)
                dues.Add(r.Anchored.Due);
            if (big != null && big.PeakDue != default)
                dues.Add(big.PeakDue);
            dues.Add(cai.Rhythm.ForecastPeak(ai.SideId, ai));
            return dues.Distinct().OrderBy(x => x);
        }

        // (D4: "a depot of his more than 1,000 nm from the landing's target, inside that day's base strike; no depot in reach: his farthest supplied
        // naval base in reach instead") Of his depots a field of the side reaches (Rhythm.FieldReaches), the most important first (EnemyDepots),
        // more than OffensiveDepotNm from `away` (the landing's target; none for the week's own); none, his supplied naval base in reach farthest
        // from `away` (the lane's middle for the week's own). Null: none in reach.
        private static BaseDefinition OffensiveTarget(CampaignState state, CampaignAI cai, SideAiState ai, GeoPoint? away, GeoPoint lane)
        {
            string side = ai.SideId;
            bool His(BaseDefinition b) => state.OwnerOf(b.id) is string owner && state.IsPlayerSide(owner);
            BaseDefinition depot = (cai.Commander.DepotsFor(cai.View(side), cai.Context) ?? new List<BaseDefinition>())
                .FirstOrDefault(b => His(b) && (away == null || GeoPoint.DistanceNm(state.Position(b), away.Value) > OffensiveDepotNm) && cai.Rhythm.FieldReaches(side, state.Position(b)));
            if (depot != null)
                return depot;
            GeoPoint from = away ?? lane;
            return state.Definition.bases.Where(b => b.kind == BaseKind.NavalBase && His(b) && Supplied(cai, b))
                .OrderByDescending(b => GeoPoint.DistanceNm(state.Position(b), from)).ThenBy(b => b.id, StringComparer.Ordinal)
                .FirstOrDefault(b => cai.Rhythm.FieldReaches(side, state.Position(b)));
        }

        // ((D4: "his farthest supplied naval base") A base of his a supply lane of his side runs into or out of (LaneNetwork; no lanes known:
        // all). (Cast.Starved is the game master's own bases' test, its fuel against its targets.)
        private static bool Supplied(CampaignAI cai, BaseDefinition b) =>
            !(cai.Context.Lanes?.Network is LaneNetwork network) || network.Lanes.Any(l => l.ToId == b.id || l.FromId == b.id);

        // A group of the player's side in port at `b` (a distraction's landing never goes for a port where his ships lie).
        internal static bool HisShipsIn(CampaignState state, BaseDefinition b) =>
            b != null && state.TaskForces.Any(t => !t.AtSea && t.PortId == b.id && t.Ships.Count > 0 && t.Convoy == null && state.IsPlayerSide(t.SideId));

        // A base of `defender`'s within DemonstrationSeenNm of `at`, the nearest (the one a demonstration shows itself to); null: none.
        private static BaseDefinition SeenFrom(CampaignState state, string defender, GeoPoint at) =>
            state.Definition.bases.Where(b => state.OwnerOf(b.id) == defender && GeoPoint.DistanceNm(state.Position(b), at) <= DemonstrationSeenNm)
                .OrderBy(b => GeoPoint.DistanceNm(state.Position(b), at)).ThenBy(b => b.id, StringComparer.Ordinal).FirstOrDefault();

        // (Career: "distractions and the bait aim at his own command first") Whether `at` (its base `b`, else the base of his side nearest it)
        // lies in his own command. False outside Career or with no post.
        private static bool Mine(CampaignState state, GeoPoint at, BaseDefinition b = null)
        {
            CommandTree tree = Career.On(state) ? state.Command : null;
            if (tree == null || !tree.HasPost || tree.PlayerNode == null)
                return false;
            b ??= state.Definition.bases.Where(x => state.OwnerOf(x.id) is string owner && state.IsPlayerSide(owner))
                .OrderBy(x => GeoPoint.DistanceNm(state.Position(x), at)).ThenBy(x => x.id, StringComparer.Ordinal).FirstOrDefault();
            return b != null && tree.NodeOfBase(b.id) is CommandNode node && tree.Inside(node);
        }

        // --- Under way ---------------------------------------------------------------------------------------------------------------------

        // An open distraction at the plan: talks call it off; until begun it moves with its landing and is made at its time; then each kind's own.
        private static void Advance(CampaignState state, CampaignAI cai, SideAiState ai, EnemyLanding d)
        {
            if (state.WarWill.TalksOpen)
            {
                // (A landing's or a feint's force made turns home by CallHome (its task settles it called off); an offensive's boxes end; a
                // demonstration's group sails home; the rest called off here.)
                if ((d.Kind == EnemyLanding.SmallLanding || d.Kind == EnemyLanding.Feint) && Begun(d))
                    return;
                if (d.Kind == EnemyLanding.Offensive && Begun(d))
                {
                    EndOffensive(state, ai, d, "talks");
                    return;
                }
                if (d.Kind == EnemyLanding.Demonstration && state.TaskForces.FirstOrDefault(t => t.Id == d.GroupId) is TaskForce shown)
                    Rhythm.SendHome(state, ai, shown);
                End(state, ai, d, EnemyLanding.CalledOff, "talks");
                return;
            }
            if (!Begun(d))
            {
                if (d.ForKey != null)
                {
                    EnemyLanding big = RecordOf(ai, d.ForKey);
                    if (big == null || big.Outcome != null)
                    {
                        End(state, ai, d, EnemyLanding.Lapsed, "its landing over");
                        return;
                    }
                    // (Until made, it moves with its landing's approach.)
                    TimeSpan moved = Approach(big).AddHours(-d.ShowBeforeHours) - d.ShowAt;
                    if (moved != TimeSpan.Zero)
                    {
                        d.ShowAt += moved;
                        d.CreateAt += moved;
                        if (d.SailAt != default)
                            d.SailAt += moved;
                        if (d.EndAt != default)
                            d.EndAt += moved;
                    }
                }
                if (state.Now >= d.CreateAt)
                    Make(state, cai, ai, d);
                return;
            }
            switch (d.Kind)
            {
                case EnemyLanding.SmallLanding:
                    // (Never a port where his ships lie: one there when it is at sea, it turns home, no cost.)
                    if (state.TaskForces.FirstOrDefault(t => t.Id == d.GroupId) is TaskForce small && small.AtSea && TaskOf(state, small) is InvasionTask { Homeward: false } landing
                        && state.Base(d.TargetId) is BaseDefinition port && d.CellId == null && HisShipsIn(state, port))
                        landing.Homeward = true;
                    break;
                case EnemyLanding.Feint:
                    FeintTurn(state, cai.Context.Catalog, ai, d);
                    break;
                case EnemyLanding.Offensive:
                    if (state.Now >= d.EndAt || Rhythm.PeakUnderWay(state, ai) != null)
                        EndOffensive(state, ai, d, state.Now >= d.EndAt ? "its days run" : "a peak");
                    break;
                case EnemyLanding.Demonstration:
                    Demonstrate(state, cai.Context.Catalog, ai, d);
                    break;
            }
        }

        // Its force or its groups made now: a landing's or a feint's whole in port (MakeForce; a feint's task marked so); an offensive's raiders and
        // boats, a demonstration's capital group decided as the cast's arrivals (given their boxes once placed: Commander.Distractions). None to be
        // had: lapsed.
        private static void Make(CampaignState state, CampaignAI cai, SideAiState ai, EnemyLanding d)
        {
            string side = ai.SideId;
            switch (d.Kind)
            {
                case EnemyLanding.SmallLanding:
                case EnemyLanding.Feint:
                    TaskForce group = MakeForce(state, cai, d, d.SailAt, force: false, out string refused);
                    if (group == null)
                    {
                        End(state, ai, d, EnemyLanding.Lapsed, refused);
                        return;
                    }
                    if (d.Kind == EnemyLanding.Feint && TaskOf(state, group) is InvasionTask feint)
                        feint.Feint = true;
                    return;
                case EnemyLanding.Offensive:
                    string region = Rhythm.RegionKey(state, d.Point ?? default);
                    region = region == "" ? null : region;
                    int ordinary = ai.Tasks.OfType<LaneTask>().Count(l => l.Kind == Commander.LaneRaid && !l.Distraction && l.Lane == Commander.LaneRaid + ":" + d.LaneKey);
                    for (int i = ordinary; i < OffensiveRaiders; i++)
                        if (DistractionArrival(state, cai, side, region, d.Point, raider: true) is Arrival raider)
                        {
                            raider.Box = Commander.LaneRaid + ":" + d.LaneKey;
                            d.ArrivalIds.Add(raider.Id);
                        }
                    for (int i = 0; i < OffensiveBoats; i++)
                        if (DistractionArrival(state, cai, side, region, d.Point, raider: false) is Arrival boat)
                        {
                            boat.Box = "lane:" + d.LaneKey;
                            d.ArrivalIds.Add(boat.Id);
                        }
                    if (d.ArrivalIds.Count == 0)
                        End(state, ai, d, EnemyLanding.Lapsed, "no raider or boat to be had");
                    return;
                case EnemyLanding.Demonstration:
                    Arrival capital = cai.Cast.Decide(side, null, ArrivalPurpose.Distraction, goal: d.Point, allow: cai.Rhythm.CapitalTemplate,
                                                         his: d.Point is GeoPoint at && Mine(state, at));
                    if (capital == null)
                    {
                        End(state, ai, d, EnemyLanding.Lapsed, "no capital group to be had");
                        return;
                    }
                    capital.Box = LaneTask.Demonstration + ":" + d.Key;
                    d.ArrivalIds.Add(capital.Id);
                    return;
            }
        }

        // (D4: "placed by the cast where short") A raider (a light surface group, as RaidTrunks sends, else a submarine group) or a boat for an
        // offensive's trunk at `goal` in `region`: the cast's arrival by its rules (in open ocean a submarine), never a capital or patrol group.
        private static Arrival DistractionArrival(CampaignState state, CampaignAI cai, string side, string region, GeoPoint? goal, bool raider)
        {
            Rhythm rhythm = cai.Rhythm;
            bool Boat(GroupTemplateDefinition t) => !rhythm.CapitalTemplate(t) && !Rhythm.PatrolTemplate(t) && t.kind == "submarine";
            bool Light(GroupTemplateDefinition t) => !rhythm.CapitalTemplate(t) && !Rhythm.PatrolTemplate(t) && t.kind != "submarine" && t.Least <= Commander.LightRaidShips;
            // ((P9) One in his own command (Mine) drawn on his command's own numbering.)
            bool his = goal is GeoPoint at && Mine(state, at);
            Arrival arrival = null;
            if (raider)
            {
                arrival = cai.Cast.Decide(side, region, ArrivalPurpose.Distraction, goal: goal, allow: Light, his: his);
                if (arrival != null && arrival.Classes.Count > Commander.LightRaidShips)
                {
                    cai.Memory(side).Arrivals.Remove(arrival);
                    arrival = null;
                }
            }
            return arrival ?? cai.Cast.Decide(side, region, ArrivalPurpose.Distraction, "submarine", goal, allow: Boat, his: his);
        }

        // (D3) A feint at sea, at each plan: his warship groups in port when it put to sea taken once (HisInPort); his contact on it timed
        // (SeenSince); from FeintCheckNm off its decoy it turns home once one of those groups is at sea within FeintFleetNm of it, or he has held it
        // FeintSeenHours (his groups the cause: HisCause), else at FeintTurnNm. Turned back: no war will for the turn (WarWillCounted), home by its
        // task (Keyed); beaten or sunk on its way home: -5 once (FeintCaught).
        private static void FeintTurn(CampaignState state, IUnitCatalog catalog, SideAiState ai, EnemyLanding d)
        {
            if (!(state.TaskForces.FirstOrDefault(t => t.Id == d.GroupId) is TaskForce group) || !(TaskOf(state, group) is InvasionTask { Homeward: false } task) || !group.AtSea
                || !(state.Base(d.TargetId) is BaseDefinition decoy))
                return;
            if (!d.Snapped)
            {
                d.Snapped = true;
                d.HisInPort.AddRange(state.TaskForces.Where(t => !t.AtSea && state.IsPlayerSide(t.SideId) && SurfaceWarships(state, catalog, t)).Select(t => t.Id));
            }
            // ((Package E) With the fog of war off he sees it all the way: held from its sailing, as no contact is ever made then.)
            bool seen = !state.Definition.fogOfWar || state.PlayerSideId is string player && state.IntelOf(player).Contacts.ContainsKey(group.Id);
            d.SeenSince = !seen ? default : d.SeenSince == default ? state.Now : d.SeenSince;
            double nm = GeoPoint.DistanceNm(group.Position, state.Position(decoy));
            if (nm > FeintCheckNm)
                return;
            string why = null;
            if (state.TaskForces.Any(t => t.AtSea && d.HisInPort.Contains(t.Id) && GeoPoint.DistanceNm(t.Position, group.Position) <= FeintFleetNm))
                why = "his fleet came out";
            else if (d.SeenSince != default && (state.Now - d.SeenSince).TotalHours >= FeintSeenHours)
                why = "he held it";
            d.HisCause = why != null;
            if (why == null && nm > FeintTurnNm)
                return;
            task.WarWillCounted = true;
            Settle(state, ai, task, EnemyLanding.TurnedBack, why ?? "its decoy reached");
            task.Homeward = true;
        }

        // A warship group of his on the surface: not a convoy, with a ship that is neither a submarine nor a landing ship.
        private static bool SurfaceWarships(CampaignState state, IUnitCatalog catalog, TaskForce t) =>
            t.Convoy == null && t.Ships.Any(h => !catalog.IsSubmarine(h.UnitIni) && Lift(state, h.UnitIni) == 0);

        // (D4) The offensive over: its groups' boxes end now (home, then the removal rules), its arrivals not placed dropped.
        private static void EndOffensive(CampaignState state, SideAiState ai, EnemyLanding d, string why)
        {
            foreach (Arrival arrival in ai.Arrivals.Where(a => d.ArrivalIds.Contains(a.Id)).ToList())
            {
                if (arrival.GroupId == 0)
                {
                    ai.Arrivals.Remove(arrival);
                    continue;
                }
                arrival.Sent = true;
                if (ai.TaskOf(arrival.GroupId) is LaneTask { Distraction: true } box && box.Until > state.Now)
                    box.Until = state.Now;
            }
            // ((Package E: on top of the usual strength after its end too) Its groups at sea home, as the class says, not left free
            // there (GroupIds: its arrivals' records go after the cast's 48 h).)
            foreach (int id in d.GroupIds)
                if (state.TaskForces.FirstOrDefault(t => t.Id == id) is TaskForce raider && raider.AtSea && !(ai.TaskOf(raider.Id) is ReturnTask))
                    Rhythm.SendHome(state, ai, raider);
            End(state, ai, d, EnemyLanding.Over, why);
        }

        // (D5) A demonstration at each plan: its capital group not yet placed a day after it should show itself, lapsed; sunk, beaten; a warship
        // group of his within DemonstrationChallengeNm, or the group hit (a ship lost or damaged), it withdraws (TurnedBack: home, away from him);
        // its box's hours shown (its task over), over.
        private static void Demonstrate(CampaignState state, IUnitCatalog catalog, SideAiState ai, EnemyLanding d)
        {
            Arrival arrival = ai.Arrivals.FirstOrDefault(a => d.ArrivalIds.Contains(a.Id));
            int groupId = d.GroupId != 0 ? d.GroupId : arrival?.GroupId ?? 0;
            if (groupId == 0)
            {
                if (state.Now >= d.ShowAt.AddHours(DemonstrationLeadHours))
                {
                    if (arrival != null)
                        ai.Arrivals.Remove(arrival);
                    End(state, ai, d, EnemyLanding.Lapsed, "never placed");
                }
                return;
            }
            if (!(state.TaskForces.FirstOrDefault(t => t.Id == groupId) is TaskForce group))
            {
                End(state, ai, d, EnemyLanding.Beaten, "sunk");
                return;
            }
            // (Placed, its box not given yet: the commander's plan gives it; refused (no way there), lapsed and left to the removal rules.)
            if (d.GroupId == 0)
            {
                if (arrival?.Sent == true)
                    End(state, ai, d, EnemyLanding.Lapsed, "no way to its box");
                return;
            }
            TaskForce challenger = state.TaskForces.Where(t => t.AtSea && state.IsPlayerSide(t.SideId) && SurfaceWarships(state, catalog, t)
                                                               && GeoPoint.DistanceNm(t.Position, group.Position) <= DemonstrationChallengeNm)
                .OrderBy(t => GeoPoint.DistanceNm(t.Position, group.Position)).FirstOrDefault();
            bool hit = arrival != null && group.Ships.Count < arrival.Classes.Count || group.Ships.Any(h => h.Damage > 0);
            if (challenger != null || hit)
            {
                Rhythm.SendHome(state, ai, group, challenger?.Position);
                End(state, ai, d, EnemyLanding.TurnedBack, challenger != null ? "challenged" : "struck");
                return;
            }
            if (!(ai.TaskOf(group.Id) is LaneTask { Kind: LaneTask.Demonstration }))
            {
                // ((Package E) Home, as the class says, not left free at sea.)
                if (group.AtSea && !(ai.TaskOf(group.Id) is ReturnTask))
                    Rhythm.SendHome(state, ai, group);
                End(state, ai, d, EnemyLanding.Over, "its hours shown");
            }
        }

        // A distraction settled: its outcome, why, when.
        private static void End(CampaignState state, SideAiState ai, EnemyLanding d, string outcome, string why)
        {
            if (d.Outcome != null)
                return;
            d.Outcome = outcome;
            d.Why = why;
            d.SettledAt = state.Now;
        }

        // --- Read by others -----------------------------------------------------------------------------------------------------------------

        // ((Package E) Whether `groupId` is a group placed for one of the side's distractions (EnemyLanding.GroupIds), open or over.)
        internal static bool DistractionGroup(SideAiState ai, int groupId)
        {
            if (ai == null || ai.Distractions.Count == 0)
                return false;
            foreach (EnemyLanding d in ai.Distractions)
                if (d.GroupIds.Contains(groupId))
                    return true;
            return false;
        }

        // (D4, Commander.StrikeBases) The depot an offensive of the side's under way strikes, not yet struck since it began; null: none.
        internal static BaseDefinition OffensiveDepot(CampaignState state, SideAiState ai)
        {
            if (ai == null || ai.Distractions.Count == 0)
                return null;
            foreach (EnemyLanding d in ai.Distractions)
                if (d.Kind == EnemyLanding.Offensive && d.Outcome == null && d.DepotId != null && state.Now >= d.ShowAt && state.Now < d.EndAt
                    && state.Base(d.DepotId) is BaseDefinition b && (!ai.StruckBases.TryGetValue(b.id, out DateTime struck) || struck < d.ShowAt))
                    return b;
            return null;
        }

        // ((D3, package D) A feint that turned home (TurnedBack, at no cost) and is then beaten in a battle (Rhythm.AfterBattleOrders:
        // the side lost) or sunk to its last ship (its task gone with its group: CampaignAI's step, Commander.PlanRound) before it is home: -5 to
        // its side, once, as any landing met and beaten (WarWill.FeintCaught); CaughtOrHome ends the watch. Anything else: nothing. A loop over
        // the side's few distractions, only when a group is beaten or a task's group gone.
        internal static void FeintCaught(CampaignState state, SideAiState ai, int groupId, string how)
        {
            if (ai == null || groupId == 0 || ai.Distractions.Count == 0)
                return;
            foreach (EnemyLanding d in ai.Distractions)
                if (d.GroupId == groupId && d.Kind == EnemyLanding.Feint && d.Outcome == EnemyLanding.TurnedBack && !d.CaughtOrHome)
                {
                    d.CaughtOrHome = true;
                    WarWill.FeintCaught(state, ai.SideId, state.Base(d.TargetId)?.name, how);
                }
        }

        // (D3, the Admiralty: "it counts as stopped only when his groups caused the turn, otherwise the order lapses without penalty") Whether
        // `groupId` is a game master's feint that turned home by itself.
        internal static bool FeintTurnedByItself(CampaignState state, int groupId)
        {
            if (groupId == 0)
                return false;
            foreach (SideAiState ai in state.AiSides.Values)
                if (ai != null)
                    foreach (EnemyLanding d in ai.Distractions)
                        if (d.GroupId == groupId && d.Kind == EnemyLanding.Feint && d.Outcome == EnemyLanding.TurnedBack && !d.HisCause)
                            return true;
            return false;
        }
    }
}
