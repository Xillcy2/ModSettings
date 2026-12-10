# Adding your mod to the Mod Settings window

Mod Settings shows a page for every enabled mod whose folder has a `settings.schema.json`. Your mod needs no reference
to Mod Settings and works the same without it.

## 1. Describe your settings: `settings.schema.json`

Put it in your mod's folder, beside your settings file.

```json
{
  "title": "Mining Limits",
  "description": "Ore deposits run dry and refill over time.",
  "file": "MiningLimits.settings.json",
  "settings": [
    { "type": "header", "label": "Deposits" },
    { "id": "capacity", "label": "Ore per deposit", "type": "number", "integer": true,
      "min": 10, "max": 2000, "step": 10, "default": 100, "applies": "live",
      "help": "How much ore one deposit holds before it runs dry." },
    { "id": "naturalRocks", "label": "Natural rocks", "type": "toggle", "default": true, "applies": "live" },
    { "id": "mode", "label": "Strictness", "type": "choice", "default": "normal", "applies": "load",
      "options": [ { "value": "light", "label": "Light" }, "normal", "strict" ] },
    { "id": "resources", "label": "Resources", "type": "multi", "default": ["iron", "copper"], "applies": "live",
      "options": ["iron", "copper", "carbon", "stone"] }
  ]
}
```

Page fields (all optional): `title` (default: the mod name), `description` (one line under the title), `file` (default
`<ModName>.settings.json`), `fileComments` (`true` writes each setting's help as a `//` comment above it; it is also
on when your file already has comments).

Setting fields:

| Field | For | Meaning |
|---|---|---|
| `id` | all but header | The key in your settings file. Letters, digits and `_ - .` are safe. |
| `label` | all | What the row says. Keep it short (about 30 characters). |
| `type` | all | `toggle` (true/false), `number`, `choice` (one of `options`), `multi` (any of `options`, saved as a list), `header` (a section title). Left out, it is guessed from `default`. |
| `default` | all but header | Used when your file has no value, and by "Reset to defaults". |
| `applies` | all but header | `live`: your mod takes the new value while the game runs (see step 2). `load`: when a save is next loaded or a new game starts. `restart`: when the game next starts. **Left out: `restart`** (the honest answer for a mod that reads its file only at start). |
| `help` | all | Shown under the list when the row is clicked. |
| `min`, `max`, `step`, `integer`, `unit` | number | The range, the step of the − / + buttons (a range of more than 20 steps also gets << / >> for 10 steps), whole numbers only, and text after the value (`" days"`). |
| `options` | choice, multi | Strings, or `{ "value": ..., "label": ... }` to show a different word than the one saved. |

Mistakes in the schema show on your mod's page (marked `(!)`) and in the game log; the rest of the page still works.

## 2. Values in your settings file

The window writes your settings file every time a value changes: the schema's keys in order, then any other keys your
file had, untouched. Your mod reads the file at start as it always has, so `restart` settings need nothing more.

## 3. Live changes (only for `live` and `load` settings)

Copy `LiveSettings.cs` into your mod. Then, once a tick or once a frame, ask for changes and apply them:

```csharp
// In your IMod: keep the context, then
internal static void CheckLive()
{
    if (Context is not { } c || LiveSettings.Changed(c.Name) is not { } json) return;
    Options = JsonSerializer.Deserialize<Settings>(json, yourJsonOptions) ?? Options;
}
```

`Changed` returns the values **in effect**: a `live` setting's current value, a `load` setting's value from when the
world was last built, a `restart` setting's value from game start. So you can always apply the whole object, and a
setting never takes effect earlier than its `applies` says.

Where to call it:
- Settings that only change what is drawn: once a frame (for example in a UI or name-tag pass).
- Settings that change the world: at the start of a tick, in your system's `Inputs` step (serial), never from a UI
  callback. The window runs outside the game tick; applying values mid-tick from another thread breaks saves and fails
  `meitou-tools mod-check`.

## How it finds your mod

At start it reads `data/mods.cfg` and finds each enabled mod's folder the way the game does (local `mods/` folders and
Workshop items). The values reach your mod in memory under `Meitou.ModSettings:<your mod name>` (and your code mod
`id` from `meitou.json`, if different), as a new string on every change.

## 4. Profiles for data mods (packs)

A data mod has no code to read settings, so its settings are written into the game data instead. Any enabled mod can
carry profiles in `modsettings-profiles/*.json` and presets in `modsettings-presets/*.json` (the Mod Settings Profiles
pack is one). A profile is a schema with `"mod"` naming its target and number settings with `"scale"` rules:

```json
{
  "mod": "Universal Wasteland Expansion",
  "title": "Universal Wasteland Expansion (UWE)",
  "settings": [
    { "id": "squadSize", "label": "Squad size", "type": "number", "min": 0.25, "max": 4, "step": 0.05, "default": 1, "unit": "x",
      "help": "How many people are in UWE's squads.",
      "scale": [
        { "record": "SQUAD_TEMPLATE", "refs": ["squad", "squad2"], "values": [0, 1], "round": "count" },
        { "record": "SQUAD_TEMPLATE", "ints": ["num random chars", "num random chars max"], "round": "count" }
      ] }
  ]
}
```

A scale rule names a record type (`FcsRecordType` names) and `ints`, `floats` or `refs` fields (for `refs`, `values` picks
v0/v1/v2), with `round` (`count`: never below 1 when it was 1 or more; `int`; `none`), optional `min`, `max` and
`positiveOnly`. The setting's value multiplies the target mod's own values: records it creates, and values it changes
in other files' records (copies are left out). When a mod later in the load order sets a value differently, that value
is left alone. The result is written into Mod Settings' own `.mod` file, which is why Mod Settings must load last;
scale settings are always `restart`. A mod with its own `settings.schema.json` is never given a profile.

A preset: `{ "name": "Harder world", "description": "...", "values": { "*": { "squadSize": 1.25 }, "Some Mod": { "raidChance": 2 } } }`
(`"*"` = every profile with that setting; named mods after it).
