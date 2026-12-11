using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;

namespace DynamicCampaignMod.Core.Sim
{
    // ((Rework M1f-2: the orders cards and "ORDERS · DRAFT" briefing card) What the Career setup screen says about a start,
    // pure. campaign.json's starts carry only a name, a kind, a difficulty and a point (CareerStartDefinition): no situation or threat text was
    // written for them, so everything here is derived, honestly, from what the campaign already has at its start:
    // - the sector: the baked sector map's sector at the start's point (Sim/SectorMap, passed in as `sectorAt`) and the fleet the player's side
    //   gives it (SectorDefinition.FleetOf); none when the campaign has no sectors (the cell is left out);
    // - the enemy at sea: the enemy sides' surface forces deployed at sea at the start (campaign.json force "at") within SeaNm of the point,
    //   surface groups and submarine groups told apart (IUnitCatalog.IsSubmarine);
    // - the air threat: the enemy sides' air forces (not the airlift's transports) at fields within AirNm, by aircraft type;
    // - friendly cover: the player's side's air forces at fields within CoverNm, and its surface forces at sea within CoverNm.
    // ((The fog rule, M1f-2: areas only, no exact enemy marks at all before the war, surface or submarine) What the
    // player reads of the enemy at sea is coarse: how many surface groups, whether submarines are reported (never how many), the general
    // direction (8 points, to their middle) and a distance band (within 100 / 150 / 200 / 300 nm), never a group's name, exact distance or
    // bearing; on the chart only rough areas (Areas: each group's circle moved off its position and sized by a roll seeded by the start and the
    // group, so the same each visit). Enemy aircraft by type and field, at a band too. The exact groups stay in EnemyAtSea for the tests only.
    // Nothing is invented: a fact the campaign doesn't have is left out (a cell null).
    internal static class CareerBrief
    {
        // (The task: "nearby enemy groups at the start from the campaign's starting forces within ~300 nm".)
        public const double SeaNm = 300;
        // (Aircraft reach farther than ships: an enemy airfield within 500 nm is a threat to a group at sea.)
        public const double AirNm = 500;
        public const double CoverNm = 300;
        // (Most threat chips on an orders card.)
        public const int ChipsMost = 4;
        // (A reported area: its radius between AreaLeastNm and AreaLeastNm + AreaSpreadNm, its centre moved up to AreaOffsetNm off the group.)
        public const double AreaLeastNm = 60, AreaSpreadNm = 40, AreaOffsetNm = 45;
        // ((Rework M1f-3) The submarines' one zone at most this wide.)
        public const double SubAreaMostNm = 160;
        private static readonly double[] SeaBands = { 100, 150, 200, 300 }, AirBands = { 100, 200, 300, 400, 500 };

        public sealed class Group
        {
            public string Name;
            public List<(string Class, int Count)> Classes = new List<(string, int)>();
            public bool Submarine;
            public double Nm, Lat, Lon;
            public string Bearing;
        }

        public sealed class Squadron
        {
            public string Type, Base;
            public int Count;
            public double Nm;
        }

        // A rough area enemy groups are reported in (the chart's translucent zones): a centre and a radius, no name. ((Rework M1f-3) The surface
        // groups' first, one each; then, last, the one zone of all the submarines.)
        public sealed class Area
        {
            public double Lat, Lon, RadiusNm;
        }

        public sealed class Brief
        {
            // The sector's and its fleet's names (null: the campaign has none there).
            public string Sector, Fleet;
            // (Exact: never shown to the player; the tests check the coarse reports against them.)
            public List<Group> EnemyAtSea = new List<Group>(), FriendlyAtSea = new List<Group>();
            public List<Squadron> EnemyAir = new List<Squadron>(), FriendlyAir = new List<Squadron>();
            // The coarse report: surface groups, whether submarines, their direction and band.
            public int SurfaceGroups;
            public bool Submarines;
            public string EnemyDirection, EnemyBand;
            public List<Area> Areas = new List<Area>();
            public List<string> Chips = new List<string>();
            // The orders card's line and the briefing's paragraph.
            public string Situation = "", Text = "";
            // The briefing's 2 x 2 intel grid; a null cell is left out.
            public string EnemyCell, AirCell, CoverCell, SectorCell;
        }

        public static Brief Of(CampaignDefinition definition, IUnitCatalog catalog, CareerStartDefinition start, string nation, Func<double, double, string> sectorAt = null)
        {
            var brief = new Brief();
            (double Lat, double Lon)? point = StartMap.PointOf(definition, start);
            SideDefinition side = CareerStarts.SideOf(definition, nation ?? "");
            if (definition == null || start == null || point == null || side == null)
                return brief;
            var at = new GeoPoint(point.Value.Lat, point.Value.Lon);
            var sides = new HashSet<string>(definition.sides.Select(s => s.id));

            // The sector and its fleet.
            string sectorId = null;
            try
            {
                sectorId = sectorAt?.Invoke(at.Lat, at.Lon);
            }
            catch (Exception)
            {
                sectorId = null;
            }
            SectorDefinition sector = sectorId == null ? null : definition.sectors.FirstOrDefault(s => s.id == sectorId);
            brief.Sector = sector?.name;
            brief.Fleet = sector == null ? null : definition.Fleet(sector.FleetOf(side.id))?.name;

            // Groups at sea at the start.
            foreach (ForceDefinition force in definition.forces.Where(f => f.type == ForceType.Surface && f.at != null && f.at.Length == 2 && sides.Contains(f.side)))
            {
                bool enemy = force.side != side.id;
                var there = new GeoPoint(force.at[0], force.at[1]);
                double nm = GeoPoint.DistanceNm(at, there);
                if (nm > (enemy ? SeaNm : CoverNm))
                    continue;
                var group = new Group { Name = force.name, Nm = nm, Lat = there.Lat, Lon = there.Lon, Bearing = Compass(GeoPoint.BearingDeg(at, there)) };
                foreach (var g in force.units.Select(ForceDefinition.ParseUnit).GroupBy(u => Name(catalog, u.Unit)))
                    group.Classes.Add((g.Key, g.Sum(u => u.Count)));
                group.Submarine = force.units.Count > 0 && force.units.All(u => IsSubmarine(catalog, ForceDefinition.ParseUnit(u).Unit));
                (enemy ? brief.EnemyAtSea : brief.FriendlyAtSea).Add(group);
            }
            brief.EnemyAtSea = brief.EnemyAtSea.OrderBy(g => g.Nm).ToList();
            brief.FriendlyAtSea = brief.FriendlyAtSea.OrderBy(g => g.Nm).ToList();

            // Squadrons at fields.
            foreach (ForceDefinition force in definition.forces.Where(f => f.type == ForceType.Air && !f.airlift && sides.Contains(f.side)))
            {
                BaseDefinition field = definition.Base(force.@base ?? "");
                if (field == null)
                    continue;
                bool enemy = force.side != side.id;
                // (An air start's own field isn't its cover: it is the post.)
                if (!enemy && start.kind == CareerStartKind.Air && field.id == start.@base)
                    continue;
                double nm = GeoPoint.DistanceNm(at, new GeoPoint(field.lat, field.lon));
                if (nm > (enemy ? AirNm : CoverNm))
                    continue;
                List<Squadron> list = enemy ? brief.EnemyAir : brief.FriendlyAir;
                foreach (var g in force.units.Select(ForceDefinition.ParseUnit).Where(u => !Airlift.IsTransport(definition, u.Unit)).GroupBy(u => Name(catalog, u.Unit)))
                {
                    // (Two squadrons of a type at one field: one line.)
                    Squadron same = list.FirstOrDefault(s => s.Type == g.Key && s.Base == field.name);
                    if (same != null)
                        same.Count += g.Sum(u => u.Count);
                    else
                        list.Add(new Squadron { Type = g.Key, Count = g.Sum(u => u.Count), Base = field.name, Nm = nm });
                }
            }
            brief.EnemyAir = brief.EnemyAir.OrderBy(s => s.Nm).ThenByDescending(s => s.Count).ToList();
            brief.FriendlyAir = brief.FriendlyAir.OrderBy(s => s.Nm).ThenByDescending(s => s.Count).ToList();

            // (The fog ruling) The coarse report of the enemy at sea, and its areas.
            brief.SurfaceGroups = brief.EnemyAtSea.Count(g => !g.Submarine);
            brief.Submarines = brief.EnemyAtSea.Any(g => g.Submarine);
            string seaReport = null;
            if (brief.EnemyAtSea.Count > 0)
            {
                var middle = new GeoPoint(brief.EnemyAtSea.Average(g => g.Lat), brief.EnemyAtSea.Average(g => g.Lon));
                brief.EnemyDirection = GeoPoint.DistanceNm(at, middle) < 20 ? "all round" : Compass(GeoPoint.BearingDeg(at, middle));
                brief.EnemyBand = $"within {Band(brief.EnemyAtSea[0].Nm, SeaBands):0} nm";
                foreach (Group g in brief.EnemyAtSea.Where(g => !g.Submarine))
                {
                    string key = $"fog/{start.id}/{nation}/{g.Name}";
                    var centre = GeoPoint.Offset(new GeoPoint(g.Lat, g.Lon), Commanders.Roll(key + ":bearing") * 360, Commanders.Roll(key + ":off") * AreaOffsetNm);
                    brief.Areas.Add(new Area { Lat = centre.Lat, Lon = centre.Lon, RadiusNm = AreaLeastNm + Commanders.Roll(key + ":size") * AreaSpreadNm });
                }
                // ((Rework M1f-3) The submarines as one zone, whatever their number, so that the count of zones never tells how many
                // boats there are: round their middle, moved off it as a group's is, and wide enough for the farthest of them (at most SubAreaMostNm).)
                List<Group> enemyBoats = brief.EnemyAtSea.Where(g => g.Submarine).ToList();
                if (enemyBoats.Count > 0)
                {
                    string key = $"fog/{start.id}/{nation}/submarines";
                    var boatsMiddle = new GeoPoint(enemyBoats.Average(g => g.Lat), enemyBoats.Average(g => g.Lon));
                    double spread = enemyBoats.Max(g => GeoPoint.DistanceNm(boatsMiddle, new GeoPoint(g.Lat, g.Lon)));
                    var centre = GeoPoint.Offset(boatsMiddle, Commanders.Roll(key + ":bearing") * 360, Commanders.Roll(key + ":off") * AreaOffsetNm);
                    // (Wide enough for the farthest boat wherever the centre was moved: its spread and the offset, at most SubAreaMostNm.)
                    double radius = Math.Min(SubAreaMostNm, Math.Max(AreaLeastNm + Commanders.Roll(key + ":size") * AreaSpreadNm, spread + AreaOffsetNm));
                    brief.Areas.Add(new Area { Lat = centre.Lat, Lon = centre.Lon, RadiusNm = radius });
                }
                seaReport = What(brief);
            }

            // The chips: what is reported at sea, then the nearest enemy aircraft types.
            if (brief.SurfaceGroups > 0)
                brief.Chips.Add(brief.SurfaceGroups == 1 ? "1 surface group" : $"{brief.SurfaceGroups} surface groups");
            if (brief.Submarines)
                brief.Chips.Add("submarines reported");
            foreach (Squadron s in brief.EnemyAir.GroupBy(s => s.Type).Select(g => g.First()).Take(ChipsMost - brief.Chips.Count))
                brief.Chips.Add($"{s.Type} within {Band(s.Nm, AirBands):0} nm");

            // The cells.
            brief.EnemyCell = seaReport == null ? $"None reported within {SeaNm:0} nm" : $"{Capital(seaReport)}, {Where(brief)}";
            brief.AirCell = brief.EnemyAir.Count == 0 ? $"No enemy field within {AirNm:0} nm"
                : $"{string.Join(", ", brief.EnemyAir.Where(s => s.Base == brief.EnemyAir[0].Base).Take(2).Select(s => s.Type))} at {brief.EnemyAir[0].Base}, within {Band(brief.EnemyAir[0].Nm, AirBands):0} nm";
            string cover = brief.FriendlyAir.Count > 0 ? $"{brief.FriendlyAir[0].Type}, {brief.FriendlyAir[0].Base}"
                : brief.FriendlyAtSea.Count > 0 ? $"{brief.FriendlyAtSea[0].Name}, {Nm(brief.FriendlyAtSea[0].Nm)}" : null;
            brief.CoverCell = cover ?? $"None within {CoverNm:0} nm";
            brief.SectorCell = brief.Sector == null ? null : brief.Fleet == null ? brief.Sector : $"{brief.Sector} · {brief.Fleet}";

            // The situation line and the paragraph.
            // ((Rework M1g-1: "Nothing reported at sea near; Su-15 Flagon  within 400 nm" read oddly in game) A whole sentence, the
            // aircraft named after the colon; the names trimmed (Name).)
            brief.Situation = seaReport != null ? $"{Capital(seaReport)} reported {Where(brief)}."
                : brief.EnemyAir.Count > 0 ? $"No enemy reported at sea nearby; enemy aircraft within {Band(brief.EnemyAir[0].Nm, AirBands):0} nm: {brief.EnemyAir[0].Type}."
                : $"Quiet waters: nothing reported within {SeaNm:0} nm at the start.";
            var text = new List<string>();
            string place = brief.Sector == null ? "" : brief.Fleet == null ? $" in the {brief.Sector} sector" : $" in the {brief.Sector} sector, under {brief.Fleet}";
            bool boats = CareerStarts.SubsMost(definition) > 1;
            text.Add(start.kind switch
            {
                CareerStartKind.Air => $"Your squadrons are at {definition.Base(start.@base ?? "")?.name ?? start.name}{place}.",
                CareerStartKind.Sub => boats ? $"Your boats are on patrol: {start.name}{place}." : $"Your boat is on patrol: {start.name}{place}.",
                _ => $"Your task force is at sea: {start.name}{place}.",
            });
            text.Add(seaReport != null
                ? $"Intelligence reports {seaReport} {Where(brief)}; no exact positions before the war."
                : $"No enemy is reported at sea within {SeaNm:0} nm at the start.");
            if (brief.EnemyAir.Count > 0)
                text.Add($"Enemy aircraft fly from {brief.EnemyAir[0].Base}, within {Band(brief.EnemyAir[0].Nm, AirBands):0} nm: "
                         + $"{string.Join(", ", brief.EnemyAir.Where(s => s.Base == brief.EnemyAir[0].Base).Take(3).Select(s => s.Type))}.");
            if (cover != null)
                text.Add(brief.FriendlyAir.Count > 0 ? $"Friendly aircraft at {brief.FriendlyAir[0].Base} can cover you." : $"{brief.FriendlyAtSea[0].Name} is at sea {Nm(brief.FriendlyAtSea[0].Nm)} {brief.FriendlyAtSea[0].Bearing}.");
            brief.Text = string.Join(" ", text);
            return brief;
        }

        // "two enemy surface groups and submarines", "an enemy surface group", "enemy submarines".
        private static string What(Brief brief)
        {
            string surface = brief.SurfaceGroups == 0 ? null : brief.SurfaceGroups == 1 ? "an enemy surface group" : $"{Count(brief.SurfaceGroups).ToLowerInvariant()} enemy surface groups";
            return surface == null ? "enemy submarines" : brief.Submarines ? $"{surface} and submarines" : surface;
        }

        // "to the north-east, within 150 nm".
        private static string Where(Brief brief) =>
            brief.EnemyDirection == "all round" ? $"all round you, {brief.EnemyBand}" : $"to the {brief.EnemyDirection}, {brief.EnemyBand}";

        private static string Capital(string text) => text.Length == 0 ? text : char.ToUpperInvariant(text[0]) + text.Substring(1);

        // The smallest band at or past `nm`.
        public static double Band(double nm, IReadOnlyList<double> bands) => bands.FirstOrDefault(b => nm <= b + 1e-6) is double b && b > 0 ? b : bands[bands.Count - 1];

        // The game's name of a unit, the unit's own name when the catalogue fails on it. ((Rework M1g-1) Trimmed, its inner spaces
        // single: the game's "Su-15 Flagon " left a double space in the sentence.)
        private static string Name(IUnitCatalog catalog, string unit)
        {
            try
            {
                return System.Text.RegularExpressions.Regex.Replace((catalog?.DisplayName(unit) ?? unit ?? "").Trim(), @"\s+", " ");
            }
            catch (Exception)
            {
                return unit;
            }
        }

        private static bool IsSubmarine(IUnitCatalog catalog, string unit)
        {
            try
            {
                return catalog != null && catalog.IsSubmarine(unit);
            }
            catch (Exception)
            {
                return false;
            }
        }

        // "120 nm" (the player's own groups only).
        public static string Nm(double nm) => $"{Math.Round(nm / 10) * 10:0} nm";

        private static string Compass(double bearing) => BattleViewer.CompassNames[(int)Math.Round(((bearing % 360) + 360) % 360 / 45) % 8];

        private static string Count(int n) => n switch { 2 => "Two", 3 => "Three", 4 => "Four", 5 => "Five", _ => n.ToString() };
    }
}
