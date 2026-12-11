using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.State;

namespace DynamicCampaignMod.Core.Sim
{
    // (Rework H3; H1b-2: on the
    // whole map) What the land war changes in the campaign: bases, war will, the fronts opening and going quiet, the war's end. Built on
    // LandFronts and LandBattle (their events, raised between steps) and on Invasions (a base's capture, the landing ships' lift). Under the
    // new rules only (no land war otherwise).
    //
    // BASES (bases change hands as the line passes, never instantly when the line arrives, after a 24 h warning):
    // - a base on a land cell is threatened once its cell is attacked or the enemy divisions next to it have the odds on it
    //   (LandBattle.ThreatOdds >= ThreatOddsAt): its holder is warned ("Pusan threatened: the front is 30 km away; ships in port should sail
    //   within 24 h"), the warning kept with its deadline (FrontState.Threats: H4's list); it lapses once no enemy division stands next to
    //   the cell and it wasn't attacked;
    // - once its cell is taken (CellTaken, or handed over) the base falls, through Invasions.Capture as a front's (FrontFall: every invariant
    //   of a capture kept), at the warning's deadline at the soonest (a cell taken unwarned starts its 24 h then); its holder taking the cell
    //   back first saves it;
    // - (ships still in a port when its base falls are lost; aircraft fly to the nearest own airfield in their range if they can,
    //   else they are lost; the same rules apply to the AI) Invasions.LostInPort, its squadrons by their ferry range; the AI sails its
    //   ships out of a threatened port (AI/Commander.Evacuate);
    // - the other way (if a base changes hands by a naval capture, its front cell follows) a capture from the sea hands the
    //   base's cell over (LandFronts.HandOver: its divisions moved out to their own ground, never across the line); a base on no land cell
    //   (an atoll, neutral land) is untouched.
    // CITIES (a capital costs its owner -15 and gives the taker +10; a major city -6/+4; a minor one -2/+1; retaking reverses it;
    // 1.0.1: the land war will change divided by 2, rounded up: -8/+5, -3/+2, -1/+1):
    //   every key city on the map (the regions' and "keyCities", H1b-1's capitals and majors), by KeyCityDefinition.Tier, as its cell changes
    //   hands from its home side (its start owner) and back, through WarWill.FrontMilestone ("Seoul lost", "Seoul taken", "Seoul retaken").
    // A FRONT (H1b-2): a region, or a country outside every region (LandFronts.FrontKey). Open while both sides hold cells of it; WON (when
    //   one side holds every cell of a front the front closes; never for good) once one side holds all of it:
    //   quiet (LandFrontState.WonBy), the loser's war will taking Blow (about the size of the front: BlowPerWeight x the weights of its key
    //   cities less BlowLess, kept within 10..30, (1.0.1) halved and rounded up: Kyushu and Hokkaido 5,
    //   North Norway 9, Taiwan 12, Korea and the Central Front 15), once a loss (LostBy: paid again only once the loser has won it back in between). A landing thrown back (the side owning
    //   all of it at the start holding all of it again, never having lost it) only puts it back to quiet, no blow (no war-will blow
    //   to the attacker beyond the existing landing/battle losses). (H1b-2) The winner's divisions stay where they are: on the whole map
    //   the war goes on beyond the front (H3's "home" was the end of a front's own map).
    // THE WAR'S END: campaign.json "landWar" "ends" (LandEndDefinition), a decisive end (WarEndKind.Overrun) through
    //   WarEnding.End: in the Atlantic blue holding no land in continental Europe (Iberia aside, its islands aside), red losing Moscow and
    //   half the Soviet land on the map; in the Pacific, Japan completely invaded (every Japanese cell and base held by red); red never ends
    //   the Pacific war on land.
    // OPENING (it always opens a front if the territory behind is enemy; the landing forces create one division in the
    //   beachhead cell):
    // - a capture from the sea of a base whose cell the captor doesn't hold: its cell handed over (OnCaptured);
    // - (H1b-2: "any enemy coastal cell works", Hokkaido's landing zone gone) a landing force (its battalions aboard at least what a port
    //   needs of its side: the AI AiBattalions, the player PortBattalions) stopped at sea within LandingNm of an enemy coast (no route left:
    //   arrived, not passing through; not holding off a port to take it, which Invasions does) for Invasions.InvadeHours, as a hold off a
    //   port takes it, lands on the enemy coastal cell nearest it (UpdateLandings);
    // - either way the groups taking it (Invasions.Taking: its hold, its Invade mission or AI InvasionTask; for a landing on a coast, those
    //   holding there) put their battalions ashore as one division in that cell (Land: its strength 100 % at DivisionBattalions; marines of
    //   the landing's nation where it has them), their landing ships empty until they embark again in a friendly port (Invasions.SetEmpty,
    //   Reembark); the opener's reinforcements come in there from then on (LandFrontState.Entries); the front there opens (both told);
    // - and a capture from the sea doesn't take the airfields its port supplies on ground the captor doesn't hold (Invasions.HeldAgainst):
    //   the line decides those.
    // NOTICES (CampaignLogs' style, short): a base threatened, a base fallen (Capture's own), a city taken, a front opened, a front won or
    // lost, ships lost in a falling port (Capture's own); each in FrontState.Events for H4, with who may see it (FrontEvent.Audience: a base
    // threatened its holder only; the rest both, the line being known exactly to both sides, and the ships caught in port seen by
    // their captor). They say no more of the enemy's forces than that. (Rework H4) Marked as the fast-forward's stops: a base threatened
    // (BaseThreatened, its holder's only), a key city taken or retaken, a front opened, won or lost (FrontMoved, "a front moves").
    internal sealed class FrontOutcomes
    {
        public const double WarningHours = 24, ThreatOddsAt = 1;
        // ((1.0.1: the land war will change divided by 2, rounded up) A key city's war will halved, rounded up: 15/10, 6/4 and
        // 2/1 before. The cities only: a base's weight is the war will's own (WarWillDefinition.keyBase ...).)
        public const double CapitalLoss = 8, CapitalGain = 5, MajorLoss = 3, MajorGain = 2, MinorLoss = 1, MinorGain = 1;
        // ((1.0.1: the fronts' blows halved, rounded up like the cities) 5 to 15, 1.0's 10 to 30 over BlowShare.)
        public const double BlowPerWeight = 2, BlowLess = 12, BlowLeast = 5, BlowMost = 15, BlowShare = 2;
        // (H1b-2) A landing lands on an enemy coast within LandingNm of where it stopped.
        public const double LandingNm = 12;
        public const int DivisionBattalions = Invasions.AiBattalions;
        // A landing division's type, the first its nation has.
        private static readonly string[] LandingTypes = { "marines", "infantry", "mechanised", "airborne", "armour" };

        private readonly CampaignState _state;
        private readonly LandFronts _fronts;
        private readonly Invasions _invasions;
        // Each base on a land cell: its cell. ((1.0.1 portfield) An airfield sharing a port: its port's cell.)
        private readonly Dictionary<string, LandCell> _baseCells = new Dictionary<string, LandCell>();
        // ((1.0.1 portfield) The bases each cell decides (by its index): _baseCells the other way.)
        private readonly Dictionary<int, List<string>> _cellBases = new Dictionary<int, List<string>>();
        private readonly Dictionary<string, KeyCityDefinition> _cities = new Dictionary<string, KeyCityDefinition>();
        // The war-end rules' watched cells (LandFronts.Watch), by rule.
        private readonly List<(LandEndDefinition Rule, int Watch)> _ends = new List<(LandEndDefinition, int)>();
        // The "capital" rules' cities' cells, found once.
        private readonly Dictionary<string, LandCell> _capitals = new Dictionary<string, LandCell>();
        // A front's own fall under way (Capture called from here): its Captured is not a capture from the sea.
        private bool _falling;

        public FrontOutcomes(CampaignState state, LandFronts fronts, Invasions invasions)
        {
            _state = state;
            _fronts = fronts;
            _invasions = invasions;
            if (!fronts.On)
                return;
            // ((1.0.1 portfield, players: Tromsø ours and Langnes the enemy's, both supplying it) A port and the airfield that shares it
            // (CampaignDefinition.ColocatedPort) are one place on the land war: the airfield is threatened, falls and is handed over with its
            // port's cell, never on its own (LandMap.BaseCells). The bake put 15 such pairs in neighbouring cells (Tromsø and Langnes, Korsakov
            // and Sokol, Subic Bay and Clark, Toulon and Hyères, Lisbon and Montijo...), so the line took one without the other.)
            foreach (var entry in fronts.Map.BaseCells(state.Definition))
                _baseCells[entry.Key] = entry.Value;
            foreach (var entry in _baseCells)
            {
                if (!_cellBases.TryGetValue(entry.Value.Index, out List<string> ids))
                    _cellBases[entry.Value.Index] = ids = new List<string>();
                ids.Add(entry.Key);
            }
            foreach (KeyCityDefinition city in state.Definition.AllKeyCities())
                _cities[city.name] = city;
            foreach (LandEndDefinition rule in fronts.War.ends ?? new List<LandEndDefinition>())
            {
                var countries = new HashSet<string>(rule.rule == LandEndDefinition.Capital ? new List<string> { rule.country } : rule.countries ?? new List<string>());
                int min = rule.rule == LandEndDefinition.NoLand ? rule.minPieceCells : 0;
                _ends.Add((rule, fronts.Watch(c => countries.Contains(c.Country) && fronts.PieceSize[c.Index] >= min)));
            }
            fronts.CellTaken += OnCellTaken;
            fronts.CellHandedOver += OnCellTaken;
            fronts.Stepped += OnStepped;
            invasions.Captured += OnCaptured;
            invasions.ShipsLostInPort += (b, side, count) =>
            {
                if (CellOf(b.id) is LandCell cell)
                    Event(_fronts.FrontOf(cell), FrontEventKind.ShipsLostInPort, side, b.name, cell);
            };
            // ((Rework I5) The battles for a beach won: the beachheads, Beachheads below.)
            invasions.BeachTaken += OnBeachTaken;
            invasions.BeachName = c => c == null ? "a beach" : PlaceName(c);
            invasions.OnAFront = b => b != null && CellOf(b.id) != null;
            invasions.HeldAgainst = (b, side) => b != null && CellOf(b.id) is LandCell cell && _fronts.OwnerOf(cell) != side;
            // (The fronts both sides hold cells of at the start open from it, no notice: Korea, the Central Front, the pockets.)
            Fronts(announce: false);
        }

        private LandCell CellOf(string baseId) => baseId != null && _baseCells.TryGetValue(baseId, out LandCell cell) ? cell : null;

        // ((1.0.1 portfield) A save from before: an airfield sharing a port held by the other side than its port (the line took one
        // without the other) is handed to its port's holder as the line would have taken it (Invasions.Capture as a front's fall, the field alone),
        // as the game loads (CampaignSim). Once: the place one again, nothing more to mend. What was mended, for the log.)
        public List<string> MendSplitPlaces()
        {
            var mended = new List<string>();
            if (!_fronts.On)
                return mended;
            foreach (BaseDefinition field in _state.Definition.bases.Where(b => b.kind == BaseKind.AirBase).ToList())
            {
                // (Only a place the campaign starts together: one it splits at the start, if any, is its author's.)
                if (!(_state.Definition.ColocatedPort(field) is BaseDefinition port) || field.side != port.side || !(_state.OwnerOf(port.id) is string holder)
                    || !(_state.OwnerOf(field.id) is string had) || had == holder)
                    continue;
                LandCell cell = CellOf(field.id);
                // (The player's squadrons there, to say where they went.)
                List<Squadron> ours = _state.IsPlayerSide(had) ? _state.Squadrons.Where(s => s.SideId == had && s.BaseId == field.id).ToList() : new List<Squadron>();
                // (With no other airfield of theirs left they have nowhere to fly: lost (Invasions.Capture), and said so.)
                bool refuge = _state.Definition.bases.Any(b => b.kind == BaseKind.AirBase && b.id != field.id && _state.OwnerOf(b.id) == had);
                int aircraft = ours.Sum(s => s.Airframes.Count);
                _falling = true;
                try
                {
                    // (As a mend, not news (FrontFall.Mend): no war will, none of the capture's messages, its squadrons to their
                    // side's nearest airfield however far.)
                    _invasions.Capture(field, holder, new List<GroundUnit>(), new Invasions.FrontFall
                    {
                        Place = new List<BaseDefinition> { field }, FrontName = cell != null ? _fronts.FrontName(_fronts.FrontOf(cell), cell) : port.name, Mend = true,
                    });
                }
                finally
                {
                    _falling = false;
                }
                mended.Add($"{field.name}, held by {had} beside {port.name} of {holder}'s: handed to {holder} with its port (a save from before 1.0.1 split them).");
                // (One plain line to the player instead.)
                List<string> went = ours.Where(s => _state.Squadrons.Contains(s) && s.BaseId != field.id).Select(s => _state.Base(s.BaseId)?.name).Where(n => n != null).Distinct().ToList();
                if (_state.PlayerSideId is string player)
                    _state.Tell(player, $"The airfield {field.name} now follows {port.name}, the port it shares: an older save had them on different sides."
                                        // (One merged into a squadron of its types where it landed is gone from the list: "the nearest".)
                                        + (ours.Count == 0 ? ""
                                           : !refuge ? $" Our squadrons there ({aircraft} aircraft) were lost: no other airfield of ours was left to fly to."
                                           : went.Count > 0 ? $" Our squadrons there flew to {Story.Join(went)}." : " Our squadrons there flew to the nearest airfield of ours."),
                                MessageKind.Other, MessageLevel.Notice, _state.Position(field));
            }
            return mended;
        }

        // ((1.0.1 portfield) The bases `cell` decides: its own, an airfield sharing its port with it, never one judged by its port's elsewhere.)
        private IReadOnlyList<string> BasesIn(LandCell cell) => _cellBases.TryGetValue(cell.Index, out List<string> ids) ? ids : (IReadOnlyList<string>)Array.Empty<string>();

        // Each step (CampaignSim, after the land war's hours): the landings on the coasts, the bases due to fall.
        public void Update()
        {
            if (!_fronts.On)
                return;
            UpdateLandings();
            // ((Rework I5/I6) The beachheads: unloading over, established, lost or joined to their side's supply.)
            Beachheads();
            Falls();
        }

        // --- Bases -----------------------------------------------------------------------------------------

        // An hour over: the bases threatened or not now; the fronts opened and won; the bases due to fall.
        private void OnStepped()
        {
            LandBattle battle = _fronts.Battle;
            battle.Prepare(theatres: false);
            foreach (var entry in _baseCells)
            {
                LandCell cell = entry.Value;
                BaseDefinition b = _state.Base(entry.Key);
                string holder = _state.OwnerOf(entry.Key);
                if (b == null || holder == null)
                    continue;
                string owner = _fronts.OwnerOf(cell);
                BaseThreat threat = _state.Fronts.Threat(entry.Key);
                // (A base held inside the other side's ground, taken from the sea with the port supplying it (an airfield like Ching Chuan
                // Kang with Tsoying): its cell lost for it, it falls back as any base the line has passed, after its warning.)
                if (holder != owner)
                {
                    if (threat == null)
                    {
                        threat = Warn(b, cell, holder);
                        threat.CellLost = true;
                        threat.Taker = owner;
                    }
                    continue;
                }
                if (!_fronts.Contact[cell.Index] && threat == null)
                    continue;
                bool attacked = battle.Attacked(cell);
                if (threat == null && (attacked || battle.ThreatOdds(cell) >= ThreatOddsAt))
                    Warn(b, cell, owner);
                else if (threat != null && !threat.CellLost && !attacked && !battle.EnemyNext(cell))
                {
                    _state.Fronts.Threats.Remove(threat);
                    _state.Tell(owner, $"{b.name} is no longer threatened: the front has moved off.", MessageKind.Landing, MessageLevel.Routine, _state.Position(b));
                }
            }
            Fronts(announce: true);
            Falls();
            // ((Otherwise the Moscow war end would never be checked on its own.) The war's end looked at every hour: cheap, the
            // rules' counts kept as cells change hands, the capitals' cells known.)
            EndsTheWar();
        }

        // The warning ("Pusan threatened: the front is X km away; ships in port should sail within 24 h"), to the base's holder.
        private BaseThreat Warn(BaseDefinition b, LandCell cell, string holder)
        {
            GeoPoint at = _state.Position(b);
            var threat = new BaseThreat
            {
                BaseId = b.id, FrontId = _fronts.FrontOf(cell), CellId = cell.Id, SideId = holder, Since = _state.Now, Deadline = _state.Now.AddHours(WarningHours),
                DistanceKm = Math.Round(EnemyKm(cell, holder, at) / 5) * 5,
            };
            _state.Fronts.Threats.Add(threat);
            // ((Rework H4) A fast-forward stop: "a base of yours is threatened".)
            _state.Tell(holder, $"{b.name} threatened: the front is {threat.DistanceKm:0} km away; ships in port should sail within {WarningHours:0} h.",
                        MessageKind.Landing, MessageLevel.Notice, at).Stops(FastForwardStop.BaseThreatened);
            Event(threat.FrontId, FrontEventKind.BaseThreatened, holder, b.name, cell, FrontEventAudience.OwnSide);
            return threat;
        }

        // The km from a place to the nearest cell the enemy of `holder` holds, by land outward from `cell` (its own if it's the enemy's: 0).
        private double EnemyKm(LandCell cell, string holder, GeoPoint at)
        {
            var seen = new HashSet<int> { cell.Index };
            var ring = new List<int> { cell.Index };
            for (int depth = 0; depth < 40 && ring.Count > 0; depth++)
            {
                var enemy = ring.Where(i => _fronts.OwnerOf(_fronts.Map.Cells[i]) != holder).ToList();
                if (enemy.Count > 0)
                    return enemy.Min(i => GeoPoint.DistanceNm(_fronts.Map.Cells[i].Centre, at)) * 1.852;
                var next = new List<int>();
                foreach (int i in ring)
                    foreach (int x in _fronts.Next[i])
                        if (seen.Add(x))
                            next.Add(x);
                ring = next;
            }
            return 0;
        }

        // A cell taken in the fighting or handed over: its key cities; its bases held by another side due to fall (warned now if they
        // weren't, falling at the warning's deadline).
        private void OnCellTaken(string frontId, LandCell cell, string taker)
        {
            // ((Rework H4) Counted for the FRONTS panel's last 24 h.)
            _state.Fronts.Tally(_state.Now, frontId, taker);
            Cities(frontId, cell, taker);
            foreach (string id in BasesIn(cell))
            {
                BaseDefinition b = _state.Base(id);
                string holder = _state.OwnerOf(id);
                BaseThreat threat = _state.Fronts.Threat(id);
                // (Its cell taken back by its holder: the warning goes; a later loss warns again, 24 h anew.)
                if (threat != null && holder == taker && threat.CellLost)
                    _state.Fronts.Threats.Remove(threat);
                if (b == null || holder == null || holder == taker)
                    continue;
                bool warned = threat != null;
                threat ??= Warn(b, cell, holder);
                threat.CellLost = true;
                threat.Taker = taker;
                if (warned && _state.Now < threat.Deadline)
                    _state.Tell(holder, $"{b.name}: the enemy holds the ground around it; it holds out until {TimeText.At(threat.Deadline, _state.Now)}.",
                                MessageKind.Landing, MessageLevel.Notice, _state.Position(b));
            }
        }

        // The bases whose cell is lost and whose warning is over fall now; a warning whose base changed hands otherwise goes, and
        // one whose cell its holder took back: a later loss is warned 24 h anew.
        private void Falls()
        {
            foreach (BaseThreat threat in _state.Fronts.Threats.ToList())
            {
                if (!_state.Fronts.Threats.Contains(threat))
                    continue;
                if (_state.OwnerOf(threat.BaseId) != threat.SideId || _fronts.Map.Cell(threat.CellId) is not LandCell cell)
                {
                    _state.Fronts.Threats.Remove(threat);
                    continue;
                }
                if (!threat.CellLost)
                    continue;
                string owner = _fronts.OwnerOf(cell);
                if (owner == threat.SideId)
                {
                    _state.Fronts.Threats.Remove(threat);
                    continue;
                }
                if (_state.Now >= threat.Deadline)
                    Fall(cell, threat.SideId, owner);
            }
        }

        // The bases of a cell its holder still has fall to the cell's new holder, at once (Invasions.Capture as a front's).
        private void Fall(LandCell cell, string holder, string taker)
        {
            List<BaseDefinition> place = BasesIn(cell).Select(_state.Base).Where(b => b != null && _state.OwnerOf(b.id) == holder).ToList();
            _state.Fronts.Threats.RemoveAll(t => place.Any(b => b.id == t.BaseId));
            if (place.Count == 0 || taker == null)
                return;
            BaseDefinition target = place.FirstOrDefault(b => b.kind != BaseKind.AirBase) ?? place[0];
            string frontId = _fronts.FrontOf(cell);
            _falling = true;
            try
            {
                _invasions.Capture(target, taker, new List<GroundUnit>(), new Invasions.FrontFall { Place = place, FrontName = _fronts.FrontName(frontId, cell) });
            }
            finally
            {
                _falling = false;
            }
            foreach (BaseDefinition b in place)
                Event(frontId, FrontEventKind.BaseFallen, taker, b.name, cell);
            EndsTheWar();
        }

        // --- Captures from the sea, landings ---------------------------------------------------------------

        // A base taken (Invasions.Captured): not by the line (Fall), its cell follows: handed over (its divisions out) when the captor didn't
        // hold that ground, the groups taking it ashore as a division there (Invasions.Taking), and its front open if it wasn't (it
        // always opens a front if the territory behind is enemy). The captor holding the ground already: nothing lands, the line is
        // already its.
        // ((Rework I4) Taken by a battle ashore (Invasions.Landed): its survivors ashore as so many divisions, or a brigade
        // (LandAshore), the port their side's entry there; on ground the captor holds already too, the troops being ashore.)
        private void OnCaptured(BaseDefinition b, string captor)
        {
            Invasions.AshoreLanding ashore = _invasions.Landed is Invasions.AshoreLanding landed && landed.BaseId == b.id && landed.SideId == captor ? landed : null;
            if (!_falling && CellOf(b.id) is LandCell cell && (_fronts.OwnerOf(cell) != captor || ashore != null))
            {
                string frontId = _fronts.FrontOf(cell);
                bool wasOpen = _fronts.Standing(frontId).Open;
                if (_fronts.OwnerOf(cell) != captor)
                    _fronts.HandOver(cell, captor);
                bool troopsAshore = ashore != null
                    ? LandAshore(cell, captor, ashore, b.name).Count > 0
                    : Land(cell, captor, _state.TaskForces.Where(t => t.SideId == captor && t.AtSea && _invasions.Taking(t, b)).ToList(), b.name) != null;
                // (Taken from the sea, troops ashore: the defender's guards answer it as a beachhead (FrontState.PortLandings).)
                if (troopsAshore)
                    _state.Fronts.PortLandings.Add(new PortLanding { CellId = cell.Id, SideId = captor, At = _state.Now });
                if (!wasOpen && Mixed(frontId))
                    Opened(frontId, cell, captor, b.name);
                else if (ashore != null)
                    _fronts.Standing(frontId).Entries[captor] = cell.Id;
                Fronts(announce: true);
            }
            EndsTheWar();
        }

        // (Rework I4: the number of divisions based on the strength of the landing; 5 surviving battalions make one
        // division, a full port landing one, a depot landing three) A landing that took its port in a battle ashore: its surviving battalions
        // (`ashore.Strengths`) in `cell` as PortAssault.Formations has them (one division for every Invasions.PortBattalions of them, the rest
        // a brigade, each at its battalions' mean strength), of the landing's nation's landing type
        // (LandingTemplate, marines first), named after its lead group; attached to the nearest corps of their side as any division with no
        // corps of its own (FrontCorps.Resolve); the landing ships empty until they embark again (Invasions.SetEmpty). The
        // divisions made.
        // ((Rework I5) `ships`: what the landing ships do next, said instead (a beach's: they unload first).)
        // ((Audit L27) `unsupplied`: the hours they stand ashore with no supply first (a beach's unload; a port's
        // landing is supplied from it), which they must outlast.)
        private List<DivisionState> LandAshore(LandCell cell, string side, Invasions.AshoreLanding ashore, string place, string ships = null, double unsupplied = 0)
        {
            var made = new List<DivisionState>();
            TaskForce lead = ashore.Groups.FirstOrDefault();
            if (lead == null)
                return made;
            var (nation, type) = LandingTemplate(side, lead.Nation, cell);
            List<(bool Brigade, double Strength)> formations = PortAssault.Formations(ashore.Strengths, Invasions.PortBattalions);
            if (nation == null || formations.Count == 0)
                return made;
            // ((Audit L27) Never under what lives through its hours unsupplied (a beachhead's unload), and an hour more: a lone worn battalion's
            // brigade (its fifth of a division at its strength) came ashore under 5 % and melted away, unseen, before the beachhead stood.)
            double floor = _fronts.Battle.Outlasts(cell, unsupplied + 1);
            for (int i = 0; i < formations.Count; i++)
            {
                var (brigade, strength) = formations[i];
                strength = Math.Max(strength, floor);
                string name = brigade ? $"{lead.Name} Landing Brigade" : formations.Count(f => !f.Brigade) == 1 ? $"{lead.Name} Landing Force" : $"{lead.Name} Landing Force {i + 1}";
                if (_fronts.AddDivision(side, nation, type, name, cell, strength, brigade) is DivisionState d)
                    made.Add(d);
            }
            ashore.Ashore = made.Count > 0;
            foreach (Hull ship in ashore.Groups.Where(t => _state.TaskForces.Contains(t)).SelectMany(t => t.Ships).Where(s => _invasions.LiftOf(s) > 0).ToList())
            {
                _invasions.SetEmpty(ship);
                _state.Consolidating.RemoveAll(c => c.ShipId == ship.Id);
            }
            string what = Story.Join(made.Select(d => $"the {d.Name}").ToList());
            ships ??= $"its landing ships embark again in any port of ours ({Invasions.ReembarkHours:0} h at a depot or naval base, {Invasions.ReembarkPortHours:0} h at another)";
            // ((Audit L24) A group sunk whole, its troops ashore regardless: no landing ships of it left to go on, nor
            // the group to show.)
            foreach (TaskForce group in ashore.Groups)
                if (_state.TaskForces.Contains(group))
                    _state.Tell(side, $"{group.Name}'s battalions are ashore {Invasions.At(place)} as {what}: {ships}.", MessageKind.Landing, MessageLevel.Notice, group.Position, group.Id);
                else
                    _state.Tell(side, $"{group.Name}'s battalions are ashore {Invasions.At(place)} as {what}, every ship of it lost.", MessageKind.Landing, MessageLevel.Notice, group.Position);
            return made;
        }

        // --- Beachheads (Rework I5/I6) ---------------------------------------------------------------------------------------------

        // (Rework I5; Sim/Invasions.Beach.cs) A battle for a beach won: the cell handed over, the survivors ashore as
        // divisions or a brigade (LandAshore, as a port's: attached to a corps by FrontCorps), the front opened if it wasn't, the
        // beachhead its side's entry there; the beachhead kept (FrontState.Beachheads) with the enemy port it pushes for (AimOf); the landing
        // group unloading over the beach (its mission's HoldSince) for Invasions.BeachUnloadHours, the beachhead established only after it.
        private void OnBeachTaken(LandCell cell, string side, Invasions.AshoreLanding landed)
        {
            string frontId = _fronts.FrontOf(cell);
            bool wasOpen = _fronts.Standing(frontId).Open;
            if (_fronts.OwnerOf(cell) != side)
                _fronts.HandOver(cell, side);
            string place = PlaceName(cell);
            DateTime unloaded = _state.Now.AddHours(Invasions.BeachUnloadHours);
            List<DivisionState> made = LandAshore(cell, side, landed, place,
                $"its landing ships unload over the beach until {TimeText.At(unloaded, _state.Now)} ({Invasions.BeachUnloadHours:0} h): the beachhead is established, supplied over "
                + "the beach, once they have, and they are free then", Invasions.BeachUnloadHours);
            if (!wasOpen && Mixed(frontId))
                Opened(frontId, cell, side, place);
            else
                _fronts.Standing(frontId).Entries[side] = cell.Id;
            Beachhead head = _invasions.BeachheadAt(cell, side);
            if (head == null)
            {
                _state.Fronts.Beachheads.Add(head = new Beachhead { CellId = cell.Id, SideId = side, Name = place, LandedAt = _state.Now });
                // ((Rework P6, package C, C3) A game master's keyed landing: a big one's beachhead marches on his nearest port on its land (AimOf,
                // as his do); a distraction's only holds (HoldOnly: no Aim, never looked for again), and so does a big one's with no port of his on
                // its land (Ishikari Bay).)
                TaskForce lander = landed.Groups.FirstOrDefault();
                bool keyed = AI.EnemyLandings.TaskOf(_state, lander) != null;
                head.Aim = keyed && AI.EnemyLandings.HoldsOnly(_state, lander) ? null : AimOf(cell, side);
                head.HoldOnly = keyed && head.Aim == null;
            }
            head.Divisions.AddRange(made.Select(d => d.Id));
            // ((A beach won ashore while the naval fight was lost, the landing group routed 61 nm off its mission ended,
            // was never established.) Only landing ships unload over a beach, in 8 h: each landing group still afloat with landing
            // ships unloads it, at once within reach of the beach, else its LandBeach mission given back (it sails back and unloads there,
            // Missions); with none left, the beachhead stands unestablished, unsupplied, until any landing group of ours unloads there (the
            // player told so).)
            bool unloading = false;
            GeoPoint beach = _invasions.BeachOf(cell, landed.Groups.FirstOrDefault()?.Position ?? cell.Centre)?.Beach ?? cell.Centre;
            foreach (TaskForce group in landed.Groups.Where(t => _state.TaskForces.Contains(t) && t.AtSea && _invasions.LiftOf(t) > 0))
            {
                if (group.Mission?.Kind != MissionKind.LandBeach || group.Mission.CellId != cell.Id)
                {
                    group.Mission = new GroupMission { Kind = MissionKind.LandBeach, CellId = cell.Id, Point = beach };
                    _state.Tell(side, $"{group.Name} was driven off the beach {Invasions.At(place)}: it goes back to unload the beachhead's stores there ({Invasions.BeachUnloadHours:0} h).",
                                MessageKind.Landing, MessageLevel.Notice, group.Position, group.Id);
                }
                group.Route.Clear();
                if (Invasions.InBeachReach(group, group.Mission.Point))
                    group.Mission.HoldSince = _state.Now;
                unloading = true;
            }
            if (!unloading)
                _state.Tell(side, $"Our beachhead {Invasions.At(place)} is ashore but not established: no landing ships are left to unload its stores, and it has no supply until "
                                  + $"a landing group of ours unloads there {Invasions.BeachUnloadHours:0} h (right-click it with the group selected).",
                            MessageKind.Landing, MessageLevel.Alert, cell.Centre);
            _fronts.ForgetPortValues();
            Fronts(announce: true);
        }

        // (Away from a front it pushes for the nearest enemy port.) The enemy port (or naval base) nearest a beachhead's cell
        // on its own piece of land, by the cell's centre; null with none.
        private string AimOf(LandCell cell, string side)
        {
            BaseDefinition best = null;
            double bestNm = double.MaxValue;
            foreach (BaseDefinition b in _state.Definition.bases)
            {
                string holder = _state.OwnerOf(b.id);
                if (b.kind == BaseKind.AirBase || holder == null || holder == side || CellOf(b.id) is not LandCell at || _fronts.PieceOf[at.Index] != _fronts.PieceOf[cell.Index])
                    continue;
                double nm = GeoPoint.DistanceNm(cell.Centre, _state.Position(b));
                if (nm < bestNm - 1e-9)
                {
                    best = b;
                    bestNm = nm;
                }
            }
            return best?.id;
        }

        // (Rework I5/I6) Each step: the landing groups done unloading over a beach (Invasions.BeachUnloadHours since their mission's HoldSince):
        // a reinforcement's battalions ashore (Reinforce), the beachhead established (its line over the beach from now on, no
        // starting stock), the group free (its mission over, told). Then each beachhead: its cell lost, it is gone; (the line
        // disappears once a land connection to a port exists) established and joined to its side's supply (LandFronts.BeachheadSupply: a land
        // source or a port of its side serving its ground, H's rule, a region's ports across the sea included), it is forgotten, its line with
        // it; its port taken, the next one aimed for. (Few groups and beachheads: nothing most steps.)
        private void Beachheads()
        {
            foreach (TaskForce group in _state.TaskForces.Where(t => t.Mission?.Kind == MissionKind.LandBeach && t.Mission.HoldSince is DateTime since
                                                                    && (_state.Now - since).TotalHours >= Invasions.BeachUnloadHours - 1e-9).ToList())
                Unloaded(group);
            if (_state.Fronts.Beachheads.Count == 0)
                return;
            foreach (Beachhead head in _state.Fronts.Beachheads.ToList())
            {
                LandCell cell = _fronts.Map.Cell(head.CellId);
                // ((1.0.3, C4: until the land is lost) A supply harbour ends as a beachhead does: its cell lost, or its
                // ground joined to our supply (a port links up: no longer needed). One not yet set up is broken off then, its points back.)
                if (cell == null || _fronts.OwnerOf(cell) != head.SideId)
                {
                    if (head.Harbour && !head.Established)
                    {
                        _invasions.BreakOff(head, "the land there is lost");
                        continue;
                    }
                    _state.Fronts.Beachheads.Remove(head);
                    _fronts.ForgetPortValues();
                    _state.Tell(head.SideId, head.Harbour ? $"Our supply harbour {Invasions.At(head.Name)} is lost with the land there." : $"Our beachhead {Invasions.At(head.Name)} is lost.",
                                MessageKind.Landing, MessageLevel.Notice, cell?.Centre ?? default);
                    continue;
                }
                // (Established or not: joined to its side's supply, the land war feeds it as any of its ground.)
                if (_fronts.BeachheadSupply(head).Linked)
                {
                    if (head.Harbour && !head.Established)
                    {
                        _invasions.BreakOff(head, "our troops there are joined to our supply again, so it is no longer needed", MessageLevel.Notice);
                        continue;
                    }
                    _state.Fronts.Beachheads.Remove(head);
                    _fronts.ForgetPortValues();
                    _state.Tell(head.SideId, head.Harbour
                            ? $"Our supply harbour {Invasions.At(head.Name)} is no longer needed: our troops there are joined to our supply (by land, or a port of ours serving its coast)."
                            : $"Our beachhead {Invasions.At(head.Name)} is joined to our supply (by land, or a port of ours serving its coast): its line over the beach is no longer needed.",
                                MessageKind.Landing, MessageLevel.Notice, cell.Centre);
                    continue;
                }
                // ((P6, C3) A holding beachhead is never aimed: no search for it each step either.)
                if (!head.HoldOnly && (head.Aim == null || _state.OwnerOf(head.Aim) == head.SideId))
                    head.Aim = AimOf(cell, head.SideId);
            }
            // ((1.0.3, C4: never set up on land lost or linked the same step) The supply harbours' own steps after the
            // checks above: set up after their 8 h, or broken off with their points back.)
            _invasions.HarbourStep();
        }

        // A landing group done unloading over its beach: a reinforcement's battalions ashore, the beachhead established, the group free.
        private void Unloaded(TaskForce group)
        {
            LandCell cell = _fronts.Map.Cell(group.Mission.CellId);
            group.Mission = null;
            Beachhead head = cell != null ? _invasions.BeachheadAt(cell, group.SideId) : null;
            bool ours = cell != null && _fronts.OwnerOf(cell) == group.SideId;
            // (Its battalions ashore all the same where the beachhead was joined to our supply meanwhile, its record gone.)
            if (ours && _invasions.Battalions(group) > 0)
                Reinforce(head, cell, group);
            // ((1.0.3, C4: troops too) A landing at a supply harbour reinforces the pocket through it (only once it is set
            // up: Invasions.BeachRefused), but never sets one up: its own order does, paid for.)
            if (head != null && ours && head.Harbour)
            {
                _state.Tell(group.SideId, $"{group.Name} has unloaded at the supply harbour {Invasions.At(head.Name)}: its landing ships are free.",
                            MessageKind.Landing, MessageLevel.Notice, cell.Centre, group.Id);
                return;
            }
            if (head == null || !ours)
            {
                _state.Tell(group.SideId, $"{group.Name} has unloaded over the beach: its landing ships are free.", MessageKind.Landing, MessageLevel.Notice, group.Position, group.Id);
                return;
            }
            bool established = !head.Established;
            head.Established = true;
            _fronts.ForgetPortValues();
            var (port, value) = _fronts.BeachLine(head);
            string line = port == null ? "but no port of ours has a supply lane to run its line over the beach from"
                : $"supplied over the beach from {port.name}, {100 * LandFronts.BeachShare:0} % of its lane's quality ({100 * value:0} % now)";
            _state.Tell(group.SideId, established
                    ? $"{group.Name} has unloaded over the beach {Invasions.At(head.Name)}: the beachhead is established, {line}. Its landing ships are free."
                    : $"{group.Name} has unloaded over the beach {Invasions.At(head.Name)}: its landing ships are free.",
                MessageKind.Landing, MessageLevel.Notice, cell.Centre, group.Id);
        }

        // (Later landings reinforce a beachhead: strength or a new division; an entry point like a port.) A landing group's
        // battalions ashore at its beachhead: every Invasions.PortBattalions of them a new division, the rest strengthening the
        // weakest of the beachhead's divisions still there (a battalion PortAssault.Formations' share: 20 % of a division at its strength), any
        // left over a brigade; its landing ships empty. (Only its divisions still in the beach's cell; `head` null (joined
        // to our supply meanwhile): none strengthened.)
        private void Reinforce(Beachhead head, LandCell cell, TaskForce group)
        {
            List<double> battalions = _invasions.BattalionsAboard(group).Select(b => b.Strength).Where(s => s > 0).ToList();
            int whole = battalions.Count / Invasions.PortBattalions * Invasions.PortBattalions;
            const string free = "its landing ships are free, and embark again in any port of ours";
            var made = new List<DivisionState>();
            if (whole > 0)
            {
                var landed = new Invasions.AshoreLanding { CellId = cell.Id, SideId = group.SideId };
                landed.Strengths.AddRange(battalions.Take(whole));
                landed.Groups.Add(group);
                made.AddRange(LandAshore(cell, group.SideId, landed, head?.Name ?? PlaceName(cell), free));
            }
            var strengthened = new List<DivisionState>();
            int used = whole;
            foreach (double s in battalions.Skip(whole))
            {
                DivisionState weakest = (head?.Divisions ?? new List<string>()).Select(id => _state.Fronts.Division(id)).Where(d => d != null && d.CellId == cell.Id && d.Strength < 100 - 1e-9)
                    .OrderBy(d => d.Strength).ThenBy(d => d.Id, StringComparer.Ordinal).FirstOrDefault();
                if (weakest == null)
                    break;
                weakest.Strength = Math.Min(100, weakest.Strength + 100 * s / Invasions.PortBattalions);
                if (!strengthened.Contains(weakest))
                    strengthened.Add(weakest);
                used++;
            }
            if (used < battalions.Count)
            {
                var rest = new Invasions.AshoreLanding { CellId = cell.Id, SideId = group.SideId };
                rest.Strengths.AddRange(battalions.Skip(used));
                rest.Groups.Add(group);
                made.AddRange(LandAshore(cell, group.SideId, rest, head?.Name ?? PlaceName(cell), free));
            }
            foreach (Hull ship in group.Ships.Where(s => _invasions.LiftOf(s) > 0).ToList())
                _invasions.SetEmpty(ship);
            head?.Divisions.AddRange(made.Select(d => d.Id));
            if (strengthened.Count > 0)
                _state.Tell(group.SideId, $"{group.Name}'s battalions strengthen {Story.Join(strengthened.Select(d => $"the {d.Name} (now {d.Strength:0} %)").ToList())} {Invasions.At(head.Name)}.",
                            MessageKind.Landing, MessageLevel.Notice, cell.Centre, group.Id);
        }

        // (Any landing on an enemy coast; H1b-2: any enemy coastal cell works.) Each step: a landing force with the
        // battalions a port needs of its side, stopped at sea within LandingNm of an enemy coast (no route left; not holding off a port to
        // take it), lands there after Invasions.InvadeHours.
        private void UpdateLandings()
        {
            var holding = new HashSet<string>();
            foreach (TaskForce group in _state.TaskForces.Where(t => t.AtSea && t.Convoy == null && t.Route.Count == 0).ToList())
            {
                string key = group.Id.ToString(System.Globalization.CultureInfo.InvariantCulture);
                // ((Rework I5: the player picks a beach by right-clicking an enemy coastal cell) The player's landings
                // under the new rules land on a beach by that order and its battle (Invasions.Beach.cs), no longer by stopping off a coast: this
                // rule is the AI's (until package P) and an older save's hold already under way's; never a group on a LandBeach
                // mission.)
                if (group.Mission?.Kind == MissionKind.LandBeach)
                    continue;
                int need =_state.IsPlayerSide(group.SideId) ? Invasions.PortBattalions : Invasions.AiBattalions;
                if (_invasions.Battalions(group) < need)
                    continue;
                // ((Rework P6, B1) By the group (the battalions first: only a group with some is looked up): the player's, and a game master's
                // keyed landing, never land by stopping off a coast.)
                if (_invasions.AshoreRules(group) && !_state.Fronts.LandingHolds.ContainsKey(key))
                    continue;
                // ((Rework P6, package C, C4: "the accidental coast landing never lands a game master's group") Explicit, now that the gate is
                // per landing: no group of a side the game master runs (after its takeover) lands by stopping off a coast, keyed or not (a feint's
                // force, a landing gone home, a stray group with battalions); its landings go in on a beach by its battle (InvasionTask, Invasions.
                // Beach.cs). An older save's hold already under way finishes as it began; a side it doesn't run keeps the rule.)
                if (AI.Rhythm.RunsFor(_state, group.SideId) && !_state.Fronts.LandingHolds.ContainsKey(key))
                    continue;
                // ((The six-week run) Not a group taking a port the Invasions way: its hold, its Invade mission, an AI InvasionTask waiting
                // offshore for its escort; it lands there when the port falls.)
                if (_state.Definition.bases.Any(b => _invasions.Taking(group, b)))
                    continue;
                LandCell beach = Beach(group);
                if (beach == null)
                    continue;
                holding.Add(key);
                if (!_state.Fronts.LandingHolds.TryGetValue(key, out DateTime since))
                {
                    _state.Fronts.LandingHolds[key] = _state.Now;
                    _state.Tell(group.SideId, $"{group.Name} is landing near {PlaceName(beach)}: ashore in {Invasions.InvadeHours:0} h if it holds there.",
                                MessageKind.Landing, MessageLevel.Notice, group.Position, group.Id);
                    continue;
                }
                if ((_state.Now - since).TotalHours < Invasions.InvadeHours)
                    continue;
                LandOnCoast(group, beach);
            }
            foreach (string gone in _state.Fronts.LandingHolds.Keys.Where(k => !holding.Contains(k)).ToList())
                _state.Fronts.LandingHolds.Remove(gone);
        }

        // The enemy's coastal cell nearest a group at sea, within LandingNm; null if none.
        private LandCell Beach(TaskForce group)
        {
            LandMap map = _fronts.Map;
            GeoPoint at = group.Position;
            double lon = _state.Definition.bounds.Continuous(at.Lon);
            int rows = (int)Math.Ceiling(LandingNm / 60 / LandMap.PixelDeg), cols = (int)Math.Ceiling(rows / Math.Max(0.1, Math.Cos(at.Lat * Math.PI / 180)));
            LandCell best = null;
            double bestNm = LandingNm;
            for (int dr = -rows; dr <= rows; dr++)
                for (int dc = -cols; dc <= cols; dc++)
                {
                    double plat = at.Lat + dr * LandMap.PixelDeg, plon = lon + dc * LandMap.PixelDeg;
                    if (map.CellAt(plat, plon) is not LandCell cell || !cell.Coast || _fronts.OwnerOf(cell) == group.SideId)
                        continue;
                    double nm = GeoPoint.DistanceNm(new GeoPoint(at.Lat, lon), new GeoPoint(plat, plon));
                    if (nm < bestNm - 1e-9 || best != null && Math.Abs(nm - bestNm) <= 1e-9 && cell.Index < best.Index)
                    {
                        best = cell;
                        bestNm = nm;
                    }
                }
            return best;
        }

        // A landing on a coast by `group`: its beachhead the enemy coastal cell nearest it, handed over, the landing ashore there (its side's
        // groups holding off that coast with it land together), its front open.
        private void LandOnCoast(TaskForce group, LandCell beach)
        {
            var with = new List<TaskForce> { group };
            foreach (string key in _state.Fronts.LandingHolds.Keys.ToList())
            {
                if (int.TryParse(key, out int id) && _state.TaskForces.FirstOrDefault(t => t.Id == id) is TaskForce other && other != group && other.SideId == group.SideId
                    && Beach(other) is LandCell theirs && _fronts.FrontOf(theirs) == _fronts.FrontOf(beach))
                {
                    with.Add(other);
                    _state.Fronts.LandingHolds.Remove(key);
                }
            }
            _state.Fronts.LandingHolds.Remove(group.Id.ToString(System.Globalization.CultureInfo.InvariantCulture));
            string frontId = _fronts.FrontOf(beach);
            bool wasOpen = _fronts.Standing(frontId).Open;
            _fronts.HandOver(beach, group.SideId);
            string place = PlaceName(beach);
            Land(beach, group.SideId, with, place);
            if (!wasOpen && Mixed(frontId))
                Opened(frontId, beach, group.SideId, place);
            else
                _fronts.Standing(frontId).Entries[group.SideId] = beach.Id;
            Fronts(announce: true);
        }

        // (The landing forces create one division in the beachhead cell: the landing's own battalions leave the ships to become
        // that division.) The landing groups (`taking`: those taking the base, or landing on the coast with it) put their battalions ashore
        // in `cell` as one division (its strength 100 % at DivisionBattalions, more giving no more); their landing ships empty
        // (Invasions.SetEmpty). Null with none.
        private DivisionState Land(LandCell cell, string side, List<TaskForce> taking, string place)
        {
            List<TaskForce> groups = taking.Where(t => t.SideId == side && t.AtSea && t.Convoy == null && _invasions.Battalions(t) > 0).ToList();
            int battalions = groups.Sum(_invasions.Battalions);
            if (battalions <= 0)
                return null;
            TaskForce lead = groups.OrderByDescending(_invasions.Battalions).ThenBy(t => t.Id).First();
            var (nation, type) = LandingTemplate(side, lead.Nation, cell);
            if (nation == null)
                return null;
            DivisionState division = _fronts.AddDivision(side, nation, type, $"{lead.Name} Landing Force", cell, 100.0 * battalions / DivisionBattalions);
            foreach (Hull ship in groups.SelectMany(t => t.Ships).Where(s => _invasions.BattalionsOf(s) > 0).ToList())
            {
                _invasions.SetEmpty(ship);
                _state.Consolidating.RemoveAll(c => c.ShipId == ship.Id);
            }
            foreach (TaskForce group in groups)
                _state.Tell(side, $"{group.Name}'s battalions are ashore {Invasions.At(place)} with the {division.Name}: its landing ships embark again in any port of ours ({Invasions.ReembarkHours:0} h at a depot or naval base, {Invasions.ReembarkPortHours:0} h at another).",
                            MessageKind.Landing, MessageLevel.Notice, group.Position, group.Id);
            return division;
        }

        // The landing division's nation and type: the landing group's flag if its nation has a division template, else the nation of its
        // side's pools or divisions in the region there, else any nation of its side with one; marines first.
        private (string Nation, string Type) LandingTemplate(string side, string flag, LandCell cell)
        {
            LandRegionDefinition region = _fronts.RegionOf[cell.Index] >= 0 ? _state.Definition.Regions[_fronts.RegionOf[cell.Index]] : null;
            IEnumerable<string> nations = new[] { flag }
                .Concat(region?.reinforcements?.Where(r => r.side == side).Select(r => r.nation) ?? Enumerable.Empty<string>())
                .Concat(region?.divisions?.Where(d => d.side == side).Select(d => d.nation) ?? Enumerable.Empty<string>())
                .Concat(_state.Definition.Side(side)?.nations ?? new List<string>())
                .Concat(_state.Definition.Regions.SelectMany(r => r.divisions ?? new List<DivisionDefinition>()).Where(d => d.side == side).Select(d => d.nation));
            foreach (string nation in nations.Where(n => n != null).Distinct())
                foreach (string type in LandingTypes)
                    if (_state.Definition.DivisionTemplate(nation, type) != null)
                        return (nation, type);
            return (null, null);
        }

        // A front opened by a landing or a capture: the opener's reinforcements through its beachhead from now on; both told.
        private void Opened(string frontId, LandCell cell, string opener, string place)
        {
            LandFrontState front = _fronts.Standing(frontId);
            if (!front.Open)
            {
                front.Open = true;
                front.OpenedAt = _state.Now;
                front.WonBy = null;
                // ((Rework I0: opening offensive) Its opener's first week, the defenders caught at 70 %.)
                front.Opener = opener;
                _fronts.Battle.Surprise(frontId, opener);
            }
            front.Entries[opener] = cell.Id;
            string name = _fronts.FrontName(frontId, cell);
            Event(frontId, FrontEventKind.FrontOpened, opener, place, cell);
            // ((Rework H4) "A front moves": a fast-forward stop, as a key city falling.)
            _state.Tell(opener, $"{name}: our troops are ashore {Invasions.At(place)}; the fighting there has begun.", MessageKind.Landing, MessageLevel.Notice, cell.Centre)
                .Stops(FastForwardStop.FrontMoved, gain: true);
            foreach (SideDefinition other in _state.Definition.sides.Where(s => s.id != opener))
                _state.Tell(other.id, $"{name}: the enemy is ashore {Invasions.At(place)}; the fighting there has begun.", MessageKind.Landing, MessageLevel.Alert, cell.Centre)
                    .Stops(FastForwardStop.FrontMoved);
        }

        // A cell's name for the notices: its key city, else its base, else "near" the nearest key city within 300 km, else its front's.
        public string PlaceName(LandCell cell)
        {
            if (cell.Cities.Length > 0)
                return cell.Cities[0];
            if (cell.BaseIds.Length > 0 && _state.Base(cell.BaseIds[0]) is BaseDefinition b)
                return b.name;
            KeyCityDefinition near = _cities.Values.Where(c => GeoPoint.DistanceNm(new GeoPoint(c.lat, c.lon), cell.Centre) <= 300 / 1.852)
                .OrderBy(c => GeoPoint.DistanceNm(new GeoPoint(c.lat, c.lon), cell.Centre)).FirstOrDefault();
            return near != null ? $"near {near.name}" : _fronts.FrontName(_fronts.FrontOf(cell));
        }

        // --- Cities ----------------------------------------------------------------------------------------

        public static (double Loss, double Gain) CityValue(KeyCityDefinition city) => city.Tier switch
        {
            KeyCityDefinition.Capital => (CapitalLoss, CapitalGain),
            KeyCityDefinition.Major => (MajorLoss, MajorGain),
            _ => (MinorLoss, MinorGain),
        };

        // A cell's key cities changing hands: taken from their home side (the cell's start owner), its loss and the taker's gain; given back
        // to it, both reversed. Once each way (FrontState.CitiesLost).
        private void Cities(string frontId, LandCell cell, string taker)
        {
            if (cell.Cities.Length == 0)
                return;
            string home = _fronts.StartOwnerOf(cell);
            string enemy = WarEnding.EnemyOf(_state, home);
            foreach (string name in cell.Cities)
            {
                if (!_cities.TryGetValue(name, out KeyCityDefinition city))
                    continue;
                var (loss, gain) = CityValue(city);
                bool capital = city.Tier == KeyCityDefinition.Capital;
                if (taker != home && _state.Fronts.CitiesLost.Add(name))
                {
                    WarWill.FrontMilestone(_state, home, -loss, $"{name} lost");
                    WarWill.FrontMilestone(_state, taker, gain, $"{name} taken");
                    Event(frontId, FrontEventKind.CityTaken, taker, name, cell);
                    // ((Rework H4) "A key city falls": a fast-forward stop, either way.)
                    _state.Tell(home, $"{name} has fallen to the enemy.", MessageKind.Landing, capital ? MessageLevel.Alert : MessageLevel.Notice, cell.Centre)
                        .Stops(FastForwardStop.FrontMoved);
                    _state.Tell(taker, $"Our troops have taken {name}.", MessageKind.Landing, MessageLevel.Notice, cell.Centre).Stops(FastForwardStop.FrontMoved, gain: true);
                }
                else if (taker == home && _state.Fronts.CitiesLost.Remove(name))
                {
                    WarWill.FrontMilestone(_state, home, loss, $"{name} retaken");
                    WarWill.FrontMilestone(_state, enemy, -gain, $"{name} lost");
                    Event(frontId, FrontEventKind.CityRetaken, home, name, cell);
                    _state.Tell(home, $"Our troops have retaken {name}.", MessageKind.Landing, MessageLevel.Notice, cell.Centre).Stops(FastForwardStop.FrontMoved, gain: true);
                    _state.Tell(enemy, $"{name} is lost: the enemy has retaken it.", MessageKind.Landing, MessageLevel.Notice, cell.Centre).Stops(FastForwardStop.FrontMoved);
                }
            }
        }

        // --- Fronts opened and won ---------------------------------------------------------------------------

        // Both sides hold cells of a front.
        // (Rework I0) The side holding cells of the other's country in a front, if one only (LandBattle's invader).
        private string Invader(LandFronts.FrontKey key)
        {
            string invader = null;
            for (int s = 0; s < _fronts.Sides.Length; s++)
                if (key.Abroad[s] > 0)
                {
                    if (invader != null)
                        return null;
                    invader = _fronts.Sides[s];
                }
            return invader;
        }

        private bool Mixed(string frontId) => _fronts.Key(frontId) is LandFronts.FrontKey key && key.Held.Count(h => h > 0) >= 2;

        // The fronts whose cells changed hands: one both sides now hold opens (`announce`: a front the fighting spreads to, its notice); one
        // a single side now holds all of goes quiet, won (Quiet).
        private void Fronts(bool announce)
        {
            IEnumerable<int> keys = announce ? _fronts.ChangedKeys.ToList() : Enumerable.Range(0, _fronts.Keys.Count);
            _fronts.ChangedKeys.Clear();
            foreach (int k in keys)
            {
                LandFronts.FrontKey key = _fronts.Keys[k];
                bool mixed = key.Held.Count(h => h > 0) >= 2;
                LandFrontState front = mixed ? _fronts.Standing(key.Id) : _state.Fronts.Front(key.Id);
                if (front == null)
                    continue;
                if (mixed && !front.Open)
                {
                    // ((Audit L26) Who held all of it, the side the fighting spread against: its winner when it went quiet, else its owner.)
                    string held = front.WonBy ?? key.Owner;
                    front.Open = true;
                    front.WonBy = null;
                    if (!announce && front.OpenedAt == default)
                    {
                        front.OpenedAt = _state.Now;
                        // ((Rework I0: opening offensive) A front open at the start (a country's: a region's opener is set
                        // by LandFronts.Start): the side holding the other's country there opens it, if one only.)
                        front.Opener ??= Invader(key);
                        if (front.Opener != null)
                            _fronts.Battle.Surprise(key.Id, front.Opener);
                    }
                    if (announce)
                    {
                        front.OpenedAt = _state.Now;
                        // (The fighting spread to it: the first cell its newcomer holds names the place.)
                        // ((Audit L26) The side other than the one that held all of it: a region's front both held at the start has no owner, and
                        // the first side was taken whoever came back.)
                        string opener = _fronts.Sides.Where(s => s != held).FirstOrDefault(s => key.Held[_fronts.SideIndex(s)] > 0) ?? _fronts.Sides[0];
                        // ((Rework I0) Its newcomer the opener, the defenders caught at 70 %.)
                        front.Opener = opener;
                        _fronts.Battle.Surprise(key.Id, opener);
                        LandCell first = key.Cells.Select(i => _fronts.Map.Cells[i]).FirstOrDefault(c => _fronts.OwnerOf(c) == opener && _fronts.Contact[c.Index]);
                        Event(key.Id, FrontEventKind.FrontOpened, opener, first != null ? PlaceName(first) : key.Name, first);
                        foreach (string side in _fronts.Sides)
                            _state.Tell(side, $"{_fronts.FrontName(key.Id, first)}: the fighting has spread there.", MessageKind.Landing, MessageLevel.Notice, first?.Centre)
                                .Stops(FastForwardStop.FrontMoved);
                    }
                }
                else if (!mixed && front.Open)
                    Quiet(key, _fronts.Sides[Array.FindIndex(key.Held, h => h > 0)]);
            }
        }

        // (The loser takes a war will blow about the size of the front.) BlowPerWeight x its key cities' weights less BlowLess, within
        // BlowLeast..BlowMost: a region's own cities (H3's), a country's front the key cities on its cells. ((1.0.1: halved,
        // rounded up like the cities) 1.0's blow (within 10..30) over BlowShare, rounded up: 5..15.)
        public static double Blow(IEnumerable<KeyCityDefinition> cities) =>
            Math.Ceiling(Math.Max(BlowLeast * BlowShare, Math.Min(BlowMost * BlowShare, Math.Round(BlowPerWeight * cities.Sum(c => c.Weight) - BlowLess))) / BlowShare);

        public double Blow(string frontId)
        {
            if (_fronts.Key(frontId) is not LandFronts.FrontKey key)
                return BlowLeast;
            if (key.Region != null)
                return Blow(key.Region.cities ?? new List<KeyCityDefinition>());
            return Blow(key.Cells.SelectMany(i => _fronts.Map.Cells[i].Cities).Where(_cities.ContainsKey).Select(n => _cities[n]));
        }

        // Whether `loser` held the front it has just lost (it pays the blow): any side on a front both held at the start; its owner; the
        // other side once it had won it from the owner (LostBy the owner). Not a landing the owner threw back before ever losing the front.
        private static bool Held(LandFronts.FrontKey key, LandFrontState front, string loser) =>
            key.Owner == null || loser == key.Owner || front.LostBy == key.Owner;

        // (A front is never closed for good.) A front all `winner`'s: quiet (opened again by any capture, landing or
        // fighting there), the opener's ways in forgotten. A front the loser held: its blow, once a loss (LostBy); a landing thrown back by
        // the owner: no blow. Both told; the war's end looked at.
        private void Quiet(LandFronts.FrontKey key, string winner)
        {
            LandFrontState front = _fronts.Standing(key.Id);
            front.Open = false;
            front.WonBy = winner;
            front.WonAt = _state.Now;
            front.Entries.Clear();
            Event(key.Id, FrontEventKind.FrontWon, winner, key.Name, null);
            List<string> losers = _state.Definition.sides.Where(s => s.id != winner).Select(s => s.id).ToList();
            if (!losers.Any(l => Held(key, front, l)))
            {
                foreach (string loser in losers)
                    _state.Tell(loser, $"{key.Name}: our troops ashore are gone; the landing has failed.", MessageKind.Landing, MessageLevel.Alert).Stops(FastForwardStop.FrontMoved);
                _state.Tell(winner, $"{key.Name}: the enemy landing is thrown back; the front is quiet.", MessageKind.Landing, MessageLevel.Alert).Stops(FastForwardStop.FrontMoved, gain: true);
                EndsTheWar();
                return;
            }
            double blow = Blow(key.Id);
            foreach (string loser in losers.Where(l => Held(key, front, l) && front.LostBy != l))
            {
                WarWill.FrontMilestone(_state, loser, -blow, $"{key.Name} lost");
                front.LostBy = loser;
            }
            foreach (string loser in losers)
                _state.Tell(loser, $"{key.Name} is lost: the enemy holds all of it.", MessageKind.Landing, MessageLevel.Alert).Stops(FastForwardStop.FrontMoved);
            _state.Tell(winner, $"{key.Name} is won: all of it is ours.", MessageKind.Landing, MessageLevel.Alert).Stops(FastForwardStop.FrontMoved, gain: true);
            EndsTheWar();
        }

        // --- The war's end ---------------------------------------------------------------------------------

        // The war ended on land, decisively, if one of "landWar" "ends" says so (see the class); nothing else ends it here.
        public void EndsTheWar()
        {
            if (!_fronts.On || !WarWill.On(_state) || _state.Decided)
                return;
            foreach (var (rule, _) in _ends)
                if (Lost(rule))
                {
                    _state.OverrunWhat = rule.name;
                    WarEnding.End(_state, WarEnding.EnemyOf(_state, rule.loser), WarEndKind.Overrun);
                    return;
                }
        }

        // Whether a war-end rule's loser has lost (see LandEndDefinition).
        public bool Lost(LandEndDefinition rule)
        {
            int watch = _ends.FirstOrDefault(e => e.Rule == rule).Watch;
            if (!_ends.Any(e => e.Rule == rule) || _fronts.WatchCount(watch) == 0)
                return false;
            string enemy = WarEnding.EnemyOf(_state, rule.loser);
            switch (rule.rule)
            {
                case LandEndDefinition.NoLand:
                    return _fronts.WatchHeld(watch, rule.loser) == 0;
                case LandEndDefinition.AllLand:
                    if (_fronts.WatchHeld(watch, rule.loser) > 0)
                        return false;
                    var countries = new HashSet<string>(rule.countries ?? new List<string>());
                    TerritoryDefinition home = rule.territory != null && _state.Definition.territories.TryGetValue(rule.loser, out List<TerritoryDefinition> homes)
                        ? homes.FirstOrDefault(t => t.name == rule.territory) : null;
                    return _state.Definition.bases.Where(b => CellOf(b.id) is LandCell c && countries.Contains(c.Country) || home != null && home.Contains(b.lat, b.lon))
                        .All(b => _state.OwnerOf(b.id) != rule.loser);
                case LandEndDefinition.Capital:
                    if (!_capitals.TryGetValue(rule.city, out LandCell capital))
                        _capitals[rule.city] = capital = _fronts.Map.Cells.FirstOrDefault(c => c.Cities.Contains(rule.city));
                    return capital != null && _fronts.OwnerOf(capital) == enemy
                           && _fronts.WatchHeld(watch, enemy) >= rule.share * _fronts.WatchCount(watch);
            }
            return false;
        }

        public IEnumerable<LandEndDefinition> Ends => _ends.Select(e => e.Rule);

        // --- Readouts (H4) ---------------------------------------------------------------------------------

        private void Event(string frontId, FrontEventKind kind, string side, string name, LandCell cell, FrontEventAudience audience = FrontEventAudience.Both) =>
            _state.Fronts.Add(new FrontEvent { When = _state.Now, FrontId = frontId, Kind = kind, SideId = side, Name = name, CellId = cell?.Id, Audience = audience });

        // A side's bases threatened now, the soonest deadline first.
        public List<BaseThreat> ThreatenedBases(string sideId) =>
            _state.Fronts.Threats.Where(t => t.SideId == sideId).OrderBy(t => t.Deadline).ThenBy(t => t.BaseId, StringComparer.Ordinal).ToList();

        // The front events since `since`, oldest first.
        public List<FrontEvent> EventsSince(DateTime since) => _state.Fronts.Events.Where(e => e.When >= since).ToList();
    }
}
