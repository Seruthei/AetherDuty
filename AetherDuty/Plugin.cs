using System;
using AetherDuty.Duty;
using AetherDuty.Loot;
using AetherDuty.Windows;
using Dalamud.Game.Command;
using Dalamud.Interface.Windowing;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;
using ECommons;

namespace AetherDuty;

public sealed class Plugin : IDalamudPlugin
{
    private const string Cmd = "/aetherduty", CmdShort = "/aed";

    private readonly Session session;
    private readonly WindowSystem windows = new("AetherDuty");
    private readonly MainWindow main;
    private readonly IDalamudPluginInterface pi;

    public Plugin(IDalamudPluginInterface pi)
    {
        this.pi = pi;
        pi.Create<Services>();
        ECommonsMain.Init(pi, this);
        Fonts.Init(pi);

        var cfg = pi.GetPluginConfig() as Configuration ?? new Configuration();
        var loot = new LootTables();
        var catalog = new Catalog(cfg);
        catalog.Load();
        if (Game.Ipc.BossModInstalled) Presets.Install(cfg);
        var history = new History();
        history.Load();
        session = new Session(cfg, catalog, loot, history);
        main = new MainWindow(cfg, catalog, loot, session);
        windows.AddWindow(main);
        windows.AddWindow(new Overlay(cfg, session, main));

        Services.Commands.AddHandler(Cmd, new CommandInfo(OnCommand)
        {
            HelpMessage = "Open AetherDuty. '/aetherduty start' starts or resumes, '/aetherduty pause' pauses or resumes, '/aetherduty stop' stops right away, '/aetherduty finish' stops after the current run.",
        });
        Services.Commands.AddHandler(CmdShort, new CommandInfo(OnCommand) { ShowInHelp = false });
        Services.Framework.Update += OnUpdate;
        pi.UiBuilder.Draw += windows.Draw;
        pi.UiBuilder.OpenMainUi += Open;
        pi.UiBuilder.OpenConfigUi += Open;
    }

    private void Open() => main.IsOpen = true;

    private void OnUpdate(IFramework _)
    {
        if (session.Running || main.IsOpen) session.Goals.Tick(counting: session.Running);
    }

    private void OnCommand(string _, string args)
    {
        switch (args.Trim().ToLowerInvariant())
        {
            case "start": session.Start(); break;
            case "pause": if (session.Paused) session.Resume(); else session.Hold(); break;
            case "resume": session.Resume(); break;
            case "stop": session.Stop(); break;
            case "finish": session.StopAfterRun = session.Running; break;
            default: main.Toggle(); break;
        }
    }

    public void Dispose()
    {
        Services.Framework.Update -= OnUpdate;
        pi.UiBuilder.Draw -= windows.Draw;
        pi.UiBuilder.OpenMainUi -= Open;
        pi.UiBuilder.OpenConfigUi -= Open;
        Services.Commands.RemoveHandler(Cmd);
        Services.Commands.RemoveHandler(CmdShort);
        windows.RemoveAllWindows();
        Fonts.Dispose();
        session.Dispose();
        ECommonsMain.Dispose();
    }
}
