using System.Linq;
using AetherDuty.Game;

namespace AetherDuty.Duty;

/// <summary>Switches single BossMod fights off for a route that does them differently. Saved, so they come back on even after a crash.</summary>
internal static class BossModules
{
    public static void Switch(Configuration cfg, string module, bool off)
    {
        if (cfg.ModulesOff.Contains(module) == off) return;
        if (off) { cfg.ModulesOff.Add(module); cfg.Save(); }
        bool done = Ipc.DisableModule(module, off);
        RunLog.Add($"BossMod fight {module.Split('.').Last()} {(off ? "off" : "on")}{(done ? "" : ", but BossMod didn't accept it")}", done ? LogKind.Detail : LogKind.Warning);
        if (!off && done) { cfg.ModulesOff.Remove(module); cfg.Save(); }
    }

    public static void Restore(Configuration cfg)
    {
        if (cfg.ModulesOff.Count == 0 || !Ipc.BossModInstalled) return;
        foreach (var m in cfg.ModulesOff.ToList()) Switch(cfg, m, false);
    }
}