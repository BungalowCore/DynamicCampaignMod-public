using System;
using DynamicCampaignMod.Core.BattleAI;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.State;

namespace DynamicCampaignMod.Core.Sim
{
    // ((1.0.4 contact rings, S1-S4, S6) The rules of a
    // group's contact ring, pure, in one place: the table of distances (S1), what shrinks a ring (S2), the navies' settings (S1, S6.2), the
    // can-join distances (S4) and the far AI group's choice (S4). Battles (Battles.Rings.cs) reads the campaign through them: which group
    // holds which (S3), the ring of a group now, the contact's must-fight ring and its can-join area.
    // Each reading of S6 that may be switched sits in ONE constant or function here, named for it: AgainstSubmarineOwnRing (S6.1),
    // NavySetting (S6.2), AvoidOpensNoRing (S6.3), FloorAtClose (S6.4); S6.5 is Battles.AircraftUp.
    internal static class ContactRings
    {
        // --- S1: the table --------------------------------------------------------------------------------------------------------------

        // ((S1) Radii from the group's position, nm: Far, Medium, Close.)
        public const double OpenFar = 110, OpenMedium = 80, OpenClose = 50;
        public const double CoastFar = 65, CoastMedium = 50, CoastClose = 40;
        public const double CarrierFar = 130, CarrierMedium = 100, CarrierClose = 70;
        public const double SubFar = 30, SubMedium = 15, SubClose = 8;

        // The longest ring any group can have (a carrier on Far with an aircraft up; the factors only shrink): Detect's first cut.
        public const double LongestNm = CarrierFar;

        // ((S1) The rows a group can be on.)
        public enum Row
        {
            Surface,
            Carrier,
            Submarine,
            // A flight: no setting, today's distance for the waters (ContactRanges.ContactNm), S2's factors on it.
            Flight,
        }

        // A row's distance at a setting. `t`: the waters, 0 by a coast to 1 in open sea (Battles.RangesAt's grading), for the surface row.
        public static double Nm(Row row, ContactRing setting, double t = 1)
        {
            switch (row)
            {
                case Row.Carrier:
                    // ((S1) "The carrier row holds wherever the waters, as today's carrier rule does.")
                    return Pick(setting, CarrierFar, CarrierMedium, CarrierClose);
                case Row.Submarine:
                    return Pick(setting, SubFar, SubMedium, SubClose);
                default:
                    return Graded(Pick(setting, CoastFar, CoastMedium, CoastClose), Pick(setting, OpenFar, OpenMedium, OpenClose), t);
            }
        }

        private static double Pick(ContactRing setting, double far, double medium, double close) =>
            setting == ContactRing.Far ? far : setting == ContactRing.Medium ? medium : close;

        // ((S1) "Waters are graded between coast and open sea as today (ContactRanges.Between)": a fraction `t` of the way from the coast's to
        // the open sea's, in whole 5 nm, as Between mixes.)
        public static double Graded(double coast, double open, double t) =>
            t <= 0 ? coast : t >= 1 ? open : Math.Round((coast + (open - coast) * t) / 5) * 5;

        // The waters' grade at a coast distance (Battles.RangesAt's: CoastalNm to OpenSeaNm).
        public static double WatersT(double coastNm) => (coastNm - Battles.CoastalNm) / (Battles.OpenSeaNm - Battles.CoastalNm);

        // --- S1, S6.2: the navies' settings ---------------------------------------------------------------------------------------------

        // ((S1) Soviet groups with anti-ship missiles Far, Soviet submarines Close, Chinese Medium, US Navy carrier groups Far and its other
        // groups Medium, Japan and Australia Far, other NATO Medium, coastal forces Close; (S6.2) a Soviet group with no
        // anti-ship missiles (ASW, landing, supply) Medium, any navy not named Medium.) The navy by its nation as the battle AI reads it
        // (Doctrine.Of). Every AI group's setting, and his own groups' until he sets one (TaskForce.Ring null).
        public static ContactRing NavySetting(string nation, bool submarines, bool carrier, bool antiShipMissiles)
        {
            Doctrine navy = Doctrine.Of(nation);
            if (navy == Doctrine.Soviet)
                return submarines ? ContactRing.Close : antiShipMissiles ? ContactRing.Far : ContactRing.Medium;
            if (navy == Doctrine.UsNavy)
                return carrier ? ContactRing.Far : ContactRing.Medium;
            if (navy == Doctrine.Japanese || navy == Doctrine.Australian)
                return ContactRing.Far;
            if (navy == Doctrine.Coastal)
                return ContactRing.Close;
            // (Chinese, NATO, any other: Medium.)
            return ContactRing.Medium;
        }

        // ((S1) A group's setting from the catalogue alone (its own, else its navy's), for the AI's planning (Rhythm's holds, shadows and wait
        // points: PlanningNm); Battles.SettingOf is the same with its classes kept.)
        public static ContactRing SettingOf(Data.IUnitCatalog catalog, TaskForce group)
        {
            if (group.Ring is ContactRing own)
                return own;
            string nation = group.Nation;
            bool submarines = group.Ships.Count > 0, carrier = false;
            foreach (Hull hull in group.Ships)
            {
                nation ??= hull.Nation;
                submarines &= catalog.IsSubmarine(hull.UnitIni);
                if (catalog.Ship(hull.UnitIni) is Data.ShipSpec spec)
                    carrier |= spec.HasRole("Carrier") || spec.HasRole("CVS");
            }
            // (Its ships' missiles looked for only when the navy's setting turns on them, each class once (AntiShipClass).)
            bool missiles = false;
            if (SettingNeedsMissiles(nation, submarines, carrier))
                foreach (Hull hull in group.Ships)
                    if (AntiShipClass(catalog, hull))
                    {
                        missiles = true;
                        break;
                    }
            return NavySetting(nation, submarines, carrier, missiles);
        }

        // Whether NavySetting turns on the group's anti-ship missiles: a Soviet surface group only.
        public static bool SettingNeedsMissiles(string nation, bool submarines, bool carrier) => !submarines && Doctrine.Of(nation) == Doctrine.Soviet;

        // (A ship class carrying an anti-ship missile in its full load (Logistics.FullLoad), kept per catalogue and class.)
        private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Data.IUnitCatalog, System.Collections.Generic.Dictionary<string, bool>> _antiShip =
            new System.Runtime.CompilerServices.ConditionalWeakTable<Data.IUnitCatalog, System.Collections.Generic.Dictionary<string, bool>>();

        internal static bool AntiShipClass(Data.IUnitCatalog catalog, Hull hull)
        {
            System.Collections.Generic.Dictionary<string, bool> kept = _antiShip.GetOrCreateValue(catalog);
            lock (kept)
            {
                if (kept.TryGetValue(hull.UnitIni, out bool has))
                    return has;
                if (catalog.Ship(hull.UnitIni) is Data.ShipSpec spec)
                    foreach (System.Collections.Generic.KeyValuePair<string, int> ammo in Logistics.FullLoad(spec, hull))
                        if (ammo.Value > 0 && catalog.Weapon(ammo.Key) is Data.WeaponSpec w && w.Asuw && w.Missile)
                        {
                            has = true;
                            break;
                        }
                kept[hull.UnitIni] = has;
                return has;
            }
        }

        // ((S1, for the AI's planning) The farthest a pair could open a contact at `at` (its waters `t`), before S2's factors: the larger of the
        // two groups' rings at their settings, a carrier on the carrier row (she may launch at any time), a submarine group on hers. `arm` null:
        // the farthest an AI surface group could open it (Far; a carrier's Far when `armCarrier`).
        public static double PlanningNm(Data.IUnitCatalog catalog, TaskForce his, TaskForce arm, double t, bool armCarrier = false)
        {
            double Of(TaskForce g) => g == null ? 0 : Nm(RowOf(catalog, g), SettingOf(catalog, g), t);
            double theirs = arm != null ? Of(arm) : Nm(armCarrier ? Row.Carrier : Row.Surface, ContactRing.Far, t);
            return Math.Max(Of(his), theirs);
        }

        private static Row RowOf(Data.IUnitCatalog catalog, TaskForce g)
        {
            bool submarines = g.Ships.Count > 0, carrier = false;
            foreach (Hull hull in g.Ships)
            {
                submarines &= catalog.IsSubmarine(hull.UnitIni);
                carrier |= catalog.Ship(hull.UnitIni) is Data.ShipSpec spec && (spec.HasRole("Carrier") || spec.HasRole("CVS"));
            }
            return submarines ? Row.Submarine : carrier ? Row.Carrier : Row.Surface;
        }

        // --- S2: what shrinks a ring ----------------------------------------------------------------------------------------------------

        public const double RainFactor = 0.85, FogFactor = 0.6, SeaFactor = 0.7, NightFactor = 0.8, RadarsOffFactor = 0.5, FastSubmarineFactor = 0.5;
        public const int RoughSeaState = 6;
        public const double FastSubmarineKnots = 12;

        // ((S6.4) The factors never take a ring below
        // its row's Close distance. Off: the product alone.)
        public const bool FloorAtClose = true;

        // ((S2) What shrinks a ring now, each a short word for the screens, in the order night, weather, radars (S5's amber line).)
        [Flags]
        public enum Shrink
        {
            None = 0,
            Night = 1,
            HeavyRain = 2,
            Fog = 4,
            RoughSea = 8,
            RadarsOff = 16,
            Fast = 32,
        }

        // The words of `shrink`, in their order ("night", "heavy rain", "fog", "rough sea", "radars off", "above 12 kn").
        public static System.Collections.Generic.List<string> Words(Shrink shrink)
        {
            var words = new System.Collections.Generic.List<string>();
            if ((shrink & Shrink.Night) != 0)
                words.Add("night");
            if ((shrink & Shrink.HeavyRain) != 0)
                words.Add("heavy rain");
            if ((shrink & Shrink.Fog) != 0)
                words.Add("fog");
            if ((shrink & Shrink.RoughSea) != 0)
                words.Add("rough sea");
            if ((shrink & Shrink.RadarsOff) != 0)
                words.Add("radars off");
            if ((shrink & Shrink.Fast) != 0)
                words.Add($"above {FastSubmarineKnots:0} kn");
            return words;
        }

        // ((S2) The factors in `shrink` on `nm`, multiplied together, rounded to a whole nm, never below `closeNm` (S6.4).)
        public static double Shrunk(double nm, Shrink shrink, double closeNm)
        {
            double f = 1;
            if ((shrink & Shrink.Night) != 0)
                f *= NightFactor;
            if ((shrink & Shrink.HeavyRain) != 0)
                f *= RainFactor;
            if ((shrink & Shrink.Fog) != 0)
                f *= FogFactor;
            if ((shrink & Shrink.RoughSea) != 0)
                f *= SeaFactor;
            if ((shrink & Shrink.RadarsOff) != 0)
                f *= RadarsOffFactor;
            if ((shrink & Shrink.Fast) != 0)
                f *= FastSubmarineFactor;
            double shrunk = Math.Round(nm * f);
            return FloorAtClose ? Math.Max(closeNm, shrunk) : shrunk;
        }

        // ((S2) Which factors fall on a ring of `row` now: `rain` heavy rain or a thunderstorm at the group, `fog` there, `night` there, `rough`
        // sea state 6+ (at the submarine: hers, or the one the ring is against: S2's "a submarine's ring, and any ring against a submarine"),
        // `radarsOff` the group's EMCON Off, `fast` a submarine above 12 kn.) Night is for surface groups and flights, not submarines.
        public static Shrink Factors(Row row, bool rain, bool fog, bool night, bool rough, bool radarsOff, bool fast)
        {
            Shrink s = Shrink.None;
            if (night && row != Row.Submarine)
                s |= Shrink.Night;
            if (rain)
                s |= Shrink.HeavyRain;
            if (fog)
                s |= Shrink.Fog;
            if (rough)
                s |= Shrink.RoughSea;
            if (radarsOff)
                s |= Shrink.RadarsOff;
            if (fast && row == Row.Submarine)
                s |= Shrink.Fast;
            return s;
        }

        // ((S6.1) Against a submarine a group uses its own usual ring (S2's sea state factor on
        // it); a submarine's own ring is the submarine row. False: the submarine row at the group's own setting.)
        public const bool AgainstSubmarineOwnRing = true;

        // ((S6.3) A group of his on Avoid contact opens no fight with its own ring: only an enemy that holds it can catch it, at
        // the enemy's ring. False: its ring opens as any other.)
        public const bool AvoidOpensNoRing = true;

        public static bool OpensWithOwnRing(Mover group) => !(AvoidOpensNoRing && group is TaskForce t && t.Rules == Rules.AvoidContact);

        // --- S4: who is pulled in -------------------------------------------------------------------------------------------------------

        // ((S4) "within twice the contact ring, never under 100 nm and never over 200"; "flights ... fields within 250 nm (was 300)".)
        public const double ShipJoinFactor = 2, ShipJoinLeastNm = 100, ShipJoinMostNm = 200, AirJoinNm = 250;

        public static double ShipJoinNm(double ringNm) => Math.Max(ShipJoinLeastNm, Math.Min(ShipJoinMostNm, ShipJoinFactor * ringNm));

        // ((S4: the rings are universal, not only one side can join in this area) The can-join area is a racetrack
        // round the two groups in the contact: a point's distance to the stretch between them (`a`, `b`). Over these spans a flat projection on
        // `p`'s latitude (longitudes across the date line folded), the ends measured on the great circle.
        public static double ToSegmentNm(GeoPoint p, GeoPoint a, GeoPoint b)
        {
            double k = Math.Cos(p.Lat * Math.PI / 180);
            double ax = GeoPoint.Lon180(a.Lon - p.Lon) * 60 * k, ay = (a.Lat - p.Lat) * 60, bx = GeoPoint.Lon180(b.Lon - p.Lon) * 60 * k, by = (b.Lat - p.Lat) * 60;
            double ex = bx - ax, ey = by - ay, len2 = ex * ex + ey * ey;
            double t = len2 < 1e-12 ? 0 : -(ax * ex + ay * ey) / len2;
            if (t <= 0)
                return GeoPoint.DistanceNm(p, a);
            if (t >= 1)
                return GeoPoint.DistanceNm(p, b);
            double x = ax + t * ex, y = ay + t * ey;
            return Math.Min(Math.Sqrt(x * x + y * y), Math.Min(GeoPoint.DistanceNm(p, a), GeoPoint.DistanceNm(p, b)));
        }

        // ((S4) What a far AI task force does (the enemy's, an allied commander's in Career), and why.)
        public enum FarChoice
        {
            // The fight is its own order (an intercept, a chase, the group it escorts or covers in it): it joins.
            OwnOrder,
            // It carries nothing that can hurt what is in the contact, or it is on its way home: it stays out.
            CannotFight,
            // Without it its side already has its navy's closing odds: it stays out.
            NotNeeded,
            // Even with it its side stays under its navy's leaving odds: it stays out.
            NoUse,
            // In between: it joins.
            Joins,
            // On another job (an escort, a landing's cover, a transit): with it the odds reach its navy's figure for dropping a task: it joins.
            LeavesItsJob,
            // On another job, and with it the odds stay under that figure: it stays out.
            KeepsItsJob,
        }

        public static bool JoinsBy(FarChoice choice) => choice == FarChoice.OwnOrder || choice == FarChoice.Joins || choice == FarChoice.LeavesItsJob;

        // ((S4) The "useful" rule, on its side's odds in the fight without it (`without`) and with it (`with`): its own strength and its side's
        // over the other side's (PositiveInfinity against nothing). `navy`: its Doctrine (CloseOdds, WithdrawOdds, OpportunityOdds); `onAnotherJob`.
        // Also an enemy field's commander's (the field's sortie as "it").)
        public static FarChoice Useful(double without, double with, Doctrine navy, bool onAnotherJob)
        {
            if (without >= navy.CloseOdds)
                return FarChoice.NotNeeded;
            if (with < navy.WithdrawOdds)
                return FarChoice.NoUse;
            if (onAnotherJob)
                return with >= navy.OpportunityOdds ? FarChoice.LeavesItsJob : FarChoice.KeepsItsJob;
            return FarChoice.Joins;
        }

        // ((S4) "one flight of 4 of the kind the fight needs ... 2 if it has fewer ready, so 8 at most when both are needed".)
        public const int FieldFlight = 4, FieldFlightFewer = 2;

        // ((S4) A field's flight of one kind from `available` aircraft it may send (its third kept home already): 4, else 2.)
        // OPEN: with only 1 aircraft to spare the spec says nothing; it sends none (today's SortieLeast of 2 was the least a field sent).
        public static int FlightOf(int available) => available >= FieldFlight ? FieldFlight : available >= FieldFlightFewer ? FieldFlightFewer : 0;
    }
}
