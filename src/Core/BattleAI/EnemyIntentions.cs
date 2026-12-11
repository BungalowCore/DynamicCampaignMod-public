using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using DynamicCampaignMod.Core.Sim;

namespace DynamicCampaignMod.Core.BattleAI
{
    // (0.25, Battle AI overhaul, package J: the debrief's "enemy intentions", an 'enemy
    // intentions' section in the battle debrief) What the computer's commanders tried in a played battle with the Battle AI on, for the
    // battle report on the campaign map (BattleReport.Intentions), from the decision log the commanders write anyway (the "Battle AI: N
    // min: ..." lines of the orders' own Describe, as package G's AiTestLog reads them; AiTestLog.Body). Pure: the Game layer feeds it the
    // lines (BattleSession.Intentions, bounded at KeptPerKind a kind) and asks for the Summary at the battle's exit.
    // ((1.0.1: only what was seen) The section is "Enemy movements" and tells only what the player saw happen: its salvos as
    // fired, the air strikes that came on (with the anti-radar missiles fired ahead of them), missile-boat dashes, submarine torpedo
    // attacks, groups withdrawing with their losses. Nothing it planned or why, nor what may never have been seen: no strike that turned
    // back, no wait for darkness, no feint, no aircraft of its gone from its own picture. ((Torpedoes
    // and strikes) A strike only once it made its attack (its settle note "over", or its shot at a datum), as "about N
    // aircraft" with no type (which the player may never have identified); torpedoes as "about N".)
    internal sealed class EnemyIntentions
    {
        public const int KeptPerKind = 60, MaxLines = 8;
        private const string Prefix = "Battle AI: ";

        private static readonly Regex At = new Regex(@"^Battle AI: (\d+(\.\d+)?) min: ", RegexOptions.Compiled);
        private static readonly Regex SalvoPlanned = new Regex(@"^salvo (\d+) \(([^)]*)\) on (.+?): (\d+) missiles? \(", RegexOptions.Compiled);
        private static readonly Regex Arriving = new Regex(@"(all arriving at|arriving from) (\d+(\.\d+)?)", RegexOptions.Compiled);
        private static readonly Regex SalvoFired = new Regex(@"^salvo (\d+) on .+?: .+ fires (\d+) ", RegexOptions.Compiled);
        private static readonly Regex StrikeOrdered = new Regex(@"^strike (\d+) \(([^)]*)\) on (.+?): (\d+) ([^ ]+) \(([^,)]+)(, (\d+) missiles|, bombs)\)", RegexOptions.Compiled);
        private static readonly Regex StrikeSead = new Regex(@", (\d+) SEAD ([^ ]+) \(([^)]+)\) at ", RegexOptions.Compiled);
        private static readonly Regex StrikeBack = new Regex(@"^strike (\d+) on (.+?) called back \((.+)\)$", RegexOptions.Compiled);
        // ((1.0.1 intentions) Its attack made: its settle note "over" (AirCommander.Settle: "over, no attack made", "back"
        // and "not made" are not), or its missiles fired at a datum (StrikeDatumOrder); (or its note as its run is made,
        // "strike 1 on the Kitty Hawk makes its run", so one still on its way home as the battle ends is told; once a strike, whichever come.)
        private static readonly Regex StrikeMade = new Regex(@"^strike (\d+) (on .+? over; |on .+? makes its run$|fires at the datum of )", RegexOptions.Compiled);
        private static readonly Regex SeadFire = new Regex(@"^strike (\d+)'s SEAD: (\d+) aircraft fire (\d+) (\S+) each at (.+?)'s radars at ", RegexOptions.Compiled);
        private static readonly Regex Dash = new Regex(@"^(.+?) \([^)]*\): \w+ -> Close, .*dash in at flank", RegexOptions.Compiled);
        private static readonly Regex Withdraw = new Regex(@"^(.+?): withdraws at telegraph \d+[^(]*\((.+)\)$", RegexOptions.Compiled);
        // (A submarine's TorpedoOrder: "K-123: fires 2 53-65K at the Spruance, 3.2 nm off"; its posture line's own "fires ... nm off"
        // has no comma and isn't counted twice.)
        private static readonly Regex Torpedo = new Regex(@"^([^:(]+): fires (\d+) (\S+) at (.+?), \d+(\.\d+)? nm off", RegexOptions.Compiled);

        private enum Kind { Salvo, Strike, StrikeBack, StrikeMade, SeadFire, Dash, Withdraw, Torpedo }

        private sealed class Event
        {
            public Kind Kind;
            public double Minutes;
            public int Number, Count, Sead;
            public string Doctrine, Target, What, Ammo, Group;
            public double? ArrivalMinutes;
            public bool Bombs, Field;
        }

        private readonly List<Event> _events = new List<Event>();
        private readonly Dictionary<int, int> _salvoFired = new Dictionary<int, int>();
        // ((1.0.1 intentions) When each salvo's first shots were fired: what was seen of it.)
        private readonly Dictionary<int, double> _salvoFiredAt = new Dictionary<int, double>();
        public int Dropped { get; private set; }
        public int Count => _events.Count;

        // One line of the mod's log (any: those not the battle AI's are left out).
        public void Add(string text)
        {
            if (string.IsNullOrEmpty(text) || !text.StartsWith(Prefix, StringComparison.Ordinal))
                return;
            Match at = At.Match(text);
            double minutes = at.Success ? double.Parse(at.Groups[1].Value, CultureInfo.InvariantCulture) : 0;
            string body = AiTestLog.Body(text);
            if (body.StartsWith("air: ", StringComparison.Ordinal))
                body = body.Substring(5);
            body = body.TrimEnd('.');
            // (A salvo's shots fired: counted on its salvo, no event of its own.)
            Match fired = SalvoFired.Match(body);
            if (fired.Success)
            {
                int number = Int(fired.Groups[1].Value);
                _salvoFired[number] = (_salvoFired.TryGetValue(number, out int had) ? had : 0) + Int(fired.Groups[2].Value);
                if (!_salvoFiredAt.ContainsKey(number))
                    _salvoFiredAt[number] = minutes;
                return;
            }
            Event e = Parse(body, minutes);
            if (e == null)
                return;
            // ((1.0.1 intentions) A strike's attack kept once (its run, then its "over"): a second note of it would take a
            // place of the KeptPerKind and could put out another strike's.)
            if (e.Kind == Kind.StrikeMade && _events.Any(x => x.Kind == Kind.StrikeMade && x.Number == e.Number))
                return;
            // ((Keeping the oldest 400 lost a long battle's last hours) KeptPerKind of each kind: a salvo
            // over them puts out the smallest kept (its biggest is what the summary tells), any other the second oldest of its kind (the
            // first is told, "the first at ...", and the newest kept).
            List<Event> same = _events.Where(x => x.Kind == e.Kind).ToList();
            if (same.Count >= KeptPerKind)
            {
                Dropped++;
                Event out_ = e.Kind == Kind.Salvo ? same.OrderBy(x => x.Count).ThenBy(x => x.Minutes).First() : same[1];
                if (e.Kind == Kind.Salvo && out_.Count > e.Count)
                    return;
                _events.Remove(out_);
            }
            _events.Add(e);
        }

        private static Event Parse(string body, double minutes)
        {
            Match m;
            if ((m = SalvoPlanned.Match(body)).Success)
            {
                Match arrival = Arriving.Match(body);
                return new Event
                {
                    Kind = Kind.Salvo, Minutes = minutes, Number = Int(m.Groups[1].Value), Doctrine = m.Groups[2].Value, Target = m.Groups[3].Value, Count = Int(m.Groups[4].Value),
                    ArrivalMinutes = arrival.Success ? double.Parse(arrival.Groups[2].Value, CultureInfo.InvariantCulture) : (double?)null,
                };
            }
            if ((m = StrikeOrdered.Match(body)).Success)
            {
                Match sead = StrikeSead.Match(body);
                return new Event
                {
                    Kind = Kind.Strike, Minutes = minutes, Number = Int(m.Groups[1].Value), Doctrine = m.Groups[2].Value, Target = m.Groups[3].Value, Count = Int(m.Groups[4].Value),
                    What = m.Groups[5].Value, Bombs = m.Groups[7].Value == ", bombs", Field = body.Contains(": an airfield, "),
                    Sead = sead.Success ? Int(sead.Groups[1].Value) : 0, Ammo = sead.Success ? sead.Groups[3].Value : null,
                };
            }
            if ((m = StrikeBack.Match(body)).Success)
                return new Event { Kind = Kind.StrikeBack, Minutes = minutes, Number = Int(m.Groups[1].Value), Target = m.Groups[2].Value };
            if ((m = StrikeMade.Match(body)).Success)
                return new Event { Kind = Kind.StrikeMade, Minutes = minutes, Number = Int(m.Groups[1].Value) };
            if ((m = SeadFire.Match(body)).Success)
                return new Event { Kind = Kind.SeadFire, Minutes = minutes, Number = Int(m.Groups[1].Value), Count = Int(m.Groups[2].Value) * Int(m.Groups[3].Value), Ammo = m.Groups[4].Value, Target = m.Groups[5].Value };
            if ((m = Dash.Match(body)).Success)
                return new Event { Kind = Kind.Dash, Minutes = minutes, Group = m.Groups[1].Value };
            if ((m = Withdraw.Match(body)).Success)
                return new Event { Kind = Kind.Withdraw, Minutes = minutes, Group = m.Groups[1].Value, What = Losses(m.Groups[2].Value) };
            if ((m = Torpedo.Match(body)).Success)
                return new Event { Kind = Kind.Torpedo, Minutes = minutes, Group = m.Groups[1].Value, Count = Int(m.Groups[2].Value), Ammo = m.Groups[3].Value, Target = m.Groups[4].Value };
            return null;
        }

        private static int Int(string text) => int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out int n) ? n : 0;

        // ((1.0.1 intentions: a withdrawal's line was cut "(its doctrine le...."; only what was seen) A withdrawing group's
        // losses as the player saw them, out of its commander's reason (BattleCommander's "damaged: 42 % of its ships lost or knocked out in this
        // battle (1 sunk) (its doctrine leaves at 40 %)"): ", 1 sunk, 42 % lost or knocked out"; "" when it gives none. The reason itself (its
        // doctrine's threshold, its odds, its missiles left) is never told.
        private static readonly Regex LostShare = new Regex(@"(\d+)\s?% of its ships lost or knocked out", RegexOptions.Compiled);
        private static readonly Regex SunkCount = new Regex(@"\((\d+) sunk\)", RegexOptions.Compiled);

        private static string Losses(string reason)
        {
            Match sunk = SunkCount.Match(reason ?? ""), share = LostShare.Match(reason ?? "");
            return (sunk.Success ? $", {sunk.Groups[1].Value} sunk" : "") + (share.Success ? $", {share.Groups[1].Value} % lost or knocked out" : "");
        }

        // The section's lines (MaxLines at most; none when the commanders did nothing worth telling): `start` the battle's start (its clock
        // times), `name` an aircraft or unit type's display name (null: as logged; (1.0.1) no type is told now, kept for its callers).
        public List<string> Summary(DateTime start, Func<string, string> name = null)
        {
            var lines = new List<string>();
            if (_events.Count == 0)
                return lines;
            string Clock(double minutes) => TimeText.Clock(start.AddMinutes(minutes));
            // ((1.0.1 intentions) Who acted as the player saw it: the enemy, never its doctrine's name.)
            bool first = true;
            string Who()
            {
                string s = first ? "The enemy" : "It";
                first = false;
                return s;
            }
            // ((1.0.1 intentions: only what was seen; the section is "Enemy movements" since) Each line says only what the
            // player saw happen: salvos fired, strikes that came on, attacks made, groups withdrawing with their losses. Nothing of the commander's
            // reasons or plans: no salvo planned and never fired, no arrival it aimed for, no wait for darkness, no decoy. (Nor what
            // he may never have seen: no strike that turned back (its aircraft, launch and weapons perhaps never detected), no strike's launch
            // time, no SEAD aircraft that fired nothing, no weapon's name; a salvo's size as "about" (its missiles as fired, not as detected).)
            // Its salvos fired: the biggest, then the rest in a line.
            // (A salvo re-planned under its number is one salvo: its last plan.)
            List<Event> salvos = _events.Where(e => e.Kind == Kind.Salvo && _salvoFired.ContainsKey(e.Number)).GroupBy(e => e.Number).Select(g => g.Last()).ToList();
            if (salvos.Count > 0)
            {
                Event big = salvos.OrderByDescending(e => _salvoFired[e.Number]).ThenBy(e => e.Minutes).First();
                lines.Add($"{Who()} fired a salvo of about {_salvoFired[big.Number]} missiles at {big.Target} at {Clock(_salvoFiredAt[big.Number])}.");
                if (salvos.Count > 1)
                    lines.Add($"{Who()} fired {salvos.Count - 1} more salvo{(salvos.Count == 2 ? "" : "s")} (about {salvos.Where(e => e != big).Sum(e => _salvoFired[e.Number])} missiles), "
                              + $"at {string.Join(", ", salvos.Where(e => e != big).Select(e => e.Target).Distinct().Take(3))}.");
            }
            // Its strikes that made their attack, a line each (the first three), with the anti-radar missiles fired ahead of them. ((Torpedoes
            // and strikes) Only those that made it (StrikeMade: not called back, not turned
            // home before their run, not never launched); their size as "about", no aircraft type (perhaps never identified).)
            List<Event> strikes = _events.Where(e => e.Kind == Kind.Strike && _events.Any(m => m.Kind == Kind.StrikeMade && m.Number == e.Number)
                                                     && !_events.Any(b => b.Kind == Kind.StrikeBack && b.Number == e.Number)).ToList();
            foreach (Event s in strikes.Take(3))
            {
                Event sead = _events.FirstOrDefault(e => e.Kind == Kind.SeadFire && e.Number == s.Number);
                lines.Add($"{Who()} sent a strike of about {s.Count} aircraft at {s.Target} ({(s.Bombs ? "bombs" : "missiles")}{(s.Field ? ", a strike on the airfield" : "")})"
                          + (sead != null ? $", anti-radar missiles fired ahead of them at {sead.Target}'s radars at {Clock(sead.Minutes)}" : "") + ".");
            }
            if (strikes.Count > 3)
                lines.Add($"{Who()} sent {strikes.Count - 3} more air strike{(strikes.Count == 4 ? "" : "s")}.");
            // (Its torpedoes as "about": as fired, not as heard.)
            List<Event> torpedoes = _events.Where(e => e.Kind == Kind.Torpedo && e.Count > 0).ToList();
            if (torpedoes.Count > 0)
                lines.Add($"Its submarines fired about {torpedoes.Sum(e => e.Count)} torpedoes in {torpedoes.Count} attack{(torpedoes.Count == 1 ? "" : "s")}, the first at {torpedoes[0].Target} at {Clock(torpedoes[0].Minutes)}.");
            foreach (Event dash in _events.Where(e => e.Kind == Kind.Dash).GroupBy(e => e.Group).Select(g => g.First()).Take(2))
                lines.Add($"{dash.Group}'s missile boats dashed in at flank at {Clock(dash.Minutes)}.");
            foreach (Event left in _events.Where(e => e.Kind == Kind.Withdraw).GroupBy(e => e.Group).Select(g => g.First()).Take(2))
                lines.Add($"{left.Group} withdrew at {Clock(left.Minutes)}{left.What}.");
            return lines.Take(MaxLines).ToList();
        }
    }
}
