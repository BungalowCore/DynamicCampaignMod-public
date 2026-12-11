using System;
using System.Collections.Generic;
using System.Linq;

namespace DynamicCampaignMod.Core.State
{
    // (Rework D1) Each side's war will under the new rules (CampaignState.NewRules), 0 to
    // 400 ((F9) from 224 to 400 by campaign and side, the tutorial 60; 0 to 100, from 100, in an older save), and every change to it, written by Sim/WarWill alone. Saved with the campaign; an older save's is empty (it is classic).
    // The values are exact for both sides (both are shown exactly); what a side knows of why the other's moved is in each change
    // (WarWillChange.Known, SeenAs): the change list (D3) names only that.
    internal sealed class WarWillState
    {
        // The meter by side id; a side not in it is at the campaign's start value (WarWill.Of).
        public readonly Dictionary<string, double> Will = new Dictionary<string, double>();
        // ((F9) Each side's meter at the start, its top (Sim/WarWill.StartOf): from the campaign's "starts" when the
        // campaign was made. An older save's is empty: its meters started at 100 (the old scale, pressure at 50), and keep it.)
        public readonly Dictionary<string, double> Starts = new Dictionary<string, double>();
        // ((1.0.1: the top 1000, starts x2.5) The meters' top when the campaign was made (WarWillDefinition.Most: 1000). 0 in a
        // save from before: its top is the one it began on (Sim/WarWill.Scale: 400 with Starts kept, the old scale's 100 without), its pressure
        // and talks marks the campaign's scaled to it.)
        public double Top;
        // ((F6) The chart's hours: each side's meter at the end of each hour since the campaign's start (index 0: the
        // first hour's end), written by Sim/WarWill.Update; an older save's are filled from its change list once it loads.)
        public readonly Dictionary<string, List<double>> Hourly = new Dictionary<string, List<double>>();
        // Every change, oldest first (the last MaxChanges; how many went before them in Dropped).
        public readonly List<WarWillChange> Changes = new List<WarWillChange>();
        public const int MaxChanges = 4000;
        public int Dropped;
        // Each side's aircraft lost not yet counted in points (-1 per 10 aircraft: the remainder carries over).
        public readonly Dictionary<string, int> AircraftUncounted = new Dictionary<string, int>();
        // The convoys (their group's id) already counted lost: once each (-3, once).
        public readonly HashSet<int> ConvoysLost = new HashSet<int>();
        // War weariness: applied up to WearyThrough (by the clock, so a step run again after a failure never takes it twice), gathered
        // into one change a side a campaign day (WearyToday, by side; the day it is for, WearyDay).
        public DateTime WearyThrough, WearyDay;
        public readonly Dictionary<string, double> WearyToday = new Dictionary<string, double>();
        // The small changes not told yet (under WarWillDefinition.messageAt), by side, and since when: told together once they reach it.
        public readonly Dictionary<string, double> Untold = new Dictionary<string, double>();
        public readonly Dictionary<string, DateTime> UntoldSince = new Dictionary<string, DateTime>();
        // ((Rework D2, Sim/WarEnding) The thresholds: the sides told of reaching pressure (50), once each; the talks opened (25), once; the
        // peace offer standing, waiting for the player's answer (null: none); when the next may come (every offerEveryDays while the
        // talks hold) and the kind of the last made (another kind may come at once: the situation changed); offers made so far, their ids.)
        public readonly HashSet<string> PressureReached = new HashSet<string>();
        public bool TalksOpen;
        public PeaceOffer Offer;
        public DateTime NextOfferAt;
        public PeaceKind? LastOfferKind;
        public int OffersMade;
        // ((Rework D2) When the last offer was made: another kind comes switchHours after it at the soonest. Our own terms'
        // paper sent while they stand (one paper, no repeat: the D3 button offers them after), sent again only once they were lost and
        // come back.)
        public DateTime LastOfferAt;
        public bool OurTermsPapered;
        // ((Rework D2) A threshold reached or an offer made in this step: the game pauses whatever "Pause on alerts"
        // says (the plan's stop "a war-will threshold is crossed: always"; Game/Session/CampaignDriver), the frame ending on that step
        // (CampaignSim.Run). Not saved.)
        [NonSerialized] public bool PauseNow;

        public void Add(WarWillChange change)
        {
            Changes.Add(change);
            if (Changes.Count > MaxChanges)
            {
                Dropped += Changes.Count - MaxChanges;
                Changes.RemoveRange(0, Changes.Count - MaxChanges);
            }
        }
    }

    // (Rework D2) How the war ended (CampaignState.EndedBy): taking every objective (Sim/Victory: an older save's), a war will's collapse
    // to 0, terms offered and accepted, or an armistice.
    // ((Rework H3) Or overrun on land: the Central Front won by one side, or Japan completely invaded, Sim/Fronts/FrontOutcomes.)
    internal enum WarEndKind
    {
        Conquest,
        Collapse,
        Terms,
        Armistice,
        Overrun,
    }

    // (Rework D2) The war's result for a side (Sim/WarEnding.TierOf): the end paper's five tiers; None while the war goes on.
    internal enum WarTier
    {
        None,
        DecisiveVictory,
        MarginalVictory,
        Draw,
        MarginalDefeat,
        DecisiveDefeat,
    }

    // (Rework D2) The peace on offer once talks are open: terms the player's side may offer (it leads by termsLead or more), terms the enemy
    // offers (it leads), or an armistice (within termsLead).
    internal enum PeaceKind
    {
        OurTerms,
        TheirTerms,
        Armistice,
    }

    // (Rework D2) One offer, shown to the player as a paper (Sim/WarPapers.Offer) until answered (Sim/WarEnding.Accept, FightOn) or
    // withdrawn (the situation changed).
    internal sealed class PeaceOffer
    {
        public int Id;
        public PeaceKind Kind;
        public DateTime At;
        // The side proposing it: ours for our terms, the enemy's else.
        public string SideId;
    }

    // (Rework D1) What moved a side's war will (WarWillChange.Kind): the events of D1, and the hooks the later packages fill in
    // (fronts H, special forces J, event cards K, supply lanes N).
    internal enum WarWillCause
    {
        BaseLost,
        BaseRetaken,
        Losses,
        Convoy,
        Operation,
        Landing,
        Airliner,
        Weariness,
        Front,
        SpecialForces,
        EventCard,
        Lane,
        Test,
        // ((Rework SAR) A battle's search and rescue: crews saved, enemy crews captured, crews left in their rafts, a commander
        // captured (Sim/Rescues).)
        Rescue,
    }

    // One change of a side's war will: when, how much (negative: lost), what it stood at after, why as the side itself knows it (Cause), and
    // whether the other side knows of it (Known: an enemy loss our battle report listed, a base taken, a landing beaten off; not an aircraft
    // that ran dry far away, nor an operation of the enemy's staff), and as what (SeenAs: its reports' words when they differ, an
    // unidentified ship for a carrier it never identified; null: as Cause).
    internal sealed class WarWillChange
    {
        public DateTime When;
        public string SideId;
        public double Amount, After;
        public WarWillCause Kind;
        public string Cause;
        public bool Known;
        public string SeenAs;
        // The base it was about (a base lost or retaken; null for any other), for the Victory panel's bases by weight (D3).
        public string BaseId;
        // ((Rework Q3.2) A battle's or strike's losses (WarWill.Losses): its engagement's id (BattleReport.EngagementId), the report's WAR WILL;
        // 0 for any other change, and in an older save's.)
        public int Engagement;

        // What a side's change list says of it: its own changes as they are; the other side's as its reports have them, else unknown.
        public const string UnknownCause = "cause unknown (enemy reports)";

        public string CauseFor(string viewerSideId) => viewerSideId == SideId ? Cause : Known ? SeenAs ?? Cause : UnknownCause;
    }
}
