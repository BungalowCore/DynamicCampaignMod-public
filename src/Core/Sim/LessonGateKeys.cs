using System.Collections.Generic;
using System.Linq;

namespace DynamicCampaignMod.Core.Sim
{
    // ((Campaign editor 1.1, P2a, inventory N3) The keys the lessons' lock is asked for (a step's "opens" names them), moved here from
    // UI/Lessons/LessonGates, which still asks them by these very constants: the editor's host compiles Core only, and serves the list
    // (GET /api/vocab) so that the page offers and checks the keys the screen really asks, with no copy of its own. A list, no rule: what
    // each key locks stays LessonGates' and Lessons.Allows'.
    internal static class LessonGateKeys
    {
        public const string FastForward = "clock.fastforward", Mission = "bar.mission", Forces = "bar.forces", Weather = "bar.weather",
            Tools = "panel.tools", Intel = "panel.intel", Career = "panel.career",
            Course = "order:course", Waypoint = "map.waypoint", YardOrder = "yard.order", Refit = "yard.refit", Defence = "yard.defence";

        // The strip's panels the lessons lock (StrategyViewModel's names). (The Guide and Messages never locked: Lessons.NeverLocked.)
        public static readonly string[] Panels = { "economy", "fleet", "admiralty", "shipyard", "victory", "convoys", "fronts" };

        public const string Fly = "order:fly", Rtb = "order:rtb", LandAt = "order:landat", AdmiraltyCommand = "admiralty.command", AdmiraltyPlan = "admiralty.plan";
        public const string Escort = "logistics.escort", Tonnage = "logistics.tonnage", Airlift = "logistics.airlift";
        public const string Terms = "war.terms";

        // The Shipyard's ORDER by the tab of the class picked ("yard.order:ships").
        public static readonly string[] YardTabs = { "ships", "aircraft", "amphibious" };

        public static string YardOrderOf(bool aircraft, bool amphibious) => YardOrder + ":" + (aircraft ? YardTabs[1] : amphibious ? YardTabs[2] : YardTabs[0]);

        public static string Panel(string name) => PanelPrefix + name;

        // The keys that take what they are for after them: a base's id (AIR OPS there, its orders), a group's or squadron's (its sortie, its
        // orders, AIR OPS' buttons), a type and loadout ("loadout:<type>:<name>"), an order menu entry's key ("order:<key>"). A step names its
        // own groups and squadrons by "{key}" (LessonsDefinition).
        public const string PanelPrefix = "panel.", AirOpsPrefix = "airops:", SortiePrefix = "sortie:", GroupPrefix = "group:", SquadronPrefix = "squadron:",
            LaunchPrefix = "launch:", ReadyPrefix = "ready:", AlertPrefix = "alert:", RebasePrefix = "rebase:", FrontSupportPrefix = "frontsupport:",
            LoadoutPrefix = "loadout:", OrderPrefix = "order:";
        public static readonly string[] Prefixes =
        {
            AirOpsPrefix, Lessons.BaseOrders + ":", SortiePrefix, GroupPrefix, SquadronPrefix, LaunchPrefix, ReadyPrefix, AlertPrefix, RebasePrefix,
            FrontSupportPrefix, LoadoutPrefix, OrderPrefix,
        };

        // ((P2a) "clock" left out: Lessons names it (WhatOf, "The clock") and the tutorial's second lesson opens it, but no screen
        // asks it (UI/Lessons/LessonGates.Keys lists it not), so the page must not offer it as a key that locks anything.)

        // Every key asked by its name alone, the panels' and the Shipyard tabs' included.
        public static IEnumerable<string> Fixed() =>
            new[] { FastForward, Mission, Forces, Weather, Tools, Intel, Career, Course, Waypoint, YardOrder, Refit, Defence, Fly, Rtb, LandAt, AdmiraltyCommand,
                    AdmiraltyPlan, Escort, Tonnage, Airlift, Terms }
                .Concat(YardTabs.Select(t => YardOrder + ":" + t))
                .Concat(Panels.Select(Panel));
    }
}
