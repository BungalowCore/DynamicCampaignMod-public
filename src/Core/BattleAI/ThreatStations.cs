using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Geo;

namespace DynamicCampaignMod.Core.BattleAI
{
    // (0.25, Battle AI overhaul, package H: threat-axis formations: escorts re-stationed on the threat axis (pickets
    // toward the air threat, ASW screen ahead, high-value units in the centre)) A commanded group of MinShips or more has its escorts'
    // formation stations set by the threats its side knows (its own tracks only):
    // - the air axis (AirAxis): the nearest hostile air track within AirThreatNm; else its side's CAP axis (the air commander's, package C
    //   and F: AirMemory.Caps) of a deck in the group, or the nearest deck within AirThreatNm; else the nearest surface target (its
    //   missiles come from there);
    // - the submarine axis (SubAxis): the nearest torpedo datum or classified submarine within SubThreatNm, seen within SubStaleMinutes;
    // Its stations (Slots): a high-value ship that doesn't lead (a carrier, a landing ship) HvuCentreNm astern of the leader, in the centre;
    // its best AAW escort InnerAawNm out on the air axis (with the HVU); the doctrine's AawPickets next best AawPicketNm out on it (a group
    // with an HVU or four ships or more; none while package E's decoy picket is out: one picket owner, and never the decoy itself); the
    // ASW escorts (Rating.Asw AswLeast or more: (0.26, own ratings, re-anchored) 3 of the game's, 3 x UnitRatings.AnchorAsw = 3.46 of
    // the mod's, so 4; MaxAsw at most) AswScreenNm ahead on the leader's course, 35 deg apart, or toward the
    // submarine axis when one is known. Every station on deep water with room (pulled in to MinStationNm, else that ship keeps its own).
    // Hysteresis: given again for a new leader, a ship or job changed (one sunk, the decoy out), an axis appeared, or an axis turned
    // RestationDeg once the doctrine's RestationMinutes have passed, or a station come over shallow water; never during a defensive turn
    // (BattleCommander.Defend: the leader's turn swings the stations with it, the formation turning as one); let go (the formation's own
    // stations back) once no axis is known. The Game layer places them leader-relative (UnitFormation.ChangeStationPosition, the
    // formations being RotateStationsWithLeader), a true bearing re-placed as the leader turns (BattleSession.Stations).
    internal static class ThreatStations
    {
        public const int MinShips = 3, MaxAsw = 3;
        public const double AirThreatNm = 200, SubThreatNm = 40, RestationDeg = 45, HvuCentreNm = 1, AswLeast = 3 * Sim.UnitRatings.AnchorAsw, MinStationNm = 1.5, PicketSpreadDeg = 20, AswSpreadDeg = 35;
        // ((Package L2) How far out on the submarine axis its ASW helicopters' stations go.)
        public const double HeloScreenNm = 8;

        public static void Restation(BattlePicture picture, Doctrine d, GroupPicture group, GroupMemory memory, CommanderMemory all, List<CommandOrder> orders)
        {
            if (memory.DefendCourseDeg != null)
                return;
            double now = picture.Minutes;
            double? air = group.Units.Count >= MinShips ? AirAxis(picture, d, group, all) : null, sub = group.Units.Count >= MinShips ? SubAxis(picture, d, group) : null;
            List<StationSlot> slots = air == null && sub == null ? new List<StationSlot>() : Slots(picture, d, group, memory, air, sub);
            if (slots.Count == 0)
            {
                if (memory.Stations != null)
                {
                    orders.Add(new StationOrder
                    {
                        GroupId = group.Id, GroupName = group.Name, LeaderTag = group.Leader.Tag, Release = true,
                        // (Why, as it is: too few ships left, no axis known, no escort able.)
                        Reason = group.Units.Count < MinShips ? $"down to {group.Units.Count} ship{(group.Units.Count == 1 ? "" : "s")}, too few to station"
                            : air == null && sub == null ? "no threat axis known any more" : "no escort to station",
                    });
                    Forget(memory);
                }
                return;
            }
            string key = string.Join(";", slots.Select(s => $"{s.Tag}:{s.Job}"));
            bool first = memory.Stations == null, leader = memory.StationLeader != group.Leader.Tag, changed = memory.StationKey != key;
            bool appeared = !first && (air != null && memory.StationAirDeg == null || sub != null && memory.StationSubDeg == null);
            bool turned = !first && now - memory.StationAt >= d.RestationMinutes - 1e-9
                          && (Turned(memory.StationAirDeg, air) || Turned(memory.StationSubDeg, sub));
            bool shoaled = !first && memory.Stations.Any(s => !Fits(picture, group, s, s.Nm));
            if (!(first || leader || changed || appeared || turned || shoaled))
                return;
            orders.Add(new StationOrder
            {
                GroupId = group.Id, GroupName = group.Name, LeaderTag = group.Leader.Tag, Slots = slots,
                // ((Package L2: screen helicopters placed on the submarine-threat axis) Its ASW helicopters' formation
                // stations (the game's HeloASW) out on the submarine axis too, when one is known.)
                HeloDeg = sub, HeloNm = HeloScreenNm,
                Reason = (air is double a ? $"the air threat on {a:000}" : "no air threat known") + (sub is double s ? $", a submarine on {s:000}" : "")
                         + (first ? "" : leader ? "; a new leader" : changed ? "; its ships or their jobs changed" : appeared ? "; a new threat axis" : shoaled ? "; a station over shallow water" : "; the axis turned"),
            });
            (memory.Stations, memory.StationAirDeg, memory.StationSubDeg, memory.StationAt, memory.StationLeader, memory.StationKey) = (slots, air, sub, now, group.Leader.Tag, key);
        }

        private static void Forget(GroupMemory memory)
        {
            memory.Stations = null;
            memory.StationAirDeg = memory.StationSubDeg = null;
            memory.StationLeader = memory.StationKey = null;
        }

        private static bool Turned(double? was, double? now) => was is double a && now is double b && Off(a, b) >= RestationDeg - 1e-9 || was != null && now == null;

        private static double Off(double a, double b) => Math.Abs(((a - b) % 360 + 540) % 360 - 180);

        // The bearing from its leader the air threat comes from (null: none known).
        public static double? AirAxis(BattlePicture picture, Doctrine d, GroupPicture group, CommanderMemory all)
        {
            GeoPoint at = group.Position;
            ContactPicture raid = picture.AirTracks.Where(c => c.Classified && c.AgeMinutes <= d.StaleMinutes + 1e-9 && GeoPoint.DistanceNm(at, c.Position) <= AirThreatNm + 1e-9
                                                               && GeoPoint.DistanceNm(at, c.Position) >= 0.5)
                .OrderBy(c => GeoPoint.DistanceNm(at, c.Position)).ThenBy(c => c.Key, StringComparer.Ordinal).FirstOrDefault();
            if (raid != null)
                return GeoPoint.BearingDeg(at, raid.Position);
            // ((Package L2) The most dangerous axis its side knows from its leader (ThreatAxes: value x strike reach x confidence: its tracks,
            // its campaign intelligence's datums, the other side's fields), before a deck's CAP axis or the nearest ship.)
            if (ThreatAxes.Air(picture, d, at).FirstOrDefault() is ThreatAxis axis)
                return axis.Bearing;
            var tags = new HashSet<string>(group.Units.Select(u => u.Tag));
            DeckPicture deck = picture.Decks.Where(x => all.Air.Caps.TryGetValue(x.Tag, out var cap) && cap.Bearing != null
                                                        && (tags.Contains(x.Tag) || GeoPoint.DistanceNm(at, x.Position) <= AirThreatNm + 1e-9))
                .OrderBy(x => tags.Contains(x.Tag) ? 0 : 1).ThenBy(x => GeoPoint.DistanceNm(at, x.Position)).ThenBy(x => x.Tag, StringComparer.Ordinal).FirstOrDefault();
            if (deck != null)
                return all.Air.Caps[deck.Tag].Bearing;
            ContactPicture ship = BattleOdds.Targets(picture, d).Where(c => GeoPoint.DistanceNm(at, c.Position) >= 0.5)
                .OrderBy(c => GeoPoint.DistanceNm(at, c.Position)).ThenBy(c => c.Key, StringComparer.Ordinal).FirstOrDefault();
            return ship == null ? (double?)null : GeoPoint.BearingDeg(at, ship.Position);
        }

        // The bearing from its leader of the nearest submarine threat its side knows (a torpedo datum, a classified submarine) within
        // SubThreatNm, seen within SubStaleMinutes (null: none).
        public static double? SubAxis(BattlePicture picture, Doctrine d, GroupPicture group)
        {
            GeoPoint at = group.Position;
            ContactPicture boat = picture.SubDatums.Concat(picture.Contacts.Where(c => c.Kind == TrackKind.Submarine && c.Classified))
                .Where(c => c.AgeMinutes <= d.SubStaleMinutes + 1e-9 && GeoPoint.DistanceNm(at, c.Position) <= SubThreatNm + 1e-9 && GeoPoint.DistanceNm(at, c.Position) >= 0.2)
                .OrderBy(c => GeoPoint.DistanceNm(at, c.Position)).ThenBy(c => c.Key, StringComparer.Ordinal).FirstOrDefault();
            return boat == null ? (double?)null : GeoPoint.BearingDeg(at, boat.Position);
        }

        // Its escorts' stations by their jobs (the header).
        private static List<StationSlot> Slots(BattlePicture picture, Doctrine d, GroupPicture group, GroupMemory memory, double? air, double? sub)
        {
            var slots = new List<StationSlot>();
            UnitPicture leader = group.Leader;
            bool Hvu(UnitPicture u) => u.Role == ContactRole.Carrier || u.Role == ContactRole.Amphibious;
            bool hasHvu = group.Units.Any(Hvu);
            List<UnitPicture> escorts = group.Units.Where(u => u != leader && u.Tag != memory.DecoyTag).ToList();
            void Add(UnitPicture u, string job, double deg, double nm, bool trueBearing)
            {
                var slot = new StationSlot { Tag = u.Tag, Name = u.Name, Job = job, Deg = (deg % 360 + 360) % 360, TrueBearing = trueBearing };
                for (double fit = nm; fit >= MinStationNm - 1e-9; fit -= Math.Max(0.5, nm / 4))
                    if (Fits(picture, group, slot, fit))
                    {
                        slot.Nm = Math.Round(fit, 1);
                        slots.Add(slot);
                        return;
                    }
                if (nm < MinStationNm && Fits(picture, group, slot, nm))
                {
                    slot.Nm = nm;
                    slots.Add(slot);
                }
            }
            foreach (UnitPicture hvu in escorts.Where(Hvu).OrderBy(u => u.Tag, StringComparer.Ordinal))
                Add(hvu, "in the centre", 180, HvuCentreNm, trueBearing: false);
            List<UnitPicture> free = escorts.Where(u => !Hvu(u)).ToList();
            var taken = new HashSet<string>();
            if (air is double a)
            {
                List<UnitPicture> aaw = free.Where(u => u.Rating.Aaw > 0).OrderByDescending(u => u.Rating.Aaw).ThenBy(u => u.Tag, StringComparer.Ordinal).ToList();
                bool pickets = hasHvu || group.Units.Count >= 4;
                UnitPicture inner = hasHvu || !pickets || d.AawPickets <= 0 || d.AawPicketNm <= 0 ? aaw.FirstOrDefault() : null;
                if (inner != null && d.InnerAawNm > 0)
                {
                    Add(inner, "inner AAW", a, d.InnerAawNm, trueBearing: true);
                    taken.Add(inner.Tag);
                }
                // (One picket owner: none of its own while package E's decoy picket is out toward the threat.)
                int n = pickets && memory.DecoyTag == null && d.AawPicketNm > 0 ? d.AawPickets : 0;
                int i = 0;
                foreach (UnitPicture picket in aaw.Where(u => !taken.Contains(u.Tag)).Take(n))
                {
                    Add(picket, "AAW picket", a + (i == 0 ? 0 : (i % 2 == 1 ? -1 : 1) * PicketSpreadDeg * ((i + 1) / 2)), d.AawPicketNm, trueBearing: true);
                    taken.Add(picket.Tag);
                    i++;
                }
            }
            if (d.AswScreenNm > 0)
            {
                int j = 0;
                foreach (UnitPicture asw in free.Where(u => !taken.Contains(u.Tag) && u.Rating.Asw >= AswLeast - 1e-9)
                             .OrderByDescending(u => u.Rating.Asw).ThenBy(u => u.Tag, StringComparer.Ordinal).Take(MaxAsw))
                {
                    double off = j == 0 ? 0 : (j % 2 == 1 ? -1 : 1) * AswSpreadDeg * ((j + 1) / 2);
                    if (sub is double s)
                        Add(asw, "ASW toward the submarine threat", s + off, d.AswScreenNm, trueBearing: true);
                    else
                        Add(asw, "ASW ahead", off, d.AswScreenNm, trueBearing: false);
                    taken.Add(asw.Tag);
                    j++;
                }
            }
            return slots;
        }

        // Whether a station `nm` out lies on deep water, with the way out to it (its middle) and room round it (half a mile).
        public static bool Fits(BattlePicture picture, GroupPicture group, StationSlot slot, double nm)
        {
            if (picture.Water == null)
                return true;
            double deg = slot.TrueBearing ? slot.Deg : group.Leader.CourseDeg + slot.Deg;
            GeoPoint at = GeoPoint.Offset(group.Position, deg, nm);
            return picture.Deep(at) && picture.Deep(GeoPoint.Offset(group.Position, deg, nm / 2))
                   && Enumerable.Range(0, 4).All(k => picture.Deep(GeoPoint.Offset(at, k * 90, 0.5)));
        }
    }

    // (Package H) One escort's station: `Nm` out on `Deg` (TrueBearing: a true bearing, re-placed by the Game layer as its leader turns;
    // else relative to the leader's bow, which the formation's own rotation keeps), for its Job.
    internal sealed class StationSlot
    {
        public string Tag, Name, Job;
        public double Deg, Nm;
        public bool TrueBearing;
    }

    // (Package H) A group's escorts' stations on the threat axis (Slots: the others keep theirs, a ship no longer in them put back on its
    // own), or (Release) every station the commander moved given back as the formation had it.
    internal sealed class StationOrder : CommandOrder
    {
        public string LeaderTag;
        public List<StationSlot> Slots = new List<StationSlot>();
        public bool Release;
        // ((Package L2) Its ASW helicopters' stations: HeloNm out on this true bearing (the submarine axis); null: as the formation has them.)
        public double? HeloDeg;
        public double HeloNm;

        public override string Describe() =>
            Release ? $"{GroupName}: formation stations given back ({Reason})"
                : $"{GroupName}: stations on the threat axis: "
                  + string.Join(", ", Slots.Select(s => $"{s.Name} {s.Job} {s.Nm:0.#} nm {(s.TrueBearing ? $"on {s.Deg:000}" : s.Deg < 0.5 || s.Deg > 359.5 ? "ahead" : $"{(s.Deg > 180 ? s.Deg - 360 : s.Deg):+0;-0} deg off the bow")}"))
                  + (HeloDeg is double h ? $", its ASW helicopters {HeloNm:0} nm on {h:000}" : "")
                  + $" ({Reason})";
    }
}
