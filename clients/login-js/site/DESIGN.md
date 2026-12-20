# Shift Login JS site: design

The site shows real setup code next to the real auth pages it starts. Change the code on the left and the pages on the right change with it. The pages sit on a warm near-black ground. Shift yellow appears only where an editor would put emphasis.

## Brand

- Name: **Shift Login JS**. The npm package is `@shift-software/login-js`.
- Mark: the Shift SH/FT logo (`/images/shift.png`). The favicon, `assets/mark.svg`, is the slash alone.
- The SH/FT slash comes back as a divider: between source and result in the hero, and between text and code in each "way".

## Colour

| Token | Value | Use |
|---|---|---|
| `--ground` | `#141311` | Page background |
| `--raise` | `#1b1a17` | Panels, editor, code |
| `--sunk` | `#0f0e0c` | Wells inside panels |
| `--line` / `--line-2` | `#2b2925` / `#3b3833` | Hairlines, borders |
| `--ink` / `--ink-2` / `--muted` | `#f3f1ea` / `#cdc8bc` / `#a09a8e` | Text, from strongest to weakest |
| `--yellow` | `#f8cb4e` | Caret, selection, current line, lit outcome |
| `--ok` `--step` `--stop` `--wait` | `#6fd3a5` `#f2b35e` `#ff9aa2` `#b9bfca` | Outcome kinds, the same colours as the docs |

Yellow is for emphasis only. There is one exception: the closing install band is a full yellow field, the Shift sign-off, used once per page.

## Type

- Prose: Archivo, a variable font set condensed (wdth) in headings. It is self-hosted at `assets/fonts/archivo-latin.woff2`.
- Code: Fragment Mono, at 13px with a line height of 1.7 in the editor. It is self-hosted, and its licences are in `assets/fonts/`.

## Components

- `.topbar`: a sticky bar, 60px tall. Under 720px the nav scrolls sideways with a fade at the edge, and the Overview and npm links are hidden.
- Editor (`home.css`): a textarea over a highlighted `<pre>`, with line numbers and a current-line band that shows while the editor has focus.
- Outcome strip (`.signal`): all eight kinds are always drawn and only the current one is lit. States change instantly, with no transition.
- Playground log: each entry starts with a dot in its outcome colour.
- `.o.ok/.step/.stop/.wait`: chips for outcome kinds, used on every page.

## Rules

- The auth pages render inside the site, so base element rules use `:where(:not(.login-js-auth *))` and form styles are scoped to `.settings` and `.call-group`. Never add a bare element rule that could reach into `.login-js-auth`.
- No invented customers, logos or metrics.
- Motion stays functional. Nothing animates for decoration.
