# AetherDuty: automatic dungeon runs, leveling and loot farming for FFXIV

A Dalamud plugin for Final Fantasy XIV (FFXIV) that runs duties on a loop, with Duty Support, Trusts, squadrons or unsynced.
It levels your jobs and Trust members, shows each dungeon's loot table, keeps the items you pick safe from desynthesis, Grand
Company turn-ins and discarding, and stops once you have as many as you want.

**[Install it](#install)** with one link, or **[join the Discord](https://discord.gg/UsTnrZvrsK)** for help, update news, bug
reports and ideas.

![AetherDuty running Holminster Switch with a Trust party, six of ten runs done](images/run.png)

> **Early version.** Much of this hasn't been tested in the game yet, so stay nearby while it runs. Desynthesis, turn-ins,
> selling cards and discarding get rid of items for good. They're switched off until you turn them on.

> **At your own risk.** This automates gameplay, which is against the game's terms of service. Dalamud's official repository
> wouldn't accept it.

## Why AetherDuty

- **Leveling that does the math.** It picks the dungeon with the most EXP an hour for your job and gear, using your own run
  times, counts your bonuses, and tells you about how many runs the next level takes. With the SkipCutscene plugin, it runs
  The Praetorium from 50 to 62.
- **Your loot stays safe.** Keep any item from a duty's loot table, set how many you want, and the runs stop once you have them.
  Desynthesis and turn-ins only touch what the runs brought in, and the log says why anything stayed.
- **It carries on by itself.** If you die too often it leaves and tries again, if the game disconnects it logs back in, and
  between runs it can repair, eat, desynthesize, turn gear in and send out your retainers.
- **You can see what happened.** A summary of every session, your EXP and what came from bonuses, a desynthesis history, and
  the log of every run for 7 days, ready to copy into a bug report.
- **Fixes come fast.** Reports in the Discord usually get fixed the same day.

## A look inside

The pictures use made-up runs and levels. The icons, dungeons and loot are the game's own.

### Pick it and press Start

Every duty's loot table, with drop chances where they're known. Keep an item, or stop the runs once you have enough:

![The loot table for Holminster Switch, with two items kept and the runs set to stop after two of one](images/loot.png)

When the runs are done, the window's header ripples so you can see it from across the room:

![The top of the AetherDuty window as a run finishes: the bar fills, then light ripples out from the crest](images/finish.gif)

### Every number, shown

Trust leveling works out the quickest order of runs to get every member to the highest level, and says when it has proven nothing is quicker.
It compares itself with the usual ways of doing it, and every run says why it picked that dungeon:

![The Trust plan for Endwalker: 12 runs in about 5h 41m, against 15 runs for switching job every run, with each run's party and their levels after](images/trust-plan.png)

Why the dungeon with the most EXP isn't always the pick: members stop at the level cap, and EXP past it is thrown away. AetherDuty only
takes the longer dungeon when it saves a whole run.

Run times are kept for each of your jobs, since a tank and a damage job can clear at different speeds; a job you haven't run a
dungeon on borrows the time from one of the same kind. And since your own jobs level up along the way, the plan can also be shown
as it's expected to re-plan, with where a job opens a new dungeon.

![Two bar charts: for a member 25M EXP from 90, Tower of Zot and Tower of Babil both take 4 runs, so the shorter Zot wins; at 30M, Babil saves a run and wins](images/why-fewer-runs.png)

### When something goes wrong

You'll know at a glance: the progress bar shatters and the header turns red until you look.

![The top of the AetherDuty window as a run fails: the progress bar breaks apart, the header turns red, and a heartbeat line runs along its bottom](images/failure.gif)

The log of every run is kept for 7 days, with the runs that had trouble marked. One click copies it for a bug report, with your
character's name and Windows user name left out:

![The Log page's last 7 days: runs by day, each with a Copy log button, and the ones with deaths or a crash marked as issues](images/logs.png)

## What you need

- [vnavmesh](https://github.com/awgil/ffxiv_navmesh), which does the walking
- BossMod or BossMod Reborn, which moves, dodges and attacks
- Optional:
  - Wrath Combo or Rotation Solver: attacks instead of BossMod
  - Lifestream: travels to your Grand Company, inns and houses, and between characters, and logs back in after a lost connection
  - AutoRetainer: looks after your other characters, and your retainers if you don't want AetherDuty to do that
  - Gearsetter: knows which gear is an upgrade, so it can be kept or put on
  - Stylist: chooses your best gear instead of the game
  - GlamourLog: stores gear in the glamour dresser
  - Knightshopper: buys what's on your list there between runs
  - AutoSeller or AetherMarket: sells and reprices through your retainers between runs

## Install

1. In game, type `/xlsettings` and open the **Experimental** tab.
2. Under **Custom Plugin Repositories**, paste this link into the empty box:
   ```
   https://raw.githubusercontent.com/Seruthei/AetherPlugins/main/repo.json
   ```
3. Click **+**, then **Save and Close**.
4. Type `/xlplugins`, search for **AetherDuty** and click **Install**.
5. Open it with `/aetherduty` or `/aed`, pick a duty and press Start.

That one link also lists [AetherTweaks](https://github.com/Seruthei/AetherTweaks) (quality-of-life tweaks) and
[AetherMarket](https://github.com/Seruthei/AetherMarket) (sells through your retainers), so you only need it once. If you added AetherDuty's own link
before, you can remove it so nothing shows up twice.

## What it does

- **Running:** one duty, a playlist, or leveling that picks the dungeon with the most EXP an hour for your job and gear.
- **Leveling several jobs:** list jobs and the level for each, like Ninja to 80 and then Warrior. Between runs it puts on the next
  job's gear set and carries on. Off until you turn it on.
- **Leveling Trust members:** gets every Trust member to their highest level in the fewest runs, from wherever each one is now.
  Before every run it reads their levels, works out the quickest order of runs, and switches between your tank, damage and
  (if you have one) healer job to bring the right three along. It shows the whole plan, how it compares with other ways, and whether it's proven the
  quickest. Off until you turn it on.
- **EXP:** compares what the dungeons your job can do give, and about how many runs the next level takes. It counts the
  bonuses you have active, like the Armoury Bonus, rested EXP, earrings, food and Free Company buffs. History and the summary show
  what you really got, and how much of it came from bonuses.
- **Finding a duty:** filter by type, difficulty, way in and expansion.
- **Ways in:** Duty Support, Trust, Squadron, unsynced, variant dungeons, Hall of the Novice, Beastmaster's Crucible and the
  Duty Finder. The Duty Finder can match you with other players, who may notice automated play.
- **The Crucible:** choose the degree and the team, or leave both as you set them in the game. It picks who fights, rests, shops
  with the board's tokens and uses items. It can also bring your lowest ranks along to level them. List the gear, items and
  familiars you want first or never. It never erases a suspended board.
- **Pausing:** take over whenever you like. Resume carries on from where you're standing.
- **Getting stuck:** it looks for another path first, then goes back to the entrance and tries again from there. If that doesn't
  help, it leaves and starts the duty over, or pauses if you prefer. With other players it always pauses instead of leaving.
- **Loot:** drops for each boss and coffer, with chances where they're known. Keep an item, or stop after a number of them.
- **Find an item:** search every duty's loot, and **Farm this** picks the duty and sets the goal. Each goal shows roughly how many
  runs and how much time it still takes.
- **Wondrous Tails:** reads your journal and puts the open duties on a playlist, unsynced where your level allows it. It never adds
  anything that needs the Duty Finder, and you place the stickers yourself.
- **Loot rolls:** need, greed or pass for you. Items you keep or have a goal for, and unlocks you don't have yet, get the best
  roll. If you use LazyLoot, turn off its automatic rolling first.
- **Between runs:** best gear, repairs, materia, food, potions, desynthesis, Expert Delivery, and your own chat commands. It can
  also open gear coffers, learn new cards, minions and music, sell spare cards, and discard items you put on a list. You can
  change the order. When the food or a potion you use is running out, it says so at the top of the window.
- **Gear you took off:** after putting on your best gear, it can go to your bags (so it can be stored, desynthesized or turned in)
  or to the armoury chest. Repairs can also cover the gear in your bags and armoury chest, not only what you're wearing.
- **Keeping gear by colour:** tick green, blue or purple, in any mix, and that gear is never desynthesized or turned in.
- **Desynthesis history:** what was desynthesized and what came out of it, added up on the History page. After each round it
  also says which gear stayed and why, like "you had it before" or "your GSM is below level 30".
- **Grand Company:** turns gear in after every run or when your bags fill up, and spends seals on what's on your list. Normally that's
  only drops from your runs. **Turn in all gear in my bags** includes what you already had. Items you keep stay safe either way.
- **Right now:** do most of those things one at a time, or travel to an inn, a house or your Grand Company, with a button or a command.
- **Storing gear:** in the armoire or the glamour dresser. GlamourLog chooses what goes in the dresser, so your keep list doesn't
  apply there.
- **Retainers:** collects what they found and sends them out again between runs, by itself or with AutoRetainer. It can also take
  their gil and give them duplicates. Giving duplicates doesn't follow your keep list.
- **Other characters:** lets AutoRetainer look after them between runs, then carries on.
- **Shopping:** lets Knightshopper buy what's on your list every few runs. What it buys isn't desynthesized, turned in or discarded
  for the rest of those runs.
- **Selling:** lets AutoSeller or AetherMarket sell and reprice through your retainers every few runs, the way you set it up
  there. Off until you turn it on.
- **Waiting:** at an inn, a house or your squadron's barracks. When Lifestream's walk to an inn gets stuck, it jumps, then walks
  the rest with vnavmesh. It can also go to another city's inn instead, if you turn that on.
- **Route builder:** records a route while you play a duty yourself. Edit it, try it out, or share it.
- **Stopping:** after a number of runs, at a loot goal, level or item level, when rested EXP or bag space runs out, or once you have
  every unlock from a duty, every piece stored, or the Blue Mage spells you picked.
- **Failed runs:** a run has failed after a number of deaths you choose. It then leaves and tries again, as often as you choose,
  before stopping.
- **Lost connection:** logs back in on the same character with Lifestream, then carries on in the duty or starts the next run.
- **When it's done:** play a sound, log out, close the game, shut down the PC, or hand over to AutoRetainer.
- **Summary:** when you come back, one card shows the runs, the time, gil, seals and everything you picked up.
- **Before you start:** anything in the way is listed with a button that fixes it or takes you to the setting.
- **When you're away:** flashes the taskbar and can post to a Discord webhook of your own when the runs end or need you. It
  pauses when a GM is nearby or writes to you, and for tells if you turn that on.
- **Trouble spots:** History shows the route steps where runs die, get stuck or fail most often.
- **Search:** Settings, Between runs and Goals each have a search box for their settings, and History can search your runs by
  duty, job, date or what went wrong, or show only the ones that didn't complete.
- **Quick setups:** Level a job, Farm one item, or Gil and seals, each set up with one click.
- **Profiles:** save your settings under a name and switch between them. The items you keep stay safe in all of them.
- **Other plugins:** can start and stop runs, do a chore, change settings, or ask for a break between runs. The calls are listed in
  [PluginCalls.cs](AetherDuty/PluginCalls.cs) and [Plugin.cs](AetherDuty/Plugin.cs).

## Something went wrong?

Press the bug icon at the top of the window, or type `/aed report`. Say what happened and press **Copy report**, then
paste it wherever you want to send it. Two more buttons also open a new GitHub post or #duty-discussion on the Aether Plugins
Discord. The report leaves out your character's name, your Windows user name and what
you typed into settings. The page shows everything that's copied before you send it.

Done more runs since? The log of every run is kept for 7 days. On the **Log** page, click **Last 7 days**, find the run and press
**Copy log**. Runs where something went wrong are marked. The same things are left out.

## Routes

The routes AetherDuty comes with are from [AutoDuty](https://github.com/erdelf/AutoDuty), made by its authors and contributors.
Thank you! Make your own with the route builder, or enter a folder of routes in the same format under **Settings > Routes** and
press **Reload**. Routes you make are kept with your settings, so updates don't change them.

**Check now**, in the same place, downloads routes that changed here since your version came out. AetherDuty only goes online for
that when you press it.

## Commands

| Command | What it does |
|---|---|
| `/aetherduty` or `/aed` | Opens the window |
| `/aetherduty start` | Starts or resumes |
| `/aetherduty pause` | Pauses or resumes |
| `/aetherduty finish` | Stops after the current run |
| `/aetherduty stop` | Stops right away |
| `/aetherduty report` | Reports a problem |
| `/aetherduty profile <name>` | Switches to a profile |
| `/aetherduty help` | Lists all commands |

These do one thing right away, following your settings under **Between runs**:

- `gear`, `repair`, `materia`, `retainers`, `shop`, `sell`, `learn`, `open`, `store`
- `desynth`, `turnin`, `cards`, `discard`: these get rid of items for good, and **typing them doesn't ask first**. The buttons do.
- `inn`, `home`, `shared`, `fc`, `apartment`, `barracks`, `gc`: travels there

For example, `/aed repair` or `/aed inn`.

## Make it yours

Open **Settings** and find **Appearance**.

- **Looks**: Aether, Abyss, Ember, Grove, Sakura or Graphite. One click changes every color in the window.
- **Glass**: a solid window, glass the game shows through, or blurred glass that softens the game behind it so text stays easy to read.
- **Living header**: the top of the window shows what's happening. Light drifts while nothing is going on, streams during a run, bursts when the run finishes and turns red if something went wrong. Turn it off if you'd rather it held still.

The magnifying glass at the top of the window finds any page or setting as you type, and can start or stop a run.

## Build it yourself (Windows)

1. Install the **.NET 10 SDK** (x64) and launch the game with Dalamud (XIVLauncher) at least once.
2. In the inner `AetherDuty` folder (the one with `AetherDuty.csproj`), run:
   ```
   dotnet build -c Debug
   ```
3. In game, add the full path to `AetherDuty\bin\Debug\AetherDuty.dll` under `/xlsettings` > **Experimental** >
   **Dev Plugin Locations**. Turn off the installed version first, so you don't run both.

## Support

AetherDuty is free and every feature stays free. If you'd like to say thanks, you can leave a tip on
[Buy Me a Coffee](https://buymeacoffee.com/seruthei) or support it monthly on
[Patreon](https://www.patreon.com/seruthei).

This is an unofficial fan project, not affiliated with or endorsed by Square Enix.

## License

GPL-3; see [LICENSE](LICENSE). This doesn't cover the routes, which belong to AutoDuty's authors. Credits for other people's work are in [NOTICE.md](NOTICE.md).
