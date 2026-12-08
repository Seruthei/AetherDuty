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
    private bool sent;

    public void Draw(float width)
    {
        // Follows the log, but not so often that you can't read it.
        if (madeAt == 0 || Environment.TickCount64 - madeAt > 5000) Make();

        Widgets.PageTitle("Report a problem", "Tell us what went wrong. The report adds what AetherDuty was doing, so it can be fixed.");
        Widgets.BeginCard(width, Theme.Accent);
        Widgets.CardTitle("What went wrong?", icon: FontAwesomeIcon.Bug);
        ImGui.InputTextMultiline("##what", ref description, 2000, new Vector2(Widgets.CardInnerWidth, Theme.Px(90)));
        Widgets.Faint("For example: it kept running into a wall after the second boss.");
        if (Widgets.Button("Copy report and open GitHub", ButtonKind.Primary, icon: FontAwesomeIcon.ExternalLinkAlt))
        {
            Make();
            ImGui.SetClipboardText(Report.Folded(full, description));
            Dalamud.Utility.Util.OpenLink(Report.Link(description, summary, session.Status));
            sent = true;
        }
        Widgets.Tip("Opens your browser. Nothing is posted until you press Create there.");
        ImGui.SameLine();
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
        Widgets.Tip("For sending it some other way, for example without a GitHub account.");
        if (sent) Widgets.Colored("The report is copied. On the GitHub page, click under \"Full report\", press Ctrl+V, then Create. You need a free GitHub account.", Theme.Good, wrap: true);
        Widgets.EndCard();

        Widgets.BeginCard(width);
        Widgets.CardTitle("What's in it", icon: FontAwesomeIcon.ShieldAlt);
        Widgets.Muted("GitHub posts are public. Your character's name, your Windows user name and what you typed into settings are left out. This is everything that's copied, besides what you write above:");
        ImGui.InputTextMultiline("##report", ref full, full.Length + 1, new Vector2(Widgets.CardInnerWidth, Theme.Px(300)), ImGuiInputTextFlags.ReadOnly);
        Widgets.EndCard();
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
