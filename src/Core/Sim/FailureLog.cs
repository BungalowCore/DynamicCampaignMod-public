using System;
using System.Collections.Generic;
using System.Linq;

namespace DynamicCampaignMod.Core.Sim
{
    // (0.25, audit F63) Which parts of which things are failing, so that each failure is logged once until that
    // part works again (Game/Mirror/MapMirror: a group's map symbol and its route line, each on its own, every frame): Failed is
    // true the first time a part fails (log it then), Worked clears that part alone, Keep forgets the things no longer there.
    internal sealed class FailureLog<T>
    {
        private readonly HashSet<(T Thing, string Part)> _failing = new HashSet<(T, string)>();

        // True when `part` of `thing` wasn't failing already: log it now.
        public bool Failed(T thing, string part) => _failing.Add((thing, part));

        public void Worked(T thing, string part) => _failing.Remove((thing, part));

        public bool IsFailing(T thing, string part) => _failing.Contains((thing, part));

        // Only the things `still` keeps (the others gone: a group off the map).
        public void Keep(Func<T, bool> still) => _failing.RemoveWhere(f => !still(f.Thing));

        public int Count => _failing.Count;

        public IEnumerable<T> Things => _failing.Select(f => f.Thing).Distinct();
    }
}
