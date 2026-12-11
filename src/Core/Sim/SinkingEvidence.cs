using System;
using System.Collections.Generic;
using DynamicCampaignMod.Core.Geo;

namespace DynamicCampaignMod.Core.Sim
{
    // ((A Turkish Gearing went over in a battle with no hit) The game sinks a ship whose roll passes 70° (it then
    // counts as capsized), or that pitches past 8° with a compartment flooded past minor (Compartments.OnFixedUpdate, the same since game
    // 0.8.7); the roll itself is the game's physics: a bank or another hull touched, uneven flooding, the waves. What tipped that ship can't be
    // read from code, and three of those conditions are the mod's (where a ship starts, the flooding it brings in, the sea state it writes).
    // The evidence line only, nothing ordered. Not a fix, as CloseAboard: what the battle's log says when a campaign ship first
    // reads as sinking with no hit recorded (Game/Battle/BattleSession.WatchSinkings, in the keel watch's pass), with the signs of the pushes
    // the mod has a hand in named (Signs). A fix waits for what such a line shows.
    internal static class SinkingEvidence
    {
        // A hit recorded: since the ship's first look in the battle, its hull's weakest compartment lost more than this share of its integrity
        // (the least seen at any look: the damage control builds it back up), or its systems more than this share of their whole (the most
        // seen). A hull hit breaches compartments (their integrity); the game's flooding for a heavy list and its sinking add water only.
        public const double HitShare = 0.005;
        // The signs named: water under it shallower than ShallowM (a ship's open water, NavGrid.OpenWaterDepthM, as the keel watch's); another
        // ship within CloseAboard.Nm; a sea of HeavySea or more (very rough: waves of 4 m and more).
        public const double ShallowM = NavGrid.OpenWaterDepthM;
        public const int HeavySea = 6;

        // One ship's hull and systems as the looks found them.
        public sealed class Watch
        {
            public readonly double HullFirst, SystemsFirst;
            public double HullLeast, SystemsMost;
            // Its line written, or it sank from a hit: never looked at again.
            public bool Done;

            // `hull`: its weakest compartment's share of its integrity (0-1); `systems`: its systems' damage, a share of their whole (0-1).
            public Watch(double hull, double systems)
            {
                HullFirst = HullLeast = hull;
                SystemsFirst = SystemsMost = systems;
            }

            public void Saw(double hull, double systems)
            {
                HullLeast = Math.Min(HullLeast, hull);
                SystemsMost = Math.Max(SystemsMost, systems);
            }

            public bool Hit => HullLeast < HullFirst - HitShare || SystemsMost > SystemsFirst + HitShare;
        }

        // What the battle read of a ship the first time it read as sinking.
        public sealed class Facts
        {
            // Its name with its tag, class and group; "enemy", "ours" or "neutral".
            public string Name, Side;
            public GeoPoint At;
            // Minutes into the battle; at its first look (sinking already when the watch first saw it: nothing to compare with).
            public double Minutes;
            public bool FirstLook;
            // The game's capsize flag (roll past 70°); roll and pitch in degrees, as the game's rule reads them (-180 to 180).
            public bool Capsized;
            public double Roll, Pitch;
            // The most water in one compartment of each side, in percent of what it can take.
            public double PortFlooding, StarboardFlooding;
            // Metres of water under it (the game's terrain, else the seabed or the campaign's heightmap; below 0 on land); null: unknown.
            public double? WaterM;
            public double Knots;
            // The nearest other ship and how far; null: none.
            public string Nearest;
            public double? NearestNm;
            // The sea state the mission was written with; null: unknown.
            public int? SeaState;
            public double TimeCompression;
            // The damage it came into the battle with (Hull.Damage, 0-1).
            public double Carried;
            // Turned off shallows by the keel watch in this battle.
            public bool KeelTurned;
        }

        // An angle of the game's (0-360) as its rule reads it: -180 to 180.
        public static double Wrap(double degrees) => ((degrees + 180) % 360 + 360) % 360 - 180;

        // The signs of the pushes the mod has a hand in, or that it sees: shallows (a bank), a ship close aboard (a hull), flooding brought in,
        // a heavy sea, a turn of the keel watch's. None: an empty list.
        public static List<string> Signs(Facts f)
        {
            var signs = new List<string>();
            if (f.WaterM is double water && water < ShallowM)
                signs.Add(water <= 0 ? $"aground ({water:0} m)" : $"shallows ({water:0} m under it)");
            if (f.NearestNm is double nm && nm <= CloseAboard.Nm)
                signs.Add($"close aboard {f.Nearest} ({nm * 1852:0} m)");
            if (CarriedDamage.Hull(f.Carried, false) is ValueTuple<double, double> hull)
                signs.Add($"flooding carried in ({hull.Item2:0.#} % in every compartment)");
            if (f.SeaState is int sea && sea >= HeavySea)
                signs.Add($"heavy sea (state {sea})");
            if (f.KeelTurned)
                signs.Add("turned off shallows by the keel watch");
            return signs;
        }

        // The log line.
        public static string Line(Facts f)
        {
            List<string> signs = Signs(f);
            return $"Sinking with no hit: {f.Name} ({f.Side}) at {f.At}, {f.Minutes:0} min in{(f.FirstLook ? " (sinking at the watch's first look)" : "")}: "
                   + $"{(f.Capsized ? "capsized" : "not capsized")}, roll {f.Roll:0}°, pitch {f.Pitch:0}°, flooding port {f.PortFlooding:0} %, starboard {f.StarboardFlooding:0} % (the most in a compartment), "
                   + $"{(f.WaterM is double water ? $"{water:0} m of water under it" : "water under it unknown")}, {f.Knots:0} kn, "
                   + $"{(f.NearestNm is double nm ? $"nearest ship {f.Nearest} {nm * 1852:0} m off" : "no other ship")}, "
                   + $"sea state {(f.SeaState is int sea ? sea.ToString() : "unknown")}, time x{f.TimeCompression:0}, "
                   + $"{(f.Carried > 0 ? $"came in {f.Carried:P0} damaged" : "came in whole")}{(f.KeelTurned ? ", turned by the keel watch" : "")}. "
                   + $"Signs: {(signs.Count > 0 ? string.Join("; ", signs) : "none of the mod's (a bank, a hull, flooding brought in, a heavy sea)")}.";
        }
    }
}
