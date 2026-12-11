using System.Collections.Generic;

namespace DynamicCampaignMod.Core.State
{
    // (0.26, auto-resolve step 4) An auto-resolved battle's event log as its report keeps it (BattleReport.Log; Sim/BattleLogs.Store, from
    // the exchange's Sim/ExchangeLog), saved with it and rendered only when shown (BattleLogs.Render): the salvos merged by band, shooter
    // and weapon, each line of plain text fields, so that a hundred kept reports stay small in a save (no object, no reference id a line).
    // An older save's reports have none (null): "no report for this battle". Format: the meaning of the fields below; a later step that
    // adds to them (detection, step 5; breaking off, step 7) adds letters, never changes those already written.
    // - Units: "side|kind|sight|flight|name", by index: kind S a surface ship, U a submarine, A an aircraft, L a unit ashore; sight 0 never
    //   seen, 1 seen, 2 identified (Scoring.SightOf as the report took it; ours always 2); flight an aircraft's ("g<id>:<name>" its battle
    //   group, "c<carrier tag>" a carrier's wing aloft; empty for any other unit), by which an unidentified one is told; name its true
    //   name, shown only as the fog allows.
    // - Weapons: the weapons' names, by index (a CIWS, "ECM" and ((0.26, auto-resolve step 7b) "chaff"; "ECM and chaff" in a report saved
    //   before it) among them).
    // - Rows: "band;phase;shooter;weapon;rounds;side;results": band its key, ExchangeLog.KeyOf its range ((0.26, auto-resolve step 6); a report saved before it: the 4-band engine's index 0-3, which ExchangeLog.NmOf reads as 100/40/12/3; -1 in flight as the battle was left);
    //   phase a letter (BattleLogs.PhaseCodes); shooter a unit's index, -1 none (in flight: `side` then the side that fired it); weapon an
    //   index; results "fate:target:by:weapon:count" joined by commas, fate a letter (BattleLogs.FateCodes), target and by units' indices
    //   or -1, weapon an index or -1. ((0.26, battle viewer redesign) Then ";aims": the units its salvos were fired at (LogSalvo.Aim), indices
    //   joined by commas, empty for a defence's or none known; a row saved before has no such field.)
    // - Events: "band;kind;unit;percent": kind L lost, D damaged (percent: of its capacity, in all), H gone home, S detected (step 5:
    //   percent 1 seen, 2 identified), C contact lost, R radars on, (0.26, step 7) B broke off (told "Withdrew"), P scattered (a convoy's
    //   merchant), M missed its chance (an undetected submarine that could no longer catch the enemy), (0.26, battle viewer) Q radars off
    //   (the player's order).
    // - (0.26, battle viewer) Numbers: each unit's number as an unidentified enemy (an aircraft its flight's), 0 none, by index: given by
    //   first detection when stored (BattleLogs.Store), the same in the viewer, the report and the history. Null in a report saved before:
    //   numbered as the report then did (BattleLogs.Numbered).
    // - Bands: the bands fought, in order; Hours: how long the auto-resolved part lasted.
    // - A battle left early (Partial): the part played, PlayedHours long, and the units lost in it (PlayedLost, indices into Units: what the
    //   debrief read), before the rest auto-resolved.
    internal sealed class BattleLog
    {
        public int Format = 1;
        public readonly List<string> Units = new List<string>();
        public readonly List<string> Weapons = new List<string>();
        public readonly List<string> Rows = new List<string>();
        public readonly List<string> Events = new List<string>();
        public readonly List<int> Bands = new List<int>();
        public double Hours;
        public bool Partial;
        public double PlayedHours;
        public readonly List<int> PlayedLost = new List<int>();
        public List<int> Numbers;
        // ((0.26, battle viewer redesign) Where it began (ExchangeLog.StartNm: the real separation, null without one) and whether the
        // opening stand-off band was skipped: the report's timeline says why a band wasn't fought. A report saved before: null, false.)
        public double? StartNm;
        public bool OpeningSkipped;
        // ((0.26, auto-resolve 10d G: the honest range label) "band;nm;unit": a band whose range wasn't where the forces really were (ExchangeLog.Real),
        // the real distance to the nearest enemy ship, submarine or unit ashore held (nm to a thousandth; -1 none held) and that unit's index (-1
        // none). The timeline shows it instead of the band's range. A report saved before: empty, every band by its range as then.
        // ((10d D) Then ";group": how many of that unit's group were in the fight (the report's "<unit> group"); a line saved before has none:
        // the unit alone.)
        public readonly List<string> Real = new List<string>();
        // ((0.26, auto-resolve 10d G) "band;nm": a band fought at a range its key doesn't say (ExchangeLog.Ranges: one fought as the range
        // opened, a pursuit band), nm to a thousandth. A report saved before: empty, such a band by its key as then.
        public readonly List<string> Ranges = new List<string>();
        // ((0.26, auto-resolve 10d D: the EW section) Whether the EW below was kept (a report saved before: false, its EW panel "no EW data").
        // Jams: "band;side;units;wing;standoff;radars", a side's escort jamming in a band (ExchangeLog.Jams): its side's id, its escort jammers
        // in the fight (units' indices joined by commas), its carriers' EW aircraft covering from aboard ("<name>*<count>" joined by "|"),
        // how far off they stand (nm), each enemy radar it cut ("<unit>:<reach nm>:<burn-through nm>" joined by commas). Decoys: "unit;rounds",
        // a unit's decoy rounds used (a ship's chaff, an aircraft's flares and chaff). (The SAM radars an anti-radiation hit knocked out are
        // Events of kind X; what each countermeasure stopped, the rows' results: Decoyed by ECM or chaff, Missed by "jammer", "flares" or
        // "chaff".)
        public bool Ew;
        public readonly List<string> Jams = new List<string>();
        public readonly List<string> Decoys = new List<string>();
        // ((Rework Q3.2) Files: each unit's "unitIni|nation" by index (Store: its true file, its battle flag; shown only as the fog allows, as
        // its name), the report's damaged rows' profiles. Null in a report saved before: those rows' placeholder (the kind's symbol).)
        public List<string> Files;
    }
}
