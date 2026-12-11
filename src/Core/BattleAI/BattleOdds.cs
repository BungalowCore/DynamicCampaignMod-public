using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;

namespace DynamicCampaignMod.Core.BattleAI
{
    // (0.25, Battle AI overhaul, package A; the plan: "Odds from the existing ratings (auto-resolve's AAW/ASuW/ASW), discounted by what
    // the side knows") How a surface fight looks to a commander: each ship's strength from its auto-resolve rating (AutoResolve.RatingOf,
    // the window's own figures: its ASuW, and half its AAW for what it can take), the other side's only as its plotting table has them:
    // an identified contact as its class, full; one classified but not identified as the median class of its side times the doctrine's
    // UnknownFactor (conservative); its weapons' reach likewise. Odds: its group's strength (and its other groups' within the doctrine's
    // SupportNm) over the enemy's that would fight it there (the contacts round its target, ClusterNm, and any that can reach it).
    internal static class BattleOdds
    {
        // A ship's AAW counts AawWeight of its ASuW in a surface fight (what it can take, not what it can do); contacts within ClusterNm
        // of each other are one force; the enemy's strength is never under LeastStrength (no odds of infinity on a lone gunboat).
        public const double AawWeight = 0.5, ClusterNm = 25, LeastStrength = 0.5;

        public static double Strength(AutoResolve.Rating rating) => rating.Asuw + AawWeight * rating.Aaw;

        public static double Strength(UnitPicture unit) => Strength(unit.Rating) * unit.Working;

        public static double Strength(GroupPicture group) => group.Units.Sum(Strength);

        // A contact's strength as its side knows it: a surface ship's (identified: its class, full; else the stand-in times UnknownFactor);
        // a submarine's or an aircraft's nothing here (package A weighs surface fights; submarines are package D's, aircraft C's).
        public static double Strength(ContactPicture contact, BattlePicture picture, Doctrine doctrine)
        {
            if (contact.Kind != TrackKind.Surface)
                return 0;
            return contact.Identified && contact.Rating is AutoResolve.Rating known ? Strength(known) : Strength(picture.UnknownSurface.Rating) * doctrine.UnknownFactor;
        }

        // How far a contact reaches ships, as its side knows it: its class's (identified), else at least the stand-in's.
        public static double Reach(ContactPicture contact, BattlePicture picture) =>
            contact.Kind != TrackKind.Surface ? 0 : contact.Identified ? contact.ReachNm : Math.Max(contact.ReachNm, picture.UnknownSurface.ReachNm);

        // How far its group reaches ships with what it has left: its weapons able to fire at a ship with rounds aboard, its carriers'
        // aircraft. `missilesOnly`: its anti-ship missiles alone.
        public static double Reach(GroupPicture group, bool missilesOnly = false) =>
            group.Units.SelectMany(u => u.Weapons.Where(w => w.Rounds > 0 && w.AtShips && (!missilesOnly || w.Kind == WeaponKind.AntiShip)).Select(w => w.RangeNm)
                    .Concat(missilesOnly ? Enumerable.Empty<double>() : new[] { u.AirStrikeNm }))
                .DefaultIfEmpty(0).Max();

        // The share of its anti-ship missiles it has left (null: it came in with none).
        public static double? MissilesLeft(GroupPicture group)
        {
            int full = group.Units.Sum(u => u.Weapons.Where(w => w.Kind == WeaponKind.AntiShip).Sum(w => w.Full));
            return full <= 0 ? (double?)null : group.Units.Sum(u => u.Weapons.Where(w => w.Kind == WeaponKind.AntiShip).Sum(w => Math.Min(w.Rounds, w.Full))) / (double)full;
        }

        // The contacts a commander may weigh and go for: surface ships its side has classified (hostile, its side known), seen within the
        // doctrine's StaleMinutes.
        public static IEnumerable<ContactPicture> Targets(BattlePicture picture, Doctrine doctrine) =>
            picture.Contacts.Where(c => c.Kind == TrackKind.Surface && c.Classified && c.AgeMinutes <= doctrine.StaleMinutes);

        // ((Package E: Soviet inference) Whether an unidentified ship is the centre of a formation its side has
        // classified: at least FormationScreen other ships it has classified within FormationNm of it, none of them an identified carrier,
        // and it the nearest of them all to their middle, within FormationCentreNm of it (a carrier sails in the middle of its screen).
        // Its side's own tracks only (picture.Contacts).
        public const double FormationNm = 12, FormationCentreNm = 4;
        public const int FormationScreen = 2;

        public static bool AtFormationCentre(BattlePicture picture, Doctrine doctrine, ContactPicture contact)
        {
            if (contact.Identified || contact.Kind != TrackKind.Surface || !contact.Classified || contact.AgeMinutes > doctrine.StaleMinutes + 1e-9)
                return false;
            List<ContactPicture> formation = Targets(picture, doctrine).Where(c => c.Key != contact.Key && GeoPoint.DistanceNm(c.Position, contact.Position) <= FormationNm).ToList();
            if (formation.Count < FormationScreen || formation.Any(c => c.Identified && c.Role == ContactRole.Carrier))
                return false;
            formation.Add(contact);
            var middle = new GeoPoint(formation.Average(c => c.Position.Lat), formation.Average(c => c.Position.Lon));
            double own = GeoPoint.DistanceNm(contact.Position, middle);
            return own <= FormationCentreNm && formation.All(c => c == contact || GeoPoint.DistanceNm(c.Position, middle) >= own - 1e-9);
        }

        // ((Package E: "kill the archer") Whether a ship its side has identified shadows one of its groups: a warship
        // (not a carrier, a landing ship nor a merchant), alone (no other ship it holds within ClusterNm), its track live within
        // ShadowerLiveMinutes, within ShadowerNm of the group and steaming within ShadowerCourseDeg of its course: the tattletale that
        // targets it for the enemy's missiles.
        public const double ShadowerNm = 60, ShadowerCourseDeg = 45, ShadowerLiveMinutes = 5;

        public static bool Shadowing(BattlePicture picture, Doctrine doctrine, ContactPicture contact)
        {
            if (!contact.Identified || contact.Kind != TrackKind.Surface || contact.Role != ContactRole.Combatant || contact.AgeMinutes > ShadowerLiveMinutes + 1e-9
                || !(contact.CourseDeg is double course) || !(contact.SpeedKn is double kn) || kn < 3)
                return false;
            if (Targets(picture, doctrine).Any(c => c.Key != contact.Key && GeoPoint.DistanceNm(c.Position, contact.Position) <= ClusterNm))
                return false;
            double Off(double a, double b) => Math.Abs(((a - b) % 360 + 540) % 360 - 180);
            return picture.Groups.Where(g => g.Units.Count > 0).Any(g => GeoPoint.DistanceNm(g.Position, contact.Position) <= ShadowerNm
                                                                         && g.Leader.SpeedKn >= 3 && Off(g.Leader.CourseDeg, course) <= ShadowerCourseDeg);
        }

        // The force round `target`: the targets within ClusterNm of it (itself first).
        public static List<ContactPicture> Cluster(BattlePicture picture, Doctrine doctrine, ContactPicture target) =>
            new[] { target }.Concat(Targets(picture, doctrine).Where(c => c != target && GeoPoint.DistanceNm(c.Position, target.Position) <= ClusterNm)).ToList();

        // The targets that can reach `group` where it is (within their reach and the doctrine's StandOffMarginNm).
        public static List<ContactPicture> Threats(BattlePicture picture, Doctrine doctrine, GroupPicture group) =>
            Targets(picture, doctrine).Where(c => GeoPoint.DistanceNm(c.Position, group.Position) <= Reach(c, picture) + doctrine.StandOffMarginNm).ToList();

        // (0.23 rule, kept until package D: "blockade and hunt groups charge what they detect", our ships or submarines: BattleOrders.
        // ChargeTarget) The submarines its side has classified, seen within StaleMinutes, that a charging group goes for as the classic
        // charge did (within BattleOrders.ChargeReachNm of where it holds: BattleCommander), without odds: package A doesn't weigh them.
        public static IEnumerable<ContactPicture> Submarines(BattlePicture picture, Doctrine doctrine) =>
            picture.Contacts.Where(c => c.Kind == TrackKind.Submarine && c.Classified && c.AgeMinutes <= doctrine.StaleMinutes);

        // Its group's strength with its side's other fighting groups within SupportNm (not a group with no business fighting,
        // BattleIntent.Withdraw, but a convoy, nor one leaving).
        // ((Package H, the side plan) And its partners in the side's plan (`partner`: its main effort or the groups supporting it, its pair's
        // other group: SidePlan.Together) within the doctrine's SupportRoleNm: they close together.)
        // ((Package H) And `coming`, at any distance: a main effort's supports already closing on its target, SidePlan.Coming.)
        // ((Package L2) A landing's and a convoy's escorts count within SupportNm too (their landing ships and merchants next to nothing): they
        // fight what comes at them, and their charges are what the groups round them stand for; never one leaving or turned home.)
        // ((Allied battle AI, package 2) And its friends: the surface groups of its own campaign side under
        // another commander (BattlePicture.Friends: for the allied commander, the player's own groups) with a ship afloat within SupportNm,
        // as its side's own other groups there: an allied frigate beside the player's carrier group weighs the fight with that group on
        // its side. Not their submarines (no surface group counts one), and none of the roles (partner, coming): a friend is in no side
        // plan of this commander's. An enemy side has no friends: nothing added.)
        public static double Ours(BattlePicture picture, Doctrine doctrine, GroupPicture group, Func<GroupPicture, bool> leaving = null, Func<GroupPicture, bool> partner = null,
            Func<GroupPicture, bool> coming = null) =>
            Strength(group) + picture.Groups.Where(g => g != group && (g.Intent != BattleIntent.Withdraw || g.Convoy) && g.Units.Count > 0
                                                         && !(leaving?.Invoke(g) ?? false)
                                                         && (GeoPoint.DistanceNm(g.Position, group.Position) is double nm
                                                             && (nm <= doctrine.SupportNm || nm <= doctrine.SupportRoleNm && (partner?.Invoke(g) ?? false)
                                                                 || (coming?.Invoke(g) ?? false)))).Sum(Strength)
            + Friends(picture, doctrine, group);

        // ((Allied battle AI, package 2) What its friends in reach add to a group's side of a fight (Ours); 0 with none.)
        // (Not a friend that is opening the range from the enemy (Opening): its own groups that are leaving are
        // left out of its odds (`leaving`, above), and a friend sailing away from the fight is no more support than they are.)
        // ((Allied battle AI, package 3) Nor any for a group the player asked to hold back or to withdraw
        // (GroupPicture.FriendsApart, AllyRequests.Apply): asking it out of the fight, he is no support it may count on.)
        public static double Friends(BattlePicture picture, Doctrine doctrine, GroupPicture group) =>
            picture.Friends.Count == 0 || group.FriendsApart ? 0
                : picture.Friends.Where(f => !f.Submarine && f.Units.Count > 0 && GeoPoint.DistanceNm(f.Position, group.Position) <= doctrine.SupportNm
                                             && !Opening(picture, doctrine, f)).Sum(f => f.Strength);

        // (A friend's group opening the range: under way (OpeningKn or more) on a course more than OpeningDeg off the
        // bearing from it to the nearest of the enemy's ships its side holds (Targets). A commander knows nothing of a friend's orders,
        // only what it does: its leader's course and speed as read. With no enemy ship held, or the friend stopped: not opening.)
        public const double OpeningDeg = 90, OpeningKn = 3;

        public static bool Opening(BattlePicture picture, Doctrine doctrine, FriendPicture friend)
        {
            UnitPicture leader = friend.Units.FirstOrDefault();
            if (leader == null || leader.SpeedKn < OpeningKn)
                return false;
            ContactPicture nearest = Targets(picture, doctrine).OrderBy(c => GeoPoint.DistanceNm(c.Position, leader.Position)).ThenBy(c => c.Key, StringComparer.Ordinal).FirstOrDefault();
            if (nearest == null)
                return false;
            double off = Math.Abs(((leader.CourseDeg - GeoPoint.BearingDeg(leader.Position, nearest.Position)) % 360 + 540) % 360 - 180);
            return off > OpeningDeg + 1e-9;
        }

        // A weighing of a fight: its strength, the enemy's (`against`), their ratio, the farthest the enemy's reach.
        public readonly struct Weighed
        {
            public readonly double Ours, Theirs, TheirReachNm;
            public readonly int Contacts, Identified;

            public Weighed(double ours, double theirs, double theirReachNm, int contacts, int identified)
            {
                Ours = ours;
                Theirs = theirs;
                TheirReachNm = theirReachNm;
                Contacts = contacts;
                Identified = identified;
            }

            public double Odds => Ours / Math.Max(LeastStrength, Theirs);
        }

        // The odds of `group` against `against` (each contact once).
        public static Weighed Odds(BattlePicture picture, Doctrine doctrine, GroupPicture group, IEnumerable<ContactPicture> against, Func<GroupPicture, bool> leaving = null,
            Func<GroupPicture, bool> partner = null, Func<GroupPicture, bool> coming = null)
        {
            List<ContactPicture> them = against.Distinct().ToList();
            return new Weighed(Ours(picture, doctrine, group, leaving, partner, coming), them.Sum(c => Strength(c, picture, doctrine)),
                               them.Select(c => Reach(c, picture)).DefaultIfEmpty(0).Max(), them.Count, them.Count(c => c.Identified));
        }
    }
}
