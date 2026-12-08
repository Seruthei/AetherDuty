using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using AetherDuty.Game;
using FFXIVClientStructs.FFXIV.Client.Game.UI;
using Lumina.Excel.Sheets;

namespace AetherDuty.Loot;

/// <summary>Rolls on loot during runs.</summary>
public sealed class Roller(Configuration cfg)
{
    /// <summary>The game's own function behind the Need, Greed and Pass buttons. It only looks at indexes below 16.</summary>
    private const string Signature = "41 83 F8 ?? 0F 83 ?? ?? ?? ?? 48 89 5C 24 08";

    private unsafe delegate* unmanaged<FFXIVClientStructs.FFXIV.Client.Game.UI.Loot*, uint, uint, byte> roll;
    private bool looked;
    private long next;
    private readonly Dictionary<(uint Chest, uint Index), int> tries = new();

    private unsafe bool Find()
    {
        if (looked) return roll != null;
        looked = true;
        if (Services.SigScanner.TryScanText(Signature, out var at)) roll = (delegate* unmanaged<FFXIVClientStructs.FFXIV.Client.Game.UI.Loot*, uint, uint, byte>)at;
        else RunLog.Add("Loot rolls don't work with this version of the game yet, so you'll have to roll yourself", LogKind.Warning);
        return roll != null;
    }

    public void Start() => tries.Clear();

    /// <summary>What to do with an item, given the best the game allows for it. Null leaves it to you.</summary>
    /// <param name="known">Whether you've already learned it, or null when there's nothing to learn from it.</param>
    public static RollResult? Choose(RollMode mode, RollState allowed, bool kept, bool? known, bool passKnown, bool weekly)
    {
        if (mode == RollMode.Off || allowed > RollState.UpToPass) return null;
        var best = allowed == RollState.UpToNeed ? RollResult.Needed : allowed == RollState.UpToGreed ? RollResult.Greeded : RollResult.Passed;
        if (kept) return best;
        // Winning one uses up your chance for the week, so that's only done for something you asked for.
        if (weekly) return null;
        if (known == false) return best;
        if (known == true && passKnown) return RollResult.Passed;
        return mode switch
        {
            RollMode.Need => best,
            RollMode.Greed => best == RollResult.Needed ? RollResult.Greeded : best,
            _ => RollResult.Passed,
        };
    }

    private RollResult? Choose(in FFXIVClientStructs.FFXIV.Client.Game.UI.LootItem i)
    {
        if (i.ItemId == 0 || i.ChestObjectId is 0 or 0xE0000000 || i.RollResult != RollResult.UnAwarded) return null;
        uint id = i.ItemId % 1_000_000;
        return Choose(cfg.Roll, i.RollState, cfg.IsKept(id), Known(id), cfg.PassKnown, i.WeeklyLootItem);
    }

    /// <summary>Whether you've learned what an item teaches. Null when it teaches nothing.</summary>
    public static bool? Known(uint id) =>
        Services.Data.GetExcelSheet<Item>().GetRowOrDefault(id) is { } item && item.ItemAction.RowId != 0 && Services.UnlockState.IsItemUnlockable(item)
            ? Services.UnlockState.IsItemUnlocked(item) : null;

    /// <summary>One roll at a time, about as fast as a person would.</summary>
    public unsafe void Tick()
    {
        if (cfg.Roll == RollMode.Off || Environment.TickCount64 < next || !GameUi.InDuty || GameUi.Loading) return;
        next = Environment.TickCount64 + 700;
        var items = FFXIVClientStructs.FFXIV.Client.Game.UI.Loot.Instance()->Items;
        for (int i = 0; i < items.Length && i < 16; i++)
        {
            ref var item = ref items[i];
            if (Choose(item) is not { } how) continue;
            var key = (item.ChestObjectId, item.ChestItemIndex);
            if (tries.GetValueOrDefault(key) >= 3) continue;
            if (!Find()) return;
            tries[key] = tries.GetValueOrDefault(key) + 1;
            if (tries[key] == 1) RunLog.Add($"{how switch { RollResult.Needed => "Need", RollResult.Greeded => "Greed", _ => "Pass" }}: {Inventory.Name(item.ItemId % 1_000_000)}");
            roll(FFXIVClientStructs.FFXIV.Client.Game.UI.Loot.Instance(), (uint)how, (uint)i);
            return;
        }
    }

    private unsafe bool ToRoll()
    {
        if (roll == null && looked) return false;
        foreach (ref var i in FFXIVClientStructs.FFXIV.Client.Game.UI.Loot.Instance()->Items)
            if (Choose(i) != null && tries.GetValueOrDefault((i.ChestObjectId, i.ChestItemIndex)) < 3) return true;
        return false;
    }

    /// <summary>Rolled on, and other players are still deciding.</summary>
    private static unsafe bool Undecided()
    {
        foreach (ref var i in FFXIVClientStructs.FFXIV.Client.Game.UI.Loot.Instance()->Items)
            if (i.ItemId != 0 && i.ChestObjectId is not (0 or 0xE0000000) && i.RollState == RollState.Rolled && i.RollResult is RollResult.Needed or RollResult.Greeded) return true;
        return false;
    }

    /// <summary>Not rolled on, because it's left to you or rolling didn't work.</summary>
    private static unsafe bool Open()
    {
        foreach (ref var i in FFXIVClientStructs.FFXIV.Client.Game.UI.Loot.Instance()->Items)
            if (i.ItemId != 0 && i.ChestObjectId is not (0 or 0xE0000000) && i.RollResult == RollResult.UnAwarded && i.RollState <= RollState.UpToGreed) return true;
        return false;
    }

    /// <summary>Before leaving: the last boss's loot only shows up after a moment.</summary>
    public async Task Finish(Action<string> status, CancellationToken ct)
    {
        if (cfg.Roll == RollMode.Off) return;
        await Wait.For(ToRoll, 2000, ct);
        await Wait.For(() => !ToRoll() || !GameUi.InDuty, 20_000, ct);
        await Wait.Ms(500, ct);
        if (Open())
        {
            status("Waiting up to 30 seconds for you to roll");
            await Wait.For(() => !Open() || !GameUi.InDuty, 30_000, ct);
        }
        await Wait.For(() => !Undecided() || !GameUi.InDuty, 20_000, ct);
    }
}
