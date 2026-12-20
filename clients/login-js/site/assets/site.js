import { version } from '/dist/index.js';

const KEYWORDS = new Set(['import', 'from', 'export', 'const', 'let', 'var', 'await', 'async', 'function', 'return', 'if', 'else', 'switch', 'case', 'break', 'new', 'true', 'false', 'null', 'undefined', 'try', 'catch', 'default', 'of', 'in', 'for', 'while', 'typeof', 'instanceof', 'this', 'class', 'extends', 'public', 'private', 'void', 'string', 'interface', 'type', '@code', '@inject', '@implements']);
const TOKEN = /(\/\/[^\n]*|\/\*[\s\S]*?\*\/|<!--[\s\S]*?-->)|('(?:\\.|[^'\\\n])*'|"(?:\\.|[^"\\\n])*"|`(?:\\.|[^`\\])*`)|(\b\d+(?:\.\d+)?\b)|(@?[A-Za-z_$][\w$]*)(\s*\()?/g;

const escape = (text) => text.replace(/[&<>]/g, (c) => ({ '&': '&amp;', '<': '&lt;', '>': '&gt;' })[c]);

export function highlight(source) {
  let out = '';
  let last = 0;
  for (const match of source.matchAll(TOKEN)) {
    out += escape(source.slice(last, match.index));
    const [whole, comment, string, number, word, call] = match;
    if (comment) out += `<span class="tok-c">${escape(comment)}</span>`;
    else if (string) out += `<span class="tok-s">${escape(string)}</span>`;
    else if (number) out += `<span class="tok-n">${number}</span>`;
    else if (KEYWORDS.has(word)) out += `<span class="tok-k">${word}</span>${call ?? ''}`;
    else if (call) out += `<span class="tok-f">${word}</span>${call}`;
    else out += escape(word);
    last = match.index + whole.length;
  }
  return out + escape(source.slice(last));
}

const COPY_ICON = '<svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true"><rect x="8" y="8" width="12" height="12" rx="2.5"/><path d="M16 8V6.5A2.5 2.5 0 0 0 13.5 4h-7A2.5 2.5 0 0 0 4 6.5v7A2.5 2.5 0 0 0 6.5 16H8"/></svg>';

export function wireCopyButtons(root = document) {
  for (const button of root.querySelectorAll('[data-copy]')) {
    if (button.dataset.wired) continue;
    button.dataset.wired = 'true';
    button.innerHTML = COPY_ICON + '<span>Copy</span>';
    button.addEventListener('click', async () => {
      const target = button.dataset.copy ? document.querySelector(button.dataset.copy) : button.previousElementSibling;
      await navigator.clipboard.writeText(target.textContent.trim());
      button.dataset.done = 'true';
      button.lastElementChild.textContent = 'Copied';
      setTimeout(() => {
        delete button.dataset.done;
        button.lastElementChild.textContent = 'Copy';
      }, 1600);
    });
  }
}

export function highlightBlocks(root = document) {
  for (const block of root.querySelectorAll('pre.code code:not([data-plain])')) block.innerHTML = highlight(block.textContent);
}

for (const node of document.querySelectorAll('[data-version]')) node.textContent = 'v' + version;
highlightBlocks();
wireCopyButtons();
