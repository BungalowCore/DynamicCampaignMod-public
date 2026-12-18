using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Input;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;
using DynamicCampaignMod.UI.Kit;
using Noesis;

namespace DynamicCampaignMod.UI.Honours
{
    // ((Rework M1g-2: the relief/promotion papers as the game's naval message, the new post readable)
    // HQ's paper for the player's career as the game's campaign
    // events print their message traffic (Core/Sim/CareerOrders, NavalMessage): NAVAL MESSAGE, the classification, the department; the
    // precedence and routing; FM / TO / INFO / SUBJ; BT; the numbered paragraphs; the post in a ruled frame in black ink (the relief
    // paper's new post had been nearly invisible in a dark box); BT and the number; the sender and his points at the foot. A promotion's offer of 1-3 posts
    // (Core: Sim/Promotions.Offer): each a clickable frame lettered A, B, C, the one picked in the mod's orange, the recommended one
    // marked (it holds his flagship's group: picked at first), TAKE COMMAND takes it (Promotions.Choose), ((rework G4) DECLINE PROMOTION keeps his
    // command, Promotions.Decline; no X); a relief of command or new
    // orders (Promotions.Relieve: applied already) gives the post in its frame, CONTINUE reads it. Shown by CampaignUI.ShowCareerPaper, the clock
    // held until it is answered. On the game's paper picture (Kit/PaperArt). Bound by CareerPaper.xaml.
    public sealed class CareerPaperViewModel : ViewModel
    {
        private readonly CampaignSim _sim;
        private int _selected;

        // ((Rework G4) `decline`: Decline promotion, his present command kept at
        // no cost, the offer back after another step of points (Promotions.Decline); and no X on a promotion's paper (CampaignUI.ShowCareerPaper):
        // he picks a post or declines.)
        internal CareerPaperViewModel(CampaignSim sim, CareerPaper paper, Action<int> close, Action decline = null)
        {
            _sim = sim;
            Paper = paper;
            CampaignState state = sim.State;
            CareerMessage message = CareerOrders.Of(state, paper);
            Department = message.Department;
            Banner = NavalMessage.Banner(message.Classification);
            Precedence = message.Precedence;
            PrecedenceLine = message.PrecedenceLine;
            Routing = message.Routing;
            From = message.From;
            To = message.To;
            Info = message.Info;
            Subject = message.Subject;
            Classification = message.Classification;
            Before = message.Before;
            After = message.After;
            Number = message.Number;
            Sender = message.Sender;
            PaperImage = PaperArt.Picture();
            bool promotion = paper.Kind == CareerPaperKind.Promotion;
            _selected = paper.Default;
            PointsLine = $"Promotion points: {Promotions.Points(state)} ({Promotions.RankName(state, paper.Rank)})";
            Offers = message.Posts.Select((p, i) => new OfferRow(this, i, p, promotion && paper.Offers.Count > 1)).ToList();
            if (promotion)
            {
                CloseText = "Take command";
                CloseTip = paper.Offers.Count > 1 ? "Take the command picked above" : "Take the command";
                Footer = paper.Offers.Count > 1 ? "Pick a command, then take it. The clock is paused until you choose." : "The clock is paused until you take it.";
                DeclineText = "Decline promotion";
                DeclineTip = $"Keep your present command at no cost; the offer comes back after another {Promotions.Figure(Promotions.StepTo(state, paper.Rank))} promotion points";
                DeclineVisibility = decline != null ? Visibility.Visible : Visibility.Collapsed;
                DeclineCommand = Command("Decline a promotion", () => decline?.Invoke());
            }
            else
            {
                CloseText = "Continue";
                CloseTip = "Read the paper";
                Footer = "The clock is paused until you close it. Your record is in the Service Record (your name in the top bar).";
            }
            CloseCommand = Command(promotion ? "Take a command (promotion)" : "Read a relief of command", () => close(_selected));
        }

        internal CareerPaper Paper { get; }
        public TextureSource PaperImage { get; }
        public string Department { get; }
        public string Banner { get; }
        public string Precedence { get; }
        public string PrecedenceLine { get; }
        public string Routing { get; }
        public string From { get; }
        public string To { get; }
        public string Info { get; }
        public string Subject { get; }
        public string Classification { get; }
        public List<string> Before { get; }
        public List<OfferRow> Offers { get; }
        public Visibility OffersVisibility => Offers.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        public List<string> After { get; }
        public string Number { get; }
        public string Sender { get; }
        public string PointsLine { get; }
        public string Footer { get; }
        public string CloseText { get; }
        public string CloseTip { get; }
        public ICommand CloseCommand { get; }
        public string DeclineText { get; }
        public string DeclineTip { get; }
        public Visibility DeclineVisibility { get; } = Visibility.Collapsed;
        public ICommand DeclineCommand { get; }
        internal int Selected => _selected;

        internal void Select(int index)
        {
            _selected = index;
            foreach (OfferRow row in Offers)
                row.Changed();
        }

        public override void Refresh()
        {
        }

        // One post in its ruled frame, in black ink: its letter when there is a choice, its name, its line, the recommended one's note. Picked:
        // the mod's orange frame (orange for chosen) on a lighter ground; hovered: the game's red (the button's template).
        public sealed class OfferRow : ViewModel
        {
            private static readonly Brush Picked = new SolidColorBrush(Color.FromArgb(255, 0xF0, 0xA0, 0x30));
            private static readonly Brush Ink = new SolidColorBrush(Color.FromArgb(255, 0, 0, 0));
            private static readonly Brush PickedFill = new SolidColorBrush(Color.FromArgb(0x73, 0xFF, 0xFF, 0xFF));
            private static readonly Brush PlainFill = new SolidColorBrush(Color.FromArgb(0x47, 0xFF, 0xFF, 0xFF));

            private readonly CareerPaperViewModel _paper;
            private readonly int _index;

            internal OfferRow(CareerPaperViewModel paper, int index, CareerMessagePost post, bool selectable)
            {
                _paper = paper;
                _index = index;
                Letter = post.Letter;
                Name = post.Name;
                Line = post.Line;
                Note = post.Recommended ? CareerOrders.RecommendedNote : null;
                Selectable = selectable;
                Tip = selectable ? "Pick this command" : "The command HQ gives you";
                SelectCommand = Command("Pick a command (promotion)", () => _paper.Select(_index));
            }

            public string Letter { get; }
            public Visibility LetterVisibility => string.IsNullOrEmpty(Letter) ? Visibility.Collapsed : Visibility.Visible;
            public string Name { get; }
            public string Line { get; }
            public string Note { get; }
            public Visibility NoteVisibility => Note != null ? Visibility.Visible : Visibility.Collapsed;
            public bool Selectable { get; }
            public string Tip { get; }
            public ICommand SelectCommand { get; }
            private bool IsPicked => Selectable && _paper.Selected == _index;
            public Brush BorderBrush => IsPicked ? Picked : Ink;
            public Thickness BorderThickness => IsPicked ? new Thickness(3) : new Thickness(2);
            public Brush Fill => IsPicked ? PickedFill : PlainFill;
            public Visibility PickedVisibility => IsPicked ? Visibility.Visible : Visibility.Collapsed;

            internal void Changed()
            {
                OnChanged(nameof(BorderBrush));
                OnChanged(nameof(BorderThickness));
                OnChanged(nameof(Fill));
                OnChanged(nameof(PickedVisibility));
            }

            public override void Refresh()
            {
            }
        }
    }
}
