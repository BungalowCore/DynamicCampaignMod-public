using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.State;

namespace DynamicCampaignMod.Core.Sim
{
    // ((1.0.1 package 7: realistic SAM interception instead of a flat number; each site fires as its system does (radar channels, rounds,
    // reload, the game's Pk, min/max range and altitude, shoot-shoot), stand-off shooters inside its range are engaged, and the AI estimates
    // losses before raiding) The SAM sites over a strike or a
    // salvo, as their files make them (it was a flat 4 % per site per raider or missile):
    // - each site's profile, made once a unit file (Profile, cached by catalogue): its SAM (the farthest-reaching of its file's, SiteAirDefence),
    //   its guidance channels (Data/Ratings.ChannelsBySam: its Targeting radars' WeaponChannels, a self-guided missile's launchers), its ready
    //   rounds (its launchers' rails, LauncherFact), its magazine (the file's rounds), its reload (LauncherFact.ReloadS), its min and max range;
    //   a site whose file gives no SAM, by its hand rating (Invasions.LandReachNm): one channel, two rounds, the exchange's flat SamPk;
    // - each raider or missile comes in on a straight line from where it is to the target and is engaged while it is inside the site's
    //   envelope (MinNm to MaxNm, and below the radar horizon of a low flyer: RadarHorizonNm, the site's antenna SiteAntennaFt) before it
    //   lets go (a bomber over the target, a stand-off shooter at its release point: engaged only if that is inside the envelope): that time
    //   at its speed over an engagement cycle (the missile's flight to mid-envelope plus CycleSlackS) gives the cycles, each with as
    //   many missiles in the air as its channels guide, two at a raider (shoot-shoot: Fire), within the rounds ready and reloaded in that time, the magazine at most (my call: per
    //   strike, no rounds carried from one strike to the next);
    // - the chance a shot kills: the auto-resolve's. At an aircraft: KillProbability x VsAircraftShare (at most MaxPk) x the altitude term at
    //   the height it comes in at (AttackAltitudeFt: a stand-off shooter high, a big bomber high, a strike aircraft low) x what its jammer and
    //   chaff leave (Through); at a missile: the auto-resolve's VsMissile (SamSpeed x SamFactor: a sea-skimmer under a Nike's 3,600 ft floor is
    //   untouched, a Hawk or an SA-3 engages it), nothing below half its floor (MinAttackAltitude) nor where the altitude term is 0;
    // - the raiders arriving together, each engagement goes to the next one still flying (round the raid), the sites one after another.
    // The same profile gives the expected losses (ExpectedLosses) the AI reads before a base strike, and the warnings say them. Only when a
    // strike lands, a salvo arrives, or once a plan round: never per frame.
    internal sealed partial class BaseStrikes
    {
        public const double SiteAntennaFt = 50, CycleSlackS = 10, PathNm = 400, SampleNm = 1, UsualSamKnots = 1500;
        public const int ShotsPerEngagement = 2;
        // The height a raider comes in at, by what it does (my call, no flight profile on the campaign map): a stand-off shooter at its release
        // height, a big bomber over the target at medium-high level, any other strike aircraft low.
        public const double StandOffAltitudeFt = 20000, BomberAltitudeFt = 25000, StrikeAltitudeFt = 500;

        // A SAM site as its file makes it, once a unit file.
        internal sealed class SamProfile
        {
            public string Unit, Sam;
            public WeaponSpec Spec;
            public double Channels, MinNm, MaxNm, ReloadS;
            public int Ready, Magazine, Launchers;
            public bool Reloads;
            public double Knots => Spec != null && Spec.SpeedKnots > 0 ? Spec.SpeedKnots : UsualSamKnots;
        }

        // One site's fire at a raid: its profile and how many engagements and shots it has at this raid.
        internal sealed class SiteFire
        {
            public SamProfile Profile;
            public BaseDefinition At;
            public int Engagements, Shots;
            public double Pk;
            // ((1.0.3, B1) What Resolve made of its fire, for the SAM log only: the raiders it shot down (with dice) and expected down.)
            public int Kills;
            public double ExpectedKills;
        }

        private static readonly ConditionalWeakTable<IUnitCatalog, Dictionary<string, SamProfile>> Profiles = new ConditionalWeakTable<IUnitCatalog, Dictionary<string, SamProfile>>();

        // The profile of a SAM site's unit file; null for none that fires at aircraft.
        internal static SamProfile Profile(IUnitCatalog catalog, string unitIni)
        {
            Dictionary<string, SamProfile> cache = Profiles.GetValue(catalog, _ => new Dictionary<string, SamProfile>());
            lock (cache)
            {
                if (!cache.TryGetValue(unitIni, out SamProfile profile))
                    cache[unitIni] = profile = MakeProfile(catalog, unitIni);
                return profile;
            }
        }

        private static SamProfile MakeProfile(IUnitCatalog catalog, string unitIni)
        {
            var (aaw, _) = Invasions.LandRating(unitIni);
            double handNm = Invasions.LandReachNm(unitIni).AawNm;
            Dictionary<string, int> air = WeaponExchange.SiteAirDefence(catalog, unitIni);
            var sams = air.Where(a => catalog.Weapon(a.Key) is WeaponSpec w && w.Missile).ToList();
            if (sams.Count == 0)
                return aaw > 0 && handNm > 0
                    ? new SamProfile { Unit = unitIni, Channels = 1, MinNm = 1, MaxNm = handNm, Ready = 2, Magazine = 2 * Math.Max(1, aaw), Launchers = 1 }
                    : null;
            var (sam, rounds) = sams.OrderByDescending(a => catalog.Weapon(a.Key).RangeNm).ThenBy(a => a.Key, StringComparer.Ordinal).First();
            WeaponSpec spec = catalog.Weapon(sam);
            ShipSpec site = null;
            try
            {
                site = catalog.Ship(unitIni);
            }
            catch (Exception)
            {
                // (A file the catalogue can't read: one channel, two ready rounds, as below.)
            }
            double channels = 0;
            if (site != null)
                channels = Ratings.ChannelsBySam(catalog, site).TryGetValue(sam, out double ch) ? ch : 0;
            var profile = new SamProfile { Unit = unitIni, Sam = sam, Spec = spec, Channels = Math.Max(1, channels), MinNm = Math.Max(0, spec.MinRangeNm), MaxNm = spec.RangeNm, Magazine = rounds };
            List<LauncherFact> launchers = null;
            if (site?.Facts?.Launchers != null)
                site.Facts.Launchers.TryGetValue(site.DefaultLoadout ?? "Default", out launchers);
            List<LauncherFact> firing = (launchers ?? new List<LauncherFact>()).Where(l => l.Ammo.Contains(sam)).ToList();
            if (firing.Count > 0)
            {
                profile.Launchers = firing.Count;
                profile.Ready = firing.Sum(l => Math.Max(1, l.Containers) * Math.Max(1, l.Rails));
                profile.Reloads = firing.Any(l => l.Reloads);
                profile.ReloadS = firing.Max(l => l.ReloadS);
            }
            else
            {
                profile.Launchers = 1;
                profile.Ready = Math.Max(2, (int)Math.Round(profile.Channels) * 2);
            }
            profile.Ready = Math.Min(profile.Ready, Math.Max(1, rounds));
            return profile;
        }

        // How far a site's radar at SiteAntennaFt sees something at `targetFt`, over the curve of the earth (the radar horizon, nm).
        public static double RadarHorizonNm(double targetFt) => 1.23 * (Math.Sqrt(SiteAntennaFt) + Math.Sqrt(Math.Max(0, targetFt)));

        // The nm of a raider's way, from `from` straight at `target`, inside the site's envelope at `site` (MinNm to MaxNm, the radar horizon at
        // `altitudeFt`) before it lets go `releaseNm` from the target. PathNm of the way at most, in SampleNm steps.
        internal static double WindowNm(SamProfile p, GeoPoint site, GeoPoint target, GeoPoint from, double releaseNm, double altitudeFt)
        {
            // (A height not read (0): no horizon taken, its envelope whole.)
            double reach = altitudeFt > 0 ? Math.Min(p.MaxNm, RadarHorizonNm(altitudeFt)) : p.MaxNm;
            double way = Math.Min(PathNm, GeoPoint.DistanceNm(target, from));
            if (reach <= p.MinNm || way <= releaseNm)
                return 0;
            double bearing = GeoPoint.BearingDeg(target, from);
            int inside = 0;
            for (double s = Math.Max(0, releaseNm); s <= way; s += SampleNm)
            {
                double nm = GeoPoint.DistanceNm(site, GeoPoint.Offset(target, bearing, s));
                if (nm <= reach && nm >= p.MinNm)
                    inside++;
            }
            return inside * SampleNm;
        }

        // A site's engagements and shots at a raid in its envelope for `windowNm` at `knots`. (Its channels are the missiles it
        // can guide at once (a Targeting radar's WeaponChannels, as Ratings.SamChannel reads them), so each cycle puts that many missiles in the
        // air: half as many engagements of two (shoot-shoot), an odd channel one more of one; it was an engagement of two a channel, twice the
        // missiles its radars guide.) At least one engagement when it is in at all; the shots within its ready rounds and those its launchers
        // reload in that time, its magazine at most, and the missiles its channels guide in the window.
        internal static (int Engagements, int Shots) Fire(SamProfile p, double windowNm, double knots)
        {
            if (windowNm <= 0 || knots <= 0)
                return (0, 0);
            double seconds = windowNm / knots * 3600;
            double mid = (p.MinNm + Math.Min(p.MaxNm, p.MinNm + windowNm)) / 2;
            double cycle = mid / p.Knots * 3600 + CycleSlackS;
            int guided = Math.Max(1, (int)Math.Floor(seconds / cycle)) * Math.Max(1, (int)Math.Round(p.Channels));
            int engagements = (guided + ShotsPerEngagement - 1) / ShotsPerEngagement;
            int shots = p.Ready + (p.Reloads && p.ReloadS > 0 ? (int)Math.Floor(seconds / p.ReloadS) * p.Launchers : 0);
            if (p.Magazine > 0)
                shots = Math.Min(shots, p.Magazine);
            shots = Math.Min(shots, guided);
            return (engagements, Math.Max(0, shots));
        }

        // A raider's height coming in (see the constants).
        internal static double AttackAltitudeFt(AircraftSpec aircraft, bool standOff) =>
            standOff ? StandOffAltitudeFt : aircraft != null && aircraft.Large ? BomberAltitudeFt : StrikeAltitudeFt;

        // One shot's chance at an aircraft of `aircraft` in `loadout` at `altitudeFt` (see the class comment).
        internal static double PkAtAircraft(SamProfile p, IUnitCatalog catalog, AircraftSpec aircraft, LoadoutSpec loadout, double altitudeFt) =>
            PkFactorsAtAircraft(p, catalog, aircraft, loadout, altitudeFt).Pk;

        // ((1.0.3, B1) The same chance in its factors, for the SAM log: the SAM's own (Base), the altitude term, the raider's jammer (Jam, its
        // strength) and what it leaves (JamCut), what its chaff leaves (ChaffCut); Pk the product, PkAtAircraft's.)
        internal static (double Pk, double Base, double Altitude, double Jam, double JamCut, double ChaffCut) PkFactorsAtAircraft(SamProfile p, IUnitCatalog catalog, AircraftSpec aircraft,
                                                                                                                             LoadoutSpec loadout, double altitudeFt)
        {
            if (p.Spec == null)
                return (WeaponExchange.SamPk, WeaponExchange.SamPk, 1, 0, 1, 1);
            double baseline = p.Spec.GunKill > 0 ? Math.Min(WeaponExchange.MaxPk, p.Spec.GunKill * WeaponExchange.VsAircraftShare) : WeaponExchange.SamPk;
            double altitude = Countermeasures.AltitudeFactor(p.Spec, altitudeFt);
            double pk = baseline * altitude, jam = 0, jamCut = 1, chaffCut = 1;
            if (aircraft != null)
            {
                jam = Countermeasures.DefensiveJam(aircraft.Sensors);
                foreach (var pod in loadout?.Weapons ?? new Dictionary<string, int>())
                    if (pod.Value > 0 && catalog.Weapon(pod.Key) is WeaponSpec w)
                        jam = Math.Max(jam, w.Jam);
                double spoof = aircraft.ChaffRounds > 0 ? Countermeasures.SpoofChance(p.Spec, aircraft.ChaffSpoof, true) : 0;
                jamCut = 1 - Countermeasures.JamChance(p.Spec, jam);
                chaffCut = 1 - spoof;
                pk *= jamCut * chaffCut;
            }
            return (Math.Max(0, pk), baseline, altitude, jam, jamCut, chaffCut);
        }

        // One shot's chance at a missile (the auto-resolve's: VsMissile of the SAM's chance times its speed term); 0 where the altitude term
        // leaves none (a sea-skimmer under a high SAM's floor).
        internal static double PkAtMissile(SamProfile p, WeaponSpec missile)
        {
            if (missile == null)
                return p.Spec == null ? WeaponExchange.SamVsMissilePk * WeaponExchange.VsMissileShare : 0;
            if (p.Spec == null)
                return Countermeasures.AltitudeFactor(0, 0, missile.AltitudeFt) * WeaponExchange.SamVsMissilePk;
            // (Below half its floor (MinAttackAltitude) a site does not engage it at all: a sea-skimmer under a Nike's 3,600 ft floor is
            // untouched, an SA-2's 165 ft too against a Harpoon at 50; nor where the altitude term leaves nothing.)
            if (p.Spec.MinAttackFt > 0 && missile.AltitudeFt > 0 && missile.AltitudeFt < p.Spec.MinAttackFt / 2 || Countermeasures.SamFactor(p.Spec, missile) <= 0)
                return 0;
            double chance = (p.Spec.GunKill > 0 ? Math.Min(WeaponExchange.MaxPk, p.Spec.GunKill * WeaponExchange.VsMissileShare) : WeaponExchange.SamVsMissilePk)
                            * WeaponExchange.SamSpeed(p.Spec, missile);
            return WeaponExchange.VsMissile(chance, p.Spec, missile);
        }

        // The sites' fire at a raid coming from `from` at `target` (`releaseNm` from it), at `knots` and `altitudeFt`, `pk` a shot by profile.
        internal List<SiteFire> SitesFire(List<(string Unit, BaseDefinition At)> sites, GeoPoint target, GeoPoint from, double releaseNm, double knots, double altitudeFt,
                                          Func<SamProfile, double> pk)
        {
            var fires = new List<SiteFire>();
            foreach (var (unit, at) in sites)
            {
                if (!(Profile(_catalog, unit) is SamProfile p))
                    continue;
                GeoPoint site = at != null ? _state.Position(at) : target;
                double window = WindowNm(p, site, target, from, releaseNm, altitudeFt);
                var (engagements, shots) = Fire(p, window, knots);
                if (engagements > 0 && shots > 0)
                    fires.Add(new SiteFire { Profile = p, At = at, Engagements = engagements, Shots = shots, Pk = pk(p) });
            }
            return fires;
        }

        // The raid of `count` under the sites' fire: each engagement at the next one still flying, round the raid, ShotsPerEngagement shots
        // (fewer when the site runs out). With `rng`: which are shot down (true); without: none decided, the expected number down (Expected).
        internal static bool[] Resolve(List<SiteFire> fires, int count, Random rng, out double expected)
        {
            var down = new bool[count];
            var alive = new double[count];
            for (int i = 0; i < count; i++)
                alive[i] = 1;
            int next = 0;
            foreach (SiteFire fire in fires)
            {
                int shots = fire.Shots;
                for (int e = 0; e < fire.Engagements && shots > 0; e++)
                {
                    if (rng != null && down.All(d => d))
                        break;
                    int target = -1;
                    for (int k = 0; k < count; k++)
                    {
                        int t = (next + k) % count;
                        if (!down[t])
                        {
                            target = t;
                            break;
                        }
                    }
                    if (target < 0)
                        break;
                    next = target + 1;
                    int n = Math.Min(ShotsPerEngagement, shots);
                    shots -= n;
                    double kill = 1 - Math.Pow(1 - Math.Max(0, Math.Min(1, fire.Pk)), n);
                    fire.ExpectedKills += alive[target] * kill;
                    alive[target] *= 1 - kill;
                    if (rng != null && rng.NextDouble() < kill)
                    {
                        down[target] = true;
                        fire.Kills++;
                    }
                }
            }
            expected = alive.Sum(a => 1 - a);
            return down;
        }

        // ((The AI estimates losses before raiding) The aircraft a strike of `count` `unitIni` in `loadout` flying from `from` at
        // `b` may expect to lose to its SAM sites, as the strike would meet them (the same profile, the expected value: no dice). Asked once a
        // plan round for a strike being planned, and for the raid warning.
        // (`sites`: the sites reckoned with, the AI's known ones; null: those that stand there, SamSitesOver.)
        public double ExpectedLosses(BaseDefinition b, GeoPoint from, string unitIni, string loadout, int count, List<(string Unit, BaseDefinition At)> sites = null)
        {
            if (b == null || count <= 0)
                return 0;
            AircraftSpec aircraft = _catalog.Aircraft(unitIni);
            LoadoutSpec load = aircraft?.Loadouts.Count > 0 ? aircraft.Loadout(loadout) : null;
            var (release, _) = load == null ? (OverNm, OverNm) : ReleaseOf(load.Weapons, _catalog);
            bool standOff = release > OverNm;
            double altitude = AttackAltitudeFt(aircraft, standOff);
            double knots = aircraft?.CruiseKnots > 0 ? aircraft.CruiseKnots : 450;
            // (Its way in from `from`, PathNm of it at least: a raid already near is reckoned as it came in.)
            GeoPoint target = _state.Position(b);
            GeoPoint way = GeoPoint.DistanceNm(target, from) > 0.5 ? GeoPoint.Offset(target, GeoPoint.BearingDeg(target, from), Math.Max(PathNm, GeoPoint.DistanceNm(target, from))) : from;
            List<SiteFire> fires = SitesFire(sites ?? SamSitesOver(b), target, way, release, knots, altitude, p => PkAtAircraft(p, _catalog, aircraft, load, altitude));
            Resolve(fires, count, null, out double expected);
            return expected;
        }

        // The expected number down of `count` missiles of `weapon` launched from `from` at `b`.
        public double ExpectedMissilesDown(BaseDefinition b, GeoPoint from, string weapon, int count)
        {
            if (b == null || count <= 0)
                return 0;
            WeaponSpec spec = _catalog.Weapon(weapon);
            double knots = spec == null ? UsualMissileKnots : SpeedOf(spec);
            List<SiteFire> fires = SitesFire(SamSitesOver(b), _state.Position(b), from, 0, knots, spec?.AltitudeFt ?? 0, p => PkAtMissile(p, spec));
            Resolve(fires, count, null, out double expected);
            return expected;
        }

        // ((Text) "about 2 of the 4 expected down", "none expected down" for what the warnings and the orders menu say.)
        public static string ExpectedText(double expected, int count) =>
            expected < 0.25 ? "none expected down" : $"about {Math.Min(count, Math.Max(1, (int)Math.Round(expected)))} of the {count} expected down";

        // ((1.0.3, B1: base SAMs let bombers through; log first, then tune) Where
        // the SAM log goes (Plugin: the game's log, BepInEx); null: none kept (the tests). One block a strike on a place, either side's: each
        // SAM site over it, engaged or why not (its envelope, the radar horizon at the raid's height), its engagements, shots, the chance a
        // shot and its factors, what it shot down. Nothing in it changes a number; it never stops the strike it reports.)
        public static Action<string> SamLog;

        // A raid of `count` coming in at `altitudeFt` and `knots` from `from` at `target`, letting go `releaseNm` from it, under `fires` of
        // `sites` (Resolve already run on them), `down` of them shot down; `pkNote`: a site's chance a shot in words.
        private void LogSams(string what, StrikeAim aim, string attacker, int count, int down, List<(string Unit, BaseDefinition At)> sites, List<SiteFire> fires,
                              GeoPoint target, GeoPoint from, double releaseNm, double knots, double altitudeFt, Func<SamProfile, string> pkNote)
        {
            if (SamLog == null)
                return;
            try
            {
                // (No SAM site over it: nothing to log, the fast-forward's logs kept quiet; unless its own sites stand
                // silenced by a strike on them, which is why none fired.)
                if (sites.Count == 0 && !(aim?.Base != null && LandSites.SamsSilent(_state, aim.Base) && SamsStandingAt(aim.Base).Any()))
                    return;
                var lines = new List<string>
                {
                    $"SAMs: {what} on {aim?.Name ?? "?"} ({attacker} on {aim?.Holder ?? "?"}), {count} in at {altitudeFt:N0} ft, {knots:0} kn, letting go {releaseNm:0.#} nm out, "
                    + $"from {GeoPoint.DistanceNm(target, from):0} nm on {GeoPoint.BearingDeg(target, from):000}°: {sites.Count} site{(sites.Count == 1 ? "" : "s")} over it, "
                    + $"{fires.Count} engaged, {down} of {count} down (expected {fires.Sum(f => f.ExpectedKills):0.00})."
                };
                if (aim?.Base != null && LandSites.SamsSilent(_state, aim.Base) && SamsStandingAt(aim.Base).Any())
                    lines.Add($"  {aim.Base.name}'s own {SamsStandingAt(aim.Base).Count()} SAM site(s) silent: a strike on its SAM site runs (LandSites.SamsSilent).");
                foreach (var (unit, at) in sites)
                {
                    SamProfile p = Profile(_catalog, unit);
                    string where = at?.name ?? "the site";
                    if (p == null)
                    {
                        lines.Add($"  {unit} at {where}: no SAM against aircraft in its file.");
                        continue;
                    }
                    string sam = p.Sam != null ? _catalog.AmmoName(p.Sam) : "hand rating";
                    string profile = $"{sam}, {p.MinNm:0.#}-{p.MaxNm:0.#} nm, {p.Channels:0.#} ch, {p.Ready} ready/{p.Magazine} rounds";
                    SiteFire fire = fires.FirstOrDefault(f => f.Profile == p && f.At == at);
                    if (fire == null)
                    {
                        GeoPoint site = at != null ? _state.Position(at) : target;
                        double horizon = altitudeFt > 0 ? RadarHorizonNm(altitudeFt) : p.MaxNm;
                        double window = WindowNm(p, site, target, from, releaseNm, altitudeFt);
                        lines.Add($"  {unit} at {where} ({profile}, {GeoPoint.DistanceNm(site, target):0} nm off the target): not engaged "
                                  + $"({window:0} nm of the way in inside {p.MinNm:0.#}-{Math.Min(p.MaxNm, horizon):0.#} nm, radar horizon {horizon:0} nm at {altitudeFt:N0} ft"
                                  + $"{(window > 0 ? ", no shot" : "")}).");
                        continue;
                    }
                    lines.Add($"  {unit} at {where} ({profile}): {fire.Engagements} engagement{(fire.Engagements == 1 ? "" : "s")}, {fire.Shots} shot{(fire.Shots == 1 ? "" : "s")}, "
                              + $"Pk {fire.Pk:0.000} a shot ({pkNote(p)}), {fire.Kills} down (expected {fire.ExpectedKills:0.00}).");
                    // (One fire a site and base: a second site of the same file at the same place is its own entry.)
                    fires = fires.Where(f => f != fire).ToList();
                }
                SamLog(string.Join(Environment.NewLine, lines));
            }
            catch (Exception e)
            {
                SamLog?.Invoke($"SAMs: the log of a strike on {aim?.Name} failed: {e.Message}");
            }
        }

        // A chance at an aircraft in its factors: "base 0.480 × altitude 1.00 at 25,000 ft × jam 0.55 (jammer 0.45) × chaff 0.90".
        internal string PkNoteAtAircraft(SamProfile p, AircraftSpec aircraft, LoadoutSpec loadout, double altitudeFt)
        {
            var f = PkFactorsAtAircraft(p, _catalog, aircraft, loadout, altitudeFt);
            return p.Spec == null ? "hand-rated site, flat"
                : $"base {f.Base:0.000} × altitude {f.Altitude:0.00} at {altitudeFt:N0} ft × jam {f.JamCut:0.00} (jammer {f.Jam:0.00}) × chaff {f.ChaffCut:0.00}";
        }
    }
}
