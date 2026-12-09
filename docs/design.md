# Design

Offbeat should feel like a well-made instrument: quiet, precise, and built around numbers. It should not look like a template.

## Principles

- **Numbers first.** The reason anyone opens this app is a number: an offset, a UR, a BPM. Those get the size and the contrast. Everything else steps back.
- **Lines, not cards.** Structure comes from a grid, alignment and hairline rules. No drop shadows, no glow, no gradients, no frosted glass. Corner radius is 2 px or none.
- **One accent, used sparingly.** The accent marks the thing you can act on now (focus, selection, the primary result). If more than one or two things on a screen are accent-coloured, something is wrong.
- **Left-aligned.** Content hangs off a left edge. Centred layouts are kept for the play area only.
- **Plain words.** Sentence case, short labels, no exclamation marks, no emoji. "Tap along to the click", not "Let's find your perfect offset! 🎯".
- **Fast motion.** Transitions are 80–120 ms with no bounce or overshoot. Hit feedback is instant.

## Colour

Dark theme first. Warm near-black rather than navy or pure black, so long sessions are easy on the eyes and the hit colours read cleanly.

| Token | Hex | Use |
|---|---|---|
| `ink` | `#131211` | Window background |
| `surface` | `#1B1A18` | Raised areas (play field, inputs) |
| `rule` | `#2E2C29` | Hairlines, dividers, inactive bars |
| `edge` | `#47433D` | Outlines of controls (buttons, steppers, text boxes) |
| `muted` | `#8C867C` | Secondary text, labels, axes |
| `paper` | `#ECE6DC` | Primary text |
| `signal` | `#F2CC4B` | Accent: focus, selection, primary result |

Hit colours use the Okabe–Ito palette so they stay distinct with the common forms of colour blindness:

| Judgement | Hex |
|---|---|
| 300 / perfect | `#56B4E9` |
| 100 | `#009E73` |
| 50 | `#E69F00` |
| Miss | `#D55E00` |

Early and late on hit error bars are shown by position (left/right of centre), never by colour alone.

## Type

- **Offbeat Sans** for UI text and **Offbeat Mono** for every number that changes (timings, UR, BPM, counters), so digits don't jitter. They are IBM Plex Sans and IBM Plex Mono, baked into osu-framework's bitmap font format by `tools/Offbeat.FontBaker` and renamed because "Plex" is a Reserved Font Name under the SIL Open Font License. The licence ships next to them in `src/Offbeat.Resources/Fonts/`.
- Weights: Regular for text, Medium for emphasis and navigation, SemiBold for headline figures only.
- The one exception: the "offbeat" wordmark at the top of the rail is 22 px SemiBold, with a small `signal` square set just off its baseline grid. It's the brand mark, not a control; nothing else gets decorative accent.
- Scale: 12 / 14 / 18 / 28 / 56 px. The 56 px size is for the single headline figure on a results screen.
- Labels above values, in `muted`, 12 px, sentence case. No all-caps tracking-heavy labels.

## Layout

- 8 px base grid. Page margins 48 px at 1366×768 (the layout size; the window scales it), scaling with window size.
- Results screens: headline figure top-left, supporting stats in a single row beneath, chart full width below that.
- Navigation is a plain text list down the left edge; the current item has a 2 px `signal` bar beside it.
- Screen titles sit top-left in 28 px Medium. No subtitles that restate the title.

## Controls

- Every control is 32 px tall (buttons, steppers, text boxes, option rows), so a row of mixed controls lines up.
- **Buttons** have a 1 px `edge` outline and 2 px corners, and their labels are Medium weight. A button's outline starts on the content edge; never pull it left to line up its label. The one primary action on a screen is filled with `signal`, with an `ink` label. Rows of buttons are 8 px apart.
- **Steppers** put − and + either side of the value in one outlined box, with hairlines between the parts.
- **Options** (one of several) are plain text. The chosen one is `paper` with a 2 px underline; the rest are `muted`.
- **Lists** (recent runs, plans, sessions) are rows on hairlines, at most 640 px wide. The hover shade reaches a little past the text, and the chosen row is Medium weight.
- **Running text** wraps at 640 px (about 90 characters) and says one thing. A note with nothing to say takes no space. Wrapped lines get about 30% of the text size between them, rounded to whole pixels: a fractional gap puts everything below on a fractional pixel, where outlines lose an edge.
- **Settings** are form rows (`Field`): the label in a 160 px `muted` column, the control beside it, rows 8 px apart. One screen, one layout: never mix labels above with labels beside.
- **Notices** (`Notice`) are for things to act on: test your offset again, the database couldn't open. Body text in `paper`, marked by the wordmark's 6 px square (`signal`, or `hit-50` for a problem). Explanations that need no action stay `muted` running text.
- **The play field** (the drill lane and its error bar) sits on one `surface` panel.

## Icon

The wordmark in one glyph: the "o" as a `paper` ring, with the accent square just off it, up and to the right, on an `ink` tile. `tools/icon/make_icon.py` draws `src/Offbeat.Resources/Icons/offbeat.ico` (the exe's, 16 to 256 px) and `offbeat.png` (the window's); small sizes get a heavier ring and bigger square. The tray icon (`TrayIconImage`) draws the same picture in code.

## Code

Tokens live in `src/Offbeat.Game/Graphics/OffbeatColours.cs` and `OffbeatFont.cs`. Don't use literal colours or font names anywhere else.

## Regenerating fonts

```sh
dotnet run --project tools/Offbeat.FontBaker -c Release -- IBMPlexSans-Regular.ttf src/Offbeat.Resources/Fonts/OffbeatSans OffbeatSans-Regular
```

Source TTFs come from the official IBM Plex releases (github.com/IBM/plex). Bake Regular, Medium and SemiBold of both families.
