using System;
using System.Collections.Generic;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.State;

namespace DynamicCampaignMod.Core.Intel
{
    // (Rework O4) Reconnaissance satellites. What a satellite sees:
    // - Camera (the US KH-11, "real time"): every surface group under its swath, identified, in daylight only (sun-synchronous, it images on the
    //   day side of its orbit: SatelliteOrbits.MinSunDeg) and not where the cloud is heavy (HeavyCloud: the weather model's Overcast:
    //   cloud cover blinds a camera satellite);
    // - Radar (the Soviet RORSAT): every surface ship under its swath, identified, day or night, through cloud; no submarine;
    // - Elint (the Soviet EORSAT): every RADIATING group under its swath (Emcon.Radiates and search radars to hear, Detection.EmittersOf: a
    //   player's group in EMCON Off is not heard, a submarine group never), located firm but not identified (the type of a radar is not the
    //   name of a ship: the contact reads "Unknown surface contact" until something identifies it).
    // A surfaced submarine group (alongside a tender, Detection.Surfaced) is a surface group to a camera and a radar. Aircraft are not looked
    // at: "everything under its swath at sea" (a flight at 450 kn is gone long before a pass could be turned into a track).
    internal enum SatelliteKind
    {
        Camera,
        Radar,
        Elint,
    }

    // One satellite: a circular orbit as a ground track (SatelliteOrbits.At). Its node's longitude on the turning Earth NodeLon0Deg at the
    // epoch (SatelliteOrbits.Epoch), moving NodeRateDegPerDay (the Earth's turn under the orbit plus the plane's own drift: a sun-synchronous
    // orbit's node keeps its local time, -360 a day exactly; a 65 deg orbit's -361 and its J2 drift of about -3.5 a day), its argument of
    // latitude Phase0Deg at the epoch, one turn every PeriodMinutes.
    internal sealed class Satellite
    {
        public string Id, Name, SideId;
        public SatelliteKind Kind;
        public double SwathNm, InclinationDeg, PeriodMinutes, NodeLon0Deg, NodeRateDegPerDay, Phase0Deg;
        // (A tasking duty caps a side's passes at about 2 a day over its campaign's heart, a seeded share of orbits.) The share of its revolutions it is tasked on (its
        // radar, receiver or camera working and its take read down): 1 where its orbit brings it over the theatre no more than the side's
        // share of SatelliteOrbits.SideTargetPerDay, less at high latitudes (SatelliteOrbits.SetOf). Which revolutions: seeded (Tasked).
        public double Duty = 1;
        internal string Seed;

        public double HalfSwathNm => SwathNm / 2;

        // Whether it looks on its revolution `rev` (counted from the epoch's ascending node): all of them at Duty 1, else a seeded share.
        public bool Tasked(long rev) => Duty >= 1 || SatelliteOrbits.Unit(Seed, SideId, Id, "rev" + rev.ToString(System.Globalization.CultureInfo.InvariantCulture)) < Duty;

        // "satellite KH-11 pass": a contact's Source (SatelliteOrbits.SourcePrefix first: Detection keeps a fresh one over a datum).
        public string Source => SatelliteOrbits.SourcePrefix + Name + " pass";
    }

    // One pass of a satellite over the theatre: the stretch of its ground track inside the campaign's bounds (widened by half its swath), for a
    // camera only the daylit part of it. Track: its centre line every SatelliteOrbits.StepSeconds, its longitudes the theatre's continuous
    // ones (past 180 in the Pacific: GeoPoint.Lon180's note), so a pass across the date line is one unbroken line; Left and Right its swath's
    // edges, half the swath either side, square to the track. Start and End: when it enters and leaves; Time: over the middle of it (its map
    // label, "KH-11 14:20Z", at Label). Made once a game day (Satellites), kept; read by the reveal (Covers) and the map (UI/Map/SatelliteLayer).
    internal sealed class SatellitePass
    {
        public Satellite Satellite;
        public DateTime Start, End, Time;
        public GeoPoint Label;
        public readonly List<GeoPoint> Track = new List<GeoPoint>(), Left = new List<GeoPoint>(), Right = new List<GeoPoint>();
        // The box round its swath (continuous longitudes): what the reveal culls on before measuring.
        public double LatMin = double.MaxValue, LatMax = double.MinValue, LonMin = double.MaxValue, LonMax = double.MinValue;
        // The player's own (a reveal at End) or the enemy's (a warning).
        public bool Player;

        public string Name => Satellite.Name;

        // Its map label (UI/Map/SatelliteLayer): "KH-11 14:20Z", and "+1d" after it for a pass on a later day than `now`'s (O4).
        public string LabelAt(DateTime now)
        {
            int days = (int)(Time.Date - now.Date).TotalDays;
            return days > 0 ? $"{Name} {Time:HH:mm}Z +{days}d" : $"{Name} {Time:HH:mm}Z";
        }

        // The shortest distance (nm) from `p` (continuous longitude) to its centre line: each leg measured flat round `p` (east-west miles at
        // p's latitude; the legs are about a hundred miles, and what is asked is within a few hundred of them).
        public double DistanceNm(GeoPoint p)
        {
            double best = double.MaxValue, k = 60 * Math.Cos(p.Lat * Math.PI / 180);
            for (int i = 0; i + 1 < Track.Count; i++)
            {
                double ax = (Track[i].Lon - p.Lon) * k, ay = (Track[i].Lat - p.Lat) * 60;
                double bx = (Track[i + 1].Lon - p.Lon) * k, by = (Track[i + 1].Lat - p.Lat) * 60;
                double dx = bx - ax, dy = by - ay, len = dx * dx + dy * dy;
                double t = len <= 0 ? 0 : Math.Max(0, Math.Min(1, -(ax * dx + ay * dy) / len));
                double x = ax + t * dx, y = ay + t * dy, d = x * x + y * y;
                if (d < best)
                    best = d;
            }
            return Track.Count == 1 ? GeoPoint.DistanceNm(p, Track[0]) : Math.Sqrt(best);
        }

        // Whether `p` lies under its swath: inside its box first (four comparisons), then within half the swath of its centre line.
        public bool Covers(GeoPoint p) =>
            p.Lat >= LatMin && p.Lat <= LatMax && p.Lon >= LonMin && p.Lon <= LonMax && DistanceNm(p) <= Satellite.HalfSwathNm;
    }

    // (Rework O4: simple seeded orbits, KH-11 ~97 deg sun-synchronous, RORSAT/EORSAT ~65 deg, a seeded phase, ground
    // tracks shifting daily, about 1-2 useful passes a day over an area) The satellites and their passes, as pure functions of the game's seed,
    // the theatre and the time: nothing saved, the same passes in a loaded game (the save rule).
    // The set belongs to a SIDE (SetOf): a side with Soviet nations has RORSAT and EORSAT, any other one KH-11; the same in every campaign
    // (Atlantic 1972 included, before the KH-11's 1976 launch: the same set in every campaign). So in Red Tide, the player's
    // red side gets the Soviet pair and the enemy the KH-11.
    // The orbits (circular; Earth-fixed node longitude, argument of latitude u):
    //   lat = asin(sin i sin u);  lon = node(t) + atan2(cos i sin u, cos u);  u = u0 + 360 t / period;  node(t) = node0 + rate x days.
    // - KH-11: i 97.9 deg, 94.6 min (about 500 km), sun-synchronous: its node at a fixed local solar time (node(t) = 15 x (LTAN - UTC hours)),
    //   its descending (daylight) node at about 10:30 local, moved by up to Kh11LtanSpreadHours by the seed. (One KH-11.)
    //   One only: about 0.7 useful passes a day over a theatre area at 35 deg N (only its day half images; blue's satellite intel is the
    //   rarer), more at high latitudes (SatelliteTests.EachAreaSeesItsPassesADay);
    // - RORSAT: i 65 deg, 89.6 min (about 250 km), its plane drifting -3.7 deg a day; EORSAT: i 65 deg, 93.3 min (about 440 km), -3.3 a day;
    //   each node seeded anywhere round the world.
    // Every satellite's phase u0 is seeded too. With these, a theatre area (AreaRadiusNm round its middle) sees a RORSAT or an EORSAT about
    // 1-2 times a day (the KH-11 about 0.7 at mid-latitudes), a side at most about 2 over its heart (Satellite.Duty), the tracks moving on
    // each day (the periods are no whole fraction of a day). Swaths: KH-11 200 nm, RORSAT 150, EORSAT 400.
    internal static class SatelliteOrbits
    {
        public const string SourcePrefix = "satellite ";
        public static readonly DateTime Epoch = new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        // (The orbits' numbers, above.)
        public const double Kh11Inclination = 97.9, Kh11Period = 94.6, Kh11SwathNm = 200;
        public const double RorsatInclination = 65, RorsatPeriod = 89.6, RorsatSwathNm = 150, RorsatDrift = -3.7;
        public const double EorsatInclination = 65, EorsatPeriod = 93.3, EorsatSwathNm = 400, EorsatDrift = -3.3;
        public const double SiderealDegPerDay = 360.98565;
        // The KH-11's descending node's local solar time (its day passes), one entry a KH-11 flown (one), and how far the seed
        // moves it.
        public static readonly double[] Kh11DescendingHours = { 10.5 };
        public const double Kh11LtanSpreadHours = 0.75;
        // A camera images with the sun at least this high where it looks (dawn and dusk are too dark for it).
        public const double MinSunDeg = 10;
        // The track's sample interval (about 115 nm of ground at 3.8 nm/s): what the swath's edges and the reveal's legs are made of.
        public const double StepSeconds = 30;
        // (About 1-2 useful passes a day per side over a theatre area.) A theatre area for that count: this far round its middle
        // (a sea about 600 nm across, the Sea of Japan's size); a pass is useful to it when its swath reaches into it.
        public const double AreaRadiusNm = 300;

        // (Rework O4) "Heavy" cloud for a camera: the weather model's Overcast, CloudIndex 7 (cover 7/8 or more, or a
        // thunderstorm, fog, a typhoon or rain under more than 85 % cover: WeatherModel). Broken cloud (index 4-6) still lets a camera find a
        // ship through its gaps; under overcast it sees nothing.
        public const int HeavyCloudIndex = 7;

        public static bool HeavyCloud(in Sim.WeatherSample there) => there.CloudIndex >= HeavyCloudIndex;

        // Whether the side flies the Soviet set (RORSAT, EORSAT): one with a Soviet nation (or, naming none, its id "red").
        public static bool Soviet(SideDefinition side)
        {
            if (side == null)
                return false;
            foreach (string nation in side.nations)
                if (string.Equals(nation, "Soviet", StringComparison.OrdinalIgnoreCase))
                    return true;
            return side.nations.Count == 0 && side.id == "red";
        }

        // The side's satellites in this game: their orbits seeded from the game's seed (AI/GroupTemplates.SeedOf: its own seed, or the
        // campaign's in an older save), so every game differs and a loaded one is the same.
        public static List<Satellite> SetOf(CampaignState state, SideDefinition side)
        {
            string seed = AI.GroupTemplates.SeedOf(state);
            var set = new List<Satellite>();
            if (Soviet(side))
            {
                set.Add(Inclined(seed, side.id, "RORSAT", SatelliteKind.Radar, RorsatInclination, RorsatPeriod, RorsatSwathNm, RorsatDrift));
                set.Add(Inclined(seed, side.id, "EORSAT", SatelliteKind.Elint, EorsatInclination, EorsatPeriod, EorsatSwathNm, EorsatDrift));
            }
            else
            {
                for (int n = 0; n < Kh11DescendingHours.Length; n++)
                {
                    string id = n == 0 ? "KH-11" : $"KH-11/{n + 1}";
                    // (The ascending node twelve hours from the descending one, moved by the seed.)
                    double ltan = Kh11DescendingHours[n] + 12 + (2 * Unit(seed, side.id, id, "ltan") - 1) * Kh11LtanSpreadHours;
                    set.Add(new Satellite
                    {
                        Id = id, Name = "KH-11", SideId = side.id, Kind = SatelliteKind.Camera, SwathNm = Kh11SwathNm, InclinationDeg = Kh11Inclination,
                        PeriodMinutes = Kh11Period, NodeLon0Deg = 15 * ltan, NodeRateDegPerDay = -360, Phase0Deg = 360 * Unit(seed, side.id, id, "phase"), Seed = seed,
                    });
                }
            }
            // (A tasking duty caps a side's passes at about 2 a day over its campaign's heart.) The side's useful passes a day over the
            // campaign's own area (AreaRadiusNm round the map's opening view: the theatre's heart), counted over its first DutyDays with every
            // revolution looked on; above SideTargetPerDay, each satellite is tasked on only that share of its revolutions (Satellite.Duty: a
            // 65 deg orbit near its turning latitude, the GIUK gap's 63 deg N, comes over about four times a day; the one KH-11 there stays under).
            GeoBounds bounds = state.Definition.bounds;
            if (bounds != null && set.Count > 0)
            {
                GeoPoint heart = state.Definition.view != null ? new GeoPoint(state.Definition.view.lat, state.Definition.view.lon)
                    : new GeoPoint((bounds.latMin + bounds.latMax) / 2, (bounds.lonMin + bounds.lonMax) / 2);
                var passes = new List<SatellitePass>();
                DateTime from = state.Definition.start;
                foreach (Satellite sat in set)
                    PassesInto(sat, bounds, from, from.AddDays(DutyDays), passes);
                double perDay = UsefulOver(passes, new GeoPoint(heart.Lat, Continuous(bounds, heart.Lon))) / (double)DutyDays;
                if (perDay > SideTargetPerDay)
                    foreach (Satellite sat in set)
                        sat.Duty = SideTargetPerDay / perDay;
            }
            return set;
        }

        // (About 1-2 useful passes a day per side over a theatre area.) The most a side's satellites look at its theatre's heart in a
        // day, on average (SetOf), and the days that is counted over.
        public const double SideTargetPerDay = 2;
        public const int DutyDays = 7;

        private static Satellite Inclined(string seed, string sideId, string name, SatelliteKind kind, double inclination, double period, double swath, double drift) => new Satellite
        {
            Id = name, Name = name, SideId = sideId, Kind = kind, SwathNm = swath, InclinationDeg = inclination, PeriodMinutes = period, Seed = seed,
            NodeLon0Deg = 360 * Unit(seed, sideId, name, "node"), NodeRateDegPerDay = drift - SiderealDegPerDay, Phase0Deg = 360 * Unit(seed, sideId, name, "phase"),
        };

        // A seeded number in [0, 1) for the game's seed and a draw's name (FNV-1a, as the mod's other seeded rolls, then mixed: the
        // satellites' few draws spread evenly whatever the seed's string).
        internal static double Unit(string seed, string sideId, string id, string draw)
        {
            unchecked
            {
                ulong x = (uint)AI.GroupTemplates.Seed($"{seed}:satellite:{sideId}:{id}:{draw}");
                x = (x + 0x9E3779B97F4A7C15UL) * 0xBF58476D1CE4E5B9UL;
                x ^= x >> 31;
                x *= 0x94D049BB133111EBUL;
                x ^= x >> 29;
                return (x >> 11) * (1.0 / (1UL << 53));
            }
        }

        // Where the satellite is over the Earth at `utc` (its longitude -180..180).
        public static GeoPoint At(Satellite sat, DateTime utc)
        {
            double minutes = (utc - Epoch).TotalMinutes;
            double u = ((sat.Phase0Deg + 360 * minutes / sat.PeriodMinutes) % 360) * Math.PI / 180;
            double inc = sat.InclinationDeg * Math.PI / 180;
            double lat = Math.Asin(Math.Sin(inc) * Math.Sin(u)) * 180 / Math.PI;
            double node = sat.NodeLon0Deg + sat.NodeRateDegPerDay * minutes / 1440;
            double lon = node + Math.Atan2(Math.Cos(inc) * Math.Sin(u), Math.Cos(u)) * 180 / Math.PI;
            return new GeoPoint(lat, GeoPoint.Lon180(lon % 360));
        }

        // Its revolution at `utc`: whole turns of its argument of latitude since the epoch.
        public static long Revolution(Satellite sat, DateTime utc) => (long)Math.Floor((sat.Phase0Deg + 360 * (utc - Epoch).TotalMinutes / sat.PeriodMinutes) / 360);

        // The sun's height (deg) over `p` at `utc`: its declination by the day of the year, its hour angle by local solar time (no equation of
        // time: a few minutes don't matter to a camera's daylight).
        public static double SunElevationDeg(GeoPoint p, DateTime utc)
        {
            double decl = -23.44 * Math.Cos(2 * Math.PI * (utc.DayOfYear + 10) / 365.0) * Math.PI / 180;
            double hourAngle = ((utc.TimeOfDay.TotalHours + p.Lon / 15 - 12) * 15) * Math.PI / 180;
            double lat = p.Lat * Math.PI / 180;
            return Math.Asin(Math.Sin(lat) * Math.Sin(decl) + Math.Cos(lat) * Math.Cos(decl) * Math.Cos(hourAngle)) * 180 / Math.PI;
        }

        // `lon` (any turn) as the theatre counts it: the turn nearest the bounds' middle (GeoBounds.Continuous without its array).
        public static double Continuous(GeoBounds bounds, double lon)
        {
            double middle = (bounds.lonMin + bounds.lonMax) / 2;
            return lon + 360 * Math.Round((middle - lon) / 360);
        }

        // The passes of `sat` over `bounds` between `from` and `to`, into `into` (in time order): the runs of its ground track inside the bounds
        // widened by half its swath (a degree of latitude 60 nm, of longitude 60 cos(lat)), for a camera only while the sun is MinSunDeg up
        // where it looks; a run of a single sample is none. Each with its edges and box (Finish).
        public static void PassesInto(Satellite sat, GeoBounds bounds, DateTime from, DateTime to, List<SatellitePass> into, bool player = false)
        {
            SatellitePass pass = null;
            double halfLat = sat.HalfSwathNm / 60;
            for (DateTime t = from; t <= to; t = t.AddSeconds(StepSeconds))
            {
                GeoPoint raw = At(sat, t);
                var p = new GeoPoint(raw.Lat, Continuous(bounds, raw.Lon));
                double halfLon = sat.HalfSwathNm / (60 * Math.Max(0.05, Math.Cos(p.Lat * Math.PI / 180)));
                bool inside = p.Lat >= bounds.latMin - halfLat && p.Lat <= bounds.latMax + halfLat && p.Lon >= bounds.lonMin - halfLon && p.Lon <= bounds.lonMax + halfLon
                              && (sat.Kind != SatelliteKind.Camera || SunElevationDeg(raw, t) >= MinSunDeg);
                // (A run that jumps a turn of longitude between samples is two: only past a pole's neighbourhood, never inside a theatre.)
                if (inside && pass != null && Math.Abs(p.Lon - pass.Track[pass.Track.Count - 1].Lon) > 90)
                {
                    Finish(pass, into);
                    pass = null;
                }
                if (inside)
                {
                    if (pass == null)
                        pass = new SatellitePass { Satellite = sat, Start = t, Player = player };
                    pass.Track.Add(p);
                    pass.End = t;
                }
                else if (pass != null)
                {
                    Finish(pass, into);
                    pass = null;
                }
            }
            if (pass != null)
                Finish(pass, into);
        }

        // A pass of `sat` along `track` (continuous longitudes), starting at `start`, a sample every StepSeconds: its edges and box made as for
        // an orbit's (the tests' straight passes over a chosen spot). Null if `sat` isn't tasked then or the track is a single point.
        internal static SatellitePass PassAlong(Satellite sat, IList<GeoPoint> track, DateTime start, bool player)
        {
            var pass = new SatellitePass { Satellite = sat, Start = start, End = start.AddSeconds((track.Count - 1) * StepSeconds), Player = player };
            pass.Track.AddRange(track);
            var made = new List<SatellitePass>(1);
            Finish(pass, made);
            return made.Count == 1 ? made[0] : null;
        }

        // A run made a pass: its middle (time and label), its swath's edges square to the track (the bearing to the next sample, the last's
        // from the one before) and its box. A single sample is dropped.
        private static void Finish(SatellitePass pass, List<SatellitePass> into)
        {
            int n = pass.Track.Count;
            if (n < 2)
                return;
            int mid = n / 2;
            pass.Label = pass.Track[mid];
            pass.Time = pass.Start.AddSeconds(mid * StepSeconds);
            // (Not tasked on this revolution (its middle's): no pass. Satellite.Duty.)
            if (!pass.Satellite.Tasked(Revolution(pass.Satellite, pass.Time)))
                return;
            double half = pass.Satellite.HalfSwathNm;
            for (int i = 0; i < n; i++)
            {
                GeoPoint p = pass.Track[i];
                double bearing = i + 1 < n ? GeoPoint.BearingDeg(p, pass.Track[i + 1]) : GeoPoint.BearingDeg(pass.Track[i - 1], p);
                // (Offset counts on from p's own longitude: the edges stay continuous with the track.)
                GeoPoint left = GeoPoint.Offset(p, bearing - 90, half), right = GeoPoint.Offset(p, bearing + 90, half);
                pass.Left.Add(left);
                pass.Right.Add(right);
                Grow(pass, p);
                Grow(pass, left);
                Grow(pass, right);
            }
            into.Add(pass);
        }

        // ((1.0.1 sat-globe) The whole of a pass's orbit round it, for the INTELLIGENCE window's globe only (never saved, never
        // used to reveal anything): At every StepSeconds from `halfMinutes` before its middle to as long after, each longitude on from the one
        // before (no jump at 180), its swath's edges square to the track as Finish makes them.
        public static void WholeOrbit(SatellitePass pass, double halfMinutes, List<GeoPoint> track, List<GeoPoint> left, List<GeoPoint> right)
        {
            track.Clear();
            left.Clear();
            right.Clear();
            if (pass?.Satellite == null)
                return;
            int n = (int)Math.Round(2 * halfMinutes * 60 / StepSeconds);
            DateTime from = pass.Time.AddMinutes(-halfMinutes);
            double lon = 0;
            for (int i = 0; i <= n; i++)
            {
                GeoPoint raw = At(pass.Satellite, from.AddSeconds(i * StepSeconds));
                lon = i == 0 ? raw.Lon : raw.Lon + 360 * Math.Round((lon - raw.Lon) / 360);
                track.Add(new GeoPoint(raw.Lat, lon));
            }
            double half = pass.Satellite.HalfSwathNm;
            for (int i = 0; i < track.Count; i++)
            {
                GeoPoint p = track[i];
                double bearing = i + 1 < track.Count ? GeoPoint.BearingDeg(p, track[i + 1]) : GeoPoint.BearingDeg(track[i - 1], p);
                left.Add(GeoPoint.Offset(p, bearing - 90, half));
                right.Add(GeoPoint.Offset(p, bearing + 90, half));
            }
        }

        // ((1.0.1 sat-globe) How far round the orbit the globe draws a pass: about two thirds of a revolution, centred on it (±31 min).)
        public const double GlobeHalfMinutes = 31;

        private static void Grow(SatellitePass pass, GeoPoint p)
        {
            pass.LatMin = Math.Min(pass.LatMin, p.Lat);
            pass.LatMax = Math.Max(pass.LatMax, p.Lat);
            pass.LonMin = Math.Min(pass.LonMin, p.Lon);
            pass.LonMax = Math.Max(pass.LonMax, p.Lon);
        }

        // (Rework O4) Whether a contact is a satellite's fix still in its fresh step (ContactAge: 30 min for a ship): a radar's or an ESM's datum
        // on the same group doesn't hide it meanwhile (Detection's sweep; the rule that a datum hides the old firm contact is about an older
        // look than the datum's, and a pass's exact fix is the better picture while fresh). No string made: an ordinal prefix test.
        public static bool HoldsFirm(Contact contact, DateTime now) =>
            contact?.Source != null && contact.Source.StartsWith(SourcePrefix, StringComparison.Ordinal) && ContactAge.Hours(contact, now) < ContactAge.StaleHours(contact.Kind);

        // How many of `passes` are useful to the area of `radiusNm` round `centre`: their swath reaches into it.
        public static int UsefulOver(IEnumerable<SatellitePass> passes, GeoPoint centre, double radiusNm = AreaRadiusNm)
        {
            int n = 0;
            foreach (SatellitePass pass in passes)
                if (pass.DistanceNm(centre) <= radiusNm + pass.Satellite.HalfSwathNm)
                    n++;
            return n;
        }
    }
}
