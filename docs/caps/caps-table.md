# Historical ship-class caps

Rule: limit = hulls of the class in service navy-wide in the campaign year (1985 for both Pacific campaigns, 1972 for Atlantic). Applies to player and AI; counted = ships afloat on that side + ships on order; a sunk ship frees its slot.

Decisions:

1. **Cut-off: in commission at any time during the campaign year** (commissioned on or before 31 Dec, not decommissioned/lost/transferred before 1 Jan; ships in refit count). Where the count on the campaign start date differs, the note says so.
2. **Paper / anachronistic classes keep the game's numbers** (conf. "game numbers (decided)"): Orel 3 (current campaign.json max), Alaska CGN 4 (the game's named hulls), Jianghu III 3 (0 in service in 1985 by the game's dates, so the game's total named hulls), Grisha III in 1972 34 (the game's named hulls, all in service in 1972 by its dates).
3. **Variants share one pool** (column **pool**; every entry of a pool carries the pool's total as its limit and the mod caps the pool, not each entry; start-only members count too): `ohp85` OHP short + long hull 46, `spruance85` Spruance ASROC + ABL 31, `adams85` Adams Mk-13 + Mk-11 (start-only) 23, `adams72` Adams Mk-11 + Mk-13 23, `la85` Los Angeles Flight I + the 1985 VLS boats 33 (single entry), `kashin85` Kashin-mod + Kashin (start-only) 19. Pool rule: the game splits one NATO class into fit/sub-series variants (same class name). Not pooled because NATO counts them as separate classes: Krivak I/II, Tarantul I (export `_re`)/II, Osa I/II, Petya II/III, Victor I/II/III, Charlie I/II, Jianghu I/II/III; other variant ids (Knox `_72`/`_84`, Belknap, Sturgeon, Takatsuki, LA `_76`, Spruance VLS) never meet in the same campaign.
4. **Only hulls flying the entry's nation count, and named stand-ins never count** (Midway CV-41 as Kitty Hawk, Shirane DDH-143 / Kurama DDH-144 as Haruna, every allied ship on a US/Soviet/Japanese/Iranian/... unit id). Real hulls of the class missing from the game's name list (e.g. Soviet K-numbers, Garcia DE-1040) do count.
5. Takatsuki 4 (whole class); Petya III 18 (stand-in for Soviet Petya I; real Petya I count 16 in 1985 and 19 in 1972, see notes).
6. Every low/medium row was checked on the web; the source URL is in the notes. Rows still **low** have no reliable source (Osa II 1985, Kazbek 1985).
7. Real hull names for classes whose game name list (in service that year) is shorter than the cap: `names.csv` (in_game = the exact display string exists in the game's vessel_names.ini; used = false marks game names that must not be used, i.e. the game's Prj 1124M names for Grisha III 1985).
8. Grisha III 1985 = 26 (decided, medium): NATO Grisha III = the later Prj 1124 series; the game's 1124M (Grisha V) names are replaced by the 26 real hulls.

Columns: **limit** = cap (pool total for pooled entries). **at start** = hulls of that unit id in the campaign's starting `forces` on that side flying the entry's nation, stand-ins excluded (pool start in the notes). Convoy escort templates, AI templates and replenishment pools are not counted. **conf.** = confidence in the historical number (or "decided"/"game numbers (decided)" for decided rows).

Current `max` in campaign.json: Kirov 3 (proposed 2), Orel 3 (both Pacific campaigns), Alfa 1 (Atlantic).

## East Asia 1985 ("Pacific 1985", start 1985-06-01, year 1985)

### Blue

| unit id | class | nation | limit | pool | at start | conf. | source / notes |
|---|---|---|---:|---|---:|---|---|
| `usn_ff_knox_84` | Knox-class FF | US | 46 |  | 6 | high | FF-1052..1097 all in commission 1985 (decoms from 1991). Game lists 46. |
| `usn_ffg_oliver_hazard_perry` | Oliver Hazard Perry-class FFG (short hull) | US | 46 | `ohp85` | 1 | high | POOL ohp85 (short + long hull) = 46: USN FFG-7..56 minus RAN FFG-17/18/35/44; Elrod May 85 Ford Jun 85 Carr Jul 85 Simpson Sep 85 (43 on 1985-06-01); Reuben James Mar 1986. Game in-service names 25 short + 21 long = 46. https://en.wikipedia.org/wiki/Oliver_Hazard_Perry-class_frigate Pool start: 1. |
| `usn_ff_garcia` | Garcia-class FF | US | 10 |  | 0 | high | All 10 in commission (decom 1988-89). |
| `usn_ffg_brooke` | Brooke-class FFG | US | 6 |  | 0 | high | All 6 in commission (decom 1988-89). |
| `usn_phm_pegasus` | Pegasus-class PHM | US | 6 |  | 0 | high | Pegasus 1977 + 5 in 1981-82. |
| `usn_ddg_adams_late` | Charles F. Adams-class DDG (Mk-13) | US | 23 | `adams85` | 1 | high | POOL adams85 = DDG-2..24 (Mk-11 usn_ddg_adams_early is start-only: Towers DDG-9 counts in the pool); first decommissionings 1989. Game names 13 + 10 = 23. https://en.wikipedia.org/wiki/Charles_F._Adams-class_destroyer Pool start: 2. |
| `usn_ddg_coontz` | Farragut (Coontz)-class DDG | US | 10 |  | 0 | high | All 10 in commission (decom 1989-94). |
| `usn_dd_spruance` | Spruance-class DD (ASROC) | US | 31 | `spruance85` | 2 | high | POOL spruance85 (ASROC + ABL) = DD-963..992 + Hayler DD-997 (1983); none decommissioned before 1998. Game in-service names 25 + 6 = 31. https://en.wikipedia.org/wiki/Spruance-class_destroyer Pool start: 2. |
| `usn_ffg_oliver_hazard_perry_longhull` | Oliver Hazard Perry-class FFG (long hull) | US | 46 | `ohp85` | 0 | high | POOL ohp85 with the short hull (46 total; see short-hull row). https://en.wikipedia.org/wiki/Oliver_Hazard_Perry-class_frigate Pool start: 1. |
| `usn_cg_leahy` | Leahy-class CG | US | 9 |  | 1 | high | CG-16..24 all in commission. |
| `usn_cg_belknap` | Belknap-class CG | US | 9 |  | 1 | high | CG-26..34; Belknap recommissioned 1980-05-10 after the 1975 collision. Game lists 8 (Belknap CG-26 missing: name row). https://en.wikipedia.org/wiki/USS_Belknap_(CG-26) |
| `usn_ssn_permit` | Permit (Thresher)-class SSN | US | 13 |  | 0 | high | 14 built minus Thresher (lost 1963). |
| `usn_ssn_sturgeon` | Sturgeon-class SSN | US | 37 |  | 3 | high | All 37 commissioned 1967-75; first decommissionings 1990s. Game lists 36 in service (Lapon SSN-661 has a broken ServiceDate 1980/1972: name row). https://en.wikipedia.org/wiki/Sturgeon-class_submarine |
| `usn_ddg_kidd` | Kidd-class DDG | US | 4 |  | 1 | high | 1981-82. |
| `usn_dd_spruance_abl` | Spruance-class DD (ABL Tomahawk) | US | 31 | `spruance85` | 0 | high | POOL spruance85 with usn_dd_spruance (31 total). https://en.wikipedia.org/wiki/Spruance-class_destroyer Pool start: 2. |
| `usn_cgn_california` | California-class CGN | US | 2 |  | 0 | high | California + South Carolina. |
| `usn_cgn_long_beach_83` | Long Beach CGN | US | 1 |  | 0 | high | Single ship. |
| `usn_cv_forrestal_75` | Forrestal-class CV | US | 4 |  | 0 | high | Forrestal Saratoga Ranger Independence (two of them in SLEP during 1985). |
| `usn_ssn_los_angeles` | Los Angeles-class SSN Flight I | US | 33 | `la85` | 2 | high | POOL la85 (single entry: Flight I + the 1985 VLS boats Providence SSN-719 Jul 85 and Pittsburgh SSN-720 Nov 85) = SSN-688..720 (30 on 1985-06-01); Chicago Sep 1986. Game lists 25 in service (dates SSN-694..699 wrongly 1986-87): 8 names in names.csv. https://en.wikipedia.org/wiki/Los_Angeles-class_submarine Pool start: 2. |
| `usn_cg_ticonderoga` | Ticonderoga-class CG | US | 3 |  | 0 | high | Ticonderoga 1983 Yorktown 1984 Vincennes Jul 1985 (2 on start date); Valley Forge Jan 1986. https://en.wikipedia.org/wiki/Ticonderoga-class_cruiser |
| `usn_cgn_virginia` | Virginia-class CGN | US | 4 |  | 0 | high | 1976-80. |
| `usn_cgn_alaska` | Alaska-class CGN (paper) | US | 4 |  | 0 | game numbers (decided) | Paper class (CSGN/CGN-42 never built). Decision: the game's 4 named hulls (3 in service by game dates 1985; all 4 kept in names.csv). |
| `usn_cv_america_79` | America CV-66 | US | 1 |  | 0 | high | Single ship. |
| `usn_cv_kitty_hawk` | Kitty Hawk-class CV | US | 2 |  | 1 | high | Kitty Hawk + Constellation (JFK and America are separate). Stand-in at start: Midway CV-41 on this unit id never counts. |
| `usn_bb_iowa` | Iowa-class BB | US | 2 |  | 0 | high | New Jersey 1982 Iowa 1984; Missouri May 1986; Wisconsin 1988. https://en.wikipedia.org/wiki/Iowa-class_battleship |
| `usn_cvn_enterprise` | Enterprise CVN-65 | US | 1 |  | 0 | high | Game data: ServiceDate 1967/1978, so the game thinks she is out of service in 1985 (in commission 1961-2012): name row in names.csv. https://en.wikipedia.org/wiki/USS_Enterprise_(CVN-65) |
| `usn_cvn_nimitz` | Nimitz-class CVN | US | 3 |  | 0 | high | Nimitz Eisenhower Carl Vinson (1982-03-13); Theodore Roosevelt Oct 1986. Game lists 2 hulls, 1 in service 1985 (Eisenhower dated 1987, Vinson commented out): 2 names in names.csv. https://en.wikipedia.org/wiki/Nimitz-class_aircraft_carrier |
| `usn_lst_newport` | Newport-class LST | US | 20 |  | 3 | high | All 20 in commission. |
| `usn_lka_charleston` | Charleston-class LKA | US | 5 |  | 1 | high | All 5 in commission. |
| `usn_lpd_austin` | Austin-class LPD | US | 11 |  | 1 | high | LPD-4..10 and 12..15 serving as LPDs; Coronado was AGF-11 from 1980 and is not counted (12 if her hull counts; the game still lists her as Coronado LPD-11). https://en.wikipedia.org/wiki/USS_Coronado_(AGF-11) |
| `usn_lha_tarawa` | Tarawa-class LHA | US | 5 |  | 1 | high | 1976-80. |
| `usn_ao_t2` | T2 oiler (generic AO) | US | 18 |  | 1 | medium | Generic fleet-oiler stand-in. 18 = all USN/MSC fleet oilers in 1985: Neosho class 6 + Mispillion class (jumboized T2) 5 + Caloosahatchee and Canisteo 2 + new Cimarron class (AO-177..180 186) 5; old types only = 13. Ashtabula (1982) Taluga (1983) Kaiser class (1986) not counted. The game's 21 T2 names are mostly not 1985 ships. https://en.wikipedia.org/wiki/List_of_United_States_Navy_oilers |
| `usn_ae_kilauea` | Kilauea-class AE | US | 8 |  | 1 | high | AE-26..29 + AE-32..35; Kilauea moved to MSC 1980 as T-AE-26 but stayed in service (game ends her 1980: name row). https://en.wikipedia.org/wiki/Kilauea-class_ammunition_ship |
| `usn_aoe_sacramento` | Sacramento-class AOE | US | 4 |  | 1 | high | All 4. |
| `jmsdf_dd_yamagumo` | Yamagumo-class DD | Japan | 6 |  | 2 | high | 1966-78. |
| `jmsdf_dd_minegumo` | Minegumo-class DD | Japan | 3 |  | 1 | high | 1968-70. |
| `jmsdf_ss_uzushio` | Uzushio-class SS | Japan | 7 |  | 1 | high | 1971-78; decom from 1987. |
| `jmsdf_dd_takatsuki_84` | Takatsuki-class DD (FRAM) | Japan | 4 |  | 1 | high | Decision: whole Takatsuki class (4; only Takatsuki and Kikuzuki got the FRAM refit 1984-86). Game names 2: Mochizuki and Nagatsuki in names.csv. https://en.wikipedia.org/wiki/Takatsuki-class_destroyer |
| `jmsdf_ss_yushio` | Yushio-class SS | Japan | 6 |  | 1 | high | SS-573..578 (Hamashio Mar 1985); Akishio 1986. https://en.wikipedia.org/wiki/Y%C5%ABshio-class_submarine |
| `jmsdf_ddg_tachikaze_84` | Tachikaze-class DDG | Japan | 3 |  | 2 | high | Tachikaze 1976 Asakaze 1979 Sawakaze 1983-03-30. Game lists 2 in service: Sawakaze in names.csv. https://en.wikipedia.org/wiki/Tachikaze-class_destroyer |
| `jmsdf_ddh_haruna` | Haruna-class DDH | Japan | 2 |  | 2 (at cap) | high | Haruna + Hiei. Stand-ins at start: Shirane DDH-143 and Kurama DDH-144 (Shirane class) on this unit id never count. |
| `jmsdf_dd_hatsuyuki` | Hatsuyuki-class DD | Japan | 8 |  | 2 | high | DD-122..129 (Yamayuki Dec 85; 7 on start date); Matsuyuki 1986. https://en.wikipedia.org/wiki/Hatsuyuki-class_destroyer |
| `ran_ffg_adelaide_shorthull` | Adelaide-class FFG | Australia | 4 |  | 1 | high | Adelaide Canberra Sydney Darwin (1984-07-21). Game lists 3: Darwin FFG-4 in names.csv. https://en.wikipedia.org/wiki/Adelaide-class_frigate |
| `ran_ss_oberon` | Oberon-class SS (RAN) | Australia | 6 |  | 1 | high | All 6. |
| `ran_ddg_perth` | Perth-class DDG | Australia | 3 |  | 1 | high | All 3. |

### Red

| unit id | class | nation | limit | pool | at start | conf. | source / notes |
|---|---|---|---:|---|---:|---|---|
| `wp_skr_krivak1` | Krivak I (Prj 1135) SKR | Soviet | 21 |  | 8 | high | 21 built 1970-81. |
| `wp_skr_krivak2` | Krivak II (Prj 1135M) SKR | Soviet | 11 |  | 5 | high | 11 built 1975-82. KGB Krivak III not counted. |
| `wp_skr_petya3` | Petya III (Prj 159AE export) SKR | Soviet | 18 |  | 0 | decided | Decision: 18, stand-in for Soviet Petya I (Prj 159/159M); the export Petya III never served in the VMF and the game has no named hulls. Real 1985 count: 16 SKRs (19 Prj 159/159M hulls; SKR-1 SKR-30 SKR-17 had become trial ships OS-332/333/34): 16 names in names.csv. Petya II (wp_skr_petya2) is start-only. http://russianships.info/eng/warships/project_159.htm |
| `wp_mpk_grisha3` | Grisha III (Prj 1124M) MPK | Soviet | 26 |  | 3 | decided | Decision (medium confidence): NATO Grisha III = the later Prj 1124 series: 38 VMF Prj 1124 hulls all in service 1985 minus the first 12 (Grisha I, commissioned 1970-73) = 26 (MPK-31 1973 ... MPK-191 Nov 1985; split by build order per en.wiki's 12 Grisha I). The game's 34 names are the Prj 1124M/1124MU list (NATO Grisha V, 1982-94): not used; the 26 real hulls are in names.csv. http://russianships.info/eng/warships/project_1124.htm https://en.wikipedia.org/wiki/Grisha-class_corvette |
| `wp_ptg_osa2` | Osa II (Prj 205U) PTG | Soviet | 60 |  | 0 | low | No documented 1985 count found (unchanged). Bounds: ~114 Osa II for the VMF per en.wiki (possibly mixed with Stenka; russianships.info lists only 33 Prj 205U) and 24 left in 1991. Cap never binding. https://en.wikipedia.org/wiki/Osa-class_missile_boat |
| `wp_ptg_tarantul` | Tarantul II (Prj 12411T) PTG | Soviet | 12 |  | 2 | high | 11 Prj 12411T commissioned by 31 Dec 1985 (R-5 R-255 R-42 R-45 R-6 R-54 R-69 R-79 R-63 R-101 R-129) + R-71 (Prj 12417 1985) = 12; R-257 1986 and R-256 1990 are in the game's in-service list. Soviet Tarantul I: 1 (R-26). https://ru.wikipedia.org/wiki/Ракетные_катера_проекта_1241 |
| `wp_mrk_nanuchka` | Nanuchka I (Prj 1234) MRK | Soviet | 17 |  | 1 | high | 17 built 1970-77; Nanuchka III not counted. |
| `wp_ss_foxtrot` | Foxtrot (Prj 641) SS | Soviet | 52 |  | 3 | medium | 58 Prj 641 built for the VMF minus write-offs before 1985 per ru.wiki: B-37 (1962) B-139/B-839 (1976) B-135 (1977) B-95 (1980) B-133/B-833 (1983) B-94 (1984) = 52; deepstorm shows no early removals (would be 57). Game lists 56. https://ru.wikipedia.org/wiki/Подводные_лодки_проекта_641 |
| `wp_bpk_kashin_mod` | Kashin-mod (Prj 61M/61MP) BPK | Soviet | 19 | `kashin85` | 0 | high | POOL kashin85 (Prj 61 wp_bpk_kashin, start-only, + Prj 61M/61MP) = 20 built minus Otvazhny (lost 1974) = 19: 6 modernised + 13 unmodified. Game: Otvazhny wrongly in service, Odarennyy wrongly out (name row). https://ru.wikipedia.org/wiki/Большие_противолодочные_корабли_проекта_61 Pool start: 4. |
| `wp_rkr_kynda` | Kynda (Prj 58) RKR | Soviet | 4 |  | 2 | high | All 4. |
| `wp_ss_kilo` | Kilo (Prj 877) SS | Soviet | 9 |  | 3 | high | B-248 1980 ... B-470 1985-12-30 = 9 VMF boats (export 877E excluded). http://deepstorm.ru/DeepStorm.files/45-92/dts/877/list.htm |
| `wp_ss_tango` | Tango (Prj 641B) SS | Soviet | 18 |  | 0 | high | 18 built 1973-82. |
| `wp_rkr_kresta1` | Kresta I (Prj 1134) RKR | Soviet | 4 |  | 1 | high | All 4. |
| `wp_bpk_kresta2` | Kresta II (Prj 1134A) BPK | Soviet | 10 |  | 3 | high | 10 built 1969-78. |
| `wp_pkr_moskva` | Moskva (Prj 1123) PKR | Soviet | 2 |  | 0 | high | Moskva + Leningrad. |
| `wp_ssn_victor1` | Victor I (Prj 671) SSN | Soviet | 15 |  | 3 | high | All 15 Prj 671 (1967-74) in service; struck 1992. http://deepstorm.ru/DeepStorm.files/45-92/nts/671/list.htm |
| `wp_ssgn_echo2` | Echo II (Prj 675) SSGN | Soviet | 29 |  | 5 | high | All 29 Prj 675 (1963-68); first write-off K-116 Sep 1985 (still counts). https://ru.wikipedia.org/wiki/Подводные_лодки_проекта_675 |
| `wp_em_sovremenny` | Sovremenny (Prj 956) EM | Soviet | 5 |  | 0 | high | Sovremenny..Bezuprechny (Oct 85; 4 on start date). Boyevoy 1986. |
| `wp_bpk_udaloy` | Udaloy (Prj 1155) BPK | Soviet | 7 |  | 3 | high | Incl. Tributs and Shaposhnikov (Dec 85); 5 on start date. |
| `wp_bpk_kara` | Kara (Prj 1134B) BPK | Soviet | 7 |  | 3 | high | 7 built 1971-79. Game lists 6: Azov BPK-701 in names.csv. http://russianships.info/eng/warships/project_1134b.htm |
| `wp_ssn_victor2` | Victor II (Prj 671RT) SSN | Soviet | 7 |  | 0 | high | 7 built 1972-78. |
| `wp_ssgn_charlie1` | Charlie I (Prj 670) SSGN | Soviet | 10 |  | 4 | medium | 11 built; K-429 sank 1983 / raised / under repair (sank again 1985) / training hulk 1987: not counted (11 on a strict reading). https://ru.wikipedia.org/wiki/Подводные_лодки_проекта_670_«Скат» |
| `wp_ssgn_charlie2` | Charlie II (Prj 670M) SSGN | Soviet | 6 |  | 0 | high | 6 built 1973-80. |
| `wp_takr_kiev` | Kiev (Prj 1143) TAVKR | Soviet | 3 |  | 2 | high | Kiev Minsk Novorossiysk; Baku 1987. |
| `wp_ssn_victor3` | Victor III (Prj 671RTM) SSN | Soviet | 21 |  | 2 | high | Admiralty 8 (last K-244 1985-12-25) + Komsomolsk 13 = 21, matching the game's 21 names. https://ru.wikipedia.org/wiki/Подводные_лодки_проекта_671РТМ(К)_«Щука» |
| `wp_ssn_alfa` | Alfa (Prj 705/705K) SSN | Soviet | 6 |  | 0 | high | K-316 K-373 K-463 (705) + K-123 K-432 K-493 (705K); K-64 out 1974. All Northern Fleet. No current max in this campaign (Atlantic has max 1). http://deepstorm.ru/DeepStorm.files/45-92/nts/705/list.htm |
| `wp_rkr_slava` | Slava (Prj 1164) RKR | Soviet | 1 |  | 0 | high | Slava 1982; Marshal Ustinov 1986. |
| `wp_ssgn_oscar1` | Oscar I (Prj 949) SSGN | Soviet | 2 |  | 0 | high | K-525 1980 K-206 1983; first Oscar II Dec 1986. |
| `wp_rkr_kirov` | Kirov (Prj 1144) TARKR | Soviet | 2 (now 3) |  | 0 | high | Kirov 1980 Frunze 1984-10-31; Kalinin 1988. Current max 3 -> 2. Game lists 1 named hull: Frunze RKR-190 in names.csv. http://russianships.info/eng/warships/project_1144.htm |
| `wp_ssbn_delta3` | Delta III (Prj 667BDR) SSBN | Soviet | 14 |  | 2 | high | 14 built 1976-82. |
| `wp_cv_orel` | Orel (Prj 1160) CV (paper) | Soviet | 3 (now 3) |  | 0 | game numbers (decided) | Paper class (Kuznetsov launched 1985 commissioned 1990/91). Decision: 3 = current campaign.json max; game names Vilnius/Riga/Tbilisi (2 in service by game dates; all 3 in names.csv). |
| `wp_bdk_alligator` | Alligator (Prj 1171) BDK | Soviet | 14 |  | 2 | high | 14 built 1966-76. |
| `wp_bdk_ropucha` | Ropucha I (Prj 775) BDK | Soviet | 21 |  | 4 | high | 775/1-11 and 775/13-22 (last BDK-60 1985-12-31); 775/12 went to South Yemen. The game's BDK-64 BDK-46 BDK-67 BDK-54 BDK-61 (1986-91) are not 1985 ships. https://ru.wikipedia.org/wiki/Большие_десантные_корабли_проекта_775 |
| `wp_bdk_ivan_rogov` | Ivan Rogov (Prj 1174) BDK | Soviet | 2 |  | 2 (at cap) | high | Ivan Rogov 1978 Aleksandr Nikolaev 1982; 3rd 1990. Start already at cap. |
| `plan_ptg_type_024` | Type 024 (Hoku) PTG | China | 110 |  | 3 | medium | GlobalSecurity: PLAN peak inventory 110 Houku by 1985 (en.wiki ~80 built incl. export conflicts). Cap never binding; no pennant list (game 1 named). https://www.globalsecurity.org/military/world/china/hegu.htm |
| `plan_ptg_type_021` | Type 021 (Huangfeng) PTG | China | 120 |  | 0 | medium | GlobalSecurity: PLAN maximum 120 Huangfeng by 1985. No pennant list (game 1 named). https://www.globalsecurity.org/military/world/china/huangfeng.htm |
| `plan_pt_shanghai2` | Type 062 (Shanghai II) PT | China | 300 |  | 0 | medium | ~391 Type 062 built minus ~93 exported = ~298 domestic. No pennant list (game 1 named). https://www.globalsecurity.org/military/world/china/shanghai-pc.htm |
| `plan_ff_chengdu` | Type 01 (Chengdu) FF | China | 4 |  | 0 | medium | 505-508 all in service 1985 (struck 1992-95). https://navypedia.org/ships/china/ch_es_chengdu.htm |
| `plan_ff_jianghu1` | Type 053H (Jianghu I) FFG | China | 14 |  | 7 | high | All 14 Type 053H (509-520 551 552) commissioned 1975-80. https://en.wikipedia.org/wiki/Type_053H_frigate |
| `plan_ff_jianghu2` | Type 053H1 (Jianghu II) FF | China | 4 |  | 4 (at cap) | high | 533 534 (1982) 543 (May 85) 553 (Sep 85); Anshun 554 1986. Start already at cap. https://en.wikipedia.org/wiki/Type_053H_frigate |
| `plan_ss_romeo` | Type 033 (Romeo) SS | China | 84 |  | 3 | medium | 84 Type 033 built 1962-84 (upper bound: a few may have gone to Egypt); no hull list. Game lists 88. https://en.wikipedia.org/wiki/Romeo-class_submarine https://www.globalsecurity.org/military/world/china/romeo.htm |
| `plan_dd_luda1` | Type 051 (Luda I) DD | China | 13 |  | 7 | high | 105-110 131-134 161-163 = 13; Guangzhou 160 lost 1978; Guilin 164 1987; 165/166 are 051G. Game lists 9 in service: 4 names in names.csv. https://en.wikipedia.org/wiki/Luda-class_destroyer |
| `plan_ffg_jiangdong` | Type 053K (Jiangdong) FF | China | 2 |  | 1 | high | 531 Yingtan + 532 (to Jun 1986). https://en.wikipedia.org/wiki/Type_053H_frigate |
| `plan_ff_jianghu3` | Type 053H2 (Jianghu III) FF | China | 3 |  | 0 | game numbers (decided) | Anachronism: first Type 053H2 Huangshi 535 commissioned 1986-12-14. Decision: game numbers; the game has 0 in service in 1985, so the cap is the game's total named hulls (3, all in names.csv). https://en.wikipedia.org/wiki/Type_053H_frigate |
| `plan_ssg_wuhan` | Type 033G (Wuhan) SSG | China | 1 |  | 0 | medium | Single 033G1 conversion (351); sources disagree on the date (Navypedia 1987 / 1976 / game 1985): kept 1. https://navypedia.org/ships/china/ch_ss_yz351.htm |
| `plan_ssn_han` | Type 091 (Han) SSN | China | 3 |  | 1 | high | 401 402 403 (1984-12-25); 404 1987. https://zh.wikipedia.org/wiki/091型核潜艇 |
| `plan_lst_yukan` | Type 072 (Yukan) LST | China | 3 |  | 2 | high | 927 (1978) 928 (1980) 929 (1982); 930-933 1993-95. https://seaforces.org/marint/China-Navy-PLAN/Amphibious/Type-072-Yukan-class.htm |

## Pacific 1985: Red Tide (start 1985-05-04, year 1985)

### Blue

| unit id | class | nation | limit | pool | at start | conf. | source / notes |
|---|---|---|---:|---|---:|---|---|
| `usn_ff_knox_84` | Knox-class FF | US | 46 |  | 6 | high | FF-1052..1097 all in commission 1985 (decoms from 1991). Game lists 46. |
| `usn_ffg_oliver_hazard_perry` | Oliver Hazard Perry-class FFG (short hull) | US | 46 | `ohp85` | 1 | high | POOL ohp85 (short + long hull) = 46: USN FFG-7..56 minus RAN FFG-17/18/35/44; Elrod May 85 Ford Jun 85 Carr Jul 85 Simpson Sep 85 (43 on 1985-06-01); Reuben James Mar 1986. Game in-service names 25 short + 21 long = 46. https://en.wikipedia.org/wiki/Oliver_Hazard_Perry-class_frigate Pool start: 1. |
| `usn_ff_garcia` | Garcia-class FF | US | 10 |  | 0 | high | All 10 in commission (decom 1988-89). |
| `usn_ffg_brooke` | Brooke-class FFG | US | 6 |  | 0 | high | All 6 in commission (decom 1988-89). |
| `usn_phm_pegasus` | Pegasus-class PHM | US | 6 |  | 0 | high | Pegasus 1977 + 5 in 1981-82. |
| `usn_ddg_adams_late` | Charles F. Adams-class DDG (Mk-13) | US | 23 | `adams85` | 1 | high | POOL adams85 = DDG-2..24 (Mk-11 usn_ddg_adams_early is start-only: Towers DDG-9 counts in the pool); first decommissionings 1989. Game names 13 + 10 = 23. https://en.wikipedia.org/wiki/Charles_F._Adams-class_destroyer Pool start: 2. |
| `usn_ddg_coontz` | Farragut (Coontz)-class DDG | US | 10 |  | 0 | high | All 10 in commission (decom 1989-94). |
| `usn_dd_spruance` | Spruance-class DD (ASROC) | US | 31 | `spruance85` | 2 | high | POOL spruance85 (ASROC + ABL) = DD-963..992 + Hayler DD-997 (1983); none decommissioned before 1998. Game in-service names 25 + 6 = 31. https://en.wikipedia.org/wiki/Spruance-class_destroyer Pool start: 2. |
| `usn_ffg_oliver_hazard_perry_longhull` | Oliver Hazard Perry-class FFG (long hull) | US | 46 | `ohp85` | 0 | high | POOL ohp85 with the short hull (46 total; see short-hull row). https://en.wikipedia.org/wiki/Oliver_Hazard_Perry-class_frigate Pool start: 1. |
| `usn_cg_leahy` | Leahy-class CG | US | 9 |  | 1 | high | CG-16..24 all in commission. |
| `usn_cg_belknap` | Belknap-class CG | US | 9 |  | 1 | high | CG-26..34; Belknap recommissioned 1980-05-10 after the 1975 collision. Game lists 8 (Belknap CG-26 missing: name row). https://en.wikipedia.org/wiki/USS_Belknap_(CG-26) |
| `usn_ssn_permit` | Permit (Thresher)-class SSN | US | 13 |  | 0 | high | 14 built minus Thresher (lost 1963). |
| `usn_ssn_sturgeon` | Sturgeon-class SSN | US | 37 |  | 3 | high | All 37 commissioned 1967-75; first decommissionings 1990s. Game lists 36 in service (Lapon SSN-661 has a broken ServiceDate 1980/1972: name row). https://en.wikipedia.org/wiki/Sturgeon-class_submarine |
| `usn_ddg_kidd` | Kidd-class DDG | US | 4 |  | 1 | high | 1981-82. |
| `usn_dd_spruance_abl` | Spruance-class DD (ABL Tomahawk) | US | 31 | `spruance85` | 0 | high | POOL spruance85 with usn_dd_spruance (31 total). https://en.wikipedia.org/wiki/Spruance-class_destroyer Pool start: 2. |
| `usn_cgn_california` | California-class CGN | US | 2 |  | 0 | high | California + South Carolina. |
| `usn_cgn_long_beach_83` | Long Beach CGN | US | 1 |  | 0 | high | Single ship. |
| `usn_cv_forrestal_75` | Forrestal-class CV | US | 4 |  | 0 | high | Forrestal Saratoga Ranger Independence (two of them in SLEP during 1985). |
| `usn_ssn_los_angeles` | Los Angeles-class SSN Flight I | US | 33 | `la85` | 2 | high | POOL la85 (single entry: Flight I + the 1985 VLS boats Providence SSN-719 Jul 85 and Pittsburgh SSN-720 Nov 85) = SSN-688..720 (30 on 1985-06-01); Chicago Sep 1986. Game lists 25 in service (dates SSN-694..699 wrongly 1986-87): 8 names in names.csv. https://en.wikipedia.org/wiki/Los_Angeles-class_submarine Pool start: 2. |
| `usn_cg_ticonderoga` | Ticonderoga-class CG | US | 3 |  | 0 | high | Ticonderoga 1983 Yorktown 1984 Vincennes Jul 1985 (2 on start date); Valley Forge Jan 1986. https://en.wikipedia.org/wiki/Ticonderoga-class_cruiser |
| `usn_cgn_virginia` | Virginia-class CGN | US | 4 |  | 0 | high | 1976-80. |
| `usn_cgn_alaska` | Alaska-class CGN (paper) | US | 4 |  | 0 | game numbers (decided) | Paper class (CSGN/CGN-42 never built). Decision: the game's 4 named hulls (3 in service by game dates 1985; all 4 kept in names.csv). |
| `usn_cv_america_79` | America CV-66 | US | 1 |  | 0 | high | Single ship. |
| `usn_cv_kitty_hawk` | Kitty Hawk-class CV | US | 2 |  | 1 | high | Kitty Hawk + Constellation (JFK and America are separate). Stand-in at start: Midway CV-41 on this unit id never counts. |
| `usn_bb_iowa` | Iowa-class BB | US | 2 |  | 0 | high | New Jersey 1982 Iowa 1984; Missouri May 1986; Wisconsin 1988. https://en.wikipedia.org/wiki/Iowa-class_battleship |
| `usn_cvn_enterprise` | Enterprise CVN-65 | US | 1 |  | 0 | high | Game data: ServiceDate 1967/1978, so the game thinks she is out of service in 1985 (in commission 1961-2012): name row in names.csv. https://en.wikipedia.org/wiki/USS_Enterprise_(CVN-65) |
| `usn_cvn_nimitz` | Nimitz-class CVN | US | 3 |  | 0 | high | Nimitz Eisenhower Carl Vinson (1982-03-13); Theodore Roosevelt Oct 1986. Game lists 2 hulls, 1 in service 1985 (Eisenhower dated 1987, Vinson commented out): 2 names in names.csv. https://en.wikipedia.org/wiki/Nimitz-class_aircraft_carrier |
| `usn_lst_newport` | Newport-class LST | US | 20 |  | 3 | high | All 20 in commission. |
| `usn_lka_charleston` | Charleston-class LKA | US | 5 |  | 1 | high | All 5 in commission. |
| `usn_lpd_austin` | Austin-class LPD | US | 11 |  | 1 | high | LPD-4..10 and 12..15 serving as LPDs; Coronado was AGF-11 from 1980 and is not counted (12 if her hull counts; the game still lists her as Coronado LPD-11). https://en.wikipedia.org/wiki/USS_Coronado_(AGF-11) |
| `usn_lha_tarawa` | Tarawa-class LHA | US | 5 |  | 1 | high | 1976-80. |
| `usn_ao_t2` | T2 oiler (generic AO) | US | 18 |  | 1 | medium | Generic fleet-oiler stand-in. 18 = all USN/MSC fleet oilers in 1985: Neosho class 6 + Mispillion class (jumboized T2) 5 + Caloosahatchee and Canisteo 2 + new Cimarron class (AO-177..180 186) 5; old types only = 13. Ashtabula (1982) Taluga (1983) Kaiser class (1986) not counted. The game's 21 T2 names are mostly not 1985 ships. https://en.wikipedia.org/wiki/List_of_United_States_Navy_oilers |
| `usn_ae_kilauea` | Kilauea-class AE | US | 8 |  | 1 | high | AE-26..29 + AE-32..35; Kilauea moved to MSC 1980 as T-AE-26 but stayed in service (game ends her 1980: name row). https://en.wikipedia.org/wiki/Kilauea-class_ammunition_ship |
| `usn_aoe_sacramento` | Sacramento-class AOE | US | 4 |  | 1 | high | All 4. |
| `jmsdf_dd_yamagumo` | Yamagumo-class DD | Japan | 6 |  | 2 | high | 1966-78. |
| `jmsdf_dd_minegumo` | Minegumo-class DD | Japan | 3 |  | 1 | high | 1968-70. |
| `jmsdf_ss_uzushio` | Uzushio-class SS | Japan | 7 |  | 1 | high | 1971-78; decom from 1987. |
| `jmsdf_dd_takatsuki_84` | Takatsuki-class DD (FRAM) | Japan | 4 |  | 1 | high | Decision: whole Takatsuki class (4; only Takatsuki and Kikuzuki got the FRAM refit 1984-86). Game names 2: Mochizuki and Nagatsuki in names.csv. https://en.wikipedia.org/wiki/Takatsuki-class_destroyer |
| `jmsdf_ss_yushio` | Yushio-class SS | Japan | 6 |  | 1 | high | SS-573..578 (Hamashio Mar 1985); Akishio 1986. https://en.wikipedia.org/wiki/Y%C5%ABshio-class_submarine |
| `jmsdf_ddg_tachikaze_84` | Tachikaze-class DDG | Japan | 3 |  | 2 | high | Tachikaze 1976 Asakaze 1979 Sawakaze 1983-03-30. Game lists 2 in service: Sawakaze in names.csv. https://en.wikipedia.org/wiki/Tachikaze-class_destroyer |
| `jmsdf_ddh_haruna` | Haruna-class DDH | Japan | 2 |  | 2 (at cap) | high | Haruna + Hiei. Stand-ins at start: Shirane DDH-143 and Kurama DDH-144 (Shirane class) on this unit id never count. |
| `jmsdf_dd_hatsuyuki` | Hatsuyuki-class DD | Japan | 8 |  | 2 | high | DD-122..129 (Yamayuki Dec 85; 7 on start date); Matsuyuki 1986. https://en.wikipedia.org/wiki/Hatsuyuki-class_destroyer |
| `ran_ffg_adelaide_shorthull` | Adelaide-class FFG | Australia | 4 |  | 1 | high | Adelaide Canberra Sydney Darwin (1984-07-21). Game lists 3: Darwin FFG-4 in names.csv. https://en.wikipedia.org/wiki/Adelaide-class_frigate |
| `ran_ss_oberon` | Oberon-class SS (RAN) | Australia | 6 |  | 1 | high | All 6. |
| `ran_ddg_perth` | Perth-class DDG | Australia | 3 |  | 1 | high | All 3. |

### Red

| unit id | class | nation | limit | pool | at start | conf. | source / notes |
|---|---|---|---:|---|---:|---|---|
| `wp_skr_krivak1` | Krivak I (Prj 1135) SKR | Soviet | 21 |  | 7 | high | 21 built 1970-81. |
| `wp_skr_krivak2` | Krivak II (Prj 1135M) SKR | Soviet | 11 |  | 4 | high | 11 built 1975-82. KGB Krivak III not counted. |
| `wp_skr_petya3` | Petya III (Prj 159AE export) SKR | Soviet | 18 |  | 0 | decided | Decision: 18, stand-in for Soviet Petya I (Prj 159/159M); the export Petya III never served in the VMF and the game has no named hulls. Real 1985 count: 16 SKRs (19 Prj 159/159M hulls; SKR-1 SKR-30 SKR-17 had become trial ships OS-332/333/34): 16 names in names.csv. Petya II (wp_skr_petya2) is start-only. http://russianships.info/eng/warships/project_159.htm |
| `wp_mpk_grisha3` | Grisha III (Prj 1124M) MPK | Soviet | 26 |  | 3 | decided | Decision (medium confidence): NATO Grisha III = the later Prj 1124 series: 38 VMF Prj 1124 hulls all in service 1985 minus the first 12 (Grisha I, commissioned 1970-73) = 26 (MPK-31 1973 ... MPK-191 Nov 1985; split by build order per en.wiki's 12 Grisha I). The game's 34 names are the Prj 1124M/1124MU list (NATO Grisha V, 1982-94): not used; the 26 real hulls are in names.csv. http://russianships.info/eng/warships/project_1124.htm https://en.wikipedia.org/wiki/Grisha-class_corvette |
| `wp_ptg_osa2` | Osa II (Prj 205U) PTG | Soviet | 60 |  | 0 | low | No documented 1985 count found (unchanged). Bounds: ~114 Osa II for the VMF per en.wiki (possibly mixed with Stenka; russianships.info lists only 33 Prj 205U) and 24 left in 1991. Cap never binding. https://en.wikipedia.org/wiki/Osa-class_missile_boat |
| `wp_ptg_tarantul` | Tarantul II (Prj 12411T) PTG | Soviet | 12 |  | 2 | high | 11 Prj 12411T commissioned by 31 Dec 1985 (R-5 R-255 R-42 R-45 R-6 R-54 R-69 R-79 R-63 R-101 R-129) + R-71 (Prj 12417 1985) = 12; R-257 1986 and R-256 1990 are in the game's in-service list. Soviet Tarantul I: 1 (R-26). https://ru.wikipedia.org/wiki/Ракетные_катера_проекта_1241 |
| `wp_mrk_nanuchka` | Nanuchka I (Prj 1234) MRK | Soviet | 17 |  | 1 | high | 17 built 1970-77; Nanuchka III not counted. |
| `wp_ss_foxtrot` | Foxtrot (Prj 641) SS | Soviet | 52 |  | 2 | medium | 58 Prj 641 built for the VMF minus write-offs before 1985 per ru.wiki: B-37 (1962) B-139/B-839 (1976) B-135 (1977) B-95 (1980) B-133/B-833 (1983) B-94 (1984) = 52; deepstorm shows no early removals (would be 57). Game lists 56. https://ru.wikipedia.org/wiki/Подводные_лодки_проекта_641 |
| `wp_bpk_kashin_mod` | Kashin-mod (Prj 61M/61MP) BPK | Soviet | 19 | `kashin85` | 0 | high | POOL kashin85 (Prj 61 wp_bpk_kashin, start-only, + Prj 61M/61MP) = 20 built minus Otvazhny (lost 1974) = 19: 6 modernised + 13 unmodified. Game: Otvazhny wrongly in service, Odarennyy wrongly out (name row). https://ru.wikipedia.org/wiki/Большие_противолодочные_корабли_проекта_61 Pool start: 3. |
| `wp_rkr_kynda` | Kynda (Prj 58) RKR | Soviet | 4 |  | 2 | high | All 4. |
| `wp_ss_kilo` | Kilo (Prj 877) SS | Soviet | 9 |  | 2 | high | B-248 1980 ... B-470 1985-12-30 = 9 VMF boats (export 877E excluded). http://deepstorm.ru/DeepStorm.files/45-92/dts/877/list.htm |
| `wp_ss_tango` | Tango (Prj 641B) SS | Soviet | 18 |  | 0 | high | 18 built 1973-82. |
| `wp_rkr_kresta1` | Kresta I (Prj 1134) RKR | Soviet | 4 |  | 1 | high | All 4. |
| `wp_bpk_kresta2` | Kresta II (Prj 1134A) BPK | Soviet | 10 |  | 3 | high | 10 built 1969-78. |
| `wp_pkr_moskva` | Moskva (Prj 1123) PKR | Soviet | 2 |  | 0 | high | Moskva + Leningrad. |
| `wp_ssn_victor1` | Victor I (Prj 671) SSN | Soviet | 15 |  | 1 | high | All 15 Prj 671 (1967-74) in service; struck 1992. http://deepstorm.ru/DeepStorm.files/45-92/nts/671/list.htm |
| `wp_ssgn_echo2` | Echo II (Prj 675) SSGN | Soviet | 29 |  | 2 | high | All 29 Prj 675 (1963-68); first write-off K-116 Sep 1985 (still counts). https://ru.wikipedia.org/wiki/Подводные_лодки_проекта_675 |
| `wp_em_sovremenny` | Sovremenny (Prj 956) EM | Soviet | 5 |  | 0 | high | Sovremenny..Bezuprechny (Oct 85; 4 on start date). Boyevoy 1986. |
| `wp_bpk_udaloy` | Udaloy (Prj 1155) BPK | Soviet | 7 |  | 3 | high | Incl. Tributs and Shaposhnikov (Dec 85); 5 on start date. |
| `wp_bpk_kara` | Kara (Prj 1134B) BPK | Soviet | 7 |  | 2 | high | 7 built 1971-79. Game lists 6: Azov BPK-701 in names.csv. http://russianships.info/eng/warships/project_1134b.htm |
| `wp_ssn_victor2` | Victor II (Prj 671RT) SSN | Soviet | 7 |  | 0 | high | 7 built 1972-78. |
| `wp_ssgn_charlie1` | Charlie I (Prj 670) SSGN | Soviet | 10 |  | 2 | medium | 11 built; K-429 sank 1983 / raised / under repair (sank again 1985) / training hulk 1987: not counted (11 on a strict reading). https://ru.wikipedia.org/wiki/Подводные_лодки_проекта_670_«Скат» |
| `wp_ssgn_charlie2` | Charlie II (Prj 670M) SSGN | Soviet | 6 |  | 0 | high | 6 built 1973-80. |
| `wp_takr_kiev` | Kiev (Prj 1143) TAVKR | Soviet | 3 |  | 2 | high | Kiev Minsk Novorossiysk; Baku 1987. |
| `wp_ssn_victor3` | Victor III (Prj 671RTM) SSN | Soviet | 21 |  | 1 | high | Admiralty 8 (last K-244 1985-12-25) + Komsomolsk 13 = 21, matching the game's 21 names. https://ru.wikipedia.org/wiki/Подводные_лодки_проекта_671РТМ(К)_«Щука» |
| `wp_ssn_alfa` | Alfa (Prj 705/705K) SSN | Soviet | 6 |  | 0 | high | K-316 K-373 K-463 (705) + K-123 K-432 K-493 (705K); K-64 out 1974. All Northern Fleet. No current max in this campaign (Atlantic has max 1). http://deepstorm.ru/DeepStorm.files/45-92/nts/705/list.htm |
| `wp_rkr_slava` | Slava (Prj 1164) RKR | Soviet | 1 |  | 0 | high | Slava 1982; Marshal Ustinov 1986. |
| `wp_ssgn_oscar1` | Oscar I (Prj 949) SSGN | Soviet | 2 |  | 0 | high | K-525 1980 K-206 1983; first Oscar II Dec 1986. |
| `wp_rkr_kirov` | Kirov (Prj 1144) TARKR | Soviet | 2 (now 3) |  | 0 | high | Kirov 1980 Frunze 1984-10-31; Kalinin 1988. Current max 3 -> 2. Game lists 1 named hull: Frunze RKR-190 in names.csv. http://russianships.info/eng/warships/project_1144.htm |
| `wp_ssbn_delta3` | Delta III (Prj 667BDR) SSBN | Soviet | 14 |  | 2 | high | 14 built 1976-82. |
| `wp_cv_orel` | Orel (Prj 1160) CV (paper) | Soviet | 3 (now 3) |  | 0 | game numbers (decided) | Paper class (Kuznetsov launched 1985 commissioned 1990/91). Decision: 3 = current campaign.json max; game names Vilnius/Riga/Tbilisi (2 in service by game dates; all 3 in names.csv). |
| `wp_bdk_alligator` | Alligator (Prj 1171) BDK | Soviet | 14 |  | 2 | high | 14 built 1966-76. |
| `wp_bdk_ropucha` | Ropucha I (Prj 775) BDK | Soviet | 21 |  | 4 | high | 775/1-11 and 775/13-22 (last BDK-60 1985-12-31); 775/12 went to South Yemen. The game's BDK-64 BDK-46 BDK-67 BDK-54 BDK-61 (1986-91) are not 1985 ships. https://ru.wikipedia.org/wiki/Большие_десантные_корабли_проекта_775 |
| `wp_bdk_ivan_rogov` | Ivan Rogov (Prj 1174) BDK | Soviet | 2 |  | 2 (at cap) | high | Ivan Rogov 1978 Aleksandr Nikolaev 1982; 3rd 1990. Start already at cap. |
| `wp_vt_kazbek` | Kazbek (Prj 563) tanker | Soviet | 4 |  | 0 | low | No reliable source for Prj 563 tankers serving the VMF in 1985 (searched ru/en wiki russianships globalsecurity): game list 4 kept. russianships.info has SKh-334 joining the Navy 1983 (+ Volkhov Alatyr Desna earlier). https://russianships.info/vspomog/563.htm |
| `wp_vt_boris_chilikin` | Boris Chilikin (Prj 1559V) AOR | Soviet | 6 |  | 0 | high | 6 built 1971-78. |
| `plan_ptg_type_024` | Type 024 (Hoku) PTG | China | 110 |  | 3 | medium | GlobalSecurity: PLAN peak inventory 110 Houku by 1985 (en.wiki ~80 built incl. export conflicts). Cap never binding; no pennant list (game 1 named). https://www.globalsecurity.org/military/world/china/hegu.htm |
| `plan_ptg_type_021` | Type 021 (Huangfeng) PTG | China | 120 |  | 0 | medium | GlobalSecurity: PLAN maximum 120 Huangfeng by 1985. No pennant list (game 1 named). https://www.globalsecurity.org/military/world/china/huangfeng.htm |
| `plan_pt_shanghai2` | Type 062 (Shanghai II) PT | China | 300 |  | 0 | medium | ~391 Type 062 built minus ~93 exported = ~298 domestic. No pennant list (game 1 named). https://www.globalsecurity.org/military/world/china/shanghai-pc.htm |
| `plan_ff_chengdu` | Type 01 (Chengdu) FF | China | 4 |  | 0 | medium | 505-508 all in service 1985 (struck 1992-95). https://navypedia.org/ships/china/ch_es_chengdu.htm |
| `plan_ff_jianghu1` | Type 053H (Jianghu I) FFG | China | 14 |  | 7 | high | All 14 Type 053H (509-520 551 552) commissioned 1975-80. https://en.wikipedia.org/wiki/Type_053H_frigate |
| `plan_ff_jianghu2` | Type 053H1 (Jianghu II) FF | China | 4 |  | 4 (at cap) | high | 533 534 (1982) 543 (May 85) 553 (Sep 85); Anshun 554 1986. Start already at cap. https://en.wikipedia.org/wiki/Type_053H_frigate |
| `plan_ss_romeo` | Type 033 (Romeo) SS | China | 84 |  | 3 | medium | 84 Type 033 built 1962-84 (upper bound: a few may have gone to Egypt); no hull list. Game lists 88. https://en.wikipedia.org/wiki/Romeo-class_submarine https://www.globalsecurity.org/military/world/china/romeo.htm |
| `plan_dd_luda1` | Type 051 (Luda I) DD | China | 13 |  | 7 | high | 105-110 131-134 161-163 = 13; Guangzhou 160 lost 1978; Guilin 164 1987; 165/166 are 051G. Game lists 9 in service: 4 names in names.csv. https://en.wikipedia.org/wiki/Luda-class_destroyer |
| `plan_ffg_jiangdong` | Type 053K (Jiangdong) FF | China | 2 |  | 1 | high | 531 Yingtan + 532 (to Jun 1986). https://en.wikipedia.org/wiki/Type_053H_frigate |
| `plan_ff_jianghu3` | Type 053H2 (Jianghu III) FF | China | 3 |  | 0 | game numbers (decided) | Anachronism: first Type 053H2 Huangshi 535 commissioned 1986-12-14. Decision: game numbers; the game has 0 in service in 1985, so the cap is the game's total named hulls (3, all in names.csv). https://en.wikipedia.org/wiki/Type_053H_frigate |
| `plan_ssg_wuhan` | Type 033G (Wuhan) SSG | China | 1 |  | 0 | medium | Single 033G1 conversion (351); sources disagree on the date (Navypedia 1987 / 1976 / game 1985): kept 1. https://navypedia.org/ships/china/ch_ss_yz351.htm |
| `plan_ssn_han` | Type 091 (Han) SSN | China | 3 |  | 1 | high | 401 402 403 (1984-12-25); 404 1987. https://zh.wikipedia.org/wiki/091型核潜艇 |
| `plan_lst_yukan` | Type 072 (Yukan) LST | China | 3 |  | 2 | high | 927 (1978) 928 (1980) 929 (1982); 930-933 1993-95. https://seaforces.org/marint/China-Navy-PLAN/Amphibious/Type-072-Yukan-class.htm |

## Atlantic 1972: Hold the Gap (start 1972-07-15, year 1972)

### Blue

| unit id | class | nation | limit | pool | at start | conf. | source / notes |
|---|---|---|---:|---|---:|---|---|
| `usn_ff_garcia` | Garcia-class FF | US | 10 |  | 2 | high | All 10 commissioned 1964-68. |
| `usn_ff_knox_72` | Knox-class DE | US | 37 |  | 5 | high | DE-1052..1088 commissioned 1969-72 (Barbey 11 Nov 1972); DE-1089..1097 1973-74. Game lists 31: 6 names in names.csv. https://en.wikipedia.org/wiki/Knox-class_frigate |
| `usn_dd_gearing` | Gearing-class DD FRAM I | US | 75 |  | 6 | high | 79 FRAM I (71 FRAM IB = exactly the game's 71 names + 8 FRAM IA) minus Samuel B. Roberts Herbert J. Thomas Fechteler (1970) and Forrest Royal (to Turkey Mar 1971; the game still lists her) = 75. All Gearing DDs in USN 1972 = 81 (+6 FRAM II). 8 FRAM IA names in names.csv. Allied stand-ins at start (Germany 1 Spain 2 Greece 1 Turkey 2) never count. https://en.wikipedia.org/wiki/Gearing-class_destroyer |
| `usn_ddg_adams_early_68` | Charles F. Adams-class DDG (Mk-11) | US | 23 | `adams72` | 3 | high | POOL adams72 (Mk-11 + Mk-13) = DDG-2..24 all commissioned 1960-64. Start: Charles F. Adams DDG-2, John King DDG-3 (audit L54: on their own Mk-11 id since) and Sampson DDG-10. https://en.wikipedia.org/wiki/Charles_F._Adams-class_destroyer Pool start: 3. |
| `usn_ddg_adams_late_68` | Charles F. Adams-class DDG (Mk-13) | US | 23 | `adams72` | 0 | high | POOL adams72 (23 total). https://en.wikipedia.org/wiki/Charles_F._Adams-class_destroyer Pool start: 3. |
| `usn_ffg_brooke` | Brooke-class FFG | US | 6 |  | 2 | high | 1966-68. |
| `usn_ddg_coontz_68` | Farragut (Coontz)-class DLG | US | 10 |  | 0 | high | All 10. Start has 1 = Suffren (France) stand-in. |
| `usn_cg_belknap_72` | Belknap-class DLG | US | 9 |  | 2 | high | All 9 commissioned 1964-67. |
| `usn_ssn_permit_68` | Permit-class SSN | US | 13 |  | 1 | high | 14 built minus Thresher. (HMS Valiant was a stand-in on this hull until game 0.9.) |
| `usn_ssn_skipjack` | Skipjack-class SSN | US | 5 |  | 2 | high | 6 built minus Scorpion (lost 1968). |
| `usn_cg_leahy_68` | Leahy-class DLG | US | 9 |  | 1 | high | All 9. Start 3 incl. Vittorio Veneto + Andrea Doria (Italy) stand-ins. |
| `usn_ssn_sturgeon_72` | Sturgeon-class SSN | US | 31 |  | 5 | high | 28 short-hull boats (game list) + Archerfish (Dec 71) Silversides (May 72) Batfish (Sep 72); Cavalla 1973. 3 names in names.csv. https://en.wikipedia.org/wiki/List_of_Sturgeon-class_submarines |
| `usn_clg_oklahoma_city` | Galveston-class CLG (Talos) | US | 2 |  | 1 | high | Little Rock + Oklahoma City (Galveston decom 1970). FLAG: start has 4 incl. HMS Blake / De Zeven Provincien / Colbert stand-ins -> 4 vs cap 2 if stand-ins counted. Providence-class Terrier CLGs (Providence Springfield) would make a pool of 4. |
| `usn_cv_forrestal_75` | Forrestal-class CV | US | 4 |  | 1 | high | All 4 in commission 1972; game marks Saratoga out of service until 1973 (she fought off Vietnam in 1972): name row. https://en.wikipedia.org/wiki/USS_Saratoga_(CV-60) |
| `usn_cgn_long_beach_73` | Long Beach CGN | US | 1 |  | 0 | high | Single ship. |
| `usn_cvn_enterprise` | Enterprise CVN-65 | US | 1 |  | 0 | high | Single ship. |
| `usn_lst_newport` | Newport-class LST | US | 20 |  | 2 | high | All 20 by 5 Aug 1972 (Bristol County). (RFA Sir Lancelot was a stand-in on this hull until game 0.9.) https://en.wikipedia.org/wiki/Newport-class_tank_landing_ship |
| `usn_lka_charleston` | Charleston-class LKA | US | 5 |  | 1 | high | 1968-70. |
| `usn_lpd_austin` | Austin-class LPD | US | 12 |  | 2 | high | All 12 (1965-71). (HMS Fearless was a stand-in on this hull until game 0.9.) |
| `usn_ao_t2` | T2 oiler (generic AO) | US | 35 |  | 3 | medium | Generic fleet-oiler stand-in. 35 = USN/MSC fleet oilers in service any time in 1972: Cimarron family incl. jumboized Ashtabula/Mispillion groups 19 + Neosho class 6 + Suamico-class T2 oilers 10 (true T2 hulls only = 10). AOR/AOE and MSC transport tankers excluded. RFA Olmeda stand-in at start never counts. 34 names in names.csv (Schuylkill is already in the game). https://en.wikipedia.org/wiki/Cimarron-class_oiler_(1939) |
| `usn_ae_kilauea` | Kilauea-class AE | US | 8 |  | 1 | high | Kiska AE-35 commissioned 16 Dec 1972 (7 on start date). RFA Resource stand-in at start never counts. https://en.wikipedia.org/wiki/Kilauea-class_ammunition_ship |
| `usn_aoe_sacramento` | Sacramento-class AOE | US | 4 |  | 2 | high | All 4. Start 3 incl. HMCS Provider stand-in. |
| `knm_ptg_snogg` | Snogg-class PTG | Norway | 6 |  | 3 | medium | 6 built 1970-71 (per-boat dates incomplete). https://en.wikipedia.org/wiki/Snøgg-class_missile_torpedo_boat |
| `knm_ss_kobben` | Kobben-class SS | Norway | 15 |  | 2 | high | 15 built 1964-67. https://en.wikipedia.org/wiki/Kobben-class_submarine |
| `knm_ffg_oslo` | Oslo-class FF | Norway | 5 |  | 3 | high | 5 built 1966-67. Portuguese stand-in at start never counts. https://en.wikipedia.org/wiki/Oslo-class_frigate |
| `fgs_ss_type_205` | Type 205 SS | Germany | 11 |  | 2 | high | Bundesmarine U-1 U-2 (rebuilt 205mod) + U-4..U-12 all in commission 1972 (U-4..U-8 decommissioned 1974); U-3 not counted. Game lists 6: U-4..U-8 in names.csv. Danish Narhvalen / Greek stand-ins at start never count. https://de.wikipedia.org/wiki/U-Boot-Klasse_205 |
| `fgs_ddg_lutjens` | Lutjens-class DDG | Germany | 3 |  | 2 | high | 3 built 1969-70. |
| `rcn_ss_oberon` | Oberon-class SS (RCN) | Canada | 3 |  | 1 | high | Ojibwa Onondaga Okanagan. |
| `rn_ff_rothesay` | Rothesay-class FF | UK | 9 |  | 0 | high | Game 0.9. All 9, in service 1960-61 to the 1980s by the game's dates. |
| `rn_ff_leander` | Leander-class FF (gun fit) | UK | 22 |  | 3 | medium | Game 0.9. The 22 hulls the game dates in service in 1972 (26 built; Leander Ajax Galatea out for their Ikara refits, Ariadne from 1973). Andromeda Penelope Dido at start. |
| `rn_ss_porpoise` | Porpoise-class SS | UK | 8 |  | 0 | high | Game 0.9. All 8 (the game gives its hulls no dates; class 1960-93). |
| `rn_ss_oberon` | Oberon-class SS (RN) | UK | 13 |  | 1 | high | Game 0.9. All 13 RN boats. Oberon at start. |
| `rn_ddg_county_batch2` | County-class Batch 2 DDG | UK | 4 |  | 1 | high | Game 0.9. Fife Glamorgan Antrim Norfolk. Fife at start. Batch 1 not used (the game dates it from 1974). |
| `rn_ssn_valiant` | Valiant-class SSN | UK | 2 |  | 1 | high | Game 0.9. Valiant Warspite. Valiant at start. The Churchill class not used (its game data carries a 1983 torpedo). |
| `fr_ss_daphne` | Daphne-class SS | France | 9 |  | 2 | high | 11 French boats minus Minerve (1968) and Eurydice (1970). NL/Portugal/Italy/Turkey stand-ins at start never count. https://en.wikipedia.org/wiki/Daphné-class_submarine |

### Red

| unit id | class | nation | limit | pool | at start | conf. | source / notes |
|---|---|---|---:|---|---:|---|---|
| `wp_skr_petya3` | Petya III (Prj 159AE export) SKR | Soviet | 18 |  | 8 | decided | Decision: 18, stand-in for Soviet Petya I (Prj 159). Real 1972 count 19 (all Prj 159 1961-65; SKR-23 the 19th). 18 names in names.csv. 2 Syrian hulls at start never count. http://russianships.info/eng/warships/project_159.htm |
| `wp_mpk_grisha3` | Grisha III (Prj 1124M) MPK | Soviet | 34 |  | 0 | game numbers (decided) | Anachronism: Grisha III from 1975 (real 1972 Grisha I count 10). Decision: game numbers = 34 named hulls, all in service in 1972 by the game's dates (class ServiceDate 1970, no per-hull dates). |
| `wp_ptg_osa2` | Osa II (Prj 205U) PTG | Soviet | 33 |  | 16 | medium | russianships.info: 33 Prj 205U (19 Leningrad + 14 Vladivostok) commissioned 1965-70; no exports before 1972 (en.wiki's 114 looks like the Stenka count). Game lists 24: 3 documented names in names.csv. https://russianships.info/katera/205.htm |
| `wp_ss_foxtrot` | Foxtrot (Prj 641) SS | Soviet | 57 |  | 20 | high | 58 built for the VMF minus B-37 (1962); no transfers before 1973. https://en.wikipedia.org/wiki/Foxtrot-class_submarine |
| `wp_bpk_kashin` | Kashin (Prj 61) BPK | Soviet | 19 |  | 10 | high | 19 Prj 61 commissioned 1962-72 (Skory Sep 1972); Sderzhanny (61MP) 1973 excluded; Otvazhny lost 1974 counts. Game lists 18 (Ognevoy wrongly ended 1971: name row). https://ru.wikipedia.org/wiki/Большие_противолодочные_корабли_проекта_61 |
| `wp_bdk_alligator` | Alligator (Prj 1171) BDK | Soviet | 12 |  | 9 | high | 12 commissioned 1966 - 29 Dec 1972; Nikolay Vilkov 1974 and Nikolay Filchenkov 1975 (both in the game's 1972 list). https://ru.wikipedia.org/wiki/Большие_десантные_корабли_проекта_1171 |
| `wp_vt_kazbek` | Kazbek (Prj 563) tanker | Soviet | 3 |  | 2 | medium | VMF Prj 563: Volkhov Alatyr Desna (to VMF 1970); SKh-334 (in the game list) joined only in 1983. https://russianships.info/vspomog/563.htm |
| `wp_ptg_osa1` | Osa I (Prj 205) PTG | DDR | 15 |  | 6 | high | Entry nation DDR: all 15 Volksmarine Prj 205 boats (1962-71) in service 1972. Start counts DDR boats only (Soviet-flag, Bulgaria Egypt Poland Romania Syria excluded). 15 DDR names in names.csv (the game's 91 names are Soviet). https://de.wikipedia.org/wiki/Projekt_205 |
| `wp_pt_wisla` | Wisla (Prj 664) PT | Poland | 4 |  | 4 (at cap) | high | Bitny Bystry (Jan 72) Dzielny (Jul 72) Dziarski (Oct 72); the other 4 commissioned 1973 (the game lists all 8). Start already at cap. https://en.wikipedia.org/wiki/Project_664-class_torpedo_boat |
| `wp_skr_krivak1` | Krivak I (Prj 1135) SKR | Soviet | 4 |  | 4 (at cap) | high | Bditelny 1970 Bodry 1971 Dostoyny 1971 Svirepy 29 Dec 1972. Start already at cap. https://en.wikipedia.org/wiki/Krivak-class_frigate |
| `wp_mrk_nanuchka` | Nanuchka I (Prj 1234) MRK | Soviet | 7 |  | 0 | medium | Burya Briz Vikhr Volna Grad Groza (26 Dec 72) Grom (28 Dec 72) = 7 per en.wiki; ru.wiki enrols Groza/Grom 31 Jan 1973 (5). Game lists all 17. https://en.wikipedia.org/wiki/Nanuchka-class_corvette |
| `wp_rkr_kynda` | Kynda (Prj 58) RKR | Soviet | 4 |  | 2 | high | All 4. |
| `wp_rkr_kresta1` | Kresta I (Prj 1134) RKR | Soviet | 4 |  | 3 | high | All 4. |
| `wp_ssn_november` | November (Prj 627A) SSN | Soviet | 12 |  | 4 | high | 13 built minus K-8 (lost 1970). https://en.wikipedia.org/wiki/November-class_submarine |
| `wp_ssgn_echo2` | Echo II (Prj 675) SSGN | Soviet | 29 |  | 5 | high | 29 commissioned 1963-68; none lost. https://en.wikipedia.org/wiki/Echo-class_submarine |
| `wp_vt_boris_chilikin` | Boris Chilikin (Prj 1559V) AOR | Soviet | 2 |  | 2 (at cap) | medium | Boris Chilikin 1971 + Vladimir Kolechitskiy 1972 (game lists all 6). Start at cap; start uses Dmitry Galkin (a later ship of the class, real Soviet hull, counted). https://www.globalsecurity.org/military/world/russia/1559v-units.htm |
| `wp_bpk_kresta2` | Kresta II (Prj 1134A) BPK | Soviet | 4 |  | 3 | high | Kronshtadt Isakov Nakhimov Makarov (1969-72); Voroshilov 1973. https://en.wikipedia.org/wiki/Kresta_II-class_cruiser |
| `wp_ssn_victor1` | Victor I (Prj 671) SSN | Soviet | 11 |  | 3 | high | 11 completed by 15 Dec 1972 (K-398 the 11th); K-454 Oct 1973. https://navypedia.org/ships/russia/ru_ss_k38.htm |
| `wp_pkr_moskva` | Moskva (Prj 1123) PKR | Soviet | 2 |  | 2 (at cap) | high | Moskva + Leningrad. Start at cap. |
| `wp_bpk_kara` | Kara (Prj 1134B) BPK | Soviet | 1 |  | 1 (at cap) | high | Nikolayev (Dec 1971); Ochakov 1973. Start at cap. |
| `wp_ssgn_charlie1` | Charlie I (Prj 670) SSGN | Soviet | 11 |  | 3 | high | All 11 completed 1967 - 26 Dec 1972 (K-429 Sep 72). Game lists 10: K-429 in names.csv. https://navypedia.org/ships/russia/ru_ss_k43.htm |
| `wp_ssn_victor2` | Victor II (Prj 671RT) SSN | Soviet | 1 |  | 1 (at cap) | high | K-387 completed 30 Dec 1972 (0 on start date). Start at cap. https://navypedia.org/ships/russia/ru_ss_k387.htm |
| `wp_ssn_alfa` | Alfa (Prj 705) SSN | Soviet | 1 (now 1) |  | 1 (at cap) | high | K-64 commissioned Dec 1971 crippled 1972. Current max 1 = proposed. Start at cap. |

## Not in the catalogue but present at start (no cap proposed)

- Pacific campaigns: `usn_ddg_adams_early` (Towers; pool `adams85`), `wp_bpk_kashin` (4 EA / 3 Red Tide; pool `kashin85`), `wp_skr_petya2` 4 (Petya II, 22), `wp_ptg_tarantul_re` 6 (export Tarantul I; Soviet navy had 1 Tarantul I), `wp_ptg_osa1` 6, `wp_pt_shershen` 2, `wp_pt_stenka` 3, `wp_pt_turya` 4.
- Atlantic: red `wp_kr_sverdlov` 4, `wp_bpk_kanin` 4, `wp_ss_romeo` 8 (6 Egyptian), `wp_skr_petya2` 2, `wp_pt_shershen` 12, `wp_pt_turya` 4, `wp_pb_zhuk_ME` 4 (Syria), `wp_msc_kondor_II` 4 (DDR), `rn_dd_z-class` 1 (Egypt); blue stand-in-only units `jmsdf_dd_yamagumo` 6, `jmsdf_dd_takatsuki` 6, `jmsdf_dd_minegumo` 2, `ir_ffg_alvand` 4, `ins_pt_saar` 6, `ins_ff_blackwood` 1, `ran_ddg_perth` 2, `ran_ss_oberon` 1, `rn_dd_battle` 1, `knm_fs_sleipner` 1 (all allied navies).

## Game data problems found during verification (do not affect the caps)

- Game lists hulls as in service that were not: Grisha (29 of 34 names are 1986-94 Prj 1124M boats; MPK-64 listed twice), Tarantul R-256/R-257, Ropucha BDK-46/54/61/64/67, Kashin Otvazhnyy (lost 1974), Foxtrot B-94/B-95/B-833/B-135/B-839 (written off by 1985 per ru.wiki), Gearing Forrest Royal DD-872 (Turkey 1971), Wisla (all 8 in 1972), Nanuchka (all 17 in 1972), Alligator Vilkov/Filchenkov (1972), Boris Chilikin (all 6 in 1972), Kazbek SKh-334 (1972), Kresta II Isachenkov in / Kronshtadt out (1972), Austin Coronado (AGF-11 from 1980).
- Game marks real hulls out of service: Enterprise (1985), Eisenhower (1987), LA SSN-694..699 (1986-87), Lapon (broken 1980|1972), Kilauea (1980), Saratoga (1972), Kashin Ognevoy (1972) / Odarennyy (1985), Foxtrot B-50 (1984).
- Other: Lütjens-class Rommel uses D-186 (Mölders' pennant; should be D-187); Wisla "ORP Bitny KD-452 " has a trailing space; Luda Kaifeng DD-109 shares her name with the game's Jianghu Kaifeng FF-520.
