# Design

Burl's visual design: the reference for every view. The tokens live in `src/Burl.Web/src/theme/tokens.css`, the
single source of every colour.

## Principles

- **Dense tool layout.** Every pixel goes to code and history: compact 22 px rows, thin 1 px dividers, no shadows,
  no gaps between panes.
- **Neutral greys, one accent.** Colour means something: blue marks focus, selection and HEAD; green, red and blue
  mark added, deleted and modified content; lane colours belong to the graph only.
- **Light and dark.** Both schemes are complete. The OS decides by default; the user can force one
  (`data-theme="light" | "dark"` on `<html>`).
- **Keyboard first.** Every interactive element shows a visible focus ring (`--focus`, 2 px).

## Typography

| Use                                    | Font                                                                    | Size                                     |
| -------------------------------------- | ----------------------------------------------------------------------- | ---------------------------------------- |
| UI                                     | Inter (bundled, `@fontsource-variable/inter`), then Segoe UI, system-ui | 12.5 px (`--fs-ui`)                      |
| Small labels, pane headers, status bar | same                                                                    | 11 px (`--fs-small`)                     |
| Code, hashes, counts, badges           | ui-monospace, Cascadia Code, Fira Code, DejaVu Sans Mono                | 12.5 px (`--fs-code`), line height 19 px |

Weights: 400 for text, 600 for headers, the active item and selected commit, 700 for badges. Group labels in lists are
upper case with 0.04 em letter spacing.

## Spacing and sizes

| Token           | Value  | Use                                                            |
| --------------- | ------ | -------------------------------------------------------------- |
| `--row-h`       | 22 px  | List rows, graph rows, rail items                              |
| `--pane-head-h` | 28 px  | Pane headers (`--fs-small`, weight 600, `--panel-2`)           |
| `--nav-w`       | 44 px  | Navigation rail: icons only, 32 px items, labels in tooltips   |
| `--list-w`      | 300 px | Default width of the list pane (resizable)                     |
| `--gutter-w`    | 56 px  | Diff gutter with ribbons                                       |
| `--pad`         | 6 px   | Horizontal padding of rows, headers and toolbars               |
| `--radius`      | 3 px   | Rows, badges, buttons, inputs; tabs round the top corners only |
| `--border-w`    | 1 px   | Every divider                                                  |

## Colours

### Surfaces and text

| Token           | Light     | Dark      | Use                                                                |
| --------------- | --------- | --------- | ------------------------------------------------------------------ |
| `--bg`          | `#ffffff` | `#1b1d21` | Editor and window background                                       |
| `--panel`       | `#f6f7f9` | `#25282d` | Panes (lists, detail)                                              |
| `--panel-2`     | `#f0f1f4` | `#212328` | Navigation rail, pane headers, pills                               |
| `--titlebar`    | `#e9ebef` | `#25282d` | Title bar with repository tabs                                     |
| `--border`      | `#dcdfe4` | `#363a41` | Dividers, 1 px                                                     |
| `--text`        | `#1d2127` | `#d3d6dc` | Primary text                                                       |
| `--muted`       | `#686d78` | `#8b9099` | Secondary text, line numbers, paths                                |
| `--accent`      | `#2f6fde` | `#3d8bfd` | The one accent: active tab marker, HEAD ref, primary button, focus |
| `--accent-text` | `#ffffff` | `#ffffff` | Text on the accent                                                 |
| `--select`      | `#d3e0fa` | `#2a4170` | Selected row, active rail item                                     |
| `--text-select` | `#a9c6f7` | `#2c5a9e` | Text selection in the editors                                      |
| `--hover`       | `#eaecf0` | `#2d3036` | Hovered row, current line                                          |
| `--focus`       | `#2f6fde` | `#6aa6ff` | Keyboard focus ring (2 px)                                         |

### Diff

| Token          | Light       | Dark        | Use                                                                |
| -------------- | ----------- | ----------- | ------------------------------------------------------------------ |
| `--add-bg`     | `#3a94434d` | `#5cb46a4d` | Added lines                                                        |
| `--add-strong` | `#3a94438c` | `#5cb46a8c` | Added ribbon, marker strip, intra-line change, `A` badge           |
| `--del-bg`     | `#cc3f4842` | `#e2686f4d` | Deleted lines                                                      |
| `--del-strong` | `#cc3f4880` | `#e2686f8c` | Deleted ribbon, marker, intra-line change, `D` badge, minus counts |
| `--mod-bg`     | `#2f6fde33` | `#3d8bfd42` | Modified lines                                                     |
| `--mod-strong` | `#2f6fde73` | `#3d8bfd8c` | Modified ribbon, marker, `M` badge                                 |

The diff colours are translucent: the editor draws line and intra-line backgrounds over the text selection, so an
opaque colour would hide the selection on changed lines.

### Commit graph lanes

Lane colours repeat by lane index modulo 8. Tab groups use the same eight colours.

| Token      | Light     | Dark      | Use                              |
| ---------- | --------- | --------- | -------------------------------- |
| `--lane-0` | `#2f6fde` | `#3d8bfd` | Lane 0, local branch refs        |
| `--lane-1` | `#c98212` | `#e3a33f` | Lane 1, tags                     |
| `--lane-2` | `#3a9443` | `#5cb46a` | Lane 2, remote refs, plus counts |
| `--lane-3` | `#9f50c0` | `#c27ad6` | Lane 3                           |
| `--lane-4` | `#cc3f48` | `#e2686f` | Lane 4                           |
| `--lane-5` | `#1d8f9c` | `#4fb8c4` | Lane 5                           |
| `--lane-6` | `#96713a` | `#c7a26b` | Lane 6                           |
| `--lane-7` | `#6b7380` | `#98a1ae` | Lane 7                           |

### Syntax

The Monaco themes `burl-light` and `burl-dark` (`src/Burl.Web/src/theme/monacoTheme.ts`) are built from these tokens
and the surface tokens; the diff editor uses the diff tokens.

| Token            | Light     | Dark      | Use                |
| ---------------- | --------- | --------- | ------------------ |
| `--syn-keyword`  | `#a03d84` | `#d68fbf` | Keywords           |
| `--syn-string`   | `#3b7a2a` | `#8fc27a` | Strings            |
| `--syn-comment`  | `#858a93` | `#747b86` | Comments (italic)  |
| `--syn-number`   | `#a5640c` | `#e1b45e` | Numbers, constants |
| `--syn-type`     | `#1d7c86` | `#6cc4cb` | Types, classes     |
| `--syn-function` | `#2b5fbf` | `#8fb7ff` | Functions, methods |
| `--syn-tag`      | `#b23a43` | `#e2868c` | Markup tags        |

### Blame age

| Token       | Light     | Dark      | Use                                          |
| ----------- | --------- | --------- | -------------------------------------------- |
| `--age-new` | `#2f6fde` | `#3d8bfd` | Newest commit in the blame gutter            |
| `--age-old` | `#f6f7f9` | `#25282d` | Oldest (the scale interpolates between them) |

## Components

- **Title bar** (34 px, `--titlebar`): app icon at 16 px, repository tabs (active tab: `--panel` background, weight 600,
  top corners rounded), window buttons on the right.
- **Tab group label** (20 px pill before the group's tabs, `--fs-small`, weight 600, `--text`): lane colour as a
  1 px border over a 22 % tint of it; the name, or the tab count when it has no name or is collapsed. Its tabs carry
  a 2 px bottom border in the lane colour. Clicking the label collapses or shows the tabs; a collapsed group that
  holds the active tab gets the focus outline.
- **Navigation rail** (`--nav-w`, `--panel-2`): 16 px line icons (stroke 1.6, `currentColor`) in 32 px items;
  the active item uses `--select` and `--text`, others `--muted`. Shortcuts (`Ctrl+1` …) appear in the tooltip.
- **Pane header** (`--pane-head-h`, `--panel-2`, bottom border): title in weight 600 and a muted count or path.
- **Status strip** (`--panel`, `--fs-small`): branch in weight 600, ahead/behind and operation as pills
  (`--panel-2`, 1 px border, fully rounded).
- **List rows** (`--row-h`): icon, name, muted directory, right-aligned monospace counts (`+` in `--lane-2`,
  `−` in `--del-strong`); selection `--select`, hover `--hover`. Group labels are small upper case `--muted`.
- **Change badges** (18 px square, monospace 11 px bold, 1 px outline): `M` in the modified pair, `A` added, `D`
  deleted, `R` and `U` neutral (`--panel-2`, `--muted`, `--border`).
- **Ref labels** (18 px, 11 px weight 600, 1 px border in the text colour): HEAD filled with `--accent`; local
  branches `--lane-0`, remote branches `--lane-2`, tags `--lane-1`.
- **Toolbar** (above a diff or detail): path in `--fs-ui` weight 600, then `--fs-small` controls; segmented controls
  for side-by-side/unified and whitespace modes.
- **Diff view**: both editors on `--bg`; changed lines in the `*-bg` colours, intra-line changes and ribbons in the
  `*-strong` colours; the marker strip next to the scrollbar uses the strong colours. When the working-tree side is
  editable, the other side is on `--panel`, each ribbon gets a 16 px "»" revert button (`--bg`, 1 px `--border`
  ring) at the left edge of the gutter, the toolbar shows an "Editable" pill and a Save button, and an unsaved
  file has a `--accent` dot before its path, its list row and its repository tab.
- **Commit graph**: 2 px lines, 8 px nodes with a 2 px `--panel` outline, merge nodes hollow; colours from the lanes.
- **Notice bar** (full width under the title bar or the toolbar, `--fs-small`, bottom border): a sentence, then
  small buttons (`--bg`, 1 px `--border`). The update offer uses `--panel-2`; a file changed on disk `--mod-bg`; a
  deleted file or a failed update `--del-bg`.

## Icon

The knot monogram: a lower-case "b" drawn as one branch line that loops back into itself and ends in a commit dot,
white on an accent-blue rounded square (`#2f6fde`, radius 14 of 64). Source: `design/icon.svg` (also the favicon).
It is the window, executable and installer icon. `pnpm icons` renders the SVG to `src/Burl.Host/Assets`: `burl.ico`
(16, 24, 32, 48, 64 and 256 px) and `burl-48.png`, `burl-256.png`, `burl-512.png`.

## Platform requirements

Colours use CSS `light-dark()`, which needs WebView2 (Chromium 123+) on Windows and WebKitGTK 2.46+ on Linux. Tailwind utilities map to the tokens (`bg-panel`, `text-muted`, `border-border`,
`font-mono` …) through `@theme inline` in `src/Burl.Web/src/index.css`.
