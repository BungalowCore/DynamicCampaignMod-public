using System.Collections.Generic;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

namespace DynamicCampaignMod.UI.Map
{
    // ((1.0.4 contact rings, S5) The words a group's contact ring is shown with, in one place: its
    // MISSION panel row (UI/Mission, OrdersMenu's "ring:" entries) and the map layer "Contact ring" (ContactRingLayer). Pure, from what
    // Battles.RingOf says of the group now.
    internal static class ContactRingTexts
    {
        public static readonly ContactRing[] Settings = { ContactRing.Far, ContactRing.Medium, ContactRing.Close };

        // A setting's distance for the waters the group is in (the row's three, before what shrinks it): her row's (a carrier with none up:
        // the surface row's, what is in force).
        public static double Nm(Battles.RingNow ring, ContactRing setting) =>
            setting == ContactRing.Far ? ring.FarNm : setting == ContactRing.Medium ? ring.MediumNm : ring.CloseNm;

        // A choice of the MISSION row: "Far 110 nm", "Medium 80 nm", "Close 50 nm": the distance in force for the row and the waters it is in.
        // ((1.0.4: a carrier group showed "Far 130 nm" while its ring was 70, since a carrier group does not use the same
        // distances as a normal ship group) A carrier group with none of her aircraft up shows the surface
        // distances she uses, as any ship group in those waters; her carrier row only while an aircraft of hers is up. The grey line says the
        // other set.)
        public static string Choice(Battles.RingNow ring, ContactRing setting) => $"{setting} {Nm(ring, setting):0} nm";

        // What makes its ring smaller than its choice shows: the factors (Battles.RingNow.Shrunk) when they shrink it under its setting's
        // distance (the floor at Close can leave it whole: then they are not said). Empty: none. ((1.0.4) A carrier's "no aircraft up" is no
        // longer among them: her choices show what is in force without one.)
        public static List<string> Why(Battles.RingNow ring)
        {
            var why = new List<string>();
            if (ring.Setting is ContactRing setting && ring.Shrunk.Count > 0 && ring.Nm < Nm(ring, setting) - 0.5)
                why.AddRange(ring.Shrunk);
            return why;
        }

        // ((1.0.4) The tip on the row's label: why two groups show different distances.
        public static readonly string Tip = "How far off this group opens a fight, and how far round the fight everything is pulled in. The distances follow its waters: "
            + $"{ContactRings.CoastFar:0} / {ContactRings.CoastMedium:0} / {ContactRings.CoastClose:0} nm at a coast, "
            + $"{ContactRings.OpenFar:0} / {ContactRings.OpenMedium:0} / {ContactRings.OpenClose:0} in open sea, in between on the way out. "
            + "Night, heavy rain, fog and radars off shrink it.";

        public static bool Shrinks(Battles.RingNow ring) => Why(ring).Count > 0;

        // The amber line under the row: "Now 75 nm: night, heavy rain"; null when nothing shrinks it.
        public static string NowLine(Battles.RingNow ring)
        {
            List<string> why = Why(ring);
            return why.Count > 0 ? $"Now {ring.Nm:0} nm: {string.Join(", ", why)}" : null;
        }

        // The grey line beside it: a carrier group's other set of distances ("With an aircraft up: 130 / 100 / 70" while none of hers is up,
        // "With no aircraft up: 110 / 80 / 50" while one is: her surface figures for her waters), a submarine group's "Above 12 kn her ring
        // halves"; null for any other.
        public static string RefLine(Battles.RingNow ring) =>
            ring.Carrier && !ring.AircraftUp ? $"With an aircraft up: {ContactRings.CarrierFar:0} / {ContactRings.CarrierMedium:0} / {ContactRings.CarrierClose:0}"
            : ring.Carrier ? $"With no aircraft up: {ring.SurfaceFarNm:0} / {ring.SurfaceMediumNm:0} / {ring.SurfaceCloseNm:0}"
            : ring.Submarine ? "Above 12 kn her ring halves"
            : null;

        // The map layer's label at the ring's top: "Contact ring · Medium · 80 nm", shrunk "Contact ring · Far · 75 nm · night, heavy rain".
        public static string LayerLabel(Battles.RingNow ring)
        {
            string label = $"Contact ring · {ring.Setting} · {ring.Nm:0} nm";
            List<string> why = Why(ring);
            return why.Count > 0 ? $"{label} · {string.Join(", ", why)}" : label;
        }

        // (Whose ring the map layer draws: the selected task force of the player's side, still in the campaign, that he
        // commands (Career.Commands: an allied commander's group in Career has no CONTACT RING row and shows no ring); never an enemy's, never a
        // flight's. Asked by ContactRingLayer once a second, not each frame.)
        public static bool Shown(CampaignState state, Mover mover) =>
            mover is TaskForce group && group.SideId == state.PlayerSideId && ReferenceEquals(state.Mover(group.Id), group) && Career.Commands(state, group);
    }
}
