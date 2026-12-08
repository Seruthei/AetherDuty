using System.IO;
using System.Runtime.InteropServices;

namespace AetherDuty.Game;

/// <summary>The sound when the runs end or need you.</summary>
internal static partial class Sounds
{
    private const uint Async = 0x1, NoDefault = 0x2, FromFile = 0x20000;

    [LibraryImport("winmm.dll", EntryPoint = "PlaySoundW", StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool PlaySound(string file, nint module, uint flags);

    /// <summary>Your own file, or the game's sound when there's none or it can't be played. False when the file was the trouble.</summary>
    public static bool Play(string file)
    {
        file = Clean(file);
        if (file.Length > 0 && File.Exists(file) && PlaySound(file, 0, Async | NoDefault | FromFile)) return true;
        Chime();
        return file.Length == 0;
    }

    /// <summary>Explorer's "Copy as path" puts quotes around it.</summary>
    public static string Clean(string file) => file.Trim().Trim('"');

    private static unsafe void Chime() => FFXIVClientStructs.FFXIV.Client.UI.UIGlobals.PlayChatSoundEffect(1);
}