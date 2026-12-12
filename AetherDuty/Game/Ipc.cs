using System;
using System.Collections.Generic;
using System.Numerics;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.UI.Misc;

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
    /// <summary>On a path, not still working one out.</summary>
    public static bool OnPath => Ask("vnavmesh.Path.IsRunning");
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

    /// <summary>The nearest place that can be walked to, for a point that may be in the air or off the map. Null when there's none.</summary>
    public static Vector3? FloorNear(Vector3 at) =>
        Try("vnavmesh floor", () => Services.PluginInterface.GetIpcSubscriber<Vector3, bool, float, Vector3?>("vnavmesh.Query.Mesh.PointOnFloor").InvokeFunc(at, false, 5f));

    /// <summary>The SkipCutscene plugin, which lets Castrum Meridianum and The Praetorium go without their cutscenes.</summary>
    public static bool SkipsCutscenes => System.Linq.Enumerable.Any(Services.PluginInterface.InstalledPlugins, p => p.IsLoaded && p.InternalName == "SkipCutscene");

    // ---------------- BossMod ----------------

    public static bool BossModInstalled => Services.PluginInterface.GetIpcSubscriber<string>("BossMod.Presets.GetActive").HasFunction;
    /// <summary>BossMod Reborn, which answers to the same names but handles some fights differently.</summary>
    public static bool UsesReborn => System.Linq.Enumerable.Any(Services.PluginInterface.InstalledPlugins, p => p.IsLoaded && p.InternalName == "BossModReborn");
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
    /// <summary>Switches one of BossMod's fights off or back on.</summary>
    public static bool DisableModule(string module, bool off) =>
        Try("BossMod module switch", () => Services.PluginInterface.GetIpcSubscriber<string, bool, bool>("BossMod.Configuration.DisableModule").InvokeFunc(module, off));
    public static void ClearPreset() => Ask("BossMod.Presets.ClearActive");

    // ---------------- Wrath Combo ----------------

    /// <summary>The order enemies are attacked in: what Wrath Combo and Rotation Solver call it.</summary>
    private static readonly (WrathTarget Wrath, int Solver)[] Orders =
        [(WrathTarget.Highest_Max, 6), (WrathTarget.Lowest_Max, 7), (WrathTarget.Highest_Current, 2), (WrathTarget.Lowest_Current, 3), (WrathTarget.Nearest, 8)];

    // Wrath looks these up by name, so they're spelled the way it does.
    private enum WrathTarget { Highest_Max = 1, Lowest_Max = 2, Highest_Current = 3, Lowest_Current = 4, Nearest = 6 }
    private enum WrathOption { InCombatOnly = 0, DPSRotationMode = 1, AutoRez = 9, AutoRezDPSJobs = 10, AutoCleanse = 11, IncludeNPCs = 12, OnlyAttackInCombat = 13, DPSAlwaysHardTarget = 19, HealerAlwaysHardTarget = 20 }

    /// <summary>Switches attacking on or off in whichever other plugin does it. Nothing to do when that's BossMod.</summary>
    public static void Attacks(Configuration cfg, bool on)
    {
        if (!cfg.OthersAttack) return;
        var order = Orders[Math.Clamp((int)(Duty.PathRules.InRole("Tanks") ? cfg.TankTargets : cfg.OtherTargets), 0, Orders.Length - 1)];
        if (cfg.UseRotationSolver) { RotationSolver(on, order.Solver); return; }
        bool fresh = lease == null;
        Wrath(on);
        if (!fresh || lease is not { } id) return;
        // Its own settings come back when the lease is released. Hard targets are what BossMod steers by.
        void Set(WrathOption o, object v) => Try("Wrath option", () =>
            { Services.PluginInterface.GetIpcSubscriber<Guid, object, object, int>("WrathCombo.SetAutoRotationConfigState").InvokeFunc(id, o, v); return true; });
        Set(WrathOption.InCombatOnly, false);
        Set(WrathOption.OnlyAttackInCombat, false);
        Set(WrathOption.DPSRotationMode, order.Wrath);
        foreach (var o in new[] { WrathOption.AutoRez, WrathOption.AutoRezDPSJobs, WrathOption.AutoCleanse, WrathOption.IncludeNPCs, WrathOption.DPSAlwaysHardTarget, WrathOption.HealerAlwaysHardTarget }) Set(o, true);
    }

    // ---------------- Rotation Solver ----------------

    private const string Solver = "RotationSolverReborn.";
    private static bool solving;
    public static bool RotationSolverInstalled => Services.PluginInterface.GetIpcSubscriber<int, int, object>(Solver + "AutodutyChangeOperatingMode").HasAction;

    private static void RotationSolver(bool on, int order) => Try("Rotation Solver", () =>
    {
        const int Off = 0, Unattended = 4;
        if (on) Services.PluginInterface.GetIpcSubscriber<int, int, object>(Solver + "AutodutyChangeOperatingMode").InvokeAction(Unattended, order);
        else Services.PluginInterface.GetIpcSubscriber<int, object>(Solver + "ChangeOperatingMode").InvokeAction(Off);
        solving = on;
        return true;
    });

    public static void ReleaseAttacks()
    {
        ReleaseWrath();
        if (solving) RotationSolver(false, 0);
    }

    // ---------------- GlamourLog ----------------

    public static bool GlamourLogInstalled => Services.PluginInterface.GetIpcSubscriber<bool>("GlamourLog.EntrustAll").HasFunction;
    public static bool GlamourBusy => Ask("GlamourLog.IsBusy");
    public static bool GlamourStoreAll() => Ask("GlamourLog.EntrustAll");
    public static bool GlamourStorable(uint item) => Try("GlamourLog item", () => Services.PluginInterface.GetIpcSubscriber<uint, bool>("GlamourLog.IsItemStorable").InvokeFunc(item));
    /// <summary>Everything a duty drops is stored.</summary>
    public static bool GlamourComplete(uint duty) => Try("GlamourLog duty", () => Services.PluginInterface.GetIpcSubscriber<uint, bool>("GlamourLog.IsContentComplete").InvokeFunc(duty));

    private static Guid? lease;
    public static bool WrathInstalled => Services.PluginInterface.GetIpcSubscriber<bool>("WrathCombo.GetAutoRotationState").HasFunction;

    /// <summary>Borrows Wrath's auto-rotation. Wrath gives the settings back when the lease is released.</summary>
    private static bool Wrath(bool on)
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

    private static void ReleaseWrath()
    {
        if (lease is not { } id) return;
        lease = null;
        Try("Wrath release", () => { Services.PluginInterface.GetIpcSubscriber<Guid, object>("WrathCombo.ReleaseControl").InvokeAction(id); return true; });
    }

    // ---------------- Lifestream ----------------

    public static bool KnightshopperInstalled => Services.PluginInterface.GetIpcSubscriber<int, (int, Guid, string)>("Knightshopper.Purchase.Start").HasFunction;
    /// <summary>Result 0 means it started, and comes with the order to ask about. -1 when it couldn't be asked.</summary>
    public static (int Result, Guid Order, string Message) ShopStart(int currency) =>
        Try("Knightshopper start", () => Services.PluginInterface.GetIpcSubscriber<int, (int, Guid, string)>("Knightshopper.Purchase.Start").InvokeFunc(currency), (-1, Guid.Empty, ""));
    public static int ShopState(Guid order) =>
        Try("Knightshopper status", () => Services.PluginInterface.GetIpcSubscriber<Guid, (int, int, int, uint, string)>("Knightshopper.Purchase.GetStatus").InvokeFunc(order).Item1);
    public static void ShopCancel(Guid order) =>
        Try("Knightshopper cancel", () => Services.PluginInterface.GetIpcSubscriber<Guid, bool>("Knightshopper.Purchase.Cancel").InvokeFunc(order));

    /// <summary>AutoSeller (by XeldarAlz) only shares whether it's working. Runs start and stop with its /asell command.</summary>
    public static bool AutoSellerInstalled => Services.PluginInterface.GetIpcSubscriber<bool>("AutoSeller.Workflow.IsBusy").HasFunction;
    public static bool AutoSellerBusy => Ask("AutoSeller.Workflow.IsBusy");

    /// <summary>AetherMarket starts a full run when asked, and says whether a run or one of its errands is going.</summary>
    public static bool AetherMarketInstalled => Services.PluginInterface.GetIpcSubscriber<bool>("AetherMarket.IsBusy").HasFunction;
    public static bool AetherMarketBusy => Ask("AetherMarket.IsBusy");
    /// <summary>False when it couldn't start; AetherMarketStatus says why.</summary>
    public static bool AetherMarketRun() => Ask("AetherMarket.Run");
    public static string AetherMarketStatus => Try("AetherMarket.Status", () => Services.PluginInterface.GetIpcSubscriber<string>("AetherMarket.Status").InvokeFunc(), "") ?? "";
    public static void AetherMarketStop() => Try("AetherMarket.Stop", () => { Services.PluginInterface.GetIpcSubscriber<object>("AetherMarket.Stop").InvokeAction(); return true; });

    public static bool LifestreamInstalled => Services.PluginInterface.GetIpcSubscriber<bool>("Lifestream.IsBusy").HasFunction;
    public static bool LifestreamBusy => Ask("Lifestream.IsBusy");
    public static void LifestreamAbort() => Do("Lifestream.Abort");
    public static bool Lifestream(string command) => Try("Lifestream", () =>
    {
        Services.PluginInterface.GetIpcSubscriber<string, object>("Lifestream.ExecuteCommand").InvokeAction(command);
        return true;
    });

    /// <summary>To a shard of the city you're in, by its number in the Aetheryte sheet. You have to stand by an aetheryte.</summary>
    public static bool Aethernet(uint shard) => Try("Lifestream aethernet", () => Services.PluginInterface.GetIpcSubscriber<uint, bool>("Lifestream.AethernetTeleportById").InvokeFunc(shard));

    /// <summary>
    /// To an inn room. Without a number Lifestream chooses (its preferred inn). The number is the inn's place in Lifestream's list,
    /// which is sorted by territory: 0 Limsa Lominsa (129), 1 Ul'dah (130), 2 Gridania (132), then the later cities.
    /// </summary>
    public static bool LifestreamInn(int? inn = null) => Try("Lifestream inn", () =>
    {
        Services.PluginInterface.GetIpcSubscriber<int?, object>("Lifestream.EnqueueInnShortcut").InvokeAction(inn);
        return true;
    });

    public static bool ChangeCharacter(string name, string world) => Try("Lifestream character", () =>
    {
        Services.PluginInterface.GetIpcSubscriber<string, string, int>("Lifestream.ChangeCharacter").InvokeFunc(name, world);
        return true;
    });

    /// <summary>On the title screen, with nothing in the way of logging in.</summary>
    public static bool CanAutoLogin => Ask("Lifestream.CanAutoLogin");

    /// <summary>From the title screen: picks the data center and the character, and logs in.</summary>
    public static bool ConnectAndLogin(string name, string world) => Try("Lifestream login", () =>
        Services.PluginInterface.GetIpcSubscriber<string, string, bool>("Lifestream.ConnectAndLogin").InvokeFunc(name, world));

    // ---------------- Gearsetter ----------------

    public static bool GearsetterInstalled => Upgrades().HasFunction;

    private static Dalamud.Plugin.Ipc.ICallGateSubscriber<byte, List<(uint, InventoryType?, int?, RaptureGearsetModule.GearsetItemIndex)>> Upgrades() =>
        Services.PluginInterface.GetIpcSubscriber<byte, List<(uint, InventoryType?, int?, RaptureGearsetModule.GearsetItemIndex)>>("Gearsetter.GetRecommendationsForGearset");

    /// <summary>The items Gearsetter would put in a gear set, or null when it couldn't be asked.</summary>
    public static List<uint>? UpgradesFor(byte gearset) => Try("Gearsetter", () => Upgrades().InvokeFunc(gearset).ConvertAll(i => i.Item1 % 1_000_000));

    /// <summary>What to put on for a gear set, and where it is now. Null when it couldn't be asked.</summary>
    public static List<(uint Item, InventoryType? Bag, int? Slot, RaptureGearsetModule.GearsetItemIndex To)>? GearFor(byte gearset) =>
        Try("Gearsetter", () => Upgrades().InvokeFunc(gearset).ConvertAll(i => (i.Item1 % 1_000_000, i.Item2, i.Item3, i.Item4)));

    // ---------------- Stylist ----------------

    public static bool StylistInstalled => Services.PluginInterface.GetIpcSubscriber<bool>("Stylist.IsBusy").HasFunction;
    public static bool StylistBusy => Ask("Stylist.IsBusy");
    /// <summary>Puts on the best gear, also from your bags, and updates the gear set.</summary>
    public static bool StylistEquip() => Try("Stylist", () =>
    {
        Services.PluginInterface.GetIpcSubscriber<bool?, bool?, object>("Stylist.UpdateCurrentGearsetEx").InvokeAction(true, true);
        return true;
    });

    // ---------------- AutoRetainer ----------------

    public static bool AutoRetainerInstalled => Services.PluginInterface.GetIpcSubscriber<bool>("AutoRetainer.PluginState.IsBusy").HasFunction;
    public static bool AutoRetainerBusy => Ask("AutoRetainer.PluginState.IsBusy");
    public static bool RetainersReady => Ask("AutoRetainer.PluginState.AreAnyRetainersAvailableForCurrentChara");
    public static bool MultiModeOn => Ask("AutoRetainer.PluginState.GetMultiModeStatus");
    /// <param name="what">0 retainers, 1 submersibles, 2 both.</param>
    public static bool StartMultiMode(int what) => Try("AutoRetainer multi mode", () =>
    {
        Services.PluginInterface.GetIpcSubscriber<int?, object>("AutoRetainer.PluginState.EnableSingleMultiMode").InvokeAction(what);
        return true;
    });
    public static void StopMultiMode() => SetMultiMode(false);
    /// <summary>On stays on, until you or something else switches it off.</summary>
    public static bool SetMultiMode(bool on) => Try("AutoRetainer multi mode " + on, () =>
    {
        Services.PluginInterface.GetIpcSubscriber<bool, object>("AutoRetainer.SetMultiModeEnabled").InvokeAction(on);
        return true;
    });
    /// <summary>Keeps AutoRetainer from doing anything at a bell. True when it changed something, so it can be changed back.</summary>
    public static bool HushAutoRetainer(bool on) => AutoRetainerInstalled && Ask("AutoRetainer.GetSuppressed") != on && Try("AutoRetainer suppress", () =>
    {
        Services.PluginInterface.GetIpcSubscriber<bool, object>("AutoRetainer.SetSuppressed").InvokeAction(on);
        return true;
    });
    public static void AutoRetainerAbort() => Do("AutoRetainer.PluginState.AbortAllTasks");

    /// <summary>Also respect AutoRetainer's own protection list when it's installed.</summary>
    public static bool ProtectedByAutoRetainer(uint itemId)
    {
        var s = Services.PluginInterface.GetIpcSubscriber<uint, bool>("AutoRetainer.PluginState.IsItemProtected");
        return s.HasFunction && Try("AutoRetainer protection", () => s.InvokeFunc(itemId), true);
    }
}
