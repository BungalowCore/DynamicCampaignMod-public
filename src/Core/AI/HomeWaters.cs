using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

namespace DynamicCampaignMod.Core.AI
{
    // ((Rework P, groups by nation and geography: task force compositions reflect geography, no
    // Australian ships in Japan and vice versa; the US and Soviet navies are the exception and can be everywhere) A navy's home waters,
    // for the groups the game master places (Cast.Decide, Cast.LandingShips):
    // - ("1. Within 1,000 nm") Within RangeNm (great circle) of a naval base or port flying its flag (BaseDefinition.nation) that its side holds
    //   now. The US and Soviet navies (Superpower): anywhere.
    // - (My call, told to him) A navy with no harbour of its own held now (Germany, Romania, the DDR in some campaigns) counts the base its
    //   starting forces are homed at (campaign.json forces: its "nation", else its first ship's flag), while its side holds it.
    // - (Performance first) Each navy's harbours are cached and found again only when a base changes hands (CampaignState.OwnersVersion, the
    //   count of owners as a guard for a test that sets one by hand); a question is a loop over that navy's few harbours.
    internal sealed class HomeWaters
    {
        public const double RangeNm = 1000;

        private readonly CampaignState _state;
        private readonly IUnitCatalog _catalog;
        private readonly Dictionary<(string Side, string Nation), List<GeoPoint>> _harbours = new Dictionary<(string, string), List<GeoPoint>>();
        private readonly Dictionary<(string Side, string Nation), HashSet<string>> _ids = new Dictionary<(string, string), HashSet<string>>();
        private Dictionary<(string Side, string Nation), string> _forcesHome;
        private int _version = -1, _owners = -1;

        public HomeWaters(CampaignState state, IUnitCatalog catalog)
        {
            _state = state;
            _catalog = catalog;
        }

        // (The tests' count of the caches made: once, and again only after a base changes hands.)
        internal int Builds { get; private set; }

        // The US and Soviet navies: at home everywhere.
        public static bool Superpower(string nation) => nation == "US" || nation == "Soviet";

        // The side's superpower navy (US or Soviet), null: none.
        public string SuperpowerOf(string sideId) => _state.Definition.Side(sideId)?.nations.FirstOrDefault(Superpower);

        // Whether a group of `nation`'s navy of `sideId` may appear and work at `point`: a superpower's anywhere; else within RangeNm of one of its
        // harbours (Harbours). A null nation or point: yes (nothing to hold it to).
        public bool Allows(string sideId, string nation, GeoPoint? point)
        {
            if (nation == null || Superpower(nation) || !(point is GeoPoint p))
                return true;
            foreach (GeoPoint h in Harbours(sideId, nation))
                if (GeoPoint.DistanceNm(h, p) <= RangeNm)
                    return true;
            return false;
        }

        // The great-circle distance from `point` to `nation`'s nearest harbour of `sideId` (the long run's readout); MaxValue: none.
        public double NearestNm(string sideId, string nation, GeoPoint point)
        {
            double best = double.MaxValue;
            foreach (GeoPoint h in Harbours(sideId, nation))
                best = Math.Min(best, GeoPoint.DistanceNm(h, point));
            return best;
        }

        // ((Groups appear and work within 1,000 nm) The id of `nation`'s harbour of `sideId` nearest `point` (where a group held
        // to its home waters goes home to: Commander.HoldToHomeWaters), null: none.
        public string NearestHarbourId(string sideId, string nation, GeoPoint point)
        {
            Fresh();
            string best = null;
            double nm = double.MaxValue;
            foreach (string id in Ids(sideId, nation))
            {
                double d = GeoPoint.DistanceNm(point, _state.Position(_state.Base(id)));
                if (d < nm || d == nm && string.CompareOrdinal(id, best) < 0)
                    (best, nm) = (id, d);
            }
            return best;
        }

        // Whether base `b` is one of `nation`'s harbours of `sideId` (a group's own port, Cast's "sailed from" preference); a superpower's or a
        // null nation: every port is its own.
        public bool Own(string sideId, string nation, BaseDefinition b) =>
            nation == null || Superpower(nation) || b != null && Fresh() && Ids(sideId, nation).Contains(b.id);

        // The first of `template`'s navies at home at `point` (its list's order; a template with none listed: the side's first nation), null:
        // none of them is.
        public string NationFor(string sideId, GroupTemplateDefinition template, GeoPoint? point)
        {
            if (template.nations == null || template.nations.Count == 0)
                return _state.NationOf(sideId, null);
            foreach (string n in template.nations)
                if (Allows(sideId, n, point))
                    return n;
            return null;
        }

        // `nation`'s harbours of `sideId` by id (its forces' home base when it has none of its own); empty: none left (all captured, its forces'
        // home base not held either).
        public IReadOnlyCollection<string> HarbourIds(string sideId, string nation)
        {
            Fresh();
            return Ids(sideId, nation);
        }

        // A class's navy for `sideId` (its flag: campaign catalogue, else its game flag; one of the side's nations).
        public string NationOfClass(string sideId, string unit) =>
            _catalog.Ship(unit) == null ? null : Flags.OfShip(_state, _catalog, sideId, new Hull { UnitIni = unit }, null);

        // The places `nation`'s groups of `sideId` count as home: its naval bases and ports held now; none, its starting forces' home base held
        // now.
        public IReadOnlyList<GeoPoint> Harbours(string sideId, string nation)
        {
            Fresh();
            if (!_harbours.TryGetValue((sideId, nation), out List<GeoPoint> list))
                Build(sideId, nation, out list);
            return list;
        }

        // Made again from scratch: a test that changed an owner by hand.
        public void Refresh()
        {
            _version = -1;
            Fresh();
        }

        private HashSet<string> Ids(string sideId, string nation)
        {
            if (!_ids.TryGetValue((sideId, nation), out HashSet<string> ids))
            {
                Build(sideId, nation, out _);
                ids = _ids[(sideId, nation)];
            }
            return ids;
        }

        private bool Fresh()
        {
            if (_version == _state.OwnersVersion && _owners == _state.BaseOwner.Count)
                return true;
            _version = _state.OwnersVersion;
            _owners = _state.BaseOwner.Count;
            _harbours.Clear();
            _ids.Clear();
            return true;
        }

        private void Build(string sideId, string nation, out List<GeoPoint> list)
        {
            Builds++;
            var ids = new HashSet<string>();
            foreach (BaseDefinition b in _state.Definition.bases)
                if (b.kind != BaseKind.AirBase && b.nation == nation && _state.OwnerOf(b.id) == sideId)
                    ids.Add(b.id);
            if (ids.Count == 0 && ForcesHome(sideId, nation) is string home && _state.OwnerOf(home) == sideId)
                ids.Add(home);
            list = ids.Select(id => _state.Position(_state.Base(id))).ToList();
            _harbours[(sideId, nation)] = list;
            _ids[(sideId, nation)] = ids;
        }

        // The base a navy's first starting surface force is homed at (campaign.json forces: its "nation", else its first ship's flag), null:
        // none. Read once (the campaign's own data never changes).
        private string ForcesHome(string sideId, string nation)
        {
            if (_forcesHome == null)
            {
                _forcesHome = new Dictionary<(string, string), string>();
                foreach (ForceDefinition f in _state.Definition.forces ?? new List<ForceDefinition>())
                {
                    if (f.type != ForceType.Surface || f.side == null || f.@base == null || _state.Base(f.@base) == null || f.units.Count == 0)
                        continue;
                    string n = !string.IsNullOrEmpty(f.nation) ? f.nation : NationOfClass(f.side, ForceDefinition.ParseUnit(f.units[0]).Unit);
                    if (n != null && !_forcesHome.ContainsKey((f.side, n)))
                        _forcesHome[(f.side, n)] = f.@base;
                }
            }
            return _forcesHome.TryGetValue((sideId, nation), out string id) ? id : null;
        }
    }
}
