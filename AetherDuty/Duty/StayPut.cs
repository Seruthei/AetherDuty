using System;
using System.Numerics;
using Dalamud.Hooking;
using FFXIVClientStructs.FFXIV.Client.Game;

namespace AetherDuty.Duty;

/// <summary>
/// While leaving a place would kill you: refuses gap closers, backsteps and everything else that moves you, whoever uses them.
/// All other actions work as always.
/// </summary>
internal static unsafe class StayPut
{
    private static Hook<ActionManager.Delegates.UseActionLocation>? hook;
    private static bool broken;
    private static long until;
    private static uint told;

    /// <summary>For the next half second, so it ends by itself. False if it doesn't work, and attacking isn't safe.</summary>
    public static bool Hold()
    {
        if (broken) return false;
        try
        {
            if (hook == null)
            {
                hook = Services.Interop.HookFromAddress<ActionManager.Delegates.UseActionLocation>((nint)ActionManager.MemberFunctionPointers.UseActionLocation, OnUse);
                hook.Enable();
            }
        }
        catch (Exception ex)
        {
            RunLog.Add(ex, "Holding back actions that move you failed");
            broken = true;
            return false;
        }
        if (Environment.TickCount64 > until) told = 0;
        until = Environment.TickCount64 + 500;
        return true;
    }

    public static bool Moves(uint action) => Services.Data.GetExcelSheet<Lumina.Excel.Sheets.Action>().GetRowOrDefault(action) is { AffectsPosition: true };

    private static bool OnUse(ActionManager* self, ActionType type, uint id, ulong target, Vector3* location, uint extra, byte a7)
    {
        try
        {
            if (type == ActionType.Action && Environment.TickCount64 < until && (Moves(id) || Moves(self->GetAdjustedActionId(id))))
            {
                if (told != id) { told = id; RunLog.Add($"Held back action {id}, which would have moved you out of safety", LogKind.Detail); }
                return false;
            }
        }
        catch (Exception ex) { Services.Log.Error(ex, "Checking an action failed"); }
        return hook!.Original(self, type, id, target, location, extra, a7);
    }

    public static void Dispose()
    {
        hook?.Dispose();
        hook = null;
    }
}