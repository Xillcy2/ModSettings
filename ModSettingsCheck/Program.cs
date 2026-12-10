using System.Collections;
using System.Reflection;
using System.Runtime.CompilerServices;
using HarmonyLib;
using ModSettings;

// The game this was built against: its DLLs are copied beside this program (MeitouGamePrivate), so the members found are that game's.
var client = Assembly.LoadFrom(Path.Combine(AppContext.BaseDirectory, "MeitouClient.dll"));
Console.WriteLine($"game: {client.GetName().Version} ({client.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion}), mod build {typeof(SettingsTab).Assembly.GetName().Name}");

int failed = 0;
void Check(bool ok, string what) { Console.WriteLine((ok ? "PASS " : "FAIL ") + what); if (!ok) failed++; }

// A mod with one setting of each kind, in a folder of its own.
string folder = Path.Combine(Path.GetTempPath(), "ModSettingsCheck", Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(folder);
File.WriteAllText(Path.Combine(folder, ModPage.SchemaFile), """
{
  "title": "Check mod", "file": "CheckMod.settings.json",
  "settings": [
    { "type": "header", "label": "A section" },
    { "id": "on", "label": "A switch", "type": "toggle", "default": false, "applies": "live" },
    { "id": "much", "label": "A number", "type": "number", "min": 0, "max": 10, "step": 0.5, "default": 2.5, "applies": "live" },
    { "id": "which", "label": "A choice", "type": "choice", "default": "b", "options": [ { "value": "a", "label": "A" }, { "value": "b", "label": "B" } ] },
    { "id": "some", "label": "Some", "type": "multi", "default": ["x"], "options": [ { "value": "x", "label": "X" }, { "value": "y", "label": "Y" } ] }
  ]
}
""");
var errors = new List<string>();
var catalog = Catalog.Load([("CheckMod", folder)], errors.Add);
Check(catalog.Pages.Count == 1 && errors.Count == 0, $"the check mod's page ({string.Join("; ", errors)})");

// The data patch is written through whichever FcsWriter.Write form the game has (0.21.0 dropped its 'lossless' parameter).
try
{
    var patch = new Meitou.Data.Fcs.FcsFile { FileType = Meitou.Data.Fcs.FcsFileType.V16, Author = "Mod Settings", Description = "check", NextId = 1 };
    byte[] bytes = PatchBuilder.Bytes(patch);
    Check(bytes.Length > 8 && BitConverter.ToInt32(bytes, 0) == (int)Meitou.Data.Fcs.FcsFileType.V16, $"the data patch file is written ({bytes.Length} bytes)");
}
catch (Exception e) { Check(false, $"the data patch file is written: {e.GetBaseException().GetType().Name}: {e.GetBaseException().Message}"); }

var harmony = new Harmony("modsettings.check");
try
{
    var logged = new List<string>();
    bool on = SettingsTab.Install(harmony, catalog, logged.Add, errors.Add);
    foreach (string line in logged.Concat(errors)) Console.WriteLine("  " + line);
    Check(on && SettingsTab.Active, "the tab is installed");
    Console.WriteLine($"  tabs: {string.Join(", ", SettingsTab.Pages())} (ours at {SettingsTab.Tab})");
    Console.WriteLine($"  patched methods: {string.Join(", ", harmony.GetPatchedMethods().Select(m => $"{m.DeclaringType?.Name}.{m.Name}"))}");
    if (!on) return Done();

    // A Settings menu (no constructor run: the rows read only the page and the open groups) showing our tab.
    var menuType = AccessTools.TypeByName("Meitou.Game.SettingsMenu");
    object menu = RuntimeHelpers.GetUninitializedObject(menuType);
    var page = AccessTools.Field(menuType, "Page") ?? AccessTools.Field(menuType, "page");
    page.SetValue(menu, SettingsTab.Tab);
    if (AccessTools.Field(menuType, "openGroups") is { } groups) groups.SetValue(menu, new HashSet<string>());   // up to 0.17.1: the menu's own
    var rows = ((IEnumerable)AccessTools.Method(menuType, "Entries").Invoke(menu, null)!).Cast<object>().ToList();
    string Label(object row) => (string)row.GetType().GetProperty("Label")!.GetValue(row)!;
    object? Part(object row, string name) => row.GetType().GetProperty(name)!.GetValue(row);
    Console.WriteLine($"  rows: {string.Join(" | ", rows.Select(Label))}");
    Check(rows.Count == 7, $"the game's Entries() gives our rows on our tab ({rows.Count}: group, header, switch, number, choice, 2 options)");
    var number = rows.FirstOrDefault(r => Label(r) == "A number");
    var slider = number is null ? null : Part(number, "Slider");
    Check(slider is not null && (float)slider.GetType().GetProperty("Max")!.GetValue(slider)! == 10
        && ((Func<float>)slider.GetType().GetProperty("Get")!.GetValue(slider)!)() == 2.5f
        && (float?)slider.GetType().GetProperty("Faithful")!.GetValue(slider) == 2.5f, "the number's slider (range, value, default mark)");
    var toggleRow = rows.FirstOrDefault(r => Label(r) == "A switch");
    var toggle = toggleRow is null ? null : Part(toggleRow, "Toggle");
    if (toggle is not null)
    {
        ((Action<bool>)toggle.GetType().GetProperty("Set")!.GetValue(toggle)!)(true);
        Check(((Func<bool>)toggle.GetType().GetProperty("Get")!.GetValue(toggle)!)() && catalog.Pages[0].Value(catalog.Pages[0].Settings[1]) is true,
            "the switch changes the setting");
    }
    else Check(false, "the switch row");
    Check(rows.FirstOrDefault(r => Label(r) == "A choice") is { } c && Part(c, "Choice") is not null, "the choice row");
    Check(rows.Count(r => Label(r).StartsWith("Some: ") && Part(r, "Toggle") is not null) == 2, "the multi choice's option rows");

    // Another reader of the tab list sees ours (it would throw on the original list: our tab's index is past its end).
    if (AccessTools.PropertyGetter(menuType, "PageName") is { } name)
        Check(Equals(name.Invoke(menu, null), SettingsTab.Pages()[SettingsTab.Tab].ToLowerInvariant()), $"the page name reads our tab ({name.Invoke(menu, null)})");

    // Another tab: the game's own rows (the transpiled Entries leaves them), on a menu with nothing in it (only how the call goes is checked).
    page.SetValue(menu, 2);
    try { AccessTools.Method(menuType, "Entries").Invoke(menu, null); Console.WriteLine("  the game's Interface tab ran"); }
    catch (TargetInvocationException e) when (e.InnerException is NullReferenceException) { Console.WriteLine("  the game's Interface tab ran into the empty menu (expected offline)"); }
}
finally
{
    harmony.UnpatchAll("modsettings.check");
    try { Directory.Delete(folder, true); } catch (IOException) { }
}
return Done();

int Done()
{
    Console.WriteLine(failed == 0 ? "ALL PASS" : $"{failed} FAILED");
    return failed == 0 ? 0 : 1;
}
