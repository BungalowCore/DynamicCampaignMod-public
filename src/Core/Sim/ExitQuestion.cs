using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.State;

namespace DynamicCampaignMod.Core.Sim
{
    // What the battle debrief's Exit asks (Game/Battle/BattleSession.LeaveConfirmation, Patches/BattleDebriefConfirmPatch), from
    // the leave's verdict (BattleExit.Verdict), in lines that fit its box: free and why, or what holds us there and the rule. An
    // enemy unit is named, with its range, only if the player's side holds it identified (`contactOf`: the game's own contact);
    // anything else only as "within N nm" (that something holds us is the rule's own answer; what and how far, the fog's).
    // (0.23: what holds the exit; only our own unit is named) Our unit held there is always
    // named: 0.22.1 said "our forces" unless the enemy was identified. (Built here, out of BattleSession, to be tested.) (B2c) Free
    // with ours the enemy can't find in its reach, it names them as slipping away.
    internal static class ExitQuestion
    {
        // The game's confirmation text doesn't wrap: about 334 units for one line of it (a 400-wide grid, 33 of margin).
        public const int LineChars = 44;

        // `contactOf`: the player's side's contact on an enemy unit, by tag: identified (true), held unidentified (false), none
        // (null; null too when the game's contact members are missing). `canGoBack`: the debrief's Back is there (not when the
        // game ended the mission itself).
        // ((1.0.1 package 5, item 16: the player is warned) `atUs`: the enemy's weapons in flight at units of ours, (ammunition,
        // our unit's tag), as BattleExit reads them for the leave (Readback.InFlight); they are always played out as he leaves while an enemy is
        // left (BattleExit: WeaponExchange.InFlight), so the question says so: "2 torpedoes are running at K-56: they will be played out." Only
        // those aimed at his own units, which he would hear coming. Null or none: no line.
        public static string Text(BattlePlan plan, BattleExit.LeaveVerdict verdict, IUnitCatalog catalog, Func<string, bool?> contactOf, bool canGoBack,
                                  IReadOnlyList<(string Ammo, string TargetTag)> atUs = null)
        {
            string text;
            // ((Rework G8) A SEAL insertion is always left freely, whatever is near.)
            // ((Rework G8, the campaign side) As the battle stands: the team away, the run in blown, or neither yet (Insertion's flags: Game/Battle/BattleSession.Seal).)
            // ((1.0.1 seal) The raft lost, or still on its way in: leaving now fails the insertion (Admiralty.SealResult).)
            if (plan.Engagement.Insertion is Insertion job)
                text = job.TeamAway && job.TeamLost ? "Leave the battle? The team's raft was lost before the beach: the order has failed."
                    : job.TeamAway && job.RaftUnderway ? "Leave the battle? The team's raft is still on its way in: leaving now fails the insertion."
                    : job.TeamAway ? "Leave the battle? The team is away: it ends as it is."
                    : job.Blown ? "Leave the battle? The run in is blown: the order has failed."
                    : "Leave the battle? It ends as it is. If the team has not gone, the order stays open.";
            // ((0.25, battle fixes item 2) Ours flying home are on the map, out of the fight: not "nothing".)
            else if (verdict.OursFlyingHome)
                text = "Leave the battle? Only aircraft flying home are left of ours: it ends as it is.";
            else if (verdict.NothingOfOurs)
                text = "Leave the battle? Nothing of ours is left in it.";
            else if (verdict.Free)
                text = verdict.EnemyGone ? "Leave the battle? The enemy is gone: it ends as it is."
                    : verdict.SlippingAway.Count > 0 ? $"Leave the battle? {SlipsAway(plan, verdict, catalog)}: it ends as it is."
                    : $"Leave the battle? No enemy within {verdict.WithinNm:0} nm: it ends as it is.";
            // ((1.0.4: the player can exit the battle when he has nothing left to do in it, because the AI is
            // fighting) Left to the allied commanders: BattleExit.LeftToAllies.)
            else if (verdict.ToAllies)
                text = "Leave the battle to the allied commanders? Nothing of your command is in the fight. Theirs is auto-resolved to its end."
                       + (canGoBack ? " Cancel, then Back, to stay." : "");
            else
                // ((1.0.1 package 5, item 18: only what's close fights on) Who fights the rest, at any time: BattleExit.Engaged.)
                text = $"Leaving now auto-resolves the rest of the battle: {Holding(plan, verdict, catalog, contactOf)}. "
                       + $"Only enemy units within {BattleExit.ReachNm:0} nm of yours or already attacking them fight on"
                       + (verdict.Shore ? ", with shore defences that can reach you" : "") + "; the rest leave with the battle."
                       + (canGoBack ? " Cancel, then Back, to fight on." : "");
            if (plan.Engagement.Insertion == null && !verdict.NothingOfOurs && InFlightLine(plan, catalog, atUs) is string flying)
                text += " " + flying;
            return Lines(text, LineChars);
        }

        // (Item 16) "2 torpedoes are running at K-56: they will be played out." ("... at K-56 and 1 more at another unit"; missiles "are flying",
        // others "are in flight"); null with none at units of ours.
        public static string InFlightLine(BattlePlan plan, IUnitCatalog catalog, IReadOnlyList<(string Ammo, string TargetTag)> atUs)
        {
            string player = plan.Engagement.PlayerSideId;
            var ours = atUs?.Where(w => w.TargetTag != null && plan.Units.Any(u => u.Tag == w.TargetTag && u.SideId == player)).ToList();
            if (ours == null || ours.Count == 0)
                return null;
            var first = ours.GroupBy(w => w.TargetTag).OrderByDescending(g => g.Count()).ThenBy(g => g.Key, StringComparer.Ordinal).First();
            int n = first.Count(), more = ours.Count - n;
            var kinds = first.Select(w => catalog?.Weapon(w.Ammo)?.Category).Distinct().ToList();
            AmmoCategory? kind = kinds.Count == 1 ? kinds[0] : null;
            string what = kind == AmmoCategory.Torpedo ? (n == 1 ? "A torpedo is running" : $"{n} torpedoes are running")
                : kind == AmmoCategory.Missile ? (n == 1 ? "A missile is flying" : $"{n} missiles are flying")
                : n == 1 ? "An enemy weapon is in flight" : $"{n} enemy weapons are in flight";
            string target = OurName(Unit(plan, first.Key), catalog) ?? "one of ours";
            return $"{what} at {target}{(more > 0 ? $" and {more} more at {(ours.Select(w => w.TargetTag).Distinct().Count() > 1 ? "other units" : target)}" : "")}: "
                   + $"{(ours.Count == 1 ? "it" : "they")} will be played out.";
        }

        // What holds us in the battle: "Udaloy 34 nm from Knox FF-1052" (identified), "an unidentified contact within 40 nm of
        // Knox FF-1052", "enemy shore defences can still reach Knox FF-1052", or the first half hour's minutes left, with what is
        // within 110 nm (0.23: the first half hour is free beyond that).
        public static string Holding(BattlePlan plan, BattleExit.LeaveVerdict verdict, IUnitCatalog catalog, Func<string, bool?> contactOf)
        {
            string ours = OurName(Unit(plan, verdict.OurTag), catalog) ?? "our forces";
            bool? contact = verdict.EnemyTag == null ? null : contactOf?.Invoke(verdict.EnemyTag);
            string Enemy(double nm, double within)
            {
                if (contact == true && EnemyName(Unit(plan, verdict.EnemyTag), catalog) is string name)
                    return $"{name} {nm:0} nm from {ours}";
                string what = verdict.EnemyTag == null ? "enemy aircraft" : contact != null ? "an unidentified contact" : "an enemy unit";
                return $"{what} within {within:0} nm of {ours}";
            }
            if (verdict.Nm is double nm && nm <= BattleExit.ReachNm)
                return Enemy(nm, BattleExit.ReachNm);
            if (verdict.Shore)
                return $"enemy shore defences can still reach {OurName(Unit(plan, verdict.ShoreTag), catalog) ?? "our forces"}";
            // ("Kirov 120 nm from Knox FF-1052, within its weapons' reach and tracked by the enemy": the
            // enemy ship is one our side holds identified (BattleExit.KnownReach), so named; the track is its side's, any sensor's.)
            // ((Item 18) "MiG-23 40 nm off is attacking Knox FF-1052": an enemy unit attacking ours from beyond ReachNm, named when identified.)
            if (verdict.Attacking)
            {
                bool? known = verdict.CoverEnemyTag == null ? null : contactOf?.Invoke(verdict.CoverEnemyTag);
                string attacker = known == true ? EnemyName(Unit(plan, verdict.CoverEnemyTag), catalog) ?? "an enemy unit" : "an enemy unit";
                return $"{attacker} {verdict.CoverNm:0} nm off is attacking {OurName(Unit(plan, verdict.CoverOurTag), catalog) ?? "our forces"}";
            }
            if (verdict.Covered)
                return $"{EnemyName(Unit(plan, verdict.CoverEnemyTag), catalog) ?? "an enemy ship"} {verdict.CoverNm:0} nm from "
                       + $"{OurName(Unit(plan, verdict.CoverOurTag), catalog) ?? "our forces"}, within its weapons' reach and tracked by the enemy";
            string early = $"it is in its first {BattleExit.EarlyHours * 60:0} min ({Math.Ceiling(verdict.EarlyMinutesLeft):0} min left)";
            return verdict.Nm is double far ? $"{early}, with {Enemy(far, verdict.WithinNm)}" : early;
        }

        // (0.23, the audit's B2c) Free though ours the enemy can't find are in reach of it (LeaveVerdict.SlippingAway): "Dallas
        // SSN-700 slips away undetected, and no enemy is within 40 nm of the rest" ("No enemy within 40 nm" was untrue of it).
        private static string SlipsAway(BattlePlan plan, BattleExit.LeaveVerdict verdict, IUnitCatalog catalog)
        {
            string name = OurName(Unit(plan, verdict.SlippingAway[0]), catalog) ?? "our submarine";
            int more = verdict.SlippingAway.Count - 1;
            return (more == 0 ? $"{name} slips" : $"{name} and {more} more slip") + " away undetected"
                   + (verdict.Nm != null ? $", and no enemy is within {verdict.WithinNm:0} nm of the rest" : "");
        }

        // Our unit as the Exit names it: a ship by its hull's name ("Knox FF-1052"), else by its type and group as the battle
        // report lists aircraft ("P-3C (Pelican 1)"); null for none.
        public static string OurName(BattleUnit unit, IUnitCatalog catalog)
        {
            if (unit == null)
                return null;
            if (!string.IsNullOrEmpty(unit.Hull?.Name))
                return unit.Hull.Name;
            string type = catalog?.DisplayName(unit.UnitIni) ?? unit.UnitIni;
            return string.IsNullOrEmpty(unit.GroupName) ? type : $"{type} ({unit.GroupName})";
        }

        // An enemy unit identified, named as 0.22.1 named it: its hull's name, else its group's.
        public static string EnemyName(BattleUnit unit, IUnitCatalog catalog) =>
            unit == null ? null : unit.Hull?.Name ?? unit.GroupName ?? catalog?.DisplayName(unit.UnitIni) ?? unit.UnitIni;

        // `text` broken at spaces into lines of at most `width` characters (a longer word on a line of its own).
        public static string Lines(string text, int width)
        {
            var lines = new List<string>();
            string line = "";
            foreach (string word in text.Split(' '))
            {
                if (line.Length > 0 && line.Length + 1 + word.Length > width)
                {
                    lines.Add(line);
                    line = word;
                }
                else
                    line = line.Length == 0 ? word : line + " " + word;
            }
            if (line.Length > 0)
                lines.Add(line);
            return string.Join("\n", lines);
        }

        private static BattleUnit Unit(BattlePlan plan, string tag) => tag == null ? null : plan.Units.FirstOrDefault(u => u.Tag == tag);
    }
}
