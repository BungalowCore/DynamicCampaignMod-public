using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Geo;

namespace DynamicCampaignMod.Core.BattleAI
{
    // ((Package K) A jamming strobe one of the side's own ships or aircraft took (the game's ObjectBase._jamBearings, which its ESM and
    // search radars fill with the bearing of each jammer jamming it): the unit (`Tag`, a ship's campaign tag or an aircraft's key), where it
    // was, the bearing, the battle minute. Only the bearing: never where the jammer is.)
    internal sealed class JamStrobe
    {
        public string Tag, Name;
        public bool Airborne;
        public GeoPoint From;
        public double BearingDeg, Minutes;
    }

    // ((Package K) A bearing-only track its commanders build from the strobes (ElectronicWarfare.Tracks): a line from `From` on `BearingDeg`,
    // its jammer taken `RangeNm` down it (`Position`), or, crossed by a second line from elsewhere, at the cross-fix (`Fixed`).)
    internal sealed class JamTrack
    {
        public string Key;
        public GeoPoint From, Position;
        public double BearingDeg, RangeNm;
        public bool Fixed;
        public int Strobes;
        // (Airborne: from aircraft's strobes only; Minutes: its latest strobe's.)
        public bool Airborne;
        public double Minutes;
        public readonly List<string> Tags = new List<string>();
    }

    // ((Package K) A scout's radar as last ordered: on or off (null: never), the rule it went by, the battle minute its sweeps began.)
    internal sealed class ScoutRadarMemory
    {
        public bool? On;
        public string Rule;
        public double? SweepFrom;
    }

    // ((Package K) A strike's stand-off jammers: how many launched and of what, where they first hold, how far out and how far off the axis
    // they orbit, the strike's hold on deck for them; those up (by key), sent home, jamming; their stations as last given; jamming since.)
    internal sealed class JamMemory
    {
        public string Type;
        public int Count;
        public double StandOffNm, OffsetDeg, HoldMinutes;
        public readonly HashSet<string> Keys = new HashSet<string>(), Sent = new HashSet<string>(), Jamming = new HashSet<string>();
        public readonly Dictionary<string, GeoPoint> Stations = new Dictionary<string, GeoPoint>();
        public GeoPoint? Aim;
        public double? OnAt;
    }

    // ((Package K) A ship's own jammer as last ordered: on or off, where it jams, the last minute it was wanted.)
    internal sealed class ShipJamMemory
    {
        public bool On;
        public GeoPoint Aim;
        public double WantedAt = double.NegativeInfinity;
    }

    // ((Package K) A scout's search radar on or off (the Game layer: ObjectBase.EnableAllRadars / DisableAllRadars, its deck's EMCON lifted;
    // held each look). `Quiet`: a sweep's turn under the same rule (given, not logged again).)
    internal sealed class ScoutRadarOrder : CommandOrder
    {
        public string Key, Type, Rule;
        public bool On, Quiet;

        public ScoutRadarOrder() => GroupId = -1;

        public override string Describe() => $"scout {Type ?? Key}: radar {(On ? "on" : "off")} ({Reason})";
    }

    // ((Package K) A strike's stand-off jammers launched from one deck: `Count` of `Type` in `Loadout`, flying to `HoldAt` (out from the deck
    // toward the target, as its escorts) until the strike is on its way.)
    internal sealed class JamLaunch
    {
        public string DeckTag, Type, Loadout;
        public int Count;
        public GeoPoint HoldAt;
    }

    internal enum JamStep
    {
        Station,
        On,
        Home,
    }

    // ((Package K) A strike's jammers (`Keys`): to their orbits (`Stations`, by key: Station), jamming at `Aim` (the side's own track of the
    // target: setOrder(Jam, GeoPosition), On; `Quiet` a re-aim), off and home (Home).)
    internal sealed class JamOrder : CommandOrder
    {
        public int Strike;
        public JamStep Step;
        public readonly List<string> Keys = new List<string>();
        public readonly Dictionary<string, GeoPoint> Stations = new Dictionary<string, GeoPoint>();
        public GeoPoint Aim;
        public string TargetName;
        public bool Quiet;

        public JamOrder() => GroupId = -1;

        public override string Describe() => Step switch
        {
            JamStep.Station => $"strike {Strike}'s jammers: {Keys.Count} to their orbits off {TargetName} ({Reason})",
            JamStep.On => $"strike {Strike}'s jammers: {Keys.Count} jam at {Aim} ({TargetName}, its side's track) ({Reason})",
            _ => $"strike {Strike}'s jammers: {Keys.Count} off and home ({Reason})",
        };
    }

    // ((Package K) A ship's own offensive jammer on (jamming toward `Aim`, a point its side holds: a raid's track, a missile's, its decoy's
    // threat bearing) or off. `Quiet`: a re-aim.)
    internal sealed class ShipJamOrder : CommandOrder
    {
        public string Tag, Name;
        public bool On, Quiet;
        public GeoPoint Aim;

        public override string Describe() => On ? $"{GroupName}: {Name} jams toward {Aim} ({Reason})" : $"{GroupName}: {Name}'s jammer off ({Reason})";
    }

    // (0.25, Battle AI overhaul, package K: electronic warfare: the AI makes use of
    // electronic warfare, and scout planes emit to find the target) The computer side's electronic warfare, by its doctrine, only
    // with the equipment it has, from what its own side knows:
    // 1. Scouts radiate (Scouts, from AirCommander.Plan after the deck plan): separately from their group's EMCON; a scout whose radar is its
    //    targeting (TargetingScouts: the Tu-95RT, Bear-D) radiates the whole time, any other search, patrol station or spotter in its
    //    doctrine's on/off sweeps (SweepOnMinutes / SweepOffMinutes); one launched from a group that is silent (its EMCON Silent, package A)
    //    only once ScoutQuietNm from it; off going home. AEW is the game's own (AirborneEarlyWarningOrbit.onEnter: EnableAllRadars).
    // 2. Stand-off jamming (JammersFor with a strike's order, Jammers each look after the SEAD): its EW aircraft (AboardPicture.Jammer) taken
    //    from what the strike, its escorts and its SEAD left aboard (one owner: DeckCommander.Take), held with the strike on its decks
    //    (StrikeOrder.JamHoldMinutes), then orbiting JamStandOffNm from the target's track (outside its SAMs as its side knows them,
    //    AirCommander.EscortStandOffNm) JamOffsetDeg either side of the raid's axis, jamming at the side's own track of the target from
    //    JamLeadMinutes before the raid reaches its launch point (its leader to its run's range), or as its SEAD fires, or as its run begins; home with it.
    // 3. Being jammed (Tracks, Jammed): the strobes on its ships and aircraft are a raid warning (DeckCommander.Level: its raid level; its
    //    groups radiate, Emcon), lines and cross-fixes (bearing-only tracks: never a salvo's target, an anti-ship missile has nothing to do
    //    at a jammer's strobe) its CAP is pushed out along to burn through (BurnThroughAxis, AirCommander.CapOf) when its doctrine and its
    //    fighters up allow.
    // 4. Radar-off attacks (Emcon; SalvoPlanner.Quality): a track held by ESM alone is a datum at its doctrine's EsmSalvoShare, its
    //    shooters' radars off until they have fired (EsmRadarsOff).
    // 5. Its ships' own jammers (ShipJams): on toward a missile seen coming or a raid within ShipJamNm, its decoy picket toward the threat
    //    (DecoyJams), never on a silent ship; off ShipJamOffMinutes after it is no longer wanted (jamming gives a ship away).
    internal static class ElectronicWarfare
    {
        // Scouts whose radar is their targeting (radiating the whole time whatever their doctrine): the Tu-95RT (Bear-D, Big Bulge).
        public static readonly HashSet<string> TargetingScouts = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "wp_tu-95rt" };
        // A scout of a silent group back inside ScoutQuietNm less QuietSlackNm goes quiet again (no flicker at the line).
        public const double QuietSlackNm = 5;
        // Strobes heard within StrobeMinutes count; strobes on bearings within LineDeg from places within LineNm are one line; two lines from
        // places CrossBaseNm or more apart, crossing at CrossLeastDeg or more within StrobeMaxNm ahead of both, give a cross-fix.
        public const double StrobeMinutes = 2, LineDeg = 10, LineNm = 15, CrossBaseNm = 3, CrossLeastDeg = 15, StrobeMaxNm = 250;
        // (Lines cross only taken within CrossPairMinutes from places at most CrossMaxBaseNm apart, a third confirming
        // within CrossConfirmNm when ambiguous; a strobe measured within StrobeErrorShipDeg (a ship's ESM) or StrobeErrorAirDeg (an aircraft's).)
        public const double CrossPairMinutes = 1, CrossMaxBaseNm = 80, CrossConfirmNm = 8, StrobeErrorShipDeg = 1.5, StrobeErrorAirDeg = 3;
        // A strike's jammers re-stationed / re-aimed once their point moves JamReaimNm; their orbit within JamRadiusShare of their radius.
        public const double JamReaimNm = 5, JamRadiusShare = 0.8;
        // A ship's jammer re-aimed once its aim's bearing turns ShipReaimDeg; off ShipJamOffMinutes after it is last wanted; a decoy picket
        // jams toward the threat with enemy aircraft within DecoyJamFactor x ShipJamNm, at a point DecoyJamAheadNm out on its bearing.
        public const double ShipReaimDeg = 10, ShipJamOffMinutes = 2, DecoyJamFactor = 2, DecoyJamAheadNm = 30, ShipJamHoldShare = 1.2;
        // A group jammed keeps its radars on JammedMinutes after its last strobe (a jammer's cone sweeping across it).
        public const double JammedMinutes = 5;
        // Burn-through: at least BurnThroughFighters of its fighters up on CAP to push the CAP out along a strobe.
        public const int BurnThroughFighters = 2;

        // ---- 1. Scouts radiate ----

        public static void Scouts(BattlePicture picture, Doctrine d, CommanderMemory memory, List<CommandOrder> orders)
        {
            if (!picture.EwOps)
                return;
            AirMemory air = memory.Air;
            var here = new HashSet<string>(picture.Aircraft.Select(a => a.Key));
            foreach (string gone in air.ScoutRadars.Keys.Where(k => !here.Contains(k)).ToList())
                air.ScoutRadars.Remove(gone);
            foreach (AircraftPicture a in picture.Aircraft.Where(a => a.Scout && a.HasRadar && a.Mission != AirMission.Aew).OrderBy(a => a.Key, StringComparer.Ordinal))
            {
                if (!air.ScoutRadars.TryGetValue(a.Key, out ScoutRadarMemory m))
                    air.ScoutRadars[a.Key] = m = new ScoutRadarMemory();
                var (on, rule, why) = ScoutRule(picture, d, memory, a, m);
                if (m.On == on && m.Rule == rule)
                    continue;
                orders.Add(new ScoutRadarOrder { Key = a.Key, Type = a.Type, On = on, Rule = rule, Quiet = m.Rule == rule, Reason = why });
                m.On = on;
                m.Rule = rule;
            }
        }

        // Whether `a`'s radar is on at this look, the rule (continuous, sweep, quiet, home) and why.
        public static (bool On, string Rule, string Why) ScoutRule(BattlePicture picture, Doctrine d, CommanderMemory memory, AircraftPicture a, ScoutRadarMemory m)
        {
            double now = picture.Minutes;
            if (a.Leaving)
            {
                m.SweepFrom = null;
                return (false, "home", "going home: its radar off");
            }
            var silent = SilentHome(picture, memory, a);
            if (silent != null)
            {
                var (home, group) = silent.Value;
                double nm = GeoPoint.DistanceNm(a.Position, home), need = d.ScoutQuietNm - (m.On == true ? QuietSlackNm : 0);
                if (nm < need - 1e-9)
                {
                    m.SweepFrom = null;
                    return (false, "quiet", $"{d.Name}: {nm:0} nm from {group}, silent: its radar off until {d.ScoutQuietNm:0} nm out (not to give the group away)");
                }
            }
            if (TargetingScouts.Contains(a.Type ?? ""))
                return (true, "continuous", "its radar is its targeting: on the whole time");
            // (An AEW type on a search or a spotter's orbit: its radar is its sensor, on the whole time.)
            if (a.AewType)
                return (true, "continuous", "an AEW aircraft: its radar on the whole time");
            if (d.SweepOffMinutes <= 1e-9)
                return (true, "continuous", $"{d.Name}: its radar on the whole time");
            m.SweepFrom ??= now;
            double cycle = Math.Max(1e-6, d.SweepOnMinutes + d.SweepOffMinutes);
            double into = (now - m.SweepFrom.Value) % cycle;
            bool sweeping = into < d.SweepOnMinutes - 1e-9;
            return (sweeping, "sweep", $"{d.Name}: radar sweeps of {d.SweepOnMinutes:0} min every {cycle:0} (on/off; not logged again)");
        }

        // Where the silent group `a` was launched from is (its home deck among the side's commanded groups whose EMCON is Silent), and its
        // name; null: none (an airfield, a group radiating, a campaign spotter from beyond the battle).
        public static (GeoPoint At, string Group)? SilentHome(BattlePicture picture, CommanderMemory memory, AircraftPicture a)
        {
            if (string.IsNullOrEmpty(a.HomeTag))
                return null;
            foreach (GroupPicture g in picture.Groups)
            {
                UnitPicture deck = g.Units.FirstOrDefault(u => u.Tag == a.HomeTag);
                if (deck == null)
                    continue;
                return memory.Groups.TryGetValue(g.Id, out GroupMemory gm) && gm.Emcon == Emcon.Silent ? (deck.Position, g.Name) : ((GeoPoint, string)?)null;
            }
            return null;
        }

        // ---- 2. Stand-off jamming ----

        public const double JamWorthSamNm = 15;

        // The stand-off jammers for a strike on `target` from `decks` (its package's own first), and why; none for a doctrine without them or
        // a side whose decks hold no EW aircraft (the equipment it has).
        public static (List<JamLaunch> Launches, string Why) JammersFor(BattlePicture picture, Doctrine d, IReadOnlyList<DeckPicture> decks, IReadOnlyCollection<string> packageDecks,
            ContactPicture target, out JamMemory memory)
        {
            memory = null;
            var launches = new List<JamLaunch>();
            if (!picture.EwOps || !d.StandOffJamming || d.JammersPerStrike <= 0 || decks.Count == 0)
                return (launches, null);
            // ((Several EA-6Bs had gone against one lone destroyer with no real air defence; jammers go only against SAMs) None against ships all known to have no SAM
            // reaching JamWorthSamNm: the target and the force round it (BattleOdds.Cluster, its escorts count). One not identified isn't known to. A strike on a field always takes them:
            // its side sees a field's SAM sites piecemeal, and FieldStrikes treats none seen as an unknown.)
            if (target.Kind == TrackKind.Surface && BattleOdds.Cluster(picture, d, target).All(c => c.Identified && c.AawReachNm < JamWorthSamNm - 1e-9))
                return (launches, $"jamming ({d.Name}): none, no SAM reaching {JamWorthSamNm:0} nm on its target's force");
            DeckPicture lead = decks.FirstOrDefault(x => packageDecks.Contains(x.Tag)) ?? decks[0];
            double standOff = Math.Max(d.JamStandOffNm, AirCommander.EscortStandOffNm(picture, d, target, null));
            double axis = GeoPoint.DistanceNm(target.Position, lead.Position) < 0.1 ? 0 : GeoPoint.BearingDeg(target.Position, lead.Position);
            GeoPoint orbit = GeoPoint.Offset(target.Position, axis + d.JamOffsetDeg, standOff);
            var options = new List<(DeckPicture Deck, AboardPicture Type, LoadoutPicture Loadout)>();
            bool any = false;
            foreach (DeckPicture deck in decks.Where(x => x.Working))
                foreach (AboardPicture type in deck.Aboard.Where(a => a.Jammer && !a.Helicopter && a.Count > 0))
                    foreach (LoadoutPicture l in type.Loadouts.Where(l => l.Ready > 0 && (!picture.Night || l.Night)))
                    {
                        any = true;
                        if (GeoPoint.DistanceNm(deck.Position, orbit) <= l.RadiusNm * JamRadiusShare + 1e-9)
                            options.Add((deck, type, l));
                    }
            if (options.Count == 0)
                return (launches, any ? $"jamming ({d.Name}): no EW aircraft aboard reaches an orbit {standOff:0} nm off it" : null);
            int want = d.JammersPerStrike;
            var free = new Dictionary<(string, string), int>();
            foreach (var o in options.OrderBy(o => packageDecks.Contains(o.Deck.Tag) ? 0 : 1).ThenBy(o => o.Loadout.Role == Core.AI.AirRole.Support ? 0 : 1)
                         .ThenByDescending(o => o.Loadout.Ready).ThenBy(o => o.Deck.Tag, StringComparer.Ordinal).ThenBy(o => o.Type.Type, StringComparer.Ordinal))
            {
                if (want <= 0)
                    break;
                var key = (o.Deck.Tag, o.Type.Type);
                if (!free.TryGetValue(key, out int left))
                    left = free[key] = o.Type.Count;
                int take = Math.Min(want, Math.Min(left, o.Loadout.Ready));
                if (take <= 0)
                    continue;
                free[key] = left - take;
                want -= take;
                launches.Add(new JamLaunch
                {
                    DeckTag = o.Deck.Tag, Type = o.Type.Type, Loadout = o.Loadout.Name, Count = take,
                    HoldAt = GeoPoint.Offset(o.Deck.Position, GeoPoint.DistanceNm(o.Deck.Position, target.Position) < 0.1 ? 0 : GeoPoint.BearingDeg(o.Deck.Position, target.Position),
                                             AirCommander.EscortHoldNm),
                });
            }
            if (launches.Count == 0)
                return (launches, null);
            memory = new JamMemory
            {
                Type = string.Join("/", launches.Select(l => l.Type).Distinct()), Count = launches.Sum(l => l.Count), StandOffNm = standOff, OffsetDeg = d.JamOffsetDeg,
                HoldMinutes = d.JamHoldMinutes,
            };
            return (launches, $"jamming ({d.Name}): {memory.Count} {memory.Type}, held with it on deck {d.JamHoldMinutes:0} min at most, orbiting {standOff:0} nm off it "
                              + $"(outside its SAMs as its side knows them), {d.JamOffsetDeg:0} deg off the raid's axis, on {d.JamLeadMinutes:0} min before it reaches its launch point");
        }

        // Its strikes' jammers each look: to their orbits once the strike is on its way, jamming when due, home with it.
        public static void Jammers(BattlePicture picture, Doctrine d, AirMemory air, List<CommandOrder> orders)
        {
            if (!picture.EwOps)
                return;
            double now = picture.Minutes;
            foreach (StrikeMemory strike in air.Strikes.Values.Where(s => s.Jam != null).OrderBy(s => s.Number))
            {
                JamMemory m = strike.Jam;
                List<AircraftPicture> up = picture.Aircraft.Where(a => a.Mission == AirMission.Jammer && a.Strike == strike.Number).OrderBy(a => a.Key, StringComparer.Ordinal).ToList();
                foreach (AircraftPicture a in up.Where(a => !m.Keys.Contains(a.Key) && !m.Sent.Contains(a.Key)))
                {
                    if (m.Keys.Count < m.Count)
                        m.Keys.Add(a.Key);
                    else
                    {
                        // (One more than it launched, which shouldn't be: home, not left circling its hold.)
                        var spare = new JamOrder { Strike = strike.Number, Step = JamStep.Home, TargetName = strike.TargetName, Reason = "more jammers up than it launched" };
                        spare.Keys.Add(a.Key);
                        m.Sent.Add(a.Key);
                        orders.Add(spare);
                    }
                }
                List<AircraftPicture> members = up.Where(a => m.Keys.Contains(a.Key) && !m.Sent.Contains(a.Key)).ToList();
                if (members.Count == 0)
                    continue;
                StrikePicture seen = picture.Strikes.FirstOrDefault(s => s.Number == strike.Number);
                bool over = strike.Ended || strike.Aborted || seen == null && strike.Seen || seen?.Phase >= StrikePhase.Retreating;
                if (over)
                {
                    var home = new JamOrder
                    {
                        Strike = strike.Number, Step = JamStep.Home, TargetName = strike.TargetName,
                        Reason = strike.Aborted ? "its strike called back" : "its strike's run over: home with it",
                    };
                    home.Keys.AddRange(members.Select(a => a.Key));
                    m.Sent.UnionWith(home.Keys);
                    m.Jamming.ExceptWith(home.Keys);
                    orders.Add(home);
                    continue;
                }
                ContactPicture target = AirCommander.TargetOf(picture, strike.TargetKey);
                // (Before the strike is on its way: at their hold, where their launch sent them. Its target gone from the plot: kept as they
                // are, the strike's own settling calls it back.)
                if (target == null || seen == null || seen.Phase < StrikePhase.Transit)
                    continue;
                GeoPoint raid = seen.Leader ?? new GeoPoint(members.Average(a => a.Position.Lat), members.Average(a => a.Position.Lon));
                double axis = GeoPoint.DistanceNm(target.Position, raid) < 0.1 ? 0 : GeoPoint.BearingDeg(target.Position, raid);
                var station = new JamOrder { Strike = strike.Number, Step = JamStep.Station, TargetName = strike.TargetName, Quiet = m.Stations.Count > 0 };
                for (int i = 0; i < members.Count; i++)
                {
                    // (Either side of the raid's axis by turns: ahead of and beside it, its jamming cones across the target's radars.)
                    GeoPoint at = GeoPoint.Offset(target.Position, axis + (i % 2 == 0 ? 1 : -1) * m.OffsetDeg, m.StandOffNm);
                    if (m.Stations.TryGetValue(members[i].Key, out GeoPoint was) && GeoPoint.DistanceNm(was, at) < JamReaimNm - 1e-9)
                        continue;
                    station.Keys.Add(members[i].Key);
                    station.Stations[members[i].Key] = at;
                }
                if (station.Keys.Count > 0)
                {
                    station.Reason = $"{m.StandOffNm:0} nm off its side's track of it, {m.OffsetDeg:0} deg either side of the raid's axis ({axis:000})";
                    foreach (var (key, at) in station.Stations)
                        m.Stations[key] = at;
                    orders.Add(station);
                }
                // (Due JamLeadMinutes before the raid reaches its launch point (its leader at its speed to its run's range: the strikers'
                // exposure to the target's radars), as its SEAD fires (package J), or as its run begins, whichever comes first.)
                // ((Package L6) Along its route: AirCommander.ToLaunch; the sixth test's jammers came on 8 min early, reckoned straight in.)
                double toRun = seen.Leader != null ? AirCommander.EtaSeconds(seen, target.Position) / 60 : double.PositiveInfinity;
                bool seadFired = strike.Sead.Any(s => s.Fired);
                bool due = seen.Phase == StrikePhase.Attacking || seadFired || toRun <= d.JamLeadMinutes + 1e-9;
                if (!due)
                    continue;
                bool moved = m.Aim is GeoPoint aim && GeoPoint.DistanceNm(aim, target.Position) >= JamReaimNm - 1e-9;
                List<AircraftPicture> start = moved ? members : members.Where(a => !m.Jamming.Contains(a.Key)).ToList();
                if (start.Count == 0)
                    continue;
                var on = new JamOrder
                {
                    Strike = strike.Number, Step = JamStep.On, Aim = target.Position, TargetName = strike.TargetName, Quiet = m.OnAt != null,
                    Reason = seen.Phase == StrikePhase.Attacking ? "its run begun" : seadFired ? "its SEAD fired: the radars jammed as the ARMs come in"
                        : $"{d.Name}: the raid {toRun:0.0} min from its launch point (jamming from {d.JamLeadMinutes:0} min out)",
                };
                on.Keys.AddRange(start.Select(a => a.Key));
                m.Jamming.UnionWith(on.Keys);
                m.Aim = target.Position;
                m.OnAt ??= now;
                orders.Add(on);
            }
        }

        // ---- 3. Being jammed ----

        // The bearing-only tracks from the strobes its side took in the last StrobeMinutes (built once a look, kept in the picture).
        public static List<JamTrack> Tracks(BattlePicture picture, Doctrine d)
        {
            if (picture.JamTracks != null)
                return picture.JamTracks;
            var tracks = new List<JamTrack>();
            List<JamStrobe> fresh = picture.Strobes.Where(s => picture.Minutes - s.Minutes <= StrobeMinutes + 1e-9)
                .OrderBy(s => s.Tag, StringComparer.Ordinal).ThenBy(s => s.BearingDeg).ToList();
            var lines = new List<JamTrack>();
            foreach (JamStrobe s in fresh)
            {
                // (The bearing as its equipment measures it: a deterministic error, Measured.)
                double bearing = Measured(s);
                JamTrack line = lines.FirstOrDefault(l => Off(l.BearingDeg, bearing) <= LineDeg + 1e-9 && GeoPoint.DistanceNm(l.From, s.From) <= LineNm + 1e-9);
                if (line == null)
                    lines.Add(line = new JamTrack { From = s.From, BearingDeg = bearing, Airborne = true, Minutes = s.Minutes });
                line.Strobes++;
                line.Airborne &= s.Airborne;
                line.Minutes = Math.Max(line.Minutes, s.Minutes);
                if (!line.Tags.Contains(s.Tag))
                    line.Tags.Add(s.Tag);
            }
            // ((Ghost fixes with several jammers) Two lines cross-fix only when taken within CrossPairMinutes of each other
            // from places CrossBaseNm to CrossMaxBaseNm apart, and only unambiguously: each the other's only candidate, or a third line passing
            // within CrossConfirmNm of the fix. Two units each hearing two jammers give four crossings, two of them ghosts: lines only, then.)
            var candidates = new List<(JamTrack A, JamTrack B, GeoPoint Fix, double Cut)>();
            for (int i = 0; i < lines.Count; i++)
                for (int j = i + 1; j < lines.Count; j++)
                {
                    double baseNm = GeoPoint.DistanceNm(lines[i].From, lines[j].From);
                    if (baseNm < CrossBaseNm - 1e-9 || baseNm > CrossMaxBaseNm + 1e-9 || Math.Abs(lines[i].Minutes - lines[j].Minutes) > CrossPairMinutes + 1e-9)
                        continue;
                    double cut = Off(lines[i].BearingDeg, lines[j].BearingDeg);
                    cut = Math.Min(cut, 180 - cut);
                    if (cut >= CrossLeastDeg - 1e-9 && Cross(lines[i], lines[j]) is GeoPoint at)
                        candidates.Add((lines[i], lines[j], at, cut));
                }
            int Count(JamTrack l) => candidates.Count(c => c.A == l || c.B == l);
            bool Confirmed((JamTrack A, JamTrack B, GeoPoint Fix, double Cut) c) =>
                Count(c.A) == 1 && Count(c.B) == 1 || lines.Any(k => k != c.A && k != c.B && Miss(k, c.Fix) <= CrossConfirmNm + 1e-9);
            var used = new HashSet<JamTrack>();
            foreach (var c in candidates.Where(Confirmed).OrderByDescending(c => c.Cut).ToList())
            {
                if (used.Contains(c.A) || used.Contains(c.B))
                    continue;
                used.Add(c.A);
                used.Add(c.B);
                var track = new JamTrack
                {
                    From = c.A.From, BearingDeg = c.A.BearingDeg, Position = c.Fix, Fixed = true, RangeNm = GeoPoint.DistanceNm(c.A.From, c.Fix),
                    Strobes = c.A.Strobes + c.B.Strobes, Airborne = c.A.Airborne && c.B.Airborne, Minutes = Math.Max(c.A.Minutes, c.B.Minutes),
                };
                track.Tags.AddRange(c.A.Tags.Concat(c.B.Tags).Distinct());
                tracks.Add(track);
            }
            foreach (JamTrack line in lines.Where(l => !used.Contains(l)))
            {
                line.RangeNm = d.StrobeRangeNm;
                line.Position = GeoPoint.Offset(line.From, line.BearingDeg, d.StrobeRangeNm);
                tracks.Add(line);
            }
            for (int k = 0; k < tracks.Count; k++)
                tracks[k].Key = $"jam:{k + 1}";
            picture.JamTracks = tracks;
            return tracks;
        }

        // Where two strobe lines cross ahead of both within StrobeMaxNm (a local flat frame round the first's origin), else null.
        public static GeoPoint? Cross(JamTrack a, JamTrack b)
        {
            double cos = Math.Cos(a.From.Lat * Math.PI / 180);
            double bx = GeoPoint.Lon180(b.From.Lon - a.From.Lon) * 60 * cos, by = (b.From.Lat - a.From.Lat) * 60;
            double ux = Math.Sin(a.BearingDeg * Math.PI / 180), uy = Math.Cos(a.BearingDeg * Math.PI / 180);
            double vx = Math.Sin(b.BearingDeg * Math.PI / 180), vy = Math.Cos(b.BearingDeg * Math.PI / 180);
            double den = ux * vy - uy * vx;
            if (Math.Abs(den) < 1e-6)
                return null;
            double t = (bx * vy - by * vx) / den, s = (bx * uy - by * ux) / den;
            if (t <= 0 || s <= 0 || t > StrobeMaxNm || s > StrobeMaxNm)
                return null;
            return GeoPoint.Offset(a.From, a.BearingDeg, t);
        }

        // (How far `line` passes from `at` (ahead of its origin; behind it: infinitely far), in a local flat frame.)
        public static double Miss(JamTrack line, GeoPoint at)
        {
            double cos = Math.Cos(line.From.Lat * Math.PI / 180);
            double x = GeoPoint.Lon180(at.Lon - line.From.Lon) * 60 * cos, y = (at.Lat - line.From.Lat) * 60;
            double ux = Math.Sin(line.BearingDeg * Math.PI / 180), uy = Math.Cos(line.BearingDeg * Math.PI / 180);
            return x * ux + y * uy <= 0 ? double.PositiveInfinity : Math.Abs(x * uy - y * ux);
        }

        // (A strobe's bearing as its equipment measures it: its true strobe and a deterministic error (its unit's tag
        // and the half minute), within StrobeErrorShipDeg for a ship's ESM, StrobeErrorAirDeg for an aircraft's.)
        public static double Measured(JamStrobe s)
        {
            uint h = 2166136261;
            foreach (char ch in $"{s.Tag}@{Math.Floor(s.Minutes * 2)}")
                h = (h ^ ch) * 16777619;
            double u = h % 20001 / 10000.0 - 1;
            return ((s.BearingDeg + u * (s.Airborne ? StrobeErrorAirDeg : StrobeErrorShipDeg)) % 360 + 360) % 360;
        }

        // (The tracks that warn of a raid: from a ship's strobes, or from an aircraft's within InterceptNm of its ships
        // or decks (a scout jammed far out is no raid on the fleet); `near` given: only those within InterceptNm of it.)
        public static List<JamTrack> WarningTracks(BattlePicture picture, Doctrine d, GeoPoint? near)
        {
            var places = near is GeoPoint p ? new List<GeoPoint> { p } : picture.Decks.Select(x => x.Position).Concat(picture.Groups.SelectMany(g => g.Units.Select(u => u.Position))).ToList();
            return Tracks(picture, d).Where(t => (near == null && !t.Airborne) || places.Any(x => GeoPoint.DistanceNm(x, t.From) <= d.InterceptNm + 1e-9)).ToList();
        }

        // The strobes on `group`'s own ships in the last StrobeMinutes.
        public static List<JamStrobe> OnGroup(BattlePicture picture, GroupPicture group) =>
            picture.Strobes.Where(s => picture.Minutes - s.Minutes <= StrobeMinutes + 1e-9 && group.Units.Any(u => u.Tag == s.Tag)).ToList();

        // Whether its side takes strobes now (a raid warning: DeckCommander.Level), and why.
        public static string Warning(BattlePicture picture, Doctrine d)
        {
            if (!d.StrobeWarning)
                return null;
            List<JamTrack> tracks = WarningTracks(picture, d, null);
            if (tracks.Count == 0)
                return null;
            return $"jammed: {tracks.Sum(t => t.Strobes)} strobe(s) on {tracks.Count} bearing(s) ({string.Join(", ", tracks.Select(t => $"{t.BearingDeg:000}{(t.Fixed ? $", fixed {t.RangeNm:0} nm out" : "")}"))}), a raid warning";
        }

        // The CAP's axis along a strobe for a deck (the nearest track), its radius and why: pushed out to burn through when its doctrine
        // has it and BurnThroughFighters or more of its fighters are up on CAP; else the axis only, its CAP held close. Null: none.
        public static (double Bearing, double RadiusNm, string Why)? BurnThroughAxis(BattlePicture picture, Doctrine d, DeckPicture deck, double capNm)
        {
            if (!d.StrobeWarning)
                return null;
            JamTrack track = WarningTracks(picture, d, deck.Position).OrderBy(t => GeoPoint.DistanceNm(deck.Position, t.Position)).ThenBy(t => t.Key, StringComparer.Ordinal).FirstOrDefault();
            if (track == null || GeoPoint.DistanceNm(deck.Position, track.Position) < 1)
                return null;
            double bearing = GeoPoint.BearingDeg(deck.Position, track.Position), nm = GeoPoint.DistanceNm(deck.Position, track.Position);
            int up = picture.Aircraft.Count(a => a.Fighter && a.Mission == AirMission.Cap && !a.Leaving);
            string what = track.Fixed ? $"a jammer cross-fixed {nm:0} nm off on bearing {bearing:000}" : $"a jamming strobe on bearing {bearing:000} (taken {track.RangeNm:0} nm out)";
            if (d.BurnThrough && up >= BurnThroughFighters)
                return (bearing, Math.Min(capNm, nm * AirCommander.CapShareOfThreat), $"{d.Name}: {what}; its CAP pushed out along it to burn through ({up} fighters up)");
            return (bearing, Math.Min(capNm, AirCommander.NoThreatCapNm),
                    $"{d.Name}: {what}; its CAP on that axis, held close ({(d.BurnThrough ? $"{up} fighter(s) up, {BurnThroughFighters} needed to close it" : "no burn-through by doctrine")})");
        }

        // ---- 3./4. A group's radars ----

        // `group`'s radars after packages A, E and H chose `mode` (`hiding`: silent behind its decoy picket): jammed, a raid warning, every
        // radar on (its doctrine's StrobeWarning); its ships among a salvo's shooters on a track held by ESM alone and not yet fired, radars
        // off (EsmRadarsOff: the radar-off attack, on again once fired). Under attack: as chosen (on).
        public static (Emcon Mode, string Why) GroupEmcon(BattlePicture picture, Doctrine d, GroupPicture group, CommanderMemory all, Emcon mode, string why, bool hiding)
        {
            if (!picture.EwOps || group.UnderAttack)
                return (mode, why);
            List<JamStrobe> strobes = OnGroup(picture, group);
            if (strobes.Count > 0)
                all.JammedAt[group.Id] = picture.Minutes;
            bool jammed = strobes.Count > 0 || all.JammedAt.TryGetValue(group.Id, out double at) && picture.Minutes - at <= JammedMinutes + 1e-9;
            if (d.StrobeWarning && jammed && !hiding)
                return (Emcon.Radiate, strobes.Count > 0
                    ? $"jammed ({strobes.Count} strobe(s) on {string.Join(", ", strobes.Select(s => $"{s.BearingDeg:000}").Distinct())}): a raid warning, every radar on to burn through and defend"
                    : $"jammed within {JammedMinutes:0} min: a raid warning, every radar on to burn through and defend");
            if (d.EsmRadarsOff && d.EsmSalvoShare > 0 && mode != Emcon.Silent && EsmShot(picture, group, all) is string target)
            {
                // (Never blind to a raid: its air search kept on when package A chose it or enemy air is near.)
                ContactPicture raid = AirCommander.AirContacts(picture).Where(c => c.Classified && c.AgeMinutes <= 1e-9 && GeoPoint.DistanceNm(group.Position, c.Position) <= d.InterceptNm + 1e-9)
                    .OrderBy(c => GeoPoint.DistanceNm(group.Position, c.Position)).ThenBy(c => c.Key, StringComparer.Ordinal).FirstOrDefault();
                if (mode == Emcon.AirSearch || raid != null)
                    return (Emcon.AirSearch, $"its surface radars off for its salvo on {target}, held by ESM alone (a radar-off attack; on once it has fired), "
                                             + (raid != null ? $"its air search on: an air contact {GeoPoint.DistanceNm(group.Position, raid.Position):0} nm off" : "its air search kept on"));
                return (Emcon.Silent, $"its radars off for its salvo on {target}, held by ESM alone (a radar-off attack on its bearings; on once it has fired)");
            }
            return (mode, why);
        }

        // The target of a salvo `group`'s ships are shooters of, not yet fired, held by ESM alone; null: none.
        public static string EsmShot(BattlePicture picture, GroupPicture group, CommanderMemory all)
        {
            foreach (var (key, salvo) in all.Salvos.OrderBy(e => e.Key, StringComparer.Ordinal))
            {
                ContactPicture target = picture.Contacts.FirstOrDefault(c => c.Key == key);
                if (target == null || !target.EsmOnly)
                    continue;
                if (group.Units.Any(u => salvo.Shooters.Contains(u.Tag) && !salvo.Fired.Contains(u.Tag)))
                    return salvo.TargetName ?? target.Name;
            }
            return null;
        }

        // ---- 5. Ships' own jammers ----

        // `group`'s ships' own jammers at this look (`emcon` its radars' mode, `memory` its own, `picket` its decoy picket's tag or null).
        public static void ShipJams(BattlePicture picture, Doctrine d, GroupPicture group, GroupMemory memory, CommanderMemory all, Emcon emcon, string picket, List<CommandOrder> orders)
        {
            if (!picture.EwOps)
                return;
            double now = picture.Minutes;
            List<ContactPicture> air = AirCommander.AirContacts(picture).Where(c => c.Classified && c.AgeMinutes <= 1e-9).ToList();
            foreach (UnitPicture u in group.Units.Where(u => u.Jammer).OrderBy(u => u.Tag, StringComparer.Ordinal))
            {
                if (!all.ShipJams.TryGetValue(u.Tag, out ShipJamMemory m))
                    all.ShipJams[u.Tag] = m = new ShipJamMemory();
                bool silent = emcon == Emcon.Silent && u.Tag != picket;
                (GeoPoint Aim, string Why)? want = null;
                if (d.ShipJamming && !silent)
                {
                    GeoPoint? missile = u.InboundAt ?? group.Units.Where(x => x.InboundAt != null).OrderBy(x => GeoPoint.DistanceNm(u.Position, x.InboundAt.Value)).Select(x => x.InboundAt).FirstOrDefault();
                    // (Once on, kept on to ShipJamHoldShare of its range: no flicker at the line.)
                    double reach = d.ShipJamNm * (m.On ? ShipJamHoldShare : 1);
                    // (Only a threat: a fixed-wing aircraft identified (a striker, a fighter, a scout: what
                    // fires or targets missiles; not a lone helicopter), an unidentified fast mover (FastMoverKn), or a raid of RaidLeast or more.)
                    List<ContactPicture> near = air.Where(c => GeoPoint.DistanceNm(u.Position, c.Position) <= reach + 1e-9)
                        .OrderBy(c => GeoPoint.DistanceNm(u.Position, c.Position)).ThenBy(c => c.Key, StringComparer.Ordinal).ToList();
                    ContactPicture raid = near.Count >= RaidLeast ? near[0] : near.FirstOrDefault(Threatens);
                    if (missile is GeoPoint m1)
                        want = (m1, "a missile seen coming");
                    else if (raid != null)
                        want = (raid.Position, $"{d.Name}: {(near.Count >= RaidLeast ? $"a raid of {near.Count}, the nearest" : Threatens(raid) && raid.Identified ? raid.Name : "a fast air contact")} "
                                               + $"{GeoPoint.DistanceNm(u.Position, raid.Position):0} nm off (within {d.ShipJamNm:0})");
                    else if (u.Tag == picket && d.DecoyJams && memory.DecoyTag == u.Tag
                             && air.Any(c => Threatens(c) && GeoPoint.DistanceNm(u.Position, c.Position) <= d.ShipJamNm * DecoyJamFactor + 1e-9))
                        want = (GeoPoint.Offset(u.Position, memory.DecoyBearingDeg, DecoyJamAheadNm), $"{d.Name}: the decoy picket jams toward the threat ({memory.DecoyBearingDeg:000}), its carrier silent");
                }
                if (want != null)
                {
                    var (aim, why) = want.Value;
                    m.WantedAt = now;
                    bool turned = m.On && Off(GeoPoint.BearingDeg(u.Position, m.Aim), GeoPoint.BearingDeg(u.Position, aim)) >= ShipReaimDeg - 1e-9;
                    if (!m.On || turned)
                        orders.Add(new ShipJamOrder { GroupId = group.Id, GroupName = group.Name, Tag = u.Tag, Name = u.Name, On = true, Aim = aim, Quiet = m.On, Reason = why });
                    if (!m.On || turned)
                        m.Aim = aim;
                    m.On = true;
                }
                else if (m.On && (silent || !d.ShipJamming || now - m.WantedAt >= ShipJamOffMinutes - 1e-9))
                {
                    orders.Add(new ShipJamOrder
                    {
                        GroupId = group.Id, GroupName = group.Name, Tag = u.Tag, Name = u.Name, On = false,
                        Reason = silent ? "its group silent: jamming would give it away" : $"no raid nor missile for {now - m.WantedAt:0} min: jamming gives the ship away",
                    });
                    m.On = false;
                }
            }
        }

        // (An air contact a ship jams for alone: identified as a fixed-wing striker, fighter or scout, or
        // unidentified at FastMoverKn or more (no helicopter flies so).)
        public const int RaidLeast = 2;
        public const double FastMoverKn = 350;

        public static bool Threatens(ContactPicture c) =>
            c.Identified ? c.AirStriker || c.AirFighter || c.AirScout : c.SpeedKn is double kn && kn >= FastMoverKn - 1e-9;

        // Its ships' jammers left on out of every commanded group (sent home damaged, its group no longer commanded): off.
        public static void ShipJamsGone(BattlePicture picture, CommanderMemory all, List<CommandOrder> orders)
        {
            if (!picture.EwOps)
                return;
            var mine = new HashSet<string>(picture.Groups.Where(g => g.Commanded).SelectMany(g => g.Units.Select(u => u.Tag)));
            foreach (var (tag, m) in all.ShipJams.Where(e => e.Value.On && !mine.Contains(e.Key)).OrderBy(e => e.Key, StringComparer.Ordinal).ToList())
            {
                orders.Add(new ShipJamOrder { GroupId = -1, GroupName = "jammer", Tag = tag, Name = tag, On = false, Reason = "out of its group" });
                m.On = false;
            }
        }

        private static double Off(double a, double b) => Math.Abs(((a - b) % 360 + 540) % 360 - 180);
    }
}
