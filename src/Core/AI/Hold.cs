using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

namespace DynamicCampaignMod.Core.AI
{
    // ((Rework P8, package H: the tutorial is scripted, then a gentle game master, with a test switch; P8 builds ONLY the hold and its
    // lift) The enemy's hold in a
    // campaign whose campaign.json says "ai": { "hold": true } (the Black Sea tutorial). One saved state, CampaignState.Hold:
    // - None: no hold. Every other campaign, and an older tutorial save (from before P8: "gameMaster": false then), which plays on exactly as
    //   before: no game master (Cast.GameMasterSide reads the hold) and nothing held.
    // - Held: a new tutorial game from its start (StateFactory). Each side the player does not command attacks nothing and still defends:
    //   its commander's round is the held round (Commander.HeldRound: no attacking order of any kind, its groups at sea sent home and kept
    //   there; its fields' interceptions, its fighter patrols over its own bases and over its struck depots go on; none of the passes that
    //   send at him runs, so its gate, Commander.Paced, is never asked); its fields send no aircraft into his battles
    //   (Battles.EnemySorties; a base he lands on still sends all it has, Battles.DefenceSorties); the land fronts it opened stand still,
    //   both sides' divisions there holding, no reinforcement, territorial or transfer for them (LandBattle's held fronts); the game master
    //   does not run (no cast, rhythm, counters, surprise submarine, landings). Its batteries and its ships in port fight as ever.
    //   ((Tutorial lessons: grounded until Free play) While the lessons run (Sim/Lessons) more is held on top: none of
    //   its aircraft flies at all, its interceptions and fighter patrols included (Sim/Lessons.Grounds), and a front the player's own landing
    //   opens stands still too (HoldsFront), until the lessons end.
    // - Lifted: the lessons' last page, "Free play" (Sim/Lessons.Finish), or F7's row "Lift the enemy's hold" (Lift); nothing automatic (no
    //   automatic wake-up of any kind; the player's own button is none): the fronts the hold kept closed open now with their surprise (FrontState's OpenedAt now, LandBattle.Surprise: the opening week whole), and the game master
    //   takes over at the side's next plan, on Easy (Rhythm.Of), its first peak no sooner than FirstPeakDay after the takeover (Rhythm.NextPeak).
    //   The tutorial has no landing list and the game master's landings stay off in it (EnemyLandings.Plan).
    // Nothing of it is rolled; nothing runs per step but these few tests.
    internal static class Hold
    {
        // The campaign's data asks for the hold (the tutorial's "ai": { "hold": true }).
        public static bool InData(CampaignState state) => state?.Definition?.ai?.hold == true;

        // The hold is on now (a new tutorial game not yet lifted).
        public static bool On(CampaignState state) => state != null && state.Hold == EnemyHold.Held && InData(state);

        // `sideId` is held now: a side the player does not command while the hold is on.
        public static bool Holds(CampaignState state, string sideId) => sideId != null && On(state) && !state.IsPlayerSide(sideId);

        // The hold was lifted: the game master runs, on Easy.
        public static bool Lifted(CampaignState state) => state != null && state.Hold == EnemyHold.Lifted && InData(state);

        // A land front the hold keeps closed: not won, opened by a held side (a region's start front has its opener from the campaign's
        // start, LandFronts.Start, before its first hour marks it open). ((Tutorial lessons: a front that a
        // landing of the player's opens during the lessons stands still until the lessons end) While the lessons run, his own too; Lift, called
        // by Sim/Lessons.Finish while they still run, opens it with the others.)
        public static bool HoldsFront(CampaignState state, LandFrontState front) =>
            front != null && front.WonBy == null && front.Opener != null && (Holds(state, front.Opener) || On(state) && Lessons.Running(state));

        // The new game's hold (StateFactory): Held where the data asks for it.
        public static EnemyHold AtStart(Data.CampaignDefinition definition) => definition?.ai?.hold == true ? EnemyHold.Held : EnemyHold.None;

        // ((The lessons' "Free play", Sim/Lessons.Finish; F7's row) The lift: the fronts the hold kept closed opened now with their surprise (`fronts`: the land war, null without one), the hold
        // Lifted, each held side's plan due at the next step (its takeover then: Cast.Run). What it did, or why not, for F7's log.
        public static string Lift(CampaignState state, LandFronts fronts)
        {
            if (state == null || !InData(state))
                return "Only the tutorial holds the enemy: nothing to lift in this campaign.";
            if (state.Hold == EnemyHold.Lifted)
                return "The enemy's hold is already lifted: the game master runs for it on Easy.";
            if (state.Hold != EnemyHold.Held)
                return "This game was started before the hold existed: it plays on without one.";
            var opened = new List<string>();
            foreach (LandFrontState front in state.Fronts.Fronts.Where(f => HoldsFront(state, f)).OrderBy(f => f.Id, StringComparer.Ordinal).ToList())
            {
                front.OpenedAt = state.Now;
                fronts?.Battle?.Surprise(front.Id, front.Opener);
                opened.Add(fronts?.FrontName(front.Id) ?? front.Id);
            }
            state.Hold = EnemyHold.Lifted;
            foreach (string side in state.Definition.sides.Select(s => s.id).Where(s => !state.IsPlayerSide(s)))
                if (state.AiSides.TryGetValue(side, out SideAiState ai))
                    ai.NextPlan = state.Now;
            return "The enemy's hold is lifted: the game master takes over at the next step, on Easy"
                   + (opened.Count > 0 ? $"; the fronts open now with their surprise: {string.Join(", ", opened)}." : "; no front was held.");
        }
    }
}
