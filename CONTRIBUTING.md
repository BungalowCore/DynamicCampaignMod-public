# Contributing

Changes are welcome: fixes, campaigns, data, new features. This page says how to get one in.

## Before you start

- For anything larger than a fix, open an issue first and say what you want to change. It saves you work if the idea does not fit.
- Bugs you only want to report go to the Discord (bug-reports forum) or an issue here, with the mod and game versions, what happened,
  and the "Dynamic Campaign Mod" lines from `BepInEx\LogOutput.log`. A save helps a lot.
- New campaigns do not need code: make them with the Campaign Editor (`docs/EDITOR-HOWTO.md`,
  `docs/DCM-Campaign-Editor-Manual.pdf`) and share the campaign folder, or propose it for the mod in a pull request under
  `mod/dynamic_campaigns/`.

## What you need

- Sea Power (Steam), the version named in `mod/_info.ini`, with the mod loader Keel (or Anchor Chain) installed.
- The .NET SDK (8 or later).
- The game's files are not in this repository and must never be added to it: no game DLLs, no game data, no decompiled game code.
  The build reads them from your own install.

## Build and test

```
dotnet build -c Release -p:SeaPowerDir="<your Sea Power folder>"
```

This deploys the mod into your game's `StreamingAssets\Dynamic Campaign Mod` folder (unsubscribe from the Workshop version while
you work, or the two collide). To compile without deploying:

```
dotnet msbuild DynamicCampaignMod.csproj -restore -t:Compile -p:Configuration=Release -p:SeaPowerDir="<your Sea Power folder>"
```

A Debug build (`dotnet build -c Debug`, or `-p:Configuration=Debug` above) is the same mod with the developer tools on: the F7
test menu on the campaign map, the Battle AI tests in Options (`docs/AI-TESTING.md`), the map timing overlay and timing lines in
the log (README, "Developer tools"). Release builds have none of them.

The tests need a snapshot of the game's unit data, which you generate once from your own game (README, "Regenerating the unit
snapshot"). Then:

```
dotnet run --project tests/Core.Tests            # all Core tests; add part of a test name to run only those
dotnet run --project tests/UI.Tests
```

There is no automatic build on GitHub, because the build needs the game. So please run the tests yourself and say in the pull
request what you ran. The Campaign Editor's page has its own suite (`tools/EditorHost`, see `tools/EditorHost/AGENT-BRIDGE.md`
and the README).

## Rules for a change

- **One topic per pull request**, against `main`, with a description of what changes for the player and how you tested it.
- **Core stays free of the game.** `src/Core` compiles without Unity or game assemblies (the tests build it that way); game
  calls belong in `src/Game`, panels in `src/UI`.
- **The mod owns its state; the game's map is a view.** Rules run on the mod's own campaign state, not on game objects.
- **Saves must keep loading.** A change to anything that is saved needs a test that an older save still loads.
- **Mechanics and balance are general rules**, the same for every campaign, not special cases in one campaign's data.
- **Performance first on the campaign map.** No per-frame work for things that do not move.
- **Tests with the change.** A fix comes with a test that failed before it. Changes to battle results must keep
  `BenchmarkHardTests` and `RatingsTests` green, or say why a range should move.
- **Land map files.** `LandBaker.cs`, `Shapefile.cs`, `LandBorders.cs`, `SectorMap.cs` and `mod/editor/world/countries.json` are
  fingerprinted, comments included. Touching them means new fingerprints and remaking every shipped campaign's land map in the
  same change. Avoid it unless that is the point of your change.
- **Comments explain the code**: what it does and why, in plain words. No names, no chat history.
- **Text players read** is plain English, short sentences, true to what the code does.

## Licence

The project is MIT licensed (`LICENSE`). By sending a pull request you agree that your contribution is published under the same
licence and that you have the right to contribute it. Third-party material needs its licence noted in `ASSETS.md`.

## Releases

The Steam Workshop item is published by the maintainer from `main`. A merged change reaches players with the next release.
