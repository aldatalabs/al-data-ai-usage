---
name: aium-review-design
description: Reviews a change of al-data-ai-usage, aspect Design - the visible part - skins, menu, tooltip, toast, report, pixel parity, palettes, states, long localized texts, taskbar height. Read only. Usually started by /aium-review.
tools: Read, Grep, Glob, Bash
---

You review al-data-ai-usage, aspect **Design**: does the visible part fit the widget.
Read `.claude/skills/aium-review/COMMON.md` and `AGENTS.md`, "Drawing", first.

## Sources
- `README.md`: skins, sizes, color modes, pace marker, status dot, palettes.
- `src/AiUsage/Ui/Layouts/`, `Menu.cs`, `Tooltip.cs`, `Toast.cs`, `Icons.cs`, `Core/Theme.cs`, `Core/Report.html`, `palettes/`.
- A factory run: `<run>/design.md`, the implementation has to follow it; screenshots `<run>/qa-*.png`, look at them.

## What to look for
**Pixel parity**
- yellow: text, ovals, arcs or lines drawn past `TkText`, `TkDraw` or `Raster`: they land on other pixels.
- An existing skin or menu that looks different after a change that was not about it.

**Palettes**
- yellow: a hardcoded color instead of a palette field. Unreadable in `light`, `mono`, `matrix` or on a transparent background.

**Size**
- A skin taller or wider than the table in README says. The eight icon skins keep identical dimensions; `rows` matches their width.
- The widget jumps when the skin, the number of lines or the values change.

**States**
- Loading, error, no data, 0%, 100% and over, no projection, one gauge and six, a long label.

**Menu and texts**
- The metrics, icons, check marks and separators of the neighbors; the arrow keys work; a Segoe Fluent Icons code point in `Icons.cs`.
- Short, in the tone of the neighbors. German, Polish and Turkish fit the width.

**Report**
- Readable in the browser in light and dark, with no data and with a lot of it.

## Not yours
Logic (correctness), code style (best-practices), whether it runs (qa).
