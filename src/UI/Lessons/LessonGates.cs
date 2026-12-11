using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;
using DynamicCampaignMod.UI.Map;

// (The namespace is not the folder's: "Lessons" is Core/Sim's class, which every file of the UI names.)
namespace DynamicCampaignMod.UI.Tutorial
{
    // ((Tutorial lessons, the lock in the UI; kept simple: no gate in ViewModel.Command, no WindowService backstop, no
    // clock gate) The keys the screen asks Core/Sim/Lessons.Allows for, in one place, and the passes too small for a class of their own. The
    // rule: locked by default: the player can use nothing a lesson has not opened, what a lesson opens stays open; a locked
    // click refused with one line naming the lesson that opens it and repeating the task (as Career refuses an order outside the player's
    // command: the game's alert, GameAlerts.Raise); locked entries of an order menu listed grey with that line (Grey); nothing hidden.
    // Where each is asked:
    // - the units and bases: Career.OutsideText / OutsideBaseText's lesson clause (every site that asks them refuses by itself) and
    //   Career.MayOrder / MayOrderBase where a site asked Career.Commands alone;
    // - the openers: StrategyViewModel.SetPanel and its INTEL toggle ("panel.<name>"), the map tools flyout
    //   (DrawingTools.FlyoutOpen, "panel.tools"), AIR OPS ("airops:<id>"), MISSION, Formation Manager
    //   and WEATHER ("bar.<name>"), INTEL (again, for its other callers), the Service Record, FAST-FORWARD (opened by no lesson);
    //   ((Options, Guide, Encyclopedia and Messages always open) those four never refused: Lessons.NeverLocked; the Options'
    //   EMCON default, an order to his groups, refused by its order key ("order:emcon:<mode>", OptionsViewModel.EmconDefault);
    // - the orders: OrdersMenu.Entries and the right-click menus (Grey), OrdersMenu.Give and MissionPick.Give (refused), the map's right-click
    //   course ("order:course", Shift: "map.waypoint"), the waypoint and area-corner drags ("map.waypoint");
    // - AIR OPS: Launch and a pending flight's Launch for the squadron's "launch:<id>"; ((lessons 7 to 10) Ready, Alert, Rebase and Front
    //   support each by its own key); its loadout cards only those opened, once a lesson names one of the type's (Lists, "loadout:<type>:<name>");
    // - the purchases: the Shipyard's ORDER ("yard.order:<tab>": lesson 13 opens "ships"), a refit ("yard.refit"), a base defence ("yard.defence"),
    //   ((lessons 11 to 14) Logistics' escort level, Buy tonnage and airlifts ("logistics.escort", "logistics.tonnage", "logistics.airlift"));
    // - ((lessons 7 to 10) a flight's course ("order:fly"), RTB ("order:rtb") and Land at ("order:landat"); the Admiralty window's Command and
    //   Commanders tabs ("admiralty.command") and planning ("admiralty.plan"): opened by none;
    // - ((tutorial fixes) the Refits tab's REFIT greyed with "Opens when the lessons end." as the
    //   Defences tab's rows are (its press was refused already); moving ships between groups in port, an order at the base ("base.orders:<id>");
    //   Offer terms on the top bar and the war-will page ("war.terms"); the Admiralty's More time, Call off and Take back ("admiralty.plan").
    // Never asked, so never locked: Esc and the pause menu, saving and loading, the camera, selecting and looking at any
    // unit or base (DETAILS, a flight's panel, a corps card; the window of any base of ours, its buttons refused one by
    // one), the whole contact flow, the papers that hold the clock, the opening SITREP, the
    // error window, F7, the lesson card, (Options, the Guide, the Encyclopedia and Messages, and the SITREP's "Open the Guide").
    // With no lessons running every key passes: Lessons.Allows.
    internal static class LessonGates
    {
        // ((Campaign editor 1.1, P2a) The keys themselves are Core/Sim/LessonGateKeys' (the editor's host serves them from there); named here as
        // before, so that every site asks them as it did.)
        public const string FastForward = LessonGateKeys.FastForward, Mission = LessonGateKeys.Mission, Forces = LessonGateKeys.Forces, Weather = LessonGateKeys.Weather,
            Tools = LessonGateKeys.Tools, Intel = LessonGateKeys.Intel, Career = LessonGateKeys.Career,
            Course = LessonGateKeys.Course, Waypoint = LessonGateKeys.Waypoint, YardOrder = LessonGateKeys.YardOrder, Refit = LessonGateKeys.Refit, Defence = LessonGateKeys.Defence;

        // The strip's panels the lessons lock (StrategyViewModel's names: economy, fleet, admiralty, shipyard, victory, convoys, fronts).
        // (The Guide and Messages never locked: Lessons.NeverLocked.)
        public static readonly string[] Panels = LessonGateKeys.Panels;

        // ((Lessons 7 to 10) A flight's course on the map ("Fly here", not a group's "Sail here": opened by no lesson), its RTB and Land
        // at (DETAILS, the bottom bar), and the Admiralty window's Command and Commanders tabs and its planning (the window opens in lesson 7 to read
        // the order; these stay shut).
        public const string Fly = LessonGateKeys.Fly, Rtb = LessonGateKeys.Rtb, LandAt = LessonGateKeys.LandAt, AdmiraltyCommand = LessonGateKeys.AdmiraltyCommand,
            AdmiraltyPlan = LessonGateKeys.AdmiraltyPlan;

        // ((Lessons 11 to 14) Logistics opens in lesson 11 to read: a lane's escort level, Buy tonnage and the airlifts (send and buy)
        // stay shut, opened by no lesson (the sliders, priority and supply source are its bases' orders: "base.orders:<id>"). The Shipyard's ORDER by
        // the tab of the class picked: lesson 13 opens the Ships tab's alone.
        public const string Escort = LessonGateKeys.Escort, Tonnage = LessonGateKeys.Tonnage, Airlift = LessonGateKeys.Airlift;
        // ((Tutorial fixes) Offer terms, on the top bar and the Victory window's
        // war-will page: it ends the war, and nothing asked the lock for it. Opened by no lesson.
        public const string Terms = LessonGateKeys.Terms;
        public static string YardOrderOf(bool aircraft, bool amphibious) => LessonGateKeys.YardOrderOf(aircraft, amphibious);

        public static string Panel(string name) => LessonGateKeys.Panel(name);
        public static string AirOps(string baseId) => LessonGateKeys.AirOpsPrefix + baseId;
        public static string Sortie(int groupId) => LessonGateKeys.SortiePrefix + groupId;
        public static string Launch(int squadronId) => LessonGateKeys.LaunchPrefix + squadronId;
        // ((Lessons 7 to 10) AIR OPS' other buttons each by its own key, so a lesson's LAUNCH opens none of them: READY, ALERT, REBASE, FRONT SUPPORT.)
        public static string Ready(int squadronId) => LessonGateKeys.ReadyPrefix + squadronId;
        public static string Alert(int squadronId) => LessonGateKeys.AlertPrefix + squadronId;
        public static string Rebase(int squadronId) => LessonGateKeys.RebasePrefix + squadronId;
        public static string FrontSupport(int squadronId) => LessonGateKeys.FrontSupportPrefix + squadronId;
        // ((Lessons 7 to 10: lesson 9's F/A-18A lists Strike alone, though lesson 5 opened AntiShip for the P-3C) A type's loadout.
        public static string Loadout(string type, string name) => LessonGateKeys.LoadoutPrefix + type + ":" + name;
        // The course a right-click gives `mover`: a flight's its own key.
        public static string CourseOf(Mover mover) => mover is Flight ? Fly : Course;
        // (The right-click menu's "Open MISSION panel" (OrdersMenu's own key) opens with the MISSION button, not as an order.)
        public const string MissionPanelEntry = "missionpanel";
        public static string Order(string entryKey) => entryKey == MissionPanelEntry ? Mission : "order:" + entryKey;

        // Null when `key` may be used; else the lesson's one line (Lessons.Refused; `what`: the caller's name for it).
        public static string Refused(CampaignState state, string key, string what = null) => Lessons.Refused(state, key, what);

        // An order entry clicked: null when its order is open ("order:<its key>"), else the line, named by the entry.
        public static string OrderRefused(CampaignState state, OrderEntry entry) =>
            entry?.Key == null ? null : Lessons.Refused(state, Order(entry.Key), entry.Name);

        // ((Locked entries of an order menu are listed grey with that line) One pass over a list as it is made (never on a tick of
        // its own): an order or tick the lessons have not opened greyed, its tip "Opens in lesson n, <title>."; a group of choices greyed when
        // none of its own is open. Nothing while no lessons run.
        public static void Grey(CampaignState state, IEnumerable<OrderEntry> entries)
        {
            if (!Lessons.Running(state) || entries == null)
                return;
            foreach (OrderEntry entry in entries)
                GreyOne(state, entry);
        }

        // True when `entry` (or, a group, one of its choices) stays open.
        private static bool GreyOne(CampaignState state, OrderEntry entry)
        {
            // (Nor a Look, the right-click menu's "Details…": looking at a unit is never locked.)
            if (entry.Kind == OrderEntryKind.Label || entry.Kind == OrderEntryKind.Separator || entry.Look != null)
                return true;
            if (entry.Children.Count > 0)
            {
                bool any = false;
                foreach (OrderEntry child in entry.Children)
                    any |= GreyOne(state, child);
                // (A group's own key opens all its choices: "order:search" opens "order:search:40".)
                if (!any && entry.Key != null && Lessons.OpensIn(state, Order(entry.Key)) is string groupWhy)
                    Lock(entry, groupWhy);
                return any || entry.Key == null;
            }
            if (entry.Key == null || entry.Order == null && entry.Kind != OrderEntryKind.Toggle || !entry.Enabled)
                return entry.Enabled;
            if (Lessons.OpensIn(state, Order(entry.Key)) is string why)
            {
                Lock(entry, why);
                return false;
            }
            return true;
        }

        // ((Nothing is hidden) A unit of ours in his command that the lessons have not opened yet.
        // Never true while no lessons run, so Career's units outside his command keep Career's own ways.
        public static bool Locked(CampaignState state, Mover mover) =>
            mover != null && Lessons.Running(state) && state.IsPlayerSide(mover.SideId) && Core.Sim.Career.Commands(state, mover) && !Lessons.AllowsMover(state, mover);

        // A right-click with a locked unit selected, on that unit's own symbol: its own menu, every order grey
        // with the lesson that opens it, not the refusal line (which a click anywhere else still gives). False with no lessons running.
        public static bool OwnGreyMenu(CampaignState state, Mover mover, Mover clicked) => clicked != null && ReferenceEquals(clicked, mover) && Locked(state, mover);

        // DETAILS shows `mover` as one he commands (its name box, its MISSION button): while the lessons run, any in his command, locked or not (a
        // click is refused there); else Career's own test, as before.
        public static bool ShowsAsHis(CampaignState state, Mover mover) => Lessons.Running(state) ? Core.Sim.Career.Commands(state, mover) : Core.Sim.Career.MayOrder(state, mover);

        // DETAILS' header line in place of its status: Career's "Outside your command" line; a unit the lessons only lock keeps its status (null).
        public static string HeaderRefusal(CampaignState state, Mover mover) => Locked(state, mover) ? null : Core.Sim.Career.OutsideText(state, mover);

        // A locked unit's whole orders list greyed, every entry's
        // tip "Opens in lesson n, <title>." (its own lesson, or its squadron's) or "Opens when the lessons end.". One pass as the list is made.
        public static void GreyAll(CampaignState state, Mover mover, IEnumerable<OrderEntry> entries)
        {
            if (!Locked(state, mover) || entries == null || !(Lessons.OpensInMover(state, mover) is string why))
                return;
            foreach (OrderEntry entry in entries)
            {
                if (entry.Kind == OrderEntryKind.Label || entry.Kind == OrderEntryKind.Separator || entry.Look != null)
                    continue;
                Lock(entry, why);
                GreyAll(state, mover, entry.Children);
            }
        }

        // A unit's menu entries made outside Entries (the own menu's "Open MISSION panel"): all grey for a locked unit, else entry by entry.
        public static void GreyMenu(CampaignState state, Mover mover, List<OrderEntry> entries)
        {
            if (Locked(state, mover))
                GreyAll(state, mover, entries);
            else
                Grey(state, entries);
        }

        private static void Lock(OrderEntry entry, string why)
        {
            entry.Enabled = false;
            entry.Tip = why;
        }

        // ((AIR OPS offers only what the lesson allows when it names one) A loadout card listed: always, unless a lesson up to this
        // one names loadouts and not this one.
        // ((Lessons 7 to 10) By type: a type no lesson has named a loadout for lists them all, its LAUNCH refused by its own key.)
        public static bool Lists(CampaignState state, string type, string loadout) => !Lessons.NamesLoadouts(state, type) || Lessons.Allows(state, Loadout(type, loadout));

        // Every key the screen asks over `state` (for the test that walks them: all pass with no lessons, or after Free play).
        public static IEnumerable<string> Keys(CampaignState state)
        {
            // ((Campaign editor 1.1, P2a) The keys asked by name alone are the list the editor's host serves (LessonGateKeys.Fixed),
            // so the two can't drift apart.)
            var keys = new List<string>(LessonGateKeys.Fixed());
            foreach (var b in state.Definition.bases)
            {
                keys.Add(AirOps(b.id));
                keys.Add(Lessons.BaseOrders + ":" + b.id);
            }
            foreach (TaskForce t in state.TaskForces.Where(t => state.IsPlayerSide(t.SideId)))
            {
                keys.Add(Sortie(t.Id));
                keys.Add("group:" + t.Id);
            }
            foreach (Squadron s in state.Squadrons.Where(s => state.IsPlayerSide(s.SideId)))
            {
                keys.AddRange(new[] { Launch(s.Id), Ready(s.Id), Alert(s.Id), Rebase(s.Id), FrontSupport(s.Id), "squadron:" + s.Id });
                foreach (string loadout in new[] { "AntiShip", "Strike", "AirToAir" })
                    keys.Add(Loadout(s.Airframes.FirstOrDefault()?.UnitIni ?? "", loadout));
            }
            foreach (string order in new[] { "course", "search", "search:40", "keep", "strike", "strike:varna", "strikerail", "invade", "invade:varna", "invade:odessa", "landbeach",
                         "cover", "coverlanding", "coverlane", "coverlane:blue/istanbul>sinop#1", "escort", "end", "rtb", "split", "airops", "rules:AvoidContact", "emcon:Silent" })
                keys.Add(Order(order));
            return keys;
        }
    }
}
