/* The findings shown at the top of the Outcomes tab: [headline, text]. Written from the complete runs: 240 wars, each mode
   played by its benchmark player (Theatre Commander 120, Career 120). */
window.FINDINGS = [
  ['The benchmark Theatre Commander wins every war.',
    '120 of 120, in all four campaigns and on every difficulty. He is the always-win player of the first run made more like the human commanders whose saves were compared: battles fought to the end where that pays, carrier strikes flown, the operations they chose.'],
  ['He is still slower than the humans were.',
    'Island by Island on Normal ends on day 61 (56 to 66). A played war of that setting was won on day 9 on the old war-will scale, about day 22 at that pace on today\'s. In Island by Island he wins 65 % of his battles and loses 4 %; the humans won 90 %. He sinks about 500 enemy ships in the whole war; the played war had 542 by day 38, on 1.0.2, which brought in more enemy groups.'],
  ['A Career captain who wins his own battles decides two campaigns of four.',
    'With the benchmark captain his side won 30 of 30 in Red Storm Rising and 29 of 30 in Island by Island, 4 of 30 in Hold the Gap and 0 of 30 in Red Tide. With the first run\'s scripted captain and natural battles it was 22, 15, 0 and 0. Only the battles his own command is in are won for him; the rest of his side fights as the game resolves it.'],
  ['His share of the war is what makes the difference.',
    'His own command is in 23 % of all battles in Red Storm Rising and 20 % in Island by Island, where he wins the war, and in 7 % in Red Tide and 4 % in Hold the Gap, where he does not. He fights 4.0 and 1.8 battles a day in the first two, 1.2 and 0.5 in the others, wins 41 to 61 % of them and loses 3 to 18 %.'],
  ['He is promoted as the played captains were, where he sees action.',
    'First promotion on day 11 in Red Storm Rising and day 13 in Island by Island (medians), day 27 in Red Tide and day 36 in Hold the Gap; the played captains had theirs on day 3 and day 11. He reaches a fleet (third promotion) in 56 of 120 wars and the theatre in 9, so the staff\'s operations now reach him: up to 20 taken in a war, a median of 0 to 5. In 16 of 120 wars he ends back with one task force, having lost a larger command. His promotion points count 1.5 times (Method).'],
  ['Difficulty changes how long a war lasts, not who wins it.',
    'It carries 0.1 % of the win/lose variance (p = 0.52) and 10 % of the variance in length; the campaign carries 29 % and 41 %, the mode 31 % and 7 %, the two together another 29 % and 25 %. Median days, Easy / Normal / Hard, Theatre Commander: Hold the Gap 60 / 47 / 38, Red Storm Rising 56 / 48 / 42, Island by Island 80 / 61 / 48, Red Tide 109 / 123 / 121. Career: 93 / 80 / 67, 68 / 67 / 58, 124 / 106 / 80, 102 / 86 / 72.'],
  ['Operations carried out are worth 76 to 199 war will a war to a Theatre Commander.',
    'He takes 22 to 45 operations a war and carries out 87 to 95 % of those that end; his side gains 76 (Hold the Gap) to 199 (Red Tide) war will from them on average. Of 71 to 178 orders a war he carries out all but one or two. The first run showed the other side of it: every operation failed cost 155 to 237. A Career captain gains 3 to 25 from the few that reach him.'],
  ['Red Tide is the hardest war for the side you play.',
    'The benchmark Theatre Commander needs twice as long there (109 to 123 days), wins 27 % of his battles and loses 17 %. In Career it is lost 30 of 30: the Soviet side wins 17 % of its battles and loses 41 %, and loses 649 ships for 306 of the enemy\'s (medians).'],
  ['Off Japan in Red Tide the game master\'s arrivals are mostly Japanese.',
    'The US share of the groups it brings into Japan Pacific and the Sea of Japan is 25 % in Theatre Commander (95 % interval 23 to 27) and 21 % in Career (19 to 23). They are Japanese ASW and submarine groups first; carrier and battleship groups of any navy are under 1 % of all it brings in.'],
  ['Submarine groups are more than half of what the game master brings in.',
    '54 to 65 % of its arrivals in three campaigns, in both modes, and 36 to 37 % in Red Storm Rising. Submarines stay a median 21 to 24 % of its warships afloat (single wars up to 29 %, one Island by Island Career war 38 %): they are lost or taken off and drawn again.'],
  ['The game master\'s limits hold at the median and are passed in single wars.',
    'Its warships sit at 0.55 to 1.0 times its limit (medians on days 30 and 60). Single wars go up to 1.26 times in Island by Island and 1.04 to 1.12 elsewhere: the limit follows your own warships afloat, so it falls when you lose ships. Its airfield aircraft stay at their limit in Theatre Commander and pass it by up to 11 % in single Career wars.'],
  ['A third to over half of what the game master brings in is lost.',
    'It brings in 859 to 1,345 ships a war (medians by campaign and mode); 325 to 596 are lost and 448 to 913 are taken off the map unseen.'],
];

/* Wars really played, for reference beside the simulated ones: keyed campaign__mode. Figures as the end screen gave them. */
window.REFERENCES = {
  'pacific_1985_red_tide__career': {
    title: 'A played war for reference: Career, Red Tide, build 1.0',
    note: 'A Career war on the 1.0 build (Vitse-admiral Chernyshov, Sea of Japan sector, 4 to 30 May 1985), from its end screen. '
      + 'Build 1.0 started each side at a war will of 400; since 1.0.1 it is 1,000, so lengths are compared per day and scaled. '
      + 'Since 1.0 the enemy also flies about a third of the air missions (1.0.2) and the game master gives the enemy\'s orders itself (1.0.3).',
    days: 27, startWill: 400, willEndOwn: 0, willEndEnemy: 48, battles: 710, won: 183, lost: 237, strikes: 113,
    shipsLost: 309, enemyShipsLost: 221, airLost: 200, enemyAirLost: 263, mine: 100, mineSunk: 96, mineLost: 2, promoted: 2,
  },
};

/* The rebalance trial: the same 240 wars with the trial's rule changes, statistics branch 0c6d0885 (the
   fourth run of the trial, runs-rebalance3), against the runs on 1.0.3 as it is. Shown on the Outcomes tab when the trial's runs are chosen. */
window.FINDINGS_TRIAL = [
  ['What was changed.',
    'War will: a lost base costs more and a lost ship less, a beaten-off enemy landing and a cut sea lane cost will, and an operation failed in an AI commander\'s hands costs almost nothing. '
    + 'Enemy arrivals: one everyday arrival a sea area a day, the kind of group chosen before its size, submarines at a quarter of the weight and surface action groups at double, and in open ocean, where only submarines may come, one arrival in four. '
    + 'Difficulty: losses cost the side you play less on Easy and more on Hard, the enemy the reverse. Career: your own command\'s battles count twice. '
    + 'Land war: smaller odds and dearer attacks, every side makes divisions at a standard rate (Blue one every two days, Red one every three), REFORGER lands 20 divisions in the first week, and a new front gets troops first.'],
  ['Career is no longer decided by the campaign alone.',
    'Hold the Gap went from 4 to 20 wars won of 30 and Red Tide from 0 to 10. Red Storm Rising stays at 30 and Island by Island goes from 29 to 25.'],
  ['Difficulty now decides Career wars.',
    'Wars won on Easy / Normal / Hard, ten each: Hold the Gap 10 / 9 / 1, Red Tide 8 / 2 / 0, Island by Island 10 / 10 / 5, Red Storm Rising 10 / 10 / 10. Before the trial difficulty carried 0.1 % of the win/lose variance. Red Tide on Normal came out 4, 0 and 2 of 10 in three runs of the trial: that setting sits on the edge.'],
  ['Theatre Commander wars last longer, and Hard is no longer the shortest.',
    'Median days went from 47 to 70 in Hold the Gap, 48 to 58 in Red Storm Rising, 61 to 82 in Island by Island and 114 to 135 in Red Tide. Easy / Normal / Hard are now 64 / 76 / 70, 53 / 60 / 64, 81 / 78 / 91 and 112 / 131 / 162; before, Hard was the shortest in three campaigns. The benchmark commander lost 3 of 10 Red Tide wars on Hard, his first losses.'],
  ['The land war is no longer a landslide.',
    'In Hold the Gap Blue held 3 of the Central Front\'s 632 cells on day 30 as Theatre Commander; in the trial it holds 116, and 252 in Career (it starts with 216). In Red Storm Rising Theatre it keeps the 432 it starts with. In Red Tide Korea turned: Blue, the enemy there, holds 260 to 275 of 470 cells on day 30 where it held 97 to 194. Island by Island\'s Korean line stands where it stood.'],
  ['About half to two thirds fewer enemy submarine groups.',
    'They arrive at 1.3 to 2.7 a day where it was 3.2 to 7.0. Surface groups arrive about as often as before in three campaigns and a quarter less often in Red Storm Rising, so the enemy brings fewer groups in all. Carrier and battleship groups stay rare, 0.01 to 0.08 a day.'],
  ['Fewer battles in three campaigns, not in Red Tide.',
    'Ship-on-ship battles a day: Hold the Gap 12.0 → 9.2 (Theatre Commander) and 12.4 → 11.2 (Career), Red Storm Rising 11.5 → 8.9 and 10.6 → 9.3, Island by Island 5.5 → 4.4 and 5.0 → 4.4. Red Tide stays at 7 and 9, and has another 9 to 10 battles a day without ships on both sides, mostly land-based aircraft meeting ships, which nothing in the trial touches.'],
  ['More US groups off Japan in Red Tide.',
    'The US share of the groups brought into Japan Pacific and the Sea of Japan rose from 25 to 40 % in Theatre Commander and from 21 to 35 % in Career.'],
  ['Not solved: the Central Front in a Red Storm Rising Career.',
    'Blue still loses it: 85 of 632 cells on day 30 (8 before). The cause found is the allied bases\' rail strikes in Career, which cut Blue\'s rail about 30 times in the first 30 days against one or two in Theatre Commander (first run of the trial). The trial leaves that rule as it is.'],
];

/* Before → after, a row a campaign and mode: [1.0.3 as it is, the trial]. From the run files of the two sets (runs, runs-rebalance3):
   wars won by the side you play, median days, battles a day with vessels on both sides, the enemy's groups arriving a day (submarine
   templates; escort, surface action and capital templates), Blue's cells on the main land front on day 30 (mean over the 30 wars). */
window.COMPARE = {
  note: 'Ship-on-ship: battles with ships or submarines on both sides. Surface groups: escort, surface action and capital groups. '
    + 'Main land front: the Central Front in the Atlantic campaigns (Blue starts with 216 cells in Hold the Gap and 432 in Red Storm Rising), Korea in the Pacific ones (123 in Island by Island, 206 in Red Tide); '
    + 'you play Blue in Hold the Gap and Island by Island, Red in the other two.',
  rows: [
    { c: 'atlantic_1972_hold_the_gap', m: 'buy', won: [30, 30], days: [47, 70], battles: [12.0, 9.2], subs: [7.0, 2.7], surface: [3.1, 2.9], front: { total: 632, day30: [3, 116] } },
    { c: 'atlantic_1972_hold_the_gap', m: 'career', won: [4, 20], days: [80, 96], battles: [12.4, 11.2], subs: [4.2, 2.2], surface: [3.1, 2.6], front: { total: 632, day30: [41, 252] } },
    { c: 'atlantic_1972_red_storm_rising', m: 'buy', won: [30, 30], days: [48, 58], battles: [11.5, 8.9], subs: [3.9, 1.5], surface: [6.2, 4.6], front: { total: 632, day30: [219, 432] } },
    { c: 'atlantic_1972_red_storm_rising', m: 'career', won: [30, 30], days: [64, 54], battles: [10.6, 9.3], subs: [3.7, 1.3], surface: [6.0, 4.4], front: { total: 632, day30: [8, 85] } },
    { c: 'east_asia_1985', m: 'buy', won: [30, 30], days: [61, 82], battles: [5.5, 4.4], subs: [4.5, 2.2], surface: [2.2, 2.2], front: { total: 470, day30: [173, 179] } },
    { c: 'east_asia_1985', m: 'career', won: [29, 25], days: [108, 104], battles: [5.0, 4.4], subs: [3.7, 2.0], surface: [2.0, 1.8], front: { total: 470, day30: [181, 188] } },
    { c: 'pacific_1985_red_tide', m: 'buy', won: [30, 27], days: [114, 135], battles: [6.6, 7.1], subs: [3.2, 1.8], surface: [1.8, 1.9], front: { total: 470, day30: [194, 260] } },
    { c: 'pacific_1985_red_tide', m: 'career', won: [0, 10], days: [89, 101], battles: [8.5, 9.2], subs: [3.9, 2.0], surface: [2.4, 2.3], front: { total: 470, day30: [97, 275] } },
  ],
};
