using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using AetherDuty.Game;
using FFXIVClientStructs.FFXIV.Client.UI.Misc;
using Lumina.Excel.Sheets;

namespace AetherDuty.Duty;

/// <summary>
/// Leveling more than one job: each job on your list is leveled to its level in turn, by putting on its gear set between runs.
/// Only used when Then other jobs is on in Leveling; otherwise Leveling stays on the job you're on.
/// </summary>
internal static class JobPlan
{
    private const uint War = 30, Magic = 31;

    /// <summary>Jobs that can run dungeons: combat jobs, without the limited ones.</summary>
    public static List<ClassJob> Choices() => Services.Data.GetExcelSheet<ClassJob>()
        .Where(c => c.JobIndex > 0 && !c.IsLimitedJob && c.ClassJobCategory.RowId is War or Magic)
        .OrderBy(c => c.Role == 1 ? 0 : c.Role == 4 ? 1 : 2).ThenBy(c => c.Name.ExtractText()).ToList();

    public static string Name(uint job) => Services.Data.GetExcelSheet<ClassJob>().GetRowOrDefault(job) is { } c
        ? Capital(c.Name.ExtractText()) : "that job";

    private static string Capital(string s) => s.Length == 0 ? s : char.ToUpperInvariant(s[0]) + s[1..];

    /// <summary>The job's level on this character, 0 if it isn't unlocked.</summary>
    public static int Level(uint job) => Services.Data.GetExcelSheet<ClassJob>().GetRowOrDefault(job) is { } c ? Services.PlayerState.GetClassJobLevel(c) : 0;

    private static bool Done(JobTarget t) => Level(t.Job) >= t.Level;

    /// <summary>The first job on the list that hasn't reached its level, or null when they all have.</summary>
    public static JobTarget? Next(Configuration cfg) => cfg.Jobs.FirstOrDefault(t => !Done(t));

    /// <summary>The gear set for a job, if you have one.</summary>
    public static unsafe int? GearsetFor(uint job)
    {
        var m = RaptureGearsetModule.Instance();
        if (m == null) return null;
        for (int i = 0; i < 100; i++)
            if (m->IsValidGearset(i) && m->GetGearset(i) is var g && g != null && g->ClassJob == job) return i;
        return null;
    }

    /// <summary>Why the list can't be worked through, or null. Only asked when switching is on.</summary>
    public static string? Problem(Configuration cfg)
    {
        if (cfg.Jobs.Count == 0) return "Add a job to the list under Leveling, or turn off Then other jobs";
        if (Next(cfg) is not { } next) return "Every job on your list has reached its level";
        if (Level(next.Job) == 0) return $"{Name(next.Job)} isn't unlocked on this character";
        if (GearsetFor(next.Job) == null) return $"Make a gear set for {Name(next.Job)} first, so AetherDuty can switch to it";
        return null;
    }

    /// <summary>
    /// Before a run: puts on the gear set of the job that's next, if you're on another one. Returns why the runs are over when
    /// every job is done.
    /// </summary>
    public static async Task<string?> SwitchIfDue(Configuration cfg, System.Action<string> status, CancellationToken ct)
    {
        if (!cfg.SwitchJobs || cfg.Mode != PlayMode.Leveling) return null;
        if (Next(cfg) is not { } next) return "Every job on your list has reached its level";
        if (Services.PlayerState.ClassJob.RowId == next.Job) return null;
        if (Level(next.Job) == 0) throw new RunStopped($"{Name(next.Job)} isn't unlocked on this character");
        if (GearsetFor(next.Job) is not { } set) throw new RunStopped($"There's no gear set for {Name(next.Job)}, so AetherDuty can't switch to it");
        await Wait.Must(() => GameUi.Ready && !GameUi.InCombat && !GameUi.InDuty, 60_000, "Your character is busy", ct);
        status($"Switching to {Name(next.Job)}");
        uint was = Services.PlayerState.ClassJob.RowId;
        Equip(set);
        if (!await Wait.For(() => Services.PlayerState.ClassJob.RowId == next.Job, 5000, ct))
            throw new RunStopped($"Couldn't switch to {Name(next.Job)}");
        RunLog.Add($"{Name(was)} is done for now. Switched to {Name(next.Job)} (level {Level(next.Job)}), to level it to {next.Level}");
        await Wait.Ms(1000, ct);
        return null;
    }

    private static unsafe void Equip(int set) => RaptureGearsetModule.Instance()->EquipGearset(set);
}
