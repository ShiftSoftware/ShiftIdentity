export const AUTH_PAGES_CSS = `
.login-js-auth {
  --primary: #f8cb4e;
  --on-primary: #fff;
  --primary-ink: var(--primary);
  --text: #212121;
  --text-2: color-mix(in srgb, var(--text) 68%, #fff);
  --surface: #ffffff;
  --background: #f6f6f7;
  --line: color-mix(in srgb, var(--text) 10%, transparent);
  --tint: color-mix(in srgb, var(--text) 5%, transparent);
  --danger: #b3261e;
  --danger-surface: #fff5f3;
  --info: #0b57d0;
  --info-surface: #eef3fd;
  --success: #1e7d3a;
  --font: var(--language-font,) "Login Arabic", Roboto, -apple-system, BlinkMacSystemFont, "Segoe UI", "Noto Sans Arabic", Tahoma, Helvetica, Arial, sans-serif;
  --tap: 300ms;
  --fade: 125ms;
  --settle: 500ms;
  --ease: cubic-bezier(.2, 0, 0, 1);
  --ease-out: cubic-bezier(.2, 0, 0, 1);
  --ease-in: cubic-bezier(.2, 0, 0, 1);
  --slide: 500ms;
  --slide-ease: cubic-bezier(.2, 0, 0, 1);
  --pad-x: 2.5rem;
  --space: 1;
  --field: 3rem;
  --dir: 1;
  color-scheme: light;
}

.login-js-auth.light-primary { --on-primary: #212121; --primary-ink: color-mix(in srgb, var(--primary) 50%, #000); }

@media (prefers-color-scheme: dark) {
  .login-js-auth {
    --text: #f2f2f2;
    --text-2: #a8a8ad;
    --surface: #1c1c1e;
    --background: #121214;
    --line: #2e2e32;
    --danger: #ffb4ab;
    --danger-surface: color-mix(in srgb, #b3261e 22%, #1c1c1e);
    --info: #a8c7fa;
    --info-surface: color-mix(in srgb, #0b57d0 22%, #1c1c1e);
    --success: #7dd99a;
    color-scheme: dark;
  }

  .login-js-auth.light-primary { --primary-ink: var(--primary); }
}

.login-js-auth, .login-js-auth *, .login-js-auth *::before, .login-js-auth *::after { box-sizing: border-box; }

.login-js-auth [hidden] { display: none !important; }

.login-js-auth:lang(ar), .login-js-auth:lang(ku), .login-js-auth:lang(ckb) { line-height: 1.75; }
.login-js-auth[dir="rtl"] { --dir: -1; }
.login-js-auth[dir="rtl"] :where(*:not(.field.code input)) { letter-spacing: 0 !important; }

.login-js-auth {
  margin: 0;
  min-height: 100dvh;
  font: 400 1rem/1.5 var(--font);
  color: var(--text);
  background:
    radial-gradient(1100px 520px at 90% -12%, color-mix(in srgb, var(--primary) 12%, transparent), transparent 60%),
    radial-gradient(900px 480px at -5% 0%, color-mix(in srgb, var(--text) 6%, transparent), transparent 60%),
    var(--background);
  background-attachment: fixed;
  -webkit-font-smoothing: antialiased;
}

.login-js-auth .stage {
  position: relative;
  min-height: 100dvh;
  display: grid;
  grid-template-columns: 100%;
  place-content: center;
  justify-items: center;
  gap: calc(1.25rem * var(--space));
  padding: calc(1.5rem * var(--space)) 1rem;
}

.login-js-auth .card {
  position: relative;
  width: min(34rem, 100%);
  padding: calc(2rem * var(--space)) var(--pad-x) calc(2.25rem * var(--space));
  border-radius: 1.25rem;
  background: color-mix(in srgb, var(--surface) 86%, transparent);
  -webkit-backdrop-filter: blur(20px) saturate(1.4);
  backdrop-filter: blur(20px) saturate(1.4);
  border: 1px solid var(--line);
  box-shadow: 0 24px 60px rgba(0, 0, 0, .10), 0 2px 6px rgba(0, 0, 0, .04);
  overflow: clip;
  visibility: hidden;
}

.login-js-auth .card.ready { visibility: visible; animation: login-js-fade-in var(--slide) var(--ease-out); }
.login-js-auth .card.failed { animation: login-js-nudge 420ms var(--ease-out); }

@keyframes login-js-nudge { 20% { translate: -6px 0; } 45% { translate: 5px 0; } 70% { translate: -3px 0; } 100% { translate: 0 0; } }

.login-js-auth .card-head {
  display: grid;
  grid-template-columns: 2.5rem 1fr 2.5rem;
  align-items: center;
  min-height: 2.5rem;
  margin-bottom: calc(1.25rem * var(--space));
}

.login-js-auth .brand {
  grid-column: 2;
  display: grid;
  justify-items: center;
  gap: calc(.375rem * var(--space));
}

.login-js-auth .brand-logo { height: calc(3rem * var(--logo, 1)); max-width: 12rem; object-fit: contain; }
.login-js-auth .brand-logo.shift { border-radius: .625rem; }
.login-js-auth .brand-name { font-size: .8125rem; font-weight: 500; letter-spacing: .01em; color: var(--text-2); }

.login-js-auth .icon-button {
  display: inline-grid;
  place-items: center;
  width: 2.5rem;
  height: 2.5rem;
  padding: 0;
  border: 0;
  border-radius: 50%;
  background: transparent;
  color: var(--text);
  cursor: pointer;
  transition: background-color var(--tap) var(--ease), scale var(--tap) var(--ease), opacity var(--fade) var(--ease), visibility 0s;
}

.login-js-auth .icon-button svg { width: 1.375rem; height: 1.375rem; fill: currentColor; }
.login-js-auth .icon-button:hover { background: color-mix(in srgb, var(--text) 8%, transparent); }
.login-js-auth .icon-button:active { scale: .92; }

.login-js-auth .back {
  grid-column: 1;
  grid-row: 1;
  justify-self: start;
  margin-inline-start: -.5rem;
  opacity: 0;
  visibility: hidden;
  translate: calc(var(--dir) * 2rem) 0;
  transition: background-color var(--tap) var(--ease), scale var(--tap) var(--ease), opacity var(--slide) var(--slide-ease), translate var(--slide) var(--slide-ease), visibility 0s var(--slide);
}

.login-js-auth .back.shown { opacity: 1; visibility: visible; translate: 0 0; transition-delay: 0s; }
.login-js-auth[dir="rtl"] .back svg { scale: -1 1; }

.login-js-auth .language { position: absolute; top: 1.25rem; inset-inline-end: 1.25rem; z-index: 5; }

.login-js-auth .language-button {
  display: inline-flex;
  align-items: center;
  gap: .5rem;
  height: 2.5rem;
  padding: 0 .75rem;
  border: 0;
  border-radius: .75rem;
  background: var(--surface);
  box-shadow: 0 0 0 1px var(--line);
  color: var(--text);
  font: 500 .875rem/1.2 var(--font);
  cursor: pointer;
  transition: background-color var(--tap) var(--ease);
}

.login-js-auth .language-button svg { width: 1.125rem; height: 1.125rem; fill: none; stroke: currentColor; stroke-width: 1.6; stroke-linecap: round; stroke-linejoin: round; }
.login-js-auth .language-button .chevron { width: .875rem; height: .875rem; stroke-width: 2.25; margin-inline-start: .125rem; color: var(--text-2); transition: rotate var(--tap) var(--ease); }
.login-js-auth .language.open .chevron { rotate: 180deg; }
.login-js-auth .language-button:hover, .login-js-auth .language.open .language-button { background: color-mix(in srgb, var(--text) 5%, var(--surface)); }

.login-js-auth .menu {
  position: absolute;
  inset-inline-end: 0;
  top: calc(100% + .5rem);
  width: 12rem;
  margin: 0;
  padding: .375rem;
  list-style: none;
  border-radius: .875rem;
  background: var(--surface);
  box-shadow: 0 0 0 1px var(--line), 0 12px 32px rgba(0, 0, 0, .16);
  opacity: 0;
  visibility: hidden;
  translate: 0 -.5rem;
  transition: opacity var(--fade) var(--ease), translate var(--tap) var(--ease-out), visibility 0s var(--tap);
}

.login-js-auth .language.open .menu { opacity: 1; visibility: visible; translate: 0 0; transition-delay: 0s; }

.login-js-auth .menu button {
  width: 100%;
  display: flex;
  justify-content: space-between;
  align-items: center;
  min-height: 2.5rem;
  padding: 0 .75rem;
  border: 0;
  border-radius: .5rem;
  background: transparent;
  color: var(--text);
  font: 400 .9375rem/1.2 var(--font);
  text-align: start;
  cursor: pointer;
  transition: background-color var(--tap) var(--ease);
}

.login-js-auth .menu button:hover, .login-js-auth .menu button:focus-visible { background: color-mix(in srgb, var(--text) 7%, transparent); outline: none; }
.login-js-auth .menu button[aria-selected="true"] { font-weight: 600; }
.login-js-auth .menu button[aria-selected="true"]::after { content: ""; width: .375rem; height: .6875rem; margin-inline-end: .25rem; border: solid var(--primary-ink); border-width: 0 2px 2px 0; transform: translateY(-.125rem) rotate(45deg); }

.login-js-auth .viewport {
  position: relative;
  margin-inline: calc(var(--pad-x) * -1);
  padding-inline: var(--pad-x);
  transition: height var(--slide) var(--slide-ease);
}

.login-js-auth .view {
  --gap: calc(1rem * var(--space));
  display: none;
  flex-direction: column;
  gap: var(--gap);
  position: absolute;
  inset: 0 var(--pad-x) auto;
  pointer-events: none;
}

.login-js-auth .view.current, .login-js-auth .view.leaving { display: flex; }
.login-js-auth .view.current { position: relative; inset: auto; pointer-events: auto; }
.login-js-auth .view.backward { --dir: -1; }
.login-js-auth[dir="rtl"] .view.backward { --dir: 1; }
.login-js-auth .view.entering { animation: login-js-slide-in var(--slide) var(--slide-ease) both; }
.login-js-auth .view.leaving { animation: login-js-slide-out var(--slide) var(--slide-ease) both; }

.login-js-auth .view.entering.fading { animation-name: login-js-fade-in; }
.login-js-auth .view.leaving.fading { animation-name: login-js-fade-out; }

@keyframes login-js-fade-in { from { opacity: 0; } }
@keyframes login-js-fade-out { to { opacity: 0; } }
@keyframes login-js-slide-in { from { translate: calc(var(--dir) * (100% + var(--pad-x))) 0; } to { translate: 0 0; } }
@keyframes login-js-slide-out { from { translate: 0 0; } to { translate: calc(var(--dir) * -1 * (100% + var(--pad-x))) 0; } }

.login-js-auth .view > * { margin: 0; }
.login-js-auth .view > :is(button.primary, button.secondary, .actions) { margin-top: calc(.5rem * var(--space)); }

.login-js-auth a { transition: color var(--tap) var(--ease), background-color var(--tap) var(--ease), opacity var(--tap) var(--ease); }

.login-js-auth h1 {
  font-family: var(--language-heading-font,) var(--font);
  font-size: 1.5rem;
  font-weight: 700;
  line-height: 1.2;
  letter-spacing: -.015em;
  text-align: center;
  outline: none;
}

.login-js-auth .lead, .login-js-auth .hint, .login-js-auth .caution { text-align: center; color: var(--text-2); font-size: .9375rem; line-height: 1.6; }
.login-js-auth .hint { font-size: .8125rem; }
.login-js-auth .caution { font-size: .8125rem; padding: .75rem 1rem; border-radius: .75rem; background: var(--tint); text-align: start; }

/* A text breaks only where the card is too narrow for it, and then into lines of about the same length. */
.login-js-auth :is(h1, .lead, .hint, .caption) { text-wrap: balance; }
.login-js-auth :is(.choice-text small, .notice-title, .notice-text) { text-wrap: pretty; }
.login-js-auth .lead strong { color: var(--text); font-weight: 500; }

.login-js-auth form { --gap: calc(1.75rem * max(var(--space), .72)); display: flex; flex-direction: column; gap: var(--gap); }

.login-js-auth .field { position: relative; display: grid; gap: .375rem; }
.login-js-auth .field > span { font-size: .8125rem; font-weight: 500; color: var(--text-2); padding-inline: .25rem; }

.login-js-auth .field input {
  width: 100%;
  height: var(--field);
  padding: 0 1rem;
  border: 1px solid var(--line);
  border-radius: .625rem;
  background: color-mix(in srgb, var(--surface) 70%, transparent);
  color: var(--text);
  font: 400 1rem/1 var(--font);
  outline: none;
  transition: border-color var(--tap) var(--ease), box-shadow var(--fade) var(--ease), background-color var(--tap) var(--ease), opacity var(--tap) var(--ease);
}

.login-js-auth .field input[type="password"] { font-family: system-ui, sans-serif; }

.login-js-auth .field input:hover { border-color: color-mix(in srgb, var(--text) 22%, transparent); }
.login-js-auth .field input:focus { border-color: var(--primary-ink); box-shadow: 0 0 0 4px color-mix(in srgb, var(--primary) 14%, transparent); background: var(--surface); }
.login-js-auth .field input[aria-invalid="true"] { border-color: var(--danger); }
.login-js-auth .field input[aria-invalid="true"]:focus { box-shadow: 0 0 0 4px color-mix(in srgb, var(--danger) 16%, transparent); }

.login-js-auth .field > .field-error {
  position: absolute;
  top: calc(100% + .25rem);
  inset-inline: .25rem;
  font-size: .8125rem;
  line-height: 1.2;
  color: var(--danger);
  white-space: nowrap;
  overflow: hidden;
  text-overflow: ellipsis;
  opacity: 0;
  translate: 0 -.375rem;
  pointer-events: none;
  transition: opacity var(--fade) var(--ease), translate var(--settle) var(--ease-out);
}

.login-js-auth .field > .field-error.shown { opacity: 1; translate: 0 0; }
/* The error stands in the space below its field. Where the window is low, that space is too small for it. */
.login-js-auth .field { transition: margin-bottom var(--settle) var(--ease-out); }
.login-js-auth .field:has(> .field-error.shown) { margin-bottom: max(0rem, 1.625rem - var(--gap, 1.75rem)); }
.login-js-auth .field input:disabled { opacity: .6; }
.login-js-auth .field.password input { padding-inline-end: 3rem; }
.login-js-auth .field.password input::-ms-reveal, .login-js-auth .field.password input::-ms-clear { display: none; }

.login-js-auth .field.code input {
  height: calc(var(--field) + .5rem);
  text-align: center;
  font: 500 1.5rem/1 ui-monospace, "SF Mono", Consolas, monospace;
  letter-spacing: .4em;
  padding-inline-start: calc(1rem + .4em);
}

.login-js-auth .field.device-code input { letter-spacing: .2em; text-transform: uppercase; }

.login-js-auth .field.otp input, .login-js-auth .field.otp .cells { grid-area: 2 / 1; height: calc(var(--field) + .5rem); }
.login-js-auth .field.otp input, .login-js-auth .field.otp input:is(:hover, :focus) { border-color: transparent; background: transparent; box-shadow: none; color: transparent; caret-color: transparent; }
.login-js-auth .field.otp input::selection { background: transparent; color: transparent; }
.login-js-auth .cells { display: flex; gap: .5rem; direction: ltr; font-style: normal; pointer-events: none; transition: opacity var(--tap) var(--ease); }

.login-js-auth .cells i {
  position: relative;
  flex: 1 1 0;
  display: grid;
  place-items: center;
  border: 1px solid var(--line);
  border-radius: .625rem;
  background: var(--surface);
  color: var(--text);
  font: 600 1.375rem/1 var(--font);
  font-variant-numeric: tabular-nums;
  transition: border-color var(--tap) var(--ease), box-shadow var(--fade) var(--ease);
}

.login-js-auth .cells b { font-weight: inherit; animation: login-js-digit var(--tap) var(--ease-out) both; }
.login-js-auth .field.otp input:hover + .cells i { border-color: color-mix(in srgb, var(--text) 22%, transparent); }
.login-js-auth .field.otp input:focus + .cells .next { border-color: var(--primary-ink); box-shadow: 0 0 0 4px color-mix(in srgb, var(--primary) 14%, transparent); }
.login-js-auth .field.otp input:focus + .cells .next:empty::after { content: ""; width: 2px; height: 1.5rem; border-radius: 1px; background: var(--text); animation: login-js-caret 1.1s step-end infinite; }
.login-js-auth .field.otp input[aria-invalid="true"] + .cells i { border-color: var(--danger); }
.login-js-auth .field.otp input:disabled + .cells { opacity: .6; }

@keyframes login-js-digit { from { opacity: 0; translate: 0 .625rem; scale: .7; } }
@keyframes login-js-caret { 50% { opacity: 0; } }

.login-js-auth .paste {
  position: absolute;
  top: -.3125rem;
  inset-inline-end: 0;
  display: inline-flex;
  align-items: center;
  gap: .3rem;
  height: 1.75rem;
  padding: 0 .5rem;
  border: 0;
  border-radius: 999px;
  background: transparent;
  color: var(--primary-ink);
  font: 500 .8125rem/1 var(--font);
  cursor: pointer;
  transition: background-color var(--tap) var(--ease), opacity var(--tap) var(--ease);
}

.login-js-auth .paste svg { width: 1rem; height: 1rem; fill: none; stroke: currentColor; stroke-width: 1.8; stroke-linejoin: round; }
.login-js-auth .paste:hover:not(:disabled) { background: color-mix(in srgb, var(--primary) 12%, transparent); }

.login-js-auth .reveal {
  position: absolute;
  inset-inline-end: .375rem;
  bottom: calc((var(--field) - 2.25rem) / 2);
  width: 2.25rem;
  height: 2.25rem;
  border: 0;
  border-radius: 50%;
  background: transparent center / 1.25rem no-repeat;
  color: var(--text-2);
  cursor: pointer;
  display: grid;
  place-items: center;
  transition: background-color var(--tap) var(--ease);
}

.login-js-auth .reveal:hover { background-color: color-mix(in srgb, var(--text) 8%, transparent); }
.login-js-auth .reveal svg { width: 1.25rem; height: 1.25rem; fill: currentColor; }
.login-js-auth .reveal[aria-pressed="true"] .eye, .login-js-auth .reveal:not([aria-pressed="true"]) .eye-off { display: none; }

.login-js-auth button.primary, .login-js-auth button.secondary, .login-js-auth .provider {
  position: relative;
  overflow: hidden;
  display: inline-flex;
  align-items: center;
  justify-content: center;
  gap: .625rem;
  min-height: var(--field);
  padding: 0 1.375rem;
  border-radius: 999px;
  font: 500 .9375rem/1.2 var(--font);
  cursor: pointer;
  transition: background-color var(--tap) var(--ease), border-color var(--tap) var(--ease), color var(--tap) var(--ease), box-shadow var(--tap) var(--ease), scale var(--tap) var(--ease), opacity var(--tap) var(--ease);
}

.login-js-auth button.primary {
  border: 0;
  background: var(--primary);
  color: var(--on-primary);
  box-shadow: 0 2px 8px color-mix(in srgb, var(--primary) 35%, transparent);
}

.login-js-auth button.primary:hover:not(:disabled) { background: color-mix(in srgb, var(--primary) 88%, #000); box-shadow: 0 6px 18px color-mix(in srgb, var(--primary) 35%, transparent); }
.login-js-auth button.secondary, .login-js-auth .provider { border: 1px solid var(--line); background: var(--surface); color: var(--text); }
.login-js-auth button.secondary:hover:not(:disabled), .login-js-auth .provider:hover:not(:disabled) { background: color-mix(in srgb, var(--text) 5%, var(--surface)); }
.login-js-auth :is(button.primary, button.secondary, .provider):active:not(:disabled) { scale: .97; }
.login-js-auth button:disabled { cursor: default; }
.login-js-auth :is(button.primary, button.secondary, .provider):disabled { background: color-mix(in srgb, var(--text) 8%, var(--surface)); color: var(--text-2); box-shadow: none; }
.login-js-auth button:disabled:not(.busy) { opacity: .5; }
.login-js-auth .provider .short { display: none; }
.login-js-auth .provider svg { width: 1.125rem; height: 1.125rem; }

.login-js-auth :is(button.primary, button.secondary, .provider)::before {
  content: "";
  flex: none;
  width: 1rem;
  height: 1rem;
  margin-inline-end: -1.625rem;
  border-radius: 50%;
  border: 2px solid currentColor;
  border-inline-end-color: transparent;
  opacity: 0;
  scale: .4;
  animation: login-js-spin .7s linear infinite paused;
  transition: margin var(--tap) var(--ease), opacity var(--tap) var(--ease), scale var(--tap) var(--ease);
}

.login-js-auth button.busy::before { margin-inline-end: 0; opacity: 1; scale: 1; animation-play-state: running; }

@keyframes login-js-spin { to { transform: rotate(1turn); } }

.login-js-auth button.link {
  align-self: center;
  padding: .375rem .75rem;
  border: 0;
  border-radius: 999px;
  background: transparent;
  color: var(--primary-ink);
  font: 500 .875rem/1.4 var(--font);
  cursor: pointer;
  transition: background-color var(--tap) var(--ease), opacity var(--tap) var(--ease);
}

.login-js-auth button.link:hover:not(:disabled) { background: color-mix(in srgb, var(--primary) 8%, transparent); }

.login-js-auth :focus-visible { outline: 2px solid var(--primary-ink); outline-offset: 2px; }
.login-js-auth [tabindex="-1"]:focus-visible { outline: none; }

.login-js-auth .divider { display: grid; grid-template-columns: 1fr auto 1fr; align-items: center; gap: .75rem; color: var(--text-2); font-size: .8125rem; padding-block: .25rem .75rem; }
.login-js-auth .divider::before, .login-js-auth .divider::after { content: ""; height: 1px; background: var(--line); }
.login-js-auth .providers { display: grid; gap: .625rem; }

.login-js-auth .collapsible {
  display: grid;
  grid-template-rows: 0fr;
  opacity: 0;
  visibility: hidden;
  transition: grid-template-rows var(--settle) var(--ease), opacity var(--fade) var(--ease), visibility 0s var(--settle);
}

/* The room around the content is for the focus ring, and for a border that ends between two pixels. */
.login-js-auth .collapsible > div { min-height: 0; overflow: hidden; padding: .3125rem; margin: -.3125rem; }
.login-js-auth .collapsible.open { grid-template-rows: 1fr; opacity: 1; visibility: visible; transition-delay: 0s; }

.login-js-auth .notice-slot { margin-top: calc(var(--gap) * -1); }

.login-js-auth .notice {
  position: relative;
  display: grid;
  grid-template-columns: auto 1fr;
  gap: .625rem;
  margin-top: var(--gap);
  padding: calc(.875rem * max(var(--space), .5)) .875rem;
  border-radius: .75rem;
  background: var(--danger-surface);
  color: var(--danger);
  font-size: .875rem;
  line-height: 1.5;
}

.login-js-auth .notice.info { background: var(--info-surface); color: var(--info); }
.login-js-auth .notice.success { background: color-mix(in srgb, var(--success) 12%, var(--surface)); color: var(--success); }
.login-js-auth .notice-icon { width: 1.25rem; height: 1.25rem; fill: currentColor; margin-top: .0625rem; }
.login-js-auth .notice-body { display: grid; gap: .25rem; }
.login-js-auth .notice-title { font-weight: 500; }
.login-js-auth .notice-body > :nth-child(1 of :not(:empty, [hidden])) { padding-inline-end: 1rem; }
.login-js-auth .notice-text { color: color-mix(in srgb, currentColor 82%, var(--text)); }
.login-js-auth .notice-reference { font: 500 .75rem/1.4 ui-monospace, Consolas, monospace; opacity: .8; }
.login-js-auth .notice-title:empty, .login-js-auth .notice-text:empty, .login-js-auth .notice-reference:empty, .login-js-auth .notice-link:empty { display: none; }
.login-js-auth .notice-link { color: inherit; font-weight: 500; }
.login-js-auth .notice-help { justify-self: start; padding: 0; border: 0; background: none; color: inherit; font: inherit; font-weight: 500; text-align: start; text-decoration: underline; text-underline-offset: .15em; cursor: pointer; }
.login-js-auth .help > div { display: grid; justify-items: center; }

.login-js-auth .notice-close {
  position: absolute;
  top: calc(.875rem * max(var(--space), .5) - .1875rem);
  inset-inline-end: .5rem;
  display: grid;
  place-items: center;
  width: 1.75rem;
  height: 1.75rem;
  padding: 0;
  border: 0;
  border-radius: 50%;
  background: transparent;
  color: inherit;
  cursor: pointer;
  transition: background-color var(--tap) var(--ease);
}

.login-js-auth .notice-close svg { width: 1.125rem; height: 1.125rem; fill: none; stroke: currentColor; stroke-width: 2; stroke-linecap: round; }
.login-js-auth .notice-close:hover { background: color-mix(in srgb, currentColor 12%, transparent); }

.login-js-auth .choices { display: grid; gap: .625rem; }

.login-js-auth .choice {
  display: grid;
  grid-template-columns: auto 1fr;
  align-items: center;
  gap: .875rem;
  padding: calc(.875rem * var(--space)) 1rem;
  border: 1px solid var(--line);
  border-radius: .75rem;
  background: var(--surface);
  color: var(--text);
  text-align: start;
  font: inherit;
  cursor: pointer;
  transition: background-color var(--tap) var(--ease), border-color var(--tap) var(--ease), scale var(--tap) var(--ease);
}

.login-js-auth .choice:hover { background: color-mix(in srgb, var(--text) 4%, var(--surface)); border-color: color-mix(in srgb, var(--primary) 30%, transparent); }
.login-js-auth .choice:active { scale: .985; }
.login-js-auth .choice-icon { display: grid; place-items: center; width: 2.75rem; height: 2.75rem; border-radius: .5rem; background: color-mix(in srgb, var(--primary) 10%, transparent); color: var(--primary-ink); transition: background-color var(--tap) var(--ease), color var(--tap) var(--ease); }
.login-js-auth .choice:hover .choice-icon { background: var(--primary); color: var(--on-primary); }
.login-js-auth .choice-icon svg { width: 1.375rem; height: 1.375rem; fill: currentColor; }
.login-js-auth .choice-text { display: grid; gap: .125rem; }
.login-js-auth .choice-text strong { font-weight: 500; font-size: .9375rem; }
.login-js-auth .choice-text small { color: var(--text-2); font-size: .8125rem; line-height: 1.45; }

.login-js-auth .hero-icon {
  align-self: center;
  display: grid;
  place-items: center;
  width: calc(3.5rem * var(--logo, 1));
  height: calc(3.5rem * var(--logo, 1));
  border-radius: .75rem;
  background: color-mix(in srgb, var(--primary) 10%, transparent);
  color: var(--primary-ink);
}

.login-js-auth .hero-icon svg { width: 1.75rem; height: 1.75rem; fill: currentColor; }
.login-js-auth .hero-icon.success { background: color-mix(in srgb, var(--success) 14%, transparent); color: var(--success); }
.login-js-auth .hero-icon.danger { background: var(--danger-surface); color: var(--danger); }
.login-js-auth .view.current .hero-icon { animation: login-js-pop 520ms var(--ease-out) both 60ms; }
@keyframes login-js-pop { from { scale: .6; opacity: 0; } 60% { scale: 1.06; } }

.login-js-auth .qr {
  align-self: center;
  flex: none;
  width: 11rem;
  height: 11rem;
  padding: .625rem;
  border-radius: .75rem;
  background: #fff;
  border: 1px solid rgba(0, 0, 0, .08);
}

.login-js-auth .qr svg { width: 100%; height: 100%; display: block; }
.login-js-auth .setup { display: flex; flex-direction: column; align-items: center; gap: var(--gap); }
.login-js-auth .setup .lead { margin: 0; }
.login-js-auth .setup-key { display: grid; gap: .375rem; justify-items: center; }
.login-js-auth .caption { font-size: .8125rem; color: var(--text-2); }
.login-js-auth .key-row { display: flex; align-items: center; gap: .25rem; padding: .25rem .25rem .25rem .875rem; border-radius: 999px; background: var(--tint); }
.login-js-auth .key-row code { font: 500 .875rem/1.4 ui-monospace, Consolas, monospace; letter-spacing: .02em; text-align: center; text-wrap: balance; }
.login-js-auth .key-row .icon-button { width: 2.125rem; height: 2.125rem; }
.login-js-auth .key-row .icon-button svg { width: 1.125rem; height: 1.125rem; }
.login-js-auth .key-row .icon-button.copied { color: var(--success); }

.login-js-auth .strength { display: grid; grid-template-columns: repeat(4, 1fr); gap: .25rem; margin-top: -.375rem; padding-inline: .25rem; }
.login-js-auth .field:has(> .field-error.shown) + .strength { margin-top: 0; }
.login-js-auth .strength i { height: .25rem; border-radius: 999px; background: var(--line); transition: background-color var(--fade) var(--ease); }
.login-js-auth .strength[data-level="1"] i:nth-child(-n+1), .login-js-auth .strength[data-level="2"] i:nth-child(-n+2) { background: #e3a008; }
.login-js-auth .strength[data-level="3"] i:nth-child(-n+3), .login-js-auth .strength[data-level="4"] i { background: var(--success); }

.login-js-auth .actions { display: grid; grid-template-columns: 1fr 1fr; gap: .625rem; }

.login-js-auth .consent-apps { display: flex; align-items: center; justify-content: center; gap: .625rem; }
.login-js-auth .app-badge {
  display: grid;
  place-items: center;
  width: 3.25rem;
  height: 3.25rem;
  border-radius: .75rem;
  background: var(--primary);
  color: var(--on-primary);
  font-weight: 700;
  font-size: 1.25rem;
  box-shadow: 0 6px 18px color-mix(in srgb, var(--primary) 30%, transparent);
}
.login-js-auth .app-badge.user { border-radius: 50%; background: var(--text); color: var(--surface); box-shadow: none; }
.login-js-auth .consent-line { display: flex; gap: .3rem; }
.login-js-auth .consent-line i { width: .375rem; height: .375rem; border-radius: 50%; background: var(--text-2); opacity: .35; animation: login-js-dots 1.4s var(--ease) infinite; }
.login-js-auth .consent-line i:nth-child(2) { animation-delay: .2s; }
.login-js-auth .consent-line i:nth-child(3) { animation-delay: .4s; }
@keyframes login-js-dots { 40% { opacity: 1; transform: scale(1.25); } }

.login-js-auth .device-code-display {
  align-self: center;
  padding: .75rem 1.25rem;
  border-radius: .75rem;
  background: var(--tint);
  font: 600 1.75rem/1 ui-monospace, Consolas, monospace;
  letter-spacing: .18em;
  direction: ltr;
}

.login-js-auth .spinner {
  align-self: center;
  width: 2.75rem;
  height: 2.75rem;
  border-radius: 50%;
  border: 3px solid color-mix(in srgb, var(--primary) 18%, transparent);
  border-top-color: var(--primary-ink);
  animation: login-js-spin .8s linear infinite;
}

.login-js-auth [data-screen="working"] h1 { font-size: 1.125rem; font-weight: 500; color: var(--text-2); }

.login-js-auth .footnote { margin: 0; font-size: .75rem; color: var(--text-2); opacity: .8; text-align: center; min-height: 1em; }

@media (max-width: 48rem) {
  .login-js-auth .language { position: relative; inset: auto; justify-self: end; }
}

@media (max-width: 30rem) {
  .login-js-auth { --pad-x: 1.25rem; }
  .login-js-auth .stage { place-content: start center; padding: calc(1rem * var(--space)) .75rem; }
  .login-js-auth .card { padding-block: calc(1.5rem * var(--space)) calc(1.75rem * var(--space)); border-radius: 1.125rem; }
  .login-js-auth h1 { font-size: 1.375rem; }
}

/* A laptop's browser shows about 600 to 750 pixels, and a small phone less. The space between the parts shrinks first. */
@media (max-height: 56rem) {
  .login-js-auth { --space: .8; }
  .login-js-auth .setup { flex-direction: row; justify-content: space-between; gap: 1rem; }
  .login-js-auth .setup .lead { text-align: start; text-wrap: pretty; }
}
@media (max-height: 50rem) {
  .login-js-auth { --space: .6; --logo: .84; --field: 2.75rem; }
  .login-js-auth .lead { font-size: .875rem; line-height: 1.5; }
  .login-js-auth .hero-icon svg { width: 1.5rem; height: 1.5rem; }
  .login-js-auth .qr { width: 10.5rem; height: 10.5rem; padding: .25rem; }
}
@media (max-height: 41.5rem) {
  .login-js-auth { --space: .42; --logo: .72; --field: 2.625rem; }
  .login-js-auth h1 { font-size: 1.25rem; }
  .login-js-auth .field > span { line-height: 1.3; }
  .login-js-auth .qr { width: 9.75rem; height: 9.75rem; }
  .login-js-auth .brand { grid-auto-flow: column; justify-content: center; align-items: center; gap: .5rem; }
}

@media (max-height: 40rem) {
  .login-js-auth { --space: .25; --field: 2.5rem; }
  .login-js-auth .qr { width: 8.5rem; height: 8.5rem; }
}

@media (max-height: 50rem) {
  .login-js-auth .providers { grid-auto-flow: column; grid-auto-columns: 1fr; }
  .login-js-auth .provider { padding-inline: .5rem; font-size: .875rem; }
  /* The Arabic and Kurdish texts are longer than half a card. */
  .login-js-auth[dir="rtl"] .provider .full { position: absolute; width: 1px; height: 1px; overflow: hidden; clip-path: inset(50%); white-space: nowrap; }
  .login-js-auth[dir="rtl"] .provider .short { display: inline; }
}

/* A phone with the browser's bars. The language moves into the empty corner of the card, and the logo stands beside the name. */
@media (max-height: 50rem) and (max-width: 30rem) {
  .login-js-auth .language { position: absolute; top: calc(2.5rem * var(--space)); inset-inline-end: calc(.25rem + var(--pad-x)); }
  .login-js-auth .language-button { width: 2.5rem; padding: 0; justify-content: center; background: none; box-shadow: none; }
  .login-js-auth .language-button svg { width: 1.375rem; height: 1.375rem; }
  .login-js-auth .language-button .chevron { display: none; }
  .login-js-auth .language-button span, .login-js-auth .provider .full { position: absolute; width: 1px; height: 1px; overflow: hidden; clip-path: inset(50%); white-space: nowrap; }
  .login-js-auth .provider .short { display: inline; }
  .login-js-auth .brand { grid-auto-flow: column; justify-content: center; align-items: center; gap: .5rem; }
}

@media (prefers-reduced-motion: reduce) {
  .login-js-auth { --slide: 0ms; --settle: 0ms; }
  .login-js-auth, .login-js-auth *, .login-js-auth *::before, .login-js-auth *::after { animation-duration: 0s !important; animation-iteration-count: 1 !important; transition-duration: 0s !important; transition-delay: 0s !important; }
  .login-js-auth .consent-line i { animation: none !important; }
}
`;
