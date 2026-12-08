using System;
using System.Collections.Generic;
using System.Numerics;

namespace AetherDuty.Game;

/// <summary>Calls into the other plugins AetherDuty relies on. Every call is safe when the plugin is missing.</summary>
internal static class Ipc
{
    private static T? Try<T>(string what, Func<T> f, T? fallback = default)
    {
        try { return f(); }
        catch (Exception ex) { Services.Log.Debug($"{what}: {ex.Message}"); return fallback; }
    }

    private static void Do(string name)
    {
        try { Services.PluginInterface.GetIpcSubscriber<object>(name).InvokeAction(); }
        catch (Exception ex) { Services.Log.Debug($"{name}: {ex.Message}"); }
    }

    private static bool Ask(string name) => Try(name, () => Services.PluginInterface.GetIpcSubscriber<bool>(name).InvokeFunc());

    // ---------------- vnavmesh ----------------

    public static bool NavInstalled => Services.PluginInterface.GetIpcSubscriber<bool>("vnavmesh.Nav.IsReady").HasFunction;
    public static bool NavReady => Ask("vnavmesh.Nav.IsReady");
    public static bool Moving => Ask("vnavmesh.Path.IsRunning") || Ask("vnavmesh.SimpleMove.PathfindInProgress");
    /// <summary>Makes vnavmesh work out the current map again, in case its saved copy is wrong.</summary>
    public static bool RebuildMap() => Ask("vnavmesh.Nav.Rebuild");
    public static void StopMoving() => Do("vnavmesh.Path.Stop");

    public static bool PathTo(Vector3 to) =>
        Try("vnavmesh pathfind", () => Services.PluginInterface.GetIpcSubscriber<Vector3, bool, bool>("vnavmesh.SimpleMove.PathfindAndMoveTo").InvokeFunc(to, false));

    /// <summary>Walks in a straight line, ignoring the map mesh (steps marked "no pathfinding").</summary>
    public static bool LineTo(Vector3 to) => Try("vnavmesh line", () =>
    {
        Services.PluginInterface.GetIpcSubscriber<List<Vector3>, bool, object>("vnavmesh.Path.MoveTo").InvokeAction([to], false);
        return true;
    });

    // ---------------- BossMod ----------------

    public static bool BossModInstalled => Services.PluginInterface.GetIpcSubscriber<string>("BossMod.Presets.GetActive").HasFunction;
    public static bool CreatePreset(string json) =>
        Try("BossMod create", () => Services.PluginInterface.GetIpcSubscriber<string, bool, bool>("BossMod.Presets.Create").InvokeFunc(json, true));

    /// <summary>How many features BossMod has switched on in a preset, or 0 if it doesn't have it.</summary>
    public static int PresetModules(string name) => Try("BossMod get", () =>
    {
        var json = Services.PluginInterface.GetIpcSubscriber<string, string?>("BossMod.Presets.Get").InvokeFunc(name);
        if (string.IsNullOrEmpty(json)) return 0;
        using var doc = System.Text.Json.JsonDocument.Parse(json);
        return System.Linq.Enumerable.Count(doc.RootElement.GetProperty("Modules").EnumerateObject());
    });

    public static string? ActivePreset() =>
        Try("BossMod active", () => Services.PluginInterface.GetIpcSubscriber<string?>("BossMod.Presets.GetActive").InvokeFunc());
    public static bool SetPreset(string name) =>
        Try("BossMod set", () => Services.PluginInterface.GetIpcSubscriber<string, bool>("BossMod.Presets.SetActive").InvokeFunc(name));
    /// <summary>Whether BossMod has a module for this enemy, which means it's a boss.</summary>
    public static bool KnowsBoss(uint baseId) => Try("BossMod module", () => Services.PluginInterface.GetIpcSubscriber<uint, bool>("BossMod.HasModuleByDataId").InvokeFunc(baseId));
    public static void ClearPreset() => Ask("BossMod.Presets.ClearActive");

    // ---------------- Wrath Combo ----------------

    private static Guid? lease;
    public static bool WrathInstalled => Services.PluginInterface.GetIpcSubscriber<bool>("WrathCombo.GetAutoRotationState").HasFunction;

    /// <summary>Borrows Wrath's auto-rotation. Wrath gives the settings back when the lease is released.</summary>
    public static bool Wrath(bool on)
    {
        lease ??= Try("Wrath lease", () => Services.PluginInterface.GetIpcSubscriber<string, string, Guid?>("WrathCombo.RegisterForLease").InvokeFunc("AetherDuty", "AetherDuty"));
        if (lease is not { } id) return false;
        return Try("Wrath rotation", () =>
        {
            if (on) Services.PluginInterface.GetIpcSubscriber<Guid, int>("WrathCombo.SetCurrentJobAutoRotationReady").InvokeFunc(id);
            Services.PluginInterface.GetIpcSubscriber<Guid, bool, int>("WrathCombo.SetAutoRotationState").InvokeFunc(id, on);
            return true;
        });
    }

    public static void ReleaseWrath()
    {
        if (lease is not { } id) return;
        lease = null;
        Try("Wrath release", () => { Services.PluginInterface.GetIpcSubscriber<Guid, object>("WrathCombo.ReleaseControl").InvokeAction(id); return true; });
    }

    // ---------------- Lifestream ----------------

    public static bool LifestreamInstalled => Services.PluginInterface.GetIpcSubscriber<bool>("Lifestream.IsBusy").HasFunction;
    public static bool LifestreamBusy => Ask("Lifestream.IsBusy");
    public static void LifestreamAbort() => Do("Lifestream.Abort");
    public static bool Lifestream(string command) => Try("Lifestream", () =>
    {
        Services.PluginInterface.GetIpcSubscriber<string, object>("Lifestream.ExecuteCommand").InvokeAction(command);
        return true;
    });

    // ---------------- AutoRetainer ----------------

    /// <summary>Also respect AutoRetainer's own protection list when it's installed.</summary>
    public static bool ProtectedByAutoRetainer(uint itemId)
    {
        var s = Services.PluginInterface.GetIpcSubscriber<uint, bool>("AutoRetainer.PluginState.IsItemProtected");
        return s.HasFunction && Try("AutoRetainer protection", () => s.InvokeFunc(itemId), true);
    }
}
