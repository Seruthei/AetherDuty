using System;
using System.Diagnostics;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading.Tasks;

namespace AetherDuty.Game;

/// <summary>Tells you when the runs need you or are over, for when you're not looking at the game.</summary>
internal static partial class Notify
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(10) };

    [GeneratedRegex(@"^https://([a-z]+\.)?discord(app)?\.com/api/webhooks/\d+/[\w-]+$")] private static partial Regex Hook();
    [GeneratedRegex(@"^\d{15,22}$")] private static partial Regex UserId();

    public static bool Valid(string url) => Hook().IsMatch(url.Trim());
    public static bool ValidUser(string id) => UserId().IsMatch(id.Trim());

    /// <summary>Flashes the game's taskbar button and posts to your Discord webhook, whichever is on. Never waits and never throws.</summary>
    public static void Send(Configuration cfg, string text)
    {
        if (cfg.FlashWindow) Flash();
        if (Valid(cfg.NotifyWebhook)) _ = Post(cfg, text);
    }

    /// <summary>Null when Discord took it, otherwise why not.</summary>
    public static async Task<string?> Post(Configuration cfg, string text)
    {
        try
        {
            if (!Valid(cfg.NotifyWebhook)) return "That isn't a Discord webhook link";
            // Names of your characters are taken out, as in reports.
            text = Privacy.Clean(text);
            if (text.Length > 1800) text = text[..1800] + "...";
            bool ping = ValidUser(cfg.NotifyUser);
            var body = JsonSerializer.Serialize(new
            {
                content = (ping ? $"<@{cfg.NotifyUser.Trim()}> " : "") + text,
                username = "AetherDuty",
                // Only you can be pinged, whatever the text says.
                allowed_mentions = new { parse = Array.Empty<string>(), users = ping ? new[] { cfg.NotifyUser.Trim() } : [] },
            });
            using var reply = await Http.PostAsync(cfg.NotifyWebhook.Trim(), new StringContent(body, Encoding.UTF8, "application/json")).ConfigureAwait(false);
            if (reply.IsSuccessStatusCode) return null;
            // Only the number: the full answer could repeat the link, which is a secret.
            return (int)reply.StatusCode switch { 401 or 403 or 404 => "Discord doesn't know that webhook any more. Make a new one", 429 => "Discord says to slow down", var code => $"Discord answered with error {code}" };
        }
        catch (Exception ex)
        {
            Services.Log.Warning("A notification couldn't be sent: " + ex.GetType().Name);
            return "Discord couldn't be reached";
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct FlashInfo { public uint Size; public nint Window; public uint Flags, Count, Timeout; }

    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool FlashWindowEx(ref FlashInfo info);
    [LibraryImport("user32.dll")] private static partial nint GetForegroundWindow();

    private static void Flash()
    {
        try
        {
            if (Dalamud.Utility.Util.IsWine()) return;
            nint window = Process.GetCurrentProcess().MainWindowHandle;
            if (window == 0 || window == GetForegroundWindow()) return;
            // The whole button, until the game is looked at again.
            var info = new FlashInfo { Size = (uint)Marshal.SizeOf<FlashInfo>(), Window = window, Flags = 3 | 12, Count = uint.MaxValue };
            FlashWindowEx(ref info);
        }
        catch (Exception ex) { Services.Log.Warning("Flashing the taskbar failed: " + ex.Message); }
    }

    public static void Dispose() => Http.Dispose();
}
