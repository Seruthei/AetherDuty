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
    private readonly PluginCalls calls;

    public Plugin(IDalamudPluginInterface pi)
    {
        this.pi = pi;
        pi.Create<Services>();
        RunLog.Open();
        RunLogs.Tidy(DateTime.Now);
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
            HelpMessage = "Open AetherDuty. '/aetherduty start' starts or resumes, '/aetherduty pause' pauses or resumes, '/aetherduty stop' stops right away, '/aetherduty finish' stops after the current run, '/aetherduty report' reports a problem, '/aetherduty help' lists the rest.",
        });
        Services.Commands.AddHandler(CmdShort, new CommandInfo(OnCommand) { ShowInHelp = false });
        // For other plugins that need the character between two runs.
        pi.GetIpcProvider<bool>("AetherDuty.IsRunning").RegisterFunc(() => session.Running && !session.Paused && !session.Testing);
        pi.GetIpcProvider<string, bool>("AetherDuty.Break").RegisterFunc(session.AskForBreak);
        pi.GetIpcProvider<object>("AetherDuty.EndBreak").RegisterAction(session.EndBreak);
        calls = new PluginCalls(pi, cfg, session, catalog);
        Services.Framework.Update += OnUpdate;
        pi.UiBuilder.Draw += world.Draw;
        pi.UiBuilder.Draw += windows.Draw;
        pi.UiBuilder.OpenMainUi += Open;
        pi.UiBuilder.OpenConfigUi += Open;
        AetherUI.Updates.Start(pi,"https://raw.githubusercontent.com/Seruthei/AetherDuty/main/repo.json", Services.Chat, Services.Notifications,
                      Services.Framework, Services.Log, "Finish your run first: updating reloads the plugin.");
    }

    private void Open() => main.IsOpen = true;

    private void OnUpdate(IFramework _)
    {
        Privacy.Tick();
        session.Tick();
        if (session.Running || main.IsOpen) session.Goals.Tick(counting: session.Running && !session.Testing && !session.OnBreak && !session.Receiving);
        recorder.Tick(session.Running);
        editor.Tick();
        updates.Tick(session.Running);
    }

    private void OnCommand(string _, string args)
    {
        args = args.Trim();
        if (args.StartsWith("profile ", StringComparison.OrdinalIgnoreCase))
        {
            var name = args[8..].Trim();
            if (session.Load(name) is { } why) Services.Chat.PrintError("[AetherDuty] " + why);
            else Services.Chat.Print($"[AetherDuty] Switched to \"{name}\"");
            return;
        }
        if (Cleanup.Chores.Find(args) is { } chore)
        {
            if (session.Do(chore) is { } why) Services.Chat.PrintError($"[AetherDuty] {chore.Name}: {why}");
            return;
        }
        switch (args.ToLowerInvariant())
        {
            case "start": session.Start(); break;
            case "pause": if (session.Paused) session.Resume(); else session.Hold(); break;
            case "resume": session.Resume(); break;
            case "stop": session.Stop(); break;
            case "report" or "bug" or "log": main.OpenReport(); break;
            case "finish": session.StopAfterRun = session.Running; break;
            case "": main.Toggle(); break;
            case "help":
                Services.Chat.Print("[AetherDuty] After /aed: start, pause, resume, stop, finish, report, or profile and its name");
                Services.Chat.Print("[AetherDuty] To do one thing now: " + string.Join(", ", System.Linq.Enumerable.Select(Cleanup.Chores.Tasks, c => c.Key)));
                Services.Chat.Print("[AetherDuty] To go somewhere: " + string.Join(", ", System.Linq.Enumerable.Select(Cleanup.Chores.Trips, c => c.Key)));
                break;
            default: Services.Chat.PrintError("[AetherDuty] There's no such command. Type /aed help to see them all"); break;
        }
    }

    public void Dispose()
    {
        calls.Dispose();
        pi.GetIpcProvider<bool>("AetherDuty.IsRunning").UnregisterFunc();
        pi.GetIpcProvider<string, bool>("AetherDuty.Break").UnregisterFunc();
        pi.GetIpcProvider<object>("AetherDuty.EndBreak").UnregisterAction();
        Services.Framework.Update -= OnUpdate;
        pi.UiBuilder.Draw -= world.Draw;
        pi.UiBuilder.Draw -= windows.Draw;
        pi.UiBuilder.OpenMainUi -= Open;
        pi.UiBuilder.OpenConfigUi -= Open;
        Services.Commands.RemoveHandler(Cmd);
        Services.Commands.RemoveHandler(CmdShort);
        windows.RemoveAllWindows();
        AetherUI.Updates.Stop();
        Fonts.Dispose();
        updates.Dispose();
        recorder.Dispose();
        editor.Close();                                                  // saves what's still waiting
        session.Dispose();
        StayPut.Dispose();
        Game.Notify.Dispose();
        ECommonsMain.Dispose();
        RunLogs.Close();
        RunLog.Close();
    }
}
