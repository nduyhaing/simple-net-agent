// Cards and forms that a model describes as JSON inside its answer. Everything becomes plain elements made here,
// so a model can choose words and fields, but no HTML, scripts, pictures or places to send anything.
// What somebody picks or fills in goes into the chat as their own message, through an "ask" event.

const element = (tag, text, props = {}) => Object.assign(document.createElement(tag), { textContent: text }, props);
const words = value => ['string', 'number', 'boolean'].includes(typeof value) ? String(value).slice(0, 2000) : '';
const list = value => Array.isArray(value) ? value.slice(0, 30) : [];
const ask = (node, text) => node.dispatchEvent(new CustomEvent('ask', { bubbles: true, detail: text }));

function card(data) {
  const node = element('fieldset', '', { className: 'card' });
  if (words(data.title)) node.append(element('strong', words(data.title)));
  if (words(data.subtitle)) node.append(element('small', words(data.subtitle)));
  if (words(data.text)) node.append(element('p', words(data.text)));
  const facts = list(data.facts).filter(fact => words(fact?.label) && words(fact.value));
  if (facts.length) {
    const table = element('dl', '');
    table.append(...facts.flatMap(fact => [element('dt', words(fact.label)), element('dd', words(fact.value))]));
    node.append(table);
  }
  const buttons = list(data.buttons).map(words).filter(Boolean);
  if (buttons.length) {
    // Several cards often have the same button, so the message says which one was meant.
    const title = words(data.title);
    const message = text => !title || text.toLowerCase().includes(title.toLowerCase()) ? text : `${text}: ${title}`;
    const row = element('div', '', { className: 'row' });
    row.append(...buttons.map(text => element('button', text, { type: 'button', title: `Send "${message(text)}"`, onclick: () => ask(node, message(text)) })));
    node.append(row);
  }
  return node.childElementCount ? node : null;
}

function field(data) {
  const name = words(data?.label);
  if (!name) return null;
  const options = list(data.options).map(words).filter(Boolean);
  let input;
  if (options.length) {
    input = element('select', '');
    input.append(element('option', 'Choose…', { value: '' }), ...options.map(text => element('option', text, { value: text })));
  } else if (data.type === 'long') input = element('textarea', '', { rows: 3 });
  else input = element('input', '', { type: { number: 'number', date: 'date', yesno: 'checkbox' }[data.type] ?? 'text' });
  if (input.type === 'number') input.step = 'any';
  if (input.type !== 'checkbox') {
    input.required = data.required === true;
    if (input.maxLength !== undefined) input.maxLength = 1000;
  }
  const label = element('label', '');
  if (input.type === 'checkbox') label.append(input, ` ${name}`);
  else label.append(input.required ? `${name} *` : name, input);
  return { label, read: () => [name, input.type === 'checkbox' ? (input.checked ? 'yes' : 'no') : input.value.trim()] };
}

function form(data) {
  const fields = list(data.fields).map(field).filter(Boolean);
  if (!fields.length) return null;
  const node = element('fieldset', '', { className: 'card' });
  const inner = element('form', '');
  const title = words(data.title);
  if (title) inner.append(element('strong', title));
  if (words(data.text)) inner.append(element('p', words(data.text)));
  inner.append(...fields.map(f => f.label), element('button', words(data.button) || 'Send', { className: 'primary' }));
  inner.onsubmit = event => {
    event.preventDefault();
    const answers = fields.map(f => f.read()).filter(([, value]) => value);
    ask(node, [title, ...answers.map(([name, value]) => `- ${name}: ${value}`)].filter(Boolean).join('\n'));
  };
  node.append(inner);
  return node;
}

/** Which panel a block of code stands for, or null. Small models often write "json" above the right data. */
export function panelKind(language, text) {
  if (['cards', 'card', 'form'].includes(language)) return language;
  if (language !== 'json') return null;
  let data;
  try { data = JSON.parse(text); } catch { return null; }
  if (Array.isArray(data?.cards) && Object.keys(data).length === 1) return 'cards';
  const isField = one => words(one?.label) && (one.type || one.options);
  return Array.isArray(data?.fields) && data.fields.length && data.fields.every(isField) ? 'form' : null;
}

/** Returns null when the text describes nothing that can be shown. */
export function panel(kind, text) {
  let data;
  try { data = JSON.parse(text); } catch { return null; }
  if (!data || typeof data !== 'object') return null;
  if (kind === 'form') return form(data);
  const cards = (Array.isArray(data) ? data : Array.isArray(data.cards) ? data.cards : [data]).slice(0, 12)
    .map(one => one && typeof one === 'object' ? card(one) : null).filter(Boolean);
  if (!cards.length) return null;
  const node = element('div', '', { className: 'cards' });
  node.append(...cards);
  return node;
}

/** Only the newest answer waits for a reply. Cards and forms of older ones stay readable. */
export function setPanels(container, active) {
  for (const node of container.querySelectorAll('.card')) node.disabled = !active;
}
