using System.Text.Json;

namespace ModSettings;

/// <summary>
/// Profile packs: any enabled mod may carry <c>modsettings-profiles/*.json</c> (each one mod's multipliers, a schema with <c>"mod"</c> naming its target)
/// and <c>modsettings-presets/*.json</c> (named sets of values). A profile shows only when its target mod is enabled and has no settings of its own;
/// two packs for one mod: the later pack in the load order wins.
/// </summary>
public static class Profiles
{
    public const string ProfileFolder = "modsettings-profiles", PresetFolder = "modsettings-presets";

    /// <summary>Where players' profile values are kept: outside the game and mod folders, so updates never reset them.</summary>
    public static string ValuesFolder { get; set; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Meitou", "ModSettings", "profiles");

    /// <summary>The profiles of the enabled mods (name, folder) in load order, for targets in the same list that have no schema of their own.</summary>
    public static List<ModPage> Load(IReadOnlyList<(string Name, string Folder)> mods, IReadOnlySet<string> haveOwnSettings, Action<string> log)
    {
        var enabled = mods.ToDictionary(m => m.Name, m => m.Folder, StringComparer.Ordinal);
        var chosen = new Dictionary<string, ModPage>(StringComparer.Ordinal);
        var order = mods.Select((m, i) => (m.Name, i)).ToDictionary(p => p.Name, p => p.i, StringComparer.Ordinal);
        foreach (var (pack, folder) in mods)
        {
            string dir = Path.Combine(folder, ProfileFolder);
            if (!Directory.Exists(dir)) continue;
            foreach (string file in Directory.EnumerateFiles(dir, "*.json").Order(StringComparer.Ordinal))
            {
                try
                {
                    string? target;
                    using (var doc = JsonDocument.Parse(File.ReadAllText(file), Catalog.Lenient)) target = Catalog.Text(doc.RootElement, "mod");
                    if (string.IsNullOrEmpty(target)) { log($"{pack}: {Path.GetFileName(file)} names no \"mod\"; skipped"); continue; }
                    if (!enabled.TryGetValue(target, out var targetFolder) || haveOwnSettings.Contains(target)) continue;
                    string modFile = Path.Combine(targetFolder, target + ".mod");
                    if (!File.Exists(modFile)) continue;
                    var page = ModPage.OpenProfile(target, pack, file, modFile, Path.Combine(ValuesFolder, SafeName(target) + ".json"), log);
                    chosen[target] = page;   // a later pack replaces an earlier one
                }
                catch (Exception e) { log($"{pack}: profile {Path.GetFileName(file)} not read ({e.Message})"); }
            }
        }
        return [.. chosen.Values.OrderBy(p => order.GetValueOrDefault(p.Name, int.MaxValue))];
    }

    public static string SafeName(string name) => string.Concat(name.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c));
}

/// <summary>A named set of values for several mods' settings, shipped by a pack (<c>modsettings-presets/*.json</c>).</summary>
public sealed record Preset(string Name, string Description, string Pack, IReadOnlyDictionary<string, IReadOnlyDictionary<string, JsonElement>> Values)
{
    public static List<Preset> Load(IReadOnlyList<(string Name, string Folder)> mods, Action<string> log)
    {
        var list = new List<Preset>();
        foreach (var (pack, folder) in mods)
        {
            string dir = Path.Combine(folder, Profiles.PresetFolder);
            if (!Directory.Exists(dir)) continue;
            foreach (string file in Directory.EnumerateFiles(dir, "*.json").Order(StringComparer.Ordinal))
            {
                try
                {
                    using var doc = JsonDocument.Parse(File.ReadAllText(file), Catalog.Lenient);
                    var root = doc.RootElement;
                    var values = new Dictionary<string, IReadOnlyDictionary<string, JsonElement>>(StringComparer.Ordinal);
                    if (Catalog.Prop(root, "values") is { ValueKind: JsonValueKind.Object } mv)
                        foreach (var mod in mv.EnumerateObject().Where(m => m.Value.ValueKind == JsonValueKind.Object))
                            values[mod.Name] = mod.Value.EnumerateObject().ToDictionary(p => p.Name, p => p.Value.Clone(), StringComparer.OrdinalIgnoreCase);
                    list.Add(new Preset(Catalog.Text(root, "name") ?? Path.GetFileNameWithoutExtension(file), Catalog.Text(root, "description") ?? "", pack, values));
                }
                catch (Exception e) { log($"{pack}: preset {Path.GetFileName(file)} not read ({e.Message})"); }
            }
        }
        return list;
    }

    /// <summary>The pages a preset entry names: one mod by name, or "*" for every profile.</summary>
    static IEnumerable<ModPage> Targets(Catalog catalog, string mod) =>
        mod == "*" ? catalog.Pages.Where(p => p.IsProfile) : catalog.Page(mod) is { } page ? [page] : [];

    static Setting? Find(ModPage page, string id) =>
        page.Settings.FirstOrDefault(s => s.Kind != Kind.Header && string.Equals(s.Id, id, StringComparison.OrdinalIgnoreCase));

    /// <summary>Whether every value the preset names is what the pages hold now.</summary>
    public bool IsCurrent(Catalog catalog) =>
        Values.All(m => Targets(catalog, m.Key).All(page => m.Value.All(v =>
            Find(page, v.Key) is not { } s || ModSettings.Values.Read(s, v.Value) is not { } want || ModSettings.Values.Same(page.Value(s), want is double d ? ModSettings.Values.Clamp(s, d) : want))));

    /// <summary>Sets the preset's values on the pages present ("*" first, then named mods); settings it does not name keep theirs. Returns how many changed.</summary>
    public int Apply(Catalog catalog)
    {
        int changed = 0;
        foreach (var (mod, values) in Values.OrderBy(m => m.Key == "*" ? 0 : 1))
            foreach (var page in Targets(catalog, mod))
                foreach (var (id, json) in values)
                    if (Find(page, id) is { } s && ModSettings.Values.Read(s, json) is { } v && page.Set(s, v)) changed++;
        return changed;
    }
}
