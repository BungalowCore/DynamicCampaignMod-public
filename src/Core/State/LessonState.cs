using System;
using System.Collections.Generic;

namespace DynamicCampaignMod.Core.State
{
    // ((Tutorial lessons: the card "A", locked by default, no skip) Where the tutorial's lessons stand
    // (CampaignState.Lesson; Sim/Lessons runs them from campaign.json's "lessons"), saved with the campaign as every field of the mod's types is:
    // - the lesson (Step, from 1; one past the last: the last page, waiting for "Free play"), when it began and when the lessons began;
    // - Finished: "Free play" pressed (Lessons.Finish lifted the enemy's hold): nothing locked from then on;
    // - Hidden: the card folded to its one line (kept per save, the panel's Hide and Show);
    // - what only the UI can see, noted (Lessons.Note): the opening SITREP read, and this lesson's notes (a speed picked, the clock paused
    //   after it ran, a window opened, a unit selected, DEPLOY pressed);
    // - this lesson's ticks done (they never untick), and the parts it and the lesson before it skipped for a unit lost (the card shows both:
    //   a lesson whose unit was lost ends at once, its sentence read on the next card);
    // - the ids of the units the lessons name, by their campaign.json key (a renamed group stays the one named);
    // - the scripted enemy pair (its group's id, when it was placed, whether it was let go, whether it was reported instead of found) and the
    //   contact it was met in (EngagementId);
    // - the reports written before this lesson began (a later lesson counts its own: lesson 7's strike);
    // - each finished lesson's ending ("planeLost", "fought", "avoided", "gone"), by lesson id, and the last one's for the next card;
    // - lesson 7's insertion order, the card's asides now (their keys, ","), the aircraft lesson 9's squadron had as it began;
    // - lesson 12's air support order, lesson 13's cheapest ship and the points it released.
    internal sealed class LessonState
    {
        public int Step = 1;
        public DateTime Started, StepStartedAt;
        public bool Finished;
        public bool Hidden;
        public bool SitrepRead;
        public readonly HashSet<string> Noted = new HashSet<string>(StringComparer.Ordinal);
        public readonly List<int> Ticked = new List<int>();
        public readonly List<string> Skipped = new List<string>(), SkippedBefore = new List<string>();
        public readonly Dictionary<string, int> Ids = new Dictionary<string, int>(StringComparer.Ordinal);
        public int ScriptedGroup;
        public DateTime ScriptedAt;
        public bool ScriptedReleased, Reported;
        public int EngagementId;
        public int ReportsAtStart;
        public readonly Dictionary<string, string> Endings = new Dictionary<string, string>(StringComparer.Ordinal);
        public string LastLesson, LastEnding;
        // ((Lessons 7 to 10) Lesson 7's insertion order (its id once raised; why not, when the Admiralty refused it), the aside the card
        // adds now (LessonDefinition.asides' key, null: none), and the aircraft of the squadron the lesson launches as it began (lesson 9: lost or
        // back).
        public int InsertionOrder;
        public string InsertionRefused, Aside;
        public int AircraftAtStart;
        // ((Lessons 11 to 14) Lesson 12's air support order (its id once under way; why not, when the Admiralty could not raise it);
        // lesson 13's ship: the cheapest class the Shipyard offered him as it began, its price, the points the lesson released to reach it (0:
        // none), and whether it was looked up (once).
        public int AirSupportOrder;
        public string AirSupportRefused, YardClass;
        public int YardPrice, Released;
        public bool YardRead;

        // (Sim/Lessons.Allows) What the lessons up to this one open, made once a lesson (not saved).
        [NonSerialized] internal HashSet<string> Opened;
        [NonSerialized] internal int OpenedStep;
    }
}
