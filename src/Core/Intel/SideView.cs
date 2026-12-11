using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.State;

namespace DynamicCampaignMod.Core.Intel
{
    // An enemy group as a side knows it.
    internal sealed class KnownEnemy
    {
        public int MoverId;
        public ContactKind Kind;
        public GeoPoint Position;
        public int Count;
        public bool Identified;
        public DateTime Seen;
        // How far it may be from Position by now (0 when seen now).
        public double UncertaintyNm;
        // (0.24.3: a spotter is required) A spotter of its side (a recon or patrol aircraft, a ship, a submarine) held it within
        // SpottedHours (SideIntel.Spotted); with the fog off the AI sees all and needs none. ((Rework P1) In the enemy's view of the truth
        // too, as its units hold it: a raid still waits for a spotter.)
        public bool Spotted;
    }

    // Everything one side may base decisions on: its own forces, and the enemy as far as it knows it. The
    // enemy AI plans from this, and so will the player's map.
    // Fog off: every enemy group, exactly where it is. Fog on: the side's contacts.
    // ((Rework P1) Which of the two a commander gets is Knowledge.Truth's: the truth for the enemy's, the campaign's fog for the player's
    // side, his Automatic commanders and the allied fleets included: SideView.For.)
    internal sealed class SideView
    {
        // (0.24.3: a spotter is required) How lately a spotter must have held a group for a raid to go at it: an aircraft's; (rework A)
        // a ship's or a submarine's a sixth of it, 10 min, as they sail 6x on the map (Contact.MapFactor).
        public const double SpottedHours = 1;

        public string SideId;
        public DateTime Now;
        public bool FogOfWar;
        public List<Mover> Own = new List<Mover>();
        public List<TaskForce> InPort = new List<TaskForce>();
        public List<Squadron> Squadrons = new List<Squadron>();
        public List<BaseDefinition> Bases = new List<BaseDefinition>();
        public List<KnownEnemy> Enemies = new List<KnownEnemy>();

        public IEnumerable<KnownEnemy> EnemiesWithin(GeoPoint point, double nm) =>
            Enemies.Where(e => GeoPoint.DistanceNm(point, e.Position) <= nm).OrderBy(e => GeoPoint.DistanceNm(point, e.Position));

        // ((Rework P1) The enemy's groups in port, in the truth's view only (Knowledge.Truth; empty under the fog): what its passes that count
        // ships in a port read (Commander.KnownGroups). By group id. Not in Enemies: no pass that acts on groups at sea is handed them. Listed
        // when first read: a view is built at every look, few read this. Read then, not when the view was built: a view kept across steps
        // would list the ports of the step it is first read in. Every view is built for its look and dropped (ViewNow's are made again each
        // step), so the two are the same today; snapshot it before keeping a view longer.)
        public List<TaskForce> EnemiesInPort
        {
            get => _enemiesInPort ??= _inPortOf?.Invoke() ?? new List<TaskForce>();
            set => _enemiesInPort = value;
        }
        private List<TaskForce> _enemiesInPort;
        private Func<List<TaskForce>> _inPortOf;

        // ((Rework P1) A view made from `parent` (BaseCommand's scoped views) reads its EnemiesInPort through it when first
        // read, so copying a view doesn't list them.)
        public SideView InPortOf(SideView parent)
        {
            _enemiesInPort = null;
            _inPortOf = () => parent.EnemiesInPort;
            return this;
        }

        // (Rework P1) The view of the commander of `sideId` (at `node` of the command tree, for the player's side), with the fog Knowledge.Truth
        // gives it: the truth for every side the player doesn't command, the campaign's fog for his. Every commander's view of the sim is built
        // here; the one other door in the sim is Sensed.
        public static SideView For(CampaignState state, string sideId, Func<Mover, ContactKind> kindOf, CommandNode node = null) =>
            Build(state, sideId, Knowledge.Fogged(state, sideId, node), kindOf);

        // ((Rework P1) The units' picture of `sideId`, whoever commands it: its contacts while the sensor sweep runs
        // (Knowledge.SensorsSweep), everything with the campaign's fog off. What a player can read of any side's knowledge is built from it
        // (the causes shown on the lanes, Lanes.Weigh), never from For.)
        // ((1.0.1, game master takeover, package 4, row 58) On a side whose units sweep thin (Knowledge.Thin): the truth for his surface groups and
        // flights, its contacts for his submarine groups (ThinPicture): the lane causes read it so (Lanes.Weigh).)
        public static SideView Sensed(CampaignState state, string sideId, Func<Mover, ContactKind> kindOf)
        {
            if (!Knowledge.Thin(state, sideId))
                return Build(state, sideId, Knowledge.SensorsSweep(state), kindOf);
            SideView view = Build(state, sideId, false, kindOf);
            view.Enemies = ThinPicture(state, sideId, view.Enemies);
            return view;
        }

        // ((Package 4) The units' picture of a thin side (Knowledge.Thin) from its plan's truth (`truth`, a truth view's enemies): every surface group
        // and flight as it is; a submarine group only as its units' contact on it (the thin sweep's: Detection), where that has it, or not at all.)
        public static List<KnownEnemy> ThinPicture(CampaignState state, string sideId, List<KnownEnemy> truth)
        {
            SideIntel intel = state.IntelOf(sideId);
            var held = new List<KnownEnemy>(truth.Count);
            foreach (KnownEnemy e in truth)
            {
                if (e.Kind != ContactKind.Submarine)
                    held.Add(e);
                else if (intel.Contacts.TryGetValue(e.MoverId, out Contact c))
                    held.Add(new KnownEnemy
                    {
                        MoverId = c.MoverId, Kind = c.Kind, Position = c.Position, Count = c.Count, Identified = c.Identified, Seen = c.LastSeen,
                        UncertaintyNm = c.UncertaintyNm(state.Now), Spotted = e.Spotted,
                    });
            }
            return held;
        }

        // ((1.0.5, A1) An allied truth view's companion (AlliedTruth): the fog view of its side it was made beside, which what the enemy's bases
        // hold is read from (Commander.KnownAircraft, KnownGroups, UnknownField). Null in every other view.)
        public SideView Seen;

        // ((1.0.5, A1: straight at it, on intelligence; boats must be found, a base holds what was seen) The
        // view of an AI commander of the player's side (Knowledge.Truth with its node; Commander.ViewFor picks it, made once a round): every
        // enemy surface group, landing force and flight where it is, its make-up known; an enemy submarine group only as his side's contact on it
        // (ThinPicture, the game master's own rule for his boats); no enemy group in port (EnemiesInPort empty) and the bases' holdings read from
        // `seen`, his side's fog view. A raid's spotter as his units hold it (Spotted, from his side's sweep, as Build gives it).
        public static SideView AlliedTruth(CampaignState state, string sideId, Func<Mover, ContactKind> kindOf, SideView seen)
        {
            SideView view = Build(state, sideId, false, kindOf);
            view.Enemies = ThinPicture(state, sideId, view.Enemies);
            view.EnemiesInPort = new List<TaskForce>();
            view.Seen = seen;
            return view;
        }

        // ((1.0.5, A1: CommandReact built AlliedTruth every 5 minutes while an enemy flight was up) The view of his
        // side's air commanders' look between rounds (Commander.CommandReact reads only the enemy's flights): `fog` as it is, with every enemy
        // flight where it is in place of the flights it holds; a pass over the flights alone. The bases as `fog` saw them (Seen).
        public static SideView AlliedAir(CampaignState state, SideView fog)
        {
            var view = (SideView)fog.MemberwiseClone();
            view.FogOfWar = false;
            view.Seen = fog;
            view._enemiesInPort = new List<TaskForce>();
            view._inPortOf = null;
            view.Enemies = fog.Enemies.Where(e => e.Kind != ContactKind.Air).ToList();
            foreach (Flight f in state.Flights)
                if (f.SideId != fog.SideId)
                    view.Enemies.Add(new KnownEnemy
                    {
                        MoverId = f.Id, Kind = ContactKind.Air, Position = f.Position, Count = f.Airframes.Count, Identified = true, Seen = state.Now,
                        Spotted = fog.Enemies.Any(e => e.MoverId == f.Id && e.Spotted),
                    });
            return view;
        }

        // ((1.0.5, A1: CommandAgain built a whole truth view at each step a group's task ended) Between rounds, a
        // truth view from `round` (the last round's, under CampaignAI.PlanEveryHours old) and `fog` (this step's): the round's enemy surface groups
        // and flights where they are now (gone or in port: left out), the submarines as `fog` holds them now; the rest `fog`'s. A pass over the
        // round's enemies alone; a group out to sea since the round waits for the next one.
        public static SideView AlliedAgain(CampaignState state, SideView fog, SideView round)
        {
            var view = (SideView)fog.MemberwiseClone();
            view.FogOfWar = false;
            view.Seen = fog;
            view._enemiesInPort = new List<TaskForce>();
            view._inPortOf = null;
            view.Enemies = new List<KnownEnemy>(round.Enemies.Count);
            foreach (KnownEnemy e in round.Enemies)
                if (e.Kind != ContactKind.Submarine && state.Mover(e.MoverId) is Mover m)
                    view.Enemies.Add(new KnownEnemy
                    {
                        MoverId = e.MoverId, Kind = e.Kind, Position = m.Position, Count = m is TaskForce t ? t.Ships.Count : ((Flight)m).Airframes.Count,
                        Identified = true, Seen = state.Now, Spotted = e.Spotted,
                    });
            view.Enemies.AddRange(fog.Enemies.Where(e => e.Kind == ContactKind.Submarine));
            return view;
        }

        // (The raw builder, with the fog given: the sim goes through For or Sensed; the tests of the contacts' picture call it as it is.)
        public static SideView Build(CampaignState state, string sideId, bool fogOfWar, Func<Mover, ContactKind> kindOf)
        {
            var view = new SideView
            {
                SideId = sideId,
                Now = state.Now,
                FogOfWar = fogOfWar,
                Own = state.Movers.Where(m => m.SideId == sideId).ToList(),
                InPort = state.TaskForces.Where(t => t.SideId == sideId && !t.AtSea).ToList(),
                Squadrons = state.Squadrons.Where(s => s.SideId == sideId).ToList(),
                Bases = state.Definition.bases.Where(b => state.OwnerOf(b.id) == sideId).ToList(),
            };
            if (fogOfWar)
            {
                // (By group id, not the dictionary's order, which after a save and load can differ from before as contacts
                // come and go: the AI's choices among equals stay the same either way, 0.22.)
                SideIntel intel = state.IntelOf(sideId);
                view.Enemies = state.IntelOf(sideId).Contacts.Values.OrderBy(c => c.MoverId).Select(c => new KnownEnemy
                {
                    MoverId = c.MoverId,
                    Kind = c.Kind,
                    Position = c.Position,
                    Count = c.Count,
                    Identified = c.Identified,
                    Seen = c.LastSeen,
                    UncertaintyNm = c.UncertaintyNm(state.Now),
                    Spotted = intel.Spotted.TryGetValue(c.MoverId, out DateTime held) && (state.Now - held).TotalHours <= SpottedHours / Contact.MapFactor(c.Kind),
                }).ToList();
            }
            else
            {
                // ((Rework P1: a raid against the player still needs a spotter holding the target first) The truth, but Spotted as its
                // units hold it: from the sweep (SideIntel.Spotted, as under the fog) while it runs (Knowledge.SensorsSweep); with the campaign's
                // fog off nothing sweeps and every group counts as held, as before.)
                bool sweep = Knowledge.SensorsSweep(state);
                SideIntel intel = sweep ? state.IntelOf(sideId) : null;
                // ((1.0.1, game master takeover, package 4) A thin side's sweep makes no spotter's sightings (Detection): a raid's target at sea is
                // held by one of its Spot flights near it (Knowledge.SpotterHolds), the shadow asked by the raid itself; a sighting still kept from
                // before its takeover (SideIntel.Spotted, fresh) holds as before until it lapses.)
                Dictionary<int, List<GeoPoint>> spots = sweep && Knowledge.Thin(state, sideId) ? Knowledge.SpotFlights(state, sideId) : null;
                view.Enemies = state.Movers.Where(m => m.SideId != sideId).Select(m =>
                {
                    ContactKind kind = kindOf(m);
                    return new KnownEnemy
                    {
                        MoverId = m.Id,
                        Kind = kind,
                        Position = m.Position,
                        Count = m is TaskForce t ? t.Ships.Count : ((Flight)m).Airframes.Count,
                        Identified = true,
                        Seen = state.Now,
                        Spotted = !sweep || spots != null && Knowledge.SpotterHolds(spots, m)
                                         || intel.Spotted.TryGetValue(m.Id, out DateTime held) && (state.Now - held).TotalHours <= SpottedHours / Contact.MapFactor(kind),
                    };
                }).ToList();
                view._inPortOf = () => state.TaskForces.Where(t => t.SideId != sideId && !t.AtSea).OrderBy(t => t.Id).ToList();
            }
            return view;
        }
    }
}
