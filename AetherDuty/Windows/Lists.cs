using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using AetherDuty.Cleanup;
using AetherDuty.Duty;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Textures;
using Dalamud.Interface.Utility.Raii;

namespace AetherDuty.Windows;

/// <summary>The lists you put in an order yourself. Each returns true when something changed.</summary>
internal sealed class Lists(Configuration cfg)
{
    private string itemSearch = "", familiarSearch = "";
    private int itemKind;

    /// <summary>A button that stays in its place when it can't be used.</summary>
    private static bool Arrow(string id, FontAwesomeIcon icon, string tip, bool can, string cannot = "") =>
        Widgets.IconButton(id, icon, can || cannot.Length == 0 ? tip : cannot, can ? null : Theme.Alpha(Theme.TextFaint, 0.35f)) && can;

    // ---------------- things to pick from ----------------

    private static float PickerWidth => Math.Min(Widgets.CardInnerWidth, Theme.Px(680));

    /// <summary>A box to scroll through. Each row gets its corner and its size. Another id starts at the top again.</summary>
    private static void Rows<T>(string id, List<T> all, Action<T, Vector2, Vector2> row)
    {
        float h = ImGui.GetTextLineHeight() + Theme.Px(12);
        using (ImRaii.PushColor(ImGuiCol.ChildBg, Theme.WindowBg))
        using (ImRaii.PushStyle(ImGuiStyleVar.ChildRounding, Theme.ControlRounding).Push(ImGuiStyleVar.ItemSpacing, Vector2.Zero))
        using (var child = ImRaii.Child(id, new Vector2(PickerWidth, h * Math.Min(all.Count, 9))))
            if (child)
                foreach (var x in all)
                {
                    var p = ImGui.GetCursorScreenPos();
                    var size = new Vector2(ImGui.GetContentRegionAvail().X, h);
                    if (ImGui.IsRectVisible(p, p + size)) row(x, p, size);
                    ImGui.SetCursorScreenPos(p);
                    ImGui.Dummy(size);
                }
        Widgets.Space(6);
    }

    private static bool Over(Vector2 p, Vector2 size) => ImGui.IsWindowHovered() && ImGui.IsMouseHoveringRect(p, p + size);

    private static void Shade(Vector2 p, Vector2 size, bool hovered, bool picked)
    {
        if (hovered || picked) ImGui.GetWindowDrawList().AddRectFilled(p, p + size, Theme.U32(hovered ? Theme.CardHover : Theme.AccentSoft));
    }

    /// <summary>An icon and a name, and what there's room for after it.</summary>
    private static void Label(Vector2 p, float h, float right, uint icon, string name, Vector4 color, string more = "")
    {
        var dl = ImGui.GetWindowDrawList();
        float size = h - Theme.Px(6), y = p.Y + (h - ImGui.GetTextLineHeight()) / 2, x = p.X + size + Theme.Px(10);
        var at = p + new Vector2(0, Theme.Px(3));
        if (icon != 0 && Services.Textures.GetFromGameIcon(new GameIconLookup(icon)).GetWrapOrDefault() is { } img)
            dl.AddImageRounded(img.Handle, at, at + new Vector2(size), Vector2.Zero, Vector2.One, Theme.U32(Theme.White), Theme.Px(4));
        name = Widgets.Fit(name, right - x);
        dl.AddText(new Vector2(x, y), Theme.U32(color), name);
        x += ImGui.CalcTextSize(name).X + Theme.Px(12);
        if (more.Length > 0 && right - x > Theme.Px(60)) dl.AddText(new Vector2(x, y), Theme.U32(Theme.TextFaint), Widgets.Fit(more.ReplaceLineEndings(" "), right - x));
    }

    /// <summary>Small buttons at the end of a row. Returns the one that was clicked, or -1, and where they start.</summary>
    private static (int Clicked, float Left) Choices(uint id, Vector2 p, Vector2 size, params (string Text, ButtonKind On, bool Is)[] all)
    {
        using var _ = ImRaii.PushId((int)id);
        float gap = Theme.Px(4), left = p.X + size.X - Theme.Px(10) - all.Sum(b => Widgets.ButtonWidth(b.Text, true)) - gap * (all.Length - 1), x = left;
        int clicked = -1;
        for (int i = 0; i < all.Length; i++)
        {
            ImGui.SetCursorScreenPos(new Vector2(x, p.Y + Theme.Px(3)));
            if (Widgets.Button(all[i].Text, all[i].Is ? all[i].On : ButtonKind.Secondary, small: true)) clicked = i;
            x += Widgets.ButtonWidth(all[i].Text, true) + gap;
        }
        return (clicked, left);
    }

    // ---------------- between runs ----------------

    private static string Name(AfterRun s) => s switch
    {
        AfterRun.Learn => "Learn cards, minions and so on", AfterRun.Open => "Open gear coffers", AfterRun.Store => "Store gear", AfterRun.Desynth => "Desynthesize",
        AfterRun.Discard => "Discard", AfterRun.Cards => "Sell cards", AfterRun.TurnIn => "Turn in to the Grand Company", _ => "Spend seals",
    };

    private static string Name(BeforeRun s) => s switch
    {
        BeforeRun.Commands => "Commands between runs", BeforeRun.Shop => "Shopping", BeforeRun.Retainers => "Retainers", BeforeRun.Characters => "Other characters",
        BeforeRun.Gear => "Put on best gear", BeforeRun.Repair => "Repair", BeforeRun.Sell => "Sell with AutoSeller", _ => "Extract materia",
    };

    private bool On(AfterRun s) => s switch
    {
        AfterRun.Learn => cfg.Learn != LearnMode.Off, AfterRun.Open => cfg.OpenCoffers, AfterRun.Store => cfg.StoreArmoire || cfg.StoreDresser, AfterRun.Desynth => cfg.Desynth,
        AfterRun.Discard => cfg.Discard, AfterRun.Cards => cfg.SellCards, AfterRun.TurnIn => cfg.TurnIn, _ => cfg.SpendSeals,
    };

    private bool On(BeforeRun s) => s switch
    {
        BeforeRun.Commands => cfg.CommandsBetween.Trim().Length > 0, BeforeRun.Shop => cfg.Shop, BeforeRun.Retainers => cfg.Retainers, BeforeRun.Characters => cfg.MultiMode,
        BeforeRun.Gear => cfg.EquipBest, BeforeRun.Repair => cfg.Repair != RepairMode.Off, BeforeRun.Sell => cfg.Sell, _ => cfg.ExtractMateria,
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
    private int sealKind;
    // As the game names them, and the number of the tab each one is.
    private static readonly string[] SealKinds = ["Materiel", "Materials", "Weapons", "Armor"];
    private static readonly int[] SealTabs = [2, 3, 0, 1];

    public bool Shopping()
    {
        var stock = Seals.Mine;
        if (stock.Count == 0) { Widgets.Faint("Join a Grand Company to see what it sells."); return false; }
        bool changed = Buying(stock);
        Widgets.Space(4);
        return Shop(stock) || changed;
    }

    /// <summary>What you've picked, in order.</summary>
    private bool Buying(Dictionary<uint, Seals.Offer> stock)
    {
        var list = cfg.SealList;
        if (list.Count == 0) { Widgets.Faint("Your list is empty, so nothing is bought. Click something below to add it."); return false; }
        Widgets.Faint("The first one goes first. Each is bought until you have the number next to it.");
        Action? change = null;
        using var _ = ImRaii.PushId("seals");
        for (int i = 0; i < list.Count; i++)
        {
            int at = i;
            var b = list[i];
            if (Arrow($"##up{i}", FontAwesomeIcon.ArrowUp, "Further up", i > 0)) change = () => (list[at - 1], list[at]) = (list[at], list[at - 1]);
            ImGui.SameLine();
            if (Arrow($"##down{i}", FontAwesomeIcon.ArrowDown, "Further down", i < list.Count - 1)) change = () => (list[at + 1], list[at]) = (list[at], list[at + 1]);
            ImGui.SameLine();
            if (Widgets.IconButton($"##off{i}", FontAwesomeIcon.Times, "Take it off the list")) change = () => list.RemoveAt(at);
            ImGui.SameLine();
            float top = ImGui.GetCursorPosY();
            int amount = b.Amount;
            if (Widgets.Number($"##amount{b.ItemId}", ref amount, 1, 65_000, width: Theme.Px(130))) change = () => b.Amount = amount;
            float middle = top + (ImGui.GetItemRectSize().Y - ImGui.GetTextLineHeight()) / 2;
            ImGui.SameLine();
            ImGui.SetCursorPosY(middle);
            bool sold = stock.TryGetValue(b.ItemId, out var o);
            Widgets.Colored(Game.Inventory.Name(b.ItemId), sold ? Theme.Text : Theme.TextFaint);
            ImGui.SameLine();
            ImGui.SetCursorPosY(middle);
            Widgets.Colored(!sold ? "Your Grand Company doesn't sell this" : !Seals.Allowed(o) ? "Your rank is too low for this" : $"{o.Price:N0} seals each, you have {Seals.Count(b.ItemId):N0}", sold && Seals.Allowed(o) ? Theme.TextFaint : Theme.Amber);
        }
        change?.Invoke();
        return change != null;
    }

    /// <summary>Everything your company sells. A click puts it on the list or takes it off.</summary>
    private bool Shop(Dictionary<uint, Seals.Offer> stock)
    {
        Widgets.Search("##sealitem", ref sealSearch, "Search everything it sells", PickerWidth);
        var q = sealSearch.Trim();
        if (q.Length == 0) Widgets.Segmented("##sealkind", ref sealKind, SealKinds, PickerWidth);
        // In the shop's own order, but ventures are what most people want.
        var shown = stock.Values.Where(o => q.Length > 0 ? o.Name.Contains(q, StringComparison.OrdinalIgnoreCase) : o.Tab == SealTabs[sealKind]).OrderBy(o => o.Item != Seals.Venture).ToList();
        if (shown.Count == 0) { Widgets.Faint("Your Grand Company doesn't sell anything with that name."); return false; }

        bool changed = false;
        var items = Services.Data.GetExcelSheet<Lumina.Excel.Sheets.Item>();
        Rows($"##sealshop{(q.Length > 0 ? q : sealKind.ToString())}", shown, (o, p, size) =>
        {
            int at = cfg.SealList.FindIndex(b => b.ItemId == o.Item);
            if (ImGui.InvisibleButton($"##buy{o.Item}", size))
            {
                if (at >= 0) cfg.SealList.RemoveAt(at);
                else cfg.SealList.Add(new SealBuy { ItemId = o.Item, Amount = o.Item == Seals.Venture ? 500 : 1 });
                changed = true;
            }
            bool hovered = ImGui.IsItemHovered(), allowed = Seals.Allowed(o);
            Widgets.Tip(at >= 0 ? "Take it off the list" : allowed ? "Put it on the list" : "Put it on the list. It's only bought once your rank is high enough.");
            Shade(p, size, hovered, at >= 0);
            float line = ImGui.GetTextLineHeight(), y = p.Y + (size.Y - line) / 2;
            Widgets.CheckMark(new Vector2(p.X + Theme.Px(10), y), line, at >= 0, hovered);
            var price = allowed ? $"{o.Price:N0} seals" : $"Rank too low, {o.Price:N0} seals";
            float right = p.X + size.X - Theme.Px(12) - ImGui.CalcTextSize(price).X;
            ImGui.GetWindowDrawList().AddText(new Vector2(right, y), Theme.U32(Theme.TextFaint), price);
            Label(p + new Vector2(line + Theme.Px(20), 0), size.Y, right - Theme.Px(10), items.GetRowOrDefault(o.Item)?.Icon ?? 0, o.Name, allowed ? Theme.Text : Theme.TextFaint);
        });
        return changed;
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
        Widgets.Colored("Bought and taken first", Theme.Text);
        if (cfg.CrucibleWanted.Count == 0) Widgets.Faint("Nothing yet, so AetherDuty chooses. Pick something with Want below.");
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
        Widgets.Space(4);

        Widgets.Search("##crucibleitem", ref itemSearch, "Search everything", PickerWidth);
        var q = itemSearch.Trim();
        if (q.Length == 0) Widgets.Segmented("##cruciblekind", ref itemKind, ["Gear", "Items", "Feed"], PickerWidth);
        var shown = CrucibleItems.Everything.Where(i => q.Length > 0 ? i.Name.Contains(q, StringComparison.OrdinalIgnoreCase) : i.Kind == CrucibleItems.Kind.Gear + itemKind).ToList();
        if (shown.Count == 0) { Widgets.Faint("Nothing has that name."); return changed; }
        Rows($"##crucibleitems{(q.Length > 0 ? q : itemKind.ToString())}", shown, (i, p, size) =>
        {
            bool want = cfg.CrucibleWanted.Contains(i.Id), never = cfg.CrucibleUnwanted.Contains(i.Id), hovered = Over(p, size);
            Shade(p, size, hovered, want || never);
            var (clicked, left) = Choices(i.Id, p, size, ("Want", ButtonKind.Good, want), ("Never", ButtonKind.Caution, never));
            var about = CrucibleItems.About(i.Id);
            Label(p + new Vector2(Theme.Px(10), 0), size.Y, left - Theme.Px(10), CrucibleItems.Icon(i.Id), i.Name, Theme.Text, about);
            if (about.Length > 0 && hovered && ImGui.GetMousePos().X < left) Widgets.Tooltip(about);
            if (clicked < 0) return;
            // Nothing can be both. Clicking the one it has takes it off again.
            cfg.CrucibleWanted.Remove(i.Id);
            cfg.CrucibleUnwanted.Remove(i.Id);
            if (clicked == 0 && !want) cfg.CrucibleWanted.Add(i.Id);
            if (clicked == 1 && !never) cfg.CrucibleUnwanted.Add(i.Id);
            changed = true;
        });
        return changed;
    }

    public bool Familiars()
    {
        bool changed = false;
        static string Name(uint number) => Crucible.Everyone.Find(e => e.Number == number).Name ?? $"familiar {number}";
        Widgets.Colored("Best first", Theme.Text);
        Widgets.Faint(cfg.CrucibleOrder.Count == 0 ? "Nobody yet, so the highest rank goes first. Pick someone with Best below." : "They fight, eat and are revived first. Everyone else follows by rank. One that's nearly down still waits.");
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
        Widgets.Space(4);

        Widgets.Search("##cruciblefamiliar", ref familiarSearch, "Search familiars", PickerWidth);
        var q = familiarSearch.Trim();
        var shown = Crucible.Everyone.Where(e => e.Name.Contains(q, StringComparison.OrdinalIgnoreCase)).ToList();
        if (shown.Count == 0) { Widgets.Faint("No familiar has that name."); return changed; }
        Rows($"##familiars{q}", shown, (e, p, size) =>
        {
            uint n = e.Number;
            bool best = cfg.CrucibleOrder.Contains(n), bench = cfg.CrucibleBench.Contains(n), home = cfg.CrucibleHome.Contains(n);
            Shade(p, size, Over(p, size), best || bench || home);
            var (clicked, left) = Choices(n, p, size, ("Best", ButtonKind.Good, best), ("Last resort", ButtonKind.Good, bench), ("Stays home", ButtonKind.Good, home));
            Label(p + new Vector2(Theme.Px(10), 0), size.Y, left - Theme.Px(10), Crucible.Icon(n), e.Name, Theme.Text);
            if (clicked < 0) return;
            // Someone can't be a favorite and left out at once.
            if (clicked == 0)
            {
                if (!cfg.CrucibleOrder.Remove(n)) { cfg.CrucibleOrder.Add(n); cfg.CrucibleHome.Remove(n); cfg.CrucibleBench.Remove(n); }
            }
            else
            {
                var set = clicked == 1 ? cfg.CrucibleBench : cfg.CrucibleHome;
                if (!set.Remove(n)) { set.Add(n); cfg.CrucibleOrder.Remove(n); }
            }
            changed = true;
        });
        return changed;
    }
}
