using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Threading;
using System.Threading.Tasks;
using AetherDuty.Game;
using ECommons.Automation;
using ECommons.UIHelpers.AddonMasterImplementations;
using ECommons.UIHelpers.AtkReaderImplementations;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.Game.UI;
using Lumina.Excel;

namespace AetherDuty.Duty;

/// <summary>Command missions: dungeons with your Grand Company squadron. They start in the barracks.</summary>
internal static class Squadron
{
    private const int Soldiers = 3;

    private sealed record Place(uint City, uint Door, Vector3 At, uint Barracks, uint Sergeant);

    private static readonly Dictionary<byte, Place> Places = new()
    {
        [1] = new(128, 2007527, new(98.0f, 41.3f, 62.8f), 536, 1016986),
        [2] = new(132, 2006962, new(-80.2f, 0.5f, -7.0f), 534, 1016924),
        [3] = new(130, 2007529, new(-153.3f, 5.2f, -98.0f), 535, 1016987),
    };

    private static unsafe byte Company() => PlayerState.Instance()->GrandCompany;
    private static unsafe int Seals() => (int)InventoryManager.Instance()->GetCompanySeals(Company());

    /// <summary>Why a command mission can't start on this character, or null.</summary>
    public static string? Problem(DutyInfo d)
    {
        if (!Places.TryGetValue(Company(), out var p)) return "Squadrons need a Grand Company";
        if (Seals() < d.SquadronSeals) return $"{d.Name} with your squadron costs {d.SquadronSeals:N0} company seals; you have {Seals():N0}";
        if (Party.Size > 1) return "Squadrons can't come along while you're in a party";
        return Ipc.LifestreamInstalled || Services.ClientState.TerritoryType == p.Barracks ? null : "Squadrons need the Lifestream plugin to get to your barracks, or go there yourself first";
    }

    public static async Task Register(DutyInfo d, Configuration cfg, Action<string> status, CancellationToken ct)
    {
        var p = Places[Company()];
        await Enter(p, status, ct);

        status("Talking to the squadron sergeant");
        var menu = MenuText();
        await Wait.Must(() => GameUi.Find(p.Sergeant) != null, 15_000, "Couldn't find the squadron sergeant", ct);
        await Travel.WalkTo(GameUi.Find(p.Sergeant)!.Position, 4, "Couldn't reach the squadron sergeant", ct);
        long next = 0;
        await Wait.Must(() =>
        {
            if (GameUi.IsReady("GcArmyCapture")) return true;
            if (Pause.Now < next) return false;
            next = Pause.Now + 800;
            // A mission your squadron finished in the meantime is reported first.
            if (GameUi.IsReady("GcArmyExpeditionResult")) { Report(); return false; }
            if (GameUi.ClickTalk() || GameUi.SelectString(menu)) return false;
            if (GameUi.Ready && GameUi.Find(p.Sergeant) is { } o) GameUi.Interact(o);
            return false;
        }, 30_000, "The command missions didn't open. Check that they're unlocked and your squadron isn't away on a mission", ct);

        status($"Choosing {d.Name}");
        await Wait.Ms(700, ct);
        int at = -1;
        await Wait.Must(() => (at = WindowText.PositionOf("GcArmyCapture", d.Name, Missions())) >= 0, 5000, $"{d.Name} isn't in your command missions yet", ct);
        Fire("GcArmyCapture", 11, at);
        await Wait.Ms(700, ct);
        Fire("GcArmyCapture", 12, at);
        await Wait.Must(() => GameUi.IsReady("GcArmyMemberList") && Members().Count > 0, 8000, "The squadron list didn't open", ct);
        await Wait.Ms(500, ct);
        await Muster(d, cfg, ct);
        await Wait.Ms(500, ct);
        Fire("GcArmyCapture", 13);
        // Some missions ask once more, for example about the seals they cost.
        await Wait.For(() => GameUi.IsReady("ContentsFinderConfirm") || GameUi.Loading || GameUi.YesNo(true), 5000, ct);
    }

    public static bool HasBarracks => Places.ContainsKey(Company());

    public static Task ToBarracks(CancellationToken ct) =>
        Places.TryGetValue(Company(), out var p) ? Enter(p, _ => { }, ct) : throw new RunStopped("The barracks need a Grand Company");

    private static async Task Enter(Place p, Action<string> status, CancellationToken ct)
    {
        if (Services.ClientState.TerritoryType == p.Barracks) return;
        status("Going to your squadron's barracks");
        if (Services.ClientState.TerritoryType != p.City || GameUi.Find(p.Door) == null) await Travel.ToGrandCompany(ct);
        await Travel.WalkTo(p.At, 3.5f, "Couldn't reach the barracks", ct);
        long next = 0;
        await Wait.Must(() =>
        {
            if (Services.ClientState.TerritoryType == p.Barracks && GameUi.Ready) return true;
            if (GameUi.Loading || Pause.Now < next) return false;
            next = Pause.Now + 1000;
            if (!GameUi.YesNo(true) && GameUi.Ready && GameUi.Find(p.Door) is { } o) GameUi.Interact(o);
            return false;
        }, 60_000, "Couldn't enter the barracks", ct);
    }

    // ---------------- who comes along ----------------

    private enum Role { Tank, Healer, Damage }

    private static Role RoleOf(ReaderGCArmyMemberList.SquadronClassType c) => c switch
    {
        ReaderGCArmyMemberList.SquadronClassType.Gladiator or ReaderGCArmyMemberList.SquadronClassType.Marauder => Role.Tank,
        ReaderGCArmyMemberList.SquadronClassType.Conjurer => Role.Healer,
        _ => Role.Damage,
    };

    private static async Task Muster(DutyInfo d, Configuration cfg, CancellationToken ct)
    {
        var all = Members();
        // Your own choice stays, unless you asked for the lowest levels or it isn't complete.
        if (!cfg.SquadronLowest && all.Count(m => m.Selected) == Soldiers) return;

        var open = new Dictionary<Role, int> { [Role.Tank] = 1, [Role.Healer] = 1, [Role.Damage] = 2 };
        open[PathRules.InRole("Tanks") ? Role.Tank : PathRules.InRole("Healers") ? Role.Healer : Role.Damage]--;
        var want = new HashSet<int>();
        foreach (var m in all.Where(m => m.Level >= d.SquadronLevel).OrderBy(m => m.Level))
            if (open[RoleOf(m.Role)] > 0) { open[RoleOf(m.Role)]--; want.Add(m.Index); }
        if (want.Count < Soldiers) throw new RunStopped($"Your squadron can't fill a party for {d.Name}. It needs a tank, a healer and damage dealers of level {d.SquadronLevel} or higher, counting you");

        // Make room first: no more than three can be selected.
        foreach (var m in all.Where(m => m.Selected && !want.Contains(m.Index))) await Toggle(m.Index, ct);
        foreach (var m in all.Where(m => !m.Selected && want.Contains(m.Index))) await Toggle(m.Index, ct);
        if (!await Wait.For(() => Members().Where(m => m.Selected).Select(m => m.Index).ToHashSet().SetEquals(want), 3000, ct)) throw new RunStopped("Couldn't select your squadron members");
        RunLog.Add("Squadron: " + string.Join(", ", all.Where(m => want.Contains(m.Index)).Select(m => $"{m.Name} {m.Level}")));
    }

    private static async Task Toggle(int index, CancellationToken ct)
    {
        Fire("GcArmyMemberList", 11, index);
        await Wait.Ms(400, ct);
    }

    private static unsafe List<(int Index, string Name, int Level, bool Selected, ReaderGCArmyMemberList.SquadronClassType Role)> Members()
    {
        var a = GameUi.Get("GcArmyMemberList");
        return a == null ? [] : new ReaderGCArmyMemberList(a).Entries.Select((m, i) => (i, m.Name, m.Level, m.Selected, m.ClassType)).ToList();
    }

    // ---------------- windows ----------------

    private static HashSet<string>? missions;

    /// <summary>The names of all command missions, to find their rows in the window.</summary>
    private static HashSet<string> Missions() => missions ??= Services.Data.GetExcelSheet<Lumina.Excel.Sheets.GcArmyCapture>()
        .Select(c => c.Content.ValueNullable?.Name.ExtractText() ?? "").Where(n => n.Length > 0).ToHashSet(StringComparer.OrdinalIgnoreCase);

    private static string MenuText()
    {
        var text = Services.Data.Excel.GetSheet<RawRow>(name: "custom/003/ComArmGcArmyOfficer_00342").GetRowOrDefault(12)?.ReadStringColumn(1).ExtractText() ?? "";
        return text.Length > 0 ? text : throw new RunStopped("Couldn't read the sergeant's menu text");
    }

    private static unsafe void Report() => new AddonMaster.GcArmyExpeditionResult(GameUi.Get("GcArmyExpeditionResult")).Complete();

    private static unsafe void Fire(string window, params object[] values)
    {
        var a = GameUi.Get(window);
        if (a != null) Callback.Fire(a, true, values);
    }
}
