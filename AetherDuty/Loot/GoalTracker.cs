using System;
using System.Collections.Generic;
using System.Linq;
using AetherDuty.Game;

namespace AetherDuty.Loot;

/// <summary>
/// Counts what you pick up while a session runs. Only increases count, so using, selling or storing an item
/// doesn't undo progress, and moving it between bags and the armoury changes nothing.
/// </summary>
public sealed class GoalTracker(Configuration cfg)
{
    private Dictionary<uint, int> last = new();
    private readonly Dictionary<uint, int> gained = new();
    private long nextPoll;

    public IReadOnlyDictionary<uint, int> Gained => gained;

    public void Start()
    {
        gained.Clear();
        last = Inventory.Counts();
    }

    /// <param name="counting">False between sessions: what you hold is kept up to date, but nothing counts as obtained.</param>
    public void Tick(bool force = false, bool counting = true)
    {
        // Bags read as empty while loading; counting then would see everything "arrive" again afterwards.
        if (OtherCharacters.Away || GameUi.Loading || Services.ObjectTable.LocalPlayer == null) return;
        if (!force && Environment.TickCount64 < nextPoll) return;
        nextPoll = Environment.TickCount64 + 1000;

        var now = Inventory.Counts();
        if (now.Count == 0) return;
        if (counting) foreach (var (id, n) in now)
        {
            int more = n - last.GetValueOrDefault(id);
            if (more > 0) gained[id] = gained.GetValueOrDefault(id) + more;
        }
        last = now;
    }

    public int Progress(LootGoal g) =>
        cfg.GoalCounting == GoalCount.HeldInTotal ? last.GetValueOrDefault(g.ItemId) : gained.GetValueOrDefault(g.ItemId);

    /// <summary>Why to stop now, or null to keep going.</summary>
    public string? Reached()
    {
        var active = cfg.Goals.Where(g => g.Enabled && g.Target > 0).ToList();
        if (active.Count == 0) return null;
        var met = active.Where(g => Progress(g) >= g.Target).ToList();
        if (met.Count == 0 || (cfg.NeedAllGoals && met.Count < active.Count)) return null;
        return "Loot goal reached: " + string.Join(", ", met.Select(g => $"{Progress(g)} × {Inventory.Name(g.ItemId)}"));
    }
}
