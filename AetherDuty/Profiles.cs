using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using Newtonsoft.Json.Linq;

namespace AetherDuty;

/// <summary>
/// Saved sets of settings. The settings everything shares stay out of them: the keep list, so switching can never make
/// an item you kept unsafe, the route picked per duty, and how the windows look.
/// </summary>
public static class Profiles
{
    private static readonly HashSet<string> Shared =
    [
        nameof(Configuration.Version), nameof(Configuration.Profiles), nameof(Configuration.KeptItems), nameof(Configuration.Routes), nameof(Configuration.PathsFolder),
        nameof(Configuration.ModulesOff), nameof(Configuration.DrawEditedRoute), nameof(Configuration.DrawRunRoute), nameof(Configuration.Overlay), nameof(Configuration.RetainersOut), nameof(Configuration.NotifyWebhook), nameof(Configuration.NotifyUser),
    ];

    private static readonly List<PropertyInfo> Own = typeof(Configuration).GetProperties().Where(p => p.CanRead && p.CanWrite && !Shared.Contains(p.Name)).ToList();

    /// <summary>The current settings, as a profile holds them.</summary>
    public static string Pack(Configuration cfg)
    {
        var all = new JObject();
        foreach (var p in Own) all[p.Name] = p.GetValue(cfg) is { } v ? JToken.FromObject(v) : JValue.CreateNull();
        return all.ToString(Newtonsoft.Json.Formatting.None);
    }

    /// <summary>Changes the settings to a profile's. Ones it doesn't have yet, because they're newer, go to how they start out. False when it can't be read; nothing has changed then.</summary>
    public static bool Unpack(string json, Configuration cfg)
    {
        var values = new List<(PropertyInfo Property, object? Value)>();
        try
        {
            var all = JObject.Parse(json);
            var fresh = new Configuration();
            foreach (var p in Own)
                values.Add((p, all.TryGetValue(p.Name, out var t) && t.Type != JTokenType.Null ? t.ToObject(p.PropertyType) : p.GetValue(fresh)));
        }
        catch (Exception ex)
        {
            RunLog.Add(ex, "Reading a profile failed");
            return false;
        }
        // An item is safe while it has a goal, so it stays safe when the goal goes.
        foreach (var g in cfg.Goals) cfg.KeptItems.Add(g.ItemId);
        foreach (var (p, v) in values) p.SetValue(cfg, v);
        return true;
    }

    public static Profile? Find(Configuration cfg, string name) => cfg.Profiles.Find(p => p.Name.Equals(name.Trim(), StringComparison.OrdinalIgnoreCase));

    /// <summary>Saves the current settings under a name, replacing what was there.</summary>
    public static void Store(Configuration cfg, string name)
    {
        if (name.Trim().Length == 0) return;
        if (Find(cfg, name) is { } p) p.Json = Pack(cfg);
        else cfg.Profiles.Add(new Profile { Name = name.Trim(), Json = Pack(cfg) });
    }

    // ---------------- one setting, for other plugins ----------------

    private static PropertyInfo? Simple(string name) => Own.Find(p => p.Name == name && (p.PropertyType.IsEnum || p.PropertyType == typeof(bool) || p.PropertyType == typeof(int) || p.PropertyType == typeof(uint) || p.PropertyType == typeof(float) || p.PropertyType == typeof(string)));

    public static List<string> Names => Own.Select(p => p.Name).Where(n => Simple(n) != null).ToList();

    /// <summary>Empty when there's no such setting.</summary>
    public static string Get(Configuration cfg, string name) => Simple(name) is { } p ? Convert.ToString(p.GetValue(cfg), CultureInfo.InvariantCulture) ?? "" : "";

    /// <summary>False when there's no such setting or it can't have that value.</summary>
    public static bool Set(Configuration cfg, string name, string value)
    {
        if (Simple(name) is not { } p) return false;
        object v;
        if (p.PropertyType.IsEnum)
        {
            if (!Enum.TryParse(p.PropertyType, value, true, out var e) || !Enum.IsDefined(p.PropertyType, e!)) return false;
            v = e!;
        }
        else
        {
            try { v = Convert.ChangeType(value, p.PropertyType, CultureInfo.InvariantCulture); }
            catch (Exception ex) when (ex is FormatException or OverflowException or InvalidCastException) { return false; }
        }
        p.SetValue(cfg, v);
        // Only one of them can attack.
        if (v is true && name == nameof(Configuration.UseWrath)) cfg.UseRotationSolver = false;
        if (v is true && name == nameof(Configuration.UseRotationSolver)) cfg.UseWrath = false;
        return true;
    }
}
