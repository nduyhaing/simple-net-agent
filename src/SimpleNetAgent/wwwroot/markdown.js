// Shows the Markdown that models commonly write. It builds elements and never parses HTML, so a reply cannot
// bring in scripts. Pictures become plain links: loading one could send parts of a chat to another website.

import { panel, panelKind } from './cards.js';
import { colorize } from './code.js';

const make = (tag, ...children) => {
  const node = document.createElement(tag);
  node.append(...children);
  return node;
};

/** A button that copies text and says so. `read` is asked on every click, as the text may still grow. */
export function copyButton(read) {
  const button = make('button', 'Copy');
  button.type = 'button';
  button.className = 'copy';
  button.onclick = async () => {
    let done = true;
    try { await navigator.clipboard.writeText(read()); }
    catch { done = false; } // Browsers offer the clipboard only on localhost and over HTTPS.
    button.textContent = done ? 'Copied' : 'Copying is blocked here';
    setTimeout(() => { button.textContent = 'Copy'; }, 1500);
  };
  return button;
}

const INLINE = /`([^`]+)`|\*\*(.+?)\*\*|\*([^\s*](?:[^*]*[^\s*])?)\*|\[([^\]]+)\]\((https?:\/\/[^\s)]+)\)|(https?:\/\/[^\s<>()]*[^\s<>().,;:!?'"*])/;

function inline(text) {
  const nodes = [];
  while (text) {
    const match = INLINE.exec(text);
    if (!match) { nodes.push(text); break; }
    if (match.index) nodes.push(text.slice(0, match.index));
    const [all, code, bold, italic, label, target, address] = match;
    if (code) nodes.push(make('code', code));
    else if (bold) nodes.push(make('strong', ...inline(bold)));
    else if (italic) nodes.push(make('em', ...inline(italic)));
    else {
      const link = make('a', label ?? address);
      link.href = target ?? address;
      link.target = '_blank';
      link.rel = 'noopener noreferrer';
      nodes.push(link);
    }
    text = text.slice(match.index + all.length);
  }
  return nodes;
}

const ITEM = /^(\s*)([-*+]|\d+[.)])\s+(.*)$/;
const isDivider = line => /^\s*\|?\s*:?-{2,}:?\s*(\|\s*:?-{2,}:?\s*)*\|?\s*$/.test(line ?? '') && line.includes('|');
const cells = line => line.trim().replace(/^\||\|$/g, '').split('|').map(cell => cell.trim());

/** Turns Markdown text into elements. Text that is still arriving, such as an open code block, is shown as far as it goes. */
export function render(text) {
  const lines = text.split('\n');
  const blocks = [];
  let at = 0;
  while (at < lines.length) {
    const line = lines[at];
    if (!line.trim()) { at++; continue; }

    const fence = /^\s*```\s*([^\s{]*)/.exec(line);
    if (fence) {
      const code = [];
      for (at++; at < lines.length && !/^\s*```\s*$/.test(lines[at]); at++) code.push(lines[at]);
      const complete = at++ < lines.length;
      const kind = panelKind(fence[1], code.join('\n'));
      if (kind) {
        const shown = panel(kind, code.join('\n')) ?? (complete ? null : make('p', '…'));
        if (shown) { blocks.push(shown); continue; }
      }
      const block = make('div', copyButton(() => code.join('\n')), make('pre', make('code', ...colorize(code.join('\n'), fence[1]))));
      block.className = 'code';
      blocks.push(block);
      continue;
    }
    const heading = /^(#{1,6})\s+(.*)$/.exec(line);
    if (heading) {
      blocks.push(make(`h${Math.min(heading[1].length + 2, 6)}`, ...inline(heading[2])));
      at++;
      continue;
    }
    if (/^\s*([-*_])(\s*\1){2,}\s*$/.test(line)) { blocks.push(make('hr')); at++; continue; }
    if (line.includes('|') && isDivider(lines[at + 1])) {
      const table = make('table', make('tr', ...cells(line).map(cell => make('th', ...inline(cell)))));
      for (at += 2; at < lines.length && lines[at].includes('|'); at++)
        table.append(make('tr', ...cells(lines[at]).map(cell => make('td', ...inline(cell)))));
      blocks.push(table);
      continue;
    }
    if (ITEM.test(line)) {
      const lists = []; // The open lists, outermost first, with their indentation.
      for (let item; at < lines.length && (item = ITEM.exec(lines[at])); at++) {
        const indent = item[1].length;
        while (lists.length > 1 && indent < lists.at(-1).indent) lists.pop();
        if (!lists.length || indent > lists.at(-1).indent + 1) {
          const list = make(/\d/.test(item[2]) ? 'ol' : 'ul');
          if (list.tagName === 'OL') list.start = parseInt(item[2], 10);
          if (lists.length) lists.at(-1).list.lastChild.append(list);
          else blocks.push(list);
          lists.push({ indent, list });
        }
        lists.at(-1).list.append(make('li', ...inline(item[3])));
      }
      continue;
    }
    const paragraph = [];
    while (at < lines.length && lines[at].trim() && !ITEM.test(lines[at]) && !/^\s*```|^#{1,6}\s/.test(lines[at])) paragraph.push(lines[at++]);
    blocks.push(make('p', ...paragraph.flatMap((part, i) => i ? [make('br'), ...inline(part)] : inline(part))));
  }
  return blocks;
}
