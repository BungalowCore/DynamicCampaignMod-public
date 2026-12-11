# Making your own campaign

The Campaign Editor runs in your web browser, on this computer only. The game stays at its menu while you work.

## 1. Open the editor

In the game, open the Campaign menu, choose **Campaign Editor** (the last entry) and press **PLAY**. Your browser opens on the editor's campaign list. No campaign is open yet, so the tools on the left are greyed.

The mod's own campaigns are read-only. To change one, open it, then use **SAVE AS MY OWN COPY**, or **New, from a copy** in the campaign list.

## 2. Make a new campaign

In the campaign list, press **New, on an empty map**, then:

1. **Its name**: the folder it gets is shown under it.
2. **Starts (UTC)**: the date and time the war starts.
3. **Tables from**: one of the mod's campaigns, or **None, empty**. The editor picks the one whose start is nearest yours. It copies that campaign's shop, ranks and prices for your nations. Shipyards are not copied: you set them in Tables once you have bases.
4. **Side 1** and **Side 2**: give each a **Name**. Then add its nations with **+ nation**; these are the game's flags for its ships, aircraft and bases. The search knows common names, such as USSR or United States.
5. **+ country**: the countries each side holds on land. A country you leave out is neutral ground.
6. **Played by the player**: one side, the other, or **Either**. A side not played is the AI's only.
7. **DRAW THE THEATRE ON THE GLOBE**: drag a box on the globe with the left button, at least 3 degrees each way. While drawing, the right button turns the globe and the wheel zooms. Press **DONE** when the box is right.
8. **CREATE**. Until everything is filled in, the window says what is still missing. The game makes the campaign and its land map, then opens it on the **Check** window.

## 3. Bases

Open **Bases** on the left. Choose **New port**, **New naval base** or **New airfield**, then click the globe. A new base takes its side from the ground it stands on (on the coast, the land beside it), and that country's nation if the side has it; otherwise the nation of the side's nearest base. Both can be changed on the base's card.

Give it a **Name**. While the base is new, its id follows the name, unless you type an **Id** yourself. In the base's window you can set:

- **Kind**: only while the base is new.
- **Side**, **Nation**, **Weight** and **Income**.
- The **Depot** and **Homeland** ticks.

Esc goes back to the list of bases.

## 4. Forces

In a base's window, press **New force here**. At a port it makes a group of ships; at an airfield, a squadron. Add ships or aircraft from the game's list under it.

For a group of ships, **Starts** is **In port** or **At sea**. At sea puts it on the water nearest its base; drag it on the globe to move it.

## 5. Tables

Open **Tables** on the left:

- **What can be bought**: the shop of each side.
- **Ranks**: the ranks a player rises through.
- **Shipyards**: where each nation's new ships join the fleet. This needs your bases.

## 6. The land war (optional)

**Land units**, **Front line**, **Railways** and **Fronts** set up the war on land.

## 7. Check and save

Click **CHECK** in the strip at the top. It shows the game's own loader at work: a red mark stops the campaign from loading, a sand mark is a warning. Fix the red ones until it says **The game would load it, with warnings.** or **The game would load this campaign.**

Then press **SAVE** (Ctrl+S). If the game would refuse the campaign, nothing is written and the Check window says why.

## 8. Play it

Back in the game, your campaign is in the Campaign menu the next time it opens.

Your campaigns are kept in `%USERPROFILE%\AppData\LocalLow\Triassic Games\Sea Power\DynamicCampaignMod\mine\<folder>`, apart from the mod's own, so a mod update never touches them.
