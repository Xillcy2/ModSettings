// LiveSettings.cs: copy this file into your Meitou code mod to get setting changes from the Mod Settings window while the game runs.
// Free to copy, change and ship (CC0). Your mod needs no reference to Mod Settings; without it installed, Changed() always returns null and your mod runs on its own settings file.

/// <summary>The values the Mod Settings window has in effect for your mod, handed over in memory (AppDomain data), as JSON.</summary>
static class LiveSettings
{
    static object? seen;

    /// <summary>
    /// Your settings as a JSON object when they changed since the last call (the first call returns the values at start); null when nothing changed
    /// or Mod Settings is not installed.
    /// The object has every key of your settings file, each at the value in effect now: a "live" setting's current value, a "load" setting's value
    /// when the world was last built, a "restart" setting's value when the game started. So it is always safe to apply the whole object.
    /// Cheap enough to call once a tick or once a frame; not thread-safe, so call it from one place.
    /// </summary>
    public static string? Changed(string modName)
    {
        object? now = System.AppDomain.CurrentDomain.GetData("Meitou.ModSettings:" + modName);
        if (now is not string json || ReferenceEquals(now, seen)) return null;
        seen = now;
        return json;
    }
}
