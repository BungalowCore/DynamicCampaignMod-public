using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Input;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;
using DynamicCampaignMod.UI.Kit;
using Noesis;

namespace DynamicCampaignMod.UI.Honours
{
    // ((Rework M1g-2: the citation as the game's) An award's citation in the game's own ribbon
    // citation layout (its linear campaign's: the medal, the issuing body, the line before the award, the award, "To", the recipient and his
    // service, "FOR", the citation typed in capitals, "GIVEN ON THIS DAY" and the date, the seal, the signature over its rule), on the game's
    // paper picture (Kit/PaperArt) in its frame, its members named as the game's citation names them. The award's name and wording in his
    // navy (as before: the award's issuer, issuance and signatory, the navy's seal only where it has one, the US Navy's); the mod's additions:
    // the recipient's portrait pinned on the paper, the points it brings under it. Shown by itself as the pop-up (CampaignUI.ShowAward:
    // CONTINUE, or NEXT while more wait; the clock held until all are read) and by the Career panel when a ribbon or a log line is clicked
    // (CLOSE). Its medal and seal pictures are the owner's (MedalArt.Release on close); the paper is PaperArt's. Bound by Citation.xaml.
    public sealed class CitationViewModel : ViewModel
    {
        public const string PopupOwner = "citation";

        private readonly CampaignSim _sim;
        private readonly Func<int> _more;

        internal CitationViewModel(CampaignSim sim, Award award, Action close, Func<int> more, string owner, bool popup)
        {
            _sim = sim;
            _more = more ?? (() => 0);
            Award = award;
            CampaignState state = sim.State;
            AwardBook book = Awards.Book(state);
            AwardDefinition definition = book.Award(award.AwardId);
            NavyAwards navy = book.NavyOrGeneric(award.NavyId);
            PlayerCharacter player = PlayerCommander.Of(state);
            IssuingBody = (award.Issuer ?? navy.issuer ?? "").ToUpperInvariant();
            Issuance = (award.Issuance ?? navy.issuance ?? "").ToUpperInvariant();
            AwardName = award.Name.ToUpperInvariant();
            RecipientDisplay = (award.Recipient ?? "").ToUpperInvariant();
            RecipientService = (PlayerCommander.NavyOf(state, player)?.name ?? "").ToUpperInvariant();
            CitationBody = Awards.CitationBody(award.Deed);
            PresentationDate = Awards.Date(award.At).ToUpperInvariant();
            // (The mod's wording names the office that signs, not a person: the game's name line left blank, the office at 11 under it, as
            // the game prints a signatory's title.)
            // ((Medals and ribbons are signed by the superior) Signed in ink over the
            // rule: a ribbon or a lesser medal by his direct superior when it was given, his name and office under the pen (Award.SignedBy);
            // a top medal, an ally's award and an older save's by the office, its pen alone and no name (no real office-holder is named).
            string office = (award.Signatory ?? navy.signatory ?? "").ToUpperInvariant();
            SignatureName = award.SignedBy?.ToUpperInvariant() ?? "";
            SignatureTitle = award.SignedBy != null && !string.IsNullOrEmpty(award.SignedAs) ? award.SignedAs.ToUpperInvariant() : office;
            SignatureInk = Geometry.Parse(PenSignature.Scrawl(award.SignedBy ?? $"{office} {award.NavyId}", SignatureWidth, SignatureHeight));
            // ((1.0.1 package 5) "now X / Y": the next offer's real figure, Promotions.NeedNow, as the Career panel's.)
            PointsLine = $"+{award.Points} promotion points" + (award.Kind == AwardBook.Unit ? $" · to {award.UnitNames}" : "")
                         + (Career.On(state) && Awards.Next(state) is var (_, need) ? $" · now {Promotions.Figure(Promotions.Points(state))} / {Promotions.Figure(Promotions.NeedNow(state, need))}" : "");
            MedalImage = definition == null ? null : MedalArt.Load(book, definition.medal, MedalSide, owner);
            SealImage = MedalArt.Load(book, navy.seal, SealSide, owner);
            PaperImage = PaperArt.Picture();
            Ribbon = new RibbonModel(state, award.AwardId, owner, RibbonWidth, RibbonHeight, withArt: MedalImage == null);
            Popup = popup;
            CloseCommand = Command(popup ? "Read the award's citation" : "Close the citation", close);
            // ((Rework M1f-2: portraits a lot larger, for the role play and immersion) The recipient's
            // portrait pinned on the paper, as the Career panel draws it: his picture, else an empty dark frame, NO PHOTO.)
            string file = PlayerCommander.PortraitPath(player?.Portrait, (state.Definition?.commanders ?? CommanderBook.Builtin).PortraitsPath, Game.Session.Saves.MyPortraits);
            Portrait.Picture = file == null ? null
                : player.Portrait.StartsWith(PlayerCommander.MinePrefix, StringComparison.Ordinal) ? Start.MyPortraits.Load(file, out _) : UnitImages.Portrait(file);
            Portrait.Tip = award.Recipient;
        }

        // (Rework M1f-2) The recipient's portrait: 128 x 170, pinned at the paper's top left.
        public Start.PortraitTile Portrait { get; } = new Start.PortraitTile();

        // The pictures' sizes (pixels): the medal as the game shows it (300 x 150 at most), the seal (120), the ribbon drawn in the medal's place.
        public const int MedalSide = 320, SealSide = 160;
        public const double RibbonWidth = 132, RibbonHeight = 40;

        internal Award Award { get; }
        public string IssuingBody { get; }
        public string Issuance { get; }
        public string AwardName { get; }
        public string RecipientDisplay { get; }
        public string RecipientService { get; }
        public string CitationBody { get; }
        public string PresentationDate { get; }
        public string SignatureName { get; }
        public string SignatureTitle { get; }
        // (The pen's strokes over the rule, in a box this size: Core/Sim/PenSignature.)
        public const double SignatureWidth = 210, SignatureHeight = 50;
        public Geometry SignatureInk { get; }
        public string PointsLine { get; }
        public TextureSource PaperImage { get; }
        public TextureSource MedalImage { get; }
        public Visibility MedalVisibility => MedalImage != null ? Visibility.Visible : Visibility.Collapsed;
        public RibbonModel Ribbon { get; }
        public Visibility RibbonVisibility => MedalImage == null ? Visibility.Visible : Visibility.Collapsed;
        public TextureSource SealImage { get; }
        public Visibility SealVisibility => SealImage != null ? Visibility.Visible : Visibility.Collapsed;
        public bool Popup { get; }
        public ICommand CloseCommand { get; }
        public string Footer => Popup ? "The clock is paused until you close it. Your awards are in the Service Record (your name in the top bar)." : "";
        public string CloseText => _more() > 0 ? $"Next ({_more()} more)" : Popup ? "Continue" : "Close";

        private int _shownMore = -1;

        public override void Refresh()
        {
            int more = _more();
            if (more == _shownMore)
                return;
            _shownMore = more;
            OnChanged(nameof(CloseText));
        }
    }

    // ((Rework Q4.4) A ribbon's picture from the game (Kit/MedalArt, held by `owner`): RibbonModel.cs has the rest, so that it runs in the UI tests.)
    public sealed partial class RibbonModel
    {
        internal RibbonModel(CampaignState state, string awardId, string owner, double width, double height, bool withArt = true, int count = 1, string tip = null, ICommand open = null)
            : this(state, awardId, withArt ? Art(state, awardId, owner, width) : null, width, height, count, tip, open)
        {
        }

        private static TextureSource Art(CampaignState state, string awardId, string owner, double width)
        {
            AwardBook book = Awards.Book(state);
            AwardDefinition definition = book.Award(awardId);
            return definition != null ? MedalArt.Load(book, definition.ribbon, (int)Math.Ceiling(width * 2), owner) : null;
        }
    }
}
