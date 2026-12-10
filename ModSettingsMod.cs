using Meitou.Content;
using Meitou.Modding;
using Meitou.Simulation;

namespace ModSettings;

/// <summary>
/// Mod Settings: one in-game window for every mod's settings. A mod takes part by shipping a settings.schema.json beside its settings file; the window
/// writes the file as you change values and hands the values in effect to the running mod (see for-mod-authors/README.md).
/// </summary>
public sealed class ModSettingsMod : IMod
{
    internal static ModContext? Context;
    internal static Catalog Settings = new([]);

    public void Initialize(ModContext c)
    {
        Context = c;
        var mods = EnabledMods(c, out var install);
        var ownPages = Catalog.Load(mods, c.LogError).Pages;
        // Profiles from packs for data mods (their multipliers become this mod's data patch), and presets.
        var profiles = Profiles.Load(mods, ownPages.Select(p => p.Name).ToHashSet(StringComparer.Ordinal), c.LogError);
        Settings = new Catalog([.. ownPages, .. profiles]);
        Settings.Presets.AddRange(Preset.Load(mods, c.LogError));
        foreach (var p in Settings.Pages)
            foreach (string problem in p.Problems) c.LogError($"{p.Name}: {problem}");
        var folders = mods.ToDictionary(m => m.Name + ".mod", m => m.Folder, StringComparer.Ordinal);
        PatchBuilder.FileOf = file =>
            install is not null && Meitou.Data.LoadOrder.BaseFiles.Contains(file) ? Path.Combine(install.DataDirectory, file)
            : folders.TryGetValue(file, out var folder) ? Path.Combine(folder, file) : null;
        string? ownData = Directory.EnumerateFiles(c.Folder, "*.mod").FirstOrDefault();
        if (ownData is null) c.LogError("this mod's .mod file is missing; profile settings cannot be saved");
        else
        {
            // Checked once a moment after start (a profiled mod may have been updated), then a moment after each change.
            Settings.Patch = new PatchKeeper(profiles, ownData, c.Data, c.Log, c.LogError);
            Settings.Patch.Request(3000);
        }
        var own = Settings.Pages.FirstOrDefault(p => SameFolder(p.Folder, c.Folder));
        // The Mods tab in Esc > Settings; the MODS button and its window stay as the way in when the game's screen is not as expected.
        SettingsTab.Install(c.Harmony, Settings, c.Log, c.LogError);
        c.AddUi(new SettingsWindow(Settings, () => own));
        // Made for every new game and load: settings marked "load" take their new values then.
        c.AddSystem("world watch", _ => { Settings.WorldBuilt(); return new WorldWatch(); }, SystemAnchor.End);
        c.AddDebugCommand("Mod settings: open or close the window", _ =>
        {
            WindowState.Open = !WindowState.Open;
            return WindowState.Open ? $"Mod settings: window open ({Settings.Pages.Count} mod(s))" : "Mod settings: window closed";
        });
        c.Log($"ready: {ownPages.Count} mod(s) with their own settings ({string.Join(", ", ownPages.Select(p => p.Name))}), {profiles.Count} data mod profile(s) from "
            + $"{profiles.Select(p => p.Pack).Distinct().Count()} pack(s), {Settings.Presets.Count} preset(s); {mods.Count} mods enabled");
    }

    /// <summary>The enabled mods (name, folder) in load order, found as the game finds them (local mods and Workshop items).</summary>
    static List<(string Name, string Folder)> EnabledMods(ModContext c, out GameInstall? install)
    {
        var list = new List<(string Name, string Folder)>();
        install = null;
        try
        {
            string root = Path.GetFullPath(Path.Combine(c.Folder, "..", ".."));   // mods/<this mod> sits two levels below the game folder
            if (GameInstall.IsValid(root)) install = GameInstall.Open(root);
            install ??= GameInstall.Locate();
            if (install is null) c.LogError("game folder not found; only this mod's own settings are shown");
            else
            {
                var found = ModList.FindMods(install);
                foreach (string name in ModList.ReadEnabled(install))
                    if (found.TryGetValue(name, out var path) && Path.GetDirectoryName(path) is { } folder) list.Add((name, folder));
            }
        }
        catch (Exception e) { c.LogError($"mod list not read ({e.Message}); only this mod's own settings are shown"); }
        if (!list.Any(m => SameFolder(m.Folder, c.Folder))) list.Add((c.Name, c.Folder));
        return list;
    }

    static bool SameFolder(string a, string b) =>
        string.Equals(Path.GetFullPath(a).TrimEnd('\\', '/'), Path.GetFullPath(b).TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase);
}

/// <summary>Does nothing each tick; it exists so the mod hears when a world is built.</summary>
sealed class WorldWatch : ITickSystem { }
