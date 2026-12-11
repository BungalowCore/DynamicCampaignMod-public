using System;
using System.Collections.Generic;
using System.Linq;

namespace DynamicCampaignMod.Core.Sim
{
    // (Rework M1f-3b; (Rework M1g-3b) titled "Options" again) The Options' Clock and alerts tab, pure: one table of events grouped Battle,
    // Command, and Bases, supply and fronts, each with a Pause switch (the clock running at normal speed: ModOptions' PauseOn*) and a Stop
    // fast-forward switch (StopOn*), a cell empty where the event has no such switch and locked where it always happens (contacts always
    // pause; a war-will threshold, a peace offer, a base lost, our landing ashore or beaten always stop: FastForwardStops.Always); and the
    // presets Few interruptions, Standard (today's defaults), Hands-on, Custom (any other mix). Every PauseOn* and StopOn* switch is in the table
    // once (tested). UI/Strategy/OptionsViewModel binds it; Game/Session/ModOptions reads and writes the switches (Switches, Apply).
    internal static class StandingOrders
    {
        // Every switch of the table, by ModOptions' field.
        internal enum Switch
        {
            PauseOnAlerts,
            PauseOnRaids,
            PauseOnAdmiralty,
            PauseOnBattles,
            PauseOnSupply,
            PauseOnFleet,
            PauseOnAir,
            StopOnImportantBattle,
            StopOnAdmiralty,
            StopOnBaseAttacked,
            StopOnRaids,
            StopOnAnyContact,
            StopOnConvoysAndLanes,
            StopOnGroups,
            StopOnDeliveries,
            StopOnFronts,
            StopOnBaseThreatened,
            StopOnCommanderNeedsOrders,
        }

        public static readonly Switch[] All = (Switch[])Enum.GetValues(typeof(Switch));

        // A set of the switches (ModOptions' values copied, or a preset's).
        internal sealed class Switches
        {
            private readonly HashSet<Switch> _on = new HashSet<Switch>();

            public bool this[Switch s]
            {
                get => _on.Contains(s);
                set
                {
                    if (value)
                        _on.Add(s);
                    else
                        _on.Remove(s);
                }
            }

            public static Switches Of(params Switch[] on)
            {
                var switches = new Switches();
                foreach (Switch s in on)
                    switches[s] = true;
                return switches;
            }

            public bool SameAs(Switches other) => All.All(s => this[s] == other[s]);
        }

        // A cell of the table: the switch it sets (null: none, or locked), whether it always happens (shown on, greyed).
        internal sealed class Cell
        {
            public Switch? Switch;
            public bool Always;
            public bool Empty => Switch == null && !Always;
        }

        internal sealed class Event
        {
            // ((Rework M1g-3b) Its kind for the Last stops, kept in saves: LastStops' keys.)
            public string Key;
            public string Group, Name, Detail;
            // The dot's colour: battle red, raids amber, command orange, supply and fronts blue.
            public string Colour;
            public Cell Pause, Stop;
        }

        public const string Battle = "BATTLE", Command = "COMMAND", BasesSupplyFronts = "BASES, SUPPLY AND FRONTS";
        private const string Red = "#FFFF6B5E", Amber = "#FFEFB23A", Orange = "#FFF0A030", Blue = "#FF6FB7FF";

        private static Cell On(Switch s) => new Cell { Switch = s };
        private static readonly Cell AlwaysCell = new Cell { Always = true }, None = new Cell();

        // The table, in the order shown.
        public static readonly IReadOnlyList<Event> Events = new List<Event>
        {
            new Event { Group = Battle, Colour = Red, Key = LastStops.Contact, Name = "A contact with the enemy", Detail = "every meeting with an enemy group; it always pauses and waits for you",
                Pause = AlwaysCell, Stop = On(Switch.StopOnAnyContact) },
            new Event { Group = Battle, Colour = Red, Key = LastStops.ImportantBattle, Name = "An important battle", Detail = "a carrier or a ship of 20,000 t, a landing, 10 or more of ours, your flagship in Career",
                Pause = AlwaysCell, Stop = On(Switch.StopOnImportantBattle) },
            new Event { Group = Battle, Colour = Red, Key = LastStops.Results, Name = "Battle results", Detail = "a battle's or an auto-resolve's outcome, told as a toast",
                Pause = On(Switch.PauseOnBattles), Stop = None },
            new Event { Group = Battle, Colour = Amber, Key = LastStops.Raids, Name = "Raids inbound", Detail = "an enemy strike seen flying at a base of yours: time to send fighters",
                Pause = On(Switch.PauseOnRaids), Stop = On(Switch.StopOnRaids) },
            new Event { Group = Battle, Colour = Amber, Key = LastStops.Air, Name = "Air news", Detail = "flights back, losses, strikes",
                Pause = On(Switch.PauseOnAir), Stop = None },
            new Event { Group = Command, Colour = Orange, Key = LastStops.Admiralty, Name = "Admiralty orders and reports", Detail = "an order or operation offered, a phase begun, one of yours ended",
                Pause = On(Switch.PauseOnAdmiralty), Stop = On(Switch.StopOnAdmiralty) },
            new Event { Group = Command, Colour = Orange, Key = LastStops.NeedsOrders, Name = "A task force needs orders", Detail = "its order done or impossible: it waits for you",
                Pause = None, Stop = On(Switch.StopOnCommanderNeedsOrders) },
            new Event { Group = Command, Colour = Orange, Key = LastStops.Groups, Name = "A group idle or running low", Detail = "no course and no mission, 25 % fuel or 30 % of its weapons left",
                Pause = None, Stop = On(Switch.StopOnGroups) },
            new Event { Group = Command, Colour = Orange, Key = LastStops.Fleet, Name = "Fleet news and deliveries", Detail = "arrivals, repairs, new ships, aircraft and troops, airlifts",
                Pause = On(Switch.PauseOnFleet), Stop = On(Switch.StopOnDeliveries) },
            new Event { Group = Command, Colour = Orange, Key = LastStops.War, Name = "The war and your career", Detail = "a war-will threshold, a peace offer, a citation (unless award windows are off), HQ's papers",
                Pause = AlwaysCell, Stop = AlwaysCell },
            new Event { Group = BasesSupplyFronts, Colour = Amber, Key = LastStops.Alerts, Name = "Alerts: landings and bases lost", Detail = "an enemy landing, a base lost, our landing ashore or beaten",
                Pause = On(Switch.PauseOnAlerts), Stop = AlwaysCell },
            new Event { Group = BasesSupplyFronts, Colour = Amber, Key = LastStops.BaseAttacked, Name = "A base of ours attacked", Detail = "a strike or a bombardment on one of our bases",
                Pause = None, Stop = On(Switch.StopOnBaseAttacked) },
            new Event { Group = BasesSupplyFronts, Colour = Amber, Key = LastStops.BaseThreatened, Name = "A base threatened by the front", Detail = "ships in its port should sail within 24 h",
                Pause = None, Stop = On(Switch.StopOnBaseThreatened) },
            new Event { Group = BasesSupplyFronts, Colour = Blue, Key = LastStops.Fronts, Name = "The fronts move", Detail = "a key city taken or lost, a front opened, won or lost",
                Pause = None, Stop = On(Switch.StopOnFronts) },
            new Event { Group = BasesSupplyFronts, Colour = Blue, Key = LastStops.Supply, Name = "Supply, convoys and lanes", Detail = "fuel and stocks low, a convoy or a sea lane attacked",
                Pause = On(Switch.PauseOnSupply), Stop = On(Switch.StopOnConvoysAndLanes) },
        };

        // ---- The presets ----

        internal enum Preset
        {
            FewInterruptions,
            Standard,
            HandsOn,
            Custom,
        }

        public static string Name(Preset preset) => preset switch
        {
            Preset.FewInterruptions => "Few interruptions",
            Preset.Standard => "Standard",
            Preset.HandsOn => "Hands-on",
            _ => "Custom",
        };

        public static string Tip(Preset preset) => preset switch
        {
            Preset.FewInterruptions => "The clock pauses only for alerts (landings, bases lost) and contacts; a fast-forward stops only for an important battle and what always stops it.",
            Preset.Standard => "The defaults: pauses for alerts, raids and the Admiralty; a fast-forward stops for an important battle, the Admiralty, a base threatened and a task force needing orders.",
            Preset.HandsOn => "Everything pauses the clock and stops a fast-forward, but a contact of any size (that one only pauses).",
            _ => "Your own mix: change any switch below.",
        };

        // A preset's switches (Custom: none, it has no switches of its own).
        public static Switches Of(Preset preset) => preset switch
        {
            Preset.FewInterruptions => Switches.Of(Switch.PauseOnAlerts, Switch.StopOnImportantBattle),
            Preset.Standard => Switches.Of(Switch.PauseOnAlerts, Switch.PauseOnRaids, Switch.PauseOnAdmiralty,
                Switch.StopOnImportantBattle, Switch.StopOnAdmiralty, Switch.StopOnBaseThreatened, Switch.StopOnCommanderNeedsOrders),
            Preset.HandsOn => Switches.Of(All.Where(s => s != Switch.StopOnAnyContact).ToArray()),
            _ => null,
        };

        // The preset the switches are, else Custom.
        public static Preset Match(Switches switches)
        {
            foreach (Preset preset in new[] { Preset.FewInterruptions, Preset.Standard, Preset.HandsOn })
                if (Of(preset).SameAs(switches))
                    return preset;
            return Preset.Custom;
        }
    }
}
