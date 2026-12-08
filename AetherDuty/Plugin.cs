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
    private readonly RouteEditor editor;
    private readonly RouteRecorder recorder;
    private readonly WorldRoute world;
    private readonly RouteUpdates updates;
    private readonly IDalamudPluginInterface pi;

    public Plugin(IDalamudPluginInterface pi)
    {
        this.pi = pi;
        pi.Create<Services>();
        RunLog.Open();
        RunLog.Add($"AetherDuty {GetType().Assembly.GetName().Version?.ToString(3)} loaded");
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
        editor = new RouteEditor(catalog);
        recorder = new RouteRecorder(editor);
        var routes = new RoutesPage(cfg, catalog, session, editor, recorder);
        world = new WorldRoute(cfg, session, editor, recorder, routes);
        updates = new RouteUpdates(catalog);
        main = new MainWindow(cfg, catalog, loot, session, routes, updates, recorder, new ReportPage(cfg, session, catalog));
        windows.AddWindow(main);
        windows.AddWindow(new Overlay(cfg, session, main, recorder));

        Services.Commands.AddHandler(Cmd, new CommandInfo(OnCommand)
        {
            HelpMessage = "Open AetherDuty. '/aetherduty start' starts or resumes, '/aetherduty pause' pauses or resumes, '/aetherduty stop' stops right away, '/aetherduty finish' stops after the current run, '/aetherduty report' reports a problem.",
        });
        Services.Commands.AddHandler(CmdShort, new CommandInfo(OnCommand) { ShowInHelp = false });
        Services.Framework.Update += OnUpdate;
        pi.UiBuilder.Draw += world.Draw;
        pi.UiBuilder.Draw += windows.Draw;
        pi.UiBuilder.OpenMainUi += Open;
        pi.UiBuilder.OpenConfigUi += Open;
    }

    private void Open() => main.IsOpen = true;

    private void OnUpdate(IFramework _)
    {
        Privacy.Tick();
        session.Tick();
        if (session.Running || main.IsOpen) session.Goals.Tick(counting: session.Running && !session.Testing);
        recorder.Tick(session.Running);
        editor.Tick();
        updates.Tick(session.Running);
    }

    private void OnCommand(string _, string args)
    {
        switch (args.Trim().ToLowerInvariant())
        {
            case "start": session.Start(); break;
            case "pause": if (session.Paused) session.Resume(); else session.Hold(); break;
            case "resume": session.Resume(); break;
            case "stop": session.Stop(); break;
            case "report" or "bug" or "log": main.OpenReport(); break;
            case "finish": session.StopAfterRun = session.Running; break;
            default: main.Toggle(); break;
        }
    }

    public void Dispose()
    {
        Services.Framework.Update -= OnUpdate;
        pi.UiBuilder.Draw -= world.Draw;
        pi.UiBuilder.Draw -= windows.Draw;
        pi.UiBuilder.OpenMainUi -= Open;
        pi.UiBuilder.OpenConfigUi -= Open;
        Services.Commands.RemoveHandler(Cmd);
        Services.Commands.RemoveHandler(CmdShort);
        windows.RemoveAllWindows();
        Fonts.Dispose();
        updates.Dispose();
        recorder.Dispose();
        editor.Close();                                                  // saves what's still waiting
        session.Dispose();
        ECommonsMain.Dispose();
        RunLog.Close();
    }
}
