# Kai-FXBar

Ctrl+Space popup for Premiere Pro 2026 (25.6+): type to find a video effect, audio effect or video transition and press Enter to apply it.

Two parts:
- `plugin/`: UXP plugin, loaded at Premiere start-up. Reads the effect/transition catalogue, searches, applies (one Undo step per apply). Also has a panel (Window > UXP Plugins > Kai-FXBar).
- `helper/`: Kai-FXBar Helper (C# 5, .NET Framework). Catches Ctrl+Space only while Premiere is in front, shows the popup, talks to the plugin over a WebSocket on 127.0.0.1:47321.

Behaviour:
- Effects go to every selected clip of the matching kind.
- Transitions go to both edges of the selected video clips; with nothing selected, to the cut under the playhead on each video track.
- Search: name, prefix, first letters (`w s`, `gb`), filters `v:` `a:` `t:`; Tab cycles the filter. Alt+F favourite, Alt+H hide, Alt+A show hidden, Esc close.

Install / update: `pwsh scripts/install.ps1` (plugin via Adobe UPIA, helper to `%LOCALAPPDATA%\Kai-FXBar`, auto-start shortcut in the Startup folder). Tests: `npm test`.
Logs: `%APPDATA%\Adobe\UXP\PluginsStorage\PPRO\26\External\com.kai.fxbar\PluginData\`.
Uninstall: delete the Startup shortcut "Kai-FXBar Helper", quit the helper from the tray, run UPIA `/remove Kai-FXBar`.
