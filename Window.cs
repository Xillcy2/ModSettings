using System.Diagnostics;
using System.Globalization;
using System.Numerics;
using Meitou.Data.Ui;
#if MEITOU_MODERN
using Meitou.Game.Ui;
#else
using Meitou.Ui;
#endif

namespace ModSettings;

/// <summary>Whether the window is open; shared by every interface the game makes (the F10 row flips it from the host thread).</summary>
static class WindowState
{
    internal static volatile bool Open;
}

/// <summary>The MODS button and the settings window, drawn over the play screen in both interface styles.</summary>
sealed class SettingsWindow(Catalog catalog, Func<ModPage?> own) : IUiExtension
{
    public string Id => "ModSettings";

    public void Register(UiRegistration r) => new View(r, catalog, own).Register();
}

/// <summary>One interface's copy of the window: its styles and what is selected. Everything here runs on the game's window thread.</summary>
sealed class View(UiRegistration r, Catalog catalog, Func<ModPage?> own)
{
    static readonly Stopwatch Clock = Stopwatch.StartNew();

    // Colours, close to the game's browns and parchment ink.
    static readonly Vector4 Ink = new(0.93f, 0.89f, 0.80f, 1), Muted = new(0.66f, 0.62f, 0.54f, 1), Amber = new(0.98f, 0.74f, 0.32f, 1),
        Accent = new(0.90f, 0.72f, 0.45f, 1), Bad = new(0.95f, 0.47f, 0.40f, 1);
    static readonly Vector4 WindowBg = new(0.075f, 0.066f, 0.058f, 0.96f), HeaderBg = new(0.17f, 0.12f, 0.08f, 1), PanelBg = new(0.11f, 0.095f, 0.08f, 1),
        ValueBg = new(0.05f, 0.045f, 0.04f, 1), Line = new(0.32f, 0.25f, 0.17f, 1);
    static readonly Vector4 ButtonBg = new(0.27f, 0.19f, 0.12f, 1), ButtonHover = new(0.42f, 0.29f, 0.17f, 1), ButtonDown = new(0.18f, 0.12f, 0.08f, 1),
        TabOn = new(0.50f, 0.34f, 0.18f, 1), TabOnHover = new(0.57f, 0.39f, 0.21f, 1),
        OnBg = new(0.22f, 0.40f, 0.24f, 1), OnHover = new(0.29f, 0.51f, 0.31f, 1), OffBg = new(0.30f, 0.16f, 0.13f, 1), OffHover = new(0.43f, 0.23f, 0.18f, 1),
        RowBg = new(0.2f, 0.15f, 0.1f, 0.01f), RowHover = new(0.30f, 0.22f, 0.14f, 0.55f), RowSel = new(0.27f, 0.19f, 0.11f, 0.85f);

    readonly Dictionary<string, string> styles = new(StringComparer.Ordinal);
    readonly Dictionary<string, string> selected = new(StringComparer.Ordinal);   // page name -> setting id shown in the help line
    string? actToggle, actClose, actTab, actSelect, actStep, actFlip, actCycle, actOption, actReset, actRows;
    int page, rowPage;
    string status = "";
    Vector4 statusColour = Muted;
    double statusUntil, resetArmedUntil;

    public void Register()
    {
        actToggle = r.RegisterAction("toggle", _ => WindowState.Open = !WindowState.Open);
        actClose = r.RegisterAction("close", _ => WindowState.Open = false);
        actTab = r.RegisterAction("tab", a => { page = Int(a.Argument); rowPage = 0; resetArmedUntil = 0; statusUntil = 0; });
        actSelect = r.RegisterAction("select", a => Selected = a.Argument);
        actStep = r.RegisterAction("step", a => Change(a.Argument, (p, s, n) => (double)p.Value(s) + n * s.Step));
        actFlip = r.RegisterAction("flip", a => Change(a.Argument, (p, s, _) => p.Value(s) is not true));
        actCycle = r.RegisterAction("cycle", a => Change(a.Argument, (p, s, n) =>
        {
            int at = -1;
            for (int i = 0; i < s.Options.Count; i++)
                if (string.Equals(s.Options[i].Value, (string)p.Value(s), StringComparison.OrdinalIgnoreCase)) at = i;
            int next = at < 0 ? 0 : ((at + n) % s.Options.Count + s.Options.Count) % s.Options.Count;
            return s.Options[next].Value;
        }));
        actOption = r.RegisterAction("option", a =>
        {
            // "id|option": that option in or out of the list, kept in the schema's order (unknown values the file had stay at the end).
            int bar = a.Argument.IndexOf('|');
            if (bar < 0 || Page() is not { } p || Find(p, a.Argument[..bar]) is not { Kind: Kind.Multi } s) return;
            string option = a.Argument[(bar + 1)..];
            var now = ((string[])p.Value(s)).ToList();
            if (now.RemoveAll(v => string.Equals(v, option, StringComparison.OrdinalIgnoreCase)) == 0) now.Add(option);
            var ordered = s.Options.Select(o => o.Value).Where(v => now.Contains(v, StringComparer.OrdinalIgnoreCase))
                .Concat(now.Where(v => !s.Options.Any(o => string.Equals(o.Value, v, StringComparison.OrdinalIgnoreCase)))).ToArray();
            Report(p, p.Set(s, ordered), s);
        });
        actReset = r.RegisterAction("reset", _ =>
        {
            if (Page() is not { } p) return;
            if (Clock.Elapsed.TotalSeconds > resetArmedUntil) { resetArmedUntil = Clock.Elapsed.TotalSeconds + 4; return; }
            resetArmedUntil = 0;
            int changed = p.Reset();
            Say(p.SaveError.Length > 0 ? p.SaveError : changed == 0 ? "Already at the defaults." : $"{changed} setting(s) back to the default.", p.SaveError.Length > 0 ? Bad : Muted);
        });
        actRows = r.RegisterAction("rows", a => rowPage += Int(a.Argument));
        r.Contribute(UiSlots.Overlay, Build);
    }

    static int Int(string text) => int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out int n) ? n : 0;

    ModPage? Page() => catalog.Pages.Count == 0 ? null : catalog.Pages[Math.Clamp(page, 0, catalog.Pages.Count - 1)];

    static Setting? Find(ModPage p, string id) => p.Settings.FirstOrDefault(s => s.Id == id);

    string Selected
    {
        get => Page() is { } p && selected.TryGetValue(p.Name, out var id) ? id : Page()?.Settings.FirstOrDefault(s => s.Kind != Kind.Header)?.Id ?? "";
        set { if (Page() is { } p) selected[p.Name] = value; }
    }

    /// <summary>"id|n": the setting's new value from its old one; then the status line.</summary>
    void Change(string argument, Func<ModPage, Setting, int, object> next)
    {
        int bar = argument.IndexOf('|');
        string id = bar < 0 ? argument : argument[..bar];
        int n = bar < 0 ? 1 : Int(argument[(bar + 1)..]);
        if (Page() is not { } p || Find(p, id) is not { } s || s.Kind == Kind.Header) return;
        Selected = id;
        Report(p, p.Set(s, next(p, s, n)), s);
    }

    void Report(ModPage p, bool changed, Setting s)
    {
        Selected = s.Id;
        resetArmedUntil = 0;
        if (p.SaveError.Length > 0) { Say(p.SaveError, Bad); return; }
        if (!changed) return;
        Say(s.Applies switch
        {
            Applies.Live => $"Saved. {s.Label} is now {s.Show(p.Value(s))}.",
            Applies.Load => $"Saved. {s.Label} takes effect when you next load a save or start a new game.",
            _ => $"Saved. {s.Label} takes effect after you restart the game.",
        }, Muted);
    }

    void Say(string text, Vector4 colour) { status = text; statusColour = colour; statusUntil = Clock.Elapsed.TotalSeconds + 6; }

    // ---- styles: registered on first use at each size, since a style's text scale is fixed ----

    string Style(string role, float s)
    {
        string name = $"{role}-{(int)MathF.Round(s * 20)}";
        if (styles.TryGetValue(name, out var key)) return key;
        var pad = new UiInsets(8 * s, 0, 6 * s, 0);
        UiStyle style = role switch
        {
            "window" => new() { Background = WindowBg },
            "header" => new() { Background = HeaderBg },
            "panel" => new() { Background = PanelBg },
            "line" => new() { Background = Line },
            "title" => new() { Text = Ink, TextScale = 1.3f * s, TextPadding = pad },
            "section" => new() { Text = Accent, TextScale = 1.1f * s, TextPadding = new UiInsets(2 * s, 0, 0, 0) },
            "text" => new() { Text = Ink, TextScale = s, TextPadding = pad },
            "muted" => new() { Text = Muted, TextScale = 0.85f * s, TextPadding = pad },
            "amber" => new() { Text = Amber, TextScale = 0.85f * s, TextPadding = pad },
            "bad" => new() { Text = Bad, TextScale = 0.85f * s, TextPadding = pad },
            "help" => new() { Text = Ink, TextScale = 0.9f * s, TextPadding = new UiInsets(2 * s, 0, 0, 0) },
            "value" => new() { Background = ValueBg, Text = Ink, TextScale = s, TextAlign = "Center VCenter" },
            "button" => new() { Background = ButtonBg, Hover = ButtonHover, Active = ButtonDown, Text = Ink, TextScale = s, TextAlign = "Center VCenter" },
            "launcher" => new() { Background = ButtonBg with { W = 0.92f }, Hover = ButtonHover, Active = ButtonDown, Text = Ink, TextScale = 0.9f * s, TextAlign = "Center VCenter" },
            "tab" => new() { Background = ButtonBg, Hover = ButtonHover, Active = ButtonDown, Text = Ink, TextScale = s, TextPadding = pad },
            "tabOn" => new() { Background = TabOn, Hover = TabOnHover, Active = ButtonDown, Text = Ink, TextScale = s, TextPadding = pad },
            "on" => new() { Background = OnBg, Hover = OnHover, Active = ButtonDown, Text = Ink, TextScale = s, TextAlign = "Center VCenter" },
            "off" => new() { Background = OffBg, Hover = OffHover, Active = ButtonDown, Text = Ink, TextScale = s, TextAlign = "Center VCenter" },
            "row" => new() { Background = RowBg, Hover = RowHover, Active = RowSel, Text = Ink, TextScale = s, TextPadding = pad },
            "rowSel" => new() { Background = RowSel, Hover = RowSel, Active = RowSel, Text = Ink, TextScale = s, TextPadding = pad },
            "rowSub" => new() { Background = RowBg, Hover = RowHover, Active = RowSel, Text = Ink, TextScale = 0.95f * s, TextPadding = new UiInsets(30 * s, 0, 6 * s, 0) },
            "rowSubSel" => new() { Background = RowSel, Hover = RowSel, Active = RowSel, Text = Ink, TextScale = 0.95f * s, TextPadding = new UiInsets(30 * s, 0, 6 * s, 0) },
            _ => new(),
        };
        key = r.RegisterStyle(name, style);
        styles[name] = key;
        return key;
    }

    int ids;
    UiNode Node(float x, float y, float w, float h, string style, UiNodeKind kind = UiNodeKind.Panel, string text = "", string? action = null, string argument = "", bool pickable = false) =>
        new(r.Key($"n{ids++}"), kind)
        {
            Placement = new UiPlacement(Math.Max(0, w), Math.Max(0, h), x, y), Style = style, Text = text, Action = action ?? "", Argument = argument,
            Pickable = pickable || kind == UiNodeKind.Button,
        };

    // ---- the frame ----

    UiNode Build(UiFrameContext ctx)
    {
        ids = 0;
        var screen = ctx.Viewport;
        var root = new UiNode(r.Key("root")) { Pickable = false };
        var self = own();
        string corner = OwnText(self, "buttonCorner", "hidden");
        float userScale = (float)OwnNumber(self, "windowScale", 1);
        float s = Math.Clamp(screen.Height / 1080f, 0.75f, 2.5f) * Math.Clamp(userScale, 0.6f, 2f);

        if (corner == "hidden" && !SettingsTab.Active) corner = "topRight";   // no Mods tab: the button is the only way in
        if (corner != "hidden")
        {
            float bw = 84 * s, bh = 26 * s, m = 8 * s;
            (float x, float y) = corner switch
            {
                "topLeft" => (m, m),
                "bottomLeft" => (m, screen.Height - bh - m),
                "bottomRight" => (screen.Width - bw - m, screen.Height - bh - m),
                _ => (screen.Width - bw - m, screen.Height * 0.03f + 6 * s),   // under the FEEDBACK button
            };
            root.Children.Add(Node(x, y, bw, bh, Style(WindowState.Open ? "tabOn" : "launcher", s), UiNodeKind.Button, "MODS", actToggle));
        }
        if (WindowState.Open) root.Children.Add(Window(screen, s));
        return root;
    }

    static string OwnText(ModPage? p, string id, string fallback) =>
        p?.Settings.FirstOrDefault(x => x.Id == id) is { Kind: Kind.Choice } s && p.Value(s) is string v ? v : fallback;

    static double OwnNumber(ModPage? p, string id, double fallback) =>
        p?.Settings.FirstOrDefault(x => x.Id == id) is { Kind: Kind.Number } s && p.Value(s) is double v ? v : fallback;

    UiNode Window(UiRect screen, float s)
    {
        // Fit the window on small screens.
        s = Math.Min(s, Math.Min(screen.Width * 0.96f / 860, screen.Height * 0.92f / 700));
        float ww = 860 * s, wh = 700 * s;
        var win = Node((screen.Width - ww) / 2, (screen.Height - wh) / 2, ww, wh, Style("window", s), pickable: true);   // catches clicks so they do not reach the world

        win.Children.Add(Node(0, 0, ww, 44 * s, Style("header", s)));
        win.Children.Add(Node(10 * s, 0, ww - 80 * s, 44 * s, Style("title", s), UiNodeKind.Label, "Mod settings"));
        win.Children.Add(Node(ww - 42 * s, 7 * s, 32 * s, 30 * s, Style("button", s), UiNodeKind.Button, "X", actClose));

        float footer = 118 * s, top = 56 * s, avail = wh - top - footer - 8 * s;
        if (catalog.Pages.Count == 0)
        {
            win.Children.Add(Node(20 * s, top, ww - 40 * s, 30 * s, Style("text", s), UiNodeKind.Label, "No enabled mod has a settings.schema.json."));
            return win;
        }
        page = Math.Clamp(page, 0, catalog.Pages.Count - 1);
        var current = catalog.Pages[page];

        // The mods, one tab each (a long list scrolls to keep the open one in view).
        float tx = 12 * s, tw = 196 * s, pitch = 38 * s;
        int fit = Math.Max(1, (int)(avail / pitch));
        int first = Math.Clamp(page - fit / 2, 0, Math.Max(0, catalog.Pages.Count - fit));
        for (int i = first; i < Math.Min(catalog.Pages.Count, first + fit); i++)
        {
            var p = catalog.Pages[i];
            bool pending = p.Settings.Any(p.Pending);
            string label = p.Title + (p.Problems.Count > 0 ? " (!)" : pending ? " *" : "");
            win.Children.Add(Node(tx, top + (i - first) * pitch, tw, 34 * s, Style(i == page ? "tabOn" : "tab", s), UiNodeKind.Button, label, actTab,
                i.ToString(CultureInfo.InvariantCulture)));
        }

        float cx = 220 * s, cw = ww - cx - 12 * s;
        win.Children.Add(Node(cx, top, cw, avail, Style("panel", s)));
        win.Children.Add(Node(cx + 12 * s, top + 4 * s, cw - 24 * s, 30 * s, Style("section", s), UiNodeKind.Label, current.Title));
        string about = current.Problems.Count > 0 ? current.Problems[0] + (current.Problems.Count > 1 ? $" (+{current.Problems.Count - 1} more, see the log)" : "") : current.Description;
        if (about.Length > 0)
            win.Children.Add(Node(cx + 12 * s, top + 34 * s, cw - 24 * s, 22 * s, Style(current.Problems.Count > 0 ? "amber" : "muted", s), UiNodeKind.Label, about));

        Rows(win, current, cx, top + 62 * s, cw, avail - 62 * s, s, out int rowPages);
        Footer(win, current, ww, wh, footer, s, rowPages);
        return win;
    }

    /// <summary>A row of the list: a section title, a setting, or one option of a multi setting.</summary>
    sealed record Row(Setting Setting, string? Option = null);

    void Rows(UiNode win, ModPage p, float cx, float y0, float cw, float height, float s, out int pages)
    {
        var rows = new List<Row>();
        foreach (var setting in p.Settings)
        {
            rows.Add(new Row(setting));
            if (setting.Kind == Kind.Multi) rows.AddRange(setting.Options.Select(o => new Row(setting, o.Value)));
        }
        float pitch = 36 * s, h = 30 * s;
        int fit = Math.Max(1, (int)(height / pitch));
        pages = Math.Max(1, (rows.Count + fit - 1) / fit);
        rowPage = Math.Clamp(rowPage, 0, pages - 1);

        float lx = cx + 8 * s, lw = cw * 0.44f, nx = lx + lw + 6 * s, nw = 104 * s, kx = nx + nw + 6 * s, kw = cx + cw - 8 * s - kx;
        string sel = Selected;
        int index = 0;
        foreach (var row in rows.Skip(rowPage * fit).Take(fit))
        {
            float y = y0 + index++ * pitch;
            var st = row.Setting;
            if (st.Kind == Kind.Header)
            {
                win.Children.Add(Node(lx, y + 4 * s, cw - 16 * s, h, Style("section", s), UiNodeKind.Label, st.Label));
                win.Children.Add(Node(lx, y + h + 2 * s, cw - 16 * s, 1 * s, Style("line", s)));
                continue;
            }
            bool isSel = st.Id == sel;
            if (row.Option is { } option)
            {
                bool on = ((string[])p.Value(st)).Contains(option, StringComparer.OrdinalIgnoreCase);
                win.Children.Add(Node(lx, y, lw + nw + 6 * s, h, Style(isSel ? "rowSubSel" : "rowSub", s), UiNodeKind.Button, st.OptionLabel(option), actSelect, st.Id));
                win.Children.Add(Node(kx, y, 96 * s, h, Style(on ? "on" : "off", s), UiNodeKind.Button, on ? "On" : "Off", actOption, st.Id + "|" + option));
                continue;
            }
            win.Children.Add(Node(lx, y, lw, h, Style(isSel ? "rowSel" : "row", s), UiNodeKind.Button, st.Label, actSelect, st.Id));
            (string note, string tone) = p.Pending(st)
                ? (st.Applies == Applies.Load ? "next load" : "restart needed", "amber")
                : (st.Applies switch { Applies.Load => "on load", Applies.Restart => "restart", _ => "" }, "muted");
            if (note.Length > 0) win.Children.Add(Node(nx, y, nw, h, Style(tone, s), UiNodeKind.Label, note));
            Control(win, p, st, kx, y, kw, h, s);
        }
    }

    void Control(UiNode win, ModPage p, Setting st, float x, float y, float w, float h, float s)
    {
        object value = p.Value(st);
        float b = 30 * s, gap = 4 * s;
        switch (st.Kind)
        {
            case Kind.Toggle:
                bool on = value is true;
                win.Children.Add(Node(x, y, 96 * s, h, Style(on ? "on" : "off", s), UiNodeKind.Button, on ? "On" : "Off", actFlip, st.Id));
                break;
            case Kind.Number:
                bool big = st.Steps > 20;
                double v = (double)value;
                float vx = x + (big ? 2 * (b + gap) : b + gap), vw = w - (big ? 4 * (b + gap) : 2 * (b + gap));
                if (big) win.Children.Add(Node(x, y, b, h, Style("button", s), UiNodeKind.Button, "<<", actStep, st.Id + "|-10"));
                win.Children.Add(Node(vx - b - gap, y, b, h, Style("button", s), UiNodeKind.Button, "-", actStep, st.Id + "|-1"));
                win.Children.Add(Node(vx, y, vw, h, Style("value", s), UiNodeKind.Label, st.Show(value)));
                win.Children.Add(Node(vx + vw + gap, y, b, h, Style("button", s), UiNodeKind.Button, "+", actStep, st.Id + "|1"));
                if (big) win.Children.Add(Node(vx + vw + gap + b + gap, y, b, h, Style("button", s), UiNodeKind.Button, ">>", actStep, st.Id + "|10"));
                break;
            case Kind.Choice:
                win.Children.Add(Node(x, y, b, h, Style("button", s), UiNodeKind.Button, "<", actCycle, st.Id + "|-1"));
                win.Children.Add(Node(x + b + gap, y, w - 2 * (b + gap), h, Style("value", s), UiNodeKind.Label, st.Show(value)));
                win.Children.Add(Node(x + w - b, y, b, h, Style("button", s), UiNodeKind.Button, ">", actCycle, st.Id + "|1"));
                break;
            case Kind.Multi:
                int count = ((string[])value).Length;
                win.Children.Add(Node(x, y, w, h, Style("muted", s), UiNodeKind.Label, $"{count} of {st.Options.Count} on"));
                break;
        }
    }

    void Footer(UiNode win, ModPage p, float ww, float wh, float footer, float s, int rowPages)
    {
        float fy = wh - footer, x = 14 * s, width = ww - 28 * s;
        win.Children.Add(Node(x, fy, width, 1 * s, Style("line", s)));

        // Help for the selected setting, wrapped by an estimate of the font's width.
        if (Find(p, Selected) is { } st)
        {
            string when = st.Applies switch
            {
                Applies.Live => "Takes effect at once.",
                Applies.Load => "Takes effect when you next load a save or start a new game.",
                _ => "Takes effect after you restart the game.",
            };
            string text = $"{st.Label}: {(st.Help.Length > 0 ? st.Help.TrimEnd() + " " : "")}{when} Default: {st.Show(st.Default)}.";
            int chars = Math.Max(30, (int)(width / (7.4f * s)));
            var lines = ModPage.Wrap(text, chars).ToList();
            if (lines.Count > 2) lines = [lines[0], lines[1].Length > chars - 3 ? lines[1][..(chars - 3)] + "..." : lines[1] + "..."];
            for (int i = 0; i < lines.Count; i++)
                win.Children.Add(Node(x, fy + 8 * s + i * 22 * s, width, 22 * s, Style("help", s), UiNodeKind.Label, lines[i]));
        }

        // The status line: the last action for a few seconds, else what still waits for a load or a restart.
        string line = "";
        string tone = "muted";
        if (Clock.Elapsed.TotalSeconds < statusUntil) { line = status; tone = statusColour == Bad ? "bad" : "muted"; }
        else
        {
            int restart = 0, load = 0;
            foreach (var page in catalog.Pages)
                foreach (var setting in page.Settings.Where(page.Pending))
                    if (setting.Applies == Applies.Restart) restart++; else load++;
            var parts = new List<string>();
            if (restart > 0) parts.Add($"{restart} change(s) wait for a game restart");
            if (load > 0) parts.Add($"{load} for the next load");
            if (parts.Count > 0) { line = string.Join(", ", parts) + "."; tone = "amber"; }
            else line = "Changes are saved to each mod's settings file as you make them.";
        }
        win.Children.Add(Node(x, fy + 54 * s, width, 20 * s, Style(tone, s), UiNodeKind.Label, line));

        float by = fy + 80 * s, bh = 30 * s;
        bool armed = Clock.Elapsed.TotalSeconds < resetArmedUntil;
        win.Children.Add(Node(x, by, 190 * s, bh, Style(armed ? "off" : "button", s), UiNodeKind.Button, armed ? "Click again to reset" : "Reset to defaults", actReset));
        win.Children.Add(Node(ww - x - 100 * s, by, 100 * s, bh, Style("button", s), UiNodeKind.Button, "Close", actClose));
        if (rowPages > 1)
        {
            float px = ww / 2 - 150 * s;
            win.Children.Add(Node(px, by, 90 * s, bh, Style("button", s), UiNodeKind.Button, "< Prev", actRows, "-1"));
            win.Children.Add(Node(px + 96 * s, by, 108 * s, bh, Style("value", s), UiNodeKind.Label, $"Page {rowPage + 1} of {rowPages}"));
            win.Children.Add(Node(px + 210 * s, by, 90 * s, bh, Style("button", s), UiNodeKind.Button, "Next >", actRows, "1"));
        }
    }
}
