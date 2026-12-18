using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Geo;

namespace DynamicCampaignMod.Core.State
{
    // ((Rework M1b, Career mode) The player's career in Career mode, saved with the
    // campaign (CampaignState.CareerProgress; empty in an older save and in Theatre Commander, where nothing reads it): his rank (it decides his
    // post's level, Sim/Career.LevelOf, his title and, from Vice Admiral, the shipyard's tiers), the promotion points a relief took back, his
    // flagship (a hull: the post's flagship group is the task force she sails in, CampaignSim.FlagshipId), where he was, the papers waiting for him (a promotion's offer of posts, a relief's notice), queued in order. Sim/
    // Promotions writes it.
    internal sealed class CareerState
    {
        // His rank: an index into campaign.json "ranks", 0 Captain ... 5 Fleet Admiral.
        public int Rank;
        // Multipliers chosen at campaign setup. Older saves start at the standard pace.
        public double PromotionDays = 1, PromotionPoints = 1;
        // (A relief sets his points to the new rank's threshold.) The promotion points a relief took back: his awards are all kept
        // (the ribbon rack and the record), his promotion points are their sum less this (Sim/Promotions.Points).
        public int PointsForfeited;
        // His flagship (Hull.Id, 0: none, an air base's post or a command without a ship) and the post she was chosen for (CommandNode.Id).
        // (FlagshipPostId -1: relieved with no post free, he waits for one.) Her name, for the paper when she is sunk.
        public int FlagshipHullId, FlagshipPostId;
        public string FlagshipName;
        // ((1.0.1 package 7, item 5: anytime, kept) The task force he made her his flagship in (Make flagship on her card,
        // Sim/Promotions.MakeFlagship): his choice, kept through promotions and new posts while she stays in that group and in his command;
        // 0: none, the flagship worked out as before (the largest ship). 0 in an older save.
        public int FlagshipChosenIn;
        // (No losses counted: the "40 % of the command's warship value lost in 72 h" relief is removed for now.)
        // Papers for him, the oldest first (a promotion's waits for his choice; a relief's or a reassignment's has been applied and is read).
        public readonly List<CareerPaper> Papers = new List<CareerPaper>();
        public int NextPaperId = 1;
        // When he was last relieved.
        public DateTime LastRelief;
        // (Where he was at the last look (his flagship's group, else his post's place): "the nearest" post once his task
        // force is gone. And Seeded: his rank read once from his post's level (an older TEST save, Career before M1b: Sim/Promotions.Tick).)
        public GeoPoint? LastAt;
        public bool Seeded;
        // ((Rework G4) The post and rank his Admiralty orders were given for (Sim/Admiralty.CareerPostChanged): a promotion keeps
        // those under way, a relief or a reassignment withdraws them at no cost. 0: none looked at yet.)
        public int OrdersPostId, OrdersRank;
        // ((Rework G4: a promotion can be declined at no cost and comes back after another step of points earned since
        // declining; accepting gives one rank and the next offer waits a full step) The promotion points the next offer waits for beyond its
        // rank's threshold (Sim/Promotions.Tick): set by a decline and by a promotion taken, cleared by a relief. 0: the threshold alone.
        public int NextOfferAt;
        // ((Rework G6: the end of the war's "Your career") The highest rank he held (Sim/Promotions.Choose: 0 in an older save, read with
        // his rank now: WarEndPage), and the points his granted requests cost (Sim/Admiralty.Grant).
        public int HighestRank, RequestPoints;
        // (The ships in his task force at the last look before a loss (a task force's post only; 0: none, an
        // older save): a relieved Captain's new task force is no bigger (Sim/Promotions.ReliefPost).)
        public int PostShips;

        public CareerPaper NextPaper => Papers.FirstOrDefault();
        public CareerPaper PendingOffer => Papers.FirstOrDefault(p => p.Kind == CareerPaperKind.Promotion);
    }


    internal enum CareerPaperKind
    {
        Promotion,
        Relief,
        // (His air base fallen to the enemy: another post at his rank, not a relief.)
        Reassigned,
    }

    // A paper: a promotion (to Rank, its offers, the default one) or a relief (to Rank, why, the post he was given: Offers[0]).
    internal sealed class CareerPaper
    {
        public int Id;
        public CareerPaperKind Kind;
        public DateTime At;
        public int Rank, FromRank;
        public string Why;
        public readonly List<PostOffer> Offers = new List<PostOffer>();
        public int Default;
    }

    // A post on offer: its level, the node it is (a sector, a fleet, the Theatre, a task force; 0 for a task group to be formed), the task
    // forces a task group would be formed from (his own first) and the sector it forms in, its name and its line on the paper.
    internal sealed class PostOffer
    {
        public CommandLevel Level;
        public int NodeId;
        public readonly List<int> MoverIds = new List<int>();
        public string SectorId;
        public string Name, Line;
    }
}
