using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace ModSettings;

public enum Kind { Toggle, Number, Choice, Multi, Header }

/// <summary>When a changed setting reaches the mod: at once, when a world is next built (new game or load), or at the next game start.</summary>
public enum Applies { Live, Load, Restart }

/// <summary>How a scaled number is rounded: a member count (round, and a count of 1 or more never drops to 0), a whole number, or not at all.</summary>
public enum Rounding { None, Int, Count }

/// <summary>
/// One field a profile's multiplier scales in the target mod's own records: an int or float field, or values of a reference list
/// (<see cref="Values"/> = which of v0, v1, v2). <see cref="PositiveOnly"/>: only values above 0 are scaled (a bonus, not a penalty).
/// </summary>
public sealed record ScaleTarget(string Record, char Kind, string Field, int[] Values, Rounding Rounding, double? Min, double? Max, bool PositiveOnly)
{
    public double Apply(double value, double factor)
    {
        if (PositiveOnly && value <= 0) return value;
        double v = value * factor;
        v = Rounding switch
        {
            Rounding.Count => value >= 1 ? Math.Max(1, Math.Round(v, MidpointRounding.AwayFromZero)) : Math.Round(v, MidpointRounding.AwayFromZero),
            Rounding.Int => Math.Round(v, MidpointRounding.AwayFromZero),
            _ => v,
        };
        if (Min is { } lo) v = Math.Max(lo, v);
        if (Max is { } hi) v = Math.Min(hi, v);
        return v;
    }
}

/// <summary>One option a mod offers, read from its <c>settings.schema.json</c>. A header is a section title, not a value.</summary>
public sealed class Setting
{
    public required string Id { get; init; }
    public required string Label { get; init; }
    public Kind Kind { get; init; }
    public string Help { get; init; } = "";
    public Applies Applies { get; init; } = Applies.Restart;
    public double Min { get; init; }
    public double Max { get; init; } = 100;
    public double Step { get; init; } = 1;
    public bool Integer { get; init; }
    public string Unit { get; init; } = "";
    public IReadOnlyList<(string Value, string Label)> Options { get; init; } = [];
    public object Default { get; init; } = false;
    /// <summary>A profile's multiplier: the fields of the target mod it scales (empty for an ordinary setting).</summary>
    public IReadOnlyList<ScaleTarget> Scale { get; init; } = [];

    /// <summary>How many steps the range holds; the window adds big steps (10 at a time) to long ranges.</summary>
    public double Steps => Step > 0 ? (Max - Min) / Step : 0;

    public string OptionLabel(string value)
    {
        foreach (var (v, label) in Options)
            if (string.Equals(v, value, StringComparison.OrdinalIgnoreCase)) return label;
        return value;
    }

    public string Show(object value) => Kind switch
    {
        Kind.Toggle => value is true ? "On" : "Off",
        Kind.Number => Values.FormatNumber(this, (double)value) + Unit,
        Kind.Choice => OptionLabel((string)value),
        Kind.Multi => string.Join(", ", ((string[])value).Select(OptionLabel)),
        _ => "",
    };
}

/// <summary>Setting values are plain objects: bool, double, string, or string[] (never changed in place).</summary>
public static class Values
{
    public static bool Same(object? a, object? b) => (a, b) switch
    {
        (string[] x, string[] y) => x.Length == y.Length && x.Zip(y).All(p => string.Equals(p.First, p.Second, StringComparison.Ordinal)),
        (double x, double y) => Math.Abs(x - y) < 1e-9,
        _ => Equals(a, b),
    };

    public static string FormatNumber(Setting s, double v)
    {
        if (s.Integer) return Math.Round(v).ToString("0", CultureInfo.InvariantCulture);
        int decimals = 0;
        for (double step = s.Step; decimals < 4 && Math.Abs(step - Math.Round(step)) > 1e-9; step *= 10) decimals++;
        return v.ToString("0." + new string('#', Math.Max(decimals, 2)), CultureInfo.InvariantCulture);
    }

    /// <summary>The value as JSON text.</summary>
    public static string Json(Setting s, object v) => v switch
    {
        bool b => b ? "true" : "false",
        double d => s.Integer || Math.Abs(d - Math.Round(d)) < 1e-9 && Math.Abs(d) < 1e15
            ? Math.Round(d).ToString("0", CultureInfo.InvariantCulture)
            : d.ToString("R", CultureInfo.InvariantCulture),
        string text => JsonSerializer.Serialize(text, Catalog.Plain),
        string[] list => JsonSerializer.Serialize(list, Catalog.Plain),
        _ => "null",
    };

    /// <summary>A value read from JSON in the setting's type, or null when it does not fit.</summary>
    public static object? Read(Setting s, JsonElement e)
    {
        switch (s.Kind)
        {
            case Kind.Toggle:
                if (e.ValueKind is JsonValueKind.True or JsonValueKind.False) return e.GetBoolean();
                if (e.ValueKind == JsonValueKind.String && bool.TryParse(e.GetString(), out bool parsed)) return parsed;
                if (e.ValueKind == JsonValueKind.Number) return e.GetDouble() != 0;
                return null;
            case Kind.Number:
                if (e.ValueKind == JsonValueKind.Number) return e.GetDouble();
                if (e.ValueKind == JsonValueKind.String && double.TryParse(e.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out double n)) return n;
                return null;
            case Kind.Choice:
                if (e.ValueKind != JsonValueKind.String) return null;
                return Canonical(s, e.GetString()!);
            case Kind.Multi:
                if (e.ValueKind != JsonValueKind.Array) return null;
                return e.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.String).Select(x => Canonical(s, x.GetString()!))
                    .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            default:
                return null;
        }
    }

    /// <summary>An option's own spelling when the text names one (any case); other text is kept as written.</summary>
    static string Canonical(Setting s, string text) =>
        s.Options.FirstOrDefault(o => string.Equals(o.Value, text, StringComparison.OrdinalIgnoreCase)).Value ?? text;

    public static double Clamp(Setting s, double v)
    {
        v = Math.Clamp(v, s.Min, s.Max);
        if (s.Step > 0) v = s.Min + Math.Round((v - s.Min) / s.Step) * s.Step;
        v = Math.Clamp(Math.Round(v, 6), s.Min, s.Max);
        return s.Integer ? Math.Round(v) : v;
    }
}

/// <summary>
/// One mod's page: its settings (from <c>settings.schema.json</c>) and their values, kept in the mod's own settings file. Values change on the window's
/// thread; <see cref="WorldBuilt"/> runs on the thread that builds a world; a lock keeps them apart.
/// </summary>
public sealed class ModPage
{
    public const string SchemaFile = "settings.schema.json";
    public const string KeyPrefix = "Meitou.ModSettings:";

    readonly object gate = new();
    readonly Dictionary<string, object> values = new(StringComparer.Ordinal);
    readonly Dictionary<string, object> atStart = new(StringComparer.Ordinal);
    readonly Dictionary<string, object> atLoad = new(StringComparer.Ordinal);
    readonly List<(string Key, string Raw)> extras = [];      // keys of the file the schema does not describe, kept as they are
    readonly Action<string> log;
    bool comments;

    public string Name { get; }
    public string Title { get; private set; }
    public string Description { get; private set; } = "";
    public string Folder { get; }
    public string FilePath { get; private set; } = "";
    public IReadOnlyList<Setting> Settings { get; private set; } = [];
    public List<string> Problems { get; } = [];
    /// <summary>The names other mods read the values under (<see cref="KeyPrefix"/> + the mod's name, and its code mod id when it differs).</summary>
    public List<string> PublishNames { get; } = [];
    /// <summary>The last save's error, if it failed.</summary>
    public string SaveError { get; private set; } = "";
    /// <summary>A profile from a pack (a data mod's multipliers): the target mod's data file; null for a mod's own schema.</summary>
    public string? TargetModFile { get; private set; }
    /// <summary>The pack the profile came from.</summary>
    public string Pack { get; private set; } = "";
    public bool IsProfile => TargetModFile is not null;
    /// <summary>Called after a value changed (on the thread that changed it).</summary>
    public Action<ModPage, Setting>? Changed { get; set; }

    ModPage(string name, string folder, Action<string> log)
    {
        Name = name;
        Title = name;
        Folder = folder;
        this.log = log;
    }

    /// <summary>The page of a mod whose folder has a schema; null when it has none.</summary>
    public static ModPage? Open(string name, string folder, Action<string> log)
    {
        string schemaPath = Path.Combine(folder, SchemaFile);
        if (!File.Exists(schemaPath)) return null;
        var page = new ModPage(name, folder, log);
        page.PublishNames.Add(name);
        page.ReadSchema(schemaPath);
        page.ReadValues();
        page.ReadCodeId();
        page.Publish();
        return page;
    }

    /// <summary>
    /// A profile from a pack: the settings of <paramref name="schemaPath"/> for the mod <paramref name="name"/> (data file <paramref name="modFile"/>),
    /// its values kept in <paramref name="valuesPath"/> (outside the game folder, so mod and pack updates never reset them).
    /// </summary>
    public static ModPage OpenProfile(string name, string pack, string schemaPath, string modFile, string valuesPath, Action<string> log)
    {
        var page = new ModPage(name, Path.GetDirectoryName(schemaPath)!, log) { TargetModFile = modFile, Pack = pack };
        page.ReadSchema(schemaPath);
        page.FilePath = valuesPath;
        page.ReadValues();
        return page;
    }

    void ReadCodeId()
    {
        try
        {
            string manifest = Path.Combine(Folder, "meitou.json");
            if (!File.Exists(manifest)) return;
            using var doc = JsonDocument.Parse(File.ReadAllText(manifest), Catalog.Lenient);
            if (Catalog.Prop(doc.RootElement, "id") is { ValueKind: JsonValueKind.String } id && id.GetString() is { Length: > 0 } text
                && !PublishNames.Contains(text, StringComparer.Ordinal))
                PublishNames.Add(text);
        }
        catch (Exception e) { log($"{Name}: meitou.json unreadable ({e.Message})"); }
    }

    void ReadSchema(string path)
    {
        JsonElement root;
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(path), Catalog.Lenient);
            root = doc.RootElement.Clone();
        }
        catch (Exception e)
        {
            Problems.Add($"{SchemaFile} unreadable: {e.Message}");
            FilePath = Path.Combine(Folder, Name + ".settings.json");
            return;
        }
        JsonElement list = root;
        if (root.ValueKind == JsonValueKind.Object)
        {
            if (Catalog.Text(root, "title") is { Length: > 0 } title) Title = title;
            Description = Catalog.Text(root, "description") ?? "";
            comments = Catalog.Prop(root, "fileComments") is { ValueKind: JsonValueKind.True };
            if (Catalog.Text(root, "file") is { Length: > 0 } file && TargetModFile is null) FilePath = Path.Combine(Folder, file);
            list = Catalog.Prop(root, "settings") ?? default;
        }
        if (FilePath.Length == 0) FilePath = Path.Combine(Folder, Name + ".settings.json");
        if (list.ValueKind != JsonValueKind.Array) { Problems.Add($"{SchemaFile} has no \"settings\" list"); return; }

        var settings = new List<Setting>();
        int index = 0;
        foreach (var e in list.EnumerateArray())
        {
            index++;
            try
            {
                if (ParseSetting(e, index) is { } s)
                {
                    if (s.Kind != Kind.Header && settings.Any(x => x.Id == s.Id)) { Problems.Add($"setting {index}: id \"{s.Id}\" used twice"); continue; }
                    settings.Add(s);
                }
            }
            catch (Exception ex) { Problems.Add($"setting {index}: {ex.Message}"); }
        }
        Settings = settings;
    }

    Setting? ParseSetting(JsonElement e, int index)
    {
        if (e.ValueKind != JsonValueKind.Object) { Problems.Add($"setting {index} is not an object"); return null; }
        string type = (Catalog.Text(e, "type") ?? "").ToLowerInvariant();
        var def = Catalog.Prop(e, "default");
        if (type.Length == 0)   // no type: guess from the default
            type = def?.ValueKind switch
            {
                JsonValueKind.True or JsonValueKind.False => "toggle",
                JsonValueKind.Number => "number",
                JsonValueKind.Array => "multi",
                JsonValueKind.String => "choice",
                _ => "",
            };
        Kind kind = type switch
        {
            "toggle" or "bool" or "boolean" or "switch" or "checkbox" => Kind.Toggle,
            "number" or "slider" or "int" or "integer" or "float" => Kind.Number,
            "choice" or "list" or "dropdown" or "select" => Kind.Choice,
            "multi" or "flags" or "checklist" or "multichoice" => Kind.Multi,
            "header" or "section" or "title" => Kind.Header,
            _ => throw new FormatException($"unknown type \"{type}\""),
        };
        string label = Catalog.Text(e, "label") ?? Catalog.Text(e, "name") ?? "";
        if (kind == Kind.Header) return new Setting { Id = $"#header{index}", Label = label, Kind = kind, Help = Catalog.Text(e, "help") ?? "" };

        string id = Catalog.Text(e, "id") ?? Catalog.Text(e, "key") ?? throw new FormatException("no \"id\"");
        if (id.Length == 0 || id.Any(c => c is '|' or '"') || id.StartsWith('#')) throw new FormatException($"bad id \"{id}\"");
        string appliesText = (Catalog.Text(e, "applies") ?? "restart").ToLowerInvariant();
        Applies applies = appliesText switch
        {
            "live" or "now" or "instant" or "immediately" => Applies.Live,
            "load" or "onload" or "world" or "newgame" => Applies.Load,
            "restart" or "start" or "startup" => Applies.Restart,
            _ => throw new FormatException($"unknown \"applies\": \"{appliesText}\" (live, load or restart)"),
        };
        var options = new List<(string, string)>();
        if (Catalog.Prop(e, "options") is { ValueKind: JsonValueKind.Array } opts)
            foreach (var o in opts.EnumerateArray())
            {
                if (o.ValueKind == JsonValueKind.String) options.Add((o.GetString()!, o.GetString()!));
                else if (o.ValueKind == JsonValueKind.Object && Catalog.Text(o, "value") is { } v) options.Add((v, Catalog.Text(o, "label") ?? v));
            }
        if (kind is Kind.Choice or Kind.Multi && options.Count == 0) throw new FormatException($"\"{id}\": a {type} needs \"options\"");

        double min = Catalog.Number(e, "min") ?? 0, max = Catalog.Number(e, "max") ?? 100;
        if (max < min) (min, max) = (max, min);
        bool integer = type is "int" or "integer" || Catalog.Prop(e, "integer") is { ValueKind: JsonValueKind.True };
        double step = Catalog.Number(e, "step") ?? (integer ? 1 : Math.Max((max - min) / 100, 1e-6));
        if (step <= 0) step = integer ? 1 : Math.Max((max - min) / 100, 1e-6);
        if (integer) step = Math.Max(1, Math.Round(step));

        var probe = new Setting { Id = id, Label = label.Length > 0 ? label : id, Kind = kind, Min = min, Max = max, Step = step, Integer = integer, Options = options };
        object fallback = kind switch
        {
            Kind.Toggle => false,
            Kind.Number => Values.Clamp(probe, min),
            Kind.Choice => options[0].Item1,
            _ => Array.Empty<string>(),
        };
        object value = def is { } d && Values.Read(probe, d) is { } read ? read : fallback;
        if (def is not null && Values.Read(probe, def.Value) is null) Problems.Add($"\"{id}\": default does not fit the type; using {probe.Show(fallback)}");
        var scale = new List<ScaleTarget>();
        if (Catalog.Prop(e, "scale") is { ValueKind: JsonValueKind.Array } rules)
        {
            if (kind != Kind.Number) throw new FormatException($"\"{id}\": only a number can scale");
            foreach (var rule in rules.EnumerateArray()) scale.AddRange(ParseScale(id, rule));
            applies = Applies.Restart;   // a mod's data is merged when the game starts
        }
        return new Setting
        {
            Id = id, Label = probe.Label, Kind = kind, Help = Catalog.Text(e, "help") ?? Catalog.Text(e, "description") ?? "", Applies = applies,
            Min = min, Max = max, Step = step, Integer = integer, Unit = Catalog.Text(e, "unit") ?? "", Options = options, Default = value, Scale = scale,
        };
    }

    static IEnumerable<ScaleTarget> ParseScale(string id, JsonElement rule)
    {
        string record = Catalog.Text(rule, "record") ?? throw new FormatException($"\"{id}\": a scale rule needs \"record\"");
        var rounding = (Catalog.Text(rule, "round") ?? "none").ToLowerInvariant() switch
        {
            "count" => Rounding.Count, "int" or "integer" => Rounding.Int, "none" or "" => Rounding.None,
            var other => throw new FormatException($"\"{id}\": unknown round \"{other}\""),
        };
        double? min = Catalog.Number(rule, "min"), max = Catalog.Number(rule, "max");
        bool positive = Catalog.Prop(rule, "positiveOnly") is { ValueKind: JsonValueKind.True };
        IEnumerable<string> Names(string key) => Catalog.Prop(rule, key) is { ValueKind: JsonValueKind.Array } a
            ? a.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.String).Select(x => x.GetString()!) : [];
        foreach (string f in Names("ints")) yield return new ScaleTarget(record, 'i', f, [], rounding == Rounding.None ? Rounding.Int : rounding, min, max, positive);
        foreach (string f in Names("floats")) yield return new ScaleTarget(record, 'f', f, [], rounding, min, max, positive);
        int[] values = Catalog.Prop(rule, "values") is { ValueKind: JsonValueKind.Array } v ? [.. v.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.Number).Select(x => x.GetInt32())] : [0];
        foreach (string list in Names("refs")) yield return new ScaleTarget(record, 'r', list, values, rounding == Rounding.None ? Rounding.Int : rounding, min, max, positive);
    }

    void ReadValues()
    {
        foreach (var s in Settings.Where(s => s.Kind != Kind.Header)) values[s.Id] = s.Default;
        if (File.Exists(FilePath))
        {
            try
            {
                string text = File.ReadAllText(FilePath);
                comments |= text.Contains("//", StringComparison.Ordinal) || text.Contains("/*", StringComparison.Ordinal);
                using var doc = JsonDocument.Parse(text, Catalog.Lenient);
                if (doc.RootElement.ValueKind != JsonValueKind.Object) throw new FormatException("not a JSON object");
                foreach (var p in doc.RootElement.EnumerateObject())
                {
                    var s = Settings.FirstOrDefault(x => x.Kind != Kind.Header && string.Equals(x.Id, p.Name, StringComparison.OrdinalIgnoreCase));
                    if (s is null) { extras.Add((p.Name, p.Value.GetRawText())); continue; }
                    if (Values.Read(s, p.Value) is { } v) values[s.Id] = v;
                    else Problems.Add($"\"{p.Name}\" in {Path.GetFileName(FilePath)} does not fit the type; showing the default");
                }
            }
            catch (Exception e) { Problems.Add($"{Path.GetFileName(FilePath)} unreadable ({e.Message}); showing the defaults"); }
        }
        foreach (var (k, v) in values) { atStart[k] = v; atLoad[k] = v; }
    }

    public object Value(Setting s) { lock (gate) return values.TryGetValue(s.Id, out var v) ? v : s.Default; }

    /// <summary>Whether the value the mod uses now differs from the one shown (a change waiting for a load or a restart).</summary>
    public bool Pending(Setting s)
    {
        if (s.Kind == Kind.Header) return false;
        lock (gate)
            return s.Applies switch
            {
                Applies.Load => !Values.Same(values[s.Id], atLoad[s.Id]),
                Applies.Restart => !Values.Same(values[s.Id], atStart[s.Id]),
                _ => false,
            };
    }

    public bool IsDefault(Setting s) => Values.Same(Value(s), s.Default);

    /// <summary>The multiplier a scaling setting has now, and the one the game started with (the data patch it loaded).</summary>
    public double Factor(Setting s) => Value(s) is double d ? d : 1;
    public double StartFactor(Setting s) { lock (gate) return atStart.TryGetValue(s.Id, out var v) && v is double d ? d : 1; }

    /// <summary>Sets a value, writes the file and tells the mod; false when nothing changed.</summary>
    public bool Set(Setting s, object value)
    {
        if (s.Kind == Kind.Header) return false;
        if (value is double d) value = Values.Clamp(s, d);
        lock (gate)
        {
            if (Values.Same(values[s.Id], value)) return false;
            values[s.Id] = value;
        }
        Save();
        Publish();
        Changed?.Invoke(this, s);
        return true;
    }

    /// <summary>Every value back to the schema's default; returns how many changed.</summary>
    public int Reset()
    {
        int changed = 0;
        lock (gate)
            foreach (var s in Settings.Where(s => s.Kind != Kind.Header))
                if (!Values.Same(values[s.Id], s.Default)) { values[s.Id] = s.Default; changed++; }
        if (changed > 0) { Save(); Publish(); Changed?.Invoke(this, Settings.First(s => s.Kind != Kind.Header)); }
        return changed;
    }

    /// <summary>A new world was built (new game or load): "load" settings take their current values.</summary>
    public void WorldBuilt()
    {
        lock (gate) foreach (var (k, v) in values) atLoad[k] = v;
        Publish();
    }

    /// <summary>The values in effect as JSON: a live setting's current value, a load setting's at the last world build, a restart setting's at game start.</summary>
    public string EffectiveJson()
    {
        var sb = new StringBuilder("{");
        lock (gate)
        {
            bool first = true;
            foreach (var s in Settings.Where(s => s.Kind != Kind.Header))
            {
                var v = s.Applies switch { Applies.Live => values[s.Id], Applies.Load => atLoad[s.Id], _ => atStart[s.Id] };
                sb.Append(first ? "" : ",").Append(JsonSerializer.Serialize(s.Id, Catalog.Plain)).Append(':').Append(Values.Json(s, v));
                first = false;
            }
            foreach (var (k, raw) in extras)
            {
                sb.Append(first ? "" : ",").Append(JsonSerializer.Serialize(k, Catalog.Plain)).Append(':').Append(raw);
                first = false;
            }
        }
        return sb.Append('}').ToString();
    }

    /// <summary>Hands the values in effect to the mod: a new string each time, so a mod sees a change by reference (see LiveSettings.cs).</summary>
    public void Publish()
    {
        if (IsProfile) return;
        string json = EffectiveJson();
        foreach (string name in PublishNames) AppDomain.CurrentDomain.SetData(KeyPrefix + name, json);
    }

    /// <summary>The settings file: the shown values in the schema's order, then the keys the schema does not describe, as they were.</summary>
    public string FileText()
    {
        var sb = new StringBuilder("{\n");
        var lines = new List<string>();
        lock (gate)
        {
            foreach (var s in Settings.Where(s => s.Kind != Kind.Header))
            {
                var entry = new StringBuilder();
                if (comments)
                    foreach (string line in Wrap(s.Help.Length > 0 ? s.Help : s.Label, 100)) entry.Append("  // ").Append(line).Append('\n');
                entry.Append("  ").Append(JsonSerializer.Serialize(s.Id, Catalog.Plain)).Append(": ").Append(Values.Json(s, values[s.Id]));
                lines.Add(entry.ToString());
            }
            foreach (var (k, raw) in extras) lines.Add("  " + JsonSerializer.Serialize(k, Catalog.Plain) + ": " + raw);
        }
        sb.Append(string.Join(",\n", lines)).Append("\n}\n");
        return sb.ToString();
    }

    void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            string temp = FilePath + ".tmp";
            File.WriteAllText(temp, FileText(), new UTF8Encoding(false));
            File.Move(temp, FilePath, overwrite: true);
            SaveError = "";
        }
        catch (Exception e)
        {
            SaveError = $"Could not save {Path.GetFileName(FilePath)}: {e.Message}";
            log($"{Name}: {SaveError}");
        }
    }

    internal static IEnumerable<string> Wrap(string text, int width)
    {
        var line = new StringBuilder();
        foreach (string word in text.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            if (line.Length > 0 && line.Length + 1 + word.Length > width) { yield return line.ToString(); line.Clear(); }
            if (line.Length > 0) line.Append(' ');
            line.Append(word);
        }
        if (line.Length > 0) yield return line.ToString();
    }
}

/// <summary>All pages, in load order.</summary>
public sealed class Catalog(IReadOnlyList<ModPage> pages)
{
    internal static readonly JsonDocumentOptions Lenient = new() { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true };
    internal static readonly JsonSerializerOptions Plain = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    public IReadOnlyList<ModPage> Pages { get; } = pages;
    /// <summary>Named sets of values from packs.</summary>
    public List<Preset> Presets { get; } = [];
    /// <summary>The data patch for the profiles (null without profiles).</summary>
    public PatchKeeper? Patch { get; set; }

    /// <summary>The pages of the mods given (name, folder) that have a schema.</summary>
    public static Catalog Load(IEnumerable<(string Name, string Folder)> mods, Action<string> log)
    {
        var pages = new List<ModPage>();
        foreach (var (name, folder) in mods)
        {
            try { if (ModPage.Open(name, folder, log) is { } page) pages.Add(page); }
            catch (Exception e) { log($"{name}: settings not read ({e.Message})"); }
        }
        return new Catalog(pages);
    }

    public ModPage? Page(string name) => Pages.FirstOrDefault(p => p.Name == name);

    public void WorldBuilt() { foreach (var p in Pages) p.WorldBuilt(); }

    internal static JsonElement? Prop(JsonElement o, string name)
    {
        if (o.ValueKind != JsonValueKind.Object) return null;
        foreach (var p in o.EnumerateObject())
            if (string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase)) return p.Value;
        return null;
    }

    internal static string? Text(JsonElement o, string name) => Prop(o, name) is { ValueKind: JsonValueKind.String } v ? v.GetString() : null;

    internal static double? Number(JsonElement o, string name) => Prop(o, name) is { ValueKind: JsonValueKind.Number } v ? v.GetDouble() : null;
}
