# Kai-FXBar

UXP panel for Premiere Pro 2026 (25.6+): type to find a video effect, audio effect or video transition and press Enter to apply it.

- Effects go to every selected clip of the matching kind (one Undo step).
- Transitions go to both edges of the selected video clips; with nothing selected, to the cut under the playhead on each video track.
- Search: name, prefix, first letters (`w s`, `gb`), filters `v:` `a:` `t:`; Tab cycles the filter.
- Alt+F favourite, Alt+H hide, ⊘ shows hidden items, ⟳ reloads the catalog, ? writes `diagnose.json`.

Build and install: `npm run install-plugin` (then restart Premiere). Tests: `npm test`.
Logs and diagnostics: `%APPDATA%\Adobe\UXP\PluginsStorage\PPRO\26\External\com.kai.fxbar\PluginData\`.
