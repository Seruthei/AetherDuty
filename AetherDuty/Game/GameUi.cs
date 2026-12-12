using System;
using System.Linq;
using System.Numerics;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Game.ClientState.Objects.Types;
using ECommons.Automation;
using ECommons.Automation.UIInput;
using ECommons.UIHelpers.AddonMasterImplementations;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.Game.Control;
using FFXIVClientStructs.FFXIV.Component.GUI;
using GameObjectStruct = FFXIVClientStructs.FFXIV.Client.Game.Object.GameObject;

namespace AetherDuty.Game;

/// <summary>Player state, objects and game windows. Everything here must run on the framework thread.</summary>
internal static unsafe class GameUi
{
    // ---------------- player ----------------

    public static Vector3 Position => Services.ObjectTable.LocalPlayer?.Position ?? Vector3.Zero;
    public static bool InCombat => Services.Condition[ConditionFlag.InCombat];
    public static bool InDuty => Services.Condition[ConditionFlag.BoundByDuty];
    public static bool Dead => Services.ObjectTable.LocalPlayer is { CurrentHp: 0 };
    /// <summary>Someone cast Raise on you and the game is asking whether to accept.</summary>
    public static bool OfferedRaise => Dead && Services.ObjectTable.LocalPlayer!.StatusList.Any(s => s.StatusId is 148 or 1140);
    public static bool Loading => Services.Condition[ConditionFlag.BetweenAreas] || Services.Condition[ConditionFlag.BetweenAreas51];

    public static bool Occupied =>
        Services.Condition[ConditionFlag.Occupied] || Services.Condition[ConditionFlag.Occupied33] || Services.Condition[ConditionFlag.Occupied39] ||
        Services.Condition[ConditionFlag.OccupiedInEvent] || Services.Condition[ConditionFlag.OccupiedInQuestEvent] ||
        Services.Condition[ConditionFlag.OccupiedInCutSceneEvent] || Services.Condition[ConditionFlag.WatchingCutscene] ||
        Services.Condition[ConditionFlag.WatchingCutscene78] || Services.Condition[ConditionFlag.Casting];

    private const uint InEvent = 1268;

    /// <summary>The game is carrying you somewhere, as with a wind current or a jump pad. It doesn't count as busy for anything else.</summary>
    public static bool Launched => Services.Condition[ConditionFlag.Jumping61]
        || Services.Condition[ConditionFlag.SufferingStatusAffliction63] && Services.ObjectTable.LocalPlayer?.StatusList.Any(s => s.StatusId == InEvent) == true;

    /// <summary>Using something worked, though it may still be there: you're carrying it, riding, or being taken somewhere.</summary>
    public static bool TakenAlong => Launched || Services.Condition[ConditionFlag.CarryingItem] || Services.Condition[ConditionFlag.CarryingObject]
        || Services.Condition[ConditionFlag.Mounted] || Services.Condition[ConditionFlag.RidingPillion] || Services.Condition[ConditionFlag.BeingMoved];

    /// <summary>
    /// The game counts the time since your last input, shows you as away after a while and can log you out. Walking by plugin
    /// isn't input, so this starts the count over.
    /// </summary>
    public static void StayAwake()
    {
        var timers = FFXIVClientStructs.FFXIV.Client.UI.UIModule.Instance()->GetInputTimerModule();
        if (timers == null) return;
        timers->AfkTimer = 0;
        timers->ContentInputTimer = 0;
        timers->InputTimer = 0;
    }

    /// <summary>Logged in, loaded, alive and free to act.</summary>
    public static bool Ready => Services.ObjectTable.LocalPlayer != null && !Loading && !Occupied && !Dead;

    public static bool CanUseGeneralAction(uint id) => ActionManager.Instance()->GetActionStatus(ActionType.GeneralAction, id) == 0;
    public static bool UseGeneralAction(uint id) => ActionManager.Instance()->UseAction(ActionType.GeneralAction, id);

    public static void CancelCast()
    {
        if (Services.Condition[ConditionFlag.Casting]) FFXIVClientStructs.FFXIV.Client.Game.UI.UIState.Instance()->Hotbar.CancelCast();
    }

    // ---------------- objects ----------------

    public static IGameObject? Find(uint baseId) =>
        Services.ObjectTable.Where(o => o.BaseId == baseId).OrderBy(o => Vector3.Distance(o.Position, Position)).FirstOrDefault();

    public static int NamePlateIcon(IGameObject o) => (int)((GameObjectStruct*)o.Address)->NamePlateIconId;

    public static int EventState(IGameObject o) => ((GameObjectStruct*)o.Address)->EventState;

    public static void Interact(IGameObject o)
    {
        Services.Targets.Target = o;
        TargetSystem.Instance()->InteractWithObject((GameObjectStruct*)o.Address, false);
    }

    // ---------------- windows ----------------

    public static AtkUnitBase* Get(string name)
    {
        var ptr = Services.GameGui.GetAddonByName(name);
        if (ptr.IsNull) return null;
        var addon = (AtkUnitBase*)ptr.Address;
        return addon->IsVisible ? addon : null;
    }

    public static bool IsReady(string name)
    {
        var a = Get(name);
        return a != null && a->UldManager.LoadedState == AtkLoadState.Loaded;
    }

    public static void Close(string name)
    {
        var a = Get(name);
        if (a != null) Callback.Fire(a, true, -1);
    }

    public static void Fire(string window, params object[] values)
    {
        var a = Get(window);
        if (a != null) Callback.Fire(a, true, values);
    }

    /// <summary>Clicks a window's button by its node. False when it isn't there or can't be clicked yet.</summary>
    public static bool Click(string window, uint node)
    {
        if (!IsReady(window)) return false;
        var a = Get(window);
        var b = a->GetComponentButtonById(node);
        if (b == null || !b->IsEnabled) return false;
        b->ClickAddonButton(a);
        return true;
    }

    /// <summary>Clicks the button of a window that has just one, like the game's message boxes. False when it doesn't.</summary>
    public static bool ClickOnlyButton(string window)
    {
        if (!IsReady(window)) return false;
        var a = Get(window);
        AtkComponentButton* only = null;
        for (var i = 0; i < a->UldManager.NodeListCount; i++)
        {
            var node = a->UldManager.NodeList[i];
            if (node == null || !node->IsVisible() || (ushort)node->Type < 1000) continue;
            var c = ((AtkComponentNode*)node)->Component;
            if (c == null || c->GetComponentType() != ComponentType.Button) continue;
            if (only != null) return false;
            only = (AtkComponentButton*)c;
        }
        if (only == null || !only->IsEnabled) return false;
        only->ClickAddonButton(a);
        return true;
    }

    /// <summary>Sends a window an event one of its visible parts is waiting for. False when none is.</summary>
    public static bool Press(string window, AtkEventType type, uint param)
    {
        if (!IsReady(window)) return false;
        var a = Get(window);
        var e = Listening(&a->UldManager, type, param, 0);
        if (e == null) return false;
        var data = new AtkEventData();
        a->ReceiveEvent(type, (int)param, e, &data);
        return true;
    }

    private static AtkEvent* Listening(AtkUldManager* uld, AtkEventType type, uint param, int depth)
    {
        if (depth > 6) return null;
        for (var i = 0; i < uld->NodeListCount; i++)
        {
            var node = uld->NodeList[i];
            if (node == null || !node->IsVisible()) continue;
            for (var e = node->AtkEventManager.Event; e != null; e = e->NextEvent)
                if (e->State.EventType == type && e->Param == param) return e;
            if ((ushort)node->Type < 1000) continue;
            var c = ((AtkComponentNode*)node)->Component;
            if (c == null) continue;
            var found = Listening(&c->UldManager, type, param, depth + 1);
            if (found != null) return found;
        }
        return null;
    }

    /// <summary>What the game is asking with yes or no, or empty.</summary>
    public static string Question() => IsReady("SelectYesno") ? new AddonMaster.SelectYesno(Get("SelectYesno")).Text : "";

    public static bool SelectIconString(string text)
    {
        if (text.Length == 0 || !IsReady("SelectIconString")) return false;
        foreach (var e in new AddonMaster.SelectIconString(Get("SelectIconString")).Entries)
        {
            if (!e.Text.Contains(text, StringComparison.OrdinalIgnoreCase)) continue;
            e.Select();
            return true;
        }
        return false;
    }

    public static bool ClickTalk()
    {
        if (!IsReady("Talk")) return false;
        new AddonMaster.Talk(Get("Talk")).Click();
        return true;
    }

    public static void CompleteJournal()
    {
        if (IsReady("JournalResult")) new AddonMaster.JournalResult(Get("JournalResult")).Complete();
    }

    public static bool YesNo(bool yes)
    {
        if (!IsReady("SelectYesno")) return false;
        var m = new AddonMaster.SelectYesno(Get("SelectYesno"));
        if (yes) m.Yes(); else m.No();
        return true;
    }

    public static bool SelectString(int index)
    {
        if (!IsReady("SelectString")) return false;
        var entries = new AddonMaster.SelectString(Get("SelectString")).Entries;
        if (index < 0 || index >= entries.Length) return false;
        entries[index].Select();
        return true;
    }

    public static bool SelectString(string text)
    {
        if (text.Length == 0 || !IsReady("SelectString")) return false;
        foreach (var e in new AddonMaster.SelectString(Get("SelectString")).Entries)
        {
            if (!e.Text.Contains(text, StringComparison.OrdinalIgnoreCase)) continue;
            e.Select();
            return true;
        }
        return false;
    }

    /// <summary>True if any visible text in the window contains the text.</summary>
    public static bool ShowsText(string addon, string text)
    {
        var a = Get(addon);
        return a != null && text.Length > 0 && Search(&a->UldManager, text, 0);
    }

    private static bool Search(AtkUldManager* uld, string text, int depth)
    {
        if (uld == null || depth > 5) return false;
        for (var i = 0; i < uld->NodeListCount; i++)
        {
            var node = uld->NodeList[i];
            if (node == null || !node->IsVisible()) continue;
            if (node->Type == NodeType.Text)
            {
                if (((AtkTextNode*)node)->NodeText.ToString().Contains(text, StringComparison.OrdinalIgnoreCase)) return true;
            }
            else if ((ushort)node->Type >= 1000)
            {
                var c = ((AtkComponentNode*)node)->Component;
                if (c != null && Search(&c->UldManager, text, depth + 1)) return true;
            }
        }
        return false;
    }
}
