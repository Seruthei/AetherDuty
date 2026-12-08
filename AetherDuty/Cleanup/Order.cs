using System;
using System.Collections.Generic;
using System.Linq;

namespace AetherDuty.Cleanup;

/// <summary>
/// The order of what's done between runs. Storing gear always comes before anything that destroys gear, whatever is saved.
/// </summary>
internal static class Order
{
    public static bool Destroys(AfterRun step) => step is AfterRun.Desynth or AfterRun.Discard or AfterRun.TurnIn;

    public static List<AfterRun> After(Configuration cfg) => Safe(Whole(cfg.AfterOrder));
    public static List<BeforeRun> Before(Configuration cfg) => Whole(cfg.BeforeOrder);

    /// <summary>With every step exactly once. An empty list is the usual order.</summary>
    private static List<T> Whole<T>(List<T> saved) where T : struct, Enum => saved.Where(Enum.IsDefined).Concat(Enum.GetValues<T>()).Distinct().ToList();

    private static List<AfterRun> Safe(List<AfterRun> steps)
    {
        int store = steps.IndexOf(AfterRun.Store), first = steps.FindIndex(Destroys);
        if (store < first) return steps;
        steps.RemoveAt(store);
        steps.Insert(first, AfterRun.Store);
        return steps;
    }

    /// <summary>The order with one step moved up or down, or null when it can't go there.</summary>
    public static List<AfterRun>? Move(List<AfterRun> steps, int from, int by) =>
        Swap(steps, from, by) is { } moved && Safe([.. moved]).SequenceEqual(moved) ? moved : null;

    public static List<BeforeRun>? Move(List<BeforeRun> steps, int from, int by) => Swap(steps, from, by);

    private static List<T>? Swap<T>(List<T> steps, int from, int by)
    {
        int to = from + by;
        if (to < 0 || to >= steps.Count) return null;
        List<T> res = [.. steps];
        (res[from], res[to]) = (res[to], res[from]);
        return res;
    }
}
