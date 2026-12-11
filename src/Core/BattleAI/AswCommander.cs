using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;

namespace DynamicCampaignMod.Core.BattleAI
{
    // (0.25, Battle AI overhaul, package D: ASW: a detected sub is hunted together by
    // helicopters (dipping, buoys), patrol aircraft and ships (the game assigns only ships); hunts give up after a doctrine time) A computer
    // side's ASW commander. The game (0.8.5) assigns a submarine on a side's table to ONE hunter: Taskforce.CheckASWAssignment and
    // UnitFormation.CheckASWAssignment loop over aircraft, helicopters and submarines in branches left empty and give it to the nearest
    // sonar ship (a formation's ASW station within 30 nm), which then steers at the submarine's true position (VesselStates.
    // ClassifySubmergedContact); its formations keep up to five ASW helicopters dipping round their stations (UnitFormation.CheckAI,
    // CheckForUnitLaunch "asw"); no patrol aircraft is ever sent at a submarine. At each look, on what its own side holds (no cheating):
    // 1. Hunts (Hunts, before the surface commander): a submarine contact its side has classified, or a torpedo datum (its table's first
    //    sight of a torpedo with none of our ships or aircraft near: a submarine's launch), is hunted, MaxHunts at once; a datum near a
    //    hunt's refreshes it; a hunt is given up once nothing of its submarine has been held for HuntGiveUpMinutes, or its contact is gone
    //    from the side's plot. Its datum is where the submarine was last held, led along its course while that is fresh; the furthest-on
    //    circle round it grows at the doctrine's SubEscapeKn (Radius).
    //    Its ships: up to HuntGroups of its commanded groups with ASW (sonar, an ASW rating) and no carrier or landing ship to guard (a
    //    high-value unit's escorts stay with it: the game's own single-escort assignment and the hunt's helicopters cover it), not
    //    fighting a surface target nor leaving, within HuntReachNm of the datum (a blockade's or a hunt's within its charge reach of where
    //    it holds; a convoy's escort only with the datum near its convoy, its aim kept on the convoy's 12 nm leash), the nearest, the first
    //    to the datum and the next across the submarine's likely escape. BattleCommander sails them there (Posture.Hunt: Ahead Full, the
    //    doctrine's HuntTelegraph within HuntSlowNm, active sonars on within ActiveSonarNm).
    // 2. Its aircraft (Air, after the air commander's look, its decks read fresh): HelosPerHunt helicopters from the nearest decks within
    //    reach holding an ASW loadout ready (a destroyer's too, keeping HeloReserve aboard), MpaPerHunt patrol aircraft (an air commander's
    //    search within MpaPullNm pulled in first, else launched from the nearest field or carrier), one launch a kind a hunt a look, the
    //    launches still on a deck counted. Each laid on the datum: a helicopter's dips (the datum, then on the furthest-on circle along the
    //    likely escape), a patrol aircraft's sonobuoy line across the escape (BuoysPerLine, BuoySpacingNm), again once the datum moves
    //    RepatternNm or its pattern is flown; an attack at the submarine's position as its side holds it, live, by any of them within reach
    //    with a weapon (again after AswReattackMinutes); all home once the hunt is over.
    internal static class AswCommander
    {
        // A datum within DatumMergeNm of a hunt's is that hunt's; the furthest-on circle starts BaseRadiusNm round a live datum, MaxRadiusNm at
        // most; a fresh track is led LeadMaxMinutes at most along its course. A group sails at Ahead Full beyond HuntSlowNm of its aim; a
        // convoy's escort hunts a datum within its leash and HuntLeashMarginNm. An aircraft attacks a live track within HeloAttackNm (a
        // helicopter) or MpaAttackNm; its pattern is laid again once the datum moves RepatternNm, or, its way flown, PatternRestMinutes after
        // the last. A deck's helicopter flies to a datum within its radius's HeloRadiusShare, a patrol aircraft's MpaRadiusShare.
        public const double DatumMergeNm = 6, BaseRadiusNm = 1, MaxRadiusNm = 15, LeadMaxMinutes = 15, HuntSlowNm = 8, HuntLeashMarginNm = 8;
        public const double HeloAttackNm = 10, MpaAttackNm = 30, RepatternNm = 2, PatternRestMinutes = 3, HeloRadiusShare = 0.8, MpaRadiusShare = 0.9;
        public const double LiveMinutes = 0.5;

        // The doctrine of the side's ASW: its groups' nation (the first commanded one), else its submarines', else its decks'.
        public static Doctrine SideDoctrine(BattlePicture picture) =>
            Doctrine.Of(picture.Groups.FirstOrDefault(g => g.Commanded)?.Nation ?? picture.Groups.FirstOrDefault()?.Nation ?? picture.Submarines.FirstOrDefault()?.Nation
                        ?? picture.AswDecks.FirstOrDefault()?.Nation ?? picture.Decks.FirstOrDefault()?.Nation);

        // (1.) The side's hunts at this look, its groups assigned (memory.Asw.GroupHunts, which BattleCommander reads), notes for the log.
        public static IReadOnlyList<CommandOrder> Hunts(BattlePicture picture, CommanderMemory memory, Doctrine doctrine = null)
        {
            Doctrine d = doctrine ?? SideDoctrine(picture);
            AswMemory asw = memory.Asw;
            asw.Ran = true;
            double now = picture.Minutes;
            // ((Allied battle AI, package 3) The player's requests on the picture first: this is the look's first planner
            // (AllyRequests.Apply, once a picture; the surface commander and the ASW aircraft find it done), the requests ended told here.)
            var orders = new List<CommandOrder>(AllyRequests.Apply(picture, memory));
            List<ContactPicture> subs = picture.Contacts.Where(c => c.Kind == TrackKind.Submarine && c.Classified && c.AgeMinutes <= GiveUpMinutes(picture, d) + 1e-9)
                .OrderBy(c => c.AgeMinutes).ThenBy(c => c.Key, StringComparer.Ordinal).ToList();
            List<ContactPicture> datums = picture.SubDatums.Where(c => c.AgeMinutes <= GiveUpMinutes(picture, d) + 1e-9).OrderBy(c => c.AgeMinutes).ThenBy(c => c.Key, StringComparer.Ordinal).ToList();
            // Its hunts kept up to date from what its side holds now.
            foreach (HuntMemory hunt in asw.Active.ToList())
            {
                if (picture.Contacts.FirstOrDefault(c => c.Key == hunt.Key && c.Kind == TrackKind.Submarine) is ContactPicture held)
                    hunt.Saw(held, now);
                else if (!hunt.FromDatum)
                {
                    Over(hunt, orders, "its contact gone from its side's plot (sunk, or lost: it can't tell which)");
                    continue;
                }
                foreach (ContactPicture datum in datums.Where(c => GeoPoint.DistanceNm(c.Position, hunt.Datum) <= DatumMergeNm))
                    if (now - datum.AgeMinutes > hunt.LastLive + 1e-9)
                        hunt.Saw(datum, now, keepCourse: true);
                Doctrine hd = doctrine ?? hunt.Doctrine ?? d;
                // ((Package J, sea state) A rough sea's noise shortens how long a lost submarine is worth hunting (WeatherPicture.SonarFactor).)
                double giveUp = GiveUpMinutes(picture, hd);
                if (now - hunt.LastLive > giveUp + 1e-9)
                    Over(hunt, orders, $"given up: nothing held of it for {now - hunt.LastLive:0} min ({hd.Name} gives up after {giveUp:0}"
                                       + (giveUp < hd.HuntGiveUpMinutes - 1e-9 ? $", {hd.HuntGiveUpMinutes:0} in a calm sea: sea state {picture.Weather.SeaState}" : "") + ")");
            }
            // New ones: its submarine contacts, then its torpedo datums, neither near a hunt already (a contact near a datum's hunt takes it over).
            foreach (ContactPicture subject in subs.Concat(datums))
            {
                bool datum = picture.SubDatums.Contains(subject);
                if (asw.Active.Any(h => h.Key == subject.Key))
                    continue;
                HuntMemory near = asw.Active.FirstOrDefault(h => GeoPoint.DistanceNm(h.Datum, subject.Position) <= DatumMergeNm);
                if (near != null)
                {
                    if (!datum && near.FromDatum)
                    {
                        near.Key = subject.Key;
                        near.FromDatum = false;
                        near.Name = "the submarine contact";
                        near.Saw(subject, now);
                        orders.Add(new HuntNote { Text = $"hunt {near.Number}: its datum is now the submarine contact its side holds there" });
                    }
                    continue;
                }
                if (asw.Active.Count() >= d.MaxHunts)
                {
                    if (asw.WaitTold.Add(subject.Key))
                        orders.Add(new HuntNote { Text = $"a {(datum ? "torpedo datum" : "submarine contact")} not hunted: already {d.MaxHunts} hunt{(d.MaxHunts == 1 ? "" : "s")} under way (its doctrine's most)" });
                    continue;
                }
                var hunt = new HuntMemory { Number = ++asw.HuntCount, Key = subject.Key, FromDatum = datum, Since = now, Name = datum ? "a torpedo datum" : "the submarine contact" };
                hunt.Saw(subject, now);
                // ((Package E: a mixed-nation side) Its doctrine the hunting group's: the nearest group that may hunt it,
                // else the nearest deck with ASW aircraft; else the side's.)
                hunt.Doctrine = doctrine ?? HunterDoctrine(picture, memory, subject.Position) ?? d;
                asw.Hunts[hunt.Number] = hunt;
                orders.Add(new HuntNote
                {
                    Text = $"hunt {hunt.Number} ({hunt.Doctrine.Name}) on {hunt.Name} at {hunt.Datum}, {(subject.AgeMinutes <= LiveMinutes ? "live" : $"{subject.AgeMinutes:0} min old")}"
                           + (subject.CourseDeg is double course && subject.SpeedKn is double kn && kn > 0.5 ? $", course {course:000} at {kn:0} kn" : ""),
                });
            }
            // Its groups.
            var assigned = new Dictionary<int, (int Hunt, GeoPoint Aim)>();
            foreach (HuntMemory hunt in asw.Active)
            {
                GeoPoint lead = hunt.Lead(now);
                Doctrine hd = doctrine ?? hunt.Doctrine ?? d;
                double radius = Radius(hunt, hd, now);
                List<GroupPicture> groups = picture.Groups.Where(g => !assigned.ContainsKey(g.Id) && MayHunt(g, memory) && Reaches(g, hd, lead))
                    .OrderBy(g => asw.GroupHunts.TryGetValue(g.Id, out var had) && had.Hunt == hunt.Number ? 0 : 1)
                    .ThenBy(g => GeoPoint.DistanceNm(g.Position, lead)).ThenBy(g => g.Id).Take(hd.HuntGroups).ToList();
                for (int i = 0; i < groups.Count; i++)
                {
                    GroupPicture g = groups[i];
                    GeoPoint aim = lead;
                    if (i > 0)
                    {
                        // (The next across its likely escape: ahead along its course, else beyond the datum from the first group.)
                        double escape = hunt.Course ?? (GeoPoint.DistanceNm(groups[0].Position, lead) >= 0.1 ? GeoPoint.BearingDeg(groups[0].Position, lead) : 0);
                        aim = GeoPoint.Offset(lead, escape, Math.Max(2, radius));
                    }
                    if (g.Intent == BattleIntent.Escort && g.GuardAt is GeoPoint convoy && GeoPoint.DistanceNm(convoy, aim) > ConvoyHelm.LeashNm)
                        aim = GeoPoint.Offset(convoy, GeoPoint.BearingDeg(convoy, aim), ConvoyHelm.LeashNm);
                    assigned[g.Id] = (hunt.Number, aim);
                }
            }
            asw.GroupHunts.Clear();
            foreach (var entry in assigned)
                asw.GroupHunts[entry.Key] = entry.Value;
            return orders;
        }

        private static void Over(HuntMemory hunt, List<CommandOrder> orders, string why)
        {
            hunt.Over = true;
            orders.Add(new HuntNote { Text = $"hunt {hunt.Number} on {hunt.Name} over", Reason = why });
        }

        // ((Package J, sea state) How long a hunt is kept up with nothing held: the doctrine's HuntGiveUpMinutes times the sea's sonar factor.)
        public static double GiveUpMinutes(BattlePicture picture, Doctrine d) => d.HuntGiveUpMinutes * picture.Weather.SonarFactor;

        // ((Package J, sea state) Too rough for its helicopters: above the doctrine's HeloMaxSeaState they neither dip nor launch.)
        public static bool TooRoughForHelos(BattlePicture picture, Doctrine d) => picture.Weather.SeaState > d.HeloMaxSeaState;

        // A group that may hunt: commanded, with ships, not a convoy or a landing, nor leaving, with ASW (a ship with an ASW rating or a sonar
        // and an ASW weapon or torpedo), no carrier or amphibious ship to guard, not on a surface target nor leaving.
        public static bool MayHunt(GroupPicture g, CommanderMemory memory)
        {
            if (!g.Commanded || g.Units.Count == 0 || g.Convoy || g.Landing || g.Intent == BattleIntent.Withdraw || g.Intent == BattleIntent.Land)
                return false;
            // ((Allied battle AI, package 3) Nor one under a request of the player's (AllyRequests.Takes): it does what he asked.)
            if (AllyRequests.Takes(memory, g.Id))
                return false;
            if (g.Units.Any(u => u.Role == ContactRole.Carrier || u.Role == ContactRole.Amphibious))
                return false;
            if (!g.Units.Any(u => u.Rating.Asw > 0 || u.Sonar && u.Weapons.Any(w => (w.Kind == WeaponKind.AntiSubmarine || w.Kind == WeaponKind.Torpedo) && w.Rounds > 0)))
                return false;
            GroupMemory own = memory.Groups.TryGetValue(g.Id, out GroupMemory m) ? m : null;
            return own == null || !own.Final && own.Posture != Posture.Close && own.Posture != Posture.StandOff && own.Posture != Posture.Shadow && own.Posture != Posture.Withdraw;
        }

        // Within its reach: a charging group's (a blockade, a hunt, a port's approaches) from where it holds, a convoy's escort from its convoy
        // (its leash and a margin), any other HuntReachNm from where it is.
        private static bool Reaches(GroupPicture g, Doctrine d, GeoPoint datum) =>
            g.Intent == BattleIntent.Escort ? g.GuardAt is GeoPoint convoy && GeoPoint.DistanceNm(convoy, datum) <= ConvoyHelm.LeashNm + HuntLeashMarginNm
            : g.Charges ? GeoPoint.DistanceNm(g.HoldsAt, datum) <= BattleOrders.ChargeReachNm
            : GeoPoint.DistanceNm(g.Position, datum) <= d.HuntReachNm;

        // The furthest-on circle round a hunt's datum: BaseRadiusNm, and the doctrine's SubEscapeKn for every minute since it was last held.
        // ((Package E) The doctrine of the hunters nearest `datum`: the nearest group that may hunt (MayHunt), else the nearest deck with ASW
        // aircraft; null: none.)
        private static Doctrine HunterDoctrine(BattlePicture picture, CommanderMemory memory, GeoPoint datum) =>
            picture.Groups.Where(g => MayHunt(g, memory) && g.Nation != null).OrderBy(g => GeoPoint.DistanceNm(g.Position, datum)).ThenBy(g => g.Id).Select(g => Doctrine.Of(g.Nation)).FirstOrDefault()
            ?? picture.AswDecks.Where(k => k.Working && !string.IsNullOrEmpty(k.Nation)).OrderBy(k => GeoPoint.DistanceNm(k.Position, datum)).ThenBy(k => k.Tag, StringComparer.Ordinal)
                .Select(k => Doctrine.Of(k.Nation)).FirstOrDefault();

        public static double Radius(HuntMemory hunt, Doctrine d, double now) => Math.Min(MaxRadiusNm, BaseRadiusNm + Math.Max(0, now - hunt.LastLive) * d.SubEscapeKn / 60);

        // ((1.0.1 aswflank; Levenna: "ASW ships at flank a few nm off a submarine") The telegraph the game's own chase of a submarine
        // (VesselStates.ClassifySubmergedContact: flank until about 3 nm from the boat's true position) is held to for a ship of a group on
        // one of its hunts: the hunt's own (Ahead Full beyond HuntSlowNm of its aim, the doctrine's HuntTelegraph within; BattleCommander);
        // null: not on a hunt, the game's own. Only ever lowers it (Patches/HuntChasePatch: the chase step's own request clamped): the game's slower speeds within 3 nm stay.)
        public static int? ChaseCap(GroupMemory group) => group?.Posture == Posture.Hunt ? group.Telegraph ?? BattleOrders.AheadFull : (int?)null;

        // (2.) The side's ASW aircraft at this look: launches, pulls, patterns, attacks and recalls.
        public static IReadOnlyList<CommandOrder> Air(BattlePicture picture, CommanderMemory memory, Doctrine doctrine = null)
        {
            Doctrine side = doctrine ?? SideDoctrine(picture);
            AswMemory asw = memory.Asw;
            double now = picture.Minutes;
            // ((Allied battle AI, package 3) The player's requests on the picture (done already at a whole look: Hunts):
            // a deck held back launches nothing, AllyRequests.HeldBackDecks.)
            var orders = new List<CommandOrder>(AllyRequests.Apply(picture, memory));
            // ((Package F) What the carrier ops commander's plans keep aboard (its stations' next reliefs, its reserve) is not the hunts'.)
            DeckCommander.ApplyHolds(picture);
            foreach (HuntMemory hunt in asw.Hunts.Values.OrderBy(h => h.Number))
            {
                // ((Package E) Each hunt by its own doctrine: its hunting group's nation, Hunts.)
                Doctrine d = doctrine ?? hunt.Doctrine ?? side;
                List<AswAircraftPicture> tasked = picture.AswAir.Where(a => a.Hunt == hunt.Number).OrderBy(a => a.Key, StringComparer.Ordinal).ToList();
                if (hunt.Over)
                {
                    foreach (AswAircraftPicture a in tasked.Where(a => !a.Leaving && asw.AirOf(a.Key).HomeSent == false))
                    {
                        asw.AirOf(a.Key).HomeSent = true;
                        orders.Add(new AswHomeOrder { Key = a.Key, Hunt = hunt.Number, Reason = $"hunt {hunt.Number} over" });
                    }
                    continue;
                }
                GeoPoint datum = hunt.Lead(now);
                double radius = Radius(hunt, d, now);
                // Helicopters: one launch a look while short.
                // ((Package J, sea state) None in a sea above the doctrine's HeloMaxSeaState: those up called home (a dip in it is no use, and
                // their deck can't take them back much longer), told once a hunt; its patrol aircraft and ships hunt on.)
                bool rough = TooRoughForHelos(picture, d);
                if (rough)
                {
                    List<AswAircraftPicture> dipping = tasked.Where(a => a.Helicopter && !a.Leaving && !asw.AirOf(a.Key).HomeSent).ToList();
                    foreach (AswAircraftPicture a in dipping)
                    {
                        asw.AirOf(a.Key).HomeSent = true;
                        orders.Add(new AswHomeOrder { Key = a.Key, Hunt = hunt.Number, Reason = $"sea state {picture.Weather.SeaState}: too rough to dip ({d.Name}: {d.HeloMaxSeaState} at most)" });
                    }
                    if (asw.RoughTold.Add(hunt.Number))
                        orders.Add(new HuntNote { Text = $"hunt {hunt.Number} on {hunt.Name}: no helicopters", Reason = $"sea state {picture.Weather.SeaState}, above {d.Name}'s {d.HeloMaxSeaState} for dipping" });
                    tasked.RemoveAll(a => a.Helicopter);
                }
                // ((Package L2: relief of dipping helicopters before bingo) A hunt's helicopter whose bingo comes within
                // its relief's lead (ReliefLeadMinutes) and its doctrine's ReliefMarginMinutes: relieved by a helicopter of its own deck and
                // type first (a helicopter only, never a patrol aircraft), it dips on meanwhile; sent home once the hunt has its helicopters
                // up without it.)
                if (!rough)
                    foreach (AswAircraftPicture a in tasked.Where(a => a.Helicopter && !a.Leaving && !asw.AirOf(a.Key).Relieved))
                    {
                        double lead = ReliefLeadMinutes(picture, a, datum);
                        if (a.BingoMinutes > lead + d.ReliefMarginMinutes + 1e-9)
                            continue;
                        if (Launch(picture, d, hunt, datum, helo: true, fromDeck: a.HomeTag, ofType: a.Type) is AswLaunchOrder relief)
                        {
                            asw.AirOf(a.Key).Relieved = true;
                            relief.Reason = $"relieves {a.Key} on hunt {hunt.Number} before its bingo in {a.BingoMinutes:0} min (its relief {lead:0} min away)";
                            orders.Add(relief);
                        }
                        // (None able: it isn't marked relieved (it dips on, counted as the hunt's, a relief tried again each
                        // look), told once.)
                        else if (!asw.AirOf(a.Key).ReliefTold)
                        {
                            asw.AirOf(a.Key).ReliefTold = true;
                            orders.Add(new HuntNote { Text = $"hunt {hunt.Number} on {hunt.Name}: {a.Key} not relieved yet", Reason = $"its bingo in {a.BingoMinutes:0} min and no helicopter able aboard a deck in reach" });
                        }
                    }
                // (A relief launched at this look counts: pending from the next.)
                int helos = tasked.Count(a => a.Helicopter && !a.Leaving && !asw.AirOf(a.Key).Relieved) + picture.AswPending.Count(p => p.Hunt == hunt.Number && p.Helo)
                            + orders.OfType<AswLaunchOrder>().Count(o => o.Helo && o.Hunt == hunt.Number);
                if (!rough && helos < d.HelosPerHunt && Launch(picture, d, hunt, datum, helo: true) is AswLaunchOrder helo)
                    orders.Add(helo);
                if (tasked.Count(a => a.Helicopter && !a.Leaving && !asw.AirOf(a.Key).Relieved) >= d.HelosPerHunt)
                    foreach (AswAircraftPicture a in tasked.Where(a => a.Helicopter && !a.Leaving && asw.AirOf(a.Key).Relieved && !asw.AirOf(a.Key).HomeSent).ToList())
                    {
                        asw.AirOf(a.Key).HomeSent = true;
                        orders.Add(new AswHomeOrder { Key = a.Key, Hunt = hunt.Number, Reason = "relieved: its relief on the hunt" });
                        tasked.Remove(a);
                    }
                // Patrol aircraft: a search pulled in, else one launched.
                int mpa = tasked.Count(a => !a.Helicopter && !a.Leaving) + picture.AswPending.Count(p => p.Hunt == hunt.Number && !p.Helo);
                if (mpa < d.MpaPerHunt)
                {
                    AswAircraftPicture search = picture.AswAir.Where(a => a.Hunt == null && a.Mission == AirMission.Search && !a.Helicopter && !a.Leaving && (a.Buoys > 0 || a.Weapons > 0)
                                                                          && GeoPoint.DistanceNm(a.Position, datum) <= d.MpaPullNm)
                        .OrderBy(a => GeoPoint.DistanceNm(a.Position, datum)).ThenBy(a => a.Key, StringComparer.Ordinal).FirstOrDefault();
                    if (search != null)
                    {
                        search.Hunt = hunt.Number;
                        tasked.Add(search);
                        orders.Add(new AswPullOrder
                        {
                            Key = search.Key, Hunt = hunt.Number,
                            Reason = $"a search {GeoPoint.DistanceNm(search.Position, datum):0} nm from the datum, with {search.Buoys} sonobuoys and {search.Weapons} ASW weapons, pulled into hunt {hunt.Number}",
                        });
                    }
                    else if (Launch(picture, d, hunt, datum, helo: false) is AswLaunchOrder patrol)
                        orders.Add(patrol);
                }
                // Each aircraft's work: an attack on a live track in reach, else its pattern on the datum.
                ContactPicture held = picture.Contacts.FirstOrDefault(c => c.Key == hunt.Key && c.Kind == TrackKind.Submarine && c.AgeMinutes <= LiveMinutes + 1e-9);
                foreach (AswAircraftPicture a in tasked.Where(a => !a.Leaving))
                {
                    AswAirMemory own = asw.AirOf(a.Key);
                    // (The game busy with it (an engage task: its drop under way; a weapon aligning): left to finish, no
                    // attack nor pattern over it.)
                    if (a.Busy)
                        continue;
                    // ((Package L2: helicopters held back from fighters) A helicopter with hostile fighters closing within
                    // its doctrine's HeloFighterNm draws back toward its nearest ship; ScoutClearMinutes clear of them, back on its pattern.)
                    if (a.Helicopter)
                    {
                        ContactPicture fighter = FightersClosing(picture, d, a.Position).FirstOrDefault();
                        if (fighter != null)
                        {
                            own.ClearSince = null;
                            if (!own.Withdrawn && ShipNearest(picture, a.Position) is GeoPoint refuge)
                            {
                                own.Withdrawn = true;
                                orders.Add(new AswWithdrawOrder
                                {
                                    Key = a.Key, Hunt = hunt.Number, To = refuge,
                                    Reason = $"{(fighter.Identified ? fighter.Name : "an unidentified fast mover")} {GeoPoint.DistanceNm(fighter.Position, a.Position):0} nm off, closing: back toward its ships ({d.Name} keeps its helicopters out of fighters' way)",
                                });
                            }
                            continue;
                        }
                        if (own.Withdrawn)
                        {
                            own.ClearSince ??= now;
                            if (now - own.ClearSince.Value < DeckCommander.ScoutClearMinutes - 1e-9)
                                continue;
                            (own.Withdrawn, own.ClearSince, own.PatternAt) = (false, null, null);
                        }
                    }
                    // ((Allied battle AI, package 2) Kept clear of its friends (KeepClear.Asw): no torpedo nor depth
                    // charge is dropped on a submarine's track while a friend's submarine (for the allied commander, one of the player's
                    // boats) is within KeepClear.AswNm of it; the aircraft keeps its pattern, and the attack is tried again at each look.
                    // Told once a spell. An enemy side has no friends: never held.)
                    bool attacks = held != null && a.Weapons > 0 && now - own.LastAttackAt >= d.AswReattackMinutes - 1e-9
                                   && GeoPoint.DistanceNm(a.Position, held.Position) <= (a.Helicopter ? HeloAttackNm : MpaAttackNm);
                    if (attacks && KeepClear.Asw(picture, held.Position) is KeepClear.Held clear)
                    {
                        KeepClear.Tell(asw.WaitTold, $"asw: {a.Key}", orders, $"ASW: {a.Key} holds its fire on the submarine at {held.Position} (hunt {hunt.Number}): {clear.Text}");
                        attacks = false;
                    }
                    else if (attacks)
                        KeepClear.Free(asw.WaitTold, $"asw: {a.Key}");
                    if (attacks)
                    {
                        (own.PreviousAttackAt, own.PreviousPatternGivenAt) = (own.LastAttackAt, own.PatternGivenAt);
                        own.LastAttackAt = now;
                        own.PatternGivenAt = now;
                        orders.Add(new AswAttackOrder
                        {
                            Key = a.Key, Hunt = hunt.Number, TargetKey = held.Key, At = held.Position,
                            Reason = $"its side holds the submarine live {GeoPoint.DistanceNm(a.Position, held.Position):0.0} nm off ({a.Weapons} ASW weapon{(a.Weapons == 1 ? "" : "s")} aboard)",
                        });
                        continue;
                    }
                    // ((1.0.1 aswflank) A buoy-only helicopter (no dipping sonar) with neither buoys nor weapons left goes home too.)
                    bool dips = a.Helicopter && a.Dips;
                    if (!dips && a.Buoys == 0 && a.Weapons == 0)
                    {
                        if (!own.HomeSent)
                        {
                            own.HomeSent = true;
                            orders.Add(new AswHomeOrder { Key = a.Key, Hunt = hunt.Number, Reason = "no sonobuoys nor ASW weapons left" });
                        }
                        continue;
                    }
                    // (After an attack, no pattern until its attack run is flown (its way idle) or its re-attack time has
                    // passed: a pattern's RemoveWaypoints would wipe the attack waypoint a look later.)
                    if (now - own.LastAttackAt < d.AswReattackMinutes - 1e-9 && !a.Idle)
                        continue;
                    bool moved = own.PatternAt == null || GeoPoint.DistanceNm(own.PatternAt.Value, datum) >= RepatternNm;
                    if (!moved && !(a.Idle && now - own.PatternGivenAt >= PatternRestMinutes - 1e-9))
                        continue;
                    var pattern = new AswPatternOrder
                    {
                        Key = a.Key, Hunt = hunt.Number, Helo = dips, Buoys = !dips && a.Buoys > 0, Fresh = moved,
                        Reason = $"hunt {hunt.Number}: its datum {(now - hunt.LastLive <= LiveMinutes ? "live" : $"{now - hunt.LastLive:0} min old")}, {radius:0.0} nm round"
                                 + (a.Helicopter && !a.Dips ? "; no dipping sonar: a sonobuoy line" : ""),
                    };
                    pattern.Points.AddRange(dips ? Dips(datum, radius, hunt.Course, d.DipsPerPattern)
                                            : a.Buoys > 0 ? BuoyLine(datum, radius, hunt.Course, Math.Min(a.Buoys, d.BuoysPerLine), d.BuoySpacingNm)
                                            : new List<GeoPoint> { datum });
                    own.PatternAt = datum;
                    own.PatternGivenAt = now;
                    orders.Add(pattern);
                }
            }
            return orders;
        }

        // A launch for `hunt` from the nearest deck that can: a helicopter (an ASW loadout ready beyond the deck's reserve, the datum within
        // HeloReachNm and its radius's share) or a patrol aircraft (a fixed-wing type with an ASW loadout ready, the datum within its radius's
        // share); the deck's ready counts taken down (the air commander's picture of the same deck too: no double tasking at this look).
        // ((Package L2) The hostile fighters its side holds live within the doctrine's HeloFighterNm of `at` and closing on it (or within half of
        // that): identified fighters, or unidentified fast movers (as package F's scouts' threats), nearest first.)
        public static List<ContactPicture> FightersClosing(BattlePicture picture, Doctrine d, GeoPoint at) =>
            AirCommander.AirContacts(picture)
                .Where(c => c.Classified && c.AgeMinutes <= 1e-9 && (c.Identified ? c.AirFighter : (c.SpeedKn ?? 0) >= DeckCommander.FastMoverKn)
                            && GeoPoint.DistanceNm(c.Position, at) <= d.HeloFighterNm + 1e-9
                            && (GeoPoint.DistanceNm(c.Position, at) <= d.HeloFighterNm / 2 + 1e-9
                                || c.CourseDeg is double course && (c.SpeedKn ?? 0) > 1
                                && Math.Abs(((course - GeoPoint.BearingDeg(c.Position, at)) % 360 + 540) % 360 - 180) <= DeckCommander.ClosingDeg))
                .OrderBy(c => GeoPoint.DistanceNm(c.Position, at)).ThenBy(c => c.Key, StringComparer.Ordinal).ToList();

        // ((Package L2) The side's ship nearest `at` (its groups' ships and its decks at sea), under its air defence; null: none.)
        public static GeoPoint? ShipNearest(BattlePicture picture, GeoPoint at) =>
            picture.Groups.SelectMany(g => g.Units.Select(u => u.Position)).Concat(picture.AswDecks.Where(k => k.Kind != DeckKind.Airfield).Select(k => k.Position))
                .OrderBy(p => GeoPoint.DistanceNm(p, at)).Select(p => (GeoPoint?)p).FirstOrDefault();

        // ((Package L2) How long a relief for hunt helicopter `a` takes to reach the datum: its deck's (else the nearest helicopter deck's)
        // ready-up of its type's ASW loadout less the deck's active time (DeckCommander.ReadyUpOf), the launch, and the flight at HeloKn.)
        public const double HeloKn = 100;

        public static double ReliefLeadMinutes(BattlePicture picture, AswAircraftPicture a, GeoPoint datum)
        {
            DeckPicture deck = picture.AswDecks.FirstOrDefault(k => k.Tag == a.HomeTag)
                               ?? picture.AswDecks.Where(k => k.Aboard.Any(t => t.Helicopter)).OrderBy(k => GeoPoint.DistanceNm(k.Position, datum)).ThenBy(k => k.Tag, StringComparer.Ordinal).FirstOrDefault();
            if (deck == null)
                return DeckCommander.LaunchMinutes + 30;
            double readyUp = deck.Aboard.Where(t => t.Helicopter && (a.Type == null || t.Type == a.Type)).SelectMany(t => t.Loadouts).Where(l => l.Role == Core.AI.AirRole.Asw)
                .Select(l => l.ReadyUpMinutes).DefaultIfEmpty(30).Min();
            return DeckCommander.ReadyUpOf(deck, readyUp) + DeckCommander.LaunchMinutes + GeoPoint.DistanceNm(deck.Position, datum) / HeloKn * 60;
        }

        // ((Package L2) `fromDeck`, `ofType`: a relief's, its deck's and its type's first, whatever the distance.)
        private static AswLaunchOrder Launch(BattlePicture picture, Doctrine d, HuntMemory hunt, GeoPoint datum, bool helo, string fromDeck = null, string ofType = null)
        {
            AswLaunchOrder best = null;
            double bestNm = double.MaxValue;
            // ((Allied battle AI, package 3) Not from a deck of a group the player asked to hold back: AllyRequests.HeldBackDecks.)
            ISet<string> held = AllyRequests.HeldBackDecks(picture);
            foreach (DeckPicture deck in picture.AswDecks.Where(k => k.Working && !held.Contains(k.Tag)).OrderBy(k => k.Tag, StringComparer.Ordinal))
            {
                double nm = GeoPoint.DistanceNm(deck.Position, datum);
                foreach (AboardPicture type in deck.Aboard.Where(a => a.Helicopter == helo && a.Count > (helo ? d.HeloReserve : 0)))
                    foreach (LoadoutPicture loadout in type.Loadouts.Where(l => l.Role == Core.AI.AirRole.Asw && l.Ready > (helo ? d.HeloReserve : 0)))
                    {
                        double reach = helo ? Math.Min(d.HeloReachNm, loadout.RadiusNm > 0 ? loadout.RadiusNm * HeloRadiusShare : d.HeloReachNm)
                            : loadout.RadiusNm > 0 ? loadout.RadiusNm * MpaRadiusShare : BattlePictures.MaxAirStrikeNm;
                        // (A relief's own deck and type ranked first: a thousand miles nearer each.)
                        double rank = nm - (fromDeck != null && deck.Tag == fromDeck ? 2000 : 0) - (ofType != null && type.Type == ofType ? 1000 : 0);
                        if (nm > reach || rank >= bestNm)
                            continue;
                        bestNm = rank;
                        best = new AswLaunchOrder
                        {
                            Hunt = hunt.Number, DeckTag = deck.Tag, DeckName = deck.Name, Type = type.Type, Loadout = loadout.Name, Helo = helo, Datum = datum,
                            Reason = $"hunt {hunt.Number}: the datum {nm:0} nm from it",
                        };
                    }
            }
            if (best != null)
            {
                Took(picture.AswDecks, best);
                Took(picture.Decks, best);
            }
            return best;
        }

        // One aircraft of a type taken from a deck's ready counts.
        private static void Took(IEnumerable<DeckPicture> decks, AswLaunchOrder launch)
        {
            foreach (AboardPicture type in decks.Where(k => k.Tag == launch.DeckTag).SelectMany(k => k.Aboard).Where(a => a.Type == launch.Type))
            {
                type.Count = Math.Max(0, type.Count - 1);
                foreach (LoadoutPicture loadout in type.Loadouts)
                {
                    if (string.Equals(loadout.Name, launch.Loadout, StringComparison.OrdinalIgnoreCase))
                        loadout.Ready = Math.Max(0, loadout.Ready - 1);
                    loadout.Ready = Math.Min(loadout.Ready, type.Count);
                    loadout.StrikeReady = Math.Min(loadout.StrikeReady, type.Count);
                    loadout.CapReady = Math.Min(loadout.CapReady, type.Count);
                }
            }
        }

        // A helicopter's dips: the datum, then on the furthest-on circle (1.5 to 6 nm out) along the likely escape (its course, and 60° either
        // side; none known: round the circle), `count` in all.
        public static List<GeoPoint> Dips(GeoPoint datum, double radius, double? course, int count)
        {
            double r = Math.Max(1.5, Math.Min(6, radius));
            var points = new List<GeoPoint> { datum };
            double[] bearings = course is double c ? new[] { c, c + 60, c - 60, c + 180 } : new double[] { 0, 120, 240, 60 };
            foreach (double b in bearings)
            {
                if (points.Count >= Math.Max(1, count))
                    break;
                points.Add(GeoPoint.Offset(datum, (b % 360 + 360) % 360, r));
            }
            return points;
        }

        // A patrol aircraft's sonobuoy line: `count` buoys `spacingNm` apart across the likely escape (its course), centred ahead of the datum
        // on the furthest-on circle; no course known: round the datum on that circle (a barrier all round).
        public static List<GeoPoint> BuoyLine(GeoPoint datum, double radius, double? course, int count, double spacingNm)
        {
            var points = new List<GeoPoint>();
            if (count <= 0)
                return points;
            if (course is double c)
            {
                GeoPoint centre = GeoPoint.Offset(datum, c, Math.Max(1, radius));
                for (int i = 0; i < count; i++)
                {
                    double off = (i - (count - 1) / 2.0) * spacingNm;
                    points.Add(Math.Abs(off) < 1e-9 ? centre : GeoPoint.Offset(centre, off > 0 ? c + 90 : c - 90, Math.Abs(off)));
                }
                return points;
            }
            double ring = Math.Max(Math.Max(1, radius), spacingNm * count / (2 * Math.PI));
            for (int i = 0; i < count; i++)
                points.Add(GeoPoint.Offset(datum, 360.0 * i / count, ring));
            return points;
        }
    }

    // (Package D) The ASW commander's memory for one battle: its hunts by number (each on a contact's tag or a datum's key), how many it has begun, its
    // groups on hunts (BattleCommander reads it: the hunt and the group's aim), its aircraft by key, the subjects it said it couldn't hunt;
    // Ran: it has looked at least once (BattleCommander leaves submarines to it from then; before, or without it, the 0.23 charge rule).
    internal sealed class AswMemory
    {
        public bool Ran;
        public readonly Dictionary<int, HuntMemory> Hunts = new Dictionary<int, HuntMemory>();
        public int HuntCount;
        public readonly Dictionary<int, (int Hunt, GeoPoint Aim)> GroupHunts = new Dictionary<int, (int, GeoPoint)>();
        public readonly Dictionary<string, AswAirMemory> Air = new Dictionary<string, AswAirMemory>();
        public readonly HashSet<string> WaitTold = new HashSet<string>();
        // ((Package J) The hunts told their helicopters can't fly in the sea there is.)
        public readonly HashSet<int> RoughTold = new HashSet<int>();

        public IEnumerable<HuntMemory> Active => Hunts.Values.Where(h => !h.Over).OrderBy(h => h.Number);

        public AswAirMemory AirOf(string key)
        {
            if (!Air.TryGetValue(key, out AswAirMemory memory))
                Air[key] = memory = new AswAirMemory();
            return memory;
        }

        // A group's hunt (null: none).
        public HuntMemory HuntOf(int groupId) =>
            GroupHunts.TryGetValue(groupId, out var on) && Hunts.TryGetValue(on.Hunt, out HuntMemory hunt) && !hunt.Over ? hunt : null;
    }

    // (Package D) One hunt: its number, its subject (a contact's key, or a torpedo datum's), its datum and when it was last held there, the
    // submarine's course and speed as last held (a datum keeps the contact's), over or not.
    internal sealed class HuntMemory
    {
        public int Number;
        public string Key, Name;
        public bool FromDatum, Over;
        public double Since, LastLive = double.NegativeInfinity;
        public GeoPoint Datum;
        public double? Course, Speed;
        // ((Package E) Its doctrine: its hunting group's nation (null: the side's).)
        public Doctrine Doctrine;

        // What its side holds of it now (`keepCourse`: a datum, which knows no course).
        public void Saw(ContactPicture subject, double now, bool keepCourse = false)
        {
            Datum = subject.Position;
            LastLive = Math.Max(LastLive, now - subject.AgeMinutes);
            if (!keepCourse)
                (Course, Speed) = (subject.CourseDeg, subject.SpeedKn);
        }

        // Its datum led along its course and speed since it was last held, AswCommander.LeadMaxMinutes at most.
        public GeoPoint Lead(double now) =>
            Course is double c && Speed is double kn && kn > 0.5 ? GeoPoint.Offset(Datum, c, kn * Math.Min(AswCommander.LeadMaxMinutes, Math.Max(0, now - LastLive)) / 60) : Datum;
    }

    // (Package D) One of its ASW aircraft: the datum its pattern was laid round and when, its last attack, sent home.
    internal sealed class AswAirMemory
    {
        public GeoPoint? PatternAt;
        public double PatternGivenAt = double.NegativeInfinity, LastAttackAt = double.NegativeInfinity;
        public bool HomeSent;
        // ((Package L2) Its relief launched (it dips on until the relief is up); drawn back toward its ships from fighters closing (where it
        // was sent, its hunt's pattern given again once clear).)
        public bool Relieved, ReliefTold, Withdrawn;
        public double? ClearSince;
        // (Its attack before the last, given back when the Game layer gave none (AttackRefused): no re-attack
        // wait, no pattern held back, for an attack that never went.)
        public double PreviousAttackAt = double.NegativeInfinity, PreviousPatternGivenAt = double.NegativeInfinity;

        public void AttackRefused() => (LastAttackAt, PatternGivenAt) = (PreviousAttackAt, PreviousPatternGivenAt);
    }

    // (Package D) A line of the ASW commander's for the log: a hunt begun, over, taken over by a contact, not hunted.
    internal sealed class HuntNote : CommandOrder
    {
        public string Text;

        public HuntNote() => GroupId = -1;

        public override string Describe() => Reason == null ? $"ASW: {Text}" : $"ASW: {Text} ({Reason})";
    }

    // (Package D) An ASW aircraft launched for a hunt from a deck: a helicopter or a patrol aircraft, its type and loadout, flying to the datum.
    internal sealed class AswLaunchOrder : CommandOrder
    {
        public int Hunt;
        public string DeckTag, DeckName, Type, Loadout;
        public bool Helo;
        public GeoPoint Datum;

        public AswLaunchOrder() => GroupId = -1;

        public override string Describe() => $"ASW: {(Helo ? "a helicopter" : "a patrol aircraft")} ({Type}, {Loadout}) launched from {DeckName} for hunt {Hunt} ({Reason})";
    }

    // (Package D) An air commander's search pulled into a hunt.
    internal sealed class AswPullOrder : CommandOrder
    {
        public string Key;
        public int Hunt;

        public AswPullOrder() => GroupId = -1;

        public override string Describe() => $"ASW: {Key} pulled into hunt {Hunt} ({Reason})";
    }

    // (Package D) An aircraft's pattern on a hunt's datum: a helicopter's dips, a patrol aircraft's sonobuoys (Buoys), else an orbit there;
    // Fresh: laid on a datum that moved (an idle aircraft's repeat isn't logged).
    internal sealed class AswPatternOrder : CommandOrder
    {
        public string Key;
        public int Hunt;
        public bool Helo, Buoys, Fresh;
        public readonly List<GeoPoint> Points = new List<GeoPoint>();

        public AswPatternOrder() => GroupId = -1;

        public override string Describe() =>
            $"ASW: {Key} {(Helo ? $"dips {Points.Count} times" : Buoys ? $"lays {Points.Count} sonobuoys" : "orbits")} round {Points.FirstOrDefault()} ({Reason})";
    }

    // (Package D) An aircraft's attack at a submarine where its side holds it, live (a position attack: the side's track, not the truth).
    internal sealed class AswAttackOrder : CommandOrder
    {
        public string Key, TargetKey;
        public int Hunt;
        public GeoPoint At;

        public AswAttackOrder() => GroupId = -1;

        public override string Describe() => $"ASW: {Key} attacks the submarine at {At} (hunt {Hunt}; {Reason})";
    }

    // (Package D) An ASW aircraft sent home (its hunt over, nothing left to lay or drop).
    // ((Package L2) A hunt's helicopter drawn back toward its nearest ship from fighters closing (its waypoints dropped, one there).)
    internal sealed class AswWithdrawOrder : CommandOrder
    {
        public string Key;
        public int Hunt;
        public GeoPoint To;

        public AswWithdrawOrder() => GroupId = -1;

        public override string Describe() => $"ASW: {Key} (hunt {Hunt}) draws back to {To} ({Reason})";
    }

    internal sealed class AswHomeOrder : CommandOrder
    {
        public string Key;
        public int Hunt;

        public AswHomeOrder() => GroupId = -1;

        public override string Describe() => $"ASW: {Key} home ({Reason})";
    }
}
