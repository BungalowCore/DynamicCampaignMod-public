using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Windows.Input;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;
using DynamicCampaignMod.UI.Kit;
using Noesis;

namespace DynamicCampaignMod.UI.Cheats
{
    // One choice of a folded row ("+6 h", "+1 day"), or a pinned favourite: its name, what it does, its run; orange while what it switches
    // is on (a toggle's choice).
    public sealed class ExerciseChoice : Observable
    {
        internal string Id;
        internal Func<bool> IsOn;
        public string Label { get; internal set; }
        public string Detail { get; internal set; }
        public ICommand Command { get; internal set; }
        // ((Rework M1g-3b) The pinned list's button: "Run", or "Show" for a folded row's pin (it brings the row up).)
        public string Verb { get; internal set; } = "Run";
        private Brush _ink = CheatsViewModel.Text;
        private bool _on;
        public Brush Ink { get => _ink; internal set => Set(ref _ink, value); }
        // (What it switches is on: its button's text orange, white under the mouse.)
        public bool On { get => _on; private set => Set(ref _on, value); }
        internal void Update()
        {
            On = IsOn != null && IsOn();
            Ink = On ? CheatsViewModel.Orange : CheatsViewModel.Text;
        }
    }

    // One row of a group card: a single test (Run, red when it can't be undone), a folded row of related tests (its choices as chips), or a
    // switch (on or off); marked when it acts on the unit selected on the map; its pin.
    public sealed class ExerciseRow : Observable
    {
        internal string Group;
        internal Action Run;
        internal Func<bool> IsOn;
        // ((M1f-3b) Pinned as one entry: a single test or a switch as itself, a folded row as one chip that shows the row and its
        // choices (CheatsViewModel.Pin).)
        internal string PinId;
        internal ExerciseChoice PinChip;
        public string Label { get; internal set; }
        public string Detail { get; internal set; }
        public string Small { get; internal set; }
        public Visibility SmallVisibility => string.IsNullOrEmpty(Small) ? Visibility.Collapsed : Visibility.Visible;
        public bool Destructive { get; internal set; }
        public bool Target { get; internal set; }
        public Visibility TargetVisibility => Target ? Visibility.Visible : Visibility.Collapsed;
        public ICommand RunCommand { get; internal set; }
        public Visibility RunVisibility => Run != null && IsOn == null ? Visibility.Visible : Visibility.Collapsed;
        public Brush RunInk => Destructive ? CheatsViewModel.Red : CheatsViewModel.Text;
        public Brush RunEdge => Destructive ? CheatsViewModel.RedEdge : CheatsViewModel.Edge;
        // ((Rework M1g-3b, view 8) The name red when it can't be undone.)
        public Brush LabelInk => Destructive ? CheatsViewModel.Red : CheatsViewModel.Text;
        public List<ExerciseChoice> Choices { get; internal set; } = new List<ExerciseChoice>();
        public Visibility ChoicesVisibility => Choices.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        public Visibility SwitchVisibility => IsOn != null ? Visibility.Visible : Visibility.Collapsed;
        private bool _on, _pinned;
        private Visibility _visibility = Visibility.Visible;
        public bool On { get => _on; private set => Set(ref _on, value); }
        public Visibility Visibility { get => _visibility; internal set => Set(ref _visibility, value); }
        public ICommand PinCommand { get; internal set; }
        public bool Pinned { get => _pinned; internal set { if (Set(ref _pinned, value)) { OnChanged(nameof(PinInk)); OnChanged(nameof(PinFill)); OnChanged(nameof(PinTip)); } } }
        // ((Rework M1g-3b) The pin a star: its outline grey, filled orange when pinned.)
        public Brush PinInk => Pinned ? CheatsViewModel.Orange : CheatsViewModel.Muted;
        public Brush PinFill => Pinned ? CheatsViewModel.Orange : null;
        public string PinTip => Pinned ? "Unpin it from the Pinned list" : Choices.Count > 0 ? "Pin this row to the Pinned list (its Show brings the row and its choices up)" : "Pin it to the Pinned list";

        internal IEnumerable<string> Texts => new[] { Label, Detail, Small, Group }.Concat(Choices.SelectMany(c => new[] { c.Label, c.Detail }));

        internal void Update()
        {
            if (IsOn != null)
                On = IsOn();
            foreach (ExerciseChoice choice in Choices)
                choice.Update();
        }
    }

    // A group card: its heading, how many of its rows the search leaves, its rows.
    public sealed class ExerciseGroup : Observable
    {
        public string Title { get; internal set; }
        public List<ExerciseRow> Rows { get; internal set; } = new List<ExerciseRow>();
        private string _count;
        private Visibility _visibility = Visibility.Visible;
        public string Count { get => _count; internal set => Set(ref _count, value); }
        public Visibility Visibility { get => _visibility; internal set => Set(ref _visibility, value); }
    }

    // A line of the exercise log.
    public sealed class ExerciseLogLine
    {
        public string When { get; internal set; }
        public string What { get; internal set; }
        public string Result { get; internal set; }
        public Geometry Mark { get; internal set; }
        public Brush MarkInk { get; internal set; }
    }

    // The developer's test menu (F7 on the campaign map, only in a Debug build: CampaignDriver.DevTools): shortcuts to test
    // the campaign without playing it out. Everything acts on the campaign state as the game would (points, renown, stocks, orders, the AI's
    // memory), for the player's side unless it says the enemy's. Bound by Cheats.xaml.
    // (Rework M1f-3b: F7 as "Exercise control") The same tests, reorganised: six group cards
    // (Career, War will, Time and events, Forces and bases, Commanders, Map and performance; Core/Sim/ExerciseControl), those that can't be
    // undone in red, related ones folded into one row with its choices, the switches as switches; a search over all of them; the target bar
    // (the unit selected on the map, the rows acting on it marked); the pinned favourites (kept in the options, per player); the exercise log
    // (each test run with its result); the state now (mode, rank, war will, day).
    // ((Rework M1g-3b) The same content in the game's theme: its palette for the inks, the pins as stars,
    // the pinned list's Run / Show / Switch buttons.)
    public sealed class CheatsViewModel : ViewModel
    {
        private const double StepMinutes = 10;
        // ((Rework M1g-3b) The game's palette (UI/Kit/GameTheme): its highlight and icon greys, its lines' grey, its green and sand; the
        // mod's orange for pinned or on; a soft red for what can't be undone.)
        internal static readonly Brush Text = new SolidColorBrush(GameTheme.HighlightWhite), Muted = new SolidColorBrush(GameTheme.IconGrey),
            Orange = new SolidColorBrush(GameTheme.Orange), Red = Solid(0xE4, 0x8A, 0x7E), RedEdge = new SolidColorBrush(GameTheme.SeaPowerRed),
            Edge = new SolidColorBrush(GameTheme.LinesGrey), Green = new SolidColorBrush(GameTheme.Green), Amber = new SolidColorBrush(GameTheme.Sand);
        private static readonly Geometry Tick = Geometry.Parse("M 0,6 L 2,4 L 4.5,6.5 L 10,1 L 12,3 L 4.5,10.5 Z"),
            Bang = Geometry.Parse("M 4,0 L 7,0 L 6.3,8 L 4.7,8 Z M 4.3,9.5 L 6.7,9.5 L 6.7,12 L 4.3,12 Z");

        private static Brush Solid(byte r, byte g, byte b) => new SolidColorBrush(Color.FromArgb(255, r, g, b));

        private readonly CampaignSim _sim;
        private readonly string _side;
        private readonly Func<(Mover Mover, BaseDefinition Base)> _selected;
        private readonly List<ExerciseControl.LogLine> _log = new List<ExerciseControl.LogLine>();
        private readonly Dictionary<string, ExerciseChoice> _actions = new Dictionary<string, ExerciseChoice>();
        // (What can be pinned, by its pin id: the rows' chips.)
        private readonly Dictionary<string, ExerciseChoice> _pinnable = new Dictionary<string, ExerciseChoice>();
        private string _group;

        // (Atlantic 1972) toggleInspector: "Inspect enemy bases" on or off (CampaignUI.OpenBase), giving back whether it is now on; inspecting:
        // whether it is on. ((Rework F5) `selected`: the group or base picked on the map now, for the rows marked with the target.)
        internal CheatsViewModel(CampaignSim sim, Action close, Func<bool> toggleInspector, Func<(Mover Mover, BaseDefinition Base)> selected = null, Func<bool> inspecting = null)
        {
            _selected = selected ?? (() => (null, null));
            _sim = sim;
            _side = sim.State.PlayerSideId;
            CloseCommand = Command("Close test menu", close);
            bool inspectorOn = false;
            Func<bool> inspected = inspecting ?? (() => inspectorOn);

            // ---- Career ----
            _group = ExerciseControl.Groups[0];
            var career = new List<ExerciseRow>
            {
                // ((Rework M1a) The campaign switched to Career and the player's post moved about the tree (Sim/Career.SetPlayerNode).)
                Row("Switch to Career (testing)", "This campaign becomes a Career one (for testing only: the mode is fixed at the start in a real game; its rules stay as they are). Your post: the selected task force, else the default one.", () =>
                {
                    _sim.State.Mode = CampaignMode.Career;
                    CommandNode node = SelectedNode();
                    Say(node != null ? Career.SetPlayerNode(_sim.State, node) ?? $"Career: you command {Career.PostName(_sim.State, node)}." : CareerPost());
                }, small: "keeps this campaign"),
                Row("Command the selected unit", "Career: your post becomes the selected task force or base.", () => Post(SelectedNode()), target: true),
                Fold("Command its", "Career: your post becomes the sector or fleet of the selected task force or base, or the whole theatre.", target: true, choices: new[]
                {
                    Choice("Command its sector", "sector", "Career: your post becomes the sector of the selected task force or base.", () => Post(_sim.State.Command?.SectorOf(SelectedNode()))),
                    Choice("Command its fleet", "fleet", "Career: your post becomes the fleet of the selected task force or base.", () => Post(_sim.State.Command?.FleetOf(SelectedNode()))),
                    Choice("Command the theatre", "theatre", "Career: your post becomes the whole theatre.", () => Post(_sim.State.Command?.Root)),
                }),
                Row("Form a task group and command it", "Career: the selected task force and the one or two nearest of ours in its sector form a task group, your post.", FormTaskGroup, target: true),
                // ((Rework M1b) Promotion and relief, to test them without a war's worth of medals or losses.)
                Row("Give 50 promotion points", "Career: 50 promotion points without an award (testing only). At the next rank's threshold HQ offers you posts at the next step (unpause).",
                    () => Say(Promotions.TestGivePoints(_sim.State, 50))),
                Row("Promote me now", "Career: the points the next rank needs given (testing only): HQ's offer of posts comes up at the next step (unpause).", () =>
                {
                    if (!Career.On(_sim.State) || !(Awards.Next(_sim.State) is var (_, need)))
                    {
                        Say("Career only, below the top of the ladder.");
                        return;
                    }
                    // ((1.0.1 package 5) To the next offer's real figure (Promotions.NeedNow), a declined one's too.)
                    Say(Promotions.TestGivePoints(_sim.State, Math.Max(0, Promotions.NeedNow(_sim.State, need) - Promotions.Points(_sim.State))));
                }),
                Row("Sink my flagship", "Career: your flagship goes down (testing only; no battle). At the next step (unpause) a Captain or a task group's commander is relieved; from a sector up a new flagship is chosen.",
                    () => Say(Promotions.TestSinkFlagship(_sim.State)), destructive: true, small: "a Captain is relieved"),
                Row("Relieve me now", "Career: relieved of command at once (testing only): one rank down, another post, HQ's paper.", () =>
                {
                    CareerPaper paper = Career.On(_sim.State) ? Promotions.Relieve(_sim.State, _sim.Catalog, "Relieved for testing (the test menu).") : null;
                    Say(paper == null ? "Career only." : $"Relieved: {Promotions.RankName(_sim.State, paper.Rank)}, {paper.Offers.FirstOrDefault()?.Name ?? "no post free"}.");
                }, destructive: true),
                Row("Back to Theatre Commander", "The campaign becomes a Theatre Commander one again (testing only): the whole theatre yours, the post dropped.", () =>
                {
                    _sim.State.Mode = CampaignMode.TheatreCommander;
                    if (_sim.State.Command != null)
                        _sim.State.Command.PlayerNodeId = 0;
                    _sim.State.Command?.Sync(_sim.State);
                    Say("Theatre Commander: the whole theatre is yours.");
                }),
                Fold("Renown", "Renown for the catalogue's tiers (Theatre Commander's rank).", choices: new[]
                {
                    Choice("+250 renown", "+250 renown", "Adds 250 renown: promotion comes at the next step.", () => Renown(250)),
                    Choice("Top rank", "Top rank", "Renown up to the highest rank: every class and loadout unlocked.", () =>
                    {
                        List<RankDefinition> ranks = _sim.Shipyards.RanksOf(_side);
                        _sim.State.Renown[_side] = Math.Max(_sim.State.RenownOf(_side), ranks.Last().renown);
                        Say($"Renown {_sim.State.RenownOf(_side):N0}: {ranks.Last().name} at the next step.");
                    }),
                }),
            };
            // ((Rework M1c) Each of the campaign's Career starts, for each of its nations, taken with the cheapest valid pick: one row,
            // the starts as its choices.)
            List<ExerciseChoice> starts = StartChoices().ToList();
            if (starts.Count > 0)
                career.Add(Fold("Start", "Career: take one of the campaign's starts as its nation's commander, with the cheapest valid pick (the campaign becomes a Career one first if it isn't). Testing only: taken again, another group is added.",
                    choices: starts.ToArray()));

            // ---- War will ----
            // ((Rework D1: dev panel rows to test things quickly) The war will, new rules (Sim/WarWill): each moves it as
            // any change would, told the same; under the classic rules, said so and nothing done. (Rework D2) The talks.)
            _group = ExerciseControl.Groups[1];
            // ((1.0.1) The figures in the rows' words are this save's own (WarWill.Scale, PressureAt, TalksAt): a campaign begun before
            // 1.0.1, the tutorial and other modders' campaigns have marks of their own, and one above a mark is what the row sets.)
            string Will(double v) => v.ToString("0.#", System.Globalization.CultureInfo.InvariantCulture);
            double top = WarWill.Scale(sim.State), pressure = WarWill.PressureAt(sim.State), talks = WarWill.TalksAt(sim.State);
            var warWill = new List<ExerciseRow>
            {
                Fold("Our war will", $"Our side's war will 10 down or up ({Will(top)} at most).", choices: new[]
                {
                    Choice("Our war will -10", "-10", "Takes 10 off our side's war will.", () => WarWillCheat(() => WarWill.TestShift(_sim.State, _side, -10))),
                    Choice("Our war will +10", "+10", $"Adds 10 to our side's war will ({Will(top)} at most).", () => WarWillCheat(() => WarWill.TestShift(_sim.State, _side, 10))),
                }),
                Row("Enemy war will -10", "Takes 10 off the enemy's war will.", () => WarWillCheat(() =>
                {
                    foreach (string enemy in Enemies)
                        WarWill.TestShift(_sim.State, enemy, -10);
                })),
                // ((F9) Pressure at 100 now, an older save's at 50: one above it, whichever.) ((1.0.1) The save's marks: WarWill.PressureAt, TalksAt.)
                Row("Both just above pressure", $"Sets both sides' war will to {Will(pressure + 1)}, one above this campaign's pressure mark ({Will(pressure)}).", () => WarWillCheat(() =>
                {
                    foreach (SideDefinition side in _sim.State.Definition.sides)
                        WarWill.TestSet(_sim.State, side.id, WarWill.PressureAt(_sim.State) + 1);
                })),
                Fold("Just above talks", $"A side's war will to {Will(talks + 1)}, one above this campaign's talks mark ({Will(talks)}).", choices: new[]
                {
                    Choice("Ours just above", "ours just above", "Sets our side's war will to one above talks.", () => WarWillCheat(() => WarWill.TestSet(_sim.State, _side, WarWill.TalksAt(_sim.State) + 1))),
                    Choice("Enemy's just above", "enemy's just above", "Sets the enemy's war will to one above talks.", () => WarWillCheat(() =>
                    {
                        foreach (string enemy in Enemies)
                            WarWill.TestSet(_sim.State, enemy, WarWill.TalksAt(_sim.State) + 1);
                    })),
                }),
                Row("+3 days of weariness", "Both sides lose three days of war weariness at once (2 a day, half as much again for a side 15 behind, a gap at the start not counted).",
                    () => WarWillCheat(() => WarWill.TestWeariness(_sim.State, 3))),
                Fold("Talks", "Talks opened: we may offer terms, or the enemy offers terms (its paper at the next step).", choices: new[]
                {
                    Choice("Talks now", "talks now", "Our war will to 40, the enemy's to 25: talks open, and we may offer terms (the staff's paper at the next step).",
                        () => WarWillCheat(() => WarEnding.TestTalks(_sim.State, 40, 25))),
                    Choice("Enemy offers terms now", "enemy offers terms", "Ours to 25, the enemy's to 40: the enemy offers terms at the next step.",
                        () => WarWillCheat(() => WarEnding.TestTalks(_sim.State, 25, 40))),
                }),
                Row("Offer terms", "We offer terms now, if talks allow it (ours ahead by 10 or more, a war will at 25 or below): a marginal victory.", () =>
                {
                    string refused = WarWill.On(_sim.State) ? WarEnding.OfferTerms(_sim.State) : null;
                    Say(refused ?? WarWill.Summary(_sim.State));
                }),
                Row("Armistice now", "Both to 25: an armistice is proposed at the next step.", () => WarWillCheat(() => WarEnding.TestTalks(_sim.State, 25, 25)),
                    destructive: true, small: "ends the war"),
                Row("Collapse the enemy", "The enemy's war will to 0: our decisive victory at once.", () => WarWillCheat(() =>
                {
                    foreach (string enemy in Enemies)
                        WarWill.TestSet(_sim.State, enemy, 0);
                }), destructive: true, small: "ends the war"),
            };

            // ---- Time and events ----
            _group = ExerciseControl.Groups[2];
            var events = new List<ExerciseRow>
            {
                Fold("Advance", "Runs the campaign on at once (stops at a contact).", choices: new[]
                {
                    Choice("+6 hours", "+6 h", "Runs the campaign 6 hours on at once (stops at a contact).", () => Skip(6)),
                    Choice("+1 day", "+1 day", "Runs the campaign a day on at once (stops at a contact).", () => Skip(24)),
                }),
                Row("Admiralty operation now", "The Admiralty proposes an operation at the next step (if none is offered or under way).", () =>
                {
                    _sim.State.NextOperation = _sim.State.Now;
                    Say("The Admiralty will propose an operation at the next step, if none is offered or under way.");
                }),
                Row("Admiralty intelligence now", "The Admiralty may act on the next enemy move it learns of at once (still by chance, two orders at most).", () =>
                {
                    _sim.State.NextAdmiraltyOrder = _sim.State.Now;
                    Say("The Admiralty will act on the next enemy move it learns of.");
                }),
                Row("Enemy landing now", "The enemy mounts a naval assault at its next planning round, whatever the date, if its landing ships in a port carry the battalions (6) and an enemy port is in reach.", () =>
                {
                    foreach (string enemy in Enemies)
                    {
                        Core.AI.SideAiState ai = _sim.AI.Memory(enemy);
                        ai.InvadeNow = true;
                        ai.NextPlan = _sim.State.Now;
                    }
                    Say("The enemy plans a naval assault now (a message follows if it finds one to mount).");
                }, small: "the old kind; kept for the opening landings"),
                Row("Enemy plans now", "The enemy AI plans at the next step instead of on the hour.", () =>
                {
                    foreach (string enemy in Enemies)
                        _sim.AI.Memory(enemy).NextPlan = _sim.State.Now;
                    Say("The enemy plans at the next step.");
                }),
                Row("Airlift now", "The enemy's transports plan their airlifts at the next step (only when the campaign has enemyAirlifts) (to High-priority bases short of munitions or troops).", () =>
                {
                    _sim.State.AirliftPlannedAt = default;
                    Say("Airlifts are planned at the next step.");
                }),
            };

            // ---- Forces and bases ----
            _group = ExerciseControl.Groups[3];
            var forces = new List<ExerciseRow>
            {
                Fold("Points", "Points for the shipyard, convoys and airlifts.", choices: new[]
                {
                    Choice("+1,000 points", "+1,000 ours", "Adds 1,000 points to our side.", () => Points(_side, 1000)),
                    Choice("+1,000 enemy points", "+1,000 enemy", "Adds 1,000 points to the enemy (they pay for its lane escorts and tonnage only: it orders no ships or aircraft).", () =>
                    {
                        foreach (string enemy in Enemies)
                            Points(enemy, 1000);
                    }),
                }),
                Row("Finish all orders", "Every ship and aircraft on order is ready now and joins at its yard.", () =>
                {
                    List<BuildOrder> orders = _sim.State.BuildOrders.Where(o => o.SideId == _side).ToList();
                    foreach (BuildOrder order in orders)
                        order.Started = _sim.State.Now.AddDays(-order.Days - 1);
                    _sim.Shipyards.Update();
                    Say($"{orders.Count} order{(orders.Count == 1 ? "" : "s")} delivered.");
                }),
                Row("Refit the fleet", "Every ship of ours refuelled and rearmed where it is.", () =>
                {
                    int n = 0;
                    foreach (Hull ship in _sim.State.TaskForces.Where(t => t.SideId == _side).SelectMany(t => t.Ships))
                    {
                        Logistics.Fill(ship, _sim.Catalog.Ship(ship.UnitIni));
                        n++;
                    }
                    Say($"{n} ships refitted.");
                }),
                Row("All aircraft ready", "Every airframe of ours out of maintenance, ready to arm.", () =>
                {
                    int n = 0;
                    foreach (Airframe a in _sim.State.Squadrons.Where(s => s.SideId == _side).SelectMany(s => s.Airframes).Where(a => a.Status == AirframeStatus.Maintenance))
                    {
                        a.Status = AirframeStatus.Ready;
                        n++;
                    }
                    Say($"{n} aircraft ready.");
                }),
                Row("Fill our bases", "Every base of ours holds all it should (fuel and weapons).", () => Stocks(1)),
                Row("Our bases to 20 %", "Every base of ours (depots too) down to a fifth of what it should hold: convoys sail.", () => Stocks(0.2), destructive: true),
                // ((Rework P2/P3, F7) The game master's rows, on the enemy group or base selected on the map, by Core's rules
                // (Sim/ExerciseControl.GameMaster): add a group through the cast's test or past it, remove one quietly, a peak now, the difficulty,
                // the readout.)
                Toggle("New enemy groups at sea", "On: the two rows below put the group at sea, 100 nm off the selected enemy port (the first of eight points there that passes the test). Off (the default): in port there.",
                    () => _enemyAtSea, () =>
                    {
                        _enemyAtSea = !_enemyAtSea;
                        Say(_enemyAtSea ? "New enemy groups arrive at sea, 100 nm off the selected port." : "New enemy groups arrive in the selected port.");
                    }),
                Fold("Add an enemy group", "Select an enemy port first: a group of that kind arrives there (in port, or at sea with the row above) as the game master brings one, if the cast's test lets it (nothing of yours near, unseen, not looked at in 12 h); else it says why.",
                    target: true, choices: EnemyKindChoices(false)),
                Fold("Add an enemy group, untested", "As the row above, but placed whatever the cast's test says (testing only); what the test would have said is told.",
                    target: true, choices: EnemyKindChoices(true)),
                Row("Remove the selected enemy group", "The selected enemy task force leaves quietly, as the game master takes one off (nothing paid, logged or told), if nothing of yours holds it and it is idle; else it says why. Under the fog a group you can select is one you hold a contact on: turn the fog off to pick an unseen one.",
                    () => Say(ExerciseControl.RemoveEnemyGroup(_sim.State, _sim.AI, _selected().Mover)), target: true, destructive: true),
                Row("Enemy peak now", "The enemy's peak starts now for 24 h in the sea region of the selected group or base (its factor by the difficulty), the one planned before dropped; the enemy plans at the next step.",
                    () => Say(ExerciseControl.PlanPeakNow(_sim.State, _sim.AI, SelectedPlace())), target: true),
                Fold("Difficulty", "The game master's difficulty (fixed at the start in a real game; testing only): its everyday share, peaks and Back.", choices: new[]
                {
                    DifficultyChoice(Difficulty.Easy), DifficultyChoice(Difficulty.Normal), DifficultyChoice(Difficulty.Hard),
                }),
                Row("Game master readout", "The enemy's game master now, in the log: per sea region where you are at sea, your strength (ours), what it has sent (committed), the day's share and the top; the next peak; its open landings and the warnings made and held back; the arrivals due.",
                    () => Say(ExerciseControl.GameMasterReadout(_sim.State, _sim.AI))),
                // ((Rework P6, B9) The game master's landing on a base of ours, through its own path (Sim/ExerciseControl.GameMaster: EnemyLandingOn).)
                // ((Rework P7, package G) Its sub line and its chips "warned" / "unwarned"; the force sails 4 hours after it is made.)
                Fold("Enemy landing on the selected base", "Select a port or island airfield of yours first: the enemy's landing force (twice its garrison, its escorts) is made whole in its nearest port that passes the cast's test (nothing of yours within 300 nm, unseen) and sails 4 hours later; at your port it fights the battle ashore. Warned: a landing warning at the next report hour, as it is made ready. Unwarned: nothing until it is within 12 hours of your port, then landing imminent. Else it says why.",
                    target: true, choices: EnemyLandingChoices(false), small: "a big landing by the new rules: the force is made in its port and sails 4 hours later"),
                Fold("Enemy landing on the selected base, untested", "As the row above, but from its nearest port whatever the cast's test says (testing only); what the test would have said is told.",
                    target: true, choices: EnemyLandingChoices(true)),
                // ((Rework P8, package H) The tutorial's hold lifted (Sim/ExerciseControl.GameMaster: LiftHold): its only switch.)
                Row("Lift the enemy's hold", "Tutorial only. The enemy, held since the start (it attacks nothing and still defends, its land fronts wait), is let go: the fronts it held open now with their surprise and the game master takes over at the next step, on Easy. Elsewhere it says why not.",
                    () => Say(ExerciseControl.LiftHold(_sim.State, _sim.Fronts))),
                // ((Rework G8) A SEAL insertion through the tutorial's own entry (Admiralty.RaiseInsertion): no tie, no 7-day gap; one open at a time still.)
                Row("SEAL insertion now", "Select an enemy base first: the nearest group of submarines alone of yours (no missile boat) gets a SEAL insertion order off it, offered at once (testing: no tie, no 7-day gap; one open at a time still). Its ring is worked out now if it never was. Else it says why.",
                    () => Say(SealNow()), target: true),
            };

            // ---- Commanders ----
            // ((Rework F5) Each as the game does it (the presets, Commanders.Add, Relieve, Lose), on the unit selected on the map.)
            _group = ExerciseControl.Groups[4];
            var commanders = new List<ExerciseRow>
            {
                Fold("Every command", "Every commander runs what is under them, or everything under your direct control.", choices: new[]
                {
                    Choice("Release all", "Release all", "Every commander runs what is under them (the Release everything preset; groups held by a direct order stay yours).", () =>
                    {
                        string text = CommandPresets.Apply(_sim.State, CommandPreset.ReleaseEverything);
                        _sim.State.Command?.Sync(_sim.State);
                        Say(text ?? "No command tree.");
                    }),
                    Choice("Take back all", "Take back all", "Everything under your direct control (the All direct control preset).", () =>
                    {
                        string text = CommandPresets.Apply(_sim.State, CommandPreset.AllDirect);
                        _sim.State.Command?.Sync(_sim.State);
                        Say(text ?? "No command tree.");
                    }),
                }),
                Row("+5 XP to the selected unit's commander", "Select one of our task forces or bases on the map first: its commander gains 5 points (their sector's and fleet's half).", () =>
                {
                    CommandNode node = SelectedNode();
                    if (!(Commanders.PersonOf(_sim.State, node) is CommanderPerson person))
                    {
                        Say(node == null ? "Select one of our task forces or bases on the map first." : $"{node.Commander} has no commander now.");
                        return;
                    }
                    Commanders.Gain(_sim.State, node, 5);
                    Say($"{Commanders.Title(_sim.State, person)}: {person.Xp:0.#} points ({Commanders.Grade(person.Xp)}).");
                }, target: true),
                Row("Open a vacancy", "Relieves the selected unit's commander at once (no confirmation): its three candidates are offered.", () =>
                {
                    CommandNode node = SelectedNode();
                    Say(node == null ? "Select one of our task forces or bases on the map first."
                        : Commanders.Relieve(_sim.State, node) ?? $"{node.Commander}'s post is open: pick its commander in its commander block or the Commanders tab.");
                }, target: true, destructive: true),
                Row("Sink the selected group's flagship", "The selected task force's flagship goes down, its commander lost with her (a notice, three candidates).", () =>
                    Say(Commanders.TestSinkFlagship(_sim.State, _selected().Mover as TaskForce is TaskForce g && _sim.State.IsPlayerSide(g.SideId) ? g : null)), target: true, destructive: true),
                Row("Fill the reserve with 3", "Three commanders drawn into the reserve pool (Green or Seasoned).", () => Say(Commanders.TestFillReserve(_sim.State))),
            };

            // ---- Map and performance ----
            _group = ExerciseControl.Groups[5];
            var map = new List<ExerciseRow>
            {
                // ((Rework P1) Our side's fog: the enemy's plan reads the truth either way, unless the row below turns its knowledge off; off, everyone
                // sees everything, as before.)
                Toggle("Fog of war", "Our side's fog: shows every enemy group as it is (off), or only what our sensors see (on). The enemy's plan reads the truth either way (the next row).", () => _sim.State.Definition.fogOfWar, () =>
                {
                    _sim.State.Definition.fogOfWar = !_sim.State.Definition.fogOfWar;
                    Say($"Fog of war {(_sim.State.Definition.fogOfWar ? "on" : "off")}.");
                }),
                // ((Rework P1: a second row turns the enemy's knowledge off, for testing) On by default, for this session (never saved).)
                Toggle("Enemy knowledge", "On (the default): the enemy's plan reads the truth, every group of ours where it really is. Off: it plans from its contacts only, as before P1. For testing; not saved.",
                    () => ExerciseControl.EnemyKnows(_sim.State), () => Say(ExerciseControl.FlipEnemyKnowledge(_sim.State))),
                // (Atlantic 1972: a tool in the cheat menu to inspect the enemy forces and ports.)
                Toggle("Inspect enemy bases", "On: double-click an enemy base for everything at it, past the fog (ships and their tasks, aircraft, land units, stocks).", inspected, () =>
                {
                    inspectorOn = toggleInspector();
                    Say(inspectorOn ? "Inspect enemy bases on: double-click an enemy base." : "Inspect enemy bases off.");
                }),
                // ((0.25.1 TEST G7) The civil airways on the map (Map/AirwayLayer), for this session; nothing in the campaign changed.)
                Toggle("Airways", "On: the campaign's civil airways on the map, each with its name, a faint band 30 nm either side where airliners fly, and a fainter one 180 nm either side: a battle centred within it gets some airliners. For testing; nothing in the campaign changes.",
                    () => Map.AirwayLayer.Shown, () =>
                    {
                        Map.AirwayLayer.Shown = !Map.AirwayLayer.Shown;
                        Say($"Airways {(Map.AirwayLayer.Shown ? "shown" : "hidden")} on the map.");
                    }),
                // ((Globe map, package 5)The globe's renders skipped while it is still (Map/GlobeIdle), off to compare.)
                Toggle("Globe idle", "On (the default): the globe is not drawn again while the clock is paused and nothing on it changes, nor under the Guide. Off: drawn every frame, as before. Compare the \"Globe idle\" lines in the log (frames rendered and skipped).",
                    () => Map.GlobeIdle.Skipping, () =>
                    {
                        Map.GlobeIdle.Skipping = !Map.GlobeIdle.Skipping;
                        Say($"Globe idle {(Map.GlobeIdle.Skipping ? "on: the still globe is not drawn again" : "off: the globe drawn every frame")}; read the \"Globe idle\" lines in the log.");
                    }),
                // ((C1) The memory census (Game/Session/MemoryCensus), off by default in every build;
                // on for this session, never saved.)
                Toggle("Memory census", "On: at every map load from now on (back from a battle, or a save loaded) the unused assets are unloaded once more and every Unity object is counted into the log's \"Memory census\" lines. Off (the default): neither. A crash right after the log's \"counting every Unity object now\" line is the census's. For testing; not saved.",
                    () => Game.Session.MemoryCensus.On, () =>
                    {
                        Game.Session.MemoryCensus.On = !Game.Session.MemoryCensus.On;
                        Say($"Memory census {(Game.Session.MemoryCensus.On ? "on: counted at the next map load (back from a battle, or a save loaded)" : "off")}.");
                    }),
                // ((Rework H4, K2, K3) Each layer hidden for this session, to see what it costs in the "Map perf" lines; orange while hidden.)
                Fold("Perf: hide layers", "Hides a layer of the map for this session, to see what it costs in the log's \"Map perf\" lines (orange while hidden). Nothing in the campaign changes.", choices: new[]
                {
                    // ((Globe map, package 5)Each chip hides its own drawings on the globe.)
                    Hide("lanes", "the sea lanes", () => Map.MapPerf.HideLanes, v => Map.MapPerf.HideLanes = v),
                    Hide("names", "the seas' and countries' names", () => Map.MapPerf.HideNames, v => Map.MapPerf.HideNames = v),
                    Hide("weather", "the weather overlay (shown while the Weather window is open)", () => Map.MapPerf.HideWeather, v => Map.MapPerf.HideWeather = v),
                    Hide("front line", "the land front line (its lines, borders and glow)", () => Map.MapPerf.HideFrontLine, v => Map.MapPerf.HideFrontLine = v),
                    // ((Land unit plates) The plates, at every level, hidden by either chip; (part 2) the corps outlines, only for the
                    // selected or hovered corps.)
                    Hide("divisions", "the land war's unit plates (with the corps chip)", () => Map.MapPerf.HideCounters, v => Map.MapPerf.HideCounters = v),
                    Hide("corps", "the land war's unit plates (with the divisions chip)", () => Map.MapPerf.HideCorps, v => Map.MapPerf.HideCorps = v),
                    Hide("corps brackets", "the corps outline and tab of the selected or hovered corps", () => Map.MapPerf.HideBrackets, v => Map.MapPerf.HideBrackets = v),
                    Hide("rail", "the land war's rail network (tracks, nodes, spurs)", () => Map.MapPerf.HideRail, v => Map.MapPerf.HideRail = v),
                    Hide("key cities", "the key cities' dots and names", () => Map.MapPerf.HideCities, v => Map.MapPerf.HideCities = v),
                    Hide("borders", "the country borders", () => Map.MapPerf.HideBorders, v => Map.MapPerf.HideBorders = v),
                    Hide("land tint", "the land war's tint by side (its texture let go; the Options switch stays as it is)", () => Map.MapPerf.HideLandTint, v => Map.MapPerf.HideLandTint = v),
                }),
                // ((Campaign editor on the globe) The game serves the editor's page to the browser; the
                // player-facing button in the Campaign menu comes later.)
                Row("Campaign editor", "Starts the campaign editor inside the game (if it isn't running) and opens it in your browser, on 127.0.0.1 only. The mod's campaigns are read-only there: save your own copy, which then shows in the Campaign menu.", () =>
                {
                    string address = Game.Editor.EditorServer.Start(out string failure);
                    if (address == null)
                    {
                        Say($"The campaign editor couldn't start: {failure}");
                        return;
                    }
                    UnityEngine.Application.OpenURL(address);
                    Say($"The campaign editor is at {address} (opened in your browser).");
                }),
            };

            Groups = new List<ExerciseGroup>
            {
                Card(ExerciseControl.Groups[0], career), Card(ExerciseControl.Groups[1], warWill), Card(ExerciseControl.Groups[2], events),
                Card(ExerciseControl.Groups[3], forces), Card(ExerciseControl.Groups[4], commanders), Card(ExerciseControl.Groups[5], map),
            };
            // ((M1f-3b) Three columns: Career over Forces and bases, War will over Commanders, Time and events
            // over Map and performance.)
            Columns = Enumerable.Range(0, 3).Select(c => Groups.Where((g, i) => i % 3 == c).ToList()).ToList();
            ClearSearchCommand = Command("Clear the test search", () => Query = "");
            foreach (ExerciseRow row in Groups.SelectMany(g => g.Rows))
                _pinnable[row.PinId] = row.PinChip;
            // ((M1f-3b) Pins this campaign doesn't have (another campaign's starts) are only hidden here, kept in the options.)
            Filter();
            Pins();
            Refresh();
        }

        // ---- Making the rows ----

        private ExerciseRow Row(string label, string detail, Action action, bool target = false, bool destructive = false, string small = null)
        {
            var row = new ExerciseRow { Group = _group, Label = label, Detail = detail, Run = action, Target = target, Destructive = destructive, Small = small };
            ExerciseChoice act = Action(label, label, detail, action, destructive);
            row.PinId = act.Id;
            row.PinChip = act;
            row.RunCommand = act.Command;
            row.PinCommand = Command($"Pin {label}", () => Pin(row));
            return row;
        }

        // A folded row: its choices as chips; pinned, one chip that brings the row up (the search set to its name), however many choices it has.
        private ExerciseRow Fold(string label, string detail, bool target = false, ExerciseChoice[] choices = null, string small = null)
        {
            var row = new ExerciseRow { Group = _group, Label = label, Detail = detail, Target = target, Small = small, Choices = (choices ?? new ExerciseChoice[0]).ToList() };
            row.PinId = ExerciseControl.Id(_group, "row: " + label);
            row.PinChip = new ExerciseChoice
            {
                Id = row.PinId, Label = label, Detail = $"{detail} Show: this row and its {row.Choices.Count} choices.", Verb = "Show",
                Command = Command($"Show {label}", () => Query = label),
            };
            row.PinCommand = Command($"Pin {label}", () => Pin(row));
            return row;
        }

        private ExerciseRow Toggle(string label, string detail, Func<bool> isOn, Action toggle)
        {
            ExerciseChoice act = Action(label, label, detail, toggle, false);
            act.IsOn = isOn;
            act.Verb = "Switch";
            var row = new ExerciseRow { Group = _group, Label = label, Detail = detail, Run = toggle, IsOn = isOn, RunCommand = act.Command, PinId = act.Id, PinChip = act };
            row.PinCommand = Command($"Pin {label}", () => Pin(row));
            return row;
        }

        // A folded row's choice: `name` its full name (the log's, the pinned chip's), `chip` its short one on the row.
        private ExerciseChoice Choice(string name, string chip, string detail, Action action)
        {
            ExerciseChoice act = Action(name, name, detail, action, false);
            return new ExerciseChoice { Id = act.Id, Label = chip, Detail = detail, Command = act.Command };
        }

        private ExerciseChoice Hide(string what, string detail, Func<bool> hidden, Action<bool> set)
        {
            ExerciseChoice act = Action($"Perf: hide {what}", $"Perf: hide {what}", $"Hides {detail} for this session, to see what it costs in the log's \"Map perf\" lines.", () =>
            {
                set(!hidden());
                Say($"{Capital(what)} {(hidden() ? "hidden" : "shown")}: zoom the map and read the \"Map perf\" lines in the log.");
            }, false);
            act.IsOn = hidden;
            return new ExerciseChoice { Id = act.Id, Label = what, Detail = act.Detail, Command = act.Command, IsOn = hidden };
        }

        // A test that can be run: its id in its group, its run (logged with its result), kept for the pinned list.
        private ExerciseChoice Action(string name, string label, string detail, Action action, bool destructive)
        {
            string id = ExerciseControl.Id(_group, name);
            var act = new ExerciseChoice { Id = id, Label = label, Detail = detail };
            act.Command = Command($"Cheat {name}", () =>
            {
                Message = null;
                _logAs = null;
                action();
                string result = Message ?? "done";
                string what = _logAs ?? name;
                Plugin.Log.LogInfo($"Test menu: {what}. {result}");
                ExerciseControl.Log(_log, new ExerciseControl.LogLine { At = _sim.State.Now, What = what, Result = result, Warn = destructive });
                Logged();
                Refresh();
            });
            _actions[id] = act;
            return act;
        }

        private static ExerciseGroup Card(string title, List<ExerciseRow> rows) => new ExerciseGroup { Title = title, Rows = rows };

        private static string Capital(string s) => string.IsNullOrEmpty(s) ? s : char.ToUpperInvariant(s[0]) + s.Substring(1);

        // ((Rework M1c) "Start: Luzon Strait (US)": the start taken (Sim/CareerStarts.Apply) with its default pick, the campaign switched to Career
        // first if it isn't. Testing only: taken again, another task force is added.)
        private IEnumerable<ExerciseChoice> StartChoices()
        {
            CampaignDefinition definition = _sim.State.Definition;
            foreach (CareerStartDefinition start in CareerStarts.For(definition))
                foreach (string nation in start.nations.Where(n => CareerStarts.SideOf(definition, n)?.id == _side))
                {
                    string kind = start.kind == CareerStartKind.Air ? "air base" : start.kind == CareerStartKind.Sub ? "submarine" : "task force";
                    yield return Choice($"Start: {start.name} ({nation})", $"{start.name} ({nation})",
                        $"Career: take this {start.difficulty?.ToString().ToLowerInvariant()} {kind} start as {nation}'s commander, with the cheapest valid pick "
                        + "(the campaign becomes a Career one first if it isn't). Testing only: taken again, another group is added.", () =>
                        {
                            if (!Career.On(_sim.State))
                            {
                                _sim.State.Mode = CampaignMode.Career;
                                _sim.State.Command?.Sync(_sim.State);
                            }
                            CareerStarts.Pick pick = CareerStarts.DefaultPick(definition, _sim.Catalog, start, nation, _sim.State);
                            if (pick == null)
                            {
                                Say($"{start.name}: {nation} has no valid pick within {CareerStarts.Budget(definition)} points.");
                                return;
                            }
                            string refused = CareerStarts.Apply(_sim, start, nation, pick);
                            Say(refused ?? $"Career start {start.name} ({nation}, {CareerStarts.CostOf(definition, _sim.Catalog, start, nation, pick)} of {CareerStarts.Budget(definition)} points): "
                                           + $"you command {Career.PostName(_sim.State, Career.PlayerNode(_sim.State))}.");
                        });
                }
        }

        // ---- The search ----

        public List<ExerciseGroup> Groups { get; }
        public List<List<ExerciseGroup>> Columns { get; }
        private string _query = "";
        public string Query
        {
            get => _query;
            set
            {
                if (!Set(ref _query, value ?? ""))
                    return;
                Filter();
                OnChanged(nameof(HintVisibility));
                OnChanged(nameof(NothingVisibility));
            }
        }
        public Visibility HintVisibility => _query.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        public ICommand ClearSearchCommand { get; }
        private int _shown;
        public Visibility NothingVisibility => _shown == 0 ? Visibility.Visible : Visibility.Collapsed;

        // Every row by the search (ExerciseControl.Matches); a card with none hidden, its count the rows left.
        private void Filter()
        {
            _shown = 0;
            foreach (ExerciseGroup group in Groups)
            {
                int n = 0;
                foreach (ExerciseRow row in group.Rows)
                {
                    bool match = ExerciseControl.Matches(_query, row.Texts);
                    row.Visibility = match ? Visibility.Visible : Visibility.Collapsed;
                    if (match)
                        n++;
                }
                group.Count = $"{n}";
                group.Visibility = n > 0 ? Visibility.Visible : Visibility.Collapsed;
                _shown += n;
            }
        }

        // ---- The pinned favourites (kept per player, in the options) ----

        public ObservableCollection<ExerciseChoice> Pinned { get; } = new ObservableCollection<ExerciseChoice>();
        public Visibility NoPinsVisibility => Pinned.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

        private void Pin(ExerciseRow row)
        {
            ExerciseControl.TogglePins(Game.Session.ModOptions.Current.PinnedExercises, new[] { row.PinId });
            Game.Session.ModOptions.Current.Save();
            Pins();
        }

        private void Pins()
        {
            List<string> pins = Game.Session.ModOptions.Current.PinnedExercises;
            Pinned.Clear();
            foreach (string id in ExerciseControl.Known(pins, _pinnable.Keys))
                Pinned.Add(_pinnable[id]);
            foreach (ExerciseRow row in Groups.SelectMany(g => g.Rows))
                row.Pinned = pins.Contains(row.PinId);
            OnChanged(nameof(NoPinsVisibility));
        }

        // ---- The exercise log ----

        public ObservableCollection<ExerciseLogLine> Log { get; } = new ObservableCollection<ExerciseLogLine>();
        public Visibility NoLogVisibility => Log.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

        private void Logged()
        {
            Log.Clear();
            foreach (ExerciseControl.LogLine line in _log)
                Log.Add(new ExerciseLogLine
                {
                    When = TimeText.At(line.At), What = line.What, Result = line.Result,
                    Mark = line.Warn ? Bang : Tick, MarkInk = line.Warn ? Amber : Green,
                });
            OnChanged(nameof(NoLogVisibility));
        }

        // ---- The target bar and the state ----

        private string _target, _mode, _rank, _ourWill, _theirWill, _day;
        public string Target { get => _target; private set => Set(ref _target, value); }
        public string Mode { get => _mode; private set => Set(ref _mode, value); }
        public string Rank { get => _rank; private set => Set(ref _rank, value); }
        public string OurWill { get => _ourWill; private set => Set(ref _ourWill, value); }
        public string TheirWill { get => _theirWill; private set => Set(ref _theirWill, value); }
        public string Day { get => _day; private set => Set(ref _day, value); }

        // ((Rework G8) The SEAL insertion row: off the enemy base selected on the map, for the nearest boat group of ours.)
        private string SealNow()
        {
            BaseDefinition b = _selected().Base;
            if (b == null)
                return "Select an enemy base on the map first.";
            var (order, refused) = _sim.Admiralty.RaiseInsertion(0, b.id);
            return refused ?? $"Offered: {order.Title} (Admiralty panel). Its target: {order.SiteName ?? "none"}.";
        }

        // The unit selected on the map, as the rows marked with the target see it.
        private string TargetText()
        {
            var (mover, b) = _selected();
            CampaignState state = _sim.State;
            CommandNode node = SelectedNode();
            string who = node == null ? null
                : state.Command.PlayerNode == node ? "commanded by you"
                : Commanders.PersonOf(state, node) is CommanderPerson p ? $"commanded by {Commanders.Title(state, p)}"
                : state.Command.Automatic(node) ? "its post vacant" : "under your direct control";
            string sector = node == null ? null : state.Command.SectorOf(node)?.Commander;
            if (mover is TaskForce group && state.IsPlayerSide(group.SideId))
                return string.Join(" · ", new[] { group.Name, $"{group.Ships.Count} ship{(group.Ships.Count == 1 ? "" : "s")}", sector == null ? null : $"{sector} sector", who }.Where(s => s != null));
            if (b != null && state.IsPlayerSide(state.OwnerOf(b.id)))
                return string.Join(" · ", new[] { b.name, sector == null ? null : $"{sector} sector", who }.Where(s => s != null));
            // ((Rework P2/P3) An enemy group or base, for the game master's rows: its side and sea region.)
            if (mover is TaskForce enemy)
                return $"{enemy.Name} · enemy ({enemy.SideId}) · {enemy.Ships.Count} ship{(enemy.Ships.Count == 1 ? "" : "s")} · {ExerciseControl.RegionName(state, Core.AI.Rhythm.RegionKey(state, enemy.Position))}";
            if (b != null && state.OwnerOf(b.id) is string owner)
                return $"{b.name} · enemy ({owner}) {(b.kind == BaseKind.AirBase ? "airfield" : "port")} · {ExerciseControl.RegionName(state, Core.AI.Rhythm.RegionKey(state, state.Position(b)))}";
            return "Nothing of ours selected: select one of our task forces or bases on the map for the rows marked with the target";
        }

        public ICommand CloseCommand { get; }

        // ((M1f-3b) The view's size held to the host: at a larger interface scale on a small screen it shrinks rather than scrolling
        // both ways (its cards scroll within it).)
        public const double ViewMostWidth = 1480, ViewMostHeight = 860;
        private double _viewWidth = ViewMostWidth, _viewHeight = ViewMostHeight;
        public double ViewWidth { get => _viewWidth; private set => Set(ref _viewWidth, value); }
        public double ViewHeight { get => _viewHeight; private set => Set(ref _viewHeight, value); }

        // (Each test's result, for the log.)
        private string _message;
        public string Message { get => _message; private set => Set(ref _message, value); }

        public override void Refresh()
        {
            CampaignState state = _sim.State;
            Target = TargetText();
            Mode = Career.On(state) ? "Career" : "Theatre Commander";
            Rank = PlayerCommander.RankName(state);
            string enemy = WarEnding.EnemyOf(state, _side);
            OurWill = WarWill.On(state) ? WarWill.Shown(WarWill.Of(state, _side)) : "classic";
            TheirWill = WarWill.On(state) && enemy != null ? WarWill.Shown(WarWill.Of(state, enemy)) : "rules";
            Day = $"{WarPapers.DayOfWar(state, state.Now)} · {TimeText.Clock(state.Now)}";
            ViewWidth = Math.Round(Math.Min(ViewMostWidth, Math.Max(900, (WindowService.HostSize().Width - 24) / UiScale.Factor)));
            ViewHeight = Math.Round(Math.Min(ViewMostHeight, Math.Max(500, WindowService.ContentMaxHeight())));
            foreach (ExerciseRow row in Groups.SelectMany(g => g.Rows))
                row.Update();
            foreach (ExerciseChoice pin in Pinned)
                pin.Update();
        }

        // ---- The tests' helpers (as before) ----

        // ((Rework M1a) The player's post moved to `node` (Career only), said.)
        private void Post(CommandNode node)
        {
            if (!Career.On(_sim.State))
            {
                Say("Switch to Career first.");
                return;
            }
            Say(node == null ? "Select one of our task forces or bases on the map first." : Career.SetPlayerNode(_sim.State, node) ?? $"Career: you command {Career.PostName(_sim.State, node)}.");
        }

        // ((Rework M1a) The selected task force and the one or two nearest of ours in its sector form a task group, his post.)
        private void FormTaskGroup()
        {
            CommandTree tree = _sim.State.Command;
            CommandNode node = SelectedNode();
            if (tree == null || node == null || node.Level != CommandLevel.TaskForce || !Career.On(_sim.State))
            {
                Say("Switch to Career and select one of our task forces first.");
                return;
            }
            TaskForce group = _sim.State.TaskForces.First(t => t.Id == node.MoverId);
            CommandNode sector = tree.SectorOf(node);
            List<int> members = _sim.State.TaskForces.Where(t => t != group && _sim.State.IsPlayerSide(t.SideId) && t.Convoy == null && t.Ships.Count > 0
                                                                  && tree.NodeOf(t.Id) is CommandNode n && tree.SectorOf(n) == sector && n.ParentId == sector?.Id)
                .OrderBy(t => Core.Geo.GeoPoint.DistanceNm(t.Position, group.Position)).Take(Career.TaskGroupMost - 1).Select(t => t.Id).Prepend(group.Id).ToList();
            string refused = tree.FormTaskGroup(_sim.State, members, $"TG {group.Name}", out CommandNode formed);
            Say(refused ?? Career.SetPlayerNode(_sim.State, formed) ?? $"Career: you command {Career.PostName(_sim.State, formed)}, {members.Count} task forces.");
        }

        // ((Rework M1a) The post given by default (Sim/Career.Sync), said.)
        private string CareerPost()
        {
            _sim.State.Command?.Sync(_sim.State);
            CommandNode post = Career.PlayerNode(_sim.State);
            return post != null ? $"Career: you command {Career.PostName(_sim.State, post)}." : "Career: no task force of ours to command.";
        }

        // ((Rework F5) The node of the unit selected on the map: one of our task forces, else one of our bases.)
        private CommandNode SelectedNode()
        {
            var (mover, b) = _selected();
            CommandTree tree = _sim.State.Command;
            if (tree == null)
                return null;
            if (mover is TaskForce group && _sim.State.IsPlayerSide(group.SideId))
                return tree.NodeOf(group.Id);
            return b != null && _sim.State.IsPlayerSide(_sim.State.OwnerOf(b.id)) ? tree.NodeOfBase(b.id) : null;
        }

        // (Rework D1) A war will cheat: done under the new rules, then the new values said; under the classic ones only said.
        private void WarWillCheat(Action change)
        {
            if (WarWill.On(_sim.State))
                change();
            Say(WarWill.Summary(_sim.State));
        }

        private IEnumerable<string> Enemies => _sim.State.Definition.sides.Select(s => s.id).Where(id => id != _side).ToList();

        // ((Rework P2/P3) The game master's rows: where new enemy groups arrive (F7's switch), a kind's chip, a difficulty's chip, the place of the
        // selected group or base.)
        private bool _enemyAtSea;

        private ExerciseChoice[] EnemyKindChoices(bool force) => ExerciseControl.EnemyKinds.Select(kind =>
            Choice($"Add an enemy {ExerciseControl.KindWords(kind)}{(force ? ", untested" : "")}", ExerciseControl.KindWords(kind),
                $"A {ExerciseControl.KindWords(kind)} arrives at the selected enemy port{(force ? ", whatever the cast's test says" : ", if the cast's test lets it")}.",
                () => Say(ExerciseControl.AddEnemyGroup(_sim.State, _sim.AI, _selected().Base, kind, _enemyAtSea, force)))).ToArray();

        // ((Rework P7, package G, view 11) The row's chips "warned" / "unwarned" (the untested twin's as they were); logged as "Enemy landing on
        // {port}" with its result's "warned · 4 battalions, 6 escorts made at ..., sails 21:36Z".)
        private string _logAs;

        private ExerciseChoice[] EnemyLandingChoices(bool force) => new[] { true, false }.Select(warned =>
            Choice($"Enemy landing on the selected base, {(warned ? "warned" : "unwarned")}{(force ? ", untested" : "")}", force ? (warned ? "Warned" : "Unwarned") : (warned ? "warned" : "unwarned"),
                $"The landing on the selected base of yours, {(warned ? "warned: its landing warning when it is made ready" : "unwarned: nothing until it is 12 hours out")}{(force ? ", from its nearest port whatever the cast's test says" : "")}.",
                () =>
                {
                    BaseDefinition b = _selected().Base;
                    if (b != null && _sim.State.IsPlayerSide(_sim.State.OwnerOf(b.id)))
                        _logAs = $"Enemy landing on {b.name}{(force ? ", untested" : "")}";
                    Say(ExerciseControl.EnemyLandingOn(_sim.State, _sim.AI, b, warned, force));
                })).ToArray();

        private ExerciseChoice DifficultyChoice(Difficulty difficulty)
        {
            ExerciseChoice choice = Choice($"Difficulty {difficulty}", difficulty.ToString(), $"The game master at {difficulty} (testing only).",
                () => Say(ExerciseControl.SetDifficulty(_sim.State, difficulty)));
            choice.IsOn = () => _sim.State.Difficulty == difficulty;
            return choice;
        }

        private Core.Geo.GeoPoint? SelectedPlace()
        {
            var (mover, b) = _selected();
            return mover != null ? mover.Position : b != null ? _sim.State.Position(b) : (Core.Geo.GeoPoint?)null;
        }

        private void Say(string text) => Message = text;

        private void Points(string side, int points)
        {
            _sim.State.Points[side] = _sim.State.PointsOf(side) + points;
            Say($"{side}: {_sim.State.PointsOf(side):N0} points.");
        }

        private void Renown(int renown)
        {
            _sim.State.Renown[_side] = _sim.State.RenownOf(_side) + renown;
            Say($"Renown {_sim.State.RenownOf(_side):N0}.");
        }

        // Our bases' stocks to `share` of what each should hold.
        private void Stocks(double share)
        {
            CampaignState state = _sim.State;
            foreach (BaseDefinition b in state.Definition.bases.Where(b => state.OwnerOf(b.id) == _side))
            {
                BaseStock stock = state.StockOf(b.id), target = state.TargetOf(b.id);
                foreach (string ammo in stock.Ammo.Keys.ToList())
                    stock.Ammo[ammo] = 0;
                stock.ShipFuelT = stock.JetFuelT = 0;
                stock.Add(target, share);
            }
            Say($"Our bases at {share:P0} of their stocks.");
        }

        // The campaign `hours` on, in short steps, stopping at a contact, at two groups met to merge (0.20), or with the
        // clock held (0.21: the split panel): the clock stands still for each, so the loop would never end.
        private void Skip(double hours)
        {
            DateTime until = _sim.State.Now.AddHours(hours);
            while (_sim.State.Now < until && !_sim.ClockStopped)
            {
                DateTime next = _sim.State.Now.AddMinutes(StepMinutes);
                _sim.Advance(next < until ? next : until);
            }
            Say(_sim.State.PendingEngagement != null ? $"Stopped at a contact, {_sim.State.Now:MM-dd HH:mm}Z."
                : _sim.State.PendingMerge != null ? $"Stopped at two groups met to merge, {_sim.State.Now:MM-dd HH:mm}Z."
                : _sim.Held ? "The clock is held (a panel is open)."
                : $"Now {_sim.State.Now:yyyy-MM-dd HH:mm}Z.");
        }
    }
}
