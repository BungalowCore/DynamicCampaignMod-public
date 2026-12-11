using System;
using System.Collections.Generic;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.State;

namespace DynamicCampaignMod.Core.Intel
{
    // How old a contact is, as the player reads it (Rework O3, contact aging made clear). One place for the age steps, their
    // fade and colour, the age badge and the dead-reckoning arrow, shared by the map's symbols and names (Game/Mirror/MapMirror,
    // ContactMarkers.MapLabel/Visibility, UI/Map/ConvoyLayer and LaneLayer through it), the arrows (UI/Map/ReckonLayer), the Intelligence
    // panel's Seen column (UI/Strategy/IntelViewModel) and the bottom bar's "Seen" field (UI/BottomBar):
    // - the steps: a ship's or a submarine's contact FRESH under 30 min since last seen, STALE 30 min to 2 h, OLD 2 h until it
    //   is forgotten (Detection.ForgetAfterHours, 12 h, as before); an air contact (shown Detection.GoneAirHours, 1 h) scaled alike: fresh under
    //   5 min, stale 5-20 min, old 20-60 min. Campaign time, by Contact.LastSeen only;
    // - the fade: its symbol and name at Opacity[step], 100 % / 65 % / 35 % (35 % for the old step; the
    //   game's group template draws the name with the symbol's own brush, MapMirror.Fade, and LabelFade fades names further by the zoom; before
    //   O3 the fade went down to 5 %);
    // - "in sight" (no badge, the fresh step whatever its kind): seen within InSightHours, a sweep's interval (CampaignSim.DetectEveryMinutes,
    //   4 min) plus the longest simulation step (CampaignSim.MaxStepSeconds, a sweep can come that late) and a small margin, so a group held at
    //   every sweep never shows an age nor dims (an aircraft's stale step starts at the later of its 5 min and this);
    // - the badge by its name: "12 min", "1 h 40", "6 h" (Badge), in display buckets (Bucket: a minute under 30 min, 5 min to the hour, 10 min to
    //   2 h, whole hours after), its strings made once per bucket and kept (BadgeText), so nothing is built while a bucket lasts;
    // - "UNCONFIRMED" once unseen UnconfirmedHours (2 h: where a ship's contact turns old; an air contact is gone from the map before): by its
    //   age alone, so a group sunk, in port, merged or simply out of sight reads the same (the true state is never leaked);
    //   decided on the badge's bucket, Unconfirmed(bucket), so a text kept per bucket can never miss the word);
    // - the dead-reckoning arrow (Reckoned): from the last-seen marker along the last tracked course, at the track's speed on the map (as
    //   ContactBriefing.Believed: real knots x Contact.MapFactor) times its age, capped at how far its kind could have gone (UncertaintyNm) and,
    //   for a ship, stopped at the coast (NavGrid.Reckon); none without a course, stopped, or in sight.
    // Next (NextChange): when any of it next changes (the next bucket edge, every step edge and the lapse being bucket edges, or the in-sight
    // edge before it), so the map checks one number a frame and does nothing until then (the performance rule).
    internal enum AgeStep
    {
        Fresh,
        Stale,
        Old,
    }

    internal static class ContactAge
    {
        // The steps' edges, hours since last seen: a ship's or a submarine's, and an aircraft's.
        public const double ShipStaleHours = 0.5, ShipOldHours = 2;
        public const double AirStaleHours = 5 / 60.0, AirOldHours = 20 / 60.0;
        // Unseen this long: "UNCONFIRMED" (decided on the bucket: UnconfirmedMinutes, a bucket edge).
        public const double UnconfirmedHours = 2;
        public const int UnconfirmedMinutes = 120;
        // (Seen this recently: in sight (no badge, fresh). A sweep's interval plus the longest step a sweep may come late by,
        // and a quarter minute's margin: 5.25 min.)
        public const double InSightMarginMinutes = 0.25;
        public const double InSightHours = (Sim.CampaignSim.DetectEveryMinutes + Sim.CampaignSim.MaxStepSeconds / 60 + InSightMarginMinutes) / 60;
        public const string UnconfirmedText = "UNCONFIRMED";

        // The symbol's opacity by step: 100 % / 65 % / 35 %.
        private static readonly double[] Opacities = { 1, 0.65, 0.35 };
        // The step's colour (ARGB) for the panel's Seen column and the bottom bar: fresh the panel's "in sight" green, stale its amber (both as
        // before O3), old a dull red (unconfirmed).
        private static readonly uint[] Colours = { 0xFF8FD18F, 0xFFE8A060, 0xFFC8705C };

        public static double StaleHours(ContactKind kind) => kind == ContactKind.Air ? AirStaleHours : ShipStaleHours;

        public static double OldHours(ContactKind kind) => kind == ContactKind.Air ? AirOldHours : ShipOldHours;

        public static double Hours(Contact contact, DateTime now) => Math.Max(0, (now - contact.LastSeen).TotalHours);

        // (In sight is fresh whatever the kind: an air contact held at every sweep never dims between them.)
        public static AgeStep StepOf(ContactKind kind, double hours) =>
            hours < StaleHours(kind) || hours < InSightHours ? AgeStep.Fresh : hours < OldHours(kind) ? AgeStep.Stale : AgeStep.Old;

        public static AgeStep StepOf(Contact contact, DateTime now) => StepOf(contact.Kind, Hours(contact, now));

        public static double Opacity(AgeStep step) => Opacities[(int)step];

        public static uint Colour(AgeStep step) => Colours[(int)step];

        public static bool InSight(Contact contact, DateTime now) => Hours(contact, now) < InSightHours;

        public static bool Unconfirmed(int bucket) => bucket >= UnconfirmedMinutes;

        public static bool Unconfirmed(Contact contact, DateTime now) => Unconfirmed(Bucket(Hours(contact, now)));

        // The badge's bucket, in whole minutes since last seen (Badge): to the minute under 30 min (the fresh step: "12 min"), to 5 min under the
        // hour, to 10 min under 2 h ("1 h 40"), to the hour after ("6 h").
        public static int Bucket(double hours)
        {
            int minutes = (int)Math.Floor(Math.Max(0, hours) * 60 + 1e-6);
            return minutes < 30 ? minutes : minutes < 60 ? minutes / 5 * 5 : minutes < 120 ? minutes / 10 * 10 : minutes / 60 * 60;
        }

        // The next bucket's first minute after `bucket`.
        public static int NextBucket(int bucket) => bucket < 30 ? bucket + 1 : bucket < 60 ? bucket + 5 : bucket < 120 ? bucket + 10 : bucket + 60;

        // "12 min", "1 h 40", "1 h", "6 h" for a bucket; made once a bucket (kept: a few dozen strings for the 12 h a contact lives).
        private static readonly Dictionary<int, string> BadgeText = new Dictionary<int, string>();

        public static string Badge(int bucket)
        {
            if (BadgeText.TryGetValue(bucket, out string text))
                return text;
            int h = bucket / 60, m = bucket % 60;
            text = h == 0 ? $"{m} min" : m == 0 ? $"{h} h" : $"{h} h {m:00}";
            BadgeText[bucket] = text;
            return text;
        }

        public static string Badge(Contact contact, DateTime now) => Badge(Bucket(Hours(contact, now)));

        // When what is shown of `contact` next changes (its badge, step, in-sight state, lapse): the next bucket edge, or the in-sight edge
        // while in sight (it falls between two).
        public static DateTime NextChange(Contact contact, DateTime now)
        {
            double hours = Hours(contact, now);
            DateTime bucketEdge = contact.LastSeen.AddMinutes(NextBucket(Bucket(hours)));
            DateTime sightEdge = contact.LastSeen.AddHours(InSightHours);
            return hours < InSightHours && sightEdge < bucketEdge ? sightEdge : bucketEdge;
        }

        // "in sight", "12 min ago", "6 h ago · UNCONFIRMED": the Intelligence panel's Seen column and the bottom bar (with the step's colour).
        // ((Kept per bucket: the panel and the bar ask at each refresh.)
        private static readonly Dictionary<int, string> AgoText = new Dictionary<int, string>();

        public static string SeenText(Contact contact, DateTime now)
        {
            double hours = Hours(contact, now);
            if (hours < InSightHours)
                return "in sight";
            int bucket = Bucket(hours);
            if (AgoText.TryGetValue(bucket, out string text))
                return text;
            text = $"{Badge(bucket)} ago" + (Unconfirmed(bucket) ? $" · {UnconfirmedText}" : "");
            AgoText[bucket] = text;
            return text;
        }

        // Its colour there: fresh while in sight, else by step.
        public static uint SeenColour(Contact contact, DateTime now) => Colour(StepOf(contact, now));

        // (The dead-reckoning hint is an arrow only.) Where its last track would have it now (`to`), from where it was last
        // seen (Contact.Position): along CourseDeg at SpeedKnots x Contact.MapFactor for its age (ContactBriefing.Believed's run), capped at
        // its kind's reach in that time (Contact.UncertaintyNm) and, for a ship or a submarine, stopped at the coast (NavGrid.Reckon, when
        // given: the theatre's 2 nm steps; an aircraft flies over land). False: no arrow (no course, stopped, in sight, or under ArrowMinNm).
        public const double ArrowMinNm = 1;

        public static bool Reckoned(Contact contact, DateTime now, NavGrid nav, out GeoPoint to)
        {
            to = contact.Position;
            double hours = Hours(contact, now);
            if (!(contact.CourseDeg is double course) || contact.Stopped || contact.SpeedKnots <= 0 || hours < InSightHours)
                return false;
            double run = Math.Min(contact.SpeedKnots * Contact.MapFactor(contact.Kind) * hours, contact.UncertaintyNm(now));
            if (run < ArrowMinNm)
                return false;
            to = contact.Kind != ContactKind.Air && nav != null ? nav.Reckon(contact.Position, course, run) : GeoPoint.Offset(contact.Position, course, run);
            return GeoPoint.DistanceNm(contact.Position, to) >= ArrowMinNm;
        }
    }
}
