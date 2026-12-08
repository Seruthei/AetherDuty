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
/// The team is the one you've put together in the game unless you let AetherDuty change it. What each window expects was found through AutoDuty.
/// </summary>
internal static class Crucible
{
    public const uint Beastmaster = 43;
    /// <summary>Degrees can be chosen after this quest.</summary>
    private const uint DegreeQuest = 71045;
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

    public static async Task Register(DutyInfo d, Configuration cfg, Action<string> status, CancellationToken ct)
    {
        int board = Board(d.Id);
        if (board == 0) throw new RunStopped($"{d.Name} isn't a board AetherDuty knows");
        if (cfg.CrucibleTeam == CrucibleTeam.Picks && cfg.CrucibleFamiliars.Count == 0) throw new RunStopped("Pick at least one familiar for the Crucible first");
        if (cfg.CrucibleDegree > 0 && !DegreesUnlocked) throw new RunStopped($"The Crucible's degrees need the quest \"{Services.Data.GetExcelSheet<Quest>().GetRowOrDefault(DegreeQuest)?.Name.ExtractText().Trim()}\"");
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
        if (cfg.CrucibleTeam != CrucibleTeam.AsSet)
        {
            status("Putting your Crucible team together");
            int size = TeamSize(d.Id);
            var tiers = CrucibleTiers.Of(cfg);
            if (cfg.CrucibleTeam == CrucibleTeam.Lowest)
            {
                await ReadRanks(board, size, status, ct);
                var who = ToLevel(ranks, Math.Max(3, size - cfg.CrucibleEmpty), cfg.CrucibleStrong, tiers);
                if (who.Count == 0) throw new RunStopped("Couldn't read which familiars you have. Choose another team for the Crucible");
                status("Putting your Crucible team together");
                await Assemble(who.Count, who, ct);
            }
            else if (cfg.CrucibleTeam == CrucibleTeam.Picks) await Assemble(size, cfg.CrucibleFamiliars, ct);
            else if (!tiers.ForTeam) await Assemble(size, null, ct);
            // One that can't be told apart would look like it isn't wanted. Assemble stops for that, so it's left to it.
            else if (CrucibleBoard.Team() is var now && now.Count < size) await Assemble(size, tiers.Fill(now.Select(f => f.Number), await Caught(ct), size), ct);
        }
        if (CrucibleBoard.Team().Count == 0) throw new RunStopped("Your Crucible team is empty. Put one together at Lauda first");
        if (cfg.CrucibleDegree >= 0 && DegreesUnlocked)
        {
            GameUi.Fire("XBMStageDetailList", 2, cfg.CrucibleDegree);
            await Wait.Ms(700, ct);
        }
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

    private static bool DegreesUnlocked => FFXIVClientStructs.FFXIV.Client.Game.QuestManager.IsQuestComplete(DegreeQuest);

    /// <summary>How many familiars a board takes.</summary>
    internal static int TeamSize(uint duty)
    {
        foreach (var row in Services.Data.GetExcelSheet<RawRow>(null, "XBMContent"))
            if (Convert.ToUInt32(row.ReadColumn(0)) == duty) return Convert.ToInt32(row.ReadColumn(1));
        return 10;
    }

    public static uint Icon(uint number) => Services.Data.GetExcelSheet<RawRow>(null, "XBMPet").GetRowOrDefault(number) is { } row ? Convert.ToUInt32(row.ReadColumn(4)) : 0;

    private static List<(uint Number, string Name)>? everyone;
    /// <summary>Every familiar there is, by its number in the bestiary.</summary>
    public static List<(uint Number, string Name)> Everyone
    {
        get
        {
            if (everyone != null) return everyone;
            var pets = Services.Data.GetExcelSheet<Pet>();
            everyone = [];
            foreach (var row in Services.Data.GetExcelSheet<RawRow>(null, "XBMPet"))
                if (row.RowId > 0 && pets.GetRowOrDefault(Convert.ToUInt32(row.ReadColumn(0)))?.Name.ExtractText() is { Length: > 0 } n) everyone.Add((row.RowId, char.ToUpper(n[0]) + n[1..]));
            return everyone;
        }
    }

    // ---------------- leveling ----------------

    /// <summary>Familiars' ranks, for one character and board, since a board can cap them. 0 when it couldn't be read.</summary>
    private static Dictionary<uint, int> ranks = [];
    private static (ulong Character, int Board) ranksOf;

    /// <summary>The strongest few to win the fights, then the lowest ranks. The first ones in the bestiary go first when they're equal.</summary>
    public static HashSet<uint> ToLevel(Dictionary<uint, int> ranks, int size, int strong, CrucibleTiers tiers)
    {
        var all = ranks.Where(r => !tiers.Home.Contains(r.Key)).ToList();
        var res = all.Where(r => r.Value > 0).OrderBy(r => tiers.Bench.Contains(r.Key)).ThenBy(r => tiers.Place(r.Key)).ThenByDescending(r => r.Value).ThenBy(r => r.Key).Take(Math.Min(strong, size)).Select(r => r.Key).ToHashSet();
        foreach (var r in all.OrderBy(r => r.Value).ThenBy(r => r.Key))
            if (res.Count < size) res.Add(r.Key);
        return res;
    }

    private static void NoteTeam()
    {
        foreach (var f in CrucibleBoard.Team()) if (f.Number != 0) ranks[f.Number] = f.Rank;
    }

    /// <summary>
    /// Only the team's ranks are always on show. The others are read once by pointing at them in the bestiary, or if that
    /// shows nothing, by taking them into the team for a moment. After that only the team can have changed.
    /// </summary>
    private static async Task ReadRanks(int board, int size, Action<string> status, CancellationToken ct)
    {
        if (ranksOf != (Services.PlayerState.ContentId, board)) (ranks, ranksOf) = ([], (Services.PlayerState.ContentId, board));
        NoteTeam();
        status("Reading your familiars' ranks");
        await OpenBook(ct);
        bool pointing = true;
        int failed = 0;
        for (uint left = Bestiary().Pages; left > 0; left--)
        {
            foreach (var (slot, number) in Bestiary().Caught)
            {
                if (ranks.GetValueOrDefault(number) > 0) continue;
                ranks[number] = 0;
                if (pointing)
                {
                    GameUi.Fire(Book, 5, slot);
                    if (await Wait.For(() => Detail() is var d && d.Number == number && d.Rank > 0, 1200, ct)) { ranks[number] = Detail().Rank; continue; }
                    pointing = false;
                    RunLog.Add("Crucible: pointing at a familiar doesn't show its rank, so each one joins the team for a moment", LogKind.Detail);
                }
                if (failed >= 3) continue;
                if (CrucibleBoard.Team() is { } team && team.Count >= size) await TakeOut(team[^1], ct);
                if (await Add(slot, number, ct)) NoteTeam(); else failed++;
            }
            if (left == 1 || !await NextPage(ct)) break;
        }
        await CloseBook(ct);
        RunLog.Add($"Crucible: {ranks.Count(r => r.Value > 0)} of {ranks.Count} familiars' ranks are known", LogKind.Detail);
    }

    private static unsafe (uint Number, int Rank) Detail()
    {
        if (!GameUi.IsReady(Book) || GameUi.Get(Book)->AtkValuesCount <= 273) return (0, 0);
        var w = new ReaderXBMMonsterNotebook(GameUi.Get(Book));
        return (w.CurrentNumber, w.CurrentRank);
    }

    // ---------------- the team ----------------

    private const string Party = "XBMPetParty", Book = "XBMMonsterNotebook", Filter = "XBMMonsterNotebookFilterSetting";

    private static async Task TakeOut(CrucibleBoard.Familiar f, CancellationToken ct)
    {
        int before = CrucibleBoard.Team().Count;
        GameUi.Fire(Party, 2, f.Index);
        bool gone = await Wait.For(() => GameUi.IsReady("ContextMenu"), 2000, ct);
        if (gone)
        {
            await Wait.Ms(200, ct);
            GameUi.Fire("ContextMenu", 0, 0, 0);
            gone = await Wait.For(() => CrucibleBoard.Team().Count < before, 3000, ct);
        }
        if (!gone) throw new RunStopped($"Couldn't take {f.Name} out of your Crucible team");
        RunLog.Add($"Crucible: took {f.Name} out of the team", LogKind.Detail);
        await Wait.Ms(300, ct);
    }

    private static async Task<bool> Add(int slot, uint number, CancellationToken ct)
    {
        var name = Everyone.Find(e => e.Number == number).Name;
        GameUi.Fire(Book, 5, slot);
        GameUi.Press(Book, FFXIVClientStructs.FFXIV.Component.GUI.AtkEventType.MouseDown, (uint)(4 + slot));
        bool added = await Wait.For(() => CrucibleBoard.Team().Exists(f => f.Number == number), 2000, ct);
        RunLog.Add(added ? $"Crucible: {name} joins the team" : $"Crucible: couldn't add {name} to the team", added ? LogKind.Detail : LogKind.Warning);
        await Wait.Ms(300, ct);
        return added;
    }

    private static async Task OpenBook(CancellationToken ct)
    {
        if (!GameUi.IsReady(Book)) GameUi.Fire(Party, 5);
        await Wait.Must(() => GameUi.IsReady(Book), 5000, "Couldn't open the bestiary", ct);
        await Wait.Ms(700, ct);
        if (!Bestiary().Filtered) return;
        GameUi.Fire(Book, 2);
        await Wait.Must(() => GameUi.IsReady(Filter), 3000, "Couldn't clear the bestiary's filter", ct);
        await Wait.Ms(300, ct);
        GameUi.Fire(Filter, 0u, "", 0u, 0u, 0u);
        await Wait.Must(() => !Bestiary().Filtered, 3000, "Couldn't clear the bestiary's filter", ct);
        await Wait.Ms(500, ct);
    }

    private static async Task<bool> NextPage(CancellationToken ct)
    {
        uint page = Bestiary().Page, pages = Bestiary().Pages;
        if (pages < 2) return false;
        GameUi.Fire(Book, 3, (page + 1) % pages);
        if (!await Wait.For(() => Bestiary().Page != page, 3000, ct)) return false;
        await Wait.Ms(400, ct);
        return true;
    }

    /// <summary>Everyone you've caught.</summary>
    private static async Task<HashSet<uint>> Caught(CancellationToken ct)
    {
        await OpenBook(ct);
        var res = new HashSet<uint>();
        for (uint left = Bestiary().Pages; left > 0; left--)
        {
            res.UnionWith(Bestiary().Caught.Select(c => c.Number));
            if (left == 1 || !await NextPage(ct)) break;
        }
        await CloseBook(ct);
        return res;
    }

    private static async Task CloseBook(CancellationToken ct)
    {
        GameUi.Fire(Book, 0);
        await Wait.For(() => !GameUi.IsReady(Book), 3000, ct);
        await Wait.Ms(300, ct);
    }

    /// <summary>Changes the team in the game. Nobody is added twice, and every change is checked before the next.</summary>
    /// <param name="only">Take exactly these, as far as they fit. Null keeps the team and fills it with anyone you've caught.</param>
    private static async Task Assemble(int size, HashSet<uint>? only, CancellationToken ct)
    {
        if (CrucibleBoard.Team().Exists(f => f.Number == 0)) throw new RunStopped("Couldn't tell who is in your Crucible team. Set the team to \"As set\" and put it together at Lauda");
        while (only != null && CrucibleBoard.Team().Find(f => !only.Contains(f.Number)) is { } other) await TakeOut(other, ct);
        bool Wanted(uint number) => (only == null || only.Contains(number)) && !CrucibleBoard.Team().Exists(f => f.Number == number);
        bool Done() => CrucibleBoard.Team().Count >= size || !Everyone.Exists(e => Wanted(e.Number));
        if (Done()) return;

        await OpenBook(ct);
        int refused = 0;
        for (uint left = Bestiary().Pages; left > 0 && !Done() && refused < 3; left--)
        {
            foreach (var (slot, number) in Bestiary().Caught)
            {
                if (!Wanted(number) || CrucibleBoard.Team().Count >= size) continue;
                if (!await Add(slot, number, ct) && ++refused >= 3) break;
            }
            if (left == 1 || Done() || !await NextPage(ct)) break;
        }
        await CloseBook(ct);
    }

    private static unsafe (uint Page, uint Pages, bool Filtered, List<(int Slot, uint Number)> Caught) Bestiary()
    {
        if (!GameUi.IsReady("XBMMonsterNotebook")) return (0, 0, false, []);
        var w = new ReaderXBMMonsterNotebook(GameUi.Get("XBMMonsterNotebook"));
        return (w.CurrentPage, w.PageCount, w.Filtered, w.CurrentPageEntries.Select((e, i) => (Slot: i, e.Number, e.Caught)).Where(e => e.Number != 0 && e.Caught).Select(e => (e.Slot, e.Number)).ToList());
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

/// <summary>Answers the windows of a board: who fights, who rests, what to take and buy.</summary>
internal sealed class CrucibleBoard(Configuration cfg, Func<bool> completed, Action<string> hold)
{
    private const int RestButton = 21, LeaveShop = 40, ContinueButton = 61;

    private readonly HashSet<int> tried = [];
    private List<int>? resting;
    private string window = "";
    private long next, acted = -10_000, resultSince = -1;
    private int answers;
    private readonly CrucibleItems items = new(cfg);
    private readonly HashSet<uint> unsold = [];
    private (uint Id, int Count) sale;
    private uint feed;
    private long fedAt = -60_000;

    /// <summary>The results came up. Null until then.</summary>
    public bool? Won { get; private set; }

    public sealed record Familiar(int Index, string Name, int Rank, uint Hp, uint MaxHp, bool Picked)
    {
        /// <summary>In the bestiary. 0 when it can't be told.</summary>
        public uint Number { get; init; }
        public bool Hungry { get; init; } = true;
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
        if (party && Team() is { Count: > 0 } team) seen = team;
        var now = GameUi.IsReady("XBMResult") ? "result"
            : party && GameUi.IsReady("XBMStageDetailList") ? "fight"
            : party && feed != 0 && Pause.Now - fedAt < 20_000 ? "feed"
            : GameUi.IsReady("XBMContentsItemShop") ? "shop"
            : GameUi.IsReady("XBMContentsTreasure") ? "treasure"
            : GameUi.IsReady("XBMContentsBooty") ? "booty"
            : party ? "camp" : "";
        if (now != window)
        {
            // A new window gets a moment to fill in.
            // Feeding is an errand in between: what was tried in the shop still counts after it.
            if (window == "feed") feed = 0;
            else if (now != "feed") { tried.Clear(); unsold.Clear(); sale = default; }
            (window, resting, answers) = (now, null, 0);
            fed.Clear();
            if (now.Length > 0) next = Pause.Now + 700;
            return;
        }
        switch (now)
        {
            case "result": Result(); break;
            case "fight": Fight(); break;
            case "": if (cfg.CrucibleItems) items.Tick(seen); break;
            case "feed": Feed(); break;
            case "shop": Shop(); break;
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
            .Select(e => new Familiar(e.index, e.Name?.TextValue ?? "", e.Rank, e.HP, e.MaxHP, e.SelectionIndex < 3) { Number = e.Number, Hungry = e.FedCurrent < e.FedMax }).ToList();
    }

    /// <summary>
    /// Who to click next so that three familiars that can fight are picked, or null when that's done. Keeps your own picks, unless you made
    /// a list of who's best: then those go.
    /// </summary>
    public static Familiar? NextPick(List<Familiar> team, HashSet<int> tried, CrucibleTiers tiers)
    {
        if (team.Find(f => f.Picked && !f.Alive && !tried.Contains(f.Index)) is { } down) return down;
        // One that's nearly down is the last choice, however strong it is.
        var can = team.Where(f => f.Alive && (f.Picked || !tried.Contains(f.Index)))
            .OrderBy(f => tiers.Bench.Contains(f.Number)).ThenByDescending(f => f.Health > 0.3f).ThenBy(f => tiers.Place(f.Number)).ThenByDescending(f => f.Rank).ThenByDescending(f => f.Hp).ToList();
        if (tiers.ForFights && can.Skip(3).FirstOrDefault(f => f.Picked && !tried.Contains(f.Index)) is { } worse) return worse;
        return team.Count(f => f.Picked) >= 3 ? null : can.Find(f => !f.Picked);
    }

    /// <summary>The two worst off get the rest. One that's knocked out can't be helped here.</summary>
    public static List<int> ToRest(List<Familiar> team) =>
        team.Where(f => f.MaxHp > 0 && f.Hp > 0 && f.Health < 0.6f).OrderBy(f => f.Health).Take(2).Select(f => f.Index).ToList();

    private void Fight()
    {
        var team = Team();
        if (team.Count == 0) return;
        if (!team.Exists(f => f.Alive)) { hold("every familiar is knocked out"); return; }
        if (NextPick(team, tried, CrucibleTiers.Of(cfg)) is { } f)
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

    private readonly HashSet<int> fed = [];
    /// <summary>The team as it last was in a window: the shop doesn't show it.</summary>
    private List<Familiar> seen = [];

    /// <summary>Feed is eaten at once, so the game asks who gets it.</summary>
    private void Feed()
    {
        var tiers = CrucibleTiers.Of(cfg);
        var eater = Team().Where(f => f.Alive && f.Hungry && !fed.Contains(f.Index) && CrucibleItems.Suits(feed, f.Number))
            .OrderBy(f => tiers.Bench.Contains(f.Number)).ThenBy(f => tiers.Place(f.Number)).ThenByDescending(f => f.Rank).ThenByDescending(f => f.Hp).FirstOrDefault();
        if (eater != null)
        {
            fed.Add(eater.Index);
            fedAt = Pause.Now;
            GameUi.Fire("XBMPetParty", 1, eater.Index);
            Did($"Giving {CrucibleItems.Name(feed)} to {eater.Name}", 1500);
        }
        else if (GameUi.Click("XBMPetParty", RestButton)) Did("Nobody else can eat this", 1500);
    }

    /// <summary>Remembers feed that was just taken, so the window that comes next isn't mistaken for a campsite.</summary>
    private void Taking(uint item)
    {
        answers = 0;
        if (CrucibleItems.KindOf(item) == CrucibleItems.Kind.Feed) (feed, fedAt) = (item, Pause.Now);
    }

    private unsafe void Shop()
    {
        var w = new ReaderXBMContentsItemShop(GameUi.Get("XBMContentsItemShop"));
        // First, so that it makes room and pays for something better.
        if (cfg.CrucibleSell && cfg.CrucibleUnwanted.Count > 0 && Sell(w.ItemEntriesValid.Select(i => i.Id).ToList(), w.OwnedEntriesOwned.Select(g => g.Id).ToList())) return;
        if (cfg.CrucibleShop)
        {
            var stock = w.StockEntries.Where(s => s.Listed && !s.Bought && !tried.Contains(s.purchaseIndex)).Select(s => new CrucibleItems.Offer(s.purchaseIndex, s.Item, s.Price)).ToList();
            if (CrucibleItems.NextBuy(stock, w.Coins, w.ItemEntriesValid.Select(i => i.Id).ToList(), w.OwnedEntriesOwned.Select(g => g.Id).ToHashSet(), 
                    f => seen.Exists(t => t.Alive && t.Hungry && CrucibleItems.Suits(f, t.Number)), cfg.CrucibleItems && seen.Exists(t => !t.Alive), CrucibleWishes.Of(cfg)) is { } buy)
            {
                tried.Add(buy.Index);
                Taking(buy.Item);
                GameUi.Fire("XBMContentsItemShop", 2, buy.Index);
                Did($"Buying {CrucibleItems.Name(buy.Item)} for {buy.Price} of {w.Coins}", 1500);
                return;
            }
        }
        if (GameUi.Click("XBMContentsItemShop", LeaveShop)) Did("Leaving the shop", 1500);
    }

    /// <summary>Sells one thing you never want. False when there's nothing left to sell.</summary>
    private bool Sell(List<uint> have, List<uint> gear)
    {
        // It's still there, so the shop doesn't take it.
        if (sale.Id != 0 && have.Concat(gear).Count(i => i == sale.Id) >= sale.Count && unsold.Add(sale.Id)) RunLog.Add($"Crucible: couldn't sell {CrucibleItems.Name(sale.Id)}", LogKind.Warning);
        sale = default;
        uint id = have.Concat(gear).FirstOrDefault(i => cfg.CrucibleUnwanted.Contains(i) && !unsold.Contains(i));
        if (id == 0) return false;
        sale = (id, have.Concat(gear).Count(i => i == id));
        if (CrucibleGame.Sell(id, gear.Contains(id))) Did($"Selling {CrucibleItems.Name(id)}", 1500);
        return true;
    }

    /// <summary>Takes the best thing there's room for, then leaves.</summary>
    private unsafe void Treasure()
    {
        var w = new ReaderXBMContentsTreasure(GameUi.Get("XBMContentsTreasure"));
        var gear = w.OwnedEntriesOwned.Select(g => g.Id).ToHashSet();
        var have = w.ItemEntriesValid.Select(i => i.Id).ToList();
        var wishes = CrucibleWishes.Of(cfg);
        foreach (var c in w.TreasureChoices.Where(c => c.Item != 0 && !c.Bought && !tried.Contains(c.treasureIndex) && CrucibleItems.Fits(c.Item, have, gear, wishes)).OrderByDescending(c => CrucibleItems.Value(c.Item, have, wishes)))
        {
            tried.Add(c.treasureIndex);
            Taking(c.Item);
            GameUi.Fire("XBMContentsTreasure", 2, (uint)c.treasureIndex);
            Did($"Taking {CrucibleItems.Name(c.Item)}", 1500);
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
        var have = w.ItemEntriesValid.Select(i => i.Id).ToList();
        var wishes = CrucibleWishes.Of(cfg);
        foreach (var c in w.LootChoices.Where(c => c.Item != 0 && !c.Taken && !tried.Contains(c.lootIndex) && CrucibleItems.Fits(c.Item, have, gear, wishes)).OrderByDescending(c => CrucibleItems.Value(c.Item, have, wishes)))
        {
            tried.Add(c.lootIndex);
            Taking(c.Item);
            GameUi.Fire("XBMContentsBooty", 4, c.lootIndex);
            Did($"Taking {CrucibleItems.Name(c.Item)}", 1000);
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
