using System;
using DynamicCampaignMod.Core.Geo;

namespace DynamicCampaignMod.Core.State
{
    // ((1.0.5, C2, package C's rule sheet, item 4: successes are told) What an allied commander on Automatic achieved, most
    // important first when several are told in one line (Sim/AlliedSuccesses.Rank).
    internal enum SuccessKind
    {
        // A lost base of the side's taken back by the fleet's own operation.
        Retake,
        // An operation of the fleet's finished (its own, or one he handed down).
        Operation,
        // An enemy landing on a base of the side's turned back.
        Landing,
        // Enemy ships sunk or damaged in a battle or an air strike.
        Sea,
        // A raider on one of the side's lanes sunk or driven off by the group hunting or covering it.
        Lane,
        // A raid on a base of the side's met: raiders shot down.
        Raid,
        // An enemy group driven off, nothing sunk or damaged.
        DroveOff,
        // A phase of the fleet's operation done.
        Phase,
    }

    // ((1.0.5, C2) One success, said or joined into the next line or told by a line of its own (a battle report he gets, C1's lines), kept
    // AlliedSuccesses.SuccessKeepDays for the Admiralty's Situation tab (C3). Every text is as his side knew the enemy when it happened (rule A1).
    internal sealed class AlliedSuccess
    {
        public DateTime At;
        // The fleet's node, its sector's (0: none, as for an operation held by the fleet itself), and the fleet's commander as named then.
        public int FleetId, SectorId;
        public string Commander;
        public SuccessKind Kind;
        // The line as it would be said alone ("7th Fleet North, East China Sea: the landing force off Sasebo turned back, 2 landing ships sunk."),
        // and its part after the fleet's name ("the landing force off Sasebo turned back, 2 landing ships sunk.").
        public string Text, What;
        // Enemy ships sunk and damaged in it, enemy aircraft shot down.
        public int Sunk, Damaged, Downed;
        // ((The cost is told too) Ships of its fleet's own sunk in the battle it came from; 0 in an older save.)
        public int Lost;
        // Where to show it on the map.
        public GeoPoint Where;
        // ToldElsewhere: an existing line or report told it (never said by this item). SaidAt: when the line that carried it was said (alone or
        // joined), default while it waits for the next line; for one told elsewhere, when it was recorded.
        public bool ToldElsewhere;
        public DateTime SaidAt;

        public bool Waiting => !ToldElsewhere && SaidAt == default;
    }

    // ((1.0.5, C2) Ships of a fleet's groups on Automatic lost in their commanders' battles (CommandBattles.Settle), for the tab's "sunk N, lost M"
    // over the same SuccessKeepDays.
    internal sealed class AlliedLoss
    {
        public DateTime At;
        public int FleetId, SectorId, Ships;
    }
}
