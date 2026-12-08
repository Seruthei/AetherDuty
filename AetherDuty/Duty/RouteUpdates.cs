using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace AetherDuty.Duty;

/// <summary>
/// Gets routes that changed on GitHub since this version came out. Only when asked to, and only from AetherDuty's own page.
/// They're kept per version: the next update brings its own routes, and older downloads must not replace those.
/// </summary>
public sealed class RouteUpdates(Catalog catalog) : IDisposable
{
    private const string Repo = "Seruthei/AetherDuty", InRepo = "AetherDuty/Routes/";
    private const int MaxFiles = 1000, MaxSize = 1_000_000;

    private readonly CancellationTokenSource cts = new();
    private bool load;

    public bool Busy { get; private set; }

    private static string Root => Path.Combine(Services.PluginInterface.GetPluginConfigDirectory(), "RouteUpdates");
    public static string Folder => Path.Combine(Root, typeof(RouteUpdates).Assembly.GetName().Version?.ToString() ?? "0");
    public static int Count => Directory.Exists(Folder) ? Directory.GetFiles(Folder, "*.json").Length : 0;

    /// <summary>New routes are taken in between runs, never during one.</summary>
    public void Tick(bool running)
    {
        if (!load || running) return;
        load = false;
        catalog.Load();
    }

    public void Remove()
    {
        try { if (Directory.Exists(Root)) Directory.Delete(Root, true); }
        catch (Exception ex) { RunLog.Add(ex, "Removing downloaded routes failed"); }
        load = true;
    }

    /// <param name="done">Told how it went, on the game's thread.</param>
    public void Check(Action<string, bool> done)
    {
        if (Busy) return;
        Busy = true;
        var (shipped, folder) = (PathFile.DefaultFolder, Folder);
        _ = Task.Run(async () =>
        {
            string text;
            bool ok = false;
            int n = 0;
            try
            {
                n = await Download(shipped, folder, cts.Token);
                (text, ok) = (n == 0 ? "You already have the newest routes" : $"{n} route{(n == 1 ? "" : "s")} updated", true);
            }
            catch (OperationCanceledException) when (cts.IsCancellationRequested) { return; }
            catch (Exception ex)
            {
                RunLog.Add(ex, "Getting routes failed");
                text = "Couldn't get routes from GitHub. The log says why";
            }
            await Services.Framework.RunOnFrameworkThread(() =>
            {
                Busy = false;
                if (n > 0) load = true;
                if (ok) RunLog.Add(text);
                done(text, ok);
            });
        });
    }

    private static async Task<int> Download(string shipped, string folder, CancellationToken ct)
    {
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(30), MaxResponseContentBufferSize = 20_000_000 };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("AetherDuty");      // GitHub refuses requests without one
        // One commit for everything, so a push in the middle can't mix two versions.
        using var ask = new HttpRequestMessage(HttpMethod.Get, $"https://api.github.com/repos/{Repo}/commits/main");
        ask.Headers.Accept.ParseAdd("application/vnd.github.sha");
        using var answer = await http.SendAsync(ask, ct);
        answer.EnsureSuccessStatusCode();
        var commit = (await answer.Content.ReadAsStringAsync(ct)).Trim();
        if (commit.Length != 40 || !commit.All(char.IsAsciiHexDigit)) throw new InvalidDataException("GitHub didn't say which version is the newest");

        var changed = Changed(await http.GetStringAsync($"https://api.github.com/repos/{Repo}/git/trees/{commit}?recursive=1", ct), shipped, folder);
        var files = new List<(string Name, byte[] Data)>();
        foreach (var (name, sha) in changed)
        {
            var data = await http.GetByteArrayAsync($"https://raw.githubusercontent.com/{Repo}/{commit}/{InRepo}{Uri.EscapeDataString(name)}", ct);
            if (data.Length > MaxSize || Sha(data) != sha) throw new InvalidDataException($"{name} didn't arrive in one piece");
            files.Add((name, data));
        }

        int n = 0;
        Directory.CreateDirectory(folder);
        foreach (var (name, data) in files)
        {
            var path = Path.Combine(folder, name);
            await File.WriteAllBytesAsync(path + ".tmp", data, ct);
            // A route made for a newer AetherDuty doesn't replace one that works.
            if (PathFile.Load(path + ".tmp", false, name) is not { Missing.Count: 0 }) { File.Delete(path + ".tmp"); continue; }
            File.Move(path + ".tmp", path, true);
            n++;
        }
        return n;
    }

    /// <summary>Routes in GitHub's list of files that differ from the ones here.</summary>
    internal static List<(string Name, string Sha)> Changed(string tree, string shipped, string folder)
    {
        using var doc = JsonDocument.Parse(tree);
        if (doc.RootElement.GetProperty("truncated").GetBoolean()) throw new InvalidDataException("GitHub's list of files is incomplete");
        var res = new List<(string, string)>();
        foreach (var f in doc.RootElement.GetProperty("tree").EnumerateArray())
        {
            var path = f.GetProperty("path").GetString() ?? "";
            if (f.GetProperty("type").GetString() != "blob" || !path.StartsWith(InRepo)) continue;
            var name = path[InRepo.Length..];
            if (!name.EndsWith(".json") || name[0] != '(' || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0) continue;
            var sha = f.GetProperty("sha").GetString() ?? "";
            var here = Path.Combine(folder, name);
            if (!File.Exists(here)) here = Path.Combine(shipped, name);
            if (!File.Exists(here) || !Same(File.ReadAllBytes(here), sha)) res.Add((name, sha));
        }
        return res.Count <= MaxFiles ? res : throw new InvalidDataException("Too many routes");
    }

    /// <summary>Git may have changed the line ends, which makes no difference to a route.</summary>
    private static bool Same(byte[] data, string sha) => Sha(data) == sha || Sha(data.Where((b, i) => b != '\r' || i + 1 >= data.Length || data[i + 1] != '\n').ToArray()) == sha;

    /// <summary>What Git calls a file with this content.</summary>
    internal static string Sha(byte[] data) => Convert.ToHexStringLower(SHA1.HashData([.. System.Text.Encoding.ASCII.GetBytes($"blob {data.Length}\0"), .. data]));

    public void Dispose() => cts.Cancel();
}
