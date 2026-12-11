using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using DynamicCampaignMod.Core.AI;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.State;

namespace DynamicCampaignMod.Core.Sim
{
    // ((Tutorial lessons) The tutorial's lessons, in the manner of AI/Hold:
    // one saved state (CampaignState.Lesson, LessonState), campaign.json's "lessons" block (Data/LessonsDefinition), these few tests. The
    // rules:
    // - Locked by default: the player can use nothing a lesson has not opened, and what a lesson opens stays open after it (Allows, on keys:
    //   "clock", "clock.fastforward", "panel.<name>", "bar.<name>", "airops:<id>", "sortie:<group id>", "group:<id>" (orders to a
    //   group, or to a flight of a squadron opened as "squadron:<id>"), "launch:<squadron id>", "loadout:<name>", "order:<the order entry's
    //   key>" ("order:search" opens "order:search:40" too), "map.waypoint"; the UI step's: "base.orders:<id>" (orders at a base: RefusedBase),
    //   "panel.tools" (the map tools flyout), "panel.intel", "panel.career", "yard.order", "yard.refit",
    //   "yard.defence" (the purchases, opened by none of lessons 1-6); lessons 7 to 10's: "ready:", "alert:", "rebase:", "frontsupport:<squadron
    //   id>", "loadout:<type>:<name>", "order:fly", "order:rtb", "order:landat", "order:invade:<base id>", "admiralty.command", "admiralty.plan";
    //   every key the screen asks: UI/Lessons/LessonGates). A locked click is refused with one line naming the lesson that
    //   opens it and the task (Refused, as Career refuses an order outside the player's command); nothing is hidden (the window of
    //   any base of ours opens in every lesson, what it can do refused one by one; a locked unit keeps its status and lists its orders grey).
    //   Never locked (NeverLocked):
    //   the pause menu, saves, the camera, looking at anything, the whole contact flow, the papers that hold the clock, the opening SITREP, the
    //   error window, F7, the lesson card; Options, the Guide, the Encyclopedia and Messages. Fast-forward is opened by no lesson: locked through all of them.
    // - No skip: the last lesson in the data leads to the last page, whose "Free play" ends the lessons (Finish: AI/Hold.Lift, nothing locked).
    // - No Soviet aircraft fly while the lessons run (Grounds: grounded until Free play): AirOperations and CarrierAir arm none for
    //   the held side, its commander launches none (Commander.Launch), no flight of it joins a contact (Battles.InReach) and no field of it sends
    //   any (Battles.FieldInReach, DefenceSorties; EnemySorties already sends none while held). Its ships in port, batteries, SAMs and troops
    //   fight as ever.
    // - A front the player's own landing opens stands still until the lessons end (AI/Hold.HoldsFront), and the lift opens it with the others.
    // - No Admiralty offers while the lessons run (Admiralty.Update: none made, so none waits for the end).
    // - The scripted pair (PlaceContact): two Tarantuls placed when lesson 5 starts, 100 to 200 nm from lesson 4's point in open sea (the
    //   search plane finds them first, Surface Group Alpha is in reach of the fight), left alone by the held side's "go home" (Scripted:
    //   CommanderHold.SendHeldHome, Commander.Home), drawing no fighters (none fly), sent home when lesson 6 ends, or taken off the map if never
    //   met (ReleasePair).
    // - A unit a lesson needs lost: that part is skipped with a sentence ("lost"); the search plane lost before it found the pair: the pair is
    //   reported instead (Report), and Alpha can sail at it.
    // - A tutorial save from before the lessons (held, no lesson state) starts them at lesson 1 when loaded (AtLoad).
    // - ((Lessons 7 to 10) Lesson 7 raises exactly one Admiralty order
    //   as it starts (Raise: a SEAL insertion by Submarine Patrol East off Novorossiysk, offered with its paper) and ends when it ends in any way,
    //   each ending its sentence; lesson 8 ends on the UI's note of a base picked in Intelligence's ORDER OF BATTLE; lesson 9 on the strike's
    //   report, or the flight gone or back with nothing done; lesson 10 when the landing is over (Varna ours, Charlie gone, or her Invade ended).
    //   While a case holds, the card adds its aside (AsideOf: lesson 7's boat stood off, lesson 8's team still watching).
    // - ((Lessons 11 to 14) Lesson 11 ends when Surface Group Bravo
    //   covers the Istanbul–Sinop lane (Bravo lost: a P-3C of VP-11 may; both lost: skipped once Logistics was read); lesson 12 puts an Air support
    //   order on Thrace under way as it starts (RaiseAirSupport: FRONT SUPPORT needs one, and the lessons make no offers) and ends when a squadron of
    //   his supports a front (VMFA-314 lost or no order: skipped once the Fronts window was read); lesson 13 reads the cheapest ship the Shipyard
    //   offers him and raises his points to its price if they are short (TopUp: no price changes), and ends when an order of his is placed;
    //   lesson 14 ends on the UI's note of Victory's war-will page. New keys: "logistics.escort", "logistics.tonnage", "logistics.airlift" (opened
    //   by none), "yard.order:<ships|aircraft|amphibious>" (lesson 13 opens ships). Free play also clears the offers' own hold (OffersHeld).
    //   ((Tutorial fixes) "war.terms": Offer terms, opened by none.)
    // What advances them: Check, on the UI's tick (about 4 a second), reading a few saved fields for the current lesson's ticks (one switch over
    // their kinds, Done); Note, for what only the UI sees ("sitrep", "speed", "paused", "deploy", "select:<id>", "base:<id>", "view", "intel",
    // "intel.satellites", "intel.base:<id>", "logistics", "logistics.base:<id>", "fronts", "shipyard", "victory", "victory.warwill"). Nothing
    // runs per frame and nothing scans a big list.
    internal static class Lessons
    {
        // The UI's notes (Note).
        public const string SitrepClosed = "sitrep", SpeedPicked = "speed", ClockPaused = "paused", DeployPressed = "deploy", MapMoved = "view";
        // ((Lesson 8) The Intelligence window open, its SATELLITES tab chosen, a base picked on its ORDER OF BATTLE ("intel.base:<id>").)
        public const string IntelOpened = "intel", IntelSatellites = "intel.satellites", IntelBase = "intel.base:";
        // ((Lessons 11 to 14) Logistics open, a base shown on its Bases tab ("logistics.base:<id>"); the Fronts window open; the Shipyard open; the
        // Victory window open, its war-will page shown.)
        public const string LogisticsOpened = "logistics", LogisticsBase = "logistics.base:", FrontsOpened = "fronts", ShipyardOpened = "shipyard",
            VictoryOpened = "victory", WarWillRead = "victory.warwill";

        // Keys never locked: the pause menu, saves, the camera, looking at a unit or base, the contact flow (scene, Deploy,
        // odds, viewer, report), the papers that hold the clock, the opening SITREP, the error window, F7, the lesson card. A caller need not
        // ask for these; asked, they pass.
        // ((Options, Guide, Encyclopedia and Messages are open in all 14 lessons) Those four windows too: they show things or
        // change the player's own settings. An order inside one stays refused by its own key (the Options' EMCON default, "order:emcon:<mode>").
        public static readonly HashSet<string> NeverLocked = new HashSet<string>(StringComparer.Ordinal)
        {
            "menu", "saves", "camera", "select", "contact", "deploy", "odds", "viewer", "report", "paper", "sitrep", "error", "cheats", "lesson",
            "panel.options", "panel.guide", "panel.encyclopedia", "panel.messages",
        };

        private static readonly Regex Placeholder = new Regex(@"\{([a-z0-9_]+)\}");

        public static LessonsDefinition Data(CampaignState state) => state?.Definition?.lessons;

        // How many lessons the data has ("LESSON n OF Count").
        public static int Count(CampaignState state) => Data(state)?.steps?.Count ?? 0;

        // The lessons run: a tutorial game with lessons, not finished, the enemy's hold in it (a game from before the hold has none).
        public static bool Running(CampaignState state) =>
            state?.Lesson != null && !state.Lesson.Finished && Count(state) > 0 && state.Hold != EnemyHold.None;

        // The lesson now, or null (no lessons, or the last page).
        public static LessonDefinition Current(CampaignState state) =>
            Running(state) && state.Lesson.Step >= 1 && state.Lesson.Step <= Count(state) ? Data(state).steps[state.Lesson.Step - 1] : null;

        // The last page: every lesson done, "Free play" not yet pressed.
        public static bool OnLastPage(CampaignState state) => Running(state) && state.Lesson.Step > Count(state);

        // ((Grounded until Free play) `sideId`'s aircraft may not fly: the held side while the lessons run.
        public static bool Grounds(CampaignState state, string sideId) => Running(state) && Hold.Holds(state, sideId);

        // The scripted pair's group, not yet let go.
        public static bool Scripted(CampaignState state, int groupId) =>
            groupId != 0 && state?.Lesson != null && !state.Lesson.ScriptedReleased && state.Lesson.ScriptedGroup == groupId;

        // --- Starting --------------------------------------------------------------------------------------------------------------------------

        // A new tutorial game's lessons (StateFactory), from lesson 1: the units they name found by their campaign.json names.
        public static void Begin(CampaignState state)
        {
            LessonsDefinition data = Data(state);
            if (data == null || data.steps.Count == 0)
                return;
            var lesson = new LessonState { Started = state.Now, StepStartedAt = state.Now, ReportsAtStart = state.Reports.Count };
            foreach (var group in data.groups)
                lesson.Ids[group.Key] = state.TaskForces.FirstOrDefault(t => t.SideId == state.PlayerSideId && t.Name == group.Value)?.Id ?? GroupOfForce(state, group.Value);
            foreach (var squadron in data.squadrons)
                lesson.Ids[squadron.Key] = state.Squadrons.FirstOrDefault(s => s.SideId == state.PlayerSideId && s.Name == squadron.Value)?.Id ?? 0;
            state.Lesson = lesson;
        }

        // (An older held save loaded (AtLoad) where the player renamed the group the lessons name: not lost, but the group that holds
        // the first ship of that campaign.json force (her name when the force names her, else her class from its base); 0 when none does.
        private static int GroupOfForce(CampaignState state, string forceName)
        {
            ForceDefinition force = state.Definition.forces.FirstOrDefault(f => f.name == forceName && f.type == ForceType.Surface);
            if (force == null || force.units == null || force.units.Count == 0)
                return 0;
            var (unit, _, named) = ForceDefinition.ParseNamed(force.units[0]);
            List<TaskForce> ours = state.TaskForces.Where(t => t.SideId == state.PlayerSideId).ToList();
            TaskForce group = named.Count > 0 ? ours.FirstOrDefault(t => t.Ships.Any(h => h.UnitIni == unit && h.Name == named[0])) : null;
            group ??= ours.FirstOrDefault(t => t.Ships.Any(h => h.UnitIni == unit && h.HomeId == force.@base));
            return group?.Id ?? 0;
        }

        // (CampaignSim, as a game loads; a save from before the lessons starts the lessons at lesson 1) A held tutorial game with no
        // lesson state begins them now. True if it did.
        public static bool AtLoad(CampaignState state)
        {
            if (state == null || state.Lesson != null || Count(state) == 0 || state.Hold != EnemyHold.Held)
                return false;
            Begin(state);
            return true;
        }

        // --- The lock ------------------------------------------------------------------------------------------------------------------------

        // `key` may be used now: no lessons run, or it is never locked, or a lesson up to this one opened it (or the key it starts with, cut at a
        // ':'). A "group:<id>" of a flight is open with its squadron's "squadron:<id>". A set lookup or three; the set made once a lesson.
        public static bool Allows(CampaignState state, string key)
        {
            if (!Running(state) || string.IsNullOrEmpty(key) || NeverLocked.Contains(key))
                return true;
            HashSet<string> opened = Opened(state);
            for (string k = key; ; )
            {
                if (opened.Contains(k))
                    return true;
                int cut = k.LastIndexOf(':');
                if (cut <= 0)
                    break;
                k = k.Substring(0, cut);
            }
            return key.StartsWith("group:", StringComparison.Ordinal) && int.TryParse(key.Substring(6), out int id)
                   && state.Mover(id) is Flight flight && opened.Contains("squadron:" + flight.SquadronId);
        }

        // Orders to `mover` may be given now.
        // ((The lock in the UI) No key made while no lessons run: Career.MayOrder asks this on the panels' idle ticks.)
        // ((1.0.4) A flight still on the ground given its order through its stand-in (Flight.OnGround, Missions.Ground): as LAUNCH on its row, RefusedGround.)
        public static bool AllowsMover(CampaignState state, Mover mover) =>
            mover == null || !Running(state) || (mover is Flight { OnGround: PendingFlight ground } ? RefusedGround(state, ground) == null : Allows(state, "group:" + mover.Id));

        // ((1.0.4: LAUNCH's own gate followed) An order for a flight still on the ground, while the lessons run: open exactly where AIR OPS
        // lets him launch it, a field's squadron by its "launch:<squadron id>" (AirOpsViewModel.LessonRefused), a carrier's by her group's orders
        // (her AIR OPS opens with them: Career.OutsideText); else the lesson's usual line. Null: open, or no lessons.
        public static string RefusedGround(CampaignState state, PendingFlight pending)
        {
            if (pending == null || !Running(state))
                return null;
            if (pending.CarrierHullId == 0)
                return Refused(state, "launch:" + pending.SquadronId);
            foreach (TaskForce group in state.TaskForces)
                foreach (Hull hull in group.Ships)
                    if (hull.Id == pending.CarrierHullId)
                        return RefusedUnit(state, group);
            return null;
        }

        // Null when `key` may be used; else the one line: "<what> opens in lesson n, <title>. Now: <the task>." (`what`: the caller's name for
        // it; none: one made from the key).
        public static string Refused(CampaignState state, string key, string what = null)
        {
            if (Allows(state, key))
                return null;
            what ??= WhatOf(state, key);
            // ("Orders to Surface Group Alpha open in lesson 4": a plural subject, a plural verb.)
            string when = OpensWhen(state, key);
            if (what.StartsWith("Orders ", StringComparison.Ordinal) || what.EndsWith(" tabs", StringComparison.Ordinal))
                when = "open" + when.Substring("opens".Length);
            return $"{what} {when}. Now: {Task(state)}.";
        }

        // The same for orders to `mover`.
        public static string RefusedMover(CampaignState state, Mover mover) =>
            AllowsMover(state, mover) ? null : Refused(state, "group:" + mover.Id, $"Orders to {mover.Name}");

        // ((The lock in the UI: one clause in Career.OutsideText) Null when orders to the player's unit `mover` are open:
        // its "group:<id>", or `also`, the narrower key the asking site stands for ("sortie:<id>" for the base window's Sortie; "contact" for the
        // contact screen's Stations, never locked). Else the one line, about `also` when given.
        public static string RefusedUnit(CampaignState state, Mover mover, string also = null)
        {
            if (mover == null || !Running(state) || Allows(state, "group:" + mover.Id) || also != null && Allows(state, also))
                return null;
            return also != null ? Refused(state, also) : Refused(state, "group:" + mover.Id, $"Orders to {mover.Name}");
        }

        // ((The same, Career.OutsideBaseText's clause) Null when orders at the base `baseId` are open: "base.orders:<id>" (its airlifts, supply,
        // commander, new groups: the base window itself always opens, its Sortie by group), or `also` ("airops:<id>" for that
        // field's AIR OPS). Else the one line.
        public static string RefusedBase(CampaignState state, string baseId, string also = null)
        {
            if (baseId == null || !Running(state) || Allows(state, BaseOrders + ":" + baseId) || also != null && Allows(state, also))
                return null;
            return Refused(state, also ?? BaseOrders + ":" + baseId);
        }

        public const string BaseOrders = "base.orders";

        // ((AIR OPS offers only what the lesson allows when it names one) Some lesson up to this one names a loadout: the AIR OPS
        // lists show only the loadouts opened ("loadout:<name>").
        // ((Lessons 7 to 10) Keyed by type, "loadout:<type>:<name>": with `type`, whether a lesson names one of that type's (lesson 9's F/A-18A lists
        // Strike alone from then on, and every loadout before it, LAUNCH refused; the P-3C AntiShip alone from lesson 5).
        public static bool NamesLoadouts(CampaignState state, string type = null) =>
            Running(state) && Opened(state).Any(k => k.StartsWith(type == null ? "loadout:" : $"loadout:{type}:", StringComparison.Ordinal));

        // (A grey order entry's line) "Opens in lesson 8, The landing." or "Opens when the lessons end."; null when open.
        public static string OpensIn(CampaignState state, string key)
        {
            if (Allows(state, key))
                return null;
            string when = OpensWhen(state, key);
            return char.ToUpperInvariant(when[0]) + when.Substring(1) + ".";
        }

        // ((A locked unit's grey menu) The same for orders to `mover`: a flight's by its squadron's lesson.
        public static string OpensInMover(CampaignState state, Mover mover) =>
            mover == null || AllowsMover(state, mover) ? null : OpensIn(state, mover is Flight flight ? "squadron:" + flight.SquadronId : "group:" + mover.Id);

        private static string OpensWhen(CampaignState state, string key)
        {
            LessonsDefinition data = Data(state);
            for (int i = 0; i < data.steps.Count; i++)
                if (Expanded(state, data.steps[i].opens).Any(o => o == key || key.StartsWith(o + ":", StringComparison.Ordinal)))
                    return $"opens in lesson {i + 1}, {data.steps[i].title}";
            return "opens when the lessons end";
        }

        // The task now, in a few words ("sail Surface Group Alpha into the orange ring"; the last page: its button).
        public static string Task(CampaignState state) =>
            Current(state)?.@short ?? (OnLastPage(state) ? $"press {Data(state).lastPage.button} on the lesson card" : "");

        private static string WhatOf(CampaignState state, string key)
        {
            int colon = key.IndexOf(':');
            string kind = colon < 0 ? key : key.Substring(0, colon), arg = colon < 0 ? null : key.Substring(colon + 1);
            int.TryParse(arg, out int id);
            switch (kind)
            {
                case "clock": return "The clock";
                case "clock.fastforward": return "FAST-FORWARD";
                case "base": return state.Base(arg)?.name ?? "That base";
                case "airops": return $"AIR OPS at {state.Base(arg)?.name ?? "that field"}";
                case "sortie": return $"Sortie for {state.TaskForces.FirstOrDefault(t => t.Id == id)?.Name ?? "that group"}";
                case "group": return $"Orders to {state.Mover(id)?.Name ?? state.TaskForces.FirstOrDefault(t => t.Id == id)?.Name ?? "that unit"}";
                case "squadron": return $"Orders to {state.Squadron(id)?.Name ?? "that squadron"}'s flights";
                case "launch": return $"Launching from {state.Squadron(id)?.Name ?? "that squadron"}";
                // ((Lessons 7 to 10) AIR OPS' other buttons, by their names on the buttons: each its own key now, so lesson 9's LAUNCH opens none of them.)
                case "ready": return $"READY for {state.Squadron(id)?.Name ?? "that squadron"}";
                case "alert": return $"ALERT for {state.Squadron(id)?.Name ?? "that squadron"}";
                case "rebase": return $"REBASE for {state.Squadron(id)?.Name ?? "that squadron"}";
                case "frontsupport": return $"FRONT SUPPORT for {state.Squadron(id)?.Name ?? "that squadron"}";
                // ("loadout:<type>:<name>": a type's loadout, lesson 9's Strike for the F/A-18A alone.)
                case "loadout": return $"The {arg?.Substring(arg.LastIndexOf(':') + 1)} loadout";
                case "order": return "That order";
                case "map.waypoint": return "Moving a waypoint";
                case BaseOrders: return $"Orders at {state.Base(arg)?.name ?? "that base"}";
                // ((Lessons 11 to 14) Lesson 13 opens the Ships tab's ORDER ("yard.order:ships"); the Aircraft and Amphibious tabs' stay shut.)
                case "yard.order": return arg == "aircraft" ? "Ordering aircraft" : arg == "amphibious" ? "Ordering assault ships" : arg == "ships" ? "Ordering ships" : "Ordering new ships and aircraft";
                // (Lesson 11 opens Logistics to read: its purchases and the airlifts stay shut.)
                case "logistics.escort": return "A lane's escort level";
                case "logistics.tonnage": return "Buying tonnage";
                case "logistics.airlift": return "An airlift";
                case "yard.refit": return "A refit";
                case "yard.defence": return "Buying a base defence";
                case "admiralty.command": return "The Admiralty's Command and Commanders tabs";
                case "admiralty.plan": return "Planning or changing an operation";
                // ((Tutorial fixes) Offer terms (the top bar, the Victory window's war-will page): opened by no lesson.)
                case "war.terms": return "Offering terms";
            }
            if (kind.StartsWith("panel.", StringComparison.Ordinal) || kind.StartsWith("bar.", StringComparison.Ordinal))
            {
                // ((The design's view 3: "The Shipyard opens in lesson 11") A window by the name it goes by, with its article.)
                string name = kind.Substring(kind.IndexOf('.') + 1);
                return name switch
                {
                    "convoys" => "Logistics",
                    "messages" => "Messages",
                    "intel" => "Intelligence",
                    "tools" => "The map tools",
                    "career" => "The Service Record",
                    "victory" => "The Victory window",
                    "mission" => "The MISSION panel",
                    "forces" => "The Formation Manager",
                    "weather" => "The WEATHER panel",
                    _ => "The " + char.ToUpperInvariant(name[0]) + name.Substring(1),
                };
            }
            return "That";
        }

        // ((The design's view 3) A line Refused made: it ends on the task now. The UI shows such a line on its LESSON strip under the top bar
        // in place of the game's alert; any other line is no lesson's.
        public static bool IsRefusal(CampaignState state, string text) =>
            text != null && Running(state) && text.EndsWith($". Now: {Task(state)}.", StringComparison.Ordinal);

        // What the lessons up to this one open (all of them on the last page), made once a lesson.
        private static HashSet<string> Opened(CampaignState state)
        {
            LessonState lesson = state.Lesson;
            if (lesson.Opened != null && lesson.OpenedStep == lesson.Step)
                return lesson.Opened;
            var opened = new HashSet<string>(StringComparer.Ordinal);
            LessonsDefinition data = Data(state);
            for (int i = 0; i < Math.Min(lesson.Step, data.steps.Count); i++)
                foreach (string key in Expanded(state, data.steps[i].opens))
                    opened.Add(key);
            lesson.Opened = opened;
            lesson.OpenedStep = lesson.Step;
            return opened;
        }

        // `keys` with their "{name}" placeholders given the named units' ids.
        private static IEnumerable<string> Expanded(CampaignState state, IEnumerable<string> keys) =>
            (keys ?? Enumerable.Empty<string>()).Select(k => Expand(state, k));

        private static string Expand(CampaignState state, string text) =>
            text == null || text.IndexOf('{') < 0 ? text
                : Placeholder.Replace(text, m => (state.Lesson != null && state.Lesson.Ids.TryGetValue(m.Groups[1].Value, out int id) ? id : 0).ToString());

        // The id a named unit was given (0: none, or not found).
        public static int IdOf(CampaignState state, string name) => state?.Lesson != null && state.Lesson.Ids.TryGetValue(name, out int id) ? id : 0;

        // --- What the UI reports ---------------------------------------------------------------------------------------------------------------

        // (The UI: the SITREP closed, a speed picked, the clock paused, DEPLOY pressed, a unit selected ("select:<id>"), a window opened
        // ("base:<id>"), the map moved ("view")) Noted for the lesson's ticks; true if it changed anything. A pause counts only once the clock
        // has run in this lesson and a speed was picked after it began (lesson 2: run, a speed, then pause), and a speed picked again forgets it.
        public static bool Note(CampaignState state, string what)
        {
            if (!Running(state) || string.IsNullOrEmpty(what))
                return false;
            LessonState lesson = state.Lesson;
            switch (what)
            {
                case SitrepClosed:
                    if (lesson.SitrepRead)
                        return false;
                    lesson.SitrepRead = true;
                    return true;
                case SpeedPicked:
                    lesson.Noted.Remove(ClockPaused);
                    return lesson.Noted.Add(SpeedPicked);
                case ClockPaused:
                    return state.Now > lesson.StepStartedAt && lesson.Noted.Contains(SpeedPicked) && lesson.Noted.Add(ClockPaused);
                default:
                    return lesson.Noted.Add(what);
            }
        }

        // ((The UI's tick) The clock as the tick sees it (`paused`): a pause noted only as the clock stops (it ran at the
        // last tick, `ran`, kept by the UI), never at each tick while it stays paused, so a speed picked while paused (which forgets the pause)
        // waits for a new pause; true if the pause counted.
        public static bool NoteClock(CampaignState state, bool paused, ref bool ran)
        {
            bool stopped = paused && ran;
            ran = !paused;
            return stopped && Note(state, ClockPaused);
        }

        // (The card's Hide and Show) Folded to one line or open, kept in the save.
        public static void SetHidden(CampaignState state, bool hidden)
        {
            if (state?.Lesson != null)
                state.Lesson.Hidden = hidden;
        }

        // --- The ticks and the steps ---------------------------------------------------------------------------------------------------------

        // (On the UI's tick) The scripted pair's contact noted, the lesson's ticks done (its last tick is its done-when and fills all before it;
        // else in order: a tick counts once those before it are, but a "note:" tick, which only the UI could fill, is filled by any later one),
        // and the lesson ended when all are: its ending kept, the next
        // begun (the pair placed as its lesson starts, let go as its last lesson ends). One lesson at most a call. True if anything changed.
        // `catalog`: for the pair's ships (null: placed at a later call). `sim`: for lesson 7's order (Raise) and lesson 10's battalions at its end
        // (null: raised at a later call; the battalions not read).
        public static bool Check(CampaignState state, IUnitCatalog catalog, CampaignSim sim = null)
        {
            if (!Running(state))
                return false;
            LessonState lesson = state.Lesson;
            LessonsDefinition data = Data(state);
            bool changed = Watch(state);
            LessonDefinition now = Current(state);
            if (now == null)
                return changed;
            if (data.contact != null && now.id == data.contact.placedAt && lesson.ScriptedGroup == 0 && catalog != null)
                changed |= PlaceContact(state, catalog) != null;
            if (now.insertion != null && sim != null)
                changed |= Raise(state, sim, now);
            // ((Lessons 11 to 14) Lesson 12's air support order, lesson 13's cheapest ship and the points for it: once, as Raise.)
            if (now.airSupport != null && sim != null)
                changed |= RaiseAirSupport(state, sim, now);
            if (Orders(now) && sim != null)
                changed |= TopUp(state, sim);
            // ((Lessons 7 to 10) The card's aside: the lesson's cases that hold now.)
            string aside = AsideOf(state, now);
            if (aside != lesson.Aside)
            {
                lesson.Aside = aside;
                changed = true;
            }
            int last = -1;
            // (The lesson's last tick is its done-when, for lesson 5: "done when ANY unit of the player's has seen or met the pair":
            // done, it fills every tick before it. Else the ticks in order, the "note:" ones never holding up those after them.)
            int final = now.tasks.Count - 1;
            bool blocked = lesson.Ticked.Contains(final) || Done(state, now, Expand(state, now.tasks[final].done));
            if (blocked)
                last = final + 1;
            for (int i = 0; i < now.tasks.Count && !blocked; i++)
            {
                string done = Expand(state, now.tasks[i].done);
                bool ticked = lesson.Ticked.Contains(i) || Done(state, now, done);
                if (ticked)
                {
                    last = i;
                    if (!lesson.Ticked.Contains(i))
                    {
                        lesson.Ticked.Add(i);
                        changed = true;
                    }
                }
                else if (!done.StartsWith("note:", StringComparison.Ordinal))
                    blocked = true;
            }
            for (int i = 0; i < last; i++)
                if (!lesson.Ticked.Contains(i))
                {
                    lesson.Ticked.Add(i);
                    changed = true;
                }
            lesson.Ticked.Sort();
            if (lesson.Ticked.Count < now.tasks.Count)
                return changed;
            Next(state, catalog, sim);
            return true;
        }

        // The lessons at the UI's tick (CampaignUI.Lessons) and in the tests that play them through: Check with all it may need.
        public static bool Check(CampaignSim sim) => Check(sim.State, sim.Catalog, sim);

        // The current lesson ended: its ending kept, the pair let go after its last lesson, the next lesson begun (lesson 7's order raised as
        // it starts, the aircraft of the squadron it launches counted).
        private static void Next(CampaignState state, IUnitCatalog catalog, CampaignSim sim)
        {
            LessonState lesson = state.Lesson;
            LessonsDefinition data = Data(state);
            LessonDefinition ended = Current(state);
            string ending = EndingOf(state, ended, sim);
            lesson.LastLesson = ended.id;
            lesson.LastEnding = ending;
            if (ending != null)
                lesson.Endings[ended.id] = ending;
            if (data.contact != null && ended.id == data.contact.homeAfter)
                ReleasePair(state);
            lesson.Step++;
            lesson.StepStartedAt = state.Now;
            lesson.Ticked.Clear();
            lesson.Noted.Clear();
            lesson.SkippedBefore.Clear();
            lesson.SkippedBefore.AddRange(lesson.Skipped);
            lesson.Skipped.Clear();
            lesson.ReportsAtStart = state.Reports.Count;
            lesson.Aside = null;
            lesson.AircraftAtStart = 0;
            if (Current(state) is LessonDefinition next)
            {
                if (data.contact != null && next.id == data.contact.placedAt && lesson.ScriptedGroup == 0 && catalog != null)
                    PlaceContact(state, catalog);
                if (next.insertion != null && sim != null)
                    Raise(state, sim, next);
                if (next.airSupport != null && sim != null)
                    RaiseAirSupport(state, sim, next);
                if (Orders(next) && sim != null)
                    TopUp(state, sim);
                if (next.tasks.FirstOrDefault(t => t.done.StartsWith("launched:", StringComparison.Ordinal)) is LessonTaskDefinition launched
                    && state.Squadron(Ids(state, launched.done)[0]) is Squadron squadron)
                    lesson.AircraftAtStart = squadron.Airframes.Count;
            }
        }

        // The ids a tick names after its kind ("struck:{vmfa314}:varna": the squadron's id, then 0 for "varna"), placeholders given.
        private static int[] Ids(CampaignState state, string done)
        {
            string[] parts = Expand(state, done).Split(':');
            var ids = new int[Math.Max(1, parts.Length - 1)];
            for (int i = 1; i < parts.Length; i++)
                int.TryParse(parts[i], out ids[i - 1]);
            return ids;
        }

        // How `lesson` ended, by its ticks: the search plane lost and the pair reported ("planeLost"); the pair's contact fought (a report of it),
        // the pair gone, or the forces parted ("fought", "gone", "avoided"). Null: the plain way.
        private static string EndingOf(CampaignState state, LessonDefinition lesson, CampaignSim sim)
        {
            LessonState l = state.Lesson;
            if (lesson.insertion != null)
                return InsertionEnding(state);
            if (lesson.tasks.FirstOrDefault(t => t.done.StartsWith("struck:", StringComparison.Ordinal)) is LessonTaskDefinition struck)
                return StrikeEnding(state, struck.done);
            if (lesson.tasks.FirstOrDefault(t => t.done.StartsWith("landed:", StringComparison.Ordinal)) is LessonTaskDefinition landed)
                return LandingEnding(state, lesson, landed.done, sim);
            // ((Lessons 11 to 14) Lesson 12 with no order to fly (the squadron there: its loss is said by its sentence); lesson 13 with no ship to order.)
            if (lesson.tasks.FirstOrDefault(t => t.done.StartsWith("frontSupport:", StringComparison.Ordinal)) is LessonTaskDefinition support)
                return !Supporting(state) && !SquadronLost(state, Ids(state, support.done)[0]) && NoAirOrder(state, lesson) ? LessonsDefinition.EndNoOrder : null;
            if (Orders(lesson))
                return l.YardRead && l.YardClass == null ? LessonsDefinition.EndNone : null;
            if (lesson.tasks.Any(t => t.done == "settled"))
            {
                if (l.EngagementId != 0 && state.Reports.Any(r => r.EngagementId == l.EngagementId))
                    return LessonsDefinition.EndFought;
                return PairGone(state) ? LessonsDefinition.EndGone : LessonsDefinition.EndAvoided;
            }
            if (lesson.tasks.Any(t => t.done == "found") && l.Reported)
                return LessonsDefinition.EndPlaneLost;
            return null;
        }

        // ((One switch over the tick's kind) Whether the tick `done` (its placeholders given ids) is done now, from the saved state alone. A tick
        // about a unit that is gone counts as done, that part skipped with the data's "lost" sentence.
        private static bool Done(CampaignState state, LessonDefinition lesson, string done)
        {
            LessonState l = state.Lesson;
            int colon = done.IndexOf(':');
            string kind = colon < 0 ? done : done.Substring(0, colon), arg = colon < 0 ? null : done.Substring(colon + 1);
            int.TryParse(arg, out int id);
            switch (kind)
            {
                case "sitrep":
                    return l.SitrepRead;
                case "speed":
                case "paused":
                    return l.Noted.Contains(kind);
                case "note":
                    return l.Noted.Contains(arg);
                case "clockRan":
                    return state.Now > l.StepStartedAt;
                case "atSea":
                case "course":
                case "inMark":
                {
                    TaskForce group = GroupOf(state, id);
                    if (group == null || group.Ships.Count == 0)
                        return Skip(state, id);
                    if (kind == "atSea")
                        return group.AtSea;
                    if (!group.AtSea)
                        return false;
                    return InMark(lesson, group.Position) || kind == "course" && group.Route.Count > 0 && InMark(lesson, group.Route[group.Route.Count - 1].Point);
                }
                case "launched":
                    if (SquadronLost(state, id))
                        return Skip(state, id);
                    return state.Flights.Any(f => f.SquadronId == id) || state.PendingFlights.Any(p => p.SquadronId == id && p.LaunchWhenReady);
                case "search":
                    if (SquadronLost(state, id))
                        return Skip(state, id);
                    return state.Flights.Any(f => f.SquadronId == id && f.Mission?.Kind == MissionKind.Search && lesson.mark != null
                                                  && GeoPoint.DistanceNm(f.Mission.Point, MarkPoint(lesson)) <= lesson.mark.nm + (f.Mission.AreaNm > 0 ? f.Mission.AreaNm : Missions.AreaNm));
                case "found":
                    if (l.ScriptedGroup == 0)
                        return false;
                    if (Met(state) || l.Reported || PairGone(state) || Seen(state))
                        return true;
                    if (Data(state).contact?.searcher is string searcher && SquadronLost(state, IdOf(state, searcher)))
                    {
                        Report(state);
                        return Skip(state, IdOf(state, searcher));
                    }
                    return false;
                case "contact":
                    return l.EngagementId != 0 || l.ScriptedGroup != 0 && PairGone(state);
                case "settled":
                    return l.EngagementId != 0 && state.PendingEngagement?.Id != l.EngagementId || l.ScriptedGroup != 0 && PairGone(state);
                // --- Lesson 7, the insertion (its order raised as the lesson starts: Raise) ---
                case "insertionAccepted":
                case "insertionCourse":
                case "insertionOver":
                    return InsertionDone(state, lesson, kind);
                // --- Lesson 9, the strike ---
                case "strikeOrdered":
                case "struck":
                    return StrikeDone(state, lesson, kind, done);
                // --- Lesson 10, the landing ---
                case "invading":
                case "covering":
                case "landed":
                    return LandingDone(state, lesson, kind, done);
                // --- Lessons 11 to 13: a lane covered, a squadron on a front, a ship ordered ---
                case "coverLane":
                    return CoverLaneDone(state, lesson, done);
                case "frontSupport":
                    return FrontSupportDone(state, lesson, id);
                case "ordered":
                    return l.YardRead && l.YardClass == null || state.BuildOrders.Any(o => !o.Defence && state.IsPlayerSide(o.SideId) && o.Ordered >= l.StepStartedAt);
            }
            return false;
        }

        // ((Lessons 11 and 12: a lost unit's part "skipped with a sentence after the window was read") Every "note:" tick of `lesson` noted: the
        // notes themselves, not the ticks (a later tick skipped for a lost unit fills those).
        private static bool NotesDone(CampaignState state, LessonDefinition lesson) =>
            lesson.tasks.Where(t => t.done.StartsWith("note:", StringComparison.Ordinal)).All(t => state.Lesson.Noted.Contains(t.done.Substring("note:".Length)));

        // --- Lesson 11: supply -----------------------------------------------------------------------------------------------------------------

        // A lane segment the lane `from` > `to` of `sideId` laid (LaneNetwork names each "<side>/<from>><to>#n" after the lane that laid it; longest
        // lanes first, so the tutorial's Istanbul–Sinop lane, ours longest, lays the whole of its own), read from the mission's saved id alone.
        private static bool OnLane(string segmentId, string sideId, string from, string to) =>
            segmentId != null && segmentId.StartsWith($"{sideId}/{from}>{to}#", StringComparison.Ordinal);

        // Lesson 11's last tick ("coverLane:{bravo}:{vp11}:istanbul:sinop"): the group on Cover a lane on that lane; the group lost, a flight of the
        // squadron covering it instead (the card's "patrol" aside says so); both lost, skipped once the lesson's notes are in.
        private static bool CoverLaneDone(CampaignState state, LessonDefinition lesson, string done)
        {
            string[] parts = Expand(state, done).Split(':');
            int[] ids = Ids(state, done);
            string side = state.PlayerSideId, from = parts[3], to = parts[4];
            TaskForce group = GroupOf(state, ids[0]);
            if (group != null && group.Ships.Count > 0)
                return group.Mission?.Kind == MissionKind.CoverLane && OnLane(group.Mission.SegmentId, side, from, to);
            if (!SquadronLost(state, ids[1]))
                return state.Flights.Any(f => f.SquadronId == ids[1] && f.Mission != null && OnLane(f.Mission.SegmentId, side, from, to));
            return NotesDone(state, lesson) && Skip(state, ids[1]);
        }

        // --- Lesson 12: the land war -------------------------------------------------------------------------------------------------------------

        // ((Lesson 12: done when a squadron of the player's supports a front) A squadron or carrier aircraft of his side on front support.
        private static bool Supporting(CampaignState state)
        {
            foreach (FrontSupport fs in state.FrontSupports)
                if (fs.SquadronId != 0 ? state.Squadron(fs.SquadronId) is Squadron s && state.IsPlayerSide(s.SideId)
                        : state.TaskForces.Any(t => state.IsPlayerSide(t.SideId) && t.Ships.Any(h => h.Id == fs.CarrierHullId)))
                    return true;
            return false;
        }

        // The lesson's air support order: none could be raised, or it ended before a squadron went.
        private static bool NoAirOrder(CampaignState state, LessonDefinition lesson)
        {
            LessonState l = state.Lesson;
            if (lesson.airSupport == null || l.AirSupportRefused != null)
                return lesson.airSupport != null;
            return l.AirSupportOrder != 0 && state.AdmiraltyOrders.FirstOrDefault(o => o.Id == l.AirSupportOrder)?.Status != OrderStatus.Active;
        }

        // Lesson 12's last tick: a squadron of his on a front; its squadron lost, or no order to fly: skipped once the Fronts window was read.
        private static bool FrontSupportDone(CampaignState state, LessonDefinition lesson, int squadron)
        {
            if (Supporting(state))
                return true;
            if (!NotesDone(state, lesson))
                return false;
            if (SquadronLost(state, squadron))
                return Skip(state, squadron);
            return NoAirOrder(state, lesson);
        }

        // ((Lesson 12 assigns VMFA-314 to Thrace; FRONT SUPPORT takes only a front with an Air support order running, FrontSupports.Begin,
        // and the lessons make no offers) The order put under way once as the lesson starts, with no offer and no paper (Admiralty.RaiseAirSupport),
        // or one of his already running on that front taken; a refusal kept (the lesson's last part skipped on it). True if it did either.
        private static bool RaiseAirSupport(CampaignState state, CampaignSim sim, LessonDefinition lesson)
        {
            LessonState l = state.Lesson;
            if (l.AirSupportOrder != 0 || l.AirSupportRefused != null)
                return false;
            // With the lesson's squadron lost there is nobody to fly it: no order is started (it would only fail on him later),
            // and the lesson's last part is skipped by the squadron's own sentence (FrontSupportDone).
            if (lesson.tasks.FirstOrDefault(t => t.done.StartsWith("frontSupport:", StringComparison.Ordinal)) is LessonTaskDefinition support
                && SquadronLost(state, Ids(state, support.done)[0]))
            {
                l.AirSupportRefused = "No squadron to fly it.";
                return true;
            }
            AdmiraltyOrder running = state.AdmiraltyOrders.FirstOrDefault(o => o.IsAirSupport && o.Status == OrderStatus.Active && o.SiteFrontId == lesson.airSupport && state.IsPlayerSide(o.SideId));
            var (order, refused) = running != null ? (running, (string)null) : sim.Admiralty.RaiseAirSupport(lesson.airSupport);
            if (order != null)
                l.AirSupportOrder = order.Id;
            else
                l.AirSupportRefused = refused ?? "The Admiralty could not order air support.";
            return true;
        }

        // --- Lesson 13: the yard --------------------------------------------------------------------------------------------------------------------

        // A lesson whose last part is an order placed in the Shipyard.
        private static bool Orders(LessonDefinition lesson) => lesson.tasks.Any(t => t.done == "ordered");

        // ((The player must ALWAYS be able to order: the lesson tops his points up to exactly that price, with no price changes) Once, as the
        // lesson starts: the cheapest ship the Shipyard's Ships tab offers him (Shipyards.CheapestShip) and its price kept for the card; his points
        // below it raised to it, the difference kept for the card's sentence. No class to order: kept as none (the lesson ends on it). True if read.
        private static bool TopUp(CampaignState state, CampaignSim sim)
        {
            LessonState l = state.Lesson;
            if (l.YardRead)
                return false;
            l.YardRead = true;
            var (entry, cost) = sim.Shipyards.CheapestShip(state.PlayerSideId);
            if (entry == null)
                return true;
            l.YardClass = sim.Shipyards.NameOf(entry);
            l.YardPrice = cost;
            int points = state.PointsOf(state.PlayerSideId);
            if (points < cost)
            {
                l.Released = cost - points;
                state.Points[state.PlayerSideId] = cost;
            }
            return true;
        }

        // A lesson's words with their figures: "{cheapest}" and "{price}" (lesson 13's ship), "{n}" (the points it released), "{reembark}" and
        // "{reembarkPort}" (Invasions' hours to take battalions aboard again at a depot or naval base, and at any other port).
        private static string Words(CampaignState state, string text)
        {
            if (text == null || text.IndexOf('{') < 0)
                return text;
            LessonState l = state.Lesson;
            return text.Replace("{cheapest}", l.YardClass ?? "cheapest class").Replace("{price}", l.YardPrice.ToString("N0", System.Globalization.CultureInfo.InvariantCulture))
                .Replace("{n}", l.Released.ToString("N0", System.Globalization.CultureInfo.InvariantCulture))
                .Replace("{reembark}", Invasions.ReembarkHours.ToString("0", System.Globalization.CultureInfo.InvariantCulture))
                .Replace("{reembarkPort}", Invasions.ReembarkPortHours.ToString("0", System.Globalization.CultureInfo.InvariantCulture));
        }

        // --- Lesson 7: the special forces' insertion ------------------------------------------------------------------------------------------

        // ((Lesson 7: a special-forces insertion by submarine near Novorossiysk; the lesson raises exactly one, "offer: true", so its
        // paper opens as any order's) The lesson's order raised once, as it starts: the named group made his own first (Admiralty.RaiseInsertion
        // takes "only boats he orders himself": a group his commander runs is taken back, as his own Move would, CommandTree.Detach), then offered
        // with its paper. Nothing while the group is lost (the ticks skip the lesson); a refusal kept (the lesson ends on it). True if it did either.
        private static bool Raise(CampaignState state, CampaignSim sim, LessonDefinition lesson)
        {
            LessonState l = state.Lesson;
            if (l.InsertionOrder != 0 || l.InsertionRefused != null || lesson.insertion == null)
                return false;
            TaskForce group = GroupOf(state, IdOf(state, lesson.insertion.group));
            if (group == null || group.Ships.Count == 0)
                return false;
            if (state.Command?.Automatic(group.Id) == true)
                state.Command.Detach(state, group.Id);
            var (order, refused) = sim.Admiralty.RaiseInsertion(group.Id, lesson.insertion.@base, offer: true);
            if (order != null)
                l.InsertionOrder = order.Id;
            else
                l.InsertionRefused = refused ?? "The Admiralty could not raise the order.";
            return true;
        }

        // The lesson's insertion order, or null (not raised, or pruned).
        public static AdmiraltyOrder InsertionOrder(CampaignState state) =>
            state?.Lesson == null || state.Lesson.InsertionOrder == 0 ? null : state.AdmiraltyOrders.FirstOrDefault(o => o.Id == state.Lesson.InsertionOrder);

        private static bool InsertionOver(SealStage stage) => stage is SealStage.Done or SealStage.Part or SealStage.Failed or SealStage.Withdrawn or SealStage.Declined or SealStage.Lapsed;

        // Lesson 7's ticks: ACCEPT pressed (the order past its offer); the boat at sea in the order's ring or her course ending in it; the order ended
        // in any way (carried out, in part, failed, declined, lapsed, withdrawn; broken off or left early is no end, the order open).
        // The group lost: that part skipped with its sentence; the order refused: the lesson ends on it.
        private static bool InsertionDone(CampaignState state, LessonDefinition lesson, string kind)
        {
            LessonState l = state.Lesson;
            if (l.InsertionRefused != null)
                return true;
            int groupId = IdOf(state, lesson.insertion.group);
            TaskForce group = GroupOf(state, groupId);
            bool lost = group == null || group.Ships.Count == 0;
            SealStage stage = Admiralty.StageOf(state, l.InsertionOrder);
            if (InsertionOver(stage))
                return true;
            if (lost)
                return Skip(state, groupId);
            switch (kind)
            {
                case "insertionAccepted":
                    return stage is SealStage.UnderWay or SealStage.Started;
                case "insertionCourse":
                    if (stage == SealStage.Started)
                        return true;
                    if (!(InsertionOrder(state) is AdmiraltyOrder order) || stage != SealStage.UnderWay || !group.AtSea)
                        return false;
                    return GeoPoint.DistanceNm(group.Position, order.SealRing) <= Admiralty.SealStartNm
                           || group.Route.Count > 0 && GeoPoint.DistanceNm(group.Route[group.Route.Count - 1].Point, order.SealRing) <= Admiralty.SealStartNm;
                default:
                    return false;
            }
        }

        // How lesson 7 ended: carried out, in part, blown or lost before the team went ("failed"), out of time ("late": failed at its deadline),
        // declined, its offer lapsed, withdrawn, or the order refused; null: the boat lost, said by its sentence.
        private static string InsertionEnding(CampaignState state)
        {
            if (state.Lesson.InsertionRefused != null)
                return LessonsDefinition.EndRefused;
            switch (Admiralty.StageOf(state, state.Lesson.InsertionOrder))
            {
                case SealStage.Done: return LessonsDefinition.EndDone;
                case SealStage.Part: return LessonsDefinition.EndPart;
                case SealStage.Failed: return InsertionOrder(state) is AdmiraltyOrder order && state.Now >= order.Deadline ? LessonsDefinition.EndLate : LessonsDefinition.EndFailed;
                case SealStage.Declined: return LessonsDefinition.EndDeclined;
                case SealStage.Lapsed: return LessonsDefinition.EndLapsed;
                case SealStage.Withdrawn: return LessonsDefinition.EndWithdrawn;
                default: return null;
            }
        }

        // --- Lesson 9: the air strike -------------------------------------------------------------------------------------------------------

        // The tick of `lesson` of this kind is ticked already.
        private static bool KindTicked(LessonDefinition lesson, LessonState l, string kind)
        {
            int at = lesson.tasks.FindIndex(t => t.done.StartsWith(kind + ":", StringComparison.Ordinal));
            return at >= 0 && l.Ticked.Contains(at);
        }

        // The base a tick names after its ids ("struck:{vmfa314}:varna").
        private static BaseDefinition BaseOfTick(CampaignState state, string done) => state.Base(done.Substring(done.LastIndexOf(':') + 1));

        // A strike report on `target` by his side since this lesson began (BaseStrikes' "AIR STRIKE ON VARNA").
        private static bool Struck(CampaignState state, BaseDefinition target) =>
            target != null && state.Reports.Any(r => r.StrikeOn == target.name && r.Striker != null && state.IsPlayerSide(r.Striker) && r.At >= state.Lesson.StepStartedAt);

        // Lesson 9's ticks: a flight of the squadron on Strike a base at the target; then its report, or (once its launch was ticked) none of its
        // flights left in the air or on the line: gone, or back with nothing done. The squadron lost before: skipped.
        private static bool StrikeDone(CampaignState state, LessonDefinition lesson, string kind, string done)
        {
            int squadron = Ids(state, done)[0];
            BaseDefinition target = BaseOfTick(state, done);
            if (kind == "struck")
            {
                if (Struck(state, target))
                    return true;
                if (KindTicked(lesson, state.Lesson, "launched") && !state.Flights.Any(f => f.SquadronId == squadron) && !state.PendingFlights.Any(p => p.SquadronId == squadron))
                    return true;
            }
            else if (state.Flights.Any(f => f.SquadronId == squadron && f.Mission?.Kind == MissionKind.StrikeBase && f.Mission.BaseId == target?.id))
                return true;
            return SquadronLost(state, squadron) && Skip(state, squadron);
        }

        // How lesson 9 ended: the strike reported; else its aircraft fewer than as the lesson began ("lost"), or back with nothing done.
        private static string StrikeEnding(CampaignState state, string done)
        {
            if (Struck(state, BaseOfTick(state, done)))
                return LessonsDefinition.EndStruck;
            int squadron = Ids(state, done)[0];
            int now = state.Squadron(squadron)?.Airframes.Count ?? 0;
            return state.Lesson.AircraftAtStart > 0 && now < state.Lesson.AircraftAtStart ? LessonsDefinition.EndLost : LessonsDefinition.EndBack;
        }

        // --- Lesson 10: the landing ----------------------------------------------------------------------------------------------------------

        private static bool Invading(TaskForce group, BaseDefinition target) => group?.Mission?.Kind == MissionKind.Invade && group.Mission.BaseId == target?.id;

        private static bool Taken(CampaignState state, BaseDefinition target) => target != null && state.IsPlayerSide(state.OwnerOf(target.id));

        // Lesson 10's ticks: the landing group on Invade at the target; the covering group on Cover a landing on it; the landing over (the write-up's
        // rule: the port ours, the group gone, or, once Invade was given, its mission no longer Invade there: a stall ashore or a Call off keeps
        // it). The covering group lost: its part skipped; the landing group lost before Invade: skipped, after it: an ending.
        private static bool LandingDone(CampaignState state, LessonDefinition lesson, string kind, string done)
        {
            int[] ids = Ids(state, done);
            TaskForce first = GroupOf(state, ids[0]);
            bool firstLost = first == null || first.Ships.Count == 0;
            switch (kind)
            {
                case "invading":
                {
                    BaseDefinition target = BaseOfTick(state, done);
                    if (Taken(state, target) || Invading(first, target))
                        return true;
                    return firstLost && Skip(state, ids[0]);
                }
                case "covering":
                    if (firstLost)
                        return Skip(state, ids[0]);
                    return first.Mission?.Kind == MissionKind.CoverLanding && first.Mission.TargetId == ids[1];
                default:
                {
                    BaseDefinition target = BaseOfTick(state, done);
                    if (Taken(state, target))
                        return true;
                    bool given = KindTicked(lesson, state.Lesson, "invading");
                    if (firstLost)
                        return given || Skip(state, ids[0]);
                    return given && !Invading(first, target);
                }
            }
        }

        // How lesson 10 ended: the port taken; the landing group gone; no battalion left aboard ("empty", read with the simulation); else called off
        // with its troops aboard (Invade can be given again).
        private static string LandingEnding(CampaignState state, LessonDefinition lesson, string done, CampaignSim sim)
        {
            if (Taken(state, BaseOfTick(state, done)))
                return LessonsDefinition.EndTaken;
            int id = Ids(state, done)[0];
            TaskForce group = GroupOf(state, id);
            // (Lost before Invade was given: skipped, said by its sentence; after it, an ending.)
            if (group == null || group.Ships.Count == 0)
                return state.Lesson.Skipped.Contains(LostLine(state, id)) ? null : LessonsDefinition.EndGone;
            return sim != null && sim.Invasions.Battalions(group) == 0 ? LessonsDefinition.EndEmpty : LessonsDefinition.EndCalled;
        }

        // --- The card's aside ---------------------------------------------------------------------------------------------------------------

        // ((Lessons 7 and 8) The lesson's asides whose case holds now, their keys joined by ",": "stoodOff", lesson 7's order open with its boat
        // stood off (broken off, or out of the battle with the team aboard: she must go beyond 12 nm and back); "watching", the team lesson 7 put
        // ashore still watching. ((Lessons 11 to 14) "patrol", lesson 11's group lost, the squadron its tick names to cover the lane instead; "landed",
        // the port of an earlier lesson's landing ours (its front in Bulgaria); "airSupport", this lesson's air support order under way.) Null: none.
        private static string AsideOf(CampaignState state, LessonDefinition lesson)
        {
            if (lesson.asides == null || lesson.asides.Count == 0)
                return null;
            List<string> holding = null;
            foreach (string key in lesson.asides.Keys)
                if (AsideHolds(state, lesson, key))
                    (holding ??= new List<string>()).Add(key);
            return holding == null ? null : string.Join(",", holding);
        }

        private static bool AsideHolds(CampaignState state, LessonDefinition lesson, string key)
        {
            LessonState l = state.Lesson;
            switch (key)
            {
                case LessonsDefinition.AsideStoodOff:
                    return InsertionOrder(state) is AdmiraltyOrder order && order.Status == OrderStatus.Active && order.SealStoodOff;
                case LessonsDefinition.AsideWatching:
                    return l.InsertionOrder != 0 && state.Seal != null && state.Seal.ReconOrderId == l.InsertionOrder && state.Now < state.Seal.ReconUntil;
                case LessonsDefinition.AsidePatrol:
                {
                    if (!(lesson.tasks.FirstOrDefault(t => t.done.StartsWith("coverLane:", StringComparison.Ordinal)) is LessonTaskDefinition cover))
                        return false;
                    int[] ids = Ids(state, cover.done);
                    return !(GroupOf(state, ids[0]) is TaskForce group && group.Ships.Count > 0) && !SquadronLost(state, ids[1]);
                }
                case LessonsDefinition.AsideLanded:
                    return Data(state).steps.SelectMany(s => s.tasks).Any(t => t.done.StartsWith("landed:", StringComparison.Ordinal) && Taken(state, BaseOfTick(state, t.done)));
                case LessonsDefinition.AsideAirSupport:
                    return l.AirSupportOrder != 0 && state.AdmiraltyOrders.FirstOrDefault(o => o.Id == l.AirSupportOrder)?.Status == OrderStatus.Active;
            }
            return false;
        }

        private static TaskForce GroupOf(CampaignState state, int id)
        {
            if (id == 0)
                return null;
            foreach (TaskForce t in state.TaskForces)
                if (t.Id == id)
                    return t;
            return null;
        }

        // A named squadron gone, or with no aircraft left.
        private static bool SquadronLost(CampaignState state, int id) => !(state.Squadron(id) is Squadron s) || s.Airframes.Count == 0;

        // The part about the unit `id` skipped: its sentence kept for the card, once. Always true (the tick counts as done).
        private static bool Skip(CampaignState state, int id)
        {
            string line = LostLine(state, id);
            if (!state.Lesson.Skipped.Contains(line))
                state.Lesson.Skipped.Add(line);
            return true;
        }

        // The sentence for the named unit `id` lost.
        private static string LostLine(CampaignState state, int id)
        {
            string name = state.Lesson.Ids.FirstOrDefault(n => n.Value == id).Key;
            LessonsDefinition data = Data(state);
            string full = name == null ? "A unit" : data.groups.TryGetValue(name, out string g) ? g : data.squadrons.TryGetValue(name, out string s) ? s : name;
            return (data.lost ?? "{name} has been lost, so this part of the lesson is skipped.").Replace("{name}", full);
        }

        private static GeoPoint MarkPoint(LessonDefinition lesson) => new GeoPoint(lesson.mark.lat, lesson.mark.lon);

        private static bool InMark(LessonDefinition lesson, GeoPoint at) => lesson.mark != null && GeoPoint.DistanceNm(at, MarkPoint(lesson)) <= lesson.mark.nm;

        // --- The scripted pair -----------------------------------------------------------------------------------------------------------------

        // The pair's group, or null (not placed, let go, or gone).
        public static TaskForce Pair(CampaignState state) => state?.Lesson == null ? null : GroupOf(state, state.Lesson.ScriptedGroup);

        private static bool PairGone(CampaignState state) => state.Lesson.ScriptedGroup != 0 && (!(Pair(state) is TaskForce g) || g.Ships.Count == 0);

        // Met: in a contact of ours (Watch noted it).
        private static bool Met(CampaignState state) => state.Lesson.EngagementId != 0;

        // Seen by any unit of ours since it was placed (the fog's sweep wrote it into our intelligence); without the fog nothing is "seen" until
        // it is met. (Seen by ANY unit of the player's, so a satellite pass is not the player's find; a unit's later
        // sighting writes its own source over the pass's, Detection.Sweep.)
        private static bool Seen(CampaignState state) =>
            state.Definition.fogOfWar && state.IntelOf(state.PlayerSideId).Contacts.TryGetValue(state.Lesson.ScriptedGroup, out Contact c) && c.LastSeen >= state.Lesson.ScriptedAt
            && (c.Source == null || !c.Source.StartsWith(Intel.SatelliteOrbits.SourcePrefix, StringComparison.Ordinal));

        // The pending contact holds the pair: its id kept (the first only), for lesson 6's "settled" and its ending.
        private static bool Watch(CampaignState state)
        {
            LessonState l = state.Lesson;
            if (l.ScriptedGroup == 0 || l.EngagementId != 0 || l.ScriptedReleased || !(state.PendingEngagement is Engagement contact))
                return false;
            foreach (Mover m in contact.Contacts)
                if (m.Id == l.ScriptedGroup)
                {
                    l.EngagementId = contact.Id;
                    return true;
                }
            return false;
        }

        // ((The two scripted missile boats are placed when lesson 5 starts, 100 to 200 nm from Alpha in open sea) The pair
        // made at the data's point as HiddenSubs.Make and the cast make a group: its hulls of the data's classes named, in their class's loadout
        // of the year, filled, homed on its port; no route, no task. Its id kept. Null: none placed (placed already, or no class known).
        public static TaskForce PlaceContact(CampaignState state, IUnitCatalog catalog)
        {
            LessonContactDefinition data = Data(state)?.contact;
            LessonState lesson = state?.Lesson;
            if (data == null || lesson == null || lesson.ScriptedGroup != 0 || catalog == null || !(state.Base(data.home) is BaseDefinition home))
                return null;
            var group = new TaskForce
            {
                Id = state.NextId(), Name = data.name, SideId = data.side, Position = new GeoPoint(data.lat, data.lon), SailedFrom = home.id, SailedAt = state.Now,
            };
            foreach (string spec in data.units)
            {
                var (unit, count) = ForceDefinition.ParseUnit(spec);
                if (!(catalog.Ship(unit) is ShipSpec ship))
                    continue;
                for (int i = 0; i < count; i++)
                {
                    var hull = new Hull { Id = state.NextShipId(), UnitIni = unit, HomeId = home.id };
                    Shipyards.NameHull(state, catalog, hull, data.side);
                    Shipyards.HullLoadout(catalog, hull, state.Now.Year);
                    Logistics.Fill(hull, ship);
                    group.Ships.Add(hull);
                }
            }
            if (group.Ships.Count == 0)
                return null;
            group.SpeedKnots = Logistics.SpeedOf(group, catalog);
            group.Nation = Flags.OfTaskForce(state, catalog, group, state.NationOf(data.side, home.nation));
            state.TaskForces.Add(group);
            lesson.ScriptedGroup = group.Id;
            lesson.ScriptedAt = state.Now;
            return group;
        }

        // ((Lesson 5's fallback) The search plane lost before it found the pair: the pair reported by a merchant ship, put into our intelligence
        // where it is, so Alpha can sail at it.
        private static void Report(CampaignState state)
        {
            LessonState l = state.Lesson;
            l.Reported = true;
            if (!(Pair(state) is TaskForce pair) || !state.Definition.fogOfWar)
                return;
            var contact = new Contact
            {
                MoverId = pair.Id, Kind = ContactKind.Surface, Position = pair.Position, LastSeen = state.Now, Count = pair.Ships.Count,
                Source = "a merchant ship's report", FixPosition = pair.Position, FixTime = state.Now,
            };
            state.IntelOf(state.PlayerSideId).Contacts[pair.Id] = contact;
        }

        // ((They go home when lesson 6 ends, or are removed if untouched) The pair let go: met, sent home on the game
        // master's homeward path (Rhythm.SendHome; the held round keeps it going there); never met, taken off the map. Once.
        private static void ReleasePair(CampaignState state)
        {
            LessonState l = state.Lesson;
            if (l.ScriptedGroup == 0 || l.ScriptedReleased)
                return;
            l.ScriptedReleased = true;
            if (!(Pair(state) is TaskForce pair) || pair.Ships.Count == 0)
                return;
            state.AiSides.TryGetValue(pair.SideId, out SideAiState ai);
            if (Met(state))
            {
                if (ai != null && pair.AtSea)
                    Rhythm.SendHome(state, ai, pair);
                return;
            }
            ai?.Tasks.RemoveAll(t => t.MoverId == pair.Id);
            foreach (Hull hull in pair.Ships)
                HullNames.Removed(state, pair.SideId, hull);
            foreach (SideIntel intel in state.Intel.Values)
                intel.Contacts.Remove(pair.Id);
            state.TaskForces.Remove(pair);
        }

        // --- The end -----------------------------------------------------------------------------------------------------------------------------

        // ((The last page's "Free play"; no skip, everything unlocked) The lessons end: the enemy's hold lifted (AI/Hold.Lift, while
        // they still run, so a front the player's landing opened opens with the others), the pair let go, nothing locked from now on. What the
        // lift did, or why nothing was done.
        public static string Finish(CampaignState state, LandFronts fronts)
        {
            if (state?.Lesson == null || Count(state) == 0)
                return "This campaign has no lessons.";
            if (state.Lesson.Finished)
                return "The lessons are already over.";
            string lifted = Hold.Lift(state, fronts);
            ReleasePair(state);
            state.Lesson.Finished = true;
            state.Lesson.Opened = null;
            // ((Lessons 11 to 14: the last page says "the Admiralty starts making offers") Admiralty.HoldsOffers reads the lessons running and this
            // switch (the SEAL branch's hold on the offers): both off now.
            state.OffersHeld = false;
            return lifted;
        }

        // --- The card ----------------------------------------------------------------------------------------------------------------------------

        // What the lesson card shows now (made on demand: the UI asks when Check or Note said something changed), or null when no lessons run.
        public static LessonCard Card(CampaignState state)
        {
            if (!Running(state))
                return null;
            LessonsDefinition data = Data(state);
            LessonState l = state.Lesson;
            var card = new LessonCard
            {
                Count = data.steps.Count, Number = Math.Min(l.Step, data.steps.Count), Name = data.title, Hidden = l.Hidden,
                Ending = EndingText(state), Skipped = l.SkippedBefore.Concat(l.Skipped).Distinct().ToList(),
            };
            if (Current(state) is LessonDefinition lesson)
            {
                card.Header = $"LESSON {l.Step} OF {data.steps.Count}";
                card.Title = lesson.title;
                // ((Lessons 7 and 8) The asides that hold now after the lesson's own sentences.) ((Lessons 11 to 14) Its figures filled in (Words), and
                // lesson 13's sentence on the points it released.)
                string text = Words(state, lesson.text);
                if (l.Aside != null && lesson.asides != null)
                    foreach (string key in l.Aside.Split(','))
                        if (lesson.asides.TryGetValue(key, out string aside))
                            text += " " + aside;
                if (lesson.released != null && l.Released > 0)
                    text += " " + Words(state, lesson.released);
                card.Text = text;
                card.Short = lesson.@short;
                for (int i = 0; i < lesson.tasks.Count; i++)
                    card.Tasks.Add((Words(state, lesson.tasks[i].text), l.Ticked.Contains(i)));
                card.BattleControls = lesson.battleControls?.ToList() ?? new List<string>();
                card.Mark = lesson.mark;
                card.Bases = lesson.bases?.ToList() ?? new List<string>();
            }
            else
            {
                card.LastPage = true;
                // (("LESSONS 6 OF 6" read oddly) Every lesson done, counted from the data.)
                card.Header = $"ALL {data.steps.Count} LESSONS DONE";
                card.Title = data.lastPage.title;
                card.Text = data.lastPage.text;
                card.Short = data.lastPage.title;
                card.Button = data.lastPage.button;
            }
            return card;
        }

        // The last finished lesson's ending, in its words, or null.
        public static string EndingText(CampaignState state)
        {
            LessonState l = state?.Lesson;
            if (l?.LastEnding == null || Data(state)?.Step(l.LastLesson) is not LessonDefinition ended)
                return null;
            return ended.endings != null && ended.endings.TryGetValue(l.LastEnding, out string text) ? text : null;
        }
    }

    // What the lesson card shows (Lessons.Card): "LESSON n OF Count" and the campaign's name ("First Command"), the title, two or three
    // sentences, the ticks, the last lesson's ending and the parts skipped, lesson 6's lines on the battle's controls, the map mark and the bases
    // bracketed; on the last page its text and button ("Free play").
    internal sealed class LessonCard
    {
        public int Number, Count;
        public string Header, Name, Title, Text, Short, Ending, Button;
        public bool LastPage, Hidden;
        public readonly List<(string Text, bool Done)> Tasks = new List<(string, bool)>();
        public List<string> Skipped = new List<string>(), BattleControls = new List<string>(), Bases = new List<string>();
        public LessonMarkDefinition Mark;
    }
}
