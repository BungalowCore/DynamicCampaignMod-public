using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.AI;
using DynamicCampaignMod.Core.Geo;

namespace DynamicCampaignMod.Core.BattleAI
{
    // (0.25, Battle AI overhaul, package F: the carrier ops commander, which
    // decides what goes up, what stays up and organises all of the aircraft; the computer side only, its carriers,
    // light carriers and airfields; ALL of the game's deck logic taken over; the game's own deck limits; scout survival)
    //
    // What the game does on its own (the game's code, 0.8.5, AI.HandleCarrierFunctions every 10 s): one AEW kept up (CheckAEWLaunch), a CAP of
    // clamp(raids + anti-ship missiles its table holds, 2, 2 x raids) (CheckCAPLaunch, which also sends home a CAP without night sensors at
    // night), up to four interceptors a cycle against raids inside its defence zone (MaintainAirDefence, which also gives its CAP and
    // interceptors the raids to shoot at), one patrol aircraft (CheckMPALaunch); no relief (a station empties when its aircraft reaches
    // bingo, then the next cycle launches another, readied from scratch), no alert on deck, no reserve, and every count blind to the strikes
    // and hunts drawing on the same deck.
    //
    // At each look of the side's air commander (AirCommander.Plan, after the CAP's axes and before its searches and strikes), for each deck
    // whose deck logic is its own (DeckPicture.Planned: the Game layer stops the game's own AEW, CAP, interceptor and patrol launches on
    // it, Patches/DeckLaunchPatch, and keeps the rest of HandleCarrierFunctions: its night rule, its CAP's targets, its patrol's
    // classifications), by the deck's navy (Doctrine.Of(deck.Nation), else the side's):
    // 1. The threat (Level, from its side's own tracks only): a raid (an air contact its table holds live within RaidWatchFactor x
    //    InterceptNm of its decks and ships, or, for a doctrine that keeps its scouts under its CAP, fighters closing on one of them), the
    //    enemy known (a surface force it has classified within SurfaceThreatNm, an air contact not older than StaleMinutes within
    //    StaleAirFactor x InterceptNm), or quiet.
    // 2. Interceptors (Scramble), side-wide in a raid: ScramblePerRaider for each raider, less those up and launching; its decks nearest
    //    the raid first launch their fighters held on deck alert (the game's readied launch let go), then more fighters beyond the
    //    doctrine's reserve, readied the game's own way. Once the raid has been gone RecallAfterMinutes, its interceptors not on one of
    //    the air commander's intercepts are sent home.
    // 3. Stations (Stations: AEW, CAP, a patrol aircraft) each at the doctrine's count for the threat: an aircraft due (its bingo within
    //    its relief's lead: the loadout's ready-up, LaunchMinutes, the transit to its station at TransitKn, and ReliefMarginMinutes) no
    //    longer covers it, so its relief is launched in time to be on station before it must leave; the commander's launches still on
    //    the deck count as covering (no runaway launches); the one relieved is sent home once its relief has been up its transit's time;
    //    one that will be due within ReliefHoldMinutes keeps its relief aboard (Holds).
    // 4. Deck alert (Alerts): AlertUp / AlertUpThreat fighters readied and held on deck (the game's PendingLaunchTask with its launch held:
    //    Alert 5), made up again after a scramble; at night only fighters seeing air targets at night (the game's own CAP test).
    // 5. Reserve: FighterReserve fighters kept aboard (Holds).
    // Every aircraft aboard is then in exactly one place: up on its station, on deck alert or readying (the commander's launch tasks: no
    // longer counted aboard by the game), held aboard (Holds: taken off the counts here), or free; the air commander's searches, strikes
    // and escorts and the ASW commander's hunts draw only on the free (no double booking: one owner of each deck's aircraft).
    // 6. Scouts (Scouts, any side's scout up: its decks' AEW and patrol aircraft, its searches, the spotters it launched, a campaign
    //    spotter such as a Bear-D orbiting from a campaign flight): one seeing hostile fighters (identified, or unidentified fast movers)
    //    closing within ScoutThreatNm backs off ScoutFleeNm at full speed (its radar keeps its track from further out), home under the
    //    CAP for a doctrine that keeps its scouts under it, and goes back to its station, way or orbit once ScoutClearMinutes have passed
    //    without; a spotter lost, leaving or due is replaced from the deck nearest its orbit holding a scout able to reach it (a campaign
    //    spotter only where a deck of the battle has one), launched in time to be there before it must leave; a station's AEW or patrol
    //    aircraft is replaced by its station's count (3.).
    internal static class DeckCommander
    {
        // A launch takes LaunchMinutes from the end of its ready-up to the air; the transit to a station is flown at TransitKn; a relief's
        // aircraft is kept aboard once the one it relieves is due within ReliefHoldMinutes more. A scout backs off from a contact closing
        // (its course within ClosingDeg of the bearing to it; any within CloseInShare of ScoutThreatNm), an unidentified one counting as a
        // fighter at FastMoverKn or more, turns again only once the way out turns FleeTurnDeg, and goes back ScoutClearMinutes after the
        // last. Interceptors are sent home RecallAfterMinutes after the last raid.
        public const double LaunchMinutes = 5, TransitKn = 300, ReliefHoldMinutes = 45, ClosingDeg = 45, CloseInShare = 0.5, FastMoverKn = 350,
                            FleeTurnDeg = 30, ScoutClearMinutes = 3, RecallAfterMinutes = 10, UnknownReadyUpMinutes = 30;
        // The game's AEW station at AewShareOfCap of the CAP's radius (AI.UpdateAirStations), its patrol aircraft's at DefaultMpaNm
        // (FlightDeck._currentMPARadius), kept inside MpaShareOfCap of the CAP's radius for a doctrine that keeps its scouts under its CAP.
        public const double AewShareOfCap = 0.67, DefaultMpaNm = 100, MpaShareOfCap = 0.8, HeloAewNm = 10, ReachMarginNm = 30;
        // A replacement spotter flies its orbit at most MaxOrbitLaps times (then home, and is replaced in its turn), out of OrbitRadiusShare
        // of its radius.
        public const int MaxOrbitLaps = 20;
        public const double OrbitRadiusShare = 0.8;

        // `picture`'s decks' plans and its scouts at this look, its memory `air`, the side's doctrine `side` (each deck by its own navy's).
        // The decks' counts are taken down by what is launched and held (the searches, strikes and hunts after it draw on the rest).
        public static IReadOnlyList<CommandOrder> Plan(BattlePicture picture, AirMemory air, Doctrine side)
        {
            var orders = new List<CommandOrder>();
            double now = picture.Minutes;
            foreach (AircraftPicture a in picture.Aircraft)
                if (!air.FirstSeen.ContainsKey(a.Key))
                    air.FirstSeen[a.Key] = now;
            foreach (string gone in air.FirstSeen.Keys.Where(k => picture.Aircraft.All(a => a.Key != k)).ToList())
                air.FirstSeen.Remove(gone);
            List<DeckPicture> decks = picture.Decks.Where(x => x.Planned && x.Working).ToList();
            List<ContactPicture> scoutThreats = side.ScoutsUnderCap ? ScoutThreats(picture, side).Select(t => t.Threat).Distinct().ToList() : new List<ContactPicture>();
            var (level, raiders, why) = Level(picture, side, scoutThreats);
            if (level == AirThreat.Raid)
                air.RaidAt = now;
            if (decks.Count > 0)
            {
                Scramble(picture, air, side, decks, raiders, orders);
                foreach (DeckPicture deck in decks.OrderBy(x => x.Tag, StringComparer.Ordinal))
                {
                    Doctrine d = string.IsNullOrEmpty(deck.Nation) ? side : Doctrine.Of(deck.Nation);
                    bool notHere = level == AirThreat.Threat && !EnemyKnownAt(picture, side, deck);
                    AirThreat its = notHere ? AirThreat.Quiet : level;
                    foreach (DeckTask task in new[] { DeckTask.Aew, DeckTask.Cap, DeckTask.Mpa })
                        Station(picture, air, d, deck, task, its, orders);
                    Alerts(picture, d, deck, its, orders);
                    HoldFighters(deck, d.FighterReserve);
                    Mix(picture, air, d, deck, orders);
                    // (Logged once a change of its threat level or of what it wants: not the raid's numbers, which change every look.)
                    string plan = $"by {d.Name} doctrine AEW {Want(d, DeckTask.Aew, its)}, CAP {Want(d, DeckTask.Cap, its)}, patrol {Want(d, DeckTask.Mpa, its)} on station, "
                                  + $"{Want(d, DeckTask.Alert, its)} fighter(s) on deck alert, {d.FighterReserve} kept aboard";
                    string told = $"{(its == AirThreat.Quiet ? "quiet" : "threat")}: {plan}";
                    if (!air.DeckTold.TryGetValue(deck.Tag, out string was) || was != told)
                    {
                        air.DeckTold[deck.Tag] = told;
                        orders.Add(new AirNote { Text = $"deck plan: {deck.Name}: {Describe(its)} ({(notHere ? "what its side knows can't reach it" : why)}); {plan} (as far as it holds the aircraft); the rest free for its strikes, searches and hunts" });
                    }
                }
            }
            Scouts(picture, air, side, orders);
            return orders;
        }

        public static string Describe(AirThreat level) => level == AirThreat.Raid ? "a raid" : level == AirThreat.Threat ? "the enemy known" : "quiet";

        // ((Everything had launched against one lone destroyer; the response is meant to be proportionate) A ship identified as one whose weapons and aircraft
        // can't reach a deck, an hour's steaming allowed, is no threat to it. One not identified still is: the deck can't tell what it is.)
        private static bool ReachesDeck(ContactPicture c, GeoPoint deck)
        {
            double nm = GeoPoint.DistanceNm(deck, c.Position);
            return nm <= AirCommander.SurfaceThreatNm && (!c.Identified || nm <= c.ReachNm + ReachMarginNm + 1e-9);
        }

        // (The side's "enemy known" level deck by deck: one no known ship can reach, with no enemy aircraft seen lately, stays quiet.)
        // (An enemy aircraft counts only within StaleAirFactor x InterceptNm of the deck: one far off no longer
        // puts every deck of the side on its threat posture.)
        private static bool EnemyKnownAt(BattlePicture picture, Doctrine d, DeckPicture deck) =>
            BattleOdds.Targets(picture, d).Any(c => ReachesDeck(c, deck.Position))
            || AirCommander.AirContacts(picture).Any(c => c.Classified && c.AgeMinutes <= d.StaleMinutes + 1e-9
                                                         && GeoPoint.DistanceNm(deck.Position, c.Position) <= d.InterceptNm * StaleAirFactor + 1e-9);

        // (How far out an air contact seen lately (not a live raid) still raises the threat posture: twice the
        // doctrine's intercept range: beyond the raid watch (RaidWatchFactor 1.5), a bomber's run in from there inside half an hour.)
        public const double StaleAirFactor = 2;

        // (1.) The threat as its side knows it, the raiders (air contacts its table holds live within InterceptNm of its decks and ships, and
        // the fighters closing on its scouts for a doctrine that keeps them under its CAP), and why.
        public static (AirThreat Level, List<ContactPicture> Raiders, string Why) Level(BattlePicture picture, Doctrine d, List<ContactPicture> scoutThreats = null)
        {
            var near = new List<GeoPoint>(picture.Decks.Select(x => x.Position).Concat(picture.Groups.SelectMany(g => g.Units.Select(u => u.Position))));
            double Nearest(ContactPicture c) => near.Count == 0 ? double.MaxValue : near.Min(p => GeoPoint.DistanceNm(p, c.Position));
            List<ContactPicture> air = AirCommander.AirContacts(picture).Where(c => c.Classified).ToList();
            // ((Package L4; the fourth test: "a raid" at 22-26 min for the player's lone Ka-27 by its own SAG, 100 nm off) An ASW aircraft far
            // from its ships and submarines is no raid either (AirCommander.Threatens).)
            List<ContactPicture> watched = air.Where(c => c.AgeMinutes <= 1e-9 && Nearest(c) <= d.InterceptNm * AirCommander.RaidWatchFactor && AirCommander.Threatens(picture, c)).ToList();
            // ((Package L3) No interceptor scrambled for an ASW helicopter far from its ships and submarines: AirCommander.Threatens.)
            List<ContactPicture> raiders = air.Where(c => c.AgeMinutes <= 1e-9 && Nearest(c) <= d.InterceptNm && AirCommander.Threatens(picture, c))
                .Concat(scoutThreats ?? new List<ContactPicture>()).Distinct().OrderBy(c => c.Key, StringComparer.Ordinal).ToList();
            if (watched.Count > 0 || raiders.Count > 0)
            {
                ContactPicture first = watched.Concat(raiders).OrderBy(Nearest).ThenBy(c => c.Key, StringComparer.Ordinal).First();
                return (AirThreat.Raid, raiders, $"{watched.Concat(raiders).Distinct().Count()} air contact(s) live, the nearest {Nearest(first):0} nm from its ships"
                                                + (scoutThreats != null && scoutThreats.Count > 0 ? $", {scoutThreats.Count} closing on its scouts" : ""));
            }
            // ((Package K) A jamming strobe on its ships or aircraft is a raid warning: its raid level (no interceptor scrambled on a bearing
            // alone: its CAP goes out along it, AirCommander.CapOf).)
            string jammed = ElectronicWarfare.Warning(picture, d);
            if (jammed != null)
                return (AirThreat.Raid, raiders, jammed);
            ContactPicture force = BattleOdds.Targets(picture, d).Where(c => picture.Decks.Any(x => ReachesDeck(c, x.Position)))
                .OrderBy(c => c.Key, StringComparer.Ordinal).FirstOrDefault();
            if (force != null)
                return (AirThreat.Threat, raiders, $"{(force.Identified ? $"the {force.Name}" : "a surface contact")} on its plot");
            // (Only within StaleAirFactor x InterceptNm of its decks and ships.)
            ContactPicture stale = air.Where(c => c.AgeMinutes <= d.StaleMinutes + 1e-9 && Nearest(c) <= d.InterceptNm * StaleAirFactor + 1e-9).OrderBy(c => c.AgeMinutes).ThenBy(c => c.Key, StringComparer.Ordinal).FirstOrDefault();
            if (stale != null)
                return (AirThreat.Threat, raiders, $"an air contact {stale.AgeMinutes:0} min ago");
            return (AirThreat.Quiet, raiders, "nothing of the enemy on its plot");
        }

        public static int Want(Doctrine d, DeckTask task, AirThreat level)
        {
            bool quiet = level == AirThreat.Quiet;
            switch (task)
            {
                case DeckTask.Aew: return quiet ? d.AewUp : d.AewUpThreat;
                case DeckTask.Cap: return quiet ? d.CapUp : d.CapUpThreat;
                case DeckTask.Mpa: return d.MpaUp;
                case DeckTask.Alert: return quiet ? d.AlertUp : d.AlertUpThreat;
                default: return 0;
            }
        }

        public static AirMission MissionOf(DeckTask task) =>
            task == DeckTask.Cap ? AirMission.Cap : task == DeckTask.Aew ? AirMission.Aew : task == DeckTask.Mpa ? AirMission.Mpa : AirMission.Intercept;

        // An AEW type: the catalogue's AEW role, or an "AEW" loadout; (a helicopter too: the Royal Navy's Sea King AEW,
        // a Ka-25 or Ka-31 so fitted. The game gives a helicopter launched for AEW no AEW station (Spawn.SetupAEWLaunch: SetupDefaultLaunch,
        // its "Station" close by its ship): its station is short, HeloAewNm, and the Game layer knows it as AEW by its launch.)
        public static bool IsAew(AboardPicture type) =>
            type.HasRole("AEW") || type.Loadouts.Any(l => l.Name.StartsWith("AEW", StringComparison.OrdinalIgnoreCase));

        // What a deck flies a task with (null: nothing able now): fighters with their best air-to-air loadout its deck lets fly a CAP (the
        // game's own PermittedUsage; at night one seeing air targets at night, as the game's CheckCAPLaunch); an AEW type's AEW loadout; a
        // patrol type (the MPA role) with its ASW loadout, else its reconnaissance one.
        public static (AboardPicture Type, LoadoutPicture Loadout)? PickFor(DeckPicture deck, DeckTask task, bool night)
        {
            IEnumerable<(AboardPicture Type, LoadoutPicture Loadout)> able;
            switch (task)
            {
                case DeckTask.Aew:
                    able = deck.Aboard.Where(a => a.Count > 0 && IsAew(a)).SelectMany(a => a.Loadouts.Where(l => l.Ready > 0).Select(l => (a, l)))
                        .OrderBy(x => x.l.Name.StartsWith("AEW", StringComparison.OrdinalIgnoreCase) ? 0 : 1);
                    break;
                case DeckTask.Mpa:
                    able = deck.Aboard.Where(a => a.Count > 0 && !a.Helicopter && !IsAew(a) && a.HasRole("MPA"))
                        .SelectMany(a => a.Loadouts.Where(l => l.Ready > 0 && (l.Role == AirRole.Asw || l.Role == AirRole.Recon)).Select(l => (a, l)))
                        .OrderBy(x => x.l.Role == AirRole.Asw ? 0 : 1);
                    break;
                default:
                    able = deck.Aboard.Where(a => a.Count > 0 && a.Fighter && !a.Helicopter)
                        .SelectMany(a => a.Loadouts.Where(l => l.Role == AirRole.AirSuperiority && l.AirToAir > 0 && l.CapReady > 0 && (!night || l.NightAir)).Select(l => (a, l)))
                        .OrderByDescending(x => x.l.AirToAir).ThenByDescending(x => x.l.RadiusNm);
                    break;
            }
            var best = able.ToList();
            if (best.Count == 0)
                return null;
            // (Stable: the first by the order above, then by type and loadout name.)
            var first = best[0];
            return best.Where(x => Rank(x) == Rank(first)).OrderBy(x => x.Item1.Type, StringComparer.Ordinal).ThenBy(x => x.Item2.Name, StringComparer.Ordinal).First();

            (int, double, double) Rank((AboardPicture a, LoadoutPicture l) x) =>
                task == DeckTask.Aew ? (x.l.Name.StartsWith("AEW", StringComparison.OrdinalIgnoreCase) ? 0 : 1, 0, 0)
                : task == DeckTask.Mpa ? (x.l.Role == AirRole.Asw ? 0 : 1, 0, 0)
                : (0, -x.l.AirToAir, -x.l.RadiusNm);
        }

        private static bool HasType(DeckPicture deck, DeckTask task) =>
            task == DeckTask.Aew ? deck.Aboard.Any(a => a.Count > 0 && IsAew(a))
            : task == DeckTask.Mpa ? deck.Aboard.Any(a => a.Count > 0 && !a.Helicopter && !IsAew(a) && a.HasRole("MPA"))
            : deck.Aboard.Any(a => a.Count > 0 && a.Fighter && !a.Helicopter);

        // How many of a pick the deck can still launch (a fighter: those its deck lets fly a CAP).
        private static int Able(DeckTask task, (AboardPicture Type, LoadoutPicture Loadout) pick) =>
            Math.Min(pick.Type.Count, task == DeckTask.Aew || task == DeckTask.Mpa ? pick.Loadout.Ready : pick.Loadout.CapReady);

        // Its station's distance from the deck: the CAP's radius as last ordered (else the doctrine's), its AEW at two thirds of it, its
        // patrol aircraft's (MpaRadius).
        public static double StationNm(DeckPicture deck, AirMemory air, Doctrine d, DeckTask task)
        {
            double cap = air.Caps.TryGetValue(deck.Tag, out var c) ? c.RadiusNm : d.CapNm;
            return task == DeckTask.Cap ? cap : task == DeckTask.Aew ? cap * AewShareOfCap : task == DeckTask.Mpa ? MpaRadius(d, cap, deck.MpaRadiusNm) : 0;
        }

        // (The deck's patrol station radius as the game has it (FlightDeck._currentMPARadius, DeckPicture.MpaRadiusNm;
        // DefaultMpaNm when not read), kept inside MpaShareOfCap of the CAP's for a doctrine that keeps its scouts under it.)
        public static double MpaRadius(Doctrine d, double capNm, double deckNm = 0)
        {
            double game = deckNm > 0 ? deckNm : DefaultMpaNm;
            return d.ScoutsUnderCap ? Math.Min(game, capNm * MpaShareOfCap) : game;
        }

        // The minutes a relief takes from its order to its station: its loadout's ready-up, its launch, its transit.
        public static double LeadMinutes(double readyUpMinutes, double stationNm) => readyUpMinutes + LaunchMinutes + stationNm / TransitKn * 60;

        // (A loadout's ready-up as the game counts it for a computer side's deck: PendingLaunchTask takes the
        // deck's whole active time off it (_duration -= FlightDeck._activeTime x LaunchCount, beside ModifyDurationForAI's prepared
        // aircraft): an hour into a battle, an hour's ready-up is done. The deck's waits for deck spots and ground crew (HandleAwaitDeckSpace,
        // HandleAwaitGroundCrew) and its launch queue aren't counted: a lead at the least, the ReliefMarginMinutes covering them.)
        public static double ReadyUpOf(DeckPicture deck, double readyUpMinutes) => Math.Max(0, readyUpMinutes - deck.ActiveMinutes);

        // (3.) One station of a deck: its relief and its count.
        private static void Station(BattlePicture picture, AirMemory air, Doctrine d, DeckPicture deck, DeckTask task, AirThreat level, List<CommandOrder> orders)
        {
            double now = picture.Minutes;
            AirMission mission = MissionOf(task);
            List<AircraftPicture> up = picture.Aircraft.Where(a => a.HomeTag == deck.Tag && a.Mission == mission && !a.Leaving && (task != DeckTask.Cap || !picture.Night || a.NightAir))
                .OrderBy(a => a.BingoMinutes).ThenBy(a => a.Key, StringComparer.Ordinal).ToList();
            int pending = deck.Tasks.Count(t => t.Task == task);
            var pick = PickFor(deck, task, picture.Night);
            // ((Package J) No helicopter launched for a station (a Sea King AEW, a Ka-25Ts) in a sea above the doctrine's
            // HeloMaxSeaState, as the hunts' (AswCommander.TooRoughForHelos); told once a deck and station. The air commander's searches and
            // the spotters' reliefs take no helicopter anyway (ScoutPick, ScoutDeck).)
            if (pick?.Type.Helicopter == true && AswCommander.TooRoughForHelos(picture, d))
            {
                // (The station's own "no aircraft able" key: one line, not two; taken off again once a pick can fly.)
                if (air.WaitTold.Add($"deck: {deck.Tag}: {task}"))
                    orders.Add(new AirNote { Text = $"{deck.Name}: no {task} helicopter launched: sea state {picture.Weather.SeaState}, above {d.Name}'s {d.HeloMaxSeaState}" });
                pick = null;
            }
            double stationNm = task == DeckTask.Aew && pick?.Type.Helicopter == true ? HeloAewNm : StationNm(deck, air, d, task), transit = stationNm / TransitKn * 60;
            double lead = LeadMinutes(ReadyUpOf(deck, pick?.Loadout.ReadyUpMinutes ?? UnknownReadyUpMinutes), stationNm);
            bool Due(AircraftPicture a) => a.BingoMinutes <= lead + d.ReliefMarginMinutes + 1e-9;
            int want = Want(d, task, level);
            int covering = up.Count(a => !Due(a)) + pending;
            // (The due ones, the first to leave first; those it already sent home out of the count.)
            List<AircraftPicture> due = up.Where(a => Due(a) && !air.Recalled.Contains(a.Key)).ToList();
            int short_ = want - covering;
            if (short_ > 0 && pick is { } chosen)
            {
                var (type, loadout) = chosen;
                int n = Math.Min(short_, Able(task, pick.Value));
                if (n > 0)
                {
                    // (Those it relieves: the due ones without a relief yet, the last to have become due: the earlier have theirs up or on deck.)
                    List<AircraftPicture> relieved = due.Skip(Math.Max(0, due.Count - n)).ToList();
                    var order = new DeckLaunchOrder
                    {
                        DeckTag = deck.Tag, DeckName = deck.Name, Type = type.Type, Loadout = loadout.Name, Task = task, Count = n,
                        Reason = $"{d.Name}: {want} {Name(task)} wanted ({Describe(level)}), {covering} up or launching"
                                 + (relieved.Count > 0 ? $"; relieves {string.Join(", ", relieved.Select(a => $"{a.Type} (bingo in {a.BingoMinutes:0} min)"))}: "
                                                         + $"{lead:0} min to ready ({ReadyUpOf(deck, loadout.ReadyUpMinutes):0} of its {loadout.ReadyUpMinutes:0} still to go), launch and reach its station "
                                                         + $"{stationNm:0} nm out, on station {d.ReliefMarginMinutes:0} min before" : ""),
                    };
                    order.Relieves.AddRange(relieved.Select(a => a.Key));
                    orders.Add(order);
                    Take(deck, type.Type, loadout.Name, n, hold: false);
                    covering += n;
                    pending += n;
                }
            }
            // (Told once, only where the deck holds the type and can't fly it now: at night, its magazine; none aboard, nothing to say.)
            else if (short_ > 0 && pick == null && HasType(deck, task) && air.WaitTold.Add($"deck: {deck.Tag}: {task}"))
                orders.Add(new AirNote { Text = $"{deck.Name}: no aircraft able to fly its {Name(task)} ({short_} wanted{(picture.Night && task == DeckTask.Cap ? ", at night" : "")})" });
            if (pick != null)
                air.WaitTold.Remove($"deck: {deck.Tag}: {task}");
            // (The relieved sent home, the first due first, as many as the station holds beyond its count with the reliefs that have been up
            // their transit's time: on station before the one they relieve leaves; a due one without a relief on station stays to its bingo.)
            int onStation = up.Count(a => !Due(a) && air.FirstSeen.TryGetValue(a.Key, out double seen) && now - seen >= transit - 1e-9);
            int surplus = Math.Min(due.Count, onStation + due.Count - want);
            // (Not one fighting: engaged by the game, or on one of the air commander's intercepts; it comes home at its bingo.)
            foreach (AircraftPicture a in due.Take(Math.Max(0, surplus)).Where(a => !a.Busy && !air.Intercepts.ContainsKey(a.PairKey ?? a.Key)))
            {
                air.Recalled.Add(a.Key);
                orders.Add(new DeckRecallOrder
                {
                    Key = a.Key, Type = a.Type, DeckName = deck.Name,
                    Reason = $"relieved: {onStation} {Name(task)} on station beside it, its bingo in {a.BingoMinutes:0} min",
                });
            }
            // (Its next relief kept aboard while it is due within ReliefHoldMinutes more.)
            if (pick is { } held)
            {
                AboardPicture holdType = held.Type;
                int soon = up.Count(a => !Due(a) && a.BingoMinutes <= lead + d.ReliefMarginMinutes + ReliefHoldMinutes + 1e-9);
                int hold = Math.Min(soon, holdType.Count);
                if (hold > 0)
                    Take(deck, holdType.Type, null, hold, hold: true);
            }
        }

        // (2.) Interceptors against a raid, side-wide; those of a raid gone home.
        private static void Scramble(BattlePicture picture, AirMemory air, Doctrine side, List<DeckPicture> decks, List<ContactPicture> raiders, List<CommandOrder> orders)
        {
            double now = picture.Minutes;
            var tags = new HashSet<string>(decks.Select(x => x.Tag));
            List<AircraftPicture> interceptors = picture.Aircraft.Where(a => a.Mission == AirMission.Intercept && a.HomeTag != null && tags.Contains(a.HomeTag) && !a.Leaving).ToList();
            if (raiders.Count == 0)
            {
                if (now - air.RaidAt >= RecallAfterMinutes - 1e-9)
                    foreach (AircraftPicture a in interceptors.Where(a => !a.Busy && !air.Intercepts.ContainsKey(a.PairKey ?? a.Key) && air.Recalled.Add(a.Key)))
                        orders.Add(new DeckRecallOrder { Key = a.Key, Type = a.Type, Reason = $"no raid for {now - air.RaidAt:0} min: its interceptors home" });
                return;
            }
            int want = (int)Math.Ceiling(raiders.Count * side.ScramblePerRaider - 1e-9);
            int need = want - interceptors.Count - decks.Sum(x => x.Tasks.Count(t => t.Task == DeckTask.Intercept));
            if (need <= 0)
                return;
            string why = $"{side.Name}: {raiders.Count} raider(s) its side holds, {want} interceptor(s) wanted ({side.ScramblePerRaider:0.#} a raider)";
            foreach (DeckPicture deck in decks.OrderBy(x => raiders.Min(c => GeoPoint.DistanceNm(x.Position, c.Position))).ThenBy(x => x.Tag, StringComparer.Ordinal))
            {
                if (need <= 0)
                    break;
                Doctrine d = string.IsNullOrEmpty(deck.Nation) ? side : Doctrine.Of(deck.Nation);
                // (At night only those seeing air targets in the dark: the game's own MaintainAirDefence sends a blind
                // interceptor home at night.)
                List<DeckTaskPicture> alert = deck.Tasks.Where(t => t.Task == DeckTask.Alert && (!picture.Night || t.NightAir)).OrderBy(t => t.ReadyInMinutes)
                    .ThenBy(t => t.Type, StringComparer.Ordinal).ToList();
                int go = Math.Min(need, alert.Count);
                if (go > 0)
                {
                    foreach (DeckTaskPicture t in alert.Take(go))
                        t.Task = DeckTask.Intercept;
                    orders.Add(new ScrambleOrder { DeckTag = deck.Tag, DeckName = deck.Name, Count = go, Reason = why + $"; {go} of its {alert.Count} on deck alert" });
                    need -= go;
                }
                if (need <= 0 || !(PickFor(deck, DeckTask.Intercept, picture.Night) is { } chosen))
                    continue;
                var (type, loadout) = chosen;
                int n = Math.Min(need, Able(DeckTask.Intercept, (type, loadout)) - d.FighterReserve);
                if (n <= 0)
                    continue;
                orders.Add(new DeckLaunchOrder
                {
                    DeckTag = deck.Tag, DeckName = deck.Name, Type = type.Type, Loadout = loadout.Name, Task = DeckTask.Intercept, Count = n,
                    Reason = why + $"; {n} more readied ({loadout.ReadyUpMinutes:0} min), {d.FighterReserve} kept aboard",
                });
                Take(deck, type.Type, loadout.Name, n, hold: false);
                need -= n;
            }
        }

        // (4.) Fighters on deck alert, made up to the doctrine's count (beyond its reserve).
        private static void Alerts(BattlePicture picture, Doctrine d, DeckPicture deck, AirThreat level, List<CommandOrder> orders)
        {
            // (At nightfall those on alert that see no air targets in the dark stood down (back aboard), so that fighters
            // seeing at night are readied in their place; they count no more.)
            if (picture.Night)
                foreach (var blind in deck.Tasks.Where(t => t.Task == DeckTask.Alert && t.Held && !t.NightAir).GroupBy(t => (t.Type, t.Loadout)).ToList())
                {
                    orders.Add(new AlertStandDownOrder
                    {
                        DeckTag = deck.Tag, DeckName = deck.Name, Type = blind.Key.Type, Loadout = blind.Key.Loadout, Count = blind.Count(),
                        Reason = "night: it sees no air targets in the dark (the game sends such fighters home at night)",
                    });
                    foreach (DeckTaskPicture t in blind.ToList())
                        deck.Tasks.Remove(t);
                }
            int short_ = Want(d, DeckTask.Alert, level) - deck.Tasks.Count(t => t.Task == DeckTask.Alert);
            if (short_ <= 0 || !(PickFor(deck, DeckTask.Alert, picture.Night) is { } chosen))
                return;
            var (type, loadout) = chosen;
            int n = Math.Min(short_, Able(DeckTask.Alert, (type, loadout)) - d.FighterReserve);
            if (n <= 0)
                return;
            orders.Add(new DeckLaunchOrder
            {
                DeckTag = deck.Tag, DeckName = deck.Name, Type = type.Type, Loadout = loadout.Name, Task = DeckTask.Alert, Count = n,
                Reason = $"{d.Name}: {Want(d, DeckTask.Alert, level)} fighter(s) on deck alert ({Describe(level)}), readied and held for a scramble ({loadout.ReadyUpMinutes:0} min to ready)",
            });
            Take(deck, type.Type, loadout.Name, n, hold: false);
        }

        // (5.) `count` fighters kept aboard (its fighter types in order).
        private static void HoldFighters(DeckPicture deck, int count)
        {
            foreach (AboardPicture type in deck.Aboard.Where(a => a.Fighter && !a.Helicopter && a.Count > 0).OrderBy(a => a.Type, StringComparer.Ordinal).ToList())
            {
                if (count <= 0)
                    return;
                int n = Math.Min(count, type.Count);
                Take(deck, type.Type, null, n, hold: true);
                count -= n;
            }
        }

        // `n` of a type taken off a deck's counts: launched in `loadout` (its own counts down by n), or held aboard (`hold`: noted in Holds);
        // every loadout's counts at most the aircraft left.
        public static void Take(DeckPicture deck, string type, string loadout, int n, bool hold)
        {
            AboardPicture aboard = deck.Aboard.FirstOrDefault(a => a.Type == type);
            if (aboard == null || n <= 0)
                return;
            n = Math.Min(n, aboard.Count);
            aboard.Count -= n;
            foreach (LoadoutPicture l in aboard.Loadouts)
            {
                if (loadout != null && string.Equals(l.Name, loadout, StringComparison.OrdinalIgnoreCase))
                {
                    l.Ready = Math.Max(0, l.Ready - n);
                    l.StrikeReady = Math.Max(0, l.StrikeReady - n);
                    l.CapReady = Math.Max(0, l.CapReady - n);
                }
                l.Ready = Math.Min(l.Ready, aboard.Count);
                l.StrikeReady = Math.Min(l.StrikeReady, aboard.Count);
                l.CapReady = Math.Min(l.CapReady, aboard.Count);
            }
            if (hold)
                deck.Holds[type] = (deck.Holds.TryGetValue(type, out int had) ? had : 0) + n;
        }

        // ((Package F) What the decks' plans hold aboard taken off the ASW commander's own read of the same decks (BattlePicture.AswDecks, read
        // after the air commander's launches: the game has already taken those off its counts), once; (and those
        // readied for the strikes; those readied for the hunts are the hunts'.)
        public static void ApplyHolds(BattlePicture picture)
        {
            if (picture.HoldsApplied)
                return;
            picture.HoldsApplied = true;
            foreach (DeckPicture deck in picture.Decks.Where(x => x.Holds.Count > 0 || x.Readied.Any(r => r.Strike)))
                foreach (DeckPicture asw in picture.AswDecks.Where(x => x.Tag == deck.Tag))
                {
                    foreach (var (type, n) in deck.Holds)
                        Take(asw, type, null, n, hold: false);
                    foreach (DeckReady ready in deck.Readied.Where(r => r.Strike))
                        Take(asw, ready.Type, null, ready.Count, hold: false);
                }
        }

        // (7.) ((Which loadouts are readied: strike / CAP / ASW mix by doctrine and threat) What the deck keeps
        // readied, beyond its stations, alert and reserve: with an enemy surface force on its side's plot, StrikeReadyShare of each strike type
        // (not a fighter, patrol or AEW type; a loadout with anti-ship missiles, else bombs, its deck lets fly a strike; seeing at night at
        // night) in that loadout, for the strikes alone (the rest kept back, off the searches, the strikes' own once their package needs it:
        // ReadyForStrikes); for its
        // hunts AswHelosReady helicopters and AswMpaReady patrol aircraft in their ASW loadout (more with a submarine known: a torpedo datum
        // or a submarine on its plot), off the searches. The game readies a computer side's deck by its own rule (each launch's ready-up
        // less the deck's active time: ReadyUpOf), so the plan's readying is which aircraft are kept for which loadout.)
        private static void Mix(BattlePicture picture, AirMemory air, Doctrine d, DeckPicture deck, List<CommandOrder> orders)
        {
            bool surface = BattleOdds.Targets(picture, d).Any();
            bool submarine = picture.SubDatums.Count > 0 || picture.Contacts.Any(c => c.Kind == TrackKind.Submarine && c.Classified);
            // (The strike types alone: not a fighter (an air-to-air type that also carries bombs, a MiG-23, an
            // F/A-18, an F-4EJ: it stays its deck's for its CAP, alert, escorts and fighter searches), nor a patrol or AEW type (the hunts' and
            // the stations').)
            if (surface && d.StrikeReadyShare > 0)
                foreach (AboardPicture type in deck.Aboard.Where(a => !a.Helicopter && !a.Fighter && !a.HasRole("MPA") && !IsAew(a) && a.Count > 0)
                             .OrderBy(a => a.Type, StringComparer.Ordinal).ToList())
                {
                    LoadoutPicture strike = type.Loadouts.Where(l => l.StrikeReady > 0 && (l.MissilesEach > 0 || l.Bombs > 0) && (!picture.Night || l.Night))
                        .OrderByDescending(l => l.MissilesEach > 0).ThenByDescending(l => l.MissilesEach).ThenByDescending(l => l.Bombs).ThenBy(l => l.Name, StringComparer.Ordinal)
                        .FirstOrDefault();
                    if (strike == null)
                        continue;
                    int n = Math.Min(strike.StrikeReady, (int)Math.Ceiling(d.StrikeReadyShare * type.Count - 1e-9));
                    if (n <= 0)
                        continue;
                    var ready = new DeckReady { Type = type.Type, Loadout = strike.Name, Count = n, Strike = true };
                    // (Every loadout's counts as they were, before Take clamps them to what is left: the strikes
                    // see them exactly again (ReadyForStrikes), whichever loadout reaches their target.)
                    foreach (LoadoutPicture l in type.Loadouts)
                        ready.KeptBack[l.Name] = (l.Ready, l.StrikeReady, l.CapReady);
                    Take(deck, type.Type, strike.Name, n, hold: false);
                    // (The rest kept back: off the strike counts until the strikes look, which may draw on them when their package needs more
                    // than is readied (ReadyForStrikes): a strike launches whenever it did before the plan, the readied going first.)
                    foreach (LoadoutPicture l in type.Loadouts.Where(l => l.MissilesEach > 0 || l.Bombs > 0))
                        l.StrikeReady = 0;
                    deck.Readied.Add(ready);
                }
            Earmark(deck, a => a.Helicopter, submarine ? d.AswHelosReadyThreat : d.AswHelosReady);
            Earmark(deck, a => !a.Helicopter && a.HasRole("MPA"), submarine ? d.AswMpaReadyThreat : d.AswMpaReady);
            // (Told once a change of which types and loadouts are readied, or of the threat they are readied for: not their counts.)
            string key = $"{surface}/{submarine}: " + string.Join(", ", deck.Readied.Select(r => $"{r.Type}/{r.Loadout}/{r.Strike}"));
            if (air.DeckReadyTold.TryGetValue(deck.Tag, out string was) ? was == key : deck.Readied.Count == 0)
                return;
            air.DeckReadyTold[deck.Tag] = key;
            var order = new DeckReadyOrder
            {
                DeckTag = deck.Tag, DeckName = deck.Name,
                Reason = $"{d.Name}: {(surface ? $"an enemy surface force known, {d.StrikeReadyShare:P0} of its strike aircraft for its strikes" : "no enemy ship known")}; "
                         + $"{(submarine ? "a submarine known" : "no submarine known")}, its ASW aircraft kept for its hunts",
            };
            order.Ready.AddRange(deck.Readied);
            orders.Add(order);
        }

        // `count` aircraft of the types `which` with an ASW loadout ready kept for the hunts.
        private static void Earmark(DeckPicture deck, Func<AboardPicture, bool> which, int count)
        {
            foreach (AboardPicture type in deck.Aboard.Where(a => a.Count > 0 && which(a)).OrderBy(a => a.Type, StringComparer.Ordinal).ToList())
            {
                if (count <= 0)
                    return;
                LoadoutPicture asw = type.Loadouts.Where(l => l.Role == AirRole.Asw && l.Ready > 0).OrderBy(l => l.Name, StringComparer.Ordinal).FirstOrDefault();
                if (asw == null)
                    continue;
                int n = Math.Min(count, asw.Ready);
                deck.Readied.Add(new DeckReady { Type = type.Type, Loadout = asw.Name, Count = n });
                Take(deck, type.Type, null, n, hold: false);
                count -= n;
            }
        }

        // (Before the air commander's strikes: the aircraft readied for them given back to the deck's counts, in
        // their loadout, once a look; (and those kept back given back to the strike counts too: the package takes the readied first
        // (they are the type's own count, its loadout's ready) and the rest only when it needs more, so it waits no longer than before the
        // plan; the searches before it never had them.)
        public static void ReadyForStrikes(BattlePicture picture)
        {
            if (picture.StrikesReadied)
                return;
            picture.StrikesReadied = true;
            foreach (DeckPicture deck in picture.Decks)
                foreach (DeckReady ready in deck.Readied.Where(r => r.Strike))
                {
                    AboardPicture type = deck.Aboard.FirstOrDefault(a => a.Type == ready.Type);
                    LoadoutPicture loadout = type?.Loadouts.FirstOrDefault(l => string.Equals(l.Name, ready.Loadout, StringComparison.OrdinalIgnoreCase));
                    if (loadout == null)
                        continue;
                    type.Count += ready.Count;
                    // (Every loadout's counts back as they were before the plan readied them (at most what is aboard now).)
                    foreach (LoadoutPicture l in type.Loadouts)
                        if (ready.KeptBack.TryGetValue(l.Name, out var was))
                        {
                            l.Ready = Math.Min(type.Count, was.Ready);
                            l.StrikeReady = Math.Min(type.Count, was.StrikeReady);
                            l.CapReady = Math.Min(type.Count, was.CapReady);
                        }
                }
        }

        private static string Name(DeckTask task) =>
            task == DeckTask.Cap ? "CAP fighter(s)" : task == DeckTask.Aew ? "AEW aircraft" : task == DeckTask.Mpa ? "patrol aircraft" : task == DeckTask.Alert ? "alert fighter(s)" : "interceptor(s)";

        // --- Scouts (6.) ----------------------------------------------------------------------------------------------------------------

        // Its side's scouts up that may be ordered (a pair's leader: a wingman follows it).
        public static IEnumerable<AircraftPicture> ScoutsUp(BattlePicture picture) =>
            picture.Aircraft.Where(a => a.Scout && !a.Leaving && (a.PairKey == null || a.PairKey == a.Key));

        // The hostile fighters closing on each of its scouts, as its side knows them: identified fighters, or unidentified fast movers, its
        // table holds live within the doctrine's ScoutThreatNm, heading for it (or already close in).
        public static List<(AircraftPicture Scout, ContactPicture Threat)> ScoutThreats(BattlePicture picture, Doctrine d)
        {
            var found = new List<(AircraftPicture, ContactPicture)>();
            List<ContactPicture> fighters = AirCommander.AirContacts(picture)
                .Where(c => c.Classified && c.AgeMinutes <= 1e-9 && (c.Identified ? c.AirFighter : (c.SpeedKn ?? 0) >= FastMoverKn)).ToList();
            foreach (AircraftPicture scout in ScoutsUp(picture))
                foreach (ContactPicture c in fighters)
                {
                    double nm = GeoPoint.DistanceNm(c.Position, scout.Position);
                    if (nm > d.ScoutThreatNm + 1e-9)
                        continue;
                    bool closing = nm <= d.ScoutThreatNm * CloseInShare
                                   || c.CourseDeg is double course && (c.SpeedKn ?? 0) > 1 && Off(course, GeoPoint.BearingDeg(c.Position, scout.Position)) <= ClosingDeg;
                    if (closing)
                        found.Add((scout, c));
                }
            return found;
        }

        private static void Scouts(BattlePicture picture, AirMemory air, Doctrine d, List<CommandOrder> orders)
        {
            double now = picture.Minutes;
            List<(AircraftPicture Scout, ContactPicture Threat)> threats = ScoutThreats(picture, d);
            foreach (AircraftPicture scout in picture.Aircraft.Where(a => a.Scout && (a.PairKey == null || a.PairKey == a.Key)).OrderBy(a => a.Key, StringComparer.Ordinal))
            {
                if (!air.Scouts.TryGetValue(scout.Key, out ScoutMemory m))
                    air.Scouts[scout.Key] = m = new ScoutMemory { Type = scout.Type, HomeTag = scout.HomeTag, Campaign = scout.Campaign };
                m.Last = scout.Position;
                m.Station = scout.Mission == AirMission.Aew || scout.Mission == AirMission.Mpa;
                m.Leaving = scout.Leaving;
                if (scout.Orbit != null && scout.Orbit.Count > 0)
                    m.Orbit = scout.Orbit;
                if (scout.Leaving)
                {
                    m.Fleeing = false;
                    continue;
                }
                List<ContactPicture> on = threats.Where(t => t.Scout.Key == scout.Key).Select(t => t.Threat).OrderBy(c => GeoPoint.DistanceNm(c.Position, scout.Position))
                    .ThenBy(c => c.Key, StringComparer.Ordinal).ToList();
                if (on.Count > 0)
                {
                    ContactPicture nearest = on[0];
                    double away = GeoPoint.BearingDeg(nearest.Position, scout.Position);
                    DeckPicture home = picture.Decks.FirstOrDefault(x => x.Tag == scout.HomeTag);
                    string where = "straight away from them";
                    if (d.ScoutsUnderCap && home != null && GeoPoint.DistanceNm(scout.Position, home.Position) > 1)
                    {
                        double toDeck = GeoPoint.BearingDeg(scout.Position, home.Position);
                        if (Off(toDeck, away) <= 90)
                            (away, where) = (toDeck, $"home towards {home.Name} under its CAP");
                    }
                    m.ClearSince = null;
                    if (m.Fleeing && Off(m.FleeBearing, away) < FleeTurnDeg)
                        continue;
                    m.Fleeing = true;
                    m.FleeBearing = away;
                    orders.Add(new ScoutEvadeOrder
                    {
                        Key = scout.Key, Type = scout.Type, DeckTag = scout.HomeTag, Station = m.Station, To = GeoPoint.Offset(scout.Position, away, d.ScoutFleeNm),
                        Reason = $"{d.Name}: {on.Count} hostile fighter(s) closing, the nearest {GeoPoint.DistanceNm(nearest.Position, scout.Position):0} nm off "
                                 + $"({(nearest.Identified ? nearest.Name : "unidentified, fast")}); backs off {d.ScoutFleeNm:0} nm at full speed {where}, its sensors keeping the picture from further out",
                    });
                    continue;
                }
                if (!m.Fleeing)
                    continue;
                m.ClearSince ??= now;
                if (now - m.ClearSince.Value < ScoutClearMinutes - 1e-9)
                    continue;
                m.Fleeing = false;
                m.ClearSince = null;
                orders.Add(new ScoutReturnOrder
                {
                    Key = scout.Key, Type = scout.Type, DeckTag = scout.HomeTag, Station = m.Station, Orbit = m.Orbit,
                    Reason = $"no fighter closing for {ScoutClearMinutes:0} min: back to its {(m.Station ? "station" : m.Orbit != null ? "orbit" : "way")}",
                });
            }
            Replace(picture, air, d, orders);
        }

        // A spotter (an orbit: a campaign flight's, or the commander's replacement's) lost, leaving or due replaced, once, from the deck
        // nearest its orbit holding a scout able to reach it; its memory dropped once gone and replaced (or not a spotter).
        private static void Replace(BattlePicture picture, AirMemory air, Doctrine d, List<CommandOrder> orders)
        {
            foreach (var (key, m) in air.Scouts.OrderBy(e => e.Key, StringComparer.Ordinal).ToList())
            {
                AircraftPicture a = picture.Aircraft.FirstOrDefault(x => x.Key == key);
                if (m.Orbit == null || m.Orbit.Count == 0 || m.Replaced)
                {
                    if (a == null)
                        air.Scouts.Remove(key);
                    continue;
                }
                GeoPoint centre = Centre(m.Orbit);
                var pick = ScoutDeck(picture, d, centre, m.Type);
                double lead = pick is { } p0 ? LeadMinutes(ReadyUpOf(p0.Deck, p0.Loadout.ReadyUpMinutes), GeoPoint.DistanceNm(p0.Deck.Position, centre)) : UnknownReadyUpMinutes;
                string why = a == null ? "lost (gone from its side's picture: shot down, or out of the battle)"
                    : a.Leaving ? "going home"
                    : a.BingoMinutes <= lead + d.ReliefMarginMinutes + 1e-9 ? $"its bingo in {a.BingoMinutes:0} min, its relief {lead:0} min away" : null;
                if (why == null)
                    continue;
                if (!(pick is { } found))
                {
                    if (air.WaitTold.Add($"spotter: {key}"))
                        orders.Add(new AirNote { Text = $"{d.Name}: the {m.Type} spotter{(m.Campaign ? " (a campaign flight)" : "")} {why}; no deck in the battle holds a scout able to take its orbit" });
                    if (a == null)
                        air.Scouts.Remove(key);
                    continue;
                }
                var (deck, type, loadout) = found;
                m.Replaced = true;
                double perimeter = m.Orbit.Select((p, i) => GeoPoint.DistanceNm(p, m.Orbit[(i + 1) % m.Orbit.Count])).Sum();
                double out_ = GeoPoint.DistanceNm(deck.Position, m.Orbit[0]);
                int laps = perimeter < 1 ? 1 : Math.Max(1, Math.Min(MaxOrbitLaps, (int)Math.Floor((loadout.RadiusNm * 2 * OrbitRadiusShare - 2 * out_) / perimeter)));
                var order = new ScoutOrder
                {
                    DeckTag = deck.Tag, DeckName = deck.Name, Type = type.Type, Loadout = loadout.Name, Count = 1, Datum = centre, Orbit = m.Orbit, Replaces = key,
                    Reason = $"{d.Name}: replaces the {m.Type} spotter{(m.Campaign ? " (a campaign flight)" : "")}, {why}; {laps} lap(s) of its orbit, then home",
                };
                order.Way.AddRange(Enumerable.Range(0, laps).SelectMany(_ => m.Orbit));
                order.Way.Add(deck.Position);
                orders.Add(order);
                Take(deck, type.Type, loadout.Name, 1, hold: false);
                if (a == null)
                    air.Scouts.Remove(key);
            }
        }

        // The deck nearest a spotter's orbit with a scout able to reach it (within OrbitRadiusShare of its radius): its own type first, else a
        // reconnaissance loadout, else a patrol type's.
        private static (DeckPicture Deck, AboardPicture Type, LoadoutPicture Loadout)? ScoutDeck(BattlePicture picture, Doctrine d, GeoPoint centre, string wanted)
        {
            var found = new List<(DeckPicture, AboardPicture, LoadoutPicture, int)>();
            foreach (DeckPicture deck in picture.Decks.Where(x => x.Working))
                foreach (AboardPicture type in deck.Aboard.Where(a => !a.Helicopter && !a.Fighter && a.Count > 0))
                    foreach (LoadoutPicture l in type.Loadouts.Where(l => l.Ready > 0 && (l.Role == AirRole.Recon || type.HasRole("MPA") && (l.Role == AirRole.Asw || l.Role == AirRole.Recon))
                                                                          && GeoPoint.DistanceNm(deck.Position, centre) <= l.RadiusNm * OrbitRadiusShare + 1e-9))
                        found.Add((deck, type, l, type.Type == wanted ? 0 : l.Role == AirRole.Recon ? 1 : 2));
            if (found.Count == 0)
                return null;
            var best = found.OrderBy(f => f.Item4).ThenBy(f => GeoPoint.DistanceNm(f.Item1.Position, centre)).ThenBy(f => f.Item1.Tag, StringComparer.Ordinal)
                .ThenBy(f => f.Item2.Type, StringComparer.Ordinal).ThenBy(f => f.Item3.Name, StringComparer.Ordinal).First();
            return (best.Item1, best.Item2, best.Item3);
        }

        private static GeoPoint Centre(List<GeoPoint> points) => new GeoPoint(points.Average(p => p.Lat), points.Average(p => p.Lon));

        private static double Off(double a, double b) => Math.Abs(((a - b) % 360 + 540) % 360 - 180);
    }

    // (Package F) The threat a side's decks plan for: quiet (nothing of the enemy on its plot), the enemy known, a raid.
    internal enum AirThreat
    {
        Quiet,
        Threat,
        Raid,
    }

    // (Package F) What one of the carrier ops commander's launches is for: a station (CAP, AEW, a patrol aircraft), an interceptor, a
    // fighter held on deck alert.
    internal enum DeckTask
    {
        Cap,
        Aew,
        Mpa,
        Intercept,
        Alert,
    }

    // (Package F) One of the commander's launches still on its deck: its type and loadout, what for, held on deck alert (its ready-up done or
    // under way, its launch held: the game's PendingLaunchTask with launchAllowed off), the minutes left to ready it.
    internal sealed class DeckTaskPicture
    {
        public string Type, Loadout;
        public DeckTask Task;
        public bool Held;
        public double ReadyInMinutes;
        // (Its loadout sees air targets at night (the game's own CAP test); read only at night.)
        public bool NightAir = true;
    }

    // ((Package F: which loadouts are readied: strike / CAP / ASW mix by doctrine and threat) Aircraft of a
    // deck kept readied in a loadout for the strikes (Strike) or the ASW hunts: off every other use; the strikes draw on those readied for
    // them alone (DeckCommander.ReadyForStrikes), the hunts on those readied for them (and on the free).)
    internal sealed class DeckReady
    {
        public string Type, Loadout;
        public int Count;
        public bool Strike;
        // (A strike type's counts by loadout as they were before it was readied (ready, strike, CAP), given back exactly
        // when the strikes look (ReadyForStrikes).)
        public readonly Dictionary<string, (int Ready, int StrikeReady, int CapReady)> KeptBack =
            new Dictionary<string, (int, int, int)>(StringComparer.OrdinalIgnoreCase);
    }

    // (Package F) A deck's fighters held on deck alert stood down (their launch aborted, back aboard): at nightfall, those
    // that see no air targets in the dark.
    internal sealed class AlertStandDownOrder : CommandOrder
    {
        public string DeckTag, DeckName, Type, Loadout;
        public int Count;

        public AlertStandDownOrder() => GroupId = -1;

        public override string Describe() => $"{DeckName} stands down {Count} {Type} ({Loadout}) from deck alert ({Reason})";
    }

    // (Package F) What a deck keeps readied for its strikes and hunts (told once a change of which loadouts).
    internal sealed class DeckReadyOrder : CommandOrder
    {
        public string DeckTag, DeckName;
        public readonly List<DeckReady> Ready = new List<DeckReady>();

        public DeckReadyOrder() => GroupId = -1;

        public override string Describe() =>
            $"{DeckName} keeps readied "
            + (Ready.Count == 0 ? "nothing for strikes or hunts" : string.Join(", ", Ready.Select(r => $"{r.Count} {r.Type} ({r.Loadout}) for {(r.Strike ? "its strikes" : "its ASW hunts")}")))
            + $" ({Reason})";
    }

    // (Package F) What the commander keeps of one scout: its type, its deck, a campaign flight or not, where it was last seen, at a deck's
    // station (AEW, patrol) or not, its orbit (a spotter's), backing off (and on which bearing) and since when clear of fighters, replaced.
    internal sealed class ScoutMemory
    {
        public string Type, HomeTag;
        public bool Campaign, Station, Leaving, Fleeing, Replaced;
        public GeoPoint Last;
        public List<GeoPoint> Orbit;
        public double FleeBearing;
        public double? ClearSince;
    }

    // (Package F) `Count` of `Type` in `Loadout` launched from a deck for `Task`, readied by the game's own ready-up (a station: the game's
    // launch with its mission type, Spawn putting it on its formation station; an alert: held on deck once readied, launched by a scramble);
    // `Relieves`: the aircraft it relieves.
    internal sealed class DeckLaunchOrder : CommandOrder
    {
        public string DeckTag, DeckName, Type, Loadout;
        public DeckTask Task;
        public int Count;
        public readonly List<string> Relieves = new List<string>();

        public DeckLaunchOrder() => GroupId = -1;

        public override string Describe() =>
            Task == DeckTask.Alert ? $"{DeckName} readies {Count} {Type} ({Loadout}) on deck alert ({Reason})"
                : $"{DeckName} launches {Count} {Type} ({Loadout}) for its {Task.ToString().ToUpperInvariant()}{(Relieves.Count > 0 ? " relief" : "")} ({Reason})";
    }

    // (Package F) `Count` of a deck's fighters on deck alert launched as interceptors.
    internal sealed class ScrambleOrder : CommandOrder
    {
        public string DeckTag, DeckName;
        public int Count;

        public ScrambleOrder() => GroupId = -1;

        public override string Describe() => $"{DeckName} scrambles {Count} alert fighter(s) ({Reason})";
    }

    // (Package F) An aircraft sent home: relieved on its station, or an interceptor once the raid is gone.
    internal sealed class DeckRecallOrder : CommandOrder
    {
        public string Key, Type, DeckName;

        public DeckRecallOrder() => GroupId = -1;

        public override string Describe() => $"{Type} ({Key}) sent home ({Reason})";
    }

    // (Package F) A scout backing off from fighters to `To` at full speed: a deck's station moved there (`Station`), else its way.
    internal sealed class ScoutEvadeOrder : CommandOrder
    {
        public string Key, Type, DeckTag;
        public bool Station;
        public GeoPoint To;

        public ScoutEvadeOrder() => GroupId = -1;

        public override string Describe() => $"scout {Type} ({Key}) backs off to {To} ({Reason})";
    }

    // (Package F) A scout back to its station, its orbit or the rest of its way.
    internal sealed class ScoutReturnOrder : CommandOrder
    {
        public string Key, Type, DeckTag;
        public bool Station;
        public List<GeoPoint> Orbit;

        public ScoutReturnOrder() => GroupId = -1;

        public override string Describe() => $"scout {Type} ({Key}) goes back ({Reason})";
    }
}
