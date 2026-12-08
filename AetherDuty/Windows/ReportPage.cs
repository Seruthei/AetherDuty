using System;
using System.Numerics;
using AetherDuty.Duty;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;

namespace AetherDuty.Windows;

/// <summary>Reporting a problem: say what happened, press one button, paste.</summary>
public sealed class ReportPage(Configuration cfg, Session session, Catalog catalog)
{
    private string description = "", summary = "", full = "";
    private long madeAt;
    private string sent = "";

    public void Draw(float width)
    {
        // Follows the log, but not so often that you can't read it.
        if (madeAt == 0 || Environment.TickCount64 - madeAt > 5000) Make();

        Widgets.PageTitle("Report a problem", "Tell us what went wrong. The report adds what AetherDuty was doing, so it can be fixed.");
        Widgets.BeginCard(width, Theme.Accent);
        Widgets.CardTitle("What went wrong?", icon: FontAwesomeIcon.Bug);
        ImGui.InputTextMultiline("##what", ref description, 2000, new Vector2(Widgets.CardInnerWidth, Theme.Px(90)));
        Widgets.Faint("For example: it kept running into a wall after the second boss.");
        Widgets.Faint($"Did it happen in an earlier run? Copy that run's log instead: Log page > Last {RunLogs.Days} days.");
        if (Widgets.Button("Copy report", ButtonKind.Primary, icon: FontAwesomeIcon.Copy))
        {
            Make();
            ImGui.SetClipboardText(Report.Plain(description, full));
            sent = "The report is copied. Paste it with Ctrl+V wherever you want to send it.";
        }
        Beside("Copy report and open GitHub");
        if (Widgets.Button("Copy report and open GitHub", icon: FontAwesomeIcon.ExternalLinkAlt))
        {
            Make();
            ImGui.SetClipboardText(Report.Folded(full, description));
            Dalamud.Utility.Util.OpenLink(Report.Link(description, summary, session.Status));
            sent = "The report is copied. On the GitHub page, click under \"Full report\", press Ctrl+V, then Create. You need a free GitHub account.";
        }
        Widgets.Tip("Opens your browser. Nothing is posted until you press Create there.");
        Beside("Copy report and open Discord");
        if (Widgets.Button("Copy report and open Discord", icon: FontAwesomeIcon.Comments))
        {
            Make();
            ImGui.SetClipboardText(Report.Plain(description, full));
            Dalamud.Utility.Util.OpenLink(Report.Discussion);
            sent = "The report is copied. In #duty-discussion, press Ctrl+V and send it. The page only opens if you've joined the Aether Plugins server.";
        }
        Widgets.Tip("Opens #duty-discussion on the Aether Plugins server. Nothing is posted until you send it there.");
        Beside("Save as a file");
        if (Widgets.Button("Save as a file", icon: FontAwesomeIcon.Save))
        {
            Make();
            try
            {
                var path = Report.Save(description, full);
                Dalamud.Utility.Util.OpenLink(System.IO.Path.GetDirectoryName(path)!);
                Toasts.Show("Report saved");
            }
            catch (Exception ex) { Toasts.Show("Couldn't save the report: " + ex.Message, Theme.Red); }
        }
        Widgets.Tip("For sending it as an attachment.");
        if (sent.Length > 0) Widgets.Colored(sent, Theme.Good, wrap: true);
        Widgets.EndCard();

        Widgets.BeginCard(width);
        Widgets.CardTitle("What's in it", icon: FontAwesomeIcon.ShieldAlt);
        Widgets.Muted("Posts on GitHub and Discord can be read by others. Your character's name, your Windows user name and what you typed into settings are left out. This is everything that's copied, besides what you write above:");
        ImGui.InputTextMultiline("##report", ref full, full.Length + 1, new Vector2(Widgets.CardInnerWidth, Theme.Px(300)), ImGuiInputTextFlags.ReadOnly);
        Widgets.EndCard();
    }

    /// <summary>Puts the next button on the same line if it fits.</summary>
    private static void Beside(string label)
    {
        float end = ImGui.GetItemRectMax().X, right = ImGui.GetCursorScreenPos().X + Widgets.CardInnerWidth;
        if (end + ImGui.CalcTextSize(label).X + Theme.Px(60) < right) ImGui.SameLine();
    }

    private void Make()
    {
        madeAt = Environment.TickCount64;
        try
        {
            summary = Report.Summary(cfg, session, catalog);
            full = Report.Full(summary);
        }
        catch (Exception ex)
        {
            // A report about a broken report is still worth having.
            Services.Log.Error(ex, "Making a report failed");
            summary = "The summary couldn't be made: " + ex.Message;
            full = Report.Full(Privacy.Clean(summary));
        }
    }
}
