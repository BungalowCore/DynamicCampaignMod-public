using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.State;

namespace DynamicCampaignMod.Core.AI
{
    internal sealed partial class Rhythm
    {
        // ((The guard: EnemyStyle.Stands; the rule: same strength and same chances, different choices) What one draw (Draw)
        // writes to the side's records, taken before it, so that the draw can be made again from the same records without the styles and the two
        // outcomes compared: the arrivals and their count (which seeds the next draw), the ambushes and attacks and their counts, his ships' day
        // of surprise, the lean's raids by region, his last moves, each forming attack's submarine arrival, and what is committed in the region and
        // at his group. Taken only where the area's admiral has a style; nothing is saved of it.
        private sealed class StyleMark
        {
            private readonly int _arrivalsMade, _arrivals, _ambushesMade, _ambushes, _attacksMade, _attacks;
            private readonly Dictionary<int, DateTime> _surprised;
            private readonly Dictionary<string, DateTime> _leanRaids;
            private readonly Dictionary<int, HisMove> _lastMove;
            private readonly List<(TimedAttack Attack, int SubArrivalId)> _subArrivals;
            private readonly double _committed, _committedMine, _targetCommitted;

            public StyleMark(SideAiState ai, RegionPace pace, HisGroup target)
            {
                RhythmState r = ai.Rhythm;
                _arrivalsMade = ai.ArrivalsMade;
                _arrivals = ai.Arrivals.Count;
                _ambushesMade = r.AmbushesMade;
                _ambushes = r.Ambushes.Count;
                _attacksMade = r.AttacksMade;
                _attacks = r.Attacks.Count;
                _surprised = new Dictionary<int, DateTime>(r.Surprised);
                _leanRaids = new Dictionary<string, DateTime>(r.LeanRaids);
                _lastMove = new Dictionary<int, HisMove>(r.LastMove);
                _subArrivals = r.Attacks.Select(a => (a, a.SubArrivalId)).ToList();
                _committed = pace.Committed;
                _committedMine = pace.CommittedMine;
                _targetCommitted = target.Committed;
            }

            // The records put back as they were when taken.
            public void Restore(SideAiState ai, RegionPace pace, HisGroup target)
            {
                RhythmState r = ai.Rhythm;
                ai.ArrivalsMade = _arrivalsMade;
                ai.Arrivals.RemoveRange(_arrivals, ai.Arrivals.Count - _arrivals);
                r.AmbushesMade = _ambushesMade;
                r.Ambushes.RemoveRange(_ambushes, r.Ambushes.Count - _ambushes);
                r.AttacksMade = _attacksMade;
                r.Attacks.RemoveRange(_attacks, r.Attacks.Count - _attacks);
                Put(r.Surprised, _surprised);
                Put(r.LeanRaids, _leanRaids);
                Put(r.LastMove, _lastMove);
                foreach (var (attack, sub) in _subArrivals)
                    attack.SubArrivalId = sub;
                pace.Committed = _committed;
                pace.CommittedMine = _committedMine;
                target.Committed = _targetCommitted;
            }

            private static void Put<TK, TV>(Dictionary<TK, TV> into, Dictionary<TK, TV> from)
            {
                into.Clear();
                foreach (var kv in from)
                    into[kv.Key] = kv.Value;
            }

            // What the draw made since the mark: its arrivals (by the count, as the long run counts them), the timed attacks it formed, the plain
            // ambushes it set (not an attack's submarine arm, as EnemyStyleTests.Moves), the arms it brought to an attack already forming, and the
            // raids granted (an attack's raid, a lean's raid of the day newly written).
            // ((The trade, R3 and R4) And the new arrivals' strength (`strength`, the cast's measure the share is charged by) and how many of them
            // are submarines (`boat`).)
            public EnemyStyle.Move Made(SideAiState ai, Func<Arrival, double> strength, Func<Arrival, bool> boat)
            {
                RhythmState r = ai.Rhythm;
                var made = new EnemyStyle.Move { Arrivals = ai.ArrivalsMade - _arrivalsMade, Attacks = r.AttacksMade - _attacksMade };
                for (int i = _arrivals; i < ai.Arrivals.Count; i++)
                {
                    made.Strength += strength(ai.Arrivals[i]);
                    if (boat(ai.Arrivals[i]))
                        made.Boats++;
                }
                for (int i = _ambushes; i < r.Ambushes.Count; i++)
                {
                    Ambush a = r.Ambushes[i];
                    if (!r.Attacks.Any(t => a.GroupId != 0 && t.SubArm == a.GroupId || a.ArrivalId != 0 && t.SubArrivalId == a.ArrivalId))
                        made.Ambushes++;
                }
                var older = new HashSet<int>(r.Attacks.Take(_attacks).Select(a => a.Id));
                for (int i = _arrivals; i < ai.Arrivals.Count; i++)
                    if (ai.Arrivals[i].AttackId != 0 && older.Contains(ai.Arrivals[i].AttackId))
                        made.Arms++;
                for (int i = _attacks; i < r.Attacks.Count; i++)
                    if (r.Attacks[i].Raid)
                    {
                        made.Raids++;
                        made.AttackRaids++;
                    }
                foreach (var kv in r.LeanRaids)
                    if (!_leanRaids.TryGetValue(kv.Key, out DateTime was) || was != kv.Value)
                        made.Raids++;
                // His last moves struck off by the draw: a record the styled draw leaves standing would be answered
                // again later (the long run: Red Storm Rising, Hard, 07-02 06:29, the coin's boat left it and the share sent one group more).)
                made.Struck = _lastMove.Keys.Count(k => !r.LastMove.ContainsKey(k));
                return made;
            }

            // ((R5) The new arrivals as the player would meet them: template, attack arm or wait ahead, for the "nothing changed" check.)
            public string Arrived(SideAiState ai)
            {
                var parts = new List<string>();
                for (int i = _arrivals; i < ai.Arrivals.Count; i++)
                {
                    Arrival a = ai.Arrivals[i];
                    parts.Add($"{a.TemplateId}{(a.AttackId != 0 ? " arm" : "")}{(a.WaitAt != null ? " waits" : "")}");
                }
                return string.Join(",", parts);
            }
        }
    }
}
