using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Threading;
using System.Threading.Tasks;
using AetherDuty.Game;
using ECommons.UIHelpers.AddonMasterImplementations;
using ECommons.UIHelpers.AtkReaderImplementations;
using Lumina.Excel;
using Lumina.Excel.Sheets;

namespace AetherDuty.Duty;

/// <summary>
/// The Crucible of the Unbroken, Beastmaster's boards. This is the way in; CrucibleBoard answers the windows inside.
/// The team is the one you've put together in the game. What each window expects was found through AutoDuty.
/// </summary>
internal static class Crucible
{
    public const uint Beastmaster = 43;
    private const uint Bentbranch = 3, CentralShroud = 148, EntranceTalk = 721872;
    private const string Texts = "custom/009/CtsXbmEntrance_00976";

    // The game shows a different Lauda depending on how far the story is.
    private static readonly uint[] Lauda = [1059316, 1059759, 1059339];
    private static readonly Vector3 LaudaAt = new(25.5f, -6, 67.5f);

    /// <summary>1 to 5, or 0 when the duty isn't a board.</summary>
    public static int Board(uint duty) => duty is >= 1088 and <= 1092 ? (int)duty - 1087 : 0;
    public static bool IsBoard(uint territory) => territory is >= 1339 and <= 1343;

    internal static string Text(uint row) => Services.Data.GetExcelSheet<RawRow>(null, Texts).GetRowOrDefault(row)?.ReadStringColumn(1).ExtractText() ?? "";
    internal static string TalkText() => Services.Data.GetExcelSheet<CustomTalk>().GetRowOrDefault(EntranceTalk)?.MainOption.ExtractText() ?? "";

    private static string Squash(string s) => string.Concat(s.Where(c => !char.IsWhiteSpace(c)));

    /// <summary>The game asks this when a new board would erase one you suspended. It's never answered with yes.</summary>
    internal static bool WouldErase(string question) => new uint[] { 9, 10 }.Select(Text).Any(t => t.Length > 0 && Squash(question).Contains(Squash(t), StringComparison.OrdinalIgnoreCase));

    public static async Task Register(DutyInfo d, Action<string> status, CancellationToken ct)
    {
        int board = Board(d.Id);
        if (board == 0) throw new RunStopped($"{d.Name} isn't a board AetherDuty knows");
        if (Services.ClientState.TerritoryType != CentralShroud)
        {
            if (!Travel.CanTeleport(Bentbranch)) throw new RunStopped("Getting to the Crucible needs the aetheryte at Bentbranch Meadows");
            status("Going to the Crucible");
            await Travel.Teleport(Bentbranch, CentralShroud, "Didn't get to the Central Shroud", ct);
        }
        await Travel.WalkTo(LaudaAt, 4, "Couldn't get to Lauda", ct);

        status($"Choosing {d.Name}");
        bool highlighted = false;
        long next = 0;
        await Wait.Must(() =>
        {
            if (GameUi.IsReady("SelectYesno")) Refuse();
            if (GameUi.IsReady("XBMPetParty") && GameUi.IsReady("XBMStageDetailList")) return true;
            if (Pause.Now < next) return false;
            next = Pause.Now + 700;
            if (GameUi.IsReady("XBMPetParty")) return false;
            if (GameUi.IsReady("XBMStageList"))
            {
                GameUi.Fire("XBMStageList", highlighted ? 1 : 2, board);
                highlighted = !highlighted;
            }
            else if (GameUi.IsReady("SelectIconString")) GameUi.SelectIconString(TalkText());
            else if (GameUi.IsReady("SelectString")) GameUi.SelectString(Text(1));
            else if (!GameUi.ClickTalk() && GameUi.Ready && Lauda.Select(GameUi.Find).FirstOrDefault(o => o is { IsTargetable: true }) is { } npc) GameUi.Interact(npc);
            return false;
        }, 90_000, $"Couldn't open {d.Name} at Lauda. Check that it's unlocked", ct);

        await Wait.Ms(700, ct);
        if (CrucibleBoard.Team().Count == 0) throw new RunStopped("Your Crucible team is empty. Put one together at Lauda first");
        GameUi.Fire("XBMStageDetailList", 8);
        // With a team that isn't full, it asks whether you're sure.
        await Wait.For(() =>
        {
            if (GameUi.IsReady("ContentsFinderConfirm") || GameUi.Loading) return true;
            var asked = GameUi.Question();
            if (asked.Length == 0) return false;
            if (WouldErase(asked)) Refuse();
            return GameUi.YesNo(true);
        }, 8000, ct);
    }

    private static void Refuse()
    {
        bool erase = WouldErase(GameUi.Question());
        GameUi.YesNo(false);
        throw new RunStopped(erase
            ? "You have a suspended Crucible board, and starting a new one would erase it. Finish it or give it up at Lauda first"
            : "Lauda asked something AetherDuty doesn't know, so it answered no");
    }
}

/// <summary>Answers the windows of a board: who fights, who rests, what to take. It never shops or uses items.</summary>
internal sealed class CrucibleBoard(Func<bool> completed, Action<string> hold)
{
    private const int MostItems = 10, RestButton = 21, LeaveShop = 40, ContinueButton = 61;

    private readonly HashSet<int> tried = [];
    private List<int>? resting;
    private string window = "";
    private long next, acted = -10_000, resultSince = -1;
    private int answers;

    /// <summary>The results came up. Null until then.</summary>
    public bool? Won { get; private set; }

    public sealed record Familiar(int Index, string Name, int Rank, uint Hp, uint MaxHp, bool Picked)
    {
        public bool Alive => MaxHp == 0 || Hp > 0;
        public float Health => MaxHp == 0 ? 1 : (float)Hp / MaxHp;
    }

    public void Tick()
    {
        if (Won != null || Pause.Now < next || GameUi.Loading) return;
        next = Pause.Now + 400;
        try { Answer(); }
        catch (Exception ex) when (ex is not RunStopped)
        {
            RunLog.Add(ex, "Reading a Crucible window failed");
            hold("couldn't read one of the Crucible's windows");
        }
    }

    private void Answer()
    {
        // Only questions that come right after something done here.
        if (GameUi.IsReady("SelectYesno"))
        {
            if (Pause.Now - acted < 3000 && answers < 5 && GameUi.YesNo(true)) answers++;
            return;
        }
        bool party = GameUi.IsReady("XBMPetParty");
        var now = GameUi.IsReady("XBMResult") ? "result"
            : party && GameUi.IsReady("XBMStageDetailList") ? "fight"
            : GameUi.IsReady("XBMContentsItemShop") ? "shop"
            : GameUi.IsReady("XBMContentsTreasure") ? "treasure"
            : GameUi.IsReady("XBMContentsBooty") ? "booty"
            : party ? "camp" : "";
        if (now != window)
        {
            // A new window gets a moment to fill in.
            (window, resting, answers) = (now, null, 0);
            tried.Clear();
            if (now.Length > 0) next = Pause.Now + 700;
            return;
        }
        switch (now)
        {
            case "result": Result(); break;
            case "fight": Fight(); break;
            case "shop": if (GameUi.Click("XBMContentsItemShop", LeaveShop)) Did("Leaving the shop", 1500); break;
            case "treasure": Treasure(); break;
            case "booty": Booty(); break;
            case "camp": Camp(); break;
        }
    }

    private void Did(string what, int wait)
    {
        acted = Pause.Now;
        next = Pause.Now + wait;
        RunLog.Add("Crucible: " + what, LogKind.Detail);
    }

    public static unsafe List<Familiar> Team()
    {
        if (!GameUi.IsReady("XBMPetParty")) return [];
        return new ReaderXBMPetParty(GameUi.Get("XBMPetParty")).TeamEntries.Where(e => e.IconId != 0)
            .Select(e => new Familiar(e.index, e.Name?.TextValue ?? "", e.Rank, e.HP, e.MaxHP, e.SelectionIndex < 3)).ToList();
    }

    /// <summary>Who to click next so that three familiars that can fight are picked, or null when that's done. Keeps your own picks.</summary>
    public static Familiar? NextPick(List<Familiar> team, HashSet<int> tried)
    {
        if (team.Find(f => f.Picked && !f.Alive && !tried.Contains(f.Index)) is { } down) return down;
        if (team.Count(f => f.Picked) >= 3) return null;
        // One that's nearly down is the last choice, however strong it is.
        return team.Where(f => f.Alive && !f.Picked && !tried.Contains(f.Index))
            .OrderByDescending(f => f.Health > 0.3f).ThenByDescending(f => f.Rank).ThenByDescending(f => f.Hp).FirstOrDefault();
    }

    /// <summary>The two worst off get the rest. One that's knocked out can't be helped here.</summary>
    public static List<int> ToRest(List<Familiar> team) =>
        team.Where(f => f.MaxHp > 0 && f.Hp > 0 && f.Health < 0.6f).OrderBy(f => f.Health).Take(2).Select(f => f.Index).ToList();

    private void Fight()
    {
        var team = Team();
        if (team.Count == 0) return;
        if (!team.Exists(f => f.Alive)) { hold("every familiar is knocked out"); return; }
        if (NextPick(team, tried) is { } f)
        {
            tried.Add(f.Index);
            GameUi.Fire("XBMPetParty", 1, f.Index);
            Did($"{(f.Picked ? "Taking out" : "Picking")} {f.Name}", 500);
            return;
        }
        GameUi.Fire("XBMStageDetailList", 8);
        Did("Starting the fight", 5000);
        tried.Clear();
    }

    private void Camp()
    {
        if (resting == null)
        {
            var team = Team();
            if (team.Count == 0) return;
            resting = ToRest(team);
        }
        if (resting.Count > 0)
        {
            GameUi.Fire("XBMPetParty", 1, resting[0]);
            resting.RemoveAt(0);
            Did("Picking who rests", 500);
        }
        else if (GameUi.Click("XBMPetParty", RestButton)) Did("Resting", 3000);
    }

    /// <summary>Takes the first thing that's new, as long as there's room, then leaves.</summary>
    private unsafe void Treasure()
    {
        var w = new ReaderXBMContentsTreasure(GameUi.Get("XBMContentsTreasure"));
        var gear = w.OwnedEntriesOwned.Select(g => g.Id).ToHashSet();
        if (w.ItemEntriesValid.Count() < MostItems || gear.Count < MostItems)
            foreach (var c in w.TreasureChoices)
            {
                if (c.Item == 0 || c.Bought || gear.Contains(c.Item) || !tried.Add(c.treasureIndex)) continue;
                GameUi.Fire("XBMContentsTreasure", 2, (uint)c.treasureIndex);
                Did("Taking a treasure", 1500);
                return;
            }
        GameUi.Fire("XBMContentsTreasure", 0);
        Did("Leaving the treasure", 1500);
    }

    private unsafe void Booty()
    {
        var w = new ReaderXBMContentsBooty(GameUi.Get("XBMContentsBooty"));
        if (!w.LootCoinsTaken && w.LootCoins > 0 && tried.Add(-1))
        {
            GameUi.Fire("XBMContentsBooty", 3);
            Did("Taking the coins", 1000);
            return;
        }
        var gear = w.OwnedEntriesOwned.Select(g => g.Id).ToHashSet();
        if (w.ItemEntriesValid.Count() < MostItems || gear.Count < MostItems)
            foreach (var c in w.LootChoices)
            {
                if (c.Item == 0 || c.Taken || gear.Contains(c.Item) || !tried.Add(c.lootIndex)) continue;
                GameUi.Fire("XBMContentsBooty", 4, c.lootIndex);
                Did("Taking a reward", 1000);
                return;
            }
        GameUi.Fire("XBMContentsBooty", 0);
        Did("Leaving the rewards", 1500);
    }

    private unsafe void Result()
    {
        var w = new ReaderXBMResult(GameUi.Get("XBMResult"));
        bool won = completed() || w.BossScore > 0;
        if (resultSince < 0) resultSince = Pause.Now;
        // The numbers and the button may only be there once the results have counted up. After a loss they're left open for you.
        if (won ? !GameUi.Click("XBMResult", ContinueButton) && Pause.Now - resultSince < 30_000 : Pause.Now - resultSince < 10_000) return;
        RunLog.Add($"Crucible results: score {w.TotalScore}, boss {w.BossScore}");
        Won = won;
    }
}
