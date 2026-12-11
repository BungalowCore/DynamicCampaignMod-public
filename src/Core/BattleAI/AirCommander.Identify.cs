using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Geo;

namespace DynamicCampaignMod.Core.BattleAI
{
    // (0.25, Battle AI overhaul, package L2: identification by doctrine; an enemy flew past an air wing without trying to
    // identify it: no commander used Order.Type.Identify, intercepts need identified tracks) The game's own
    // visual identification (the game's code, 0.8.6: an AI aircraft whose AI._objectToIdentify is set to a contact its table holds unidentified
    // leaves its Default state for AircraftStates.IdentifyAirContact (an air contact) or IdentifySurfaceContact (a ship), flies to intercept
    // it at its second-fastest speed, adds it to its _contactsToInvestigate, and ends once its side knows the contact's side (Vehicle.
    // CurrentRelationship no longer Unknown), it is gone, too far (0.9 of its range on the map) or its order changed; Aircraft.cs: the
    // transitions from Default, MaritimePatrol, Loitering):
    // - Identify: an unknown air contact (not classified: its side not known) its table holds live within the doctrine's IdRingNm of its
    //   ships or decks: the nearest free fighter pair up (a CAP's or an intercept's, not one on an intercept or the game's own engagement,
    //   never a campaign flight) goes to identify it (IdentifyOrder); one pair a contact; let go (Release) once it is classified (its
    //   intercept then the package C rules'), lost, gone beyond IdRingNm x InterceptHoldFactor, or the pair gone; a pair on an intercept
    //   is never taken;
    // - Investigate: a search aircraft up (the air commander's, not one pulled into a hunt, not fleeing fighters: package F's scouts' own
    //   evasion first) that has an unidentified ship its table holds live within ScoutInvestigateNm of it stops its search: unclassified,
    //   it goes to identify it (the game's IdentifySurfaceContact, IdentifyOrder); classified but not identified, it shadows it from just
    //   outside the ship's air defence as its side knows it (ShadowOrder: SamReach, CapSamMarginNm; the unknown stand-in's reach for an
    //   unidentified ship), re-aimed as the ship moves ReaimNm, for ShadowMinutes at most, its track live on its side's table meanwhile (what
    //   it reports goes into the picture: the side's table is shared); then home (its search done). One scout a ship.
    internal static partial class AirCommander
    {
        public const double ShadowMinutes = 30;
        // ((L2) A pair not done identifying in this time (out of its reach, the game's state given up) goes back on
        // its station.)
        public const double IdentifyMostMinutes = 12;

        private static void Identify(BattlePicture picture, Doctrine d, AirMemory air, List<CommandOrder> orders)
        {
            var near = new List<GeoPoint>(picture.Decks.Select(x => x.Position).Concat(picture.Groups.SelectMany(g => g.Units.Select(u => u.Position))));
            double Nearest(ContactPicture c) => near.Count == 0 ? double.MaxValue : near.Min(p => GeoPoint.DistanceNm(p, c.Position));
            List<ContactPicture> unknown = AirContacts(picture).Where(c => !c.Classified && c.AgeMinutes <= 1e-9 && Nearest(c) <= d.IdRingNm * InterceptHoldFactor + 1e-9).ToList();
            var decks = new HashSet<string>(picture.Decks.Select(x => x.Tag));
            List<IGrouping<string, AircraftPicture>> pairs = picture.Aircraft
                .Where(a => a.Fighter && !a.Campaign && a.HomeTag != null && decks.Contains(a.HomeTag)
                            && (a.Mission == AirMission.Cap || a.Mission == AirMission.Intercept || a.Mission == AirMission.Other))
                .GroupBy(a => a.PairKey ?? a.Key).ToList();
            foreach (var entry in air.Identifying.OrderBy(e => e.Key, StringComparer.Ordinal).ToList())
            {
                IGrouping<string, AircraftPicture> pair = pairs.FirstOrDefault(p => p.Key == entry.Key);
                ContactPicture target = unknown.FirstOrDefault(c => c.Key == entry.Value.Target);
                bool expired = picture.Minutes - entry.Value.Since >= IdentifyMostMinutes - 1e-9;
                if (pair != null && target != null && !air.Intercepts.ContainsKey(entry.Key) && !expired)
                    continue;
                air.Identifying.Remove(entry.Key);
                var release = new IdentifyOrder
                {
                    PairKey = entry.Key, TargetKey = entry.Value.Target, Release = true, Air = true,
                    Reason = pair == null ? "its fighters gone home, short of fuel, or down" : air.Intercepts.ContainsKey(entry.Key) ? "taken for an intercept"
                        : AirContacts(picture).Any(c => c.Key == entry.Value.Target && c.Classified) ? "the contact classified"
                        : expired && target != null ? $"{IdentifyMostMinutes:0} min without classifying it: back on its station"
                        : $"the contact lost or beyond {d.IdRingNm * InterceptHoldFactor:0} nm",
                };
                if (pair != null)
                    release.Keys.AddRange(pair.Select(a => a.Key));
                orders.Add(release);
            }
            var taken = new HashSet<string>(air.Identifying.Values.Select(v => v.Target));
            // ((L2: a CAP of two pairs keeps one on station) A deck's CAP pairs (those of its fighters on CAP); one of a
            // deck that has two or more is never taken while it would leave none on station; a deck's lone pair may go (it is all there is).)
            int OnCap(string deck) => pairs.Count(p => p.First().HomeTag == deck && p.First().Mission == AirMission.Cap);
            int Identifying(string deck) => pairs.Count(p => p.First().HomeTag == deck && air.Identifying.ContainsKey(p.Key));
            bool Free(IGrouping<string, AircraftPicture> p) => p.First().Mission != AirMission.Cap || OnCap(p.First().HomeTag) <= 1
                                                               || OnCap(p.First().HomeTag) - Identifying(p.First().HomeTag) >= 2;
            foreach (ContactPicture contact in unknown.Where(c => Nearest(c) <= d.IdRingNm + 1e-9 && !taken.Contains(c.Key))
                         .OrderBy(Nearest).ThenBy(c => c.Key, StringComparer.Ordinal))
            {
                IGrouping<string, AircraftPicture> pair = pairs
                    .Where(p => !air.Intercepts.ContainsKey(p.Key) && !air.Identifying.ContainsKey(p.Key) && !p.Any(a => a.Busy || a.Leaving) && Free(p))
                    .OrderBy(p => GeoPoint.DistanceNm(p.First().Position, contact.Position)).ThenBy(p => p.Key, StringComparer.Ordinal).FirstOrDefault();
                if (pair == null)
                    break;
                air.Identifying[pair.Key] = (contact.Key, picture.Minutes);
                taken.Add(contact.Key);
                var order = new IdentifyOrder
                {
                    PairKey = pair.Key, TargetKey = contact.Key, Air = true, Nm = Nearest(contact),
                    Reason = $"{d.Name}: an unknown air contact {Nearest(contact):0} nm from its ships (it identifies those within {d.IdRingNm:0} nm)",
                };
                order.Keys.AddRange(pair.Select(a => a.Key));
                orders.Add(order);
            }
        }

        private static void Investigate(BattlePicture picture, Doctrine d, AirMemory air, List<CommandOrder> orders)
        {
            double now = picture.Minutes;
            List<AircraftPicture> scouts = picture.Aircraft.Where(a => a.Mission == AirMission.Search && !a.Campaign && (a.PairKey == null || a.PairKey == a.Key)).ToList();
            bool Fleeing(string key) => air.Scouts.TryGetValue(key, out ScoutMemory m) && m.Fleeing;
            List<ContactPicture> ships = picture.Contacts.Where(c => c.Kind == TrackKind.Surface && !c.Identified && c.AgeMinutes <= 1e-9).ToList();
            foreach (var entry in air.Investigating.OrderBy(e => e.Key, StringComparer.Ordinal).ToList())
            {
                AircraftPicture scout = scouts.FirstOrDefault(a => a.Key == entry.Key);
                var (key, since) = entry.Value;
                ContactPicture ship = ships.FirstOrDefault(c => c.Key == key);
                if (scout != null && !scout.Leaving && ship != null && now - since < ShadowMinutes - 1e-9)
                {
                    // (Backing off from fighters, package F's: its shadow given again once it is clear, over F's way back.)
                    if (Fleeing(scout.Key))
                    {
                        air.Shadowing.Remove(scout.Key);
                        continue;
                    }
                    // (Classified since it went to identify it: from identifying to shadowing.)
                    if (ship.Classified)
                        ShadowOf(picture, d, air, scout, ship, since, orders);
                    continue;
                }
                air.Investigating.Remove(entry.Key);
                air.Shadowing.Remove(entry.Key);
                string why = scout == null ? "gone" : scout.Leaving ? "going home" : ship == null
                    ? (picture.Contacts.Any(c => c.Key == key && c.Identified) ? "the ship identified" : "the ship's track lost") : $"{ShadowMinutes:0} min on it";
                var done = new IdentifyOrder { PairKey = entry.Key, TargetKey = key, Release = true, Reason = $"its search's investigation over: {why}" };
                if (scout != null)
                {
                    done.Keys.Add(scout.Key);
                    done.Home = !scout.Leaving;
                }
                orders.Add(done);
            }
            var taken = new HashSet<string>(air.Investigating.Values.Select(v => v.Target));
            foreach (AircraftPicture scout in scouts.Where(a => !a.Leaving && !air.Investigating.ContainsKey(a.Key) && !Fleeing(a.Key)).OrderBy(a => a.Key, StringComparer.Ordinal))
            {
                ContactPicture ship = ships.Where(c => !taken.Contains(c.Key) && GeoPoint.DistanceNm(scout.Position, c.Position) <= d.ScoutInvestigateNm + 1e-9)
                    .OrderBy(c => GeoPoint.DistanceNm(scout.Position, c.Position)).ThenBy(c => c.Key, StringComparer.Ordinal).FirstOrDefault();
                if (ship == null)
                    continue;
                taken.Add(ship.Key);
                air.Investigating[scout.Key] = (ship.Key, now);
                double nm = GeoPoint.DistanceNm(scout.Position, ship.Position);
                if (ship.Classified)
                {
                    ShadowOf(picture, d, air, scout, ship, now, orders, $"{d.Name}: its search meets an unidentified ship {nm:0} nm off: stops searching and shadows it to identify it");
                    continue;
                }
                var order = new IdentifyOrder
                {
                    PairKey = scout.Key, TargetKey = ship.Key, Nm = nm,
                    Reason = $"{d.Name}: its search meets an unknown ship {nm:0} nm off: stops searching and goes to identify it",
                };
                order.Keys.Add(scout.Key);
                orders.Add(order);
            }
        }

        // A search's shadow on a ship it has classified: just outside the ship's air defence as its side knows it (SamReach and CapSamMarginNm),
        // on the line from it to the scout; given again as the ship moves ReaimNm.
        private static void ShadowOf(BattlePicture picture, Doctrine d, AirMemory air, AircraftPicture scout, ContactPicture ship, double since, List<CommandOrder> orders, string why = null)
        {
            double keep = SamReach(picture, ship) + CapSamMarginNm;
            double from = GeoPoint.DistanceNm(ship.Position, scout.Position) >= 0.5 ? GeoPoint.BearingDeg(ship.Position, scout.Position) : scout.CourseDeg + 180;
            GeoPoint to = GeoPoint.Offset(ship.Position, from, keep);
            if (air.Shadowing.TryGetValue(scout.Key, out GeoPoint was) && GeoPoint.DistanceNm(was, to) < ReaimNm)
                return;
            air.Shadowing[scout.Key] = to;
            orders.Add(new ShadowOrder
            {
                Key = scout.Key, TargetKey = ship.Key, To = to, Fresh = why != null,
                Reason = why ?? $"{d.Name}: shadows the unidentified ship it found {keep:0} nm off it, outside its air defence as its side knows it ({picture.Minutes - since:0} of {ShadowMinutes:0} min)",
            });
        }
    }

    // ((Package L2: over-the-horizon targeting by doctrine: Ka-25Ts, LAMPS SH-2/SH-60 put out ahead to give the side a track
    // for its long-range salvos) A commanded group whose anti-ship missiles reach beyond its own radar horizon (RadarHorizonNm), whose
    // doctrine's first target within that reach its side holds only stale or by ESM alone (no track its salvo can fire on with confidence:
    // package B sizes a salvo on it down, the VMF fires none), puts a radar helicopter out from one of its own decks (a Kiev's, a cruiser's
    // or a destroyer's: Decks and AswDecks of its ships; a Ka-25T first, else an MPA-role helicopter, RadarHelo) toward the target, beyond
    // its own horizon and short of the target's air defence as its side knows it (OutsideSamRings: HeloSamMarginNm outside), OthLeastNm out
    // at least, within the helicopter's radius: a racetrack there (OthOrbitNm), laps of it as its fuel allows, then home. It flies as a
    // spotter (AirMission.Spotter): package F's scout survival backs it off from fighters closing and relieves it before its bingo; one
    // every OthEveryMinutes a group at most.
    internal static partial class AirCommander
    {
        public const double RadarHorizonNm = 25, OthLeastNm = 12, OthEveryMinutes = 20, OthPendingMinutes = 20, OthOrbitNm = 8, OthRadiusShare = 0.8;
        public const int OthMostLaps = 20;

        private static void OthHelos(BattlePicture picture, Doctrine d, AirMemory air, List<CommandOrder> orders)
        {
            double now = picture.Minutes;
            foreach (GroupPicture group in picture.Groups.Where(g => g.Commanded && g.Units.Count > 0 && !g.Convoy).OrderBy(g => g.Id))
            {
                double reach = BattleOdds.Reach(group, missilesOnly: true);
                if (reach <= RadarHorizonNm + 1e-9)
                    continue;
                // ((L2) One up at a time a group: not while its last is still readying (OthPendingMinutes) or flying (a
                // spotter of that type from that deck up), nor within OthEveryMinutes of it.)
                if (air.Oth.TryGetValue(group.Id, out var last)
                    && (now - last.At < Math.Max(OthEveryMinutes, OthPendingMinutes) - 1e-9
                        || picture.Aircraft.Any(a => a.Mission == AirMission.Spotter && a.HomeTag == last.DeckTag && a.Type == last.Type && !a.Leaving)))
                    continue;
                ContactPicture target = BattleOdds.Targets(picture, d)
                    .Where(c => GeoPoint.DistanceNm(group.Position, c.Position) <= reach + 1e-9 && (c.AgeMinutes > 1e-9 || c.EsmOnly))
                    .OrderByDescending(c => d.PriorityOf(picture, c)).ThenBy(c => GeoPoint.DistanceNm(group.Position, c.Position)).ThenBy(c => c.Key, StringComparer.Ordinal)
                    .FirstOrDefault();
                if (target == null)
                    continue;
                GeoPoint to = OutsideSamRings(picture, d, group.Position, target.Position);
                double out_ = GeoPoint.DistanceNm(group.Position, to);
                if (out_ < OthLeastNm - 1e-9)
                    continue;
                var tags = new HashSet<string>(group.Units.Select(u => u.Tag));
                var pick = picture.Decks.Concat(picture.AswDecks).Where(k => k.Working && tags.Contains(k.Tag)).GroupBy(k => k.Tag).Select(g => g.First())
                    .SelectMany(k => k.Aboard.Where(a => RadarHelo(a) && a.Count > 0)
                        .SelectMany(a => a.Loadouts.Where(l => l.Ready > 0 && l.RadiusNm * OthRadiusShare >= GeoPoint.DistanceNm(k.Position, to) && (!picture.Night || l.Night))
                            .Select(l => (Deck: k, Type: a, Loadout: l))))
                    .OrderBy(p => p.Type.HasRole("Targeting") ? 0 : 1).ThenBy(p => p.Deck.Tag, StringComparer.Ordinal).ThenBy(p => p.Type.Type, StringComparer.Ordinal)
                    .Select(p => ((DeckPicture, AboardPicture, LoadoutPicture)?)p).FirstOrDefault();
                if (!(pick is var (deck, type, loadout)))
                {
                    if (air.WaitTold.Add($"oth: {group.Id}"))
                        orders.Add(new AirNote { Text = $"{d.Name}: {group.Name} would put a helicopter out to target {NameOf(target)} over the horizon; none able aboard its ships" });
                    continue;
                }
                air.WaitTold.Remove($"oth: {group.Id}");
                air.Oth[group.Id] = (now, target.Key, deck.Tag, type.Type);
                double bearing = GeoPoint.BearingDeg(group.Position, to);
                var orbit = new List<GeoPoint> { to, GeoPoint.Offset(to, bearing + 90, OthOrbitNm) };
                double outFromDeck = GeoPoint.DistanceNm(deck.Position, to);
                int laps = Math.Max(1, Math.Min(OthMostLaps, (int)Math.Floor((loadout.RadiusNm * 2 * OthRadiusShare - 2 * outFromDeck) / (2 * OthOrbitNm))));
                var order = new ScoutOrder
                {
                    DeckTag = deck.Tag, DeckName = deck.Name, Type = type.Type, Loadout = loadout.Name, Count = 1, Datum = target.Position, Orbit = orbit, Helicopter = true,
                    Reason = $"{d.Name}: over-the-horizon targeting for {group.Name}'s missiles ({reach:0} nm): its side holds {NameOf(target)} "
                             + (target.AgeMinutes > 1e-9 ? $"{target.AgeMinutes:0} min stale" : "by ESM alone") + $"; out {out_:0} nm toward it, outside its air defence, {laps} lap(s), then home",
                };
                order.Way.AddRange(Enumerable.Range(0, laps).SelectMany(_ => orbit));
                order.Way.Add(deck.Position);
                orders.Add(order);
                DeckCommander.Take(deck, type.Type, loadout.Name, 1, hold: false);
            }
        }
    }

    // ((Package L2) Identification: `Keys` (a fighter pair, a search aircraft) sent to identify `TargetKey` (the game's own AI._objectToIdentify:
    // IdentifyAirContact, IdentifySurfaceContact), or let go of it (Release; Home: the search sent home, its search done).)
    internal sealed class IdentifyOrder : CommandOrder
    {
        public string PairKey, TargetKey;
        public readonly List<string> Keys = new List<string>();
        public bool Release, Air, Home;
        public double Nm;

        public IdentifyOrder() => GroupId = -1;

        public override string Describe() => Release
            ? $"{(Air ? "pair" : "search")} {PairKey} stops identifying {TargetKey}{(Home ? ", home" : "")} ({Reason})"
            : $"{(Air ? "pair" : "search")} {PairKey} goes to identify {(Air ? "an unknown air contact" : "an unknown ship")} {Nm:0} nm off ({Reason})";
    }

    // ((Package L2) A search aircraft shadowing a ship it found (its waypoint `To`, outside the ship's air defence), as an escort's is given.)
    internal sealed class ShadowOrder : CommandOrder
    {
        public string Key, TargetKey;
        public GeoPoint To;
        public bool Fresh;

        public ShadowOrder() => GroupId = -1;

        public override string Describe() => $"search {Key} shadows {TargetKey} from {To} ({Reason})";
    }
}
