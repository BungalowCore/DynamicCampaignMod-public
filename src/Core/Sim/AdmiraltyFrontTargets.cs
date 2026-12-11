using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.State;

namespace DynamicCampaignMod.Core.Sim
{
    // ((Rework G10, stage A) The staff's front targets and the blockaded coast. The three targets are land sites (Sim/LandSites) on the path G7 built, in
    // a turn of their own beside base strikes, land sites and lane raids (OfferStrikesInTurn), offered only for a front being fought, only where his command reaches, one land target open
    // at a time, 12 hours apart:
    // - rail junction: the enemy's node feeding a fought front (LandRail.TargetsFeeding: its cut would starve at least 3 of his line cells there: for choosing it only, never quoted). The
    //   marker stands at LandRail.NodePlace. Flown as the plain rail strike: undefended, no report; BaseStrikes.RailHit tells the order (OnRailLanded), whoever's flight or salvo it was;
    // - SAM site: beside a base where his side has seen or heard SAMs (Invasions.Known); never one it hasn't. A hit silences that place's SAMs 48 h (LandSites.SamsSilent);
    // - reserves: the enemy's reserve on the front (LandBattle.ReserveToStrike), the marker at the key city or base nearest it, never where it is: a hit takes 20 strength from each.
    // A marker on a contact cell would change hands within hours and take the order with it: each stands behind the line (BehindTheLine). Withdrawn, at no cost, when its front is won or goes quiet
    // (SiteGoneWhy, TidySites). The search stays inside the hourly NextSiteLook.
    // And a Blockade order or phase finished off an enemy port on a fought front puts the enemy on the coast it serves at half-supply strength for 3 days (BlockadeCoast, FrontEffects).
    internal sealed partial class Admiralty
    {
        // How long a blockaded coast stays weak.
        public const double CoastDays = 3;

        // (A blockade's result line and message.)
        public const string CoastResultLine = "The enemy divisions on 150 nm of that coast are at half-supply strength for 3 days.";
        public const string CoastTold = "The coast it served is at half-supply strength for 3 days.";

        // A marker's cell, not on the line nor next to it: fronts move several cells a day, but a contact cell can change hands within the hour.
        private bool BehindTheLine(LandCell cell)
        {
            LandFronts war = LandWar;
            if (war == null || cell == null || war.Contact[cell.Index])
                return false;
            foreach (int next in war.Next[cell.Index])
                if (war.Contact[next])
                    return false;
            return true;
        }

        // A SAM site's place beside its base, a cell or two behind the line: as any site's if that stands there; else, a base on the line, the cell of the holder's round it deepest behind it, nearest
        // the base. Null: none round it is off the line (a beachhead all contact), and no order for it.
        private GeoPoint? BesideBehind(SiteBase place, int seed)
        {
            if (Beside(place, seed, behind: true) is GeoPoint beside)
                return beside;
            if (place.Cell == null)
                return null;
            LandFronts war = LandWar;
            LandCell best = null;
            foreach (LandCell cell in new[] { place.Cell }.Concat(place.Cell.Neighbours).Where(c => war.OwnerOf(c) == place.Holder && !war.Contact[c.Index]))
            {
                bool deeper = best == null || BehindTheLine(cell) && !BehindTheLine(best);
                if (deeper || BehindTheLine(cell) == BehindTheLine(best) && GeoPoint.DistanceNm(cell.Centre, place.At) < GeoPoint.DistanceNm(best.Centre, place.At))
                    best = cell;
            }
            return best?.Centre;
        }

        // His side has seen or heard SAMs at this base (its place's sighting, or everything without the fog: Invasions.Known); a base changed hands since counts as never seen.
        private bool SamsKnown(string sideId, BaseDefinition b) => Landings?.Known(sideId, b)?.SamSites > 0;

        // --- Where they stand ------------------------------------------------------------------------------------------------------------------

        // The junctions feeding a front being fought (`near` with no front: what can reach it, asked before the costlier count).
        private void RailJunctions(SiteSearch search, List<LandSitePlace> found, Func<GeoPoint, string, bool> near)
        {
            LandFronts war = LandWar;
            LandRail rail = war.Rail;
            if (rail == null || !rail.On)
                return;
            // (The place must read back as its holder's, or SiteGoneWhy would withdraw the order on its first look: a node's cell centre can fall off the raster, the tutorial's Rostov.)
            bool Candidate(int n) => rail.NodeCell[n] >= 0 && BehindTheLine(war.Map.Cells[rail.NodeCell[n]]) && HolderAt(rail.NodePlace(n)) == war.OwnerOf(war.Map.Cells[rail.NodeCell[n]]) && near(rail.NodePlace(n), null);
            foreach (var (node, index, front, _) in rail.TargetsFeeding(search.SideId, search.Fought, Candidate))
                if (near(rail.NodePlace(index), front))
                    AddSite(found, LandTargetKind.RailJunction, rail.NodePlace(index), node.name, $"at {node.name}", war.OwnerOf(war.Map.Cells[rail.NodeCell[index]]), frontId: front, place: node.name, front: war.FrontName(front), railId: node.id);
        }

        // The reserve of the enemy's on each front being fought, at the key city or base nearest it.
        private void ReservesOn(SiteSearch search, List<LandSitePlace> found, Func<GeoPoint, string, bool> near)
        {
            LandFronts war = LandWar;
            foreach (string front in search.Fought.OrderBy(f => f, StringComparer.Ordinal))
                foreach (string holder in war.Sides.Where(s => s != search.SideId))
                {
                    if (LandSites.RunningThere(_state, LandTargetKind.Reserves, holder, frontId: front))
                        continue;
                    List<LandCell> where = war.Battle.ReserveToStrike(front, holder).Select(d => war.Map.Cell(d.CellId)).Where(c => c != null).ToList();
                    if (where.Count == 0)
                        continue;
                    // (Rounded to a place: never its true cell.)
                    var at = new GeoPoint(where.Average(c => c.Centre.Lat), where.Average(c => c.Centre.Lon));
                    SiteCity city = search.Cities.Where(c => c.Holder == holder && BehindTheLine(c.Cell)).OrderBy(c => GeoPoint.DistanceNm(c.At, at)).ThenBy(c => c.City.name, StringComparer.Ordinal).FirstOrDefault();
                    SiteBase b = search.Bases.Where(x => x.Holder == holder && BehindTheLine(x.Cell)).OrderBy(x => GeoPoint.DistanceNm(x.At, at)).ThenBy(x => x.Base.id, StringComparer.Ordinal).FirstOrDefault();
                    string frontName = war.FrontName(front);
                    if (city != null && (b == null || GeoPoint.DistanceNm(city.At, at) <= GeoPoint.DistanceNm(b.At, at)))
                    {
                        if (near(city.At, front))
                            AddSite(found, LandTargetKind.Reserves, AtCity(city), $"Enemy Reserves near {city.City.name}", $"near {city.City.name}", holder, frontId: front, front: frontName);
                    }
                    else if (b != null && near(b.At, front))
                        AddSite(found, LandTargetKind.Reserves, Beside(b, Seed($"reserves:{front}"), behind: true), $"Enemy Reserves near {b.Base.name}", $"near {b.Base.name}", holder, b.Base.id, front, front: frontName);
                }
        }

        // --- Offers -----------------------------------------------------------------------------------------------------------------------------

        // Why it is offered (the card's chips, the briefing's line).
        private (string Chip, string Chip2, string Why) FrontTie(string sideId, LandSitePlace site)
        {
            string front = LandSites.FrontPhrase(LandWar.FrontName(site.FrontId));
            switch (site.Kind)
            {
                case LandTargetKind.RailJunction:
                    return ($"Feeds the {front}", null, $"The rail through {site.Name} feeds the enemy on the {front}, and your aircraft or missiles reach it.");
                case LandTargetKind.SamSite:
                    BaseDefinition b = _state.Base(site.BaseId);
                    bool seen = Landings?.Known(sideId, b)?.LandSeen != false;
                    return ($"SAMs {(seen ? "seen" : "heard")} at {b.name}", $"Serves the {front}", $"Your side has seen or heard SAMs at {b.name}, on the {front}, and your aircraft or missiles reach it.");
                default:
                    return ($"Serves the {front}", null, $"The {front} is being fought, and your aircraft or missiles reach it.");
            }
        }

        // (A front target in reach of his command, for a front being fought, the kind least used first; the one offer of the turn.)
        internal void OfferFrontTarget(string sideId)
        {
            if (!SiteOfferDue(sideId))
                return;
            _state.NextSiteLook = _state.Now.AddHours(SiteLookHours);
            SiteSearch search = SearchFor(sideId);
            List<AdmiraltyOrder> past = Ours.Where(o => o.IsFrontTarget).ToList();
            var lately = new HashSet<string>(past.Where(o => !Open(o.Status) && (_state.Now - o.Offered).TotalHours < DeclinedMemoryHours).Select(o => o.SiteName), StringComparer.Ordinal);
            // (With no front named: a rail node's question, what can reach it, ahead of the count that shows which front it feeds.)
            bool Near(GeoPoint at, string front) => front != null ? search.Fought.Contains(front) : StrikeReachOf(sideId, at).Any;
            // ((Stage B) And air support, a fourth in the same turn.)
            foreach (LandTargetKind kind in LandSites.FrontKinds.Append(LandTargetKind.AirSupport).OrderBy(k => past.Count(o => o.StrikeTarget == k)).ThenBy(k => Seed($"front:{past.Count}:{k}")))
            {
                if (kind == LandTargetKind.AirSupport)
                {
                    if (Support != null && OfferAirSupport(sideId, search, lately))
                        return;
                    continue;
                }
                foreach (LandSitePlace site in FindSites(search, kind, Near).Where(s => s.FrontId != null && search.Fought.Contains(s.FrontId) && !lately.Contains(s.Name)))
                {
                    var (chip, chip2, why) = FrontTie(sideId, site);
                    AdmiraltyOrder order = LandSiteOrder(site, chip, why);
                    order.StrikeChip2 = chip2;
                    order.SideId = sideId;
                    if (!Fits(order))
                        continue;
                    OfferOrder(order, sideId);
                    _state.NextAdmiraltyOrder = _state.Now.AddHours(IntelEveryHours);
                    return;
                }
            }
            _state.NextSiteLook = _state.Now.AddHours(SiteNothingHours);
        }

        // --- What lands ----------------------------------------------------------------------------------------------------------------------

        // ((RailHit raises no event, so it tells the order) A rail strike down, from the plain list, a salvo or a base commander's own: the order on that junction takes it
        // if it counts, as a land site's does; of 200 or more the cut is already made (RailHit) and the order is done.
        private void OnRailLanded(StrikeLanded strike)
        {
            foreach (AdmiraltyOrder order in Active.Where(o => o.IsRailSite && o.SiteRailId == strike.RailNodeId).ToList())
            {
                if (!HisStrike(order.SideId, strike) || !WithinOrder(order, strike.LaunchedAt))
                    continue;
                order.StrikeLanded = true;
                order.StrikeWeight = strike.Weight;
                order.Progress = strike.Weight;
                if (!DepotStrikes.Counts(strike.Weight))
                    continue;
                order.StrikeResult = order.SiteDid;
                _state.Tell(order.SideId, $"Strike landed at {order.SiteName}: the rail is cut for {LandSites.RailCutWords} hours. Order carried out.", MessageKind.Admiralty, MessageLevel.Routine, order.Area);
                Complete(order, DoneWhy(order));
            }
        }

        // The rail order under way on this node, for the rows of the plain Strike rail lists ("your order"); null: none.
        public AdmiraltyOrder RailOrderOn(string sideId, string nodeId) =>
            _state.AdmiraltyOrders.FirstOrDefault(o => o.Status == OrderStatus.Active && o.IsRailSite && o.SiteRailId == nodeId && o.SideId == sideId);

        // --- A blockaded coast -----------------------------------------------------------------------------------------------------------------

        // ((A blockade finished off an enemy port on a fought front) A Blockade done: the enemy divisions on the coast the port serves (150 nm along it, as the map is baked:
        // LandCell.Ports) at half-supply strength for CoastDays. Whether it was: the port's own front is being fought. (A port on a quiet front with some of its 150 nm reaching a fought one
        // is not on a fought front: Vladivostok, beside Korea.) Only a port with no cell of its own goes by the front most of its coast is on.
        private bool BlockadeCoast(AdmiraltyOrder order)
        {
            LandFronts war = LandWar;
            if (war == null || !(_state.Base(order.BaseId) is BaseDefinition port) || _state.OwnerOf(port.id) is not string holder || holder == order.SideId)
                return false;
            List<LandCell> coast = war.Map.Cells.Where(c => c.Coast && c.Ports.Any(p => p.BaseId == port.id)).ToList();
            if (coast.Count == 0)
                return false;
            HashSet<string> fought = FoughtFronts();
            GeoPoint at = _state.Position(port);
            string own = war.FrontOf(war.Map.NearestCell(at.Lat, at.Lon, 15));
            string front = own ?? coast.Select(war.FrontOf).Where(fought.Contains).GroupBy(f => f).OrderByDescending(g => g.Count()).ThenBy(g => g.Key, StringComparer.Ordinal).Select(g => g.Key).FirstOrDefault();
            if (front == null || !fought.Contains(front))
                return false;
            war.Effects.OnCells(FrontEffects.Coast, port.id, holder, front, coast, FrontEffects.HalfSupply, _state.Now.AddDays(CoastDays));
            return true;
        }

        // --- Text the screens read ---------------------------------------------------------------------------------------------------------------

        // The paper's and the briefing's how-to-fly-it, and the hint under it, of a strike order (a rail order's are the plain list's).
        public static string StrikeHowOf(AdmiraltyOrder order) => order?.IsAirSupport == true ? AirHow : order?.IsRailSite == true
            ? "In AIR OPS arm a strike loadout and launch, then pick Strike a rail target in MISSION; or fire land-attack missiles from a ship or submarine."
            : StrikeHow;

        public static string StrikeHowNoteOf(AdmiraltyOrder order, bool career) => order?.IsAirSupport == true ? (career ? AirHowCareer : AirHowNote) : order?.IsRailSite == true
            ? (career ? "Only strikes by your own command count. " : "") + "A rail junction is undefended: no SAMs, and no report. A hit carries out this order."
            : StrikeHowNote(career);

        // The DEFENCES fact on a land site's card (a rail junction has none; a SAM site is what was seen there; the others can't be seen).
        public string SiteDefences(AdmiraltyOrder order)
        {
            if (order.IsRailSite)
                return "none: no SAM site covers a rail junction";
            // ((With the bought, permanent SAM sites) A look that found none left says so: not "never seen".)
            if (order.StrikeTarget == LandTargetKind.SamSite && Landings?.Known(order.SideId, _state.Base(order.SiteBaseId)) is BaseSighting seen && (seen.LandSeen || seen.SitesAt != null))
                return $"{(seen.SamSites > 0 ? $"{seen.SamSites} SAM site{(seen.SamSites == 1 ? "" : "s")}" : "none")} ({(seen.LandSeen ? "as last seen" : "as heard")})";
            return "never seen";
        }
    }
}
