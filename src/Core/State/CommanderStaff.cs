using System;
using System.Collections.Generic;
using System.Linq;

namespace DynamicCampaignMod.Core.State
{
    // (Rework F4) Where a commander is: at a post (Active, its node's: CommandNode.PersonId), in the reserve pool (relieved commanders
    // go to a reserve pool), lost with their flagship, or one of the three offered for a vacant post (Candidate: not yet anyone's).
    internal enum CommanderStatus
    {
        Active,
        Reserve,
        Lost,
        Candidate,
        // ((Rework O5: a capture removes and replaces one) An enemy commander taken prisoner by the player's side (Sim/Rescues);
        // last, so no older value changes. The player's own captured commander stays Lost, his career's post ending "captured", as before.)
        Captured,
    }

    // ((Rework F4: earned traits by deeds; the thresholds in Data/traits.json) What a commander has done towards their earned traits,
    // counted from their battles and their units' work (Sim/Commanders): by the deed's key, as traits.json names it.
    internal sealed class CommanderDeeds
    {
        public double SubTonnage;
        public int SubsSunk, FirstDetections, Strikes, Screened, BreakOffs, ShotDown, ToughWins, ColdBattles, InshoreBattles, BlueWaterBattles;

        public double Get(string deed) => deed switch
        {
            "subTonnage" => SubTonnage,
            "subsSunk" => SubsSunk,
            "firstDetections" => FirstDetections,
            "strikes" => Strikes,
            "screened" => Screened,
            "breakOffs" => BreakOffs,
            "shotDown" => ShotDown,
            "toughWins" => ToughWins,
            "coldBattles" => ColdBattles,
            "inshoreBattles" => InshoreBattles,
            "blueWaterBattles" => BlueWaterBattles,
            _ => 0,
        };
    }

    // ((Rework F4: every node (fleet, sector, base, task force) has a named
    // commander) One of the player's commanders: a fictional officer of a navy (Data/navies.json), drawn from the campaign's seed. Their traits
    // up to 2 personality and up to 1 flaw from the start, up to 2 earned by deeds, and 1 assigned at most, picked by the player
    // once a Veteran (only for a commander under the player) and never changed. Their experience in points (+1 a battle won or an
    // objective held 24 h, +1 per 10,000 t of the enemy sunk, -1 per capital ship of ours lost; a sector's and a fleet's half their units'):
    // Green, Seasoned at 5, Veteran at 12. Their record for the roster. Saved with the command tree.
    internal sealed class CommanderPerson
    {
        public int Id;
        // Their navy (navies.json id) and name.
        public string Navy, First, Last;
        public CommanderStatus Status;
        // Their post's node (0 in the reserve, lost or a candidate) and, for the roster, the post they last held and its rank key.
        public int NodeId;
        public string Post, RankKey;
        public DateTime Since;
        public double Xp;
        public readonly List<string> Personality = new List<string>();
        public readonly List<string> Flaws = new List<string>();
        public readonly List<string> Earned = new List<string>();
        // The assigned trait (null: none yet), and whether the player is to pick it (a Veteran under him, told once).
        public string Assigned;
        public bool AssignPending;
        // The record: battles fought, won, lost; enemy tonnage sunk (their share); ships and capital ships of theirs lost.
        public int Battles, Won, Lost, ShipsLost, CapitalsLost;
        public double TonnageSunk;
        public readonly CommanderDeeds Deeds = new CommanderDeeds();
        // ((F-15: relief suggested after 3 defeats in 48 h or a capital ship lost) Their defeats' times (the last few), and when relief was
        // last suggested (once a CommanderRules.SuggestReliefHours).)
        public readonly List<DateTime> Defeats = new List<DateTime>();
        public DateTime SuggestedAt;
        // ((Rework F5: the card with the career, posts held and battles) The posts they have held, the first first: each from its
        // taking over to its end (relieved, lost, the command gone). Empty in an older save's: their post now shown from Since.)
        public readonly List<CommanderPost> Career = new List<CommanderPost>();
        // ((1.0.1 package 7, item 6: stored in the save) With the setup's "Use my pictures for the other commanders"
        // (PlayerCharacter.PicturesForCommanders): the file name of the player's picture drawn for them (My portraits), kept once drawn so that
        // adding pictures reshuffles nobody (Sim/CommanderView.PortraitOf). Null: none drawn yet (an older save, the tick off).
        public string Picture;

        // ((F4a) A navy that writes the family name first (Chinese, Japanese, Korean: navies.json "familyFirst"): "Zhang
        // Wei", "Hayashida Hiroshi". False in an older save's, drawn before.)
        public bool FamilyFirst;

        // ((Rework P: known faces come back) An enemy commander's (Sim/EnemyCommanders; never set for the player's own): the
        // kind of task force command he held ("capital", "surface", "submarine": EnemyCommanders.CommandKindOf; null for a fleet's or a
        // sector's, and in an older save's: any kind), and when he last came ashore (his group gone from the map: his rest of
        // EnemyCommanders.RestDays starts there; default: rested).
        public string CommandKind;
        public DateTime AshoreSince;

        public string Name => FamilyFirst ? $"{Last} {First}" : $"{First} {Last}";

        // Every trait they have, personality and flaws first, then earned and the assigned one.
        public IEnumerable<string> Traits => Personality.Concat(Flaws).Concat(Earned).Concat(Assigned != null ? new[] { Assigned } : Array.Empty<string>());

        public bool Has(string trait) => trait != null && (Personality.Contains(trait) || Flaws.Contains(trait) || Earned.Contains(trait) || Assigned == trait);
    }

    // ((Rework F5) One post a commander held: its name then (a task force's renamed with it while held), its rank key, from when,
    // until when (default: held now) and how it ended ("relieved", "lost with USS Reeves", "the command was disbanded").
    internal sealed class CommanderPost
    {
        public string Post, RankKey, Ended;
        public DateTime From, To;
        public bool Open => To == default;
        // ((Rework P8, package U: the dossier of an enemy admiral lost with his ship, "sunk by Task Force 21, north of the Faroes")
        // An enemy post ended by his flagship's loss in a battle (Sim/EnemyCommanders.AfterBattle): our groups in that battle and where it was
        // fought ("40 nm from Torshavn", CampaignLogs.Place). Null in any other post and in an older save's: the dossier then shows the loss alone.
        public string SunkBy, SunkWhere;
    }

    // (Rework F4: three seeded candidates (Green or Seasoned, traits shown), the first takes over if the player doesn't pick within
    // the hour) A post left vacant (its commander relieved or lost): its node, the candidates offered (persons, CommanderStatus.Candidate or
    // from the reserve), when it was opened and why.
    internal sealed class Replacement
    {
        public int NodeId;
        public readonly List<int> Candidates = new List<int>();
        public DateTime Opened;
        public string Why;
    }

    // (Rework F4) What happened to the commanders (taken over, relieved, lost, promoted to a grade, a trait earned), newest last: the "While you
    // were away" report's commanders lines (Sim/AwayReport) and the roster's.
    internal sealed class CommanderEvent
    {
        public DateTime When;
        public string Text;
        public int MoverId;
    }

    // ((Rework F4) The player's commanders, kept in the command tree (CommandTree.Staff) and saved with it: all of them, at their posts, in the
    // reserve, lost or offered; the posts waiting for a pick; the events; how many have been drawn (each draw's seed: Sim/Commanders.Draw). An
    // older save's is empty: its commanders drawn at load (Drawn false), from its own seed.)
    internal sealed class CommanderStaff
    {
        public readonly List<CommanderPerson> People = new List<CommanderPerson>();
        public int NextId = 1;
        public int Draws;
        public bool Drawn;
        public readonly List<Replacement> Replacements = new List<Replacement>();
        public readonly List<CommanderEvent> Events = new List<CommanderEvent>();
        public const int EventsKept = 200;

        // ((F4a) Looked up by id through an index made again when someone is added or taken off (Add, Remove); not saved.)
        [NonSerialized] private Dictionary<int, CommanderPerson> _byId;

        public CommanderPerson Person(int id)
        {
            if (id == 0)
                return null;
            if (_byId == null || _byId.Count != People.Count)
                _byId = People.GroupBy(p => p.Id).ToDictionary(g => g.Key, g => g.First());
            return _byId.TryGetValue(id, out CommanderPerson person) ? person : null;
        }

        public void Add(CommanderPerson person)
        {
            People.Add(person);
            _byId = null;
        }

        public void Remove(CommanderPerson person)
        {
            People.Remove(person);
            _byId = null;
        }

        public IEnumerable<CommanderPerson> Reserve => People.Where(p => p.Status == CommanderStatus.Reserve);

        public Replacement ReplacementFor(int nodeId) => Replacements.FirstOrDefault(r => r.NodeId == nodeId);
    }
}
