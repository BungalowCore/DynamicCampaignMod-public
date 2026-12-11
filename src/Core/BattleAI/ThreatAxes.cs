using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Geo;

namespace DynamicCampaignMod.Core.BattleAI
{
    // (0.25, Battle AI overhaul, package L2: the danger-weighted threat picture; before it, one direction: a single
    // threat bearing for all stations, the CAP, the patrol helicopter and a strike all sent at an F-1 pair from a small field while the
    // carrier group that mattered was never on red's plot) The axes the danger comes from as one side knows it, from a point (a deck, a
    // group's leader), most dangerous first. Each thing it knows scores its value x its strike reach x its side's confidence in it:
    // - value: a surface contact its strength (BattleOdds.Strength: its class's, or the unknown stand-in's) over StrengthScale, a carrier
    //   CarrierValue at least; an aircraft a striker's AirStrikerValue, a scout's, a fighter's, an unidentified one's (a fast mover's
    //   more); a stale datum of its campaign intelligence its IntelDatum.Value (a carrier group's CarrierDatumValue); one of the other
    //   side's fields in the battle FieldValue and a share a known aircraft on it;
    // - strike reach: 1 when its reach (BattleOdds.Reach: its missiles, its carrier's aircraft; a datum's StrikeNm from where it may be now,
    //   its uncertainty taken off the distance; a field's FieldReachNm; an aircraft already flying: 1, a fighter FighterReach) covers the
    //   point, else its reach over the distance, ReachFloor at least;
    // - confidence: a live track 1 identified, ClassifiedConfidence classified, UnknownConfidence else, EsmConfidence of that held by ESM
    //   alone; a stale one that over (1 + its age / the doctrine's StaleMinutes); a datum DatumConfidence (x UnidentifiedDatum when not
    //   identified) over (1 + its age / DatumHalfMinutes); a field FieldConfidence (in use in this battle: UsedFieldConfidence).
    // Things within MergeDeg of an axis's bearing join it (its bearing the first's: the most dangerous); an axis scores their sum. "A
    // reported carrier group outweighs a fighter pair from a small field". Its own tracks and campaign data only: no true position.
    internal sealed class ThreatAxis
    {
        public double Bearing, Score, Nm;
        public string What;
        // Its first thing a live track identified or classified (else: a stale track, an unknown one, a datum, a field: a sector its side
        // doesn't see now, where its AEW looks first).
        public bool Seen;
        public TrackKind Kind;
    }

    internal static class ThreatAxes
    {
        public const double MergeDeg = 30, ReachFloor = 0.1, StrengthScale = 4, CarrierValue = 5;
        public const double AirStrikerValue = 1, AirScoutValue = 0.6, AirFighterValue = 0.4, AirUnknownValue = 0.5, AirFastValue = 0.8, AirAswValue = 0.2, FighterReach = 0.3;
        public const double FieldValue = 0.8, FieldPerAircraft = 0.1, FieldMostValue = 3, FieldReachNm = 250;
        public const double ClassifiedConfidence = 0.8, UnknownConfidence = 0.5, EsmConfidence = 0.7;
        public const double DatumConfidence = 0.6, UnidentifiedDatum = 0.7, DatumHalfMinutes = 120, FieldConfidence = 0.4, UsedFieldConfidence = 0.8;
        // Things further off than MostNm aren't weighed (the battle's area and a carrier's reach beyond it).
        public const double MostNm = 500;

        private sealed class Item
        {
            public double Bearing, Score, Nm;
            public string What;
            public bool Seen;
            public TrackKind Kind;
        }

        // The axes from `from` of what can strike its ships and aircraft from the surface and the air (not submarines: Sub).
        public static List<ThreatAxis> Air(BattlePicture picture, Doctrine d, GeoPoint from)
        {
            var items = new List<Item>();
            foreach (ContactPicture c in picture.Contacts.Concat(picture.AirTracks).Where(c => c.Kind != TrackKind.Submarine))
            {
                if (c.Kind == TrackKind.Surface && !c.Classified)
                    continue;
                double nm = GeoPoint.DistanceNm(from, c.Position);
                if (nm < 0.5 || nm > MostNm)
                    continue;
                double value, reach;
                if (c.Kind == TrackKind.Air)
                {
                    value = !c.Identified ? ((c.SpeedKn ?? 0) >= DeckCommander.FastMoverKn ? AirFastValue : AirUnknownValue)
                        : c.AirStriker ? AirStrikerValue : c.AirScout ? AirScoutValue : c.AirFighter ? AirFighterValue : c.AirAsw ? AirAswValue : AirUnknownValue;
                    reach = c.Identified && c.AirFighter && !c.AirStriker ? FighterReach : 1;
                }
                else
                {
                    value = Math.Max(c.Identified && c.Role == ContactRole.Carrier ? CarrierValue : 0, BattleOdds.Strength(c, picture, d) / StrengthScale);
                    reach = ReachShare(BattleOdds.Reach(c, picture), nm);
                }
                double confidence = c.AgeMinutes <= 1e-9
                    ? (c.Identified ? 1 : c.Classified ? ClassifiedConfidence : UnknownConfidence) * (c.EsmOnly ? EsmConfidence : 1)
                    : (c.Identified ? 1 : c.Classified ? ClassifiedConfidence : UnknownConfidence) / (1 + c.AgeMinutes / Math.Max(1, d.StaleMinutes));
                string name = c.Identified ? $"the {c.Name}" : c.Kind == TrackKind.Air ? "an air contact" : "a surface contact";
                items.Add(new Item
                {
                    Bearing = GeoPoint.BearingDeg(from, c.Position), Nm = nm, Score = value * reach * confidence, Kind = c.Kind,
                    Seen = c.AgeMinutes <= 1e-9 && c.Classified, What = $"{name} {nm:0} nm off{(c.AgeMinutes > 1e-9 ? $" ({c.AgeMinutes:0} min old)" : "")}",
                });
            }
            foreach (IntelDatum datum in picture.Datums.Where(x => x.Kind == TrackKind.Surface))
            {
                double nm = GeoPoint.DistanceNm(from, datum.Position);
                if (nm < 0.5 || nm > MostNm)
                    continue;
                double confidence = DatumConfidence * (datum.Identified ? 1 : UnidentifiedDatum) / (1 + datum.AgeMinutes / DatumHalfMinutes);
                items.Add(new Item
                {
                    Bearing = GeoPoint.BearingDeg(from, datum.Position), Nm = nm, Kind = TrackKind.Surface,
                    Score = datum.Value * ReachShare(datum.StrikeNm, Math.Max(0, nm - datum.UncertaintyNm)) * confidence,
                    What = $"{(datum.Carrier ? "a carrier group" : datum.Name)} its side's intelligence reported {nm:0} nm off {datum.AgeMinutes / 60:0.#} h ago",
                });
            }
            foreach (BasePicture field in picture.Bases)
            {
                double nm = GeoPoint.DistanceNm(from, field.Position);
                if (nm < 0.5 || nm > MostNm)
                    continue;
                double value = Math.Min(FieldMostValue, field.AircraftSeen < 0 ? FieldValue : FieldValue * 0.5 + FieldPerAircraft * field.AircraftSeen);
                items.Add(new Item
                {
                    Bearing = GeoPoint.BearingDeg(from, field.Position), Nm = nm, Kind = TrackKind.Surface,
                    Score = value * ReachShare(FieldReachNm, nm) * (field.UsedInBattle ? UsedFieldConfidence : FieldConfidence),
                    What = $"the field at {field.Name} {nm:0} nm off",
                });
            }
            return Merge(items);
        }

        // The axes from `from` of the submarine threat its side knows: torpedo datums, submarine contacts (classified), and its campaign
        // intelligence's submarine datums.
        public static List<ThreatAxis> Sub(BattlePicture picture, Doctrine d, GeoPoint from)
        {
            var items = new List<Item>();
            foreach (ContactPicture c in picture.SubDatums.Concat(picture.Contacts.Where(c => c.Kind == TrackKind.Submarine && c.Classified)))
            {
                double nm = GeoPoint.DistanceNm(from, c.Position);
                if (nm < 0.2 || nm > MostNm)
                    continue;
                items.Add(new Item
                {
                    Bearing = GeoPoint.BearingDeg(from, c.Position), Nm = nm, Kind = TrackKind.Submarine, Seen = c.AgeMinutes <= 1e-9,
                    Score = 1 / (1 + c.AgeMinutes / Math.Max(1, d.SubStaleMinutes)) / (1 + nm / 50),
                    What = $"a submarine {(c.Kind == TrackKind.Submarine ? "contact" : "datum")} {nm:0} nm off",
                });
            }
            foreach (IntelDatum datum in picture.Datums.Where(x => x.Kind == TrackKind.Submarine))
            {
                double nm = GeoPoint.DistanceNm(from, datum.Position);
                if (nm < 0.2 || nm > MostNm)
                    continue;
                items.Add(new Item
                {
                    Bearing = GeoPoint.BearingDeg(from, datum.Position), Nm = nm, Kind = TrackKind.Submarine,
                    Score = DatumConfidence / (1 + datum.AgeMinutes / DatumHalfMinutes) / (1 + Math.Max(0, nm - datum.UncertaintyNm) / 50),
                    What = $"a submarine its side's intelligence reported {nm:0} nm off {datum.AgeMinutes / 60:0.#} h ago",
                });
            }
            return Merge(items);
        }

        // Its reach over the distance (1 when it covers it), ReachFloor at least.
        public static double ReachShare(double reachNm, double nm) => nm <= reachNm + 1e-9 ? 1 : Math.Max(ReachFloor, reachNm / Math.Max(1, nm));

        // ((Package L2, per-role stations) Its AEW's axis: the most dangerous one its side doesn't see now (a datum, a field, a stale or
        // unclassified track), else the most dangerous; null: none.)
        public static ThreatAxis Unseen(List<ThreatAxis> axes) => axes.FirstOrDefault(a => !a.Seen) ?? axes.FirstOrDefault();

        private static List<ThreatAxis> Merge(List<Item> items)
        {
            var axes = new List<ThreatAxis>();
            foreach (Item item in items.OrderByDescending(i => i.Score).ThenBy(i => i.Nm).ThenBy(i => i.Bearing))
            {
                ThreatAxis axis = axes.FirstOrDefault(a => Off(a.Bearing, item.Bearing) <= MergeDeg);
                if (axis != null)
                {
                    axis.Score += item.Score;
                    continue;
                }
                axes.Add(new ThreatAxis { Bearing = item.Bearing, Score = item.Score, Nm = item.Nm, What = item.What, Seen = item.Seen, Kind = item.Kind });
            }
            return axes.OrderByDescending(a => a.Score).ThenBy(a => a.Bearing).ToList();
        }

        private static double Off(double a, double b) => Math.Abs(((a - b) % 360 + 540) % 360 - 180);
    }
}
