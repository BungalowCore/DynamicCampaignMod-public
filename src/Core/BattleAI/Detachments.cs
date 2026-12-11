using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;

namespace DynamicCampaignMod.Core.BattleAI
{
    // (0.25, Battle AI overhaul, package I: damaged ships detached home with an escort)
    // The computer side's damaged ships in a played battle. A ship of a commanded group that has taken its doctrine's DetachDamage in this
    // battle (UnitPicture.BattleDamage: package A's measure, not the damage it came in with) is sent home with one escort, its group going
    // on with its task:
    // - its escort: the least valuable of its group's other ships able to fight aircraft or submarines (Rating.Aaw or Asw above 0), not
    //   damaged as much itself, never a carrier or an amphibious ship, never the ship taking over its group's lead; never the last escort
    //   of a carrier's or a landing's group (unless its doctrine DetachLastHvuEscort), and its group keeps a ship at least (a convoy's
    //   escort group is never stripped);
    // - none to spare: it goes alone, but for a doctrine whose escorts stay with their cripple (EscortReturnNm 0: the US Navy's, the
    //   JMSDF's, the RAN's, NATO's), whose cripple stays with its group rather than sail alone;
    // - a carrier or an amphibious ship damaged so: its whole group covers it home (GroupMemory.Covers: BattleCommander's emergencies);
    // - one dead in the water (below CrippledKn: speed loss itself isn't read, its damage only slows it to half its speed at worst,
    //   Logistics.DamagedSpeed) stays with its group, which covers it;
    // - none while its group leaves for good, withdraws, has no business fighting, or has taken its DamageWithdraw (the whole group
    //   goes home together, covering its cripples); one a group a look, the most damaged first; a lone ship is its own group.
    // The pair (DetachOrder) is home on deep water (BattleRoutes, to its side's nearest port: GroupPicture.Home; else away from what its
    // side knows of us) at flank speed, in a formation of its own (the Game layer's: BattleSession.Detach). Its ownership: once the Game
    // layer has formed it (DetachedShip.Confirmed), its two ships are out of their group's picture (Exclude, at every look before any
    // commander plans: no order of their group's, no station, decoy, salvo, hunt reaches them), kept in BattlePicture.Detached; the pair
    // itself needs no commander (a way home and station-keeping), so it is no group of the commander's: nothing to hold each look, nothing
    // to give back when the surface part is released. Not yet formed (its leader busy), the order is given again every RetryMinutes.
    // Its escort turns back for its group (RejoinOrder) once its cripple is its doctrine's EscortReturnNm from every enemy ship and
    // submarine its side knows of, nothing coming at either; at once if its cripple is lost. The campaign keeps the hulls in their task
    // forces (a battle's detachment is the battle's).
    internal static class Detachments
    {
        public const double RetryMinutes = 5, CrippledKn = 3;
        // (An order not carried out after this many is given up.)
        public const int MaxTries = 3;

        // The pair's ships out of their groups' Units into picture.Detached (their damage kept in the group's: GroupPicture.Detached and
        // DetachedDamage, so that its Damage doesn't drop as its cripples leave). Idempotent.
        public static void Exclude(BattlePicture picture, CommanderMemory memory)
        {
            if (memory.Detached.Count == 0)
                return;
            foreach (GroupPicture group in picture.Groups)
                foreach (UnitPicture unit in group.Units.Where(u => memory.Detached.TryGetValue(u.Tag, out DetachedShip ship) && ship.Confirmed).ToList())
                {
                    group.Units.Remove(unit);
                    group.Detached++;
                    group.DetachedDamage += unit.BattleDamage;
                    picture.Detached.Add(unit);
                }
        }

        private static bool HighValue(UnitPicture u) => u.Role == ContactRole.Carrier || u.Role == ContactRole.Amphibious;

        // The orders of this look (after its groups' own: a cripple that leads hands its lead and its way over once its group has been
        // given its orders), its groups' memories (Covers) set before they are decided. `doctrine` null: each group's own nation's.
        public static List<CommandOrder> Plan(BattlePicture picture, Doctrine doctrine, CommanderMemory memory)
        {
            var orders = new List<CommandOrder>();
            double now = picture.Minutes;
            foreach (GroupPicture group in picture.Groups.Where(g => g.Commanded).OrderBy(g => g.Id))
            {
                Doctrine d = doctrine ?? Doctrine.Of(group.Nation);
                GroupMemory gm = memory.Of(group.Id);
                // 1. Orders not carried out yet: given again (or forgotten: a ship of the pair sunk meanwhile, the lever off).
                foreach (DetachedShip cripple in memory.Detached.Values.Where(s => s.GroupId == group.Id && s.Cripple && !s.Confirmed).ToList())
                {
                    UnitPicture ship = group.Units.FirstOrDefault(u => u.Tag == cripple.Tag);
                    DetachedShip escort = cripple.PartnerTag != null && memory.Detached.TryGetValue(cripple.PartnerTag, out DetachedShip e) ? e : null;
                    UnitPicture with = escort == null ? null : group.Units.FirstOrDefault(u => u.Tag == escort.Tag);
                    // (Not carried out after MaxTries orders (no deep way home, its leader busy all along): forgotten, the
                    // ship kept with its group (told once), so that it blocks no other of its group's.)
                    bool spent = ship != null && cripple.Tries >= MaxTries && now - cripple.Ordered >= RetryMinutes - 1e-9;
                    if (ship == null || memory.DetachOff || escort != null && with == null || group.Units.Count < 2 || spent)
                    {
                        memory.Detached.Remove(cripple.Tag);
                        if (escort != null)
                            memory.Detached.Remove(escort.Tag);
                        gm.HandedTo = null;
                        if (spent)
                            Tell(memory, orders, group, ship, $"{ship.Name} not sent home after {MaxTries} orders (no deep way home, or its helm busy): it stays with its group");
                        continue;
                    }
                    if (now - cripple.Ordered < RetryMinutes - 1e-9)
                        continue;
                    UnitPicture next = ship == group.Leader ? NextLeader(group, ship, with) : null;
                    if (ship == group.Leader && next == null)
                        continue;
                    orders.Add(OrderOf(picture, d, group, ship, with, next, "given again: not carried out yet"));
                    cripple.Ordered = now;
                    cripple.Tries++;
                    // (Its lead handed to the ship this order names.)
                    gm.HandedTo = next?.Tag;
                    if (escort != null)
                        escort.Ordered = now;
                }
                // 2. Escorts back to their group; cripples lost forgotten.
                foreach (DetachedShip escort in memory.Detached.Values.Where(s => s.GroupId == group.Id && !s.Cripple && s.Confirmed).ToList())
                {
                    UnitPicture ship = picture.Detached.FirstOrDefault(u => u.Tag == escort.Tag);
                    if (ship == null)
                    {
                        memory.Detached.Remove(escort.Tag);
                        if (escort.PartnerTag != null && memory.Detached.TryGetValue(escort.PartnerTag, out DetachedShip partner))
                            partner.PartnerTag = null;
                        continue;
                    }
                    if (group.Leader == null)
                        continue;
                    UnitPicture cripple = picture.Detached.FirstOrDefault(u => u.Tag == escort.PartnerTag);
                    string why = null;
                    if (cripple == null)
                        why = "its damaged ship is lost";
                    else if (d.EscortReturnNm > 0 && cripple.Inbound == 0 && ship.Inbound == 0 && Clear(picture, d, cripple.Position) is double clear && clear >= d.EscortReturnNm - 1e-9)
                        why = $"{cripple.Name} {(double.IsPositiveInfinity(clear) ? "clear of any enemy ship its side knows of" : $"{clear:0} nm from the nearest enemy ship its side knows of")} "
                              + $"(its doctrine sends its escort back at {d.EscortReturnNm:0} nm)";
                    if (why == null || escort.Returning && now - escort.Ordered < RetryMinutes - 1e-9)
                        continue;
                    orders.Add(new RejoinOrder
                    {
                        GroupId = group.Id, GroupName = group.Name, EscortTag = escort.Tag, EscortName = escort.Name, LeaderTag = group.Leader.Tag,
                        Reason = why + (escort.Returning ? "; given again: not carried out yet" : ""),
                    });
                    escort.Returning = true;
                    escort.Ordered = now;
                }
                foreach (DetachedShip lost in memory.Detached.Values.Where(s => s.GroupId == group.Id && s.Cripple && s.Confirmed && picture.Detached.All(u => u.Tag != s.Tag)).ToList())
                    memory.Detached.Remove(lost.Tag);
                // 3. A new one.
                // ((Package L2) Not a convoy's: its damaged merchants stay with it, its lone escort never leaves them.)
                if (memory.DetachOff || gm.Final || gm.Covers != null || gm.Posture == Posture.Withdraw || group.Intent == BattleIntent.Withdraw || group.Convoy
                    || group.Damage >= d.DamageWithdraw - 1e-9 || group.Units.Count < 2 || memory.Detached.Values.Any(s => s.GroupId == group.Id && !s.Confirmed))
                    continue;
                UnitPicture worst = group.Units.Where(u => u.BattleDamage >= d.DetachDamage - 1e-9 && !memory.Detached.ContainsKey(u.Tag) && !memory.DetachTold.Contains(u.Tag))
                    .OrderByDescending(u => u.BattleDamage).ThenBy(u => u.Tag, StringComparer.Ordinal).FirstOrDefault();
                if (worst == null)
                    continue;
                string hit = $"{worst.Name} {worst.BattleDamage:P0} damaged in this battle (its doctrine sends a ship home at {d.DetachDamage:P0})";
                // ((Package L2) A landing's one damaged high-value ship among others (a landing ship, its Kiev) goes home with an escort as any
                // cripple, the landing going on with the rest; its last one: the whole group covers it home, as a carrier group's.)
                if (HighValue(worst) && !(group.Objective != null && group.Units.Count(HighValue) > 1))
                {
                    gm.Covers = $"{worst.Name}, {worst.BattleDamage:P0} damaged in this battle";
                    continue;
                }
                if (worst.SpeedKn < CrippledKn)
                {
                    Tell(memory, orders, group, worst, $"{hit}, dead in the water ({worst.SpeedKn:0.0} kn): it stays with its group, which covers it");
                    continue;
                }
                UnitPicture lead = worst == group.Leader ? NextLeader(group, worst, null) : null;
                if (worst == group.Leader && lead == null)
                    continue;
                UnitPicture escortShip = EscortFor(d, group, worst, lead, memory);
                if (escortShip == null && d.EscortReturnNm <= 0)
                {
                    Tell(memory, orders, group, worst, $"{hit}, no escort to spare (its doctrine never sends a damaged ship home alone): it stays with its group");
                    continue;
                }
                // (The new leader again, the escort not it: NextLeader prefers a ship that isn't the escort.)
                if (worst == group.Leader)
                    lead = NextLeader(group, worst, escortShip);
                if (worst == group.Leader && lead == null)
                    continue;
                orders.Add(OrderOf(picture, d, group, worst, escortShip, lead, escortShip == null ? $"{hit}; no escort to spare: alone" : hit));
                memory.Detached[worst.Tag] = new DetachedShip { Tag = worst.Tag, Name = worst.Name, PartnerTag = escortShip?.Tag, GroupId = group.Id, Cripple = true, Ordered = now, Tries = 1 };
                if (escortShip != null)
                    memory.Detached[escortShip.Tag] = new DetachedShip { Tag = escortShip.Tag, Name = escortShip.Name, PartnerTag = worst.Tag, GroupId = group.Id, Ordered = now };
                // (Its lead handed over: its group back on its plan's way or hold under the new leader once formed, BattleCommander.Carry.)
                if (lead != null)
                    gm.HandedTo = lead.Tag;
            }
            return orders;
        }

        // A damaged ship kept with its group: told once.
        private static void Tell(CommanderMemory memory, List<CommandOrder> orders, GroupPicture group, UnitPicture ship, string why)
        {
            if (memory.DetachTold.Add(ship.Tag))
                orders.Add(new GroupNote { GroupId = group.Id, GroupName = group.Name, Reason = why });
        }

        // Its escort (null: none to spare).
        public static UnitPicture EscortFor(Doctrine d, GroupPicture group, UnitPicture cripple, UnitPicture newLeader, CommanderMemory memory)
        {
            List<UnitPicture> others = group.Units.Where(u => u != cripple).ToList();
            bool hvuGroup = others.Any(HighValue);
            UnitPicture pick = others.Where(u => u != newLeader && u != group.Leader && !HighValue(u) && (u.Rating.Aaw > 0 || u.Rating.Asw > 0) && u.BattleDamage < d.DetachDamage - 1e-9
                                                 && !memory.Detached.ContainsKey(u.Tag))
                .OrderBy(u => u.Value).ThenBy(u => u.Rating.Aaw + u.Rating.Asw).ThenBy(u => u.Tag, StringComparer.Ordinal).FirstOrDefault();
            if (pick == null || others.Count - 1 < 1)
                return null;
            // (Never the last escort of a carrier's or a landing's group.)
            if (hvuGroup && !d.DetachLastHvuEscort && others.Count(u => !HighValue(u)) - 1 < 1)
                return null;
            return pick;
        }

        // Who leads its group once its leader (`cripple`) is sent home: a carrier or amphibious ship first, then the most valuable, then the
        // strongest; not its escort. Null: none left.
        public static UnitPicture NextLeader(GroupPicture group, UnitPicture cripple, UnitPicture escort) =>
            group.Units.Where(u => u != cripple && u != escort)
                .OrderByDescending(u => HighValue(u) ? 1 : 0).ThenByDescending(u => u.Value).ThenByDescending(u => u.Rating.Aaw + u.Rating.Asuw + u.Rating.Asw)
                .ThenBy(u => u.Tag, StringComparer.Ordinal).FirstOrDefault();

        // How far `at` is from the nearest enemy ship or submarine its side knows of (within its doctrine's StaleMinutes; infinity: none).
        private static double Clear(BattlePicture picture, Doctrine d, GeoPoint at) =>
            picture.Contacts.Where(c => c.Kind != TrackKind.Air && c.AgeMinutes <= d.StaleMinutes + 1e-9).Select(c => GeoPoint.DistanceNm(at, c.Position))
                .DefaultIfEmpty(double.PositiveInfinity).Min();

        private static DetachOrder OrderOf(BattlePicture picture, Doctrine d, GroupPicture group, UnitPicture cripple, UnitPicture escort, UnitPicture newLeader, string why)
        {
            var order = new DetachOrder
            {
                GroupId = group.Id, GroupName = group.Name, CrippleTag = cripple.Tag, CrippleName = cripple.Name, EscortTag = escort?.Tag, EscortName = escort?.Name,
                NewLeaderTag = newLeader?.Tag, From = cripple.Position, Home = group.Home, Telegraph = BattleCommander.Flank,
                Reason = why + (newLeader != null ? $"; {newLeader.Name} leads {group.Name} from now" : "")
                         + (escort == null ? "" : d.EscortReturnNm > 0 ? $"; its escort back once it is {d.EscortReturnNm:0} nm clear" : "; its escort stays with it"),
            };
            order.Threats.AddRange(picture.Contacts.Where(c => c.Kind != TrackKind.Air && c.AgeMinutes <= d.StaleMinutes + 1e-9).Select(c => c.Position));
            return order;
        }
    }
}
