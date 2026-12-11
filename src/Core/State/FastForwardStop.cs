namespace DynamicCampaignMod.Core.State
{
    // (Rework E2) Why a fast-forward stops (Sim/FastForward). The player's switches (Sim/FastForwardStops, the Options panel's
    // "Fast-forward stops"): ON by default an important battle, an Admiralty offer or phase and (rework H4) one of our bases threatened by
    // the front; OFF by default our base attacked, a raid inbound, any contact, a convoy or lane attacked, a group idle or low on fuel or
    // ammunition, a delivery arrived and (rework H4) a front moving (a key city taken, a front opened, won or lost). Always (no switch):
    // a war-will threshold, an enemy peace offer, a base lost, our landing ashore or beaten, a group out of fuel; and the run's own ends (its date, its
    // operation, the war decided, something the clock waits for, STOP, a failure).
    internal enum FastForwardStop
    {
        None,
        // Switches, on by default.
        ImportantBattle,
        AdmiraltyOffer,
        AdmiraltyPhase,
        // Switches, off by default.
        BaseAttacked,
        RaidInbound,
        AnyContact,
        ConvoyAttacked,
        LaneAttacked,
        GroupIdle,
        LowFuel,
        LowAmmo,
        DeliveryArrived,
        // (Rework H4) Switches: a front moves (a key city taken, a front opened, won or lost; off by default), a base of ours threatened by
        // the line (on by default).
        FrontMoved,
        BaseThreatened,
        // (Rework F1: a 'needs orders' fast-forward stop when a commander's mission is done or impossible, on by default) A switch,
        // on by default.
        CommanderNeedsOrders,
        // Always.
        WarWillThreshold,
        PeaceOffer,
        BaseLost,
        LandingAshore,
        LandingBeaten,
        // ((Rework M1e: an award pops up and pauses, a fast-forward stop) Always: the player's commander decorated.)
        Award,
        // ((Rework M1b) Always: a promotion's offer of posts, or a relief of command.)
        Career,
        // (Always: a group of ours out of fuel, limping at 5 kn (Logistics.Burn), apart from the switch's low
        // fuel warnings.)
        OutOfFuel,
        // ((Rework P7, package D: it always stops a fast-forward, no new tick box) Always: an enemy
        // warning, a peak's or a landing's graded report (Intel/IntelWarnings); a port's "landing imminent" is filed as BaseThreatened instead, one
        // stop per message, and still always stops (Sim/FastForward.Look). Not save data (SideMessage.Stop is not saved), no Options row.)
        IntelWarning,
        // The run's own ends.
        DateReached,
        OperationReady,
        WarDecided,
        ClockHeld,
        Player,
        Failed,
    }
}
