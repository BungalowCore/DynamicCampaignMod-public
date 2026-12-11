# Testing the battle AI (package G)

Eight canned battles that put the battle AI (packages A-L, and the allied battle AI) to work in a few minutes, and a report of what its commanders decided. They are
fought on a **copy** of the campaign: nothing of them comes back (no losses, renown, stocks, intel or battle report), and the campaign
map returns as it was.

## Running one

The test battles are developer tools: they are only in a Debug build (`dotnet build -c Debug`, README "Developer tools"), never in
the Release build players get.

1. On the campaign map, open **Options** (below the drawing tools), **Technical**, tick **Developer: Battle AI test battles**, then press
   **Battle AI tests...**.
2. The list shows each battle, what it puts to work (for the side the computer has in this campaign), and where this campaign fights it with whose forces. **Day** fights it at 13:00 local
   time, **Night** at 01:00; the weather is always fair (a few clouds, sea state 2). A battle this campaign can't stage is greyed; hover
   its buttons for why.
3. The new Battle AI must be on (Options, Battles and saves) and no contact waiting. An autosave of the campaign is made first, "Autosave before a Battle AI test", in one slot of its own written over by the next test: it never pushes your own autosaves out.
4. The battle loads as any other; its name and briefing say BATTLE AI TEST. Play it as long as you like (time compression is fine), then
   leave by the debrief's **Exit** (its question says nothing is brought back).
5. Back on the map, the **Battle AI test report** opens: how it was set up and ended, each commander's decisions counted, the fallbacks,
   the last 40 lines, and where the whole log went:
   `ai-test-reports\<battle>-<date>-<time>.txt` in the mod's user-data folder (beside its `options.json`, under the game's
   `AppData\LocalLow` folder; the report shows the exact path). Send that file, with the game's `LogOutput.log` if something went wrong.

Your side is the campaign's: in East Asia 1985 you have the US/Japanese side of each battle, in Red Tide the Soviet/Chinese side, so the
other side's commanders are the ones tested (in Red Tide: the US carrier's decks, the convoy and its escorts, the landing group, the
JMSDF's hunt). Only the Pacific theatre has sea points for them (Atlantic 1972 is not yet playable).

## The battles and what to look for

### Carrier group vs a Soviet combined strike (Sea of Japan, 40.5N 134.5E)

Yours (East Asia 1985): a carrier group (Nimitz or Kitty Hawk, two cruisers, Kidd, Spruance, Perry). The computer's: a Kirov group (Kirov,
Slava, Sovremenny, Udaloy) 140 nm north-west sent at you, (package H) a lighter Sovremenny group (Sovremenny and two Krivaks) 140 nm
west-north-west, 70 nm from it, an Oscar 80 nm west, a Bear-D 170 nm north shadowing you, ten Backfires ready at Knevichi (200 nm).

- **Salvos (B):** the Soviet missiles arrive together: the report's "planned arrival spread" stays within a minute or two, and the salvo
  is sized to swamp your air defence (its "N missiles (M to swamp its air defence)"). The Soviets hold fire to mass a first salvo (up to
  20 minutes), but a group that sees a missile coming fires at once. The Oscar fires its part with the ships.
- **Spotter and strikes (C):** the Backfires go when the Bear-D holds you; a strike is called back when its target goes stale. Their
  missiles join the ships' time on target.
- **Postures (A):** the Kirov group closes by its odds; hit hard or missiles spent, it withdraws ("Close -> Withdraw"); no flip-flopping
  within 8-10 minutes.
- **Side plan and formations (H):** "side plan: Kirov group: main effort"; the Sovremenny group either supports it (it closes only once
  the Kirov group closes, never nearer you than 5 nm inside the Kirov group's range), or, both too weak alone, the two "concentrate at"
  a rendezvous between them and then "sail in company", or (with a spare group) it feints 90 nm off on another axis, radiating, and
  leaves as soon as it is attacked. Each group's escorts are re-stationed on the threat axis ("stations on the threat axis": an AAW
  ship out toward your air, the ASW ships ahead), not again for small wobbles, never during a defensive turn. In Red Tide, the US
  carrier's escorts: the Ticonderoga 4 nm out toward the threat, no picket of its own while the decoy picket is out, the ASW ships 6 nm
  ahead.
- In Red Tide (the US carrier is the computer's), **decks (F):** an E-2C up (two once it knows of you), two pairs of F-14s on the barrier
  CAP toward the threat, Tomcats on deck alert scrambled when your raid shows (one per raider), reliefs launched before bingo; the E-2C
  backs off at full speed when your fighters close and goes back after; its fighters go for the Bear-D ("kill the archer").

### Convoy vs Kilos (Philippine Sea, 28N 137E)

Yours: five merchants and three escorts (Spruance, Perry, Knox) sailing west. The computer's: three Kilos lying 22-30 nm ahead in ambush.

- **Submarines (D):** the Kilos lie quiet ("Patrol", slow, no sprint) until the convoy closes, then approach on intercept geometry
  and fire two or three torpedoes on their own sonar's identification, then evade.
- **In Red Tide (D, E):** the computer's escorts start a hunt on a contact or a torpedo datum ("hunt 1 (US) on ..."), launch their
  helicopters for it, keep the convoy leash (12 nm), give the hunt up after the doctrine's time; the convoy turns together.

### Landing vs PLAN missile boats (off Yulin, Hainan, 17.3N 109.6E)

Yours: a landing group (Austin, two Newports, Spruance, Perry) heading for Yulin. The computer's: four Houku and four Huangfeng boats 22 nm
ahead on both bows, a Luda 30 nm ahead, all sent at you.

- **Missile-boat dash (A, E):** the boats close at full speed and fire as a pack, not one by one ("salvo ... (PLAN)"), then turn away.
- **Small groups by their odds (A):** the Luda doesn't charge a superior group alone; a beaten boat group withdraws.
- In Red Tide: the landing group's escorts turn to meet the missiles (**defensive helm**, "turns to ..., the missiles coming from ...").

### A submarine vs a JMSDF hunt (east of Honshu, 38N 143.5E)

Blue: a JMSDF ASW group (Haruna, two Hatsuyukis, a Takatsuki) with four P-3Cs at Misawa (190 nm). Red: a Victor III 20 nm ahead.
In East Asia 1985 the hunters are yours and the computer's Victor III is sent at you; in Red Tide the Victor III is yours and the
computer hunts it.

- **Submarine (D), East Asia 1985:** the Victor approaches with sprint and drift (its telegraph rising and falling), attacks within
  torpedo range on its own sonar, goes quiet and evades when hunted.
- **ASW (D), Red Tide:** a contact or a torpedo datum starts a hunt; Haruna's and the destroyers' helicopters dip round the datum, P-3Cs
  from Misawa lay sonobuoy lines and attack on a live track; a hunt with nothing held for 90 minutes (the JMSDF's doctrine) is given up.

### Surface action (Philippine Sea, 25N 135E)

Yours: a US surface group (Ticonderoga, Kidd, two Spruances, Perry). The computer's: a Soviet group of like strength (Slava, two
Sovremennys, Udaloy, Krivak II) 120 nm north, sent at you. No aircraft.

- **Postures (A):** it closes, stands off out of your reach or shadows by its odds and doctrine; it keeps a posture for 8-10 minutes; it
  withdraws at a tenth of its missiles left or badly hurt.
- **Emissions and decoys (A, E):** radars silent while it closes unseen, on when it fires; a radiating decoy picket put out on the threat
  bearing, the rest silent.
- **Salvos (B):** massed and timed to arrive together; re-strikes only after the first salvo has arrived.

### Landing group with a Kiev vs your carrier group (Korea Strait, 34.3N 129.3E; package L2)

The second in-game test's battle. The computer's (East Asia 1985): the Pacific Fleet Landing Group, a Kiev leading two or three
landing ships (Ivan Rogov, Ropuchas), a Kara, an Udaloy and a Krivak II, sent to land at the port of yours nearest the sea point
(Sasebo); yours: a carrier group (Kitty Hawk or Nimitz, Ticonderoga, Spruance, Perry) 150 nm south-south-west. In Red Tide the landing is
yours and the carrier group the computer's.

- **The landing's posture (L2):** it presses on for its beach while nothing strong can reach it; once your group (or your strike's
  ships) can and the odds are poor it holds just outside your reach ("holds out of reach of ...") and waits there; still held off an
  hour after it first was it turns home, as it does at once with half its landing ships lost (after the battle the campaign's landing
  gives that beach up and regroups). A report of you alone never holds it off: it may sail round your reported reach ("presses on ...
  round the ... reach"). It never closes on anything.
- **Stations (H, L2):** the landing ships in the centre, the picket toward the most dangerous axis (your carrier group if its side has
  word of it), its ASW helicopters on the submarine axis once one is known.
- **The Kiev's air (C, F, L2):** its CAP on the most dangerous axis, not merely the nearest aircraft; its AEW and patrol stations on axes
  of their own ("AEW on ..., patrol stations on ..."); its searches with its Ka-25Ts or Ka-27s rather than radarless Yak-38s, toward your
  bases or where its intelligence reported you, never at your true start; its fighters sent to identify an unknown aircraft within
  60 nm ("goes to identify an unknown air contact"; a minute later "... is in state IdentifyAirContact (off its CAP station)" shows it
  took; one CAP pair stays on station); a search meeting your ship identifies it, then shadows it from outside its air
  defence, then goes home. No strike from the Kiev once it no longer leads its formation or sinks; its CAP aimed afresh when it leads
  again.
- **The way (L1):** round Tsushima and the Goto islands on deep water.

### Your Soviet SAG vs a US carrier group (Philippine Sea, 25N 135E; package L2, sides swapped)

Played from red in East Asia 1985 as in Red Tide: the test's copy of the campaign makes red your side for this battle only (the
campaign itself is never touched; the log says "sides swapped for this test only"). Yours: a Soviet SAG (Kirov or Slava, Sovremenny,
Udaloy, Krivak II). The computer's: a US carrier group (Nimitz or Kitty Hawk, Ticonderoga, Spruance, Perry) 200 nm south with its whole
air wing (E-2C, F-14, A-6, EA-6B, S-3, SH-3 or SH-60) sent at you, and an SSN 60 nm off.

- **The US Navy's decks (F):** an E-2C up, F-14 CAP on two axes (the US Navy's split, now by the danger-weighted axes), Alert 5 Tomcats
  scrambling at your missile carriers, every station relieved before bingo.
- **Strikes (C, J, K):** escorted Alpha strikes on your SAG with EA-6Bs jamming from their orbits and HARMs fired ahead of the strike.
- **Salvos (B):** Harpoons (and Tomahawks where the hulls carry them) massed and timed with the strike.
- **OTH targeting (L2):** with only a stale or ESM-only track on you, an SH-60 or SH-2 goes out toward you short of your SAMs ("over-the-
  horizon targeting for ...") and orbits there, backing off when your fighters close.
- **Identification (L2):** its fighters go to identify what it doesn't know (an aircraft it holds unclassified) within 60 nm.
- **Postures and the SSN (A, H, D):** its escorts' stations on the threat axis; the SSN closes with sprint and drift.

### Your destroyers beside an allied cruiser group and an allied carrier (Philippine Sea, 25N 135E; allied battle AI, package 2)

The one battle with allies (`allied-action`). Always played from blue, in East Asia 1985 as in Red Tide (the copy's sides swapped for
this battle only). Yours: a destroyer division (two Spruances, a Perry). Under other commanders, fighting beside you: an **allied
cruiser group** (Ticonderoga, Kidd, Spruance) 25 nm east on a hunt, and an **allied carrier group** (Kitty Hawk or Nimitz, Belknap,
Spruance, Perry) 40 nm south on a patrol. The computer's: a Soviet surface group (Slava, two Sovremennys, Udaloy, Krivak II) 120 nm
north sent at your destroyers. The allies are marked by the scenario itself (no Career campaign needed); they are a side of their own
in the game ("Allied forces") only with the Battle AI on and a game version with named sides, else they are yours to order (the log
says which).

- **A side of their own:** the two allied groups show as friends of another side, share their contacts with you ("Shared from Allied
  forces") and take no order of yours. On the deployment screen you still place them.
- **Led by the battle AI:** they manoeuvre by themselves (postures by their odds, their ways planned round shallows), mass their
  salvos on the Soviet group and hunt a submarine's datum. The allied carrier flies its own AEW, CAP, searches and strikes.
- **Never at you:** no allied missile, aircraft or torpedo is ever sent at one of your ships or aircraft, and none of yours shows as
  a contact of theirs. A line "Allied battle AI: ... refused: ... is not of a side hostile to ..." in the log is a defect: report it.
- **In the log:** the allied commander's lines start with `Allied battle AI:` (the enemy commander's with `Battle AI:` as ever). The
  test report and the battle report's enemy intentions count the enemy's lines alone, so read the allies' in `LogOutput.log` or the
  test's log file. The look's perf line names the allied side's parts "allied picture", "allied plan", "allied air" and so on.
- **The enemy's commander** fights three groups under two commands: it should treat the allied groups as it treats yours.

### Package J: base strikes, SEAD, weather and night (in the battles above, or a campaign battle)

There is no canned battle of its own; these show in the test battles and in campaign battles with the Battle AI on.
- **SEAD (carrier battle, Red Tide: the US carrier is the computer's):** a strike at your Kirov or Slava group while their radars are on
  takes "N SEAD usn_fa-18a (usn_agm-88a)" in its strike line; "strike N's SEAD: 2 aircraft to hold ..." then "... fire 2 usn_agm-88a each at
  the Slava's radars at X min, arriving 60 s before the strike's weapons"; with your radars off at that minute, "holds fire" and no shot.
  In East Asia 1985 the Soviet Su-24s (Kh-58) do it if a field in the battle holds them; with none aboard, "no anti-radiation loadout
  aboard its decks" once.
- **A strike on your field (a campaign battle within 300 nm of one of your airfields with aircraft on it):** "strike N (Soviet) on the
  <field>: ... (Strike, bombs) ... an airfield, it threatens the fleet (...)"; a field none of your aircraft has been seen using is never struck; the US Navy strikes one in use beyond 200 nm only once none of your
  ships is in reach. After the battle the field's runway is out as for any damage to it.
- **Weather (campaign battles: the test battles are drawn in fair weather):** in fog or rain a search's line ends "...: searches every
  N min, 3 up"; above sea state 6 (US) or 5 (Soviet), "ASW: hunt N on ...: no helicopters (sea state 7, ...)" and the helicopters up
  sent home; no missile-boat dash above sea state 4 (a winter monsoon battle in the north).
- **Night (campaign battles: the test battles start at 13:00 or 01:00, too far from dusk):** by day within 90 min (Soviet), 2 h
  (coastal) or 3 h (PLAN) of dusk (the game's own sun, 6 degrees down), unseen missile boats "lie in wait for darkness in N min" and dash at nightfall; a Kilo or a
  PLAN Romeo "waits for darkness", three times its firing range off.
- **Enemy intentions:** after any played campaign battle with the Battle AI on, the battle report on the map shows "ENEMY INTENTIONS"
  (3-8 lines: its biggest salvo, strikes and SEAD, submarine attacks, dashes, waits for darkness, feints, scouts lost, withdrawals). Test
  battles have their own report instead.

### Package K: electronic warfare (in the battles above, or a campaign battle)

- **Scouts radiate (Red Tide or East Asia, a Bear-D spotter or a carrier's S-3s):** "air: scout wp_tu-95rt: radar on (its radar is its
  targeting: on the whole time)" once; an S-3 "radar on (US Navy: radar sweeps of 1 min every 5 (on/off; not logged again))" once, its
  radar seen going on and off in the game's sensor view; from a silent carrier group "radar off (US Navy: N nm from <group>, silent:
  its radar off until 50 nm out ...)" until 50 nm out; AEW unchanged.
- **Stand-off jamming (carrier battle, the US carrier the computer's, or a Soviet raid with Tu-16Ps on a field in the battle):** the
  strike line ends "..., 2 stand-off jammer(s) usn_ea-6b (held for 15 min at most)" with "jamming (US Navy): 2 usn_ea-6b, ..." in its
  reason; "air: strike N launches: its 2 jammer(s) up" (or "its hold run out") before it launches; "strike N's jammers: 2 to their
  orbits off <target> (...)" once; "strike N's jammers: 2 jam at ... (the raid N min from its launch point ...)"; your ships' radar
  screens show the jamming strobes from them; "... off and home" with the strike. No "JammerAttack" support strike of the game's own.
- **Being jammed (your EA-6Bs or Tu-16Ps jamming the computer's ships):** its silent group's "<group>: radars on (...: jammed (N strobe(s) on
  ...): a raid warning ...)"; its deck plan's note "deck plan: <deck>: a raid (jammed: N strobe(s) on N bearing(s) ...)"; its CAP's
  line "... a jamming strobe on bearing NNN (taken 60 nm out); its CAP pushed out along it to burn through (N fighters up)", or "a
  jammer cross-fixed N nm off" with two ships jammed from apart.
- **Radar-off attack (a Soviet SAG or SSGN with your ship radiating beyond its radar's sight, held on ESM only):** "salvo N (Soviet) on
  <ship>: ... held by ESM alone (heard, not seen): N at most, fired at its ESM fix ..."; the group's "<group>: radars silent (...: its radars off for
  its salvo on <ship>, held by ESM alone ...)" until it fires; "... fires N <missile> at its ESM fix (held by ESM alone)".
- **Ships' jammers:** with your aircraft within 60 nm (Soviet 80), "<group>: <ship> jams toward ... (an air contact N nm off ...)", then
  "<ship>'s jammer off (no raid nor missile for 2 min ...)"; a US decoy picket "jams toward the threat ..., its carrier silent".

## Reading the report

- Each commander (surface groups, salvos, air, decks, submarines, ASW) has its count of decisions; "no decisions logged" for one that
  should have acted is worth a look at the file.
- **Fallbacks and orders not taken:** "commanders handed back to the game" means a part of the battle AI failed and the game's own
  behaviour took over (the line says which); "orders the game did not take" are launches or attacks the game refused (they are tried
  again). Both are bugs to report, with the file.
- The file has every line the mod logged during the test, in order, after the counts.
