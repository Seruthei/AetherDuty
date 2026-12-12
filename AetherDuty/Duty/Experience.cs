using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Lumina.Excel.Sheets;

namespace AetherDuty.Duty;

/// <summary>Where a job stands.</summary>
public readonly record struct ExpState(uint Job, int Level, long Exp);

/// <summary>EXP: how much a level takes, what a run gave, and how it's written.</summary>
public static class Experience
{
    public static ExpState Now()
    {
        var p = Services.PlayerState;
        return p.ClassJob.ValueNullable is { } job ? new ExpState(job.RowId, p.Level, p.GetClassJobExperience(job)) : default;
    }

    /// <summary>What it takes to get from this level to the next one.</summary>
    public static long ToNext(int level) => Services.Data.GetExcelSheet<ParamGrow>().GetRowOrDefault((uint)Math.Max(0, level))?.ExpToNext ?? 0;

    /// <summary>What came in between two moments, also across levels. 0 when the job changed.</summary>
    public static long Gained(ExpState from, ExpState to, Func<int, long> toNext)
    {
        if (from.Job == 0 || from.Job != to.Job || to.Level < from.Level) return 0;
        long sum = to.Exp - from.Exp;
        for (int l = from.Level; l < to.Level; l++) sum += toNext(l);
        return Math.Max(0, sum);
    }

    /// <summary>What your last runs of a duty gave on average, or null when there are none to go by.</summary>
    public static long? Yours(IEnumerable<RunRecord> history, uint duty)
    {
        var past = history.Where(r => r.Duty == duty && r.Completed && r.Whole && r.WithFinish && r.Exp > 0).TakeLast(10).ToList();
        return past.Count > 0 ? (long)past.Average(r => r.Exp) : null;
    }

    /// <summary>How your last runs compare with the game's data, without bonuses. 1 when there are none to go by.</summary>
    public static double Factor(IEnumerable<RunRecord> history, DutyInfo d)
    {
        var past = history.Where(r => r.Duty == d.Id && r.Completed && r.Whole && r.WithFinish && r.Exp > 0 && r.Bonuses != null).TakeLast(10).ToList();
        return past.Count > 0 && d.Exp > 0 ? past.Average(r => r.Exp - r.BonusExp) / d.Exp : 1;
    }

    /// <summary>The ones worth comparing: the picked one, those with the most EXP, and the two highest, so it shows why those aren't picked.</summary>
    public static List<DutyInfo> Compare(IEnumerable<DutyInfo> duties, DutyInfo? picked = null)
    {
        var all = duties.OrderByDescending(d => d.Exp).ThenByDescending(d => d.Level).ThenBy(d => d.ItemLevel).ToList();
        var shown = all.Take(4).Concat(all.OrderByDescending(d => d.Level).Take(2));
        if (picked != null && all.Exists(d => d.Id == picked.Id)) shown = shown.Prepend(all.Find(d => d.Id == picked.Id)!);
        return shown.Distinct().OrderByDescending(d => d.Exp).ThenByDescending(d => d.Level).ThenBy(d => d.ItemLevel).ToList();
    }

    /// <summary>"1.60M", "24.5M", "355K", "5.3K".</summary>
    public static string Short(long exp) =>
        exp >= 999_500 ? (exp / 1e6).ToString(exp < 9_995_000 ? "0.00" : "0.0", CultureInfo.InvariantCulture) + "M" : exp >= 1000 ? (exp / 1e3).ToString(exp < 99_950 ? "0.#" : "0", CultureInfo.InvariantCulture) + "K" : exp.ToString(CultureInfo.InvariantCulture);
}