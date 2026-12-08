using System;
using System.Collections.Generic;
using System.Linq;
using AetherDuty.Cleanup;
using AetherDuty.Duty;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Utility.Raii;

namespace AetherDuty.Windows;

/// <summary>The lists you put in an order yourself. Each returns true when something changed.</summary>
internal sealed class Lists(Configuration cfg)
{
    private string itemSearch = "", familiarSearch = "";

    /// <summary>A button that stays in its place when it can't be used.</summary>
    private static bool Arrow(string id, FontAwesomeIcon icon, string tip, bool can, string cannot = "") =>
        Widgets.IconButton(id, icon, can || cannot.Length == 0 ? tip : cannot, can ? null : Theme.Alpha(Theme.TextFaint, 0.35f)) && can;

    // ---------------- between runs ----------------

    private static string Name(AfterRun s) => s switch
    {
        AfterRun.Learn => "Learn cards, minions and so on", AfterRun.Open => "Open gear coffers", AfterRun.Store => "Store gear", AfterRun.Desynth => "Desynthesize",
        AfterRun.Discard => "Discard", AfterRun.Cards => "Sell cards", AfterRun.TurnIn => "Turn in to the Grand Company", _ => "Spend seals",
    };

    private static string Name(BeforeRun s) => s switch
    {
        BeforeRun.Commands => "Commands between runs", BeforeRun.Shop => "Shopping", BeforeRun.Retainers => "Retainers", BeforeRun.Characters => "Other characters",
        BeforeRun.Gear => "Put on best gear", BeforeRun.Repair => "Repair", _ => "Extract materia",
    };

    private bool On(AfterRun s) => s switch
    {
        AfterRun.Learn => cfg.Learn != LearnMode.Off, AfterRun.Open => cfg.OpenCoffers, AfterRun.Store => cfg.StoreArmoire || cfg.StoreDresser, AfterRun.Desynth => cfg.Desynth,
        AfterRun.Discard => cfg.Discard, AfterRun.Cards => cfg.SellCards, AfterRun.TurnIn => cfg.TurnIn, _ => cfg.SpendSeals,
    };

    private bool On(BeforeRun s) => s switch
    {
        BeforeRun.Commands => cfg.CommandsBetween.Trim().Length > 0, BeforeRun.Shop => cfg.Shop, BeforeRun.Retainers => cfg.Retainers, BeforeRun.Characters => cfg.MultiMode,
        BeforeRun.Gear => cfg.EquipBest, BeforeRun.Repair => cfg.Repair != RepairMode.Off, _ => cfg.ExtractMateria,
    };

    public bool Steps()
    {
        bool changed = false;
        Widgets.Colored("After a run", Theme.Text);
        if (Column(Order.After(cfg), Order.Move, Name, On, "Gear is always stored before anything that destroys gear") is { } after) { cfg.AfterOrder = after; changed = true; }
        Widgets.Space(4);
        Widgets.Colored("Before the next run", Theme.Text);
        if (Column(Order.Before(cfg), Order.Move, Name, On, "") is { } before) { cfg.BeforeOrder = before; changed = true; }
        Widgets.Faint("After that it goes to where you wait, then uses food and potions. Your best gear is also put on before gear is stored or destroyed.");
        if (cfg.AfterOrder.Count + cfg.BeforeOrder.Count > 0 && Widgets.Button("Use the usual order", small: true)) { cfg.AfterOrder = []; cfg.BeforeOrder = []; changed = true; }
        return changed;
    }

    private static List<T>? Column<T>(List<T> steps, Func<List<T>, int, int, List<T>?> move, Func<T, string> name, Func<T, bool> on, string fixedWhy) where T : struct, Enum
    {
        List<T>? res = null;
        using var _ = ImRaii.PushId(typeof(T).Name);
        for (int i = 0; i < steps.Count; i++)
        {
            List<T>? up = move(steps, i, -1), down = move(steps, i, 1);
            if (Arrow($"##up{i}", FontAwesomeIcon.ArrowUp, "Earlier", up != null, i > 0 ? fixedWhy : "")) res = up;
            ImGui.SameLine();
            if (Arrow($"##down{i}", FontAwesomeIcon.ArrowDown, "Later", down != null, i < steps.Count - 1 ? fixedWhy : "")) res = down;
            ImGui.SameLine();
            bool used = on(steps[i]);
            Widgets.Colored($"{i + 1}. {name(steps[i])}{(used ? "" : ", off")}", used ? Theme.Text : Theme.TextFaint);
        }
        return res;
    }

    // ---------------- seals and retainers ----------------

    private string sealSearch = "";

    public bool Shopping()
    {
        bool changed = false;
        var stock = Seals.Mine;
        if (stock.Count == 0) { Widgets.Faint("Join a Grand Company to see what it sells."); return false; }
        bool Listed(uint id) => cfg.SealList.Exists(b => b.ItemId == id);
        Widgets.Search("##sealitem", ref sealSearch, "Find something to buy", Theme.Px(300));
        var q = sealSearch.Trim();
        // Ventures are what most people want, so they're offered right away.
        var hits = q.Length < 2 ? stock.Values.Where(o => o.Item == Seals.Venture && cfg.SealList.Count == 0).ToList()
            : stock.Values.Where(o => o.Name.Contains(q, StringComparison.OrdinalIgnoreCase)).OrderBy(o => o.Name).Take(10).ToList();
        foreach (var o in hits.Where(o => !Listed(o.Item)))
            if (Widgets.Button($"{o.Name}, {o.Price:N0} seals##seal{o.Item}", ButtonKind.Ghost, small: true, icon: FontAwesomeIcon.Plus))
            {
                cfg.SealList.Add(new SealBuy { ItemId = o.Item, Amount = o.Item == Seals.Venture ? 500 : 1 });
                changed = true;
            }
        if (q.Length >= 2 && hits.Count == 0) Widgets.Faint("Your Grand Company doesn't sell anything with that name.");

        if (cfg.SealList.Count == 0) { Widgets.Faint("Your list is empty, so nothing is bought."); return changed; }
        Widgets.Faint("The first one goes first. Each is bought until you have the number next to it.");
        Action? change = null;
        using var _ = ImRaii.PushId("seals");
        for (int i = 0; i < cfg.SealList.Count; i++)
        {
            int at = i;
            var list = cfg.SealList;
            var b = list[i];
            if (Arrow($"##up{i}", FontAwesomeIcon.ArrowUp, "Further up", i > 0)) change = () => (list[at - 1], list[at]) = (list[at], list[at - 1]);
            ImGui.SameLine();
            if (Arrow($"##down{i}", FontAwesomeIcon.ArrowDown, "Further down", i < list.Count - 1)) change = () => (list[at + 1], list[at]) = (list[at], list[at + 1]);
            ImGui.SameLine();
            if (Widgets.IconButton($"##off{i}", FontAwesomeIcon.Times, "Take it off the list")) change = () => list.RemoveAt(at);
            ImGui.SameLine();
            int amount = b.Amount;
            if (Widgets.Number($"##amount{b.ItemId}", ref amount, 1, 65_000, width: Theme.Px(130))) change = () => b.Amount = amount;
            ImGui.SameLine();
            bool sold = stock.TryGetValue(b.ItemId, out var o);
            Widgets.Colored(Game.Inventory.Name(b.ItemId), sold ? Theme.Text : Theme.TextFaint);
            Widgets.Tip(sold ? $"{o.Price:N0} seals each. You have {Seals.Count(b.ItemId):N0}." : "Your Grand Company doesn't sell this.");
        }
        change?.Invoke();
        return changed || change != null;
    }

    public bool WhichRetainers()
    {
        if (Game.Ventures.All() is not { Count: > 0 } all) { Widgets.Faint("Open a summoning bell once to choose which retainers take part. Until then, all do."); return false; }
        bool changed = false;
        Widgets.Faint("Who takes part");
        foreach (var r in all)
        {
            bool on = !cfg.RetainersOut.Contains(r.Id);
            if (!Widgets.ToggleRow($"{r.Name}##{r.Id}", ref on)) continue;
            if (on) cfg.RetainersOut.Remove(r.Id); else cfg.RetainersOut.Add(r.Id);
            changed = true;
        }
        return changed;
    }

    // ---------------- the Crucible ----------------

    /// <summary>Rows with arrows and a cross. True when the list changed.</summary>
    private static bool Ranked(string id, List<uint> list, Func<uint, string> name, Func<uint, string>? about = null)
    {
        Action? change = null;
        using var _ = ImRaii.PushId(id);
        for (int i = 0; i < list.Count; i++)
        {
            int at = i;
            if (Arrow($"##up{i}", FontAwesomeIcon.ArrowUp, "Further up", i > 0)) change = () => (list[at - 1], list[at]) = (list[at], list[at - 1]);
            ImGui.SameLine();
            if (Arrow($"##down{i}", FontAwesomeIcon.ArrowDown, "Further down", i < list.Count - 1)) change = () => (list[at + 1], list[at]) = (list[at], list[at + 1]);
            ImGui.SameLine();
            if (Widgets.IconButton($"##off{i}", FontAwesomeIcon.Times, "Take it off the list")) change = () => list.RemoveAt(at);
            ImGui.SameLine();
            Widgets.Colored($"{i + 1}. {name(list[i])}", Theme.Text);
            if (about != null) Widgets.Tip(about(list[i]));
        }
        change?.Invoke();
        return change != null;
    }

    private static bool Unranked(string id, HashSet<uint> set, Func<uint, string> name)
    {
        bool changed = false;
        using var _ = ImRaii.PushId(id);
        foreach (var x in set.OrderBy(name).ToList())
        {
            if (Widgets.IconButton($"##off{x}", FontAwesomeIcon.Times, "Take it off the list")) { set.Remove(x); changed = true; }
            ImGui.SameLine();
            Widgets.Colored(name(x), Theme.Text);
        }
        return changed;
    }

    public bool Items()
    {
        bool changed = false;
        Widgets.Search("##crucibleitem", ref itemSearch, "Find gear, an item or feed", Theme.Px(300));
        var q = itemSearch.Trim();
        if (q.Length >= 2)
        {
            var hits = CrucibleItems.Everything.Where(i => !cfg.CrucibleWanted.Contains(i.Id) && !cfg.CrucibleUnwanted.Contains(i.Id) && i.Name.Contains(q, StringComparison.OrdinalIgnoreCase)).OrderBy(i => i.Name).Take(10).ToList();
            foreach (var i in hits)
            {
                if (Widgets.Button($"Want##want{i.Id}", ButtonKind.Good, small: true)) { cfg.CrucibleWanted.Add(i.Id); changed = true; }
                ImGui.SameLine();
                if (Widgets.Button($"Never##never{i.Id}", small: true)) { cfg.CrucibleUnwanted.Add(i.Id); changed = true; }
                ImGui.SameLine();
                Widgets.Colored(i.Name, Theme.Text);
                Widgets.Tip(CrucibleItems.About(i.Id));
            }
            if (hits.Count == 0) Widgets.Faint("Nothing else has that name.");
        }
        Widgets.Colored("Bought and taken first", Theme.Text);
        if (cfg.CrucibleWanted.Count == 0) Widgets.Faint("Nothing yet, so AetherDuty chooses.");
        changed |= Ranked("wanted", cfg.CrucibleWanted, CrucibleItems.Name, CrucibleItems.About);
        if (cfg.CrucibleWanted.Count > 0 || cfg.CrucibleOnlyWanted)
        {
            bool only = cfg.CrucibleOnlyWanted;
            if (Widgets.ToggleRow("Buy nothing else", ref only)) { cfg.CrucibleOnlyWanted = only; changed = true; }
            Widgets.Tip("Off: tokens that are left go to what AetherDuty thinks is best.\nTreasures and rewards cost nothing, so others are still taken there.");
        }
        Widgets.Colored("Never bought, taken or used", Theme.Text);
        if (cfg.CrucibleUnwanted.Count == 0) Widgets.Faint("Nothing yet.");
        changed |= Unranked("unwanted", cfg.CrucibleUnwanted, CrucibleItems.Name);
        bool sell = cfg.CrucibleSell;
        if (Widgets.ToggleRow("Sell these in shops when I have any", ref sell)) { cfg.CrucibleSell = sell; changed = true; }
        return changed;
    }

    public bool Familiars()
    {
        bool changed = false;
        static string Name(uint number) => Crucible.Everyone.Find(e => e.Number == number).Name ?? $"familiar {number}";
        Widgets.Search("##cruciblefamiliar", ref familiarSearch, "Find a familiar", Theme.Px(300));
        var q = familiarSearch.Trim();
        if (q.Length > 0)
        {
            var hits = Crucible.Everyone.Where(e => e.Name.Contains(q, StringComparison.OrdinalIgnoreCase)).Take(10).ToList();
            foreach (var (number, name) in hits)
            {
                using var _ = ImRaii.PushId((int)number);
                // Someone can't be a favorite and left out at once.
                if (Widgets.Button("Best", cfg.CrucibleOrder.Contains(number) ? ButtonKind.Good : ButtonKind.Secondary, small: true))
                {
                    if (!cfg.CrucibleOrder.Remove(number)) { cfg.CrucibleOrder.Add(number); cfg.CrucibleHome.Remove(number); cfg.CrucibleBench.Remove(number); }
                    changed = true;
                }
                ImGui.SameLine();
                if (Widgets.Button("Last resort", cfg.CrucibleBench.Contains(number) ? ButtonKind.Good : ButtonKind.Secondary, small: true))
                {
                    if (!cfg.CrucibleBench.Remove(number)) { cfg.CrucibleBench.Add(number); cfg.CrucibleOrder.Remove(number); }
                    changed = true;
                }
                ImGui.SameLine();
                if (Widgets.Button("Stays home", cfg.CrucibleHome.Contains(number) ? ButtonKind.Good : ButtonKind.Secondary, small: true))
                {
                    if (!cfg.CrucibleHome.Remove(number)) { cfg.CrucibleHome.Add(number); cfg.CrucibleOrder.Remove(number); }
                    changed = true;
                }
                ImGui.SameLine();
                Widgets.Colored(name, Theme.Text);
            }
            if (hits.Count == 0) Widgets.Faint("No familiar has that name.");
        }
        Widgets.Colored("Best first", Theme.Text);
        Widgets.Faint(cfg.CrucibleOrder.Count == 0 ? "Nobody yet, so the highest rank goes first." : "They fight, eat and are revived first. Everyone else follows by rank. One that's nearly down still waits.");
        changed |= Ranked("order", cfg.CrucibleOrder, Name);
        if (cfg.CrucibleBench.Count > 0)
        {
            Widgets.Colored("Only fight when nobody else can", Theme.Text);
            changed |= Unranked("bench", cfg.CrucibleBench, Name);
        }
        if (cfg.CrucibleHome.Count > 0)
        {
            Widgets.Colored("Never added to the team", Theme.Text);
            Widgets.Faint("With \"Fill up\" and \"Level up\".");
            changed |= Unranked("home", cfg.CrucibleHome, Name);
        }
        return changed;
    }
}
