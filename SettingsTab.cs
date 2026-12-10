using System.Collections;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using HarmonyLib;
#if MEITOU_MODERN
using Meitou.Game.Rendering.Frame;
#else
using Meitou.Rendering;
#endif

namespace ModSettings;

/// <summary>
/// A "Mods" tab in the game's own Settings screen (Esc, Settings), after Gameplay and Fixes, drawn by the screen itself: each mod a group that opens
/// and closes like the Graphics features, its settings as the screen's own Off | On switches, sliders and lists, a changed value in brass with a Reset link.
/// The screen is the game's internal SettingsMenu, so the patch checks every piece it needs first and does nothing (the MODS button stays) when one is missing.
/// </summary>
static class SettingsTab
{
    const string TabName = "Mod settings";
    static Type? menu;
    static FieldInfo? pagesField, pageField, openGroupsField;
#if MEITOU_MODERN
    /// <summary>From 0.17.2 the open groups are kept by the menu's FeatureGrouping part (SettingsMenu.Grouping, made when first read).</summary>
    static PropertyInfo? groupingProperty;
#endif
    static ConstructorInfo? entryCtor, choiceCtor, sliderCtor, toggleCtor;
    static Type? entryList;
    static string[] pages = [];
    static int tab;
    static Catalog catalog = new([]);
    static readonly ConditionalWeakTable<object, object> opened = new();

    /// <summary>True once the tab is in the Settings screen.</summary>
    internal static bool Active { get; private set; }

    internal static bool Install(Harmony harmony, Catalog settings, Action<string> log, Action<string> error)
    {
        catalog = settings;
        try
        {
            menu = AccessTools.TypeByName("Meitou.Game.SettingsMenu");
            pagesField = menu is null ? null : AccessTools.Field(menu, "Pages");
#if MEITOU_MODERN
            // 0.17.2-nightly.20261109 on: the page is the menu's internal Page, the open groups SettingsMenu.Grouping.OpenGroups.
            pageField = menu is null ? null : AccessTools.Field(menu, "Page");
            groupingProperty = menu is null ? null : AccessTools.Property(menu, "Grouping");
            openGroupsField = groupingProperty is null ? null : AccessTools.Field(groupingProperty.PropertyType, "OpenGroups");
#else
            pageField = menu is null ? null : AccessTools.Field(menu, "page");
            openGroupsField = menu is null ? null : AccessTools.Field(menu, "openGroups");
#endif
            var entry = menu is null ? null : AccessTools.Inner(menu, "Entry");
            var choice = menu is null ? null : AccessTools.Inner(menu, "Choice");
            var entries = menu is null ? null : AccessTools.Method(menu, "Entries");
            entryCtor = entry?.GetConstructors(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic).OrderByDescending(c => c.GetParameters().Length).FirstOrDefault();
            choiceCtor = choice?.GetConstructors(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic).OrderByDescending(c => c.GetParameters().Length).FirstOrDefault();
            // The screen's slider and switch records, made by their parameters' names: the slider's took a new parameter (Step) in the 0.16.1 nightlies,
            // and a mod compiled against one list fails on the other.
            sliderCtor = typeof(Slider).GetConstructors().OrderByDescending(c => c.GetParameters().Length).FirstOrDefault();
            toggleCtor = typeof(Toggle).GetConstructors().OrderByDescending(c => c.GetParameters().Length).FirstOrDefault();
            var missing = new (string, object?)[]
            {
                ("SettingsMenu", menu), ("Pages", pagesField), ("page", pageField), ("openGroups", openGroupsField), ("Entry", entryCtor), ("Choice", choiceCtor), ("Entries", entries),
            }.Where(p => p.Item2 is null).Select(p => p.Item1).ToList();
            if (missing.Count == 0 && !EntryFits(entryCtor!)) missing.Add("Entry's fields");
            if (missing.Count == 0 && !Fits(sliderCtor, "Label", "Min", "Max", "Get", "Set", "Format", "Text", "Faithful")) missing.Add("Slider's fields");
            if (missing.Count == 0 && !Fits(toggleCtor, "Label", "Get", "Set")) missing.Add("Toggle's fields");
            if (missing.Count == 0 && !entries!.ReturnType.IsGenericType) missing.Add("Entries' result");
            if (missing.Count > 0) { error($"Settings screen not as expected ({string.Join(", ", missing)} not found); the Mods tab is off, using the MODS button"); return false; }

            entryList = entries!.ReturnType;
            // One of each kind of row made now, so a record whose parameters changed type switches the tab off here, not the Settings screen later.
            Entry("check", slider: NewSlider("check", 0, 1, () => 0, _ => { }, "0", _ => "", 0), toggle: NewToggle("check", () => false, _ => { }),
                choice: Choice(() => [], () => 0, _ => { }), reset: () => { });
            string[] original = (string[])pagesField!.GetValue(null)!;
            tab = original.Length;
            // A game with its own Mod settings page (code mods' registered settings) keeps it; this tab then carries the data mod profiles under another name.
            pages = [.. original, original.Contains(TabName) ? "Data mod settings" : TabName];

            // Every method that reads the tab list (the drawing of the tabs and the title, Entries' section) reads ours instead.
            var readers = Methods(menu!).Where(ReadsPages).ToList();
#if MEITOU_MODERN
            // From 0.17.2 Entries reads it only in a lambda (a method of its own, among the readers); its first line is ours all the same.
            bool expected = readers.Count >= 2;
#else
            bool expected = readers.Contains(entries) && readers.Count >= 2;
#endif
            if (!expected) { error($"Settings screen not as expected (tab list read in {readers.Count} place(s)); the Mods tab is off, using the MODS button"); return false; }
            foreach (var m in readers.Where(m => m != entries))
                harmony.Patch(m, transpiler: new HarmonyMethod(typeof(SettingsTab), nameof(SwapPages)));
            harmony.Patch(entries, transpiler: new HarmonyMethod(typeof(SettingsTab), nameof(EntriesFirst)));
            Active = true;
            log($"Mods tab added to Settings after {original[^1]} ({readers.Count} methods read the tab list)");
            return true;
        }
        catch (Exception e)
        {
            error($"Mods tab not added ({e.GetBaseException().Message}); using the MODS button");
            try { harmony.UnpatchAll(harmony.Id); } catch { }
            return false;
        }
    }

    /// <summary>The fields the rows use are all there by name.</summary>
    static bool EntryFits(ConstructorInfo ctor) => Fits(ctor, "Label", "Hint", "Slider", "Toggle", "Choice", "Changed", "Warn", "Raw", "Depth", "Open", "GroupId", "Reset");

    static bool Fits(ConstructorInfo? ctor, params string[] wanted)
    {
        if (ctor is null) return false;
        var names = ctor.GetParameters().Select(p => p.Name).ToHashSet();
        return wanted.All(names.Contains);
    }

    /// <summary>A record made by its parameters' names: those given, the rest at their defaults.</summary>
    static object Make(ConstructorInfo ctor, Dictionary<string, object?> args) =>
        ctor.Invoke(ctor.GetParameters().Select(p => args.TryGetValue(p.Name!, out var v) ? v : p.HasDefaultValue ? p.DefaultValue : null).ToArray());

    static Slider NewSlider(string label, float min, float max, Func<float> get, Action<float> set, string format, Func<float, string> text, float faithful) =>
        (Slider)Make(sliderCtor!, new()
        {
            ["Label"] = label, ["Min"] = min, ["Max"] = max, ["Get"] = get, ["Set"] = set, ["Format"] = format, ["Text"] = text, ["Faithful"] = faithful,
        });

    static Toggle NewToggle(string label, Func<bool> get, Action<bool> set) => (Toggle)Make(toggleCtor!, new() { ["Label"] = label, ["Get"] = get, ["Set"] = set });

    static IEnumerable<MethodBase> Methods(Type type)
    {
        const BindingFlags all = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;
        foreach (var m in type.GetMethods(all).Where(m => !m.IsAbstract && !m.ContainsGenericParameters)) yield return m;
        foreach (var nested in type.GetNestedTypes(BindingFlags.Public | BindingFlags.NonPublic))
            foreach (var m in Methods(nested)) yield return m;
    }

    static bool ReadsPages(MethodBase m)
    {
        try { return PatchProcessor.GetOriginalInstructions(m).Any(i => i.opcode == OpCodes.Ldsfld && Equals(i.operand, pagesField)); }
        catch { return false; }
    }

    public static string[] Pages() => pages;

    static IEnumerable<CodeInstruction> SwapPages(IEnumerable<CodeInstruction> code)
    {
        var ours = AccessTools.Method(typeof(SettingsTab), nameof(Pages));
        foreach (var i in code)
        {
            if (i.opcode == OpCodes.Ldsfld && Equals(i.operand, pagesField)) { i.opcode = OpCodes.Call; i.operand = ours; }
            yield return i;
        }
    }

    /// <summary>Entries: on our tab, our rows; otherwise the game's, reading the longer tab list.</summary>
    static IEnumerable<CodeInstruction> EntriesFirst(IEnumerable<CodeInstruction> code, ILGenerator il)
    {
        var rest = il.DefineLabel();
        yield return new CodeInstruction(OpCodes.Ldarg_0);
        yield return new CodeInstruction(OpCodes.Call, AccessTools.Method(typeof(SettingsTab), nameof(IsOurs)));
        yield return new CodeInstruction(OpCodes.Brfalse, rest);
        yield return new CodeInstruction(OpCodes.Ldarg_0);
        yield return new CodeInstruction(OpCodes.Call, AccessTools.Method(typeof(SettingsTab), nameof(Rows)));
        yield return new CodeInstruction(OpCodes.Castclass, entryList);
        yield return new CodeInstruction(OpCodes.Ret);
        bool first = true;
        foreach (var i in SwapPages(code))
        {
            if (first) { i.labels.Add(rest); first = false; }
            yield return i;
        }
    }

    public static bool IsOurs(object menu) => pageField!.GetValue(menu) is int p && p == tab;

    /// <summary>The tab's index among the Settings screen's pages (the offline check opens it).</summary>
    internal static int Tab => tab;

    /// <summary>The menu's open groups: its own set up to 0.17.1, its Grouping part's from 0.17.2.</summary>
    static HashSet<string> OpenGroups(object menuObject) =>
#if MEITOU_MODERN
        (HashSet<string>)openGroupsField!.GetValue(groupingProperty!.GetValue(menuObject))!;
#else
        (HashSet<string>)openGroupsField!.GetValue(menuObject)!;
#endif

    // ---- the rows ----

    static object Entry(string label, string hint = "", object? slider = null, object? toggle = null, object? choice = null, bool changed = false, bool warn = false,
        string? raw = null, int depth = 0, bool? open = null, string? group = null, Action? reset = null)
    {
        var args = new Dictionary<string, object?>
        {
            ["Label"] = label, ["Hint"] = hint, ["Slider"] = slider, ["Toggle"] = toggle, ["Choice"] = choice, ["Changed"] = changed, ["Warn"] = warn,
            ["Raw"] = raw, ["Depth"] = depth, ["Open"] = open, ["GroupId"] = group, ["Reset"] = reset,
        };
        return Make(entryCtor!, args);
    }

    static object Choice(Func<IReadOnlyList<string>> options, Func<int> current, Action<int> choose) => choiceCtor!.Invoke([options, current, choose]);

    public static object Rows(object menuObject)
    {
        var rows = (IList)Activator.CreateInstance(entryList!)!;
        var open = OpenGroups(menuObject);
        if (!opened.TryGetValue(menuObject, out _))
        {
            // The first time the tab is shown in this menu, the presets and the mods' own settings start open; the (many) data mod profiles closed.
            opened.Add(menuObject, new object());
            open.Add(PresetsGroup);
            foreach (var p in catalog.Pages.Where(p => !p.IsProfile)) open.Add(GroupId(p));
        }
        if (catalog.Pages.Count == 0)
        {
            rows.Add(Entry("No mods with settings", "An enabled mod shows here when its folder has a settings.schema.json, or a pack has a profile for it."));
            return rows;
        }
        if (catalog.Presets.Count > 0)
        {
            bool presetsOpen = open.Contains(PresetsGroup);
            rows.Add(Entry("Presets", "Sets of values for many mods at once, from the packs you have.", raw: PresetsGroup, open: presetsOpen, group: PresetsGroup));
            if (presetsOpen)
            {
                var names = new List<string> { "Your own values" };
                names.AddRange(catalog.Presets.Select(p => p.Name));
                var choice = Choice(() => names, () => catalog.Presets.FindIndex(p => p.IsCurrent(catalog)) + 1, i =>
                {
                    if (i > 0 && i <= catalog.Presets.Count) catalog.Presets[i - 1].Apply(catalog);
                });
                string hint = string.Join(" ", catalog.Presets.Where(p => p.Description.Length > 0).Select(p => $"{p.Name}: {p.Description}"));
                rows.Add(Entry("Apply a preset", hint, choice: choice, raw: PresetsGroup + "/apply", depth: 1));
            }
        }
        bool dataHeader = false;
        foreach (var page in catalog.Pages)
        {
            if (page.IsProfile && !dataHeader)
            {
                dataHeader = true;
                var patch = catalog.Patch;
                string status = patch?.Status is { Length: > 0 } st ? st + " " : "";
                rows.Add(Entry($"Data mods ({catalog.Pages.Count(p => p.IsProfile)})",
                    status + "Each mod's multipliers change only what that mod itself adds or changes, and take effect when the game next starts. Keep Mod Settings last in your mod list.",
                    warn: patch?.WaitingForRestart == true));
            }
            string group = GroupId(page);
            bool isOpen = open.Contains(group);
            var settings = page.Settings.Where(s => s.Kind != Kind.Header).ToList();
            bool anyChanged = settings.Any(s => !page.IsDefault(s));
            string hint = page.Problems.Count > 0
                ? $"Problems in its settings file: {string.Join("; ", page.Problems.Take(2))}{(page.Problems.Count > 2 ? " (more in the log)" : "")}"
                : page.Description;
            if (page.SaveError.Length > 0) hint = page.SaveError;
            rows.Add(Entry(page.Title, hint, changed: anyChanged, warn: page.Problems.Count > 0 || page.SaveError.Length > 0, raw: group,
                open: page.Settings.Count > 0 ? isOpen : null, group: group, reset: anyChanged ? () => page.Reset() : null));
            if (!isOpen) continue;
            foreach (var s in page.Settings)
                foreach (var row in SettingRows(page, s)) rows.Add(row);
        }
        return rows;
    }

    const string PresetsGroup = "mods:presets";

    static string GroupId(ModPage p) => "mods:" + p.Name;

    static IEnumerable<object> SettingRows(ModPage page, Setting s)
    {
        string raw = $"mods:{page.Name}/{s.Id}";
        if (s.Kind == Kind.Header)
        {
            yield return Entry(s.Label, s.Help, raw: raw, depth: 1);
            yield break;
        }
        bool changed = !page.IsDefault(s), pending = page.Pending(s);
        string when = s.Applies switch
        {
            Applies.Live => "",
            Applies.Load => pending ? "Waits for the next load or new game." : "Takes effect when you next load a save or start a new game.",
            _ => pending ? "Waits for a game restart." : "Takes effect after you restart the game.",
        };
        string hint = string.Join(" ", new[] { s.Help.Trim(), when, $"(Default: {s.Show(s.Default)}.)" }.Where(t => t.Length > 0));
        Action reset = () => page.Set(s, s.Default);
        switch (s.Kind)
        {
            case Kind.Toggle:
                yield return Entry(s.Label, hint, toggle: NewToggle(raw, () => page.Value(s) is true, v => page.Set(s, v)), changed: changed, warn: pending, raw: raw, depth: 1, reset: reset);
                break;
            case Kind.Number:
                var slider = NewSlider(raw, (float)s.Min, (float)s.Max, () => (float)(double)page.Value(s), v => page.Set(s, (double)v),
                    s.Integer ? "0" : "0.##", v => s.Show(Values.Clamp(s, v)), (float)(double)s.Default);
                yield return Entry(s.Label, hint, slider: slider, changed: changed, warn: pending, raw: raw, depth: 1, reset: reset);
                break;
            case Kind.Choice:
                var labels = s.Options.Select(o => o.Label).ToList();
                var choice = Choice(() => labels, () =>
                {
                    string now = (string)page.Value(s);
                    for (int i = 0; i < s.Options.Count; i++)
                        if (string.Equals(s.Options[i].Value, now, StringComparison.OrdinalIgnoreCase)) return i;
                    return -1;
                }, i => { if (i >= 0 && i < s.Options.Count) page.Set(s, s.Options[i].Value); });
                yield return Entry(s.Label, hint, choice: choice, changed: changed, warn: pending, raw: raw, depth: 1, reset: reset);
                break;
            case Kind.Multi:
                bool firstOption = true;
                foreach (var (value, label) in s.Options)
                {
                    string option = value;
                    var toggle = NewToggle($"{raw}/{option}", () => ((string[])page.Value(s)).Contains(option, StringComparer.OrdinalIgnoreCase), on =>
                    {
                        var now = ((string[])page.Value(s)).Where(v => !string.Equals(v, option, StringComparison.OrdinalIgnoreCase)).ToList();
                        if (on) now.Add(option);
                        var ordered = s.Options.Select(o => o.Value).Where(v => now.Contains(v, StringComparer.OrdinalIgnoreCase))
                            .Concat(now.Where(v => !s.Options.Any(o => string.Equals(o.Value, v, StringComparison.OrdinalIgnoreCase)))).ToArray();
                        page.Set(s, ordered);
                    });
                    yield return Entry($"{s.Label}: {label}", firstOption ? hint : "", toggle: toggle, changed: firstOption && changed, warn: pending, raw: $"{raw}/{option}", depth: 1,
                        reset: firstOption ? reset : null);
                    firstOption = false;
                }
                break;
        }
    }
}
