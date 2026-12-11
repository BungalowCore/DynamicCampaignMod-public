using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.State;

namespace DynamicCampaignMod.Core.Sim
{
    // Campaign points, as Victory at Sea: every held base earns its income (campaign.json, points per day),
    // paid to its owner at 00:00Z for each day that starts. What points buy comes with production (M3).
    internal sealed class Economy
    {
        // Payments kept for the economy panel.
        private const int HistoryDays = 30;

        private readonly CampaignState _state;

        public Economy(CampaignState state) => _state = state;

        // Pay every day that has started since the last payment.
        public void Update()
        {
            while (_state.Now.Date > _state.IncomePaidThrough)
            {
                DateTime day = _state.IncomePaidThrough.AddDays(1);
                foreach (SideDefinition side in _state.Definition.sides)
                {
                    int income = Pays(_state, side.id) ? IncomePerDay(side.id) : 0;
                    _state.Points[side.id] = _state.PointsOf(side.id) + income;
                    _state.IncomeHistory.Add(new IncomeRecord { Day = day, SideId = side.id, Amount = income });
                    // (In Career his command's bases alone (IncomePerDay): said so, and nothing said of a day that paid nothing.)
                    if (Career.OwnPoints(_state, side.id))
                    {
                        if (income > 0)
                            _state.Tell(side.id, $"Daily income from the bases under your command: +{income} points ({_state.PointsOf(side.id)} in hand).", MessageKind.Economy, MessageLevel.Routine);
                        continue;
                    }
                    _state.Tell(side.id, $"Daily income: +{income} points ({_state.PointsOf(side.id)} in hand).", MessageKind.Economy, MessageLevel.Routine);
                }
                _state.IncomePaidThrough = day;
            }
            int keep = HistoryDays * _state.Definition.sides.Count;
            if (_state.IncomeHistory.Count > keep)
                _state.IncomeHistory.RemoveRange(0, _state.IncomeHistory.Count - keep);
        }

        // ((1.0.1, game master takeover, package 6: a side stops being paid once nothing of it spends) Whether `sideId` is paid at all:
        // its daily income here, and the points of its battles, base strikes, spy ships sunk and rescues (Battles, BaseStrikes, Rescues). Never a
        // side the game master owns (AI.Rhythm.OwnsSide: its escorts and tonnage are free by rule now, AI/CommanderLanes); its points in hand are
        // left as they were, read by nothing of it. The player's side, and every AI side the game master does not own ("gameMaster": false, the
        // held tutorial, before the takeover), as before.
        public static bool Pays(CampaignState state, string sideId) =>
            sideId == null || state.IsPlayerSide(sideId) || !AI.Rhythm.OwnsSide(state, sideId);

        // Its bases' income, times the AI side's factor (CampaignState.IncomeFactor; (Rework P2) no longer by the difficulty). (Rework P2:
        // every side is still paid; the enemy's points buy its lane escorts and tonnage only, AI/CommanderLanes, so taking its bases still
        // costs it.)
        // ((The income shown is the side's, not the task force's.) In Career the player's: the bases his post holds (Career.OwnPoints:
        // none for a task force's or a task group's, a sector's its own, a fleet's its sectors', the theatre's every one).
        public int IncomePerDay(string sideId) =>
            (int)Math.Round(BasesOf(sideId).Where(b => !Career.OwnPoints(_state, sideId) || Career.CommandsBase(_state, b.id)).Sum(b => b.income) * _state.IncomeFactor(sideId));

        // A side's bases, richest first.
        public List<BaseDefinition> BasesOf(string sideId) =>
            _state.Definition.bases.Where(b => _state.OwnerOf(b.id) == sideId).OrderByDescending(b => b.income).ThenBy(b => b.name).ToList();

        // When the next income is paid.
        public DateTime NextPayment => _state.IncomePaidThrough.AddDays(1);
    }
}
