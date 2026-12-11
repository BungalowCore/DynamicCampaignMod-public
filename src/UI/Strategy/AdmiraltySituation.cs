using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Windows.Input;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;
using DynamicCampaignMod.UI.Kit;
using Noesis;

namespace DynamicCampaignMod.UI.Strategy
{
    // ((1.0.5, C3, item 1) One line of the Situation tab:
    // a fleet's (portrait, flag, name, base, commander and control; what it is doing and why; its operation; its last 3 days) or one of its sectors'
    // under it (the tree line, name and commander; what its groups are doing; its latest success).
    public sealed class SituationRow : Observable
    {
        internal int NodeId;
        internal string Key;
        private bool _selected;
        private string _name = "", _base = "", _commander = "", _stateWord = "", _stateTail = "", _doing = "", _doingFull = "", _code = "", _opLine = "", _status = "", _opTip,
            _tally = "", _latest = "";
        private Brush _stateBrush, _doingBrush, _statusBrush, _tallyBrush, _commanderBrush;
        private ImageSource _flag;
        private Visibility _fleetVisibility = Visibility.Collapsed, _sectorVisibility = Visibility.Collapsed, _opVisibility = Visibility.Collapsed, _lastVisibility = Visibility.Collapsed,
            _pictureVisibility = Visibility.Visible, _treeBelowVisibility = Visibility.Visible;
        private int _doingSpan = 1;
        public CommanderPicture Picture { get; } = new CommanderPicture();
        public bool Selected { get => _selected; internal set => Set(ref _selected, value); }
        public ICommand SelectCommand { get; internal set; }
        public Visibility FleetVisibility { get => _fleetVisibility; internal set => Set(ref _fleetVisibility, value); }
        public Visibility SectorVisibility { get => _sectorVisibility; internal set => Set(ref _sectorVisibility, value); }
        public Visibility PictureVisibility { get => _pictureVisibility; internal set => Set(ref _pictureVisibility, value); }
        public ImageSource Flag { get => _flag; internal set => Set(ref _flag, value); }
        public string Name { get => _name; internal set => Set(ref _name, value ?? ""); }
        public string Base { get => _base; internal set => Set(ref _base, value ?? ""); }
        public string Commander { get => _commander; internal set => Set(ref _commander, value ?? ""); }
        public Brush CommanderBrush { get => _commanderBrush; internal set => Set(ref _commanderBrush, value); }
        public string StateWord { get => _stateWord; internal set => Set(ref _stateWord, value ?? ""); }
        public string StateTail { get => _stateTail; internal set => Set(ref _stateTail, value ?? ""); }
        public Brush StateBrush { get => _stateBrush; internal set => Set(ref _stateBrush, value); }
        public string Doing { get => _doing; internal set => Set(ref _doing, value ?? ""); }
        public string DoingFull { get => _doingFull; internal set => Set(ref _doingFull, value ?? ""); }
        public Brush DoingBrush { get => _doingBrush; internal set => Set(ref _doingBrush, value); }
        // (A sector's line: its doing over the operation's column too, unless it holds an operation of its own.)
        public int DoingSpan { get => _doingSpan; internal set => Set(ref _doingSpan, value); }
        public Visibility OpVisibility { get => _opVisibility; internal set => Set(ref _opVisibility, value); }
        public string Code { get => _code; internal set => Set(ref _code, value ?? ""); }
        public string OpLine { get => _opLine; internal set => Set(ref _opLine, value ?? ""); }
        public string Status { get => _status; internal set => Set(ref _status, value ?? ""); }
        public Brush StatusBrush { get => _statusBrush; internal set => Set(ref _statusBrush, value); }
        // (The old band's columns in full: its phase, progress, target and deadline.)
        public string OpTip { get => _opTip; internal set => Set(ref _opTip, value); }
        public Visibility LastVisibility { get => _lastVisibility; internal set => Set(ref _lastVisibility, value); }
        public string Tally { get => _tally; internal set => Set(ref _tally, value ?? ""); }
        public Brush TallyBrush { get => _tallyBrush; internal set => Set(ref _tallyBrush, value); }
        public string Latest { get => _latest; internal set => Set(ref _latest, value ?? ""); }
        // (A sector's tree line: down the whole row, the last one's to its middle only.)
        public Visibility TreeBelowVisibility { get => _treeBelowVisibility; internal set => Set(ref _treeBelowVisibility, value); }
    }

    // A success in the card's LAST 3 DAYS: when, and what.
    public sealed class SituationSuccess : Observable
    {
        public string When { get; internal set; } = "";
        public string Text { get; internal set; } = "";
    }

    // The selected line's card: the Command tab's head (CommandDetail, as BuildDetail fills it), his control, the full sentence, his groups, the last 3 successes, Show on map.
    public sealed class SituationCard : Observable
    {
        private Visibility _visibility = Visibility.Collapsed, _groupsVisibility = Visibility.Collapsed, _lastVisibility = Visibility.Collapsed, _noneVisibility = Visibility.Collapsed,
            _showVisibility = Visibility.Collapsed;
        private string _stateWord = "", _stateTail = "", _doing = "", _groupsCount = "", _lastCount = "";
        private Brush _stateBrush;
        public CommandDetail Head { get; } = new CommandDetail();
        public Visibility Visibility { get => _visibility; internal set => Set(ref _visibility, value); }
        public string StateWord { get => _stateWord; internal set => Set(ref _stateWord, value ?? ""); }
        public string StateTail { get => _stateTail; internal set => Set(ref _stateTail, value ?? ""); }
        public Brush StateBrush { get => _stateBrush; internal set => Set(ref _stateBrush, value); }
        public string Doing { get => _doing; internal set => Set(ref _doing, value ?? ""); }
        public ObservableCollection<UnderRow> Groups { get; } = new ObservableCollection<UnderRow>();
        public string GroupsCount { get => _groupsCount; internal set => Set(ref _groupsCount, value ?? ""); }
        public Visibility GroupsVisibility { get => _groupsVisibility; internal set => Set(ref _groupsVisibility, value); }
        public ObservableCollection<SituationSuccess> Last { get; } = new ObservableCollection<SituationSuccess>();
        public string LastCount { get => _lastCount; internal set => Set(ref _lastCount, value ?? ""); }
        public Visibility LastVisibility { get => _lastVisibility; internal set => Set(ref _lastVisibility, value); }
        public Visibility NoneVisibility { get => _noneVisibility; internal set => Set(ref _noneVisibility, value); }
        public ICommand ShowCommand { get; internal set; }
        public Visibility ShowVisibility { get => _showVisibility; internal set => Set(ref _showVisibility, value); }
    }

    // ((1.0.5, C3) The Situation tab: what the commands he does not run himself are doing, and why. One line a fleet and under it one a sector, for
    // every fleet and sector run by a commander on Automatic, inside his post or outside it, his own post first; Career and Theatre Commander alike.
    // Read only. Everything it says is what already exists: the commanders' own Doing (the Command tab's DOING NOW, each group's with its reason),
    // the old band's operations (Sim/AdmiraltyOthers, its columns now the OPERATION column and the line's tooltip), C2's successes and losses
    // (Sim/AlliedSuccesses) and "no landing group" (CampaignState.NoLandingGroupTold). Built on a change of an integer signature (the tree's, its
    // Doing, the successes, the operations, every ten minutes of the clock), never per frame; nothing on an idle tick.)
    public sealed partial class AdmiraltyViewModel
    {
        internal static readonly Brush DimText = HeadInk;
        // (An operation's "9 h left", each "130 nm to go", every ten minutes of the clock: the old band's.)
        private const int OthersEveryMinutes = 10;
        private const string OwnFleetText = "Your own fleet. The sectors you have delegated report below.";
        private const string TheatreKey = "theatre";
        private readonly ViewSignature _situationSignature = new ViewSignature();
        private string _situationKey;
        private int _situationOps;

        public PanelTab SituationTab => Tabs[3];
        public ObservableCollection<SituationRow> SituationRows { get; } = new ObservableCollection<SituationRow>();
        public SituationCard Situation { get; } = new SituationCard();
        private Visibility _noSituationVisibility = Visibility.Visible;
        public Visibility NoSituationVisibility { get => _noSituationVisibility; private set => Set(ref _noSituationVisibility, value); }

        private void MakeSituation()
        {
            Situation.ShowCommand = Command("Situation show on map", ShowSituation);
        }

        // ((The one switch) Who sees the Situation tab: every post, Career and Theatre Commander, its
        // operations too (Admiralty.OtherOperationsAtEveryPost). The map's other-commands ring shows at every post too (SeesOtherOperations).)
        private bool SituationOffered() => true;

        // (The tab's note, and whether it is offered. Plain loops, no allocation.)
        private void WalkSituation(CampaignState state)
        {
            bool shown = SituationOffered();
            int ops = 0;
            if (shown && state.Command is CommandTree tree)
                for (int i = 0; i < tree.Held.Count; i++)
                    if (tree.Held[i].Phase?.Status == OrderStatus.Active && tree.Held[i].HolderId != tree.PlayerNodeId)
                        ops++;
            _situationOps = shown ? ops : -1;
            SituationTab.Hidden = !shown;
            if (!shown && SituationTab.Chosen)
                Tabs.Choose(OrdersTab);
        }

        private void RefreshSituation(CampaignState state)
        {
            ViewSignature signature = _situationSignature.Begin().Add(_treeHash).Add(_contentHash).Add(_doingHash).Add(_minute / OthersEveryMinutes).Add(AdmiraltyList.Hash(_situationKey))
                .Add(state.AlliedSuccesses.Count).Add(state.AlliedLosses.Count).Add(state.NoLandingGroupTold.Count).Add(_situationOps);
            if (state.AlliedSuccesses.Count > 0)
                signature.Add(state.AlliedSuccesses[state.AlliedSuccesses.Count - 1].At.Ticks);
            if (state.Command is CommandTree tree)
                for (int i = 0; i < tree.Held.Count; i++)
                {
                    HeldOperation held = tree.Held[i];
                    AdmiraltyOrder phase = held.Phase;
                    signature.Add(held.Operation.Id).Add(held.Current).Add((int)(phase?.Status ?? OrderStatus.Pending)).Add(phase?.Progress ?? 0, 1).Add(phase?.Deadline.Ticks ?? 0);
                }
            if (signature.Changed())
                BuildSituation(state);
        }

        // ---- The lines ----

        private sealed class Line
        {
            public string Key;
            public CommandNode Node;
            public bool Fleet, Own, LastSector;
            public OtherOperation Operation;
        }

        // The fleets in order (the one of his post first, then by id), each with its listed sectors; the theatre's own operations last.
        private List<Line> SituationLines(CampaignState state, List<OtherOperation> operations)
        {
            CommandTree tree = state.Command;
            var lines = new List<Line>();
            if (tree == null)
                return lines;
            CommandNode post = tree.PlayerNode, postFleet = post == null ? null : post.Level == CommandLevel.Fleet ? post : tree.FleetOf(post);
            OtherOperation Of(CommandNode holder) => operations.FirstOrDefault(o => o.Holder == holder);
            foreach (CommandNode fleet in tree.Fleets.OrderBy(f => f == postFleet ? 0 : 1).ThenBy(f => f.Id))
            {
                bool own = fleet.Id == tree.PlayerNodeId;
                // (Every sector of a listed fleet; one he runs himself reads "Under your direct control.")
                List<CommandNode> sectors = tree.SectorsOf(fleet).OrderBy(s => s.Id).ToList();
                if (!own && !tree.Automatic(fleet) && !sectors.Any(s => s.Id == tree.PlayerNodeId || tree.Automatic(s)))
                    continue;
                lines.Add(new Line { Key = $"f{fleet.Id}", Node = fleet, Fleet = true, Own = own, Operation = Of(fleet) });
                for (int i = 0; i < sectors.Count; i++)
                    lines.Add(new Line { Key = $"s{sectors[i].Id}", Node = sectors[i], Own = sectors[i].Id == tree.PlayerNodeId, LastSector = i == sectors.Count - 1, Operation = Of(sectors[i]) });
            }
            // (The war plan's operations, the old band's "Theatre command" rows: a line of their own, after the fleets.)
            OtherOperation theatre = operations.FirstOrDefault(o => o.Holder == null || o.Holder.Level == CommandLevel.Theatre);
            if (theatre != null)
                lines.Add(new Line { Key = TheatreKey, Node = theatre.Holder, Fleet = true, Operation = theatre });
            return lines;
        }

        private void BuildSituation(CampaignState state)
        {
            Built("situation");
            SortGroups(state);
            List<OtherOperation> operations = _sim.Admiralty.OtherOperationsAtEveryPost();
            List<Line> lines = SituationLines(state, operations);
            RowSync.Sync(SituationRows, lines, r => r.Key, l => l.Key, l =>
            {
                var row = new SituationRow { Key = l.Key, NodeId = l.Node?.Id ?? 0 };
                row.SelectCommand = Command("Situation select", () => SelectSituation(row.Key));
                return row;
            }, null);
            if (_situationKey != null && !lines.Any(l => l.Key == _situationKey))
                _situationKey = null;
            for (int i = 0; i < SituationRows.Count; i++)
                FillSituation(state, SituationRows[i], lines[i]);
            BuildSituationCard(state, lines.FirstOrDefault(l => l.Key == _situationKey));
            BuildSituationHeader(state, lines, operations);
        }

        private void FillSituation(CampaignState state, SituationRow row, Line line)
        {
            CommandTree tree = state.Command;
            CommandNode node = line.Node;
            row.NodeId = node?.Id ?? 0;
            row.Selected = line.Key == _situationKey;
            row.FleetVisibility = line.Fleet ? Visibility.Visible : Visibility.Collapsed;
            row.SectorVisibility = line.Fleet ? Visibility.Collapsed : Visibility.Visible;
            row.TreeBelowVisibility = line.LastSector ? Visibility.Hidden : Visibility.Visible;
            FillOperation(row, line.Operation);
            if (line.Key == TheatreKey)
            {
                row.Picture.Show(state, null, _pictures);
                row.Name = line.Operation.Fleet;
                row.Commander = line.Operation.Who;
                row.CommanderBrush = Normal;
                row.Base = "";
                row.Flag = null;
                (row.StateWord, row.StateTail, row.StateBrush) = node != null ? StateOf(state, node) : ("", "", StateOutside);
                row.Doing = row.DoingFull = SituationDoing(state, line);
                row.DoingBrush = White;
                row.LastVisibility = Visibility.Collapsed;
                return;
            }
            CommanderPerson person = Commanders.PersonOf(state, node);
            (row.StateWord, row.StateTail, row.StateBrush) = StateOf(state, node);
            if (node.Id == tree.PlayerNodeId)
                row.Picture.ShowPlayer(state, _pictures);
            else
                row.Picture.Show(state, person, _pictures);
            row.Name = node.Commander;
            // (("Capt Andrew Webb · Aggressive") After his name the trait that sets his temper (the planner's
            // answer card's: Admiralty.TemperTrait), by its own name as the card's traits show it; none: his name alone.)
            string temper = person != null && Admiralty.TemperTrait(person) is string trait ? CommanderView.Line(Commanders.Book(state), trait)?.Name : null;
            row.Commander = node.Id == tree.PlayerNodeId ? $"{PlayerCommander.Title(state)} (you)"
                : person != null ? Commanders.Title(state, person) + (string.IsNullOrEmpty(temper) ? "" : $" · {temper}") : VacantLine(state, node);
            row.CommanderBrush = person == null && node.Id != tree.PlayerNodeId ? WarnText : Normal;
            if (line.Fleet)
            {
                FleetDefinition fleet = state.Definition.Fleet(node.FleetId);
                row.Base = FleetBaseOf(state, fleet)?.name ?? "";
                row.Flag = _pictures?.Flag(Commanders.Book(state).Navy(fleet?.navy)?.nations?.FirstOrDefault());
            }
            string doing = SituationDoing(state, line);
            row.Doing = doing;
            row.DoingFull = doing;
            row.DoingBrush = line.Own || !tree.Automatic(node) || !line.Fleet && GroupsOf(node).Count == 0 ? DimText : White;
            // (His own post's line: no LAST 3 DAYS of its own.)
            int fleetId = line.Fleet ? node.Id : tree.FleetOf(node)?.Id ?? 0, sectorId = line.Fleet ? 0 : node.Id;
            List<AlliedSuccess> successes = line.Own && line.Fleet ? new List<AlliedSuccess>() : AlliedSuccesses.Of(state, fleetId, sectorId);
            AlliedSuccess latest = successes.FirstOrDefault();
            row.Latest = latest == null ? "" : $"{(latest.At.Date == state.Now.Date ? TimeText.At(latest.At, state.Now) : TimeText.Day(latest.At))} · {Capital(latest.What).TrimEnd('.')}";
            if (line.Fleet)
            {
                (int sunk, int lost) = AlliedSuccesses.Tally(state, fleetId);
                bool nothing = successes.Count == 0 && sunk == 0 && lost == 0;
                row.Tally = nothing ? "nothing yet" : TallyText(sunk, successes.Sum(s => s.Damaged), lost);
                row.TallyBrush = nothing ? DimText : White;
                row.LastVisibility = line.Own ? Visibility.Collapsed : Visibility.Visible;
            }
            else
                row.LastVisibility = Visibility.Visible;
        }

        // "2 sunk · none lost", "1 sunk, 1 damaged · 1 lost", "none sunk · 2 lost".
        internal static string TallyText(int sunk, int damaged, int lost) =>
            $"{(sunk == 0 ? "none" : $"{sunk}")} sunk{(damaged > 0 ? $", {damaged} damaged" : "")} · {(lost == 0 ? "none" : $"{lost}")} lost";

        // The old band's row in the OPERATION column: its name and status word, "<type> · phase 1 of 2 · 9 days left", the rest in its tooltip.
        private static void FillOperation(SituationRow row, OtherOperation o)
        {
            row.OpVisibility = o != null ? Visibility.Visible : Visibility.Collapsed;
            // (Its doing over the OPERATION column and the gap before it.)
            row.DoingSpan = o != null ? 1 : 3;
            if (o == null)
            {
                row.Code = row.OpLine = row.Status = "";
                row.OpTip = null;
                return;
            }
            AdmiraltyOrder phase = o.Phase;
            row.Code = o.Code;
            row.OpLine = $"{o.Type} · phase {phase.Phase} of {o.Held.Phases.Count} · {(o.Deadline.StartsWith("in ", StringComparison.Ordinal) ? o.Deadline.Substring(3) : o.DeadlineLine)} left";
            row.Status = o.Status;
            row.StatusBrush = o.Status == Admiralty.StatusBehind ? WarnText : o.Status == Admiralty.StatusInContact ? Strained : Good;
            row.OpTip = $"{o.Code} · {o.Type}\n{o.PhaseLine}\n{o.Doing}\nTarget: {o.Target}{(o.TargetLine.Length > 0 ? $" ({o.TargetLine})" : "")}\nDeadline: {o.DeadlineFull}";
        }

        // ---- "Doing now, and why": the commanders' own sentences ----

        private string SituationDoing(CampaignState state, Line line)
        {
            CommandTree tree = state.Command;
            CommandNode node = line.Node;
            if (line.Key == TheatreKey)
                return AsSentences(line.Operation.PhaseLine, line.Operation.Doing);
            if (line.Own && line.Fleet)
                return OwnFleetText;
            if (line.Own)
                return "Your own sector.";
            bool automatic = tree.Automatic(node);
            if (line.Fleet)
            {
                var parts = new List<string>();
                // (Its operation's progress, the old band's PHASE UNDER WAY line, after the commander's own "Operation X, phase 1 of 2: ...".)
                if (automatic && line.Operation != null && node.Doing?.StartsWith($"Operation {line.Operation.Held.Operation.Name}, phase", StringComparison.Ordinal) == true)
                {
                    parts.Add(node.Doing);
                    parts.Add(line.Operation.Doing);
                }
                // (With no operation: how many of its task forces are at sea, then his last order as a second sentence.)
                else if (automatic)
                {
                    List<(CommandNode Node, TaskForce Group)> groups = GroupsOf(node);
                    parts.Add(groups.Count == 0 ? "Running its sectors" : $"Running its sectors: {groups.Count(g => g.Group.AtSea)} of {groups.Count} task forces at sea");
                    if (!string.IsNullOrEmpty(node.Doing))
                        parts.Add($"Latest: {(node.Doing.StartsWith("Operation ", StringComparison.Ordinal) ? node.Doing : char.ToLowerInvariant(node.Doing[0]) + node.Doing.Substring(1))}");
                }
                else
                    parts.Add(DoingOf(node, false));
                if (NoLandingGroup(state, node) is string none)
                    parts.Add(none);
                return AsSentences(parts.ToArray());
            }
            // A sector: its own operation's line if it holds one, then each of its groups by name with what it is doing (its commander's sentence,
            // the sector's own "ordered by <sector> (<who>) to" left out), else where it is.
            if (!automatic)
                return AsSentences(DoingOf(node, false));
            List<(CommandNode Node, TaskForce Group)> sectorGroups = GroupsOf(node);
            if (sectorGroups.Count == 0)
                return AsSentences("No task force under its command");
            var said = new List<string>();
            if (line.Operation != null && node.Doing?.StartsWith("Operation ", StringComparison.Ordinal) == true)
                said.Add(node.Doing);
            foreach (var g in sectorGroups.OrderBy(g => g.Group.AtSea ? 0 : 1).ThenBy(g => g.Group.Id))
                said.Add($"{g.Group.Name}: {GroupDoing(state, node, g.Node, g.Group)}");
            return AsSentences(said.ToArray());
        }

        // A group's own sentence: its commander's Doing (the sector's order prefix left out in its sector's line), else where it is.
        private string GroupDoing(CampaignState state, CommandNode sector, CommandNode node, TaskForce group)
        {
            CommandTree tree = state.Command;
            bool automatic = tree.Automatic(node);
            // ((A captain's post) His own group in his sector's line.)
            if (node.Id == tree.PlayerNodeId)
                return "your own group";
            if (!automatic || node.NeedsOrders)
            {
                string own = DoingOf(node, automatic);
                return char.ToLowerInvariant(own[0]) + own.Substring(1);
            }
            string doing = node.Doing;
            if (doing == null)
                return ShortDoing(state, group);
            if (sector != null)
            {
                string prefix = $"ordered by {sector.Commander} (";
                int to = doing.IndexOf(") to ", StringComparison.Ordinal);
                if (doing.StartsWith(prefix, StringComparison.Ordinal) && to > 0)
                    doing = doing.Substring(to + 5);
            }
            return doing;
        }

        // The sentences, each with its first letter up and a full stop.
        private static string AsSentences(params string[] parts) =>
            string.Join(" ", parts.Where(p => !string.IsNullOrWhiteSpace(p)).Select(p => Capital(p.Trim()).TrimEnd('.') + "."));

        // C2's "no landing group to retake <base>" for the lost bases in this fleet's waters it was told of (CampaignState.NoLandingGroupTold).
        private static string NoLandingGroup(CampaignState state, CommandNode fleet)
        {
            CommandTree tree = state.Command;
            List<string> names = state.NoLandingGroupTold.Select(id => state.Base(id)).Where(b => b != null && !state.IsPlayerSide(state.OwnerOf(b.id)) && Invasions.WasOurs(b, state.PlayerSideId)
                                                                                        && tree.FleetOf(tree.SectorAt(state, state.Position(b))) == fleet)
                .Select(b => b.name).OrderBy(n => n, StringComparer.Ordinal).ToList();
            if (names.Count == 0)
                return null;
            return $"No landing group to retake {(names.Count == 1 ? names[0] : $"{string.Join(", ", names.Take(names.Count - 1))} or {names.Last()}")}";
        }

        // (Every fleet's and sector's task forces, convoys aside, made once a rebuild: one pass over the tree's task force nodes,
        // the groups looked up by id.)
        private Dictionary<int, List<(CommandNode Node, TaskForce Group)>> _groupsUnder = new Dictionary<int, List<(CommandNode, TaskForce)>>();
        private static readonly List<(CommandNode Node, TaskForce Group)> NoGroups = new List<(CommandNode, TaskForce)>();

        private void SortGroups(CampaignState state)
        {
            CommandTree tree = state.Command;
            var under = new Dictionary<int, List<(CommandNode, TaskForce)>>();
            var byId = new Dictionary<int, TaskForce>();
            foreach (TaskForce t in state.TaskForces)
                if (t.Convoy == null)
                    byId[t.Id] = t;
            void Add(CommandNode top, CommandNode n, TaskForce t)
            {
                if (top == null)
                    return;
                if (!under.TryGetValue(top.Id, out var list))
                    under[top.Id] = list = new List<(CommandNode, TaskForce)>();
                list.Add((n, t));
            }
            if (tree != null)
                foreach (CommandNode n in tree.Nodes)
                    if (n.Level == CommandLevel.TaskForce && byId.TryGetValue(n.MoverId, out TaskForce group))
                    {
                        Add(tree.FleetOf(n), n, group);
                        Add(tree.SectorOf(n), n, group);
                    }
            _groupsUnder = under;
        }

        // A fleet's (every sector of it and its own) or a sector's task forces.
        private List<(CommandNode Node, TaskForce Group)> GroupsOf(CommandNode top) => top != null && _groupsUnder.TryGetValue(top.Id, out var list) ? list : NoGroups;

        // A fleet's base now: the player's pick, or the port it moved to when its own was lost (the depot chain's), as the organigram's band.
        internal static BaseDefinition FleetBaseOf(CampaignState state, FleetDefinition fleet) =>
            SupplyChain.On(state, state.PlayerSideId) ? SupplyChain.HubOf(state, state.PlayerSideId, fleet) : state.Base(fleet?.@base);

        // ---- The three figures ----

        private void BuildSituationHeader(CampaignState state, List<Line> lines, List<OtherOperation> operations)
        {
            CommandTree tree = state.Command;
            // (AT SEA: the task forces of the commanders listed (on Automatic) at sea, of all theirs.)
            var counted = new HashSet<int>();
            int all = 0, atSea = 0;
            foreach (Line l in lines)
            {
                if (l.Node == null || l.Key == TheatreKey || l.Fleet && !tree.Automatic(l.Node))
                    continue;
                foreach (var g in GroupsOf(l.Node))
                    if (tree.Automatic(g.Node) && counted.Add(g.Group.Id))
                    {
                        all++;
                        if (g.Group.AtSea)
                            atSea++;
                    }
            }
            int behind = operations.Count(o => o.Behind);
            int successes = state.AlliedSuccesses.Count, sunk = state.AlliedSuccesses.Sum(s => s.Sunk);
            Header.Context = "What the commands you do not run yourself are doing, and why";
            Header[0].Fill("At sea", all == 0 ? "none" : $"{atSea} of {all}", "task forces", tip: "Task forces of the commanders on Automatic at sea, of all theirs");
            Header[1].Fill("Operations", operations.Count == 0 ? "none" : $"{operations.Count} under way", behind > 0 ? $"{behind} behind" : "", behind > 0,
                "Operations the other commands are running on their own account");
            Header[2].Fill("Last 3 days", $"{successes} {(successes == 1 ? "success" : "successes")}", sunk == 1 ? "1 ship sunk" : $"{sunk} ships sunk",
                tip: "What the commanders on Automatic achieved in the last 3 days, as the feed told it");
            Header[3].Clear();
            Header[4].Clear();
        }

        // ---- The card ----

        private void SelectSituation(string key)
        {
            // (A list: a second click leaves it selected.)
            if (_situationKey == key)
                return;
            _situationKey = key;
            Refresh();
        }

        private void BuildSituationCard(CampaignState state, Line line)
        {
            SituationCard card = Situation;
            CommandTree tree = state.Command;
            if (line == null || line.Node == null || line.Key == TheatreKey)
            {
                card.Visibility = Visibility.Collapsed;
                NoSituationVisibility = Visibility.Visible;
                card.Groups.Clear();
                card.Last.Clear();
                return;
            }
            card.Visibility = Visibility.Visible;
            NoSituationVisibility = Visibility.Collapsed;
            CommandNode node = line.Node;
            FillCommanderHead(state, card.Head, node);
            (card.StateWord, card.StateTail, card.StateBrush) = StateOf(state, node);
            card.Doing = SituationDoing(state, line);
            // His groups: each by name with its own sentence.
            List<(CommandNode Node, TaskForce Group)> groups = GroupsOf(node);
            card.Groups.Clear();
            foreach (var g in groups.OrderBy(g => g.Group.AtSea ? 0 : 1).ThenBy(g => g.Group.Id))
            {
                (string word, _, Brush brush) = StateOf(state, g.Node);
                card.Groups.Add(new UnderRow
                {
                    NodeId = g.Node.Id, Name = g.Group.Name, Line = Capital(GroupDoing(state, tree.SectorOf(g.Node), g.Node, g.Group)), StateWord = word, StateBrush = brush,
                    Profile = g.Group.Ships.Count > 0 ? _pictures?.Profile(g.Group.Ships[0].UnitIni) : null, ProfileVisibility = Visibility.Visible,
                });
            }
            card.GroupsVisibility = groups.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            card.GroupsCount = $"{Count(groups.Count, "task force", "task forces")} · {groups.Count(g => g.Group.AtSea)} at sea";
            // The last 3 successes.
            int fleetId = line.Fleet ? node.Id : tree.FleetOf(node)?.Id ?? 0, sectorId = line.Fleet ? 0 : node.Id;
            List<AlliedSuccess> successes = line.Own && line.Fleet ? new List<AlliedSuccess>() : AlliedSuccesses.Of(state, fleetId, sectorId);
            (int sunk, int lost) = AlliedSuccesses.Tally(state, fleetId, sectorId);
            card.LastCount = TallyText(sunk, successes.Sum(s => s.Damaged), lost);
            card.Last.Clear();
            foreach (AlliedSuccess s in successes.Take(3))
                card.Last.Add(new SituationSuccess { When = TimeText.At(s.At, state.Now), Text = Capital(s.What) });
            card.LastVisibility = line.Own && line.Fleet ? Visibility.Collapsed : Visibility.Visible;
            card.NoneVisibility = card.LastVisibility == Visibility.Visible && successes.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            card.ShowVisibility = SituationShowAt(state, node) != null ? Visibility.Visible : Visibility.Collapsed;
        }

        // Where Show on map goes: a sector's middle (as the Command tab's Show), a fleet's base (its line's base).
        private GeoPoint? SituationShowAt(CampaignState state, CommandNode node)
        {
            if (node?.Level == CommandLevel.Sector && state.Sectors is SectorMap map && map.Index(node.SectorId) is int i && i >= 0 && i < map.Labels.Length)
                return map.Labels[i];
            if (node?.Level == CommandLevel.Fleet && FleetBaseOf(state, state.Definition.Fleet(node.FleetId)) is BaseDefinition b)
                return state.Position(b);
            return null;
        }

        private void ShowSituation()
        {
            CampaignState state = _sim.State;
            CommandNode node = SituationRows.FirstOrDefault(r => r.Key == _situationKey) is SituationRow row ? state.Command?.Node(row.NodeId) : null;
            if (SituationShowAt(state, node) is GeoPoint at)
                _center?.Invoke(at);
        }
    }
}
