# Assets and credits

What the mod ships besides its code, and where it comes from. The mod (its code, its campaign data and these files) is
under the MIT licence: see `LICENSE`.

| File | What it is | Made by | Rights |
|---|---|---|---|
| `mod/dynamic-campaign-logo.jpg` | The mod's logo in the game's Mod Manager | the mod's author (Bungalow) | MIT |
| `mod/dynamic_campaigns/east_asia_1985/campaign.json` | The East Asia 1985 campaign: its title ("DCM Pacific 1985: Island by Island"), story, bases and forces | the mod's author (Bungalow) | MIT |
| `mod/dynamic_campaigns/pacific_1985_red_tide/campaign.json` | The Pacific 1985 campaign played as Red: its title ("DCM Pacific 1985: Red Tide"), story, bases, forces and war plan | the mod's author (Bungalow) | MIT |
| `mod/dynamic_campaigns/atlantic_1972_hold_the_gap/campaign.json` | The Atlantic 1972 campaign played as NATO: its title ("DCM Atlantic 1972: Hold the Gap"), story, bases, forces and fronts | the mod's author (Bungalow) | MIT |
| `mod/dynamic_campaigns/atlantic_1972_red_storm_rising/campaign.json` | The Atlantic 1972 campaign played as the Warsaw Pact: its title ("DCM Atlantic 1972: Red Storm Rising", after Tom Clancy's novel's title), story, bases, forces, fronts and war plan | the mod's author (Bungalow) | MIT |
| `mod/dynamic_campaigns/black_sea_1985_tutorial/campaign.json` | The tutorial campaign: its title ("DCM Black Sea 1985 Tutorial: First Command"), story, bases, forces and its fourteen lessons | the mod's author (Bungalow) | MIT |
| `mod/dynamic_campaigns/*/hull_names.json`, `seal_spots.json` | A campaign's ship names for new hulls, and its SEAL insertion spots | the mod's author (Bungalow) | MIT |
| `mod/dynamic_campaigns/*/land_cells.bin`, `land_raster.bin`, `land_borders.bin` | The land war's ground, baked offline by `tools/LandBake` from [Natural Earth](https://www.naturalearthdata.com/)'s 1:50m country borders (adjusted to 1972 and 1985) and the game's heightmap | the mod's author (Bungalow), from Natural Earth data | Natural Earth: public domain; the bake: MIT |
| `mod/dynamic_campaigns/*/sectors.bin` | The campaign's sea and land sectors, baked offline from `campaign.json` and the game's heightmap | the mod's author (Bungalow) | MIT |
| `mod/portraits/*.png`, `mod/portraits/manifest.json` | The commanders' portraits, 86 of them, and the list of which navy each belongs to: fictional faces, no real person's likeness | the mod's author (Bungalow), generated with the FLUX image model (Black Forest Labs) | MIT |
| `mod/map_names/*.json` | The names of seas, straits and countries on the campaign map, one file per theatre | the mod's author (Bungalow) | MIT |
| `mod/career/awards.json` | Career's awards and their citations | the mod's author (Bungalow) | MIT |
| `mod/commanders/navies.json`, `mod/commanders/traits.json` | The navies the commanders are drawn from (ranks and names), and the commanders' traits | the mod's author (Bungalow) | MIT |
| `mod/editor/world/ne_50m_admin_0_countries.shp`, `.dbf` | The world's countries at 1:50m (Natural Earth admin-0, version 5.1.1), which the land bake reads when a campaign made in the editor is saved | [Natural Earth](https://www.naturalearthdata.com/) | Public domain |
| `mod/editor/world/countries.json` | The land bake's countries, made from those Natural Earth codes and adjusted to 1972 and 1985 | the mod's author (Bungalow), from Natural Earth data | Natural Earth: public domain; the list: MIT |

## What the logo is drawn with

The logo (both pictures above) was rendered from the logo's source page, which the repository doesn't keep (it is not shipped
either). The picture contains:

| What | From | Rights |
|---|---|---|
| The coastlines and countries | [world-atlas](https://github.com/topojson/world-atlas) `countries-50m` (1:50m), made from [Natural Earth](https://www.naturalearthdata.com/) data | Natural Earth: public domain; world-atlas: ISC |
| The title, "DYNAMIC CAMPAIGN" | Big Shoulders Display (Black), by Patric King, from Google Fonts | SIL Open Font License 1.1 |
| The labels and subtitles | IBM Plex Mono, by IBM, from Google Fonts | SIL Open Font License 1.1 |

It was drawn with D3 and topojson-client (ISC), which are in neither the picture nor the mod.

## The game's files

The mod reads Sea Power's own files at run time (unit files, the heightmap, the map tiles, the game's interface) and
ships none of them.

## Libraries

The mod is built against, and runs with, what the game and its mod loaders already install: Unity, NoesisGUI,
Newtonsoft.Json (the game's), BepInEx, HarmonyX and AnchorChain (or its successor Keel, which runs it unchanged). It ships none of them.
