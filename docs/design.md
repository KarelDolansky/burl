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
in weight 600 and `--text`, with the count of their items as a pill on `--select`.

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

Settings → Appearance changes the sizes (`app/uiMetrics.ts` sets the properties on `<html>`). `--row-h`,
`--pane-head-h` and `--fs-small` grow with the UI font size (11 to 18 px); the comfortable density adds 6 px to the rows
and pane headers and 4 px to `--pad`. Columns of text are sized in `em`, so they grow with the font too.

## Colours

### Surfaces and text

| Token            | Light     | Dark      | Use                                                                                                                               |
| ---------------- | --------- | --------- | --------------------------------------------------------------------------------------------------------------------------------- |
| `--bg`           | `#ffffff` | `#1b1d21` | Editor and window background                                                                                                      |
| `--panel`        | `#f6f7f9` | `#25282d` | Panes (lists, detail)                                                                                                             |
| `--panel-2`      | `#f0f1f4` | `#212328` | Navigation rail, pane headers, pills                                                                                              |
| `--titlebar`     | `#e9ebef` | `#25282d` | Title bar with repository tabs                                                                                                    |
| `--border`       | `#dcdfe4` | `#363a41` | Dividers, 1 px                                                                                                                    |
| `--text`         | `#1d2127` | `#d3d6dc` | Primary text                                                                                                                      |
| `--muted`        | `#656a75` | `#8b9099` | Secondary text, line numbers, paths                                                                                               |
| `--muted-select` | `#565b66` | `#aeb3bd` | Secondary text on `--select` and the `--add-bg`, `--del-bg`, `--mod-bg` tints (their `bg-…` classes put it in place of `--muted`) |
| `--accent`       | `#2f6fde` | `#3d8bfd` | The one accent: active tab marker, HEAD ref, primary button, focus                                                                |
| `--accent-text`  | `#ffffff` | `#ffffff` | Text on the accent                                                                                                                |
| `--select`       | `#d3e0fa` | `#2a4170` | Selected row, active rail item                                                                                                    |
| `--text-select`  | `#a9c6f7` | `#2c5a9e` | Text selection in the editors                                                                                                     |
| `--hover`        | `#eaecf0` | `#2d3036` | Hovered row, current line                                                                                                         |
| `--focus`        | `#2f6fde` | `#6aa6ff` | Keyboard focus ring (2 px)                                                                                                        |

### Dark themes

The dark scheme comes in two themes (Settings → Appearance → Dark theme). **Graphite**, the default, keeps every
surface neutral grey (the values above). **Slate** (`theme/slate.css`, `data-dark-theme="slate"` on `<html>`) tints
the chrome blue-grey and leaves the editor, text, accent, selection and diff colours as they are, so code looks the
same in both and the panes stand apart from it:

| Token        | Slate     |
| ------------ | --------- |
| `--panel`    | `#1d2433` |
| `--panel-2`  | `#252e40` |
| `--titlebar` | `#161c29` |
| `--border`   | `#323c52` |
| `--hover`    | `#29324a` |
| `--muted`    | `#929bad` |
| `--age-old`  | `#1d2433` |

A theme overrides only dark values (its light halves repeat `tokens.css`) and gets its own Monaco theme. The token
tests check every theme for the contrast rules of this section.

### Accent colours

Settings → Appearance → Accent colour replaces the blue accent (`theme/accents.css`, `data-accent` on `<html>`): `--accent`,
`--accent-text`, `--select`, `--focus` and `--age-new`. The colours of added, deleted and modified lines and of the
graph lanes stay, because they carry a meaning of their own.

| Accent | Light     | Dark      |
| ------ | --------- | --------- |
| Blue   | `#2f6fde` | `#3d8bfd` |
| Teal   | `#0f7a85` | `#3fb3bd` |
| Green  | `#2b7a38` | `#55b368` |
| Violet | `#7a4fc4` | `#a98bf0` |
| Orange | `#a84f00` | `#f0953f` |
| Pink   | `#b83a78` | `#ec7fb0` |

### High contrast

`data-contrast="high"` on `<html>` (`theme/contrast.css`) has its own light and dark colours: black on white or white on
black, borders of at least 3:1, and one blue accent. It replaces the dark theme and the accent colour. Settings →
Appearance → Contrast turns it on; "Follow the system" uses `prefers-contrast: more`.

### Images

| Token         | Light     | Dark      | Use                                        |
| ------------- | --------- | --------- | ------------------------------------------ |
| `--chequer-1` | `#ffffff` | `#6d727b` | Squares behind images (`bg-chequer`), 8 px |
| `--chequer-2` | `#d5d9df` | `#5a5f68` | The other squares                          |

Black and white drawings on a transparent background both stay visible on them.

### Diff

| Token          | Light       | Dark        | Use                                                                    |
| -------------- | ----------- | ----------- | ---------------------------------------------------------------------- |
| `--add-bg`     | `#9ee89e59` | `#03531380` | Added lines                                                            |
| `--add-strong` | `#8bda8d73` | `#03571280` | Added ribbon, intra-line change                                        |
| `--add-mark`   | `#3a9443`   | `#3fb554`   | Added line bar, ribbon outline, marker strip, outline of the `A` badge |
| `--del-bg`     | `#ffafa959` | `#84181c80` | Deleted lines                                                          |
| `--del-strong` | `#ffa09c73` | `#a01d2380` | Deleted ribbon, intra-line change, minus counts                        |
| `--del-mark`   | `#cc3f48`   | `#f0606a`   | The same marks of deleted lines and the `D` badge                      |
| `--mod-bg`     | `#a1d4ff59` | `#0d439080` | Modified lines                                                         |
| `--mod-strong` | `#90c4ff73` | `#0a499880` | Modified ribbon, intra-line change                                     |
| `--mod-mark`   | `#2f7fd6`   | `#4d9bff`   | The same marks of modified lines and the `M` badge                     |

The `*-bg` and `*-strong` colours are translucent: the editor draws line and intra-line backgrounds over the text selection, so an
opaque colour would hide the selection on changed lines.

Code must stay readable on them, on `--bg` and on `--panel` (the read-only side), with the intra-line highlight
painted over the line background. Every syntax colour keeps 4.5:1 on a changed line and 3.5:1 under the highlight;
plain text keeps 7:1 on both. The colours therefore keep the background's lightness and show the change through
their hue: light tints in the light theme, dark saturated ones in the dark theme. The `*-mark` colours never lie under text, so they are
solid and bright: a 3 px bar before the code of a changed line shows the change at a glance. They keep 3:1 on `--bg`
and `--panel`. `tokens.test.ts` checks these ratios.

### Check states

| Token              | Light     | Dark      | Use                                                     |
| ------------------ | --------- | --------- | ------------------------------------------------------- |
| `--status-ok`      | `#256b29` | `#6fd07e` | ✓ checks passed on GitHub, good signatures, plus counts |
| `--status-fail`    | `#a8262d` | `#f49aa0` | ✗ checks failed, bad signatures, minus counts           |
| `--status-pending` | `#8a5600` | `#e3a33f` | ● checks running                                        |

Text colours: each keeps 4.5:1 on `--bg`, `--panel` and `--select` (`tokens.test.ts`).

### Commit graph lanes

Lane colours repeat by lane index modulo 8. Tab groups use the same eight colours.

| Token      | Light     | Dark      | Use                       |
| ---------- | --------- | --------- | ------------------------- |
| `--lane-0` | `#2f6fde` | `#3d8bfd` | Lane 0, local branch refs |
| `--lane-1` | `#c98212` | `#e3a33f` | Lane 1, tags              |
| `--lane-2` | `#3a9443` | `#5cb46a` | Lane 2, remote refs       |
| `--lane-3` | `#9f50c0` | `#c27ad6` | Lane 3                    |
| `--lane-4` | `#cc3f48` | `#e2686f` | Lane 4                    |
| `--lane-5` | `#1d8f9c` | `#4fb8c4` | Lane 5                    |
| `--lane-6` | `#96713a` | `#c7a26b` | Lane 6                    |
| `--lane-7` | `#6b7380` | `#98a1ae` | Lane 7                    |

### Syntax

The Monaco themes `burl-light` and `burl-dark` (`src/Burl.Web/src/theme/monacoTheme.ts`) are built from these tokens
and the surface tokens; the diff editor uses the diff tokens. Every syntax colour keeps 4.5:1 on `--bg` and `--panel`.

| Token            | Light     | Dark      | Use                |
| ---------------- | --------- | --------- | ------------------ |
| `--syn-keyword`  | `#a03d84` | `#d68fbf` | Keywords           |
| `--syn-string`   | `#337221` | `#8fc27a` | Strings            |
| `--syn-comment`  | `#5f646d` | `#979faa` | Comments (italic)  |
| `--syn-number`   | `#915704` | `#e1b45e` | Numbers, constants |
| `--syn-type`     | `#016f79` | `#6cc4cb` | Types, classes     |
| `--syn-function` | `#2b5fbf` | `#8fb7ff` | Functions, methods |
| `--syn-tag`      | `#b13942` | `#e2868c` | Markup tags        |

### Blame age

| Token       | Light     | Dark      | Use                                          |
| ----------- | --------- | --------- | -------------------------------------------- |
| `--age-new` | `#2f6fde` | `#3d8bfd` | Newest commit in the blame gutter            |
| `--age-old` | `#f6f7f9` | `#25282d` | Oldest (the scale interpolates between them) |

## Components

- **Title bar** (34 px, `--titlebar`): app icon at 16 px, repository tabs (active tab: `--panel` background, weight 600,
  top corners rounded), then the theme switch and the settings on the right.
- **Tab group label** (20 px pill before the group's tabs, `--fs-small`, weight 600, `--text`): lane colour as a
  1 px border over a 22 % tint of it; the name, or the tab count when it has no name or is collapsed. Its tabs carry
  a 2 px bottom border in the lane colour. Clicking the label collapses or shows the tabs; a collapsed group that
  holds the active tab gets the focus outline.
- **Navigation rail** (`--nav-w`, `--panel-2`): 16 px line icons (stroke 1.6, `currentColor`) in 32 px items;
  the active item uses `--select` and `--text`, others `--muted`. Their current shortcuts appear in the tooltip.
- **Pane header** (`--pane-head-h`, `--panel-2`, bottom border): title in weight 600 and a muted count or path.
- **Status strip** (`--pane-head-h` and 6 px, `--panel`, `--fs-small`): the branch in weight 600 at 1.25 em as a button
  (`--bg`, 1 px `--border`) that opens the branch switcher, its upstream in `--muted`, operation as a pill (`--panel-2`,
  1 px border, fully rounded). Conflicts are a pill on `--del-bg`, other changes one on `--mod-bg`, and a clean working
  tree says so in `--status-ok`. Fetch, Pull and Push on the right have 12 px icons; a button with commits to move has
  an `--accent` border and their count on `--accent`. A repository on a server shows ahead/behind as a pill.
- **List rows** (`--row-h`): icon, name, muted directory, right-aligned monospace counts (`+` in `--lane-2`,
  `−` in `--lane-4`); selection `--select`, hover `--hover`; with several files selected the active one, whose diff
  is shown, has a 2 px `--accent` bar on its left. Group labels are bands on `--panel-2` with 1 px `--border`
  lines, in weight 600 with a count pill.
- **Change badges** (18 px square, monospace 11 px bold, 1 px outline): `M` in the modified pair, `A` added, `D`
  deleted, `R` and `U` neutral (`--panel-2`, `--muted`, `--border`).
- **Ref labels** (18 px, 11 px weight 600, 1 px border in the lane colour, text 60 % of it and 40 % `--text`): HEAD filled with `--accent`; local
  branches `--lane-0`, remote branches `--lane-2`, tags `--lane-1`. In a commit row they take at most half of the
  subject's place: with more than five the first four are shown and a muted `+N`, whose tooltip names the others.
- **Names** (files, branches, tags, authors) show characters that cannot be seen or that reorder the text as
  `[U+202E]`, like the editor does, so a name cannot pass for another one. A long file name is cut with an ellipsis and
  leaves its counts and buttons in place.
- **Toolbar** (above a diff or detail): path in `--fs-ui` weight 600, then `--fs-small` controls: editing, staging,
  navigation and the segmented side-by-side/unified layout. The other view options are in one menu at the right end
  (a 288 px `--panel` panel); pills say when whitespace is ignored or the encoding is not plain UTF-8.
- **Diff view**: both editors on `--bg`; changed lines in the `*-bg` colours with a 3 px `*-mark` bar before the
  code, intra-line changes and ribbons in the `*-strong` colours; ribbon outlines and the marker strip next to the
  scrollbar use the `*-mark` colours. When the working-tree side is
  editable, the other side is on `--panel`, each ribbon gets a 16 px "»" revert button (`--bg`, 1 px `--border`
  ring) at the left edge of the gutter, the toolbar shows an "Editable" pill and a Save button, and an unsaved
  file has a `--accent` dot before its path, its list row and its repository tab.
- **Conflicts** (three panes, 56 px gutters): the working-tree file in the middle on `--bg`, HEAD's version on the left
  and the incoming one on the right on `--panel`. Conflicts use the red `--del-*` colours in all panes and ribbons,
  clean changes the blue ones of modified lines. "»" and "«" buttons take a side's lines; the toolbar has the same for
  the current conflict, the count of what is left, and "Mark as resolved" filled with `--accent`.
- **Overview** (`--bg`, centred column up to 52 em), where nothing is selected in Changes or History: the branch at
  1.7 em weight 600 with its state against the upstream and its changes in words, then lists of up to five links (`--panel`, 1 px
  `--border`, rows `--row-h`): last commits or the working tree, recent branches and stashes.
- **Commit graph**: 2 px lines, 8 px nodes with a 2 px `--panel` outline, merge nodes hollow; colours from the lanes.
  Lanes are 14 px apart; a line that changes lanes bends within its row and takes the colour of the lane it
  continues in. The graph takes at most 24 lanes and 30 % of the list, so many parallel branches leave room for the
  subject; lines further right are cut off.
- **Commit rows** (`--row-h`): graph, the subject (`--muted` for a merge) and the ref labels, then the author badge and name (`--muted`), relative date (`--muted`,
  absolute in the tooltip) and the short id in monospace `--fs-small`.
- **Author badge** (1.45 em circle, 0.7 em weight 600, `--text`): the author's initials on a 22 % tint of a lane colour
  (0 to 5) with a 1 px border of it. The colour comes from the e-mail address, so an author keeps it in every repository. Nothing
  is loaded from the network. A narrow list keeps the subject readable: it drops the author's name first, then the id
  and the date.
- **Commit detail**: subject in weight 600, ref labels, the body in monospace, then a label/value grid (`--muted`
  labels) of author, committer when different, id, parents and children as `--accent` links and the signature
  (`--lane-2` when good, `--lane-4` otherwise); the changed files below a pane header.
- **Branch tree** (`--panel`, rows `--row-h`, 12 px indent per level): a search box, "All branches and tags" and
  HEAD, then sections Favourites, Local, Remote (one group per remote, names without the remote) and Tags (collapsed
  at first) with weight 600 headers and count pills. Each ref has a star (`--lane-1` when a favourite,
  faint otherwise), the name (weight 600 for HEAD's branch) and ahead/behind as a pill (`↑n ↓m`, `--select`)
  or "gone". Selected refs use `--select`; the keyboard row gets a 1 px `--focus` outline.
- **Filter bar** (`--panel-2`, `--fs-small`, bottom border): dropdown buttons Branch, User, Date and Paths (24 px,
  1 px `--border`; `--accent` border and `--select` when their filter is set) opening a 288 px `--panel` panel with
  a search box and checkbox rows, then the text search with `.*` and `Aa` toggles. Active filters follow as
  removable chips (20 px, fully rounded, 1 px `--border`) and a "Clear all" link.
- **Edit commits** (720 px dialog): buttons for the selected commit above a list of rows (`--row-h`, `--bg`, 1 px
  `--border`, newest first), its message in a monospace field below. A row ends with what happens to it: "dropped"
  (`--del-mark`, subject struck through and `--muted`), "squashed" (`--accent`, subject indented) or "new message"
  (`--accent`); on the selected row (`--select`) the word has the text colour.
- **Settings page** (`--bg`, centred column up to 768 px): title at 18 px weight 600, sections with a weight 600
  heading. Keyboard shortcuts are a table grouped by category (weight 600 headers): the command, its
  combinations as chips (20 px, monospace `--fs-small`, `--panel`, 1 px `--border`, a remove button), a dashed "+"
  that turns into a recording field with an `--accent` border, and "Reset" (`--accent` link) when changed. A
  conflict is an alert on `--mod-bg` under the row's combinations, with Replace (focused) and Cancel; a row whose
  combination another command shares says so in `--del-strong`.
- **Git settings** (`--bg`, centred column up to 896 px): the title with a two-part switch for all repositories or this one
  (chosen part `--select`), a search field and the notice with Undo (`--panel-2`) stay in place above the scrolling groups. A
  group is a box (`--panel`, 1 px `--border`) with a weight 600 heading and rows of three columns: label with the key below
  (monospace, `--muted`), control, origin. The origin is a chip (fully rounded, 1 px `--border`, `--select` for the repository) with
  the file, "instead of …" and "Remove" (`--accent`); Save (`--accent`) and Cancel take its place while the value is edited. Hints
  are `--muted` below the row, the one about power failures on `--mod-bg`. In the list of all settings a replaced value is struck
  through, and what is hidden or runs a command says so in `--status-pending`.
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
