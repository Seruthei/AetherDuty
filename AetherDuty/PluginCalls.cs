using System;
using System.Collections.Generic;
using System.Linq;
using AetherDuty.Cleanup;
using AetherDuty.Duty;
using Dalamud.Plugin;

namespace AetherDuty;

/// <summary>
/// What other plugins can ask for, all from the framework thread. Where the answer is a text, empty means it worked and
/// anything else is the reason it didn't. Breaks between runs are registered in Plugin.
/// </summary>
internal sealed class PluginCalls : IDisposable
{
    private readonly IDalamudPluginInterface pi;
    private readonly List<Action> undo = [];

    public PluginCalls(IDalamudPluginInterface pi, Configuration cfg, Session session, Catalog catalog)
    {
        this.pi = pi;
        // Runs. A duty is given by its territory.
        Func<uint, int, string>("Run", (territory, runs) => Guard(() => session.StartFor(territory, runs)));
        Func("Start", () => Guard(() => { session.Start(); return session.Running ? "" : session.Status; }));
        Action("Stop", session.Stop);
        Action("Finish", () => session.StopAfterRun = session.Running);
        Action("Pause", () => session.Hold());
        Action("Resume", session.Resume);
        Func<uint, bool>("HasRoute", territory => catalog.Duties.Exists(d => d.Territory == territory && d.Runnable));
        // Busy is also true while paused, trying a route or doing a chore. IsRunning isn't.
        Func("IsBusy", () => session.Running);
        Func("IsPaused", () => session.Paused);
        Func("Failed", () => session.Failed);
        Func("Status", () => session.Status);
        Func("RunsDone", () => session.RunsDone);
        // Chores go by what you'd type after /aed, such as "repair".
        Func<string, string>("Chore", key => Guard(() => Chores.Find(key) is { } c ? session.Do(c) ?? "" : "There's no such chore"));
        Func("Chores", () => Chores.Tasks.Concat(Chores.Trips).Select(c => c.Key).ToList());
        // Settings have the names they have in Configuration, and their values are texts.
        Func("Settings", () => Profiles.Names);
        Func<string, string>("GetSetting", name => Profiles.Get(cfg, name));
        Func<string, string, bool>("SetSetting", (name, value) =>
        {
            if (session.Running || !Profiles.Set(cfg, name, value)) return false;
            RunLog.Add($"Another plugin changed the setting {name}");
            cfg.Save();
            return true;
        });
        Func("Profiles", () => cfg.Profiles.Select(p => p.Name).ToList());
        Func<string, string>("LoadProfile", name => Guard(() => session.Load(name) ?? ""));
    }

    private static string Guard(Func<string> f) => Services.Framework.IsInFrameworkUpdateThread ? f() : "Ask from the framework thread";

    private void Func<T>(string name, Func<T> f)
    {
        var p = pi.GetIpcProvider<T>("AetherDuty." + name);
        p.RegisterFunc(f);
        undo.Add(p.UnregisterFunc);
    }

    private void Func<T1, T>(string name, Func<T1, T> f)
    {
        var p = pi.GetIpcProvider<T1, T>("AetherDuty." + name);
        p.RegisterFunc(f);
        undo.Add(p.UnregisterFunc);
    }

    private void Func<T1, T2, T>(string name, Func<T1, T2, T> f)
    {
        var p = pi.GetIpcProvider<T1, T2, T>("AetherDuty." + name);
        p.RegisterFunc(f);
        undo.Add(p.UnregisterFunc);
    }

    private void Action(string name, Action f)
    {
        var p = pi.GetIpcProvider<object>("AetherDuty." + name);
        p.RegisterAction(f);
        undo.Add(p.UnregisterAction);
    }

    public void Dispose()
    {
        foreach (var u in undo) u();
    }
}