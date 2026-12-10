using System.Globalization;
using Meitou.Data;
using Meitou.Data.Fcs;

namespace ModSettings;

/// <summary>
/// The data patch: the profiles' multipliers written as change records into this mod's own <c>.mod</c> file, which the game merges after every other
/// data mod when it starts (Mod Settings stays last in the load order). A value is scaled from what the profiled mod itself sets; when a mod later in
/// the load order set that value differently, it is left alone (that mod's change wins, as it did before).
/// </summary>
public sealed class PatchBuilder(GameDatabase? merged, FcsFile? bootPatch)
{
    /// <summary>A value a profile can scale: the setting, the record, and the profiled mod's own value (a reference's three values).</summary>
    public sealed record Candidate(string SettingId, string StringId, int Type, string Name, ScaleTarget Target, double Base, string RefTarget, int[] RefBase);

    public sealed record Result(FcsFile File, int Values, int Records, int LeftAlone, Dictionary<string, (int Values, int LeftAlone)> PerMod, List<string> Problems);

    static readonly Dictionary<string, (long Stamp, List<Candidate> List)> Cache = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Where a data file named in a string id lives ("gamedata.base", "Some Mod.mod"); null when it is not here. Set at start.</summary>
    public static Func<string, string?> FileOf { get; set; } = _ => null;

    /// <summary>
    /// Every value the page's scaling settings could touch in its mod's file (read once per file version): the mod's own records, and in another file's
    /// records only the values it changes from what that file sets (a mod that re-saves other mods' records copies their values; those are not its own).
    /// </summary>
    public static List<Candidate> Candidates(ModPage page)
    {
        string path = page.TargetModFile!;
        var info = new FileInfo(path);
        long stamp = info.Length ^ info.LastWriteTimeUtc.Ticks;
        string key = page.Name + "|" + path;
        lock (Cache)
            if (Cache.TryGetValue(key, out var hit) && hit.Stamp == stamp) return hit.List;
        var scaling = page.Settings.Where(s => s.Scale.Count > 0).ToList();
        var list = new List<Candidate>();
        string ownFile = Path.GetFileName(path);
        var file = FcsReader.ReadFile(path);
        foreach (var r in file.Records)
        {
            if (r.IsRemoved) continue;
            string type = r.RecordType.ToString();
            foreach (var s in scaling)
                foreach (var t in s.Scale.Where(t => t.Record == type))
                    switch (t.Kind)
                    {
                        case 'i' when r.Ints.TryGetValue(t.Field, out int iv): list.Add(new(s.Id, r.StringId, r.Type, r.Name, t, iv, "", [])); break;
                        case 'f' when r.Floats.TryGetValue(t.Field, out float fv): list.Add(new(s.Id, r.StringId, r.Type, r.Name, t, fv, "", [])); break;
                        case 'r' when r.References.TryGetValue(t.Field, out var refs):
                            foreach (var link in refs.Where(l => !l.IsRemoved))
                                list.Add(new(s.Id, r.StringId, r.Type, r.Name, t, 0, link.TargetStringId, [link.Value0, link.Value1, link.Value2]));
                            break;
                    }
        }
        file = null!;
        var drop = new HashSet<Candidate>(ReferenceEqualityComparer.Instance);
        // Values in records another file created: keep only the ones that differ from that file's own value.
        foreach (var group in list.GroupBy(c => Creator(c.StringId)).Where(g => g.Key.Length > 0 && g.Key != ownFile).ToList())
        {
            if (FileOf(group.Key) is not { } creatorPath || !File.Exists(creatorPath)) continue;
            Dictionary<string, FcsRecord> theirs;
            try
            {
                var wanted = group.Select(c => c.StringId).ToHashSet(StringComparer.Ordinal);
                theirs = FcsReader.ReadFile(creatorPath).Records.Where(r => wanted.Contains(r.StringId)).GroupBy(r => r.StringId).ToDictionary(g => g.Key, g => g.Last(), StringComparer.Ordinal);
            }
            catch { continue; }
            foreach (var c in group)
            {
                if (!theirs.TryGetValue(c.StringId, out var o)) continue;
                bool copied = c.Target.Kind switch
                {
                    'i' => o.Ints.TryGetValue(c.Target.Field, out int ov) && ov == (int)c.Base,
                    'f' => o.Floats.TryGetValue(c.Target.Field, out float of) && Near(of, c.Base),
                    _ => o.References.TryGetValue(c.Target.Field, out var ol) && ol.Any(l => l.TargetStringId == c.RefTarget
                        && l.Value0 == c.RefBase[0] && l.Value1 == c.RefBase[1] && l.Value2 == c.RefBase[2]),
                };
                if (copied) drop.Add(c);
            }
        }
        list.RemoveAll(drop.Contains);
        lock (Cache) Cache[key] = (stamp, list);
        return list;
    }

    /// <summary>The file that created a record: its string id after the first dash ("1292-gamedata.base").</summary>
    static string Creator(string stringId) => stringId.IndexOf('-') is var dash and >= 0 ? stringId[(dash + 1)..] : "";

    /// <summary>The patch for the profiles (in load order: a later mod's value wins where two scale the same field).</summary>
    public Result Build(IReadOnlyList<ModPage> profiles)
    {
        var records = new Dictionary<string, FcsRecord>(StringComparer.Ordinal);
        var perMod = new Dictionary<string, (int, int)>(StringComparer.Ordinal);
        var problems = new List<string>();
        var boot = bootPatch?.Records.ToDictionary(r => r.StringId, StringComparer.Ordinal) ?? [];
        int leftTotal = 0;
        foreach (var page in profiles)
        {
            var factors = page.Settings.Where(s => s.Scale.Count > 0).ToDictionary(s => s.Id, page.Factor);
            if (factors.Values.All(f => Math.Abs(f - 1) < 1e-9)) continue;
            List<Candidate> candidates;
            try { candidates = Candidates(page); }
            catch (Exception e) { problems.Add($"{page.Name}: data file not read ({e.Message})"); continue; }
            int applied = 0, left = 0;
            foreach (var c in candidates)
            {
                double factor = factors[c.SettingId];
                if (Math.Abs(factor - 1) < 1e-9) continue;
                var now = merged?.Find(c.StringId);
                boot.TryGetValue(c.StringId, out var ours);
                var rec = Get(records, c, now);
                switch (c.Target.Kind)
                {
                    case 'i':
                    {
                        int? m = now is null ? null : now.Ints.TryGetValue(c.Target.Field, out int mi) ? mi : null;
                        bool mine = merged is null || m == (int)c.Base || ours is not null && ours.Ints.TryGetValue(c.Target.Field, out int oi) && oi == m;
                        if (!mine) { left++; continue; }
                        rec.Ints[c.Target.Field] = (int)c.Target.Apply(c.Base, factor);
                        applied++;
                        break;
                    }
                    case 'f':
                    {
                        float? m = now is null ? null : now.Floats.TryGetValue(c.Target.Field, out float mf) ? mf : null;
                        bool mine = merged is null || m is { } x && (Near(x, c.Base) || ours is not null && ours.Floats.TryGetValue(c.Target.Field, out float of) && Near(x, of));
                        if (!mine) { left++; continue; }
                        rec.Floats[c.Target.Field] = (float)c.Target.Apply(c.Base, factor);
                        applied++;
                        break;
                    }
                    case 'r':
                    {
                        int[] current = c.RefBase;
                        if (merged is not null)
                        {
                            if (now?.GetReferences(c.Target.Field).FirstOrDefault(l => l.TargetStringId == c.RefTarget) is not { TargetStringId: not null } link) { left++; continue; }
                            current = [link.Values.Value0, link.Values.Value1, link.Values.Value2];
                            var bootLink = ours is not null && ours.References.TryGetValue(c.Target.Field, out var bl) ? bl.FirstOrDefault(l => l.TargetStringId == c.RefTarget) : default;
                            bool mine = c.Target.Values.All(i => current[i] == c.RefBase[i]
                                || bootLink.TargetStringId is not null && current[i] == (i == 0 ? bootLink.Value0 : i == 1 ? bootLink.Value1 : bootLink.Value2));
                            if (!mine) { left++; continue; }
                        }
                        int[] next = [.. current];
                        foreach (int i in c.Target.Values) next[i] = (int)c.Target.Apply(c.RefBase[i], factor);
                        if (c.Target.Values.Length == 2 && c.Target.Values is [0, 1] && next[1] < next[0]) next[1] = next[0];   // a min/max range stays in order
                        if (!rec.References.TryGetValue(c.Target.Field, out var list)) rec.References[c.Target.Field] = list = [];
                        list.RemoveAll(l => l.TargetStringId == c.RefTarget);
                        list.Add(new FcsReference(c.RefTarget, next[0], next[1], next[2]));
                        applied++;
                        break;
                    }
                }
            }
            perMod[page.Name] = (applied, left);
            leftTotal += left;
        }
        // Records that ended up with nothing (every value left alone) are dropped.
        var file = new FcsFile { FileType = FcsFileType.V16, Author = "Mod Settings" };
        foreach (var r in records.Values.Where(r => r.Ints.Count + r.Floats.Count + r.References.Count > 0)) file.Records.Add(r);
        int values = file.Records.Sum(r => r.Ints.Count + r.Floats.Count + r.References.Values.Sum(l => l.Count));
        file.Description = values == 0 ? "Mod Settings: no data changes." : $"Mod Settings: {values} values in {file.Records.Count} records changed by your profile settings. Written by the game; do not edit.";
        file.NextId = 1;
        return new Result(file, values, file.Records.Count, leftTotal, perMod, problems);
    }

    static bool Near(double a, double b) => Math.Abs(a - b) <= 1e-6 * Math.Max(1, Math.Max(Math.Abs(a), Math.Abs(b)));

    static FcsRecord Get(Dictionary<string, FcsRecord> records, Candidate c, GameRecord? now)
    {
        if (records.TryGetValue(c.StringId, out var r)) return r;
        r = new FcsRecord { Type = c.Type, StringId = c.StringId, Name = now?.Name ?? c.Name, Flags = 1 };
        records[c.StringId] = r;
        return r;
    }

    public static byte[] Bytes(FcsFile file)
    {
        using var ms = new MemoryStream();
#if MEITOU_MODERN
        Write(file, ms);
#else
        FcsWriter.Write(file, ms);
#endif
        return ms.ToArray();
    }

#if MEITOU_MODERN
    static System.Reflection.MethodInfo? write;

    /// <summary>
    /// <c>FcsWriter.Write(file, stream)</c> through whichever public form the running game has. Up to 0.20 it is
    /// <c>Write(FcsFile, Stream, bool keepByteSizes = false, bool lossless = false)</c>; 0.21.0 dropped <c>lossless</c>. A call compiled against
    /// 0.17.2 names the four-parameter form and throws MissingMethodException on 0.21 and later, so the form is found once by its first two
    /// parameters and called with its own defaults for the rest.
    /// </summary>
    internal static void Write(FcsFile file, Stream stream)
    {
        var method = write ??= typeof(FcsWriter).GetMethods(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static)
            .Where(m => m.Name == "Write" && m.GetParameters() is { Length: >= 2 } ps && ps[0].ParameterType == typeof(FcsFile)
                && ps[1].ParameterType == typeof(Stream) && ps.Skip(2).All(x => x.HasDefaultValue))
            .OrderBy(m => m.GetParameters().Length).FirstOrDefault()
            ?? throw new MissingMethodException("Meitou.Data.Fcs.FcsWriter.Write(FcsFile, Stream)");
        var parameters = method.GetParameters();
        var args = new object?[parameters.Length];
        args[0] = file;
        args[1] = stream;
        for (int i = 2; i < args.Length; i++) args[i] = parameters[i].DefaultValue;
        try { method.Invoke(null, args); }
        catch (System.Reflection.TargetInvocationException e) when (e.InnerException is not null)
        {
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(e.InnerException).Throw();
        }
    }
#endif
}

/// <summary>
/// Keeps this mod's data file in step with the profile values: rebuilt in the background a moment after a change, and once at start (a profiled mod
/// may have been updated, or the file replaced by a Workshop update). The game reads the file only when it starts, so a new patch waits for a restart.
/// </summary>
public sealed class PatchKeeper
{
    readonly IReadOnlyList<ModPage> profiles;
    readonly string ownModFile;
    readonly GameDatabase? merged;
    readonly FcsFile? bootPatch;
    readonly byte[] bootBytes;
    readonly Action<string> log, error;
    readonly Timer timer;
    readonly object gate = new();
    bool running, again;

    /// <summary>A short line for the settings screen: what the last build wrote, or that the game must restart to load it.</summary>
    public volatile string Status = "";
    /// <summary>True when the file on disk differs from the one the game loaded at start.</summary>
    public volatile bool WaitingForRestart;

    public PatchKeeper(IReadOnlyList<ModPage> profiles, string ownModFile, GameDatabase? merged, Action<string> log, Action<string> error)
    {
        this.profiles = profiles;
        this.ownModFile = ownModFile;
        this.merged = merged;
        this.log = log;
        this.error = error;
        bootBytes = File.Exists(ownModFile) ? File.ReadAllBytes(ownModFile) : [];
        try { bootPatch = bootBytes.Length > 0 ? FcsReader.Read(new MemoryStream(bootBytes)) : null; }
        catch (Exception e) { error($"own data file unreadable ({e.Message}); it will be rewritten"); }
        timer = new Timer(_ => Run(), null, Timeout.Infinite, Timeout.Infinite);
        foreach (var p in profiles) p.Changed += (_, _) => Request(1500);
    }

    /// <summary>The values the game loaded from this mod's file at start (record id → record).</summary>
    public FcsFile? BootPatch => bootPatch;

    public void Request(int delayMs) => timer.Change(delayMs, Timeout.Infinite);

    /// <summary>Builds and writes now, on the calling thread (tests, tools).</summary>
    public PatchBuilder.Result? RunNow() => Run();

    PatchBuilder.Result? Run()
    {
        lock (gate)
        {
            if (running) { again = true; return null; }
            running = true;
        }
        try
        {
            var watch = System.Diagnostics.Stopwatch.StartNew();
            var result = new PatchBuilder(merged, bootPatch).Build(profiles);
            foreach (string p in result.Problems) error(p);
            byte[] bytes = PatchBuilder.Bytes(result.File);
            byte[] onDisk = File.Exists(ownModFile) ? File.ReadAllBytes(ownModFile) : [];
            if (!bytes.AsSpan().SequenceEqual(onDisk))
            {
                string temp = ownModFile + ".tmp";
                File.WriteAllBytes(temp, bytes);
                File.Move(temp, ownModFile, overwrite: true);
                log($"data patch written: {result.Values} values in {result.Records} records ({result.LeftAlone} left to a later mod) in {watch.ElapsedMilliseconds} ms; "
                    + string.Join(", ", result.PerMod.Select(p => $"{p.Key} {p.Value.Values}")));
            }
            // Waiting when what the game loaded differs from what is on disk now (two empty patches are the same, whatever their header).
            WaitingForRestart = !bytes.AsSpan().SequenceEqual(bootBytes) && !(result.Records == 0 && (bootPatch?.Records.Count ?? 0) == 0);
            Status = WaitingForRestart
                ? $"Data changes saved ({result.Values.ToString("N0", CultureInfo.InvariantCulture)} values). Restart the game to load them."
                : result.Values == 0 ? "" : $"{result.Values.ToString("N0", CultureInfo.InvariantCulture)} data values changed by your settings are loaded.";
            if (result.LeftAlone > 0 && !WaitingForRestart) Status += $" {result.LeftAlone.ToString("N0", CultureInfo.InvariantCulture)} left to mods later in your list.";
            return result;
        }
        catch (Exception e)
        {
            Status = $"Data changes could not be saved: {e.GetBaseException().Message}";
            error(Status);
            return null;
        }
        finally
        {
            bool rerun;
            lock (gate) { running = false; rerun = again; again = false; }
            if (rerun) Request(200);
        }
    }
}
