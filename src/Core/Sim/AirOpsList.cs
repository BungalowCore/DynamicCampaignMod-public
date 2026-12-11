using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.State;

namespace DynamicCampaignMod.Core.Sim
{
    // ((Rework Q2.2) The texts of the shared AIR OPS window (UI/AirBase/AirOps.xaml,
    // AirOpsViewModel) for a field and for a carrier, worked out from the state alone so the window and its tests say the same: a type's line
    // in the type list, a loadout card's lines, the KPIs, the flight line's tags and lines. Nothing here is invented: every figure is the
    // campaign's (the game's ranges, cruise and times, the stocks and the magazine, the deck cycle).
    internal static class AirOpsList
    {
        // The window's height in the content's units at 1080p, 100 % (about 1100 x 760); less where the screen is smaller.
        public const double Width = 1100, Height = 760;

        // ((The bottom bar's button stays, and a click raises one line) AIR OPS asked for at a
        // field the player's side does not hold (a port of ours whose airfield, drawn with it, fell to a land front): the line said through
        // the game's alert instead of a window that opens and is closed again at the next tick. Null: the field is ours (or there is none).
        public static string EnemyHeldText(CampaignState state, BaseDefinition field) =>
            field == null || state.IsPlayerSide(state.OwnerOf(field.id)) ? null : $"{field.name} is in enemy hands: no air operations from it.";

        // A field's type line: "14 · 10 ready · 2 airborne · 1 maintenance" (arming between ready and airborne when any; none of a part: left
        // out, the total always).
        public static string FieldLine(int total, int ready, int arming, int airborne, int maintenance)
        {
            string line = $"{total} · {ready} ready";
            if (arming > 0)
                line += $" · {arming} arming";
            if (airborne > 0)
                line += $" · {airborne} airborne";
            if (maintenance > 0)
                line += $" · {maintenance} maintenance";
            return line;
        }

        // A carrier's type lines: "24 aboard · 18 launchable", then "2 cooling · 4 arming · 4 airborne · 2 open" (empty when none; open: lost or sent away); a type that
        // fights in battles only: "4 · battles only".
        public static (string Line, string Second) DeckLines(CarrierAir.DeckType w)
        {
            if (!w.Flies)
                return ($"{w.Aboard} · battles only" + (w.Lost > 0 ? $" · {w.Lost} open" : ""), "");
            var parts = new List<string>(4);
            if (w.Cooling > 0)
                parts.Add($"{w.Cooling} cooling");
            if (w.Arming > 0)
                parts.Add($"{w.Arming} arming");
            if (w.Flying > 0)
                parts.Add($"{w.Flying} airborne");
            if (w.Lost > 0)
                parts.Add($"{w.Lost} open");
            return ($"{w.Aboard} aboard · {w.Launchable} launchable", string.Join(" · ", parts));
        }

        // A tanker type's line on a field: "tanker · 62 of 90 t of fuel to give each" (all alike), "tanker · 40-62 of 90 t of fuel to give"
        // (not), and why it can't load here when it can't.
        public static string TankerLine(IReadOnlyList<double> loads, TankerDefinition full, string waiting)
        {
            if (loads.Count == 0)
                return "";
            double least = loads.Min(), most = loads.Max();
            string line = Math.Round(least) == Math.Round(most) ? $"tanker · {Tankers.Describe(least, full)}{(loads.Count > 1 && least >= Tankers.EmptyT ? " each" : "")}"
                : $"tanker · {least:N0}-{most:N0}{(full != null ? $" of {full.fuelT:N0}" : "")} t of fuel to give";
            return waiting != null ? $"{line} · can't load here: {waiting}" : line;
        }

        // The combat radius off a range (the reserve kept, there and back).
        public static double Radius(double rangeNm) => rangeNm * (1 - AirOperations.ReserveFraction) / 2;

        // A loadout card's range line: "radius ≈ 600 nm · cruise 480 kn"; off a deck "deck radius ≈ 500 nm · cruise 480 kn".
        public static string RangeLine(AircraftSpec spec, double rangeNm, bool deck) =>
            $"{(deck ? "deck radius" : "radius")} ≈ {Radius(rangeNm):N0} nm · cruise {spec.CruiseKnots:N0} kn";

        // Its weapons and preparation: "4 AIM-7M, 4 AIM-9L · prep 40 min" ("no weapons · prep 20 min").
        public static string WeaponsLine(IUnitCatalog catalog, LoadoutSpec loadout) =>
            (loadout.Weapons.Count == 0 ? "no weapons" : string.Join(", ", loadout.Weapons.Select(w => $"{w.Value} {catalog.AmmoName(w.Key)}"))) + $" · prep {loadout.ReadyUpMinutes} min";

        // What arms it: "stocks here arm 12" ("99+"), "magazine arms 10" ("30+"), "jet fuel not counted" for a carrier that counts no magazine;
        // a store her magazine holds none of: "her magazine holds no AGM-88A".
        public const int MostCounted = 99, MostCountedDeck = 30;

        public static string ArmsLine(int armable, bool deck, bool counted, List<string> missing)
        {
            if (missing != null && missing.Count > 0)
                return $"her magazine holds no {Story.Join(missing)}";
            if (deck && !counted)
                return "magazine not counted";
            int most = deck ? MostCountedDeck : MostCounted;
            return $"{(deck ? "magazine arms" : "stocks here arm")} {(armable >= most ? $"{most}+" : armable.ToString())}";
        }

        // The card's whole rule in its tooltip: the times, the range, the fuel each aircraft takes (a field's), and the notes.
        public static string CardTip(AircraftSpec spec, LoadoutSpec loadout, double rangeNm, bool deck, TankerDefinition tanker)
        {
            string tip = $"Preparation {loadout.ReadyUpMinutes} min · maintenance {loadout.CoolDownMinutes} min · range {rangeNm:N0} nm · combat radius ≈ {Radius(rangeNm):N0} nm"
                         + $" · cruise {spec.CruiseKnots:N0} kn";
            tip += deck ? "\nEach aircraft's weapons are drawn from her magazine; jet fuel is not counted." : $"\nEach aircraft takes {loadout.FuelKg / 1000:0.#} t of fuel from the field's stock.";
            if (tanker != null && !deck)
                tip += $"\nTanker: {tanker.fuelT:N0} t of fuel for other aircraft, loaded here from the field's jet fuel (half kept in reserve).";
            if (deck && CarrierAir.BuddyTanker(loadout))
                tip += "\nNo refuelling on the campaign map; it refuels in a battle you play.";
            return tip;
        }

        // The KPIs. A field: BASED "n / limit" (FieldLimits.Based: all it holds against its limit) "aircraft" or "2 over the limit", READY "n" "n airborne", RUNWAY "open" or "out"
        // "until 5 Jun 02:00Z".
        public static (string Value, string Sub) Based(int based, int limit) => ($"{based} / {limit}", based > limit ? $"{based - limit} over the limit" : "aircraft");
        public static string BasedTip(int based, int limit) => $"{based} based here: in the air and in repair too, and those flying in. Its limit is {limit}, two-thirds of what the field holds. {FieldLimits.PastTheLimit}";
        public static (string Value, string Sub) Ready(int ready, int airborne) => ($"{ready}", airborne > 0 ? $"{airborne} airborne" : "none airborne");
        public static (string Value, string Sub) Runway(DateTime? outUntil, DateTime now) =>
            outUntil is DateTime until ? ("out", $"until {TimeText.At(until, now)}") : ("open", "");

        // A carrier: DECK "3 of 8" "launches this hour · next in 12 min", ABOARD "54 / 60" "6 open", MAGAZINE "68 %" or "not counted".
        public static (string Value, string Sub) Deck(int used, int cycle, DateTime? next, DateTime now) =>
            ($"{used} of {cycle}", "launches this hour" + (next is DateTime at ? $" · next in {Durations.Countdown(at, now)}" : ""));
        public static (string Value, string Sub) Aboard(int aboard, int full, int lost) => ($"{aboard} / {full}", lost > 0 ? $"{lost} open" : "full wing");
        public static (string Value, string Sub) Magazine(double? level) => level is double l ? ($"{l * 100:0} %", "") : ("not counted", "");

        // The flight line's tags (ARMING, ARMED, MAINTENANCE, COOLING, AIRBORNE; a relief's and an alert line's said in its line).
        public const string Arming = "ARMING", Armed = "ARMED", Maintenance = "MAINTENANCE", Cooling = "COOLING", Airborne = "AIRBORNE";
        // (Sim/Rebases) A rebase's: on the ground at its field, in the air, refuelling on the way.
        public const string Preparing = "PREPARING", Rebasing = "REBASING", StopOver = "STOP-OVER";

        // ((1.0.1 relief: flights had kept auto-launching after RTB, with no button to cancel arming) An arming row's button: Cancel stands
        // them down; on a relief's arming Stop (the station ended, as the relief's own row's Stop), on a front support's Recall (as the front's
        // row), on a field's alert line's Delete (the line deleted, as its row's Delete): each of those arms and launches again by itself after
        // a plain Cancel. A carrier's alert line keeps Cancel, as before.
        public enum PendingStop { Cancel, StopRelief, Recall, DeleteLine }

        public static PendingStop StopOf(PendingFlight pending, bool deck) =>
            pending.StationId != 0 ? PendingStop.StopRelief : pending.FrontSupportId != 0 ? PendingStop.Recall
            : pending.AlertLineId != 0 && !deck ? PendingStop.DeleteLine : PendingStop.Cancel;

        public const string CancelLabel = "Cancel", CancelTip = "Stand them down: weapons and fuel back where they came from";

        public static (string Label, string Tip) StopButton(PendingStop stop) => stop switch
        {
            PendingStop.StopRelief => ("Stop", "Stop relieving: these stand down; the flight on station finishes its patrol and goes home, and no relief follows"),
            PendingStop.Recall => ("Recall", "Recall from the front: these stand down, no new sorties launch, and a flight in the air turns for home at once"),
            PendingStop.DeleteLine => ("Delete", "Delete the alert line: its armed aircraft stand down, their weapons and fuel back into the stock, and no more launches at raids"),
            _ => (CancelLabel, CancelTip),
        };

        // A rebase preparing: "Viper 2 · to Hickam AFB · ready in 12 min", or why it can't go (`held`: a runway out).
        public static string RebaseLine(string callsign, string field, DateTime readyAt, DateTime now, string held) =>
            $"{callsign} · to {field} · {held ?? (readyAt <= now ? "taking off" : Durations.ReadyIn(readyAt, now))}";

        // An arming flight's line: "Viper 2 · Air superiority · ready to launch in 22 min" (to launch when it is armed), "... · ready in 22 min"
        // (held), "... · armed" once armed; a relief's or an alert line's named.
        // ((1.0.4) One given its mission on the ground (`order`: the mission's usual short name, MissionNames.Of): "Ram 1 ·
        // Strike · Strike Shanghai-Dachang AB when armed, ready in 31 min"; armed and waiting (its runway out, its field or deck closed): "... ·
        // Strike Shanghai-Dachang AB · armed" and the reason, as for LAUNCH.)
        public static string PendingLine(PendingFlight pending, DateTime now, string runwayOut, string order = null)
        {
            bool armed = pending.ReadyAt <= now;
            string what = pending.StationId != 0 ? "relief · " : pending.AlertLineId != 0 ? "alert line · " : "";
            string when = order != null ? (armed ? $"{order} · armed" : $"{order} when armed, {Durations.ReadyIn(pending.ReadyAt, now)}")
                : armed ? "armed" : pending.LaunchWhenReady ? $"launches when armed, {Durations.ReadyIn(pending.ReadyAt, now)}" : Durations.ReadyIn(pending.ReadyAt, now);
            return $"{pending.Callsign} · {what}{pending.LoadoutName} · {when}" + (pending.LaunchWhenReady && runwayOut != null ? $" · {runwayOut}" : "");
        }

        // ((1.0.4) A flight's row's Mission button: its tip; the MISSION panel's
        // Move chip that drops the order, and its tip.)
        public const string MissionLabel = "Mission", MissionTip = "Give it its mission now: it takes off on it as soon as it is armed.";
        public const string ClearOrderLabel = "Clear the order", ClearOrderTip = "It waits armed on the ground for orders, as after READY.";

        // The MISSION panel's Now line for a flight on the ground (in place of its fuel and weapons): "Now: Arming at JASDF Tsuiki · ready in
        // 31 min", "Now: Armed at USS Midway".
        public static string GroundNow(string at, DateTime readyAt, DateTime now) =>
            readyAt <= now ? $"Now: Armed at {at}" : $"Now: Arming at {at} · {Durations.ReadyIn(readyAt, now)}";

        // Its PREVIEW's "Takes off": "when armed, in 31 min", "at once".
        public const string TakesOffLabel = "Takes off";

        public static string TakesOff(DateTime readyAt, DateTime now) => readyAt <= now ? "at once" : $"when armed, in {Durations.Countdown(readyAt, now)}";

        // ((1.0.4) The take-off on an order given on the ground: "Ram 1 airborne from JASDF Tsuiki (Strike): flying to
        // strike Shanghai-Dachang AB." (`doing`: Missions.Describe; empty, a strike over at once: the line ends after the loadout.) ((One
        // line) Kept relieved, its station named after it as a relief's take-off line does (`station`: Reliefs.StationText).)
        public static string AirborneOnOrder(string callsign, string from, string loadout, string doing, string station = null) =>
            $"{callsign} airborne from {from} ({loadout})" + (string.IsNullOrEmpty(doing) ? "." : $": {doing}.") + (station != null ? $" {station}." : "");

        // ((1.0.4) Its order no longer possible as it is armed: "JASDF Tsuiki: Ram 1 is armed but can't fly its order:
        // Shanghai-Dachang AB is not the enemy's. It waits for orders (AIR OPS)." (`why`: the order's own refusal, OrderReason.)
        public static string OrderDroppedText(string at, string callsign, string why) =>
            $"{at}: {callsign} is armed but can't fly its order: {OrderReason(callsign, why)}. It waits for orders (AIR OPS).";

        // A refusal made to fit that sentence: a leading "Ram 1: " dropped, "Ram 1's " read "its " and "Ram 1 (A-7E) " or "Ram 1 " read "it ";
        // only its first sentence ("Untick Keep relieved to fly it once." is no advice for a flight he can't untick anything for: a
        // full stop and a space, not after a short capitalised word, "St." or "Capt."); no final stop; a lower-case start where it begins with a
        // plain word ("Only one of our groups..." → "only one of our groups..."), never a name ("Shanghai-Dachang AB is not the enemy's" stays).
        private static readonly string[] PlainStarts = { "Only", "None", "No", "Nothing", "That", "This", "The", "It", "Its", "A", "An", "Not", "Strikes", "Outside" };

        public static string OrderReason(string callsign, string why)
        {
            string reason = (why ?? "").Trim();
            if (!string.IsNullOrEmpty(callsign))
            {
                if (reason.StartsWith(callsign + ": ", StringComparison.Ordinal))
                    reason = reason.Substring(callsign.Length + 2);
                else if (reason.StartsWith(callsign + "'s ", StringComparison.Ordinal))
                    reason = "its " + reason.Substring(callsign.Length + 3);
                else if (reason.StartsWith(callsign + " ", StringComparison.Ordinal))
                {
                    string rest = reason.Substring(callsign.Length + 1);
                    // (A deck's refusal names the type after it: "Corsair 1 (A-7E Corsair II) has no air-to-air loadout".)
                    if (rest.StartsWith("(", StringComparison.Ordinal) && rest.IndexOf(") ", StringComparison.Ordinal) is int close && close > 0)
                        rest = rest.Substring(close + 2);
                    reason = "it " + rest;
                }
            }
            for (int at = reason.IndexOf(". ", StringComparison.Ordinal); at > 0; at = reason.IndexOf(". ", at + 2, StringComparison.Ordinal))
            {
                int start = reason.LastIndexOf(' ', at - 1) + 1;
                string word = reason.Substring(start, at - start);
                if (!(word.Length <= 4 && word.Length > 0 && char.IsUpper(word[0])))
                {
                    reason = reason.Substring(0, at);
                    break;
                }
            }
            reason = reason.TrimEnd('.', ' ');
            int space = reason.IndexOf(' ');
            string first = space < 0 ? reason : reason.Substring(0, space);
            if (PlainStarts.Contains(first))
                reason = char.ToLowerInvariant(reason[0]) + reason.Substring(1);
            return reason;
        }

        // Aircraft in maintenance or cooling down: "ready in 40 min", "ready in 40 min (all 1 h 20 min)" when they differ.
        public static string BackLine(DateTime first, DateTime last, DateTime now) =>
            first >= last.AddMinutes(-1) ? Durations.ReadyIn(first, now) : $"{Durations.ReadyIn(first, now)} (all {Durations.Countdown(last, now)})";

        // An airborne flight's line: "CAP over Miyako · fuel 63 %" (the mission's name, else en route / on station / returning), a tanker's load.
        public static string AirborneLine(string mission, Flight flight, string tanker) =>
            $"{mission} · fuel {100 * flight.FuelNm / Math.Max(1, flight.MaxFuelNm):N0} %" + (tanker != null ? $" · {tanker}" : "");

        // "4 × F-15C Eagle".
        public static string Count(IUnitCatalog catalog, int n, string unitIni) => $"{n} × {catalog.DisplayName(unitIni)}";

        // An alert line's state: "2 armed, 2 arming" (and "sends 2 a raid" in its own figure).
        public static string AlertLine(int armed, int held) => $"{armed} armed" + (held > armed ? $", {held - armed} arming" : "");

        // A section's count beside its title: "2 lines", "1 station".
        public static string Counted(int n, string one, string many) => $"{n} {(n == 1 ? one : many)}";
    }
}
