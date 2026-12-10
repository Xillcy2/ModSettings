MOD SETTINGS - a code mod for Meitou (Kenshi)
=============================================

Every mod's settings in the game's own Settings screen. No more editing files in Notepad and restarting.

USE
---
- Press Esc, open Settings, and pick the "Mod settings" tab (the last tab, after Mods). On the
  0.16.1 nightlies, whose Settings screen has a "Mod settings" tab of its own, it is called
  "Data mod settings".
- Each mod is a group you can open and close. Its settings use the same switches, sliders
  and lists as the rest of the Settings screen; click a slider's number to type a value.
- A changed setting turns brass with a Reset link; a mod's Reset link resets the whole mod.
- Every change is saved to that mod's own settings file at once. Under each setting it says
  when it takes effect: at once (nothing said), when you next load a save, or after a restart.
- If a future Meitou changes its Settings screen so the tab can't be added, a MODS button
  appears on the play screen instead (top right) and opens a window with the same settings.
  You can also turn that button on yourself (Mod Settings > Extra MODS button), or use the
  F10 row "Mod settings: open or close the window".

Mods that show up: any enabled mod with a settings.schema.json in its folder. Today:
Who Is Talking, Mining Limits, Last Stand, and this mod.

DATA MODS (with a profile pack)
-------------------------------
With the Mod Settings Profiles pack, data mods (UWE and 400+ others) get multipliers under
"Data mods" in the tab: squad size, raids, NPC skills, prices, research, building and more,
plus presets. These are written into this mod's own data file, so:
  - keep Mod Settings LAST in your mod list;
  - the changes take effect when the game next starts.
Your values are kept in %LOCALAPPDATA%\Meitou\ModSettings\profiles.

REQUIREMENTS
------------
- Meitou with code-mod API 1: the 0.16.1 nightlies, 0.17.0 and 0.17.1, and the 0.17.2 nightlies
  (from 0.17.2-nightly.20261109, which reorganised the game's files). One package holds a build
  for each kind of game; the right one loads by itself.

INSTALL
-------
1. Close the Meitou launcher completely.
2. Copy the ModSettings folder into  <Steam>\steamapps\common\Kenshi\mods\
3. Open the launcher, tick ModSettings, press Play and allow its code.
   Older launchers don't ask: add "ModSettings" to "trustedCodeMods" in
   %LOCALAPPDATA%\Meitou\meitou.user.json.
4. The log shows "ModSettings: Mods tab added to Settings after Mods" and "ModSettings: ready: ..." when it loaded.

FOR MOD AUTHORS
---------------
See for-mod-authors\README.md: describe your settings in a settings.schema.json, and copy
LiveSettings.cs into your mod to get changes while the game runs.
