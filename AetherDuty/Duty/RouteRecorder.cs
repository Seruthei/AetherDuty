using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using AetherDuty.Game;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Game.ClientState.Objects.Enums;
using Dalamud.Game.ClientState.Objects.Types;
using Dalamud.Hooking;
using FFXIVClientStructs.FFXIV.Client.Game.Control;
using GameObjectStruct = FFXIVClientStructs.FFXIV.Client.Game.Object.GameObject;

namespace AetherDuty.Duty;

/// <summary>Writes down a route while you play a duty yourself: where you walk, what you use and which bosses you fight.</summary>
public sealed unsafe class RouteRecorder : IDisposable
{
    /// <summary>vnavmesh finds the way in between, so places this far apart are enough.</summary>
    private const float Spacing = 15;

    private readonly RouteEditor editor;
    private Hook<TargetSystem.Delegates.InteractWithObject>? hook;

    private sealed record Use(ulong Object, uint Id, ObjectKind Kind, string Name);
    private Use? pending;
    private ulong lastUsed;
    private long lastUseAt;

    private readonly List<Vector3> trail = [];
    private readonly Dictionary<uint, bool> known = new();
    private readonly HashSet<uint> bosses = [];
    private Vector3 last, prev, ground, died;
    private Vector3? bossAt;
    private float walked;
    private bool busy, cutscene, airborne, lost, fighting, blind;
    private long nextLook;

    public bool On { get; private set; }
    public int Added { get; private set; }
    public string Status { get; private set; } = "";
    /// <summary>Walking on while enemies follow you. Written down as "don't stop for fights".</summary>
    public bool Pulling { get; private set; }

    public RouteRecorder(RouteEditor editor)
    {
        this.editor = editor;
        Services.DutyState.DutyCompleted += OnCompleted;
    }

    public void Dispose()
    {
        Services.DutyState.DutyCompleted -= OnCompleted;
        hook?.Dispose();
        hook = null;
    }

    private void OnCompleted(Dalamud.Game.DutyState.IDutyStateEventArgs _)
    {
        if (On) Stop("The duty is complete, so recording stopped");
    }

    public bool CanStart => editor.IsOpen && !On && GameUi.InDuty && !GameUi.Loading && Services.ClientState.TerritoryType == editor.Territory;

    public void Start()
    {
        if (!CanStart) return;
        On = true;
        Added = 0;
        pending = null;
        lastUsed = 0;
        lastUseAt = nextLook = 0;
        trail.Clear();
        bosses.Clear();
        bossAt = null;
        walked = 0;
        Pulling = busy = cutscene = airborne = lost = fighting = false;
        last = prev = ground = GameUi.Position;
        Status = "Recording";
        RunLog.Add($"Recording a route in territory {editor.Territory}");
        Add(RouteEditor.Step("MoveTo", prev));
        try
        {
            hook ??= Services.Interop.HookFromAddress<TargetSystem.Delegates.InteractWithObject>((nint)TargetSystem.MemberFunctionPointers.InteractWithObject, OnInteract);
            hook.Enable();
        }
        catch (Exception ex)
        {
            RunLog.Add(ex, "Watching interactions failed");
            blind = true;
        }
    }

    public void Stop(string why = "Recording stopped")
    {
        if (!On) return;
        if (Pulling) SetPulling(false);
        On = false;
        Status = why;
        RunLog.Add($"{why}, {Added} steps");
        hook?.Disable();
        editor.Save();
        if (why != "Recording stopped") Services.Chat.Print($"[AetherDuty] {why}. {Added} steps were added.");
    }

    // ---------------- things you use ----------------

    private ulong OnInteract(TargetSystem* system, GameObjectStruct* o, bool checkLineOfSight)
    {
        try
        {
            if (On && o != null && Services.ObjectTable.CreateObjectReference((nint)o) is { } x && Near(x)) pending = new Use(x.GameObjectId, x.BaseId, x.ObjectKind, x.Name.TextValue);
        }
        catch (Exception ex) { RunLog.Add(ex, "Recording an interaction failed"); }
        return hook!.Original(system, o, checkLineOfSight);
    }

    private static bool Near(IGameObject o) => Vector3.Distance(o.Position, GameUi.Position) < 7 + o.HitboxRadius;

    private void Record(Use u)
    {
        // Clicking again before it worked, or the next page of the same conversation.
        if (u.Object == lastUsed && Environment.TickCount64 - lastUseAt < 15_000) { lastUseAt = Environment.TickCount64; return; }
        switch (u.Kind)
        {
            case ObjectKind.Treasure:
                // Coffers a boss leaves behind are opened by its own step.
                if (bossAt is { } b && Vector3.Distance(b, GameUi.Position) < 45) return;
                Add(RouteEditor.Step("TreasureCoffer", GameUi.Position));
                break;
            case ObjectKind.EventObj or ObjectKind.EventNpc when !PathRunner.Shortcuts().Contains(u.Id):
                Add(RouteEditor.Step("Interactable", GameUi.Position, $"{u.Id} ({u.Name})"));
                break;
            default: return;
        }
        (lastUsed, lastUseAt) = (u.Object, Environment.TickCount64);
    }

    // ---------------- by hand ----------------

    private void Add(PathStep s)
    {
        editor.Add(s);
        Added++;
        if (s.HasPosition) { last = s.Position; walked = 0; }
    }

    /// <summary>For the buttons: also when not recording.</summary>
    public void AddHere(string name, string arg = "") => Add(RouteEditor.Step(name, GameUi.Position, arg));

    public void AddTarget(IGameObject o) => Add(RouteEditor.Step("Interactable", GameUi.Position, $"{o.BaseId} ({o.Name.TextValue})"));

    /// <summary>At your target if that's an enemy, so the run walks up to it; otherwise where you're standing.</summary>
    public void AddBoss()
    {
        var t = Services.Targets.Target as IBattleNpc;
        if (t != null) bosses.Add(t.BaseId);
        AddBoss(t?.Position ?? GameUi.Position, t?.Name.TextValue ?? "");
    }

    private void AddBoss(Vector3 at, string name)
    {
        Add(RouteEditor.Step("Boss", at, note: name));
        bossAt = at;
        Pulling = false;                                                 // a boss step stops for the fight by itself
    }

    public void SetPulling(bool on)
    {
        if (Pulling == on) return;
        Pulling = on;
        Add(RouteEditor.Step("StopForCombat", GameUi.Position, on ? "False" : "True"));
    }

    // ---------------- watching ----------------

    public void Tick(bool running)
    {
        if (!On) return;
        if (running) { Stop("A run started, so recording stopped"); return; }
        if (!editor.IsOpen) { Stop(); return; }
        if (pending is { } u) { pending = null; Record(u); }
        if (GameUi.Loading || Services.ObjectTable.LocalPlayer == null) { busy = true; return; }
        if (Services.ClientState.TerritoryType != editor.Territory || !GameUi.InDuty) { Stop("You left the duty, so recording stopped"); return; }

        var me = GameUi.Position;
        if (GameUi.Dead)
        {
            if (!lost) (lost, died) = (true, prev);
            Status = "Recording waits until you're back up";
            return;
        }
        if (lost)
        {
            prev = me;
            if (Vector3.Distance(me, died) > 15) { Status = $"Go back to where you died to carry on, {Vector3.Distance(me, died):0} yalms away"; return; }
            (lost, busy, airborne, walked) = (false, false, false, 0);
            trail.Clear();
        }
        if (Busy())
        {
            busy = true;
            cutscene |= Services.Condition[ConditionFlag.OccupiedInCutSceneEvent] || Services.Condition[ConditionFlag.WatchingCutscene] || Services.Condition[ConditionFlag.WatchingCutscene78];
            return;
        }
        Status = blind ? "Recording, but not what you use: add that with Use target" : "Recording";
        float step = Vector3.Distance(me, prev);
        if (step > (busy ? 5 : 30)) Moved(me);
        busy = cutscene = false;

        Fight();
        Fall(me);
        if (trail.Count == 0 || Vector3.Distance(trail[^1], me) > 1) trail.Add(me);
        if (trail.Count > 20) trail.RemoveAt(0);
        walked += Vector3.Distance(me, prev);
        prev = me;

        // In a boss fight you're dodging, not going anywhere.
        if (airborne || (fighting && bossAt != null && GameUi.InCombat)) return;
        float far = Vector3.Distance(me, last);
        if (far >= Spacing || (walked >= 40 && far >= 5)) Add(RouteEditor.Step("MoveTo", me));
    }

    private static bool Busy() => Services.Condition[ConditionFlag.BeingMoved] || (GameUi.Occupied && !Services.Condition[ConditionFlag.Casting]);

    /// <summary>You were put somewhere else: by something you used, a cutscene, or by walking into it.</summary>
    private void Moved(Vector3 to)
    {
        if (!cutscene && Environment.TickCount64 - lastUseAt > 20_000)
        {
            // Start a few yalms before it and walk on: aiming for the exact spot would turn the run around afterwards.
            var from = trail.FindLast(p => Vector3.Distance(p, prev) >= 4);
            Add(RouteEditor.Step("AutoMoveFor", from == default ? last : from, "3000"));
        }
        Add(RouteEditor.Step("WaitFor", arg: "IsReady"));
        Add(RouteEditor.Step("MoveTo", to));
        trail.Clear();
        prev = ground = to;
        airborne = false;
    }

    /// <summary>Dropping off a ledge: vnavmesh may not know that way, so it's walked in a straight line.</summary>
    private void Fall(Vector3 me)
    {
        bool air = Services.Condition[ConditionFlag.Jumping] || Services.Condition[ConditionFlag.Jumping61];
        if (air && !airborne) ground = prev;
        if (!air && airborne && ground.Y - me.Y > 3)
        {
            if (Vector3.Distance(ground, last) > 2) Add(RouteEditor.Step("MoveTo", ground));
            Add(RouteEditor.Step("MoveTo", me, "false"));
        }
        airborne = air;
    }

    private void Fight()
    {
        if (!GameUi.InCombat)
        {
            if (fighting) (last, walked) = (GameUi.Position, 0);          // where the dodging ended isn't part of the way
            fighting = false;
            return;
        }
        if (fighting || Environment.TickCount64 < nextLook) return;
        nextLook = Environment.TickCount64 + 500;
        foreach (var o in Services.ObjectTable)
        {
            if (o is not IBattleNpc { IsTargetable: true, IsDead: false } n || !n.StatusFlags.HasFlag(StatusFlags.InCombat)) continue;
            if (!known.TryGetValue(n.BaseId, out bool boss)) known[n.BaseId] = boss = Ipc.KnowsBoss(n.BaseId);
            if (!boss) continue;
            fighting = true;
            if (bosses.Add(n.BaseId)) AddBoss(n.Position, n.Name.TextValue);   // once, however often you have to try
            else bossAt = n.Position;
            return;
        }
    }
}
