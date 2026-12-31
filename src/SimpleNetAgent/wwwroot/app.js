import { setPanels } from './cards.js';
import { draw } from './graph.js';
import { copyButton, render } from './markdown.js';
import { canListen, listen } from './speech.js';

const $ = id => document.getElementById(id);
const state = { user: null, guest: false, guestChat: [], info: null, users: [], editingUserId: null, providers: [], editingProviderId: null, mcpServers: [], editingMcpId: null, skills: [], chats: [], agents: [], agentId: null, conversationId: null, editingId: null, reply: null, files: [] };

// ---- Helpers ----

/** Sends one file. The custom header also proves that the request comes from this page. */
async function sendFile(path, file, headers = {}) {
  const response = await fetch(path, {
    method: 'POST',
    headers: { 'Content-Type': 'application/octet-stream', 'X-File-Name': encodeURIComponent(file.name), ...headers },
    body: file,
  });
  if (response.status === 401) return signedOut();
  if (!response.ok) throw new Error(`${file.name}: ${await problem(response)}`);
}

async function api(path, method = 'GET', body) {
  const response = await fetch(path, {
    method,
    headers: body ? { 'Content-Type': 'application/json' } : {},
    body: body && JSON.stringify(body),
  });
  if (response.status === 401) return signedOut();
  if (!response.ok) {
    const details = await response.clone().json().catch(() => null);
    throw Object.assign(new Error(await problem(response)), { needsCode: details?.needsCode });
  }
  return response.status === 204 ? null : response.json();
}

/** The session ended: reload to show the sign-in form. Never resolves, so callers do not carry on. */
function signedOut() {
  location.reload();
  return new Promise(() => {});
}

async function problem(response) {
  const details = await response.json().catch(() => null);
  if (response.status === 429 && !details?.detail) return 'Too many requests. Wait a minute and try again.';
  return details?.detail ?? `The request failed (${response.status}).`;
}

function element(tag, text, props = {}) {
  return Object.assign(document.createElement(tag), { textContent: text }, props);
}

function notify(message) {
  $('notice').textContent = message ?? '';
  $('notice').hidden = !message;
}

/** Like guard, but for a form: shows the failure next to its buttons. */
const guardForm = (form, action) => async event => {
  event.preventDefault();
  const error = form.querySelector('.error');
  error.hidden = true;
  try { await action(new FormData(form)); } catch (e) { error.textContent = e.message; error.hidden = false; }
};

const splitRoles = text => text.split(',').map(r => r.trim()).filter(Boolean);

/** Runs a UI action and shows its failure instead of losing it in the console. */
const guard = action => async event => {
  notify();
  try { await action(event); } catch (error) { notify(error.message); }
};

// ---- Chat ----

function addMessage(role, text) {
  const node = element('div', role === 'assistant' ? '' : text, { className: `message ${role}` });
  if (role === 'assistant') node.append(...render(text));
  $('messages').append(node);
  node.scrollIntoView({ block: 'end' });
  return node;
}

/** The names of the files that belong to a question. */
function addFiles(names) {
  if (names.length) $('messages').append(element('div', names.join(', '), { className: 'message files' }));
}

function showAttached() {
  $('attached').hidden = !state.files.length;
  $('attached').replaceChildren(...state.files.map(file => {
    const row = element('li', '');
    row.append(element('span', file.name), removeButton(`Remove ${file.name}`, () => {
      state.files = state.files.filter(f => f !== file);
      showAttached();
    }));
    return row;
  }));
}

/** Photos are far larger than models can use, and slow on a local one, so they are scaled down first. */
async function shrink(file) {
  const longest = 1280;
  if (!file.type.startsWith('image/')) return file;
  const picture = await createImageBitmap(file).catch(() => null);
  const scale = picture && longest / Math.max(picture.width, picture.height);
  if (!picture || scale >= 1) return file;
  const canvas = element('canvas', '', { width: Math.round(picture.width * scale), height: Math.round(picture.height * scale) });
  const context = canvas.getContext('2d');
  context.fillStyle = 'white'; // JPEG has no transparency.
  context.fillRect(0, 0, canvas.width, canvas.height);
  context.drawImage(picture, 0, 0, canvas.width, canvas.height);
  return new Promise(resolve => canvas.toBlob(blob => resolve(blob ?? file), 'image/jpeg', 0.9));
}

const toBase64 = blob => new Promise((resolve, reject) => {
  const reader = new FileReader();
  reader.onload = () => resolve(reader.result.slice(reader.result.indexOf(',') + 1));
  reader.onerror = () => reject(new Error('A file could not be read.'));
  reader.readAsDataURL(blob);
});

/** What the model thought before it answered, folded away. Returns the element that holds the text. */
function addThoughts(text) {
  const node = element('details', '', { className: 'thoughts' });
  const body = element('div', text);
  node.append(element('summary', 'Thoughts'), body);
  $('messages').append(node);
  return body;
}

function showWelcome() {
  const agent = state.agents.find(a => a.id === state.agentId);
  $('messages').replaceChildren(element('p', `Start a chat with ${agent?.name ?? 'an agent'}.`, { className: 'welcome' }));
}

/** Copy, and for saved answers good or bad, below an answer. Clicking the same verdict again takes it back. */
function addActions(message) {
  const row = element('div', '', { className: 'rating' });
  row.append(copyButton(() => message.content));
  $('messages').append(row);
  if (!message.id) return; // Guests' answers are not stored, so they cannot be rated.
  row.append(element('button', 'Share', { type: 'button', title: 'Share this answer', onclick: guard(() => openShare(message.id)) }));
  let current = message.rating;
  const buttons = [[1, 'Good'], [-1, 'Bad']].map(([value, label]) => {
    const button = element('button', label, { type: 'button', title: `${label} answer` });
    button.onclick = guard(async () => {
      const rating = current === value ? 0 : value;
      const comment = rating === -1 ? prompt('What was wrong? Administrators can read this, but not your chat.', '') : '';
      if (comment === null) return;
      await api(`/api/messages/${message.id}/rating`, 'PUT', { rating, comment });
      current = rating;
      show();
    });
    return [value, button];
  });
  const show = () => buttons.forEach(([value, button]) => button.setAttribute('aria-pressed', current === value));
  show();
  row.append(...buttons.map(([, button]) => button));
}

async function openChat(id) {
  state.reply?.abort();
  state.conversationId = id;
  state.guestChat = [];
  const messages = id ? await api(`/api/conversations/${id}/messages`) : [];
  if (state.conversationId !== id) return; // Another chat was opened meanwhile.
  if (messages.length) {
    $('messages').replaceChildren();
    messages.forEach(m => {
      if (m.thoughts) addThoughts(m.thoughts);
      addMessage(m.role, m.content);
      addFiles(m.attachments);
      if (m.role === 'assistant') addActions(m);
    });
    showNewestPanels();
  } else showWelcome();
  markCurrentChat();
}

/** Cards and forms can be used in the last answer only, and not while a reply is on its way. */
function showNewestPanels() {
  setPanels($('messages'), false);
  const last = [...$('messages').querySelectorAll('.message.user, .message.assistant')].at(-1);
  if (last && !state.reply) setPanels(last, true);
}

/** Sends what somebody chose on a card or filled into a form. */
async function answerPanel(text) {
  const draft = $('input').value;
  $('input').value = text;
  try { await send(); }
  finally { if (draft && !$('input').value) $('input').value = draft; }
}

async function* readEvents(response) {
  const reader = response.body.pipeThrough(new TextDecoderStream()).getReader();
  let buffer = '';
  for (;;) {
    const { done, value } = await reader.read();
    if (done) return;
    buffer += value;
    const events = buffer.split('\n\n');
    buffer = events.pop();
    for (const event of events) {
      const [type, data] = event.split('\n');
      yield { type: type.slice('event: '.length), data: JSON.parse(data.slice('data: '.length)) };
    }
  }
}

/** Asks for a better title in the background. The first question stays the title when that fails. */
async function nameChat(id) {
  try {
    const { title } = await api(`/api/conversations/${id}/title`, 'POST');
    const chat = state.chats.find(c => c.id === id);
    if (!chat || chat.title === title) return;
    if ($('search').value) chat.title = title; // The list shows search results now.
    else await loadChats();
    markCurrentChat();
  } catch { /* Not worth interrupting anybody. */ }
}

async function send() {
  const message = $('input').value.trim();
  if (!message || state.reply) return;
  state.stopListening?.();
  const reply = state.reply = new AbortController();
  $('send').textContent = 'Stop';
  $('messages').querySelector('.welcome')?.remove();
  $('input').value = '';
  const files = state.files;
  state.files = [];
  showAttached();
  addMessage('user', message);
  addFiles(files.map(f => f.name));
  showNewestPanels();
  const activity = addMessage('activity', 'Thinking…');
  const isNew = !state.guest && !state.conversationId;
  let answer = null;
  let thoughts = null;
  let answerText = '';
  let finished = false;

  try {
    const history = [...state.guestChat.slice(-19), { role: 'user', content: message }];
    // A shortened history must still begin with a question.
    if (history[0].role === 'assistant') history.shift();
    const attachments = await Promise.all(files.map(async f => ({ name: f.name, data: await toBase64(await shrink(f)) })));
    const response = await fetch(state.guest ? '/api/guest/chat' : '/api/chat', {
      method: 'POST',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify(state.guest
        ? { agentId: state.agentId, messages: history }
        : { agentId: state.agentId, conversationId: state.conversationId, message, attachments }),
      signal: reply.signal,
    });
    if (response.status === 401) return signedOut();
    if (!response.ok) throw new Error(await problem(response));
    const tools = [];
    for await (const { type, data } of readEvents(response)) {
      if (reply.signal.aborted) break;
      if (type === 'tool') {
        tools.push(data.name);
        if (!activity.isConnected) answer ? answer.before(activity) : $('messages').append(activity);
        activity.textContent = `Used ${tools.join(', ')}`;
      } else if (type === 'thought') {
        if (!tools.length) activity.remove();
        if (!thoughts) {
          thoughts = addThoughts('');
          thoughts.parentElement.open = true;
        }
        thoughts.append(data.text);
        thoughts.parentElement.scrollIntoView({ block: 'end' });
      } else if (type === 'text') {
        if (thoughts && !answer) thoughts.parentElement.open = false;
        if (!tools.length) activity.remove();
        answer ??= addMessage('assistant', '');
        answerText += data.text;
        answer.replaceChildren(...render(answerText));
        setPanels(answer, false);
        answer.scrollIntoView({ block: 'end' });
      } else if (type === 'warning') {
        const warning = element('div', data.message, { className: 'message activity' });
        answer ? answer.after(warning) : activity.before(warning);
      } else if (type === 'error') {
        throw new Error(data.message);
      } else if (type === 'done') {
        finished = true;
        if (state.guest) state.guestChat = [...history, { role: 'assistant', content: answerText.slice(0, 4000) }];
        state.conversationId = data.conversationId ?? null;
        addActions({ id: data.messageId, rating: 0, content: answerText });
      }
    }
    if (!finished && !reply.signal.aborted) throw new Error('The connection closed before the reply was complete.');
    await loadChats();
    if (isNew && state.conversationId) nameChat(state.conversationId);
  } catch (error) {
    activity.remove();
    if (error.name === 'AbortError') addMessage('activity', 'Stopped. This exchange was not saved.');
    else {
      if (!$('input').value) $('input').value = message; // Keep the question so it can be sent again.
      if (!state.files.length) state.files = files;
      showAttached();
      throw error;
    }
  } finally {
    state.reply = null;
    $('send').textContent = 'Send';
    showNewestPanels();
    if (state.guest) showGuestLimit().catch(() => {}); // Only a hint.
  }
}

// ---- Sidebar ----

function fillList(list, items, emptyText, render) {
  list.replaceChildren(...(items.length ? items.map(render) : [element('li', emptyText, { className: 'empty' })]));
}

function removeButton(label, action) {
  const button = element('button', '×', { type: 'button', title: label, onclick: guard(action) });
  button.setAttribute('aria-label', label);
  return button;
}

function markCurrentChat() {
  for (const button of $('chats').querySelectorAll('[data-id]'))
    button.setAttribute('aria-current', button.dataset.id === state.conversationId);
  const chat = state.chats.find(c => c.id === state.conversationId);
  $('chat-bar').hidden = !chat;
  $('chat-title').textContent = chat?.title ?? '';
}

async function loadChats() {
  if (state.guest) return;
  $('search').value = '';
  const chats = state.chats = await api(`/api/agents/${state.agentId}/conversations`);
  fillList($('chats'), chats, 'No chats yet', chat => {
    const row = element('li', '');
    const open = element('button', chat.title, { type: 'button', title: chat.title, onclick: guard(() => openChat(chat.id)) });
    open.dataset.id = chat.id;
    row.append(open, removeButton(`Delete chat ${chat.title}`, async () => {
      if (!confirm(`Delete the chat "${chat.title}"?`)) return;
      await api(`/api/conversations/${chat.id}`, 'DELETE');
      if (state.conversationId === chat.id) await openChat(null);
      await loadChats();
    }));
    return row;
  });
  markCurrentChat();
}

async function searchChats() {
  const text = $('search').value.trim();
  if (text.length < 2) return loadChats();
  const hits = await api('/api/conversations/search', 'POST', { text });
  if ($('search').value.trim() !== text) return; // The words changed meanwhile.
  fillList($('chats'), hits, 'Nothing found', hit => {
    const row = element('li', '');
    row.append(element('button', hit.title, { type: 'button', title: hit.excerpt || hit.title, onclick: guard(async () => {
      if (hit.agentId !== state.agentId) await selectAgent(hit.agentId);
      else await loadChats();
      await openChat(hit.conversationId);
    }) }));
    return row;
  });
}

/** One link in a list: until when it works, which can be changed, and a way to withdraw it. */
function shareControls(form, share, reload) {
  const until = element('select', '');
  until.setAttribute('aria-label', 'How long this link works');
  until.append(element('option', `Works until ${new Date(share.expiresAt).toLocaleString()}`, { value: '' }),
    ...[[1, '1 day'], [7, '7 days'], [30, '30 days'], [90, '90 days']].map(([days, text]) => element('option', `Change to ${text} from now`, { value: days })));
  until.onchange = guardForm(form, async () => {
    await api(`/api/shares/${share.id}`, 'PUT', { days: Number(until.value) });
    await reload();
  });
  const withdraw = removeButton('Withdraw this link', () => {});
  withdraw.onclick = guardForm(form, async () => {
    await api(`/api/shares/${share.id}`, 'DELETE');
    $('share-link-row').hidden = true;
    await reload();
  });
  return [until, withdraw];
}

/** @param answerId shares one answer; without it, the whole chat */
async function openShare(answerId) {
  state.sharedAnswer = answerId ?? null;
  $('share-title').textContent = answerId ? 'Share this answer' : 'Share this chat';
  $('share-text').textContent = answerId
    ? 'Anyone with the link can read this answer and its question, without an account. The rest of the chat stays private.'
    : 'Anyone with the link can read the chat as it is now, without an account. Later messages stay private.';
  $('share-link-row').hidden = true;
  $('share-form').querySelector('.error').hidden = true;
  await loadShares();
  $('share-dialog').showModal();
}

async function loadShares() {
  const shares = await api(`/api/conversations/${state.conversationId}/shares`);
  fillList($('shares'), shares, 'No links yet', share => {
    const row = element('li', '');
    row.append(...shareControls($('share-form'), share, loadShares));
    if (share.answerOnly) row.append(element('small', 'one answer'));
    return row;
  });
}

async function loadAllShares() {
  fillList($('all-shares'), await api('/api/shares'), 'You share nothing at the moment.', share => {
    const row = element('li', '', { className: 'share' });
    const open = element('button', share.title, { type: 'button', title: `Open the chat "${share.title}"`, onclick: guardForm($('shares-form'), async () => {
      if (share.agentId !== state.agentId) await selectAgent(share.agentId);
      await openChat(share.conversationId);
      $('shares-dialog').close();
    }) });
    open.append(element('small', share.answerOnly ? 'One answer' : 'Whole chat'));
    row.append(open, ...shareControls($('shares-form'), share, loadAllShares));
    return row;
  });
}

/** What to say about a document that is not ready to be searched, or an empty text. */
function documentNote(doc) {
  if (doc.state === 'failed') return 'could not be read';
  if (doc.state === 'reading') return doc.unreadPages > 1 ? `reading, ${doc.unreadPages} pages left` : 'reading';
  return doc.searchable ? '' : 'add again';
}

function documentHint(doc) {
  if (doc.state === 'failed') return doc.problem;
  if (doc.state === 'reading') return 'The model is reading the scanned pages. You can keep using the app or close it.';
  return '';
}

async function viewDocument(agentId, doc) {
  const { text, shortened } = await api(`/api/agents/${agentId}/documents/${doc.id}/text`);
  const move = element('button', 'Move to folder', { type: 'button', onclick: guard(async () => {
    const folder = prompt(`Move "${doc.name}" to which folder? Leave empty for none.`, doc.folder);
    if (folder === null) return;
    $('viewer-dialog').close();
    await api(`/api/agents/${agentId}/documents/${doc.id}/folder`, 'PUT', { folder });
    await loadDocuments();
  }) });
  const actions = [move];
  if (doc.hasFile) actions.push(element('a', 'Download', { href: `/api/agents/${agentId}/documents/${doc.id}/file`, download: doc.name, className: 'button' }));
  if (doc.state === 'failed') actions.unshift(element('button', 'Try again', { type: 'button', onclick: guard(async () => {
    $('viewer-dialog').close();
    await api(`/api/agents/${agentId}/documents/${doc.id}/read`, 'POST');
    await loadDocuments();
  }) }));
  const about = shortened ? 'The beginning of the text the agent can search.' : 'This is the text the agent can search.';
  showViewer(doc.name, [
    element('p', documentHint(doc) || about, { className: 'activity' }),
    ...(/\.md$/i.test(doc.name) ? render(text) : [element('div', text, { className: 'plain' })]),
  ], actions);
}

async function loadDocuments() {
  if (!state.user?.isAdmin) return;
  const agentId = state.agentId;
  clearTimeout(state.documentTimer);
  const documents = await api(`/api/agents/${agentId}/documents`);
  if (agentId !== state.agentId) return;
  clearTimeout(state.documentTimer);
  if (documents.some(d => d.state === 'reading')) state.documentTimer = setTimeout(() => loadDocuments().catch(() => {}), 5000);
  // Drawing the same list again would only take the focus away from somebody using it.
  const seen = agentId + JSON.stringify(documents);
  if (seen === state.documentsSeen) return;
  state.documentsSeen = seen;
  const folders = [...new Set(documents.map(d => d.folder))];
  $('folders').replaceChildren(...folders.filter(Boolean).map(f => element('option', '', { value: f })));
  // The list comes sorted by folder; a heading goes before the first document of each.
  const rows = folders.flatMap(folder => [...(folder ? [{ folder }] : []), ...documents.filter(d => d.folder === folder)]);
  fillList($('documents'), rows, 'No documents yet', doc => {
    if (!doc.id) return element('li', doc.folder, { className: 'folder' });
    const row = element('li', '');
    const note = documentNote(doc);
    const label = element('button', doc.name, {
      type: 'button',
      onclick: guard(() => viewDocument(agentId, doc)),
      title: documentHint(doc) || (doc.searchable ? `${doc.name}, ${doc.chunks} passages` : 'Indexed with a different embedding model. Add the file again to search it.'),
      className: doc.searchable && doc.state !== 'failed' ? '' : 'stale',
    });
    if (note) label.append(element('small', note));
    row.append(label);
    if (doc.hasFile) {
      const download = element('a', '↓', { href: `/api/agents/${agentId}/documents/${doc.id}/file`, download: doc.name, title: `Download ${doc.name}`, className: 'icon' });
      download.setAttribute('aria-label', `Download ${doc.name}`);
      row.append(download);
    }
    row.append(removeButton(`Delete document ${doc.name}`, async () => {
      if (!confirm(`Delete the document "${doc.name}"?`)) return;
      await api(`/api/agents/${agentId}/documents/${doc.id}`, 'DELETE');
      await loadDocuments();
    }));
    return row;
  });
}

async function upload() {
  const files = [...$('upload').files];
  const agentId = state.agentId;
  const label = document.querySelector('label[for=upload]');
  $('upload').disabled = true;
  try {
    for (const file of files) {
      label.textContent = `Indexing ${file.name}…`;
      await sendFile(`/api/agents/${agentId}/documents`, file, { 'X-Folder': encodeURIComponent($('folder').value) });
    }
  } finally {
    $('upload').value = '';
    $('upload').disabled = false;
    label.textContent = 'Add files';
    await loadDocuments();
  }
}

/** Sets up a dialog that adds one document from what its form says. */
function documentDialog(kind) {
  const form = $(`${kind}-form`);
  const dialog = $(`${kind}-dialog`);
  $(`open-${kind}`).onclick = () => {
    form.reset();
    form.querySelector('.error').hidden = true;
    dialog.showModal();
  };
  form.querySelector('[data-close]').onclick = () => dialog.close();
  form.onsubmit = guardForm(form, async data => {
    const save = form.querySelector('.primary');
    save.disabled = true;
    save.textContent = 'Indexing…';
    try {
      await api(`/api/agents/${state.agentId}/documents/${kind}`, 'POST', { ...Object.fromEntries(data), folder: $('folder').value });
    } finally {
      save.disabled = false;
      save.textContent = 'Add';
    }
    dialog.close();
    await loadDocuments();
  });
}

// ---- Connections ----

async function loadGraph() {
  clearTimeout(state.graphTimer);
  const { state: { passages, read, failed }, things } = await api(`/api/agents/${state.agentId}/graph`);
  const left = passages - read - failed;
  $('graph-state').textContent = [
    !passages ? 'This agent has no documents yet.'
      : left ? `${read} of ${passages} passages are read. The rest follows in the background.` : `${read} of ${passages} passages are read.`,
    failed && `${failed} could not be read. Check that the model is running, then read everything again.`,
    'A model finds these connections, so some may be wrong.',
  ].filter(Boolean).join(' ');
  $('graph-things').replaceChildren(...things.map(t => element('option', '', { value: t.name })));
  if (!state.graphThing && things.length) await showThing(things[0].name);
  if (!things.length) { $('graph-picture').replaceChildren(); $('graph-facts').replaceChildren(); }
  if (left && $('graph-dialog').open) state.graphTimer = setTimeout(() => loadGraph().catch(() => {}), 5000);
}

async function showThing(name) {
  const facts = await api(`/api/agents/${state.agentId}/graph/facts`, 'POST', { name });
  $('graph-picture').replaceChildren();
  if (!facts.length) return fillList($('graph-facts'), [], `Nothing is known about "${name}".`);
  state.graphThing = name;
  $('graph-find').value = name;
  $('graph-picture').replaceChildren(draw(name, facts, (event, other) => guardForm($('graph-form'), () => showThing(other))(event)));
  fillList($('graph-facts'), facts, '', fact => {
    const row = element('li', '');
    const text = element('span', `${fact.subject} ${fact.relation} ${fact.object}`);
    text.append(element('small', fact.document));
    row.append(text);
    return row;
  });
}

// ---- Agents ----

async function selectAgent(id) {
  state.agentId = id;
  $('agent').value = id;
  $('open-graph').hidden = !state.agents.find(a => a.id === id)?.graph;
  await openChat(null);
  await Promise.all([loadChats(), loadDocuments()]);
}

async function loadAgents(preferredId) {
  state.agents = await api(state.guest ? '/api/guest/agents' : '/api/agents');
  $('agent').replaceChildren(...state.agents.map(a => element('option', a.published === false ? `${a.name} (draft)` : a.name, { value: a.id })));
  const next = state.agents.find(a => a.id === preferredId) ?? state.agents[0];
  $('send').disabled = !next;
  if (next) await selectAgent(next.id);
  else $('messages').replaceChildren(element('p', 'No agent is available to you yet. Ask an administrator.', { className: 'welcome' }));
}

function checkboxes(container, name, options, selected, emptyText) {
  container.replaceChildren(...(options.length ? options.map(option => {
    const label = element('label', ` ${option.label}`, { title: option.title });
    label.prepend(element('input', '', { type: 'checkbox', name, value: option.value, checked: selected.includes(option.value) }));
    return label;
  }) : [element('span', emptyText, { className: 'activity' })]));
}

/** Servers to tick, each with a button that lists its tools so that only some of them can be allowed. */
function showMcpChoice(agent) {
  // An empty list stands for all tools, also those the server gets later.
  state.mcpTools = new Map(state.mcpServers.map(s => [s.id, (agent?.mcpTools ?? []).filter(t => t.startsWith(`${s.id}/`))]));
  checkboxes($('agent-mcp'), 'mcpServers', state.mcpServers.map(s => ({ value: s.id, label: s.name, title: s.endpoint })),
    agent?.mcpServers ?? [], 'Add a server under MCP first.');
  for (const server of $('agent-mcp').querySelectorAll('input')) {
    const list = element('div', '', { className: 'choices' });
    const button = element('button', '', { type: 'button', className: 'small' });
    const boxes = () => [...list.querySelectorAll('input')];
    const describe = () => { button.textContent = `Choose tools (${state.mcpTools.get(server.value).length || 'all'})`; };
    button.onclick = guardForm($('agent-form'), async () => {
      button.disabled = true;
      try {
        const tools = await api(`/api/mcp-servers/${server.value}/tools`, 'POST');
        const options = tools.map(t => ({ value: `${server.value}/${t.name}`, label: t.name, title: t.description }));
        const chosen = state.mcpTools.get(server.value);
        checkboxes(list, '', options, !server.checked ? [] : chosen.length ? chosen : options.map(o => o.value), 'The server has no tools.');
      } finally { button.disabled = false; }
    });
    list.onchange = () => {
      const chosen = boxes().filter(b => b.checked).map(b => b.value);
      server.checked = chosen.length > 0;
      state.mcpTools.set(server.value, chosen.length === boxes().length ? [] : chosen);
      describe();
    };
    server.onchange = () => {
      boxes().forEach(b => { b.checked = server.checked; });
      state.mcpTools.set(server.value, []);
      describe();
    };
    describe();
    server.parentElement.after(button, list);
  }
}

async function editAgent(agent) {
  await Promise.all([loadProviders(), loadMcpServers(), loadSkills()]);
  state.editingId = agent?.id ?? null;
  const form = $('agent-form');
  $('agent-dialog-title').textContent = agent ? 'Edit agent' : 'New agent';
  for (const field of ['name', 'description', 'instructions']) form.elements[field].value = agent?.[field] ?? '';
  checkboxes($('tools'), 'tools', state.info.tools.map(t => ({ value: t.name, label: t.name, title: t.description })), agent?.tools ?? [], '');
  checkboxes($('helpers'), 'helpers',
    state.agents.filter(a => a.id !== agent?.id).map(a => ({ value: a.id, label: a.name, title: a.description })),
    agent?.helpers ?? [], 'Create another agent first.');
  showMcpChoice(agent);
  checkboxes($('agent-skills'), 'skills', state.skills.map(s => ({ value: s.id, label: s.name, title: s.description })),
    agent?.skills ?? [], 'Add a skill under Skills first.');
  const models = state.providers.flatMap(p => p.models.map(m => ({ value: JSON.stringify([p.id, m]), label: `${p.name}: ${m}` })));
  form.elements.model.replaceChildren(
    element('option', `Default (${state.info.chatModel})`, { value: '' }),
    ...models.map(m => element('option', m.label, { value: m.value })));
  form.elements.model.value = agent?.providerId ? JSON.stringify([agent.providerId, agent.model]) : '';
  form.elements.temperature.value = agent?.temperature ?? '';
  form.elements.published.checked = agent?.published ?? true;
  form.elements.maxTokens.value = agent?.maxTokens ?? '';
  form.elements.thinking.checked = agent?.thinking ?? false;
  form.elements.cards.checked = agent?.cards ?? false;
  form.elements.graph.checked = agent?.graph ?? false;
  form.elements.access.value = agent?.access ?? 'members';
  form.elements.roles.value = agent?.roles.join(', ') ?? '';
  form.querySelector('.error').hidden = true;
  $('delete-agent').hidden = !agent || state.agents.length < 2;
  $('agent-dialog').showModal();
}

async function saveAgent(data) {
  const [providerId, model] = data.get('model') ? JSON.parse(data.get('model')) : [null, null];
  const saved = await api(state.editingId ? `/api/agents/${state.editingId}` : '/api/agents', state.editingId ? 'PUT' : 'POST', {
    name: data.get('name'),
    description: data.get('description'),
    instructions: data.get('instructions'),
    tools: data.getAll('tools'),
    helpers: data.getAll('helpers'),
    mcpServers: data.getAll('mcpServers'),
    mcpTools: [...state.mcpTools.values()].flat(),
    skills: data.getAll('skills'),
    providerId,
    model,
    temperature: data.get('temperature') === '' ? null : Number(data.get('temperature')),
    published: data.has('published'),
    maxTokens: data.get('maxTokens') === '' ? null : Number(data.get('maxTokens')),
    thinking: data.has('thinking'),
    cards: data.has('cards'),
    graph: data.has('graph'),
    access: data.get('access'),
    roles: splitRoles(data.get('roles')),
  });
  $('agent-dialog').close();
  await loadAgents(saved.id);
}

async function deleteAgent() {
  if (!confirm('Delete this agent with all its chats and documents?')) return;
  $('agent-dialog').close();
  await api(`/api/agents/${state.editingId}`, 'DELETE');
  await loadAgents();
}

// ---- Accounts ----

function editUser(user) {
  state.editingUserId = user?.id ?? null;
  const form = $('user-form');
  form.reset();
  $('user-title').textContent = user ? `Edit ${user.name}` : 'New user';
  form.elements.name.value = user?.name ?? '';
  form.elements.roles.value = user?.roles.join(', ') ?? '';
  form.elements.isAdmin.checked = user?.isAdmin ?? false;
  form.elements.disabled.checked = user?.disabled ?? false;
  form.elements.password.required = !user;
  $('reset-second').hidden = !user?.twoFactor || user.id === state.user.id;
  form.elements.password.placeholder = user ? 'Leave empty to keep the current one' : 'At least 10 characters';
  form.querySelector('.error').hidden = true;
}

async function loadUsers() {
  state.users = await api('/api/users');
  $('sign-up').value = (await api('/api/settings')).signUp;
  $('sign-up-note').textContent = state.users.some(u => u.pending)
    ? 'Somebody is waiting for approval. Open the account below, clear Disabled and save.' : '';
  fillList($('users'), state.users, 'No users', user => {
    const row = element('li', '');
    const label = [user.name, user.pending && 'waits for approval', user.isAdmin && 'administrator', user.twoFactor && 'two-step', ...user.roles].filter(Boolean).join(', ');
    row.append(element('button', label, { type: 'button', className: user.disabled && !user.pending ? 'disabled' : '', onclick: () => editUser(user) }));
    if (user.id !== state.user.id) row.append(removeButton(`Delete user ${user.name}`, async () => {
      if (!confirm(`Delete ${user.name} and all their chats?`)) return;
      await api(`/api/users/${user.id}`, 'DELETE');
      await loadUsers();
      editUser(null);
    }));
    return row;
  });
}

async function saveUser(data) {
  const id = state.editingUserId;
  await api(id ? `/api/users/${id}` : '/api/users', id ? 'PUT' : 'POST', {
    name: data.get('name'),
    password: data.get('password'),
    roles: splitRoles(data.get('roles')),
    isAdmin: data.has('isAdmin'),
    disabled: data.has('disabled'),
    resetTwoFactor: data.has('resetTwoFactor'),
  });
  await loadUsers();
  editUser(null);
}

// ---- Two-step sign-in ----

/** The dialog goes through the steps start, confirm and codes, or shows off when it is already on. */
function showSecond(step, data = {}) {
  const form = $('second-form');
  form.reset();
  form.querySelector('.error').hidden = true;
  $('second-text').textContent = {
    start: 'With this on, signing in also takes a code from an app on your phone, such as Google Authenticator or Microsoft Authenticator. Enter your password to begin.',
    confirm: 'Scan the picture with the app, or type in the key. Then enter the code the app shows.',
    codes: 'Two-step sign-in is on. Keep these recovery codes in a safe place. Each works once if you lose your phone, and they are shown only now.',
    off: `Two-step sign-in is on, with ${data.recoveryCodes} recovery codes left. To turn it off, enter your password and a code.`,
  }[step];
  $('second-picture').hidden = $('second-secret').hidden = step !== 'confirm';
  $('second-picture').src = data.picture ?? 'data:,';
  $('second-secret').textContent = data.secret ? `Key: ${data.secret.match(/.{1,4}/g).join(' ')}` : '';
  $('second-codes').hidden = step !== 'codes';
  $('second-codes').textContent = step === 'codes' ? data.recoveryCodes.join('\n') : '';
  $('second-password').hidden = step === 'confirm' || step === 'codes';
  $('second-code').hidden = step === 'start' || step === 'codes';
  $('second-button').hidden = step === 'codes';
  $('second-button').textContent = { start: 'Continue', confirm: 'Turn on', off: 'Turn off' }[step] ?? '';
  form.onsubmit = guardForm(form, async entered => {
    const input = { password: entered.get('password'), code: entered.get('code'), ticket: data.ticket };
    if (step === 'start') showSecond('confirm', await api('/api/two-factor/start', 'POST', input));
    else if (step === 'confirm') showSecond('codes', await api('/api/two-factor/confirm', 'POST', input));
    else if (step === 'off') {
      await api('/api/two-factor/off', 'POST', input);
      $('second-dialog').close();
    }
  });
}

// ---- Roles ----

function editRole(role) {
  state.editingRole = role?.name ?? null;
  const form = $('role-form');
  $('role-title').textContent = role ? `Edit ${role.name}` : 'New role';
  form.elements.name.value = role?.name ?? '';
  $('role-agents').textContent = role ? `Agents: ${role.agents.join(', ') || 'none yet. Choose the role in the settings of an agent.'}` : '';
  checkboxes($('role-users'), 'users', state.users.map(u => ({ value: u.id, label: u.name })), role?.users ?? [], '');
  form.querySelector('.error').hidden = true;
}

async function loadRoles() {
  const [roles, users] = await Promise.all([api('/api/roles'), api('/api/users')]);
  state.users = users;
  fillList($('roles'), roles, 'No roles yet', role => {
    const row = element('li', '');
    const count = (n, one, many) => `${n} ${n === 1 ? one : many}`;
    row.append(element('button', `${role.name}: ${count(role.users.length, 'person', 'people')}, ${count(role.agents.length, 'agent', 'agents')}`,
      { type: 'button', onclick: () => editRole(role) }));
    const remove = removeButton(`Delete role ${role.name}`, () => {});
    remove.onclick = guardForm($('role-form'), async () => {
      if (!confirm(`Delete the role "${role.name}"? People lose access to agents they reached through it.`)) return;
      await api(`/api/roles?name=${encodeURIComponent(role.name)}`, 'DELETE');
      await loadRoles();
      await reloadAgents();
      editRole(null);
    });
    row.append(remove);
    return row;
  });
}

/** Roles are part of the agents too, so an agent opened later must not bring back old ones. */
async function reloadAgents() {
  state.agents = await api('/api/agents');
}

// ---- Model providers ----

function editProvider(provider) {
  state.editingProviderId = provider?.id ?? null;
  const form = $('provider-form');
  const kinds = state.info.providerKinds;
  form.elements.kind.replaceChildren(...kinds.map(k => element('option', k.label, { value: k.id })));
  $('provider-title').textContent = provider ? `Edit ${provider.name}` : 'New provider';
  form.elements.kind.value = provider?.kind ?? kinds[0].id;
  form.elements.name.value = provider?.name ?? kinds[0].label;
  form.elements.endpoint.value = provider?.endpoint ?? kinds[0].endpoint;
  form.elements.models.value = provider?.models.join('\n') ?? '';
  form.elements.apiKey.value = '';
  form.elements.apiKey.placeholder = provider?.hasKey ? 'Leave empty to keep the current one' : '';
  form.querySelector('.error').hidden = true;
  $('list-models').hidden = !provider;
}

function changeKind() {
  if (state.editingProviderId) return;
  const form = $('provider-form');
  const kind = state.info.providerKinds.find(k => k.id === form.elements.kind.value);
  form.elements.name.value = kind.label;
  form.elements.endpoint.value = kind.endpoint;
}

async function loadProviders() {
  state.providers = await api('/api/providers');
  fillList($('providers'), state.providers, 'Only the default provider from .env', provider => {
    const row = element('li', '');
    row.append(element('button', provider.name, { type: 'button', onclick: () => editProvider(provider) }));
    const remove = removeButton(`Delete provider ${provider.name}`, () => {});
    remove.onclick = guardForm($('provider-form'), async () => {
      if (!confirm(`Delete the provider "${provider.name}"?`)) return;
      await api(`/api/providers/${provider.id}`, 'DELETE');
      await loadProviders();
      editProvider(null);
    });
    row.append(remove);
    return row;
  });
}

async function saveProvider(data) {
  const id = state.editingProviderId;
  const saved = await api(id ? `/api/providers/${id}` : '/api/providers', id ? 'PUT' : 'POST', {
    kind: data.get('kind'),
    name: data.get('name'),
    endpoint: data.get('endpoint'),
    apiKey: data.get('apiKey'),
    models: data.get('models').split('\n'),
  });
  await loadProviders();
  editProvider(saved);
}

// ---- MCP servers ----

function editMcp(server) {
  state.editingMcpId = server?.id ?? null;
  const form = $('mcp-form');
  form.reset();
  $('mcp-title').textContent = server ? `Edit ${server.name}` : 'New server';
  form.elements.name.value = server?.name ?? '';
  form.elements.endpoint.value = server?.endpoint ?? '';
  form.elements.token.placeholder = server?.hasToken ? 'Leave empty to keep the current one' : 'Only if the server needs one';
  form.querySelector('.error').hidden = true;
  $('mcp-tools').textContent = '';
  $('test-mcp').hidden = !server;
}

async function loadMcpServers() {
  state.mcpServers = await api('/api/mcp-servers');
  fillList($('mcp-servers'), state.mcpServers, 'No servers', server => {
    const row = element('li', '');
    row.append(element('button', server.name, { type: 'button', onclick: () => editMcp(server) }));
    const remove = removeButton(`Delete server ${server.name}`, () => {});
    remove.onclick = guardForm($('mcp-form'), async () => {
      if (!confirm(`Delete the server "${server.name}"? Agents lose its tools.`)) return;
      await api(`/api/mcp-servers/${server.id}`, 'DELETE');
      await loadMcpServers();
      editMcp(null);
    });
    row.append(remove);
    return row;
  });
}

async function saveMcp(data) {
  const id = state.editingMcpId;
  const saved = await api(id ? `/api/mcp-servers/${id}` : '/api/mcp-servers', id ? 'PUT' : 'POST', {
    name: data.get('name'),
    endpoint: data.get('endpoint'),
    token: data.get('token'),
  });
  await loadMcpServers();
  editMcp(saved);
}

// ---- Skills ----

/** Shows something to read in a dialog of its own, with buttons or links for what can be done with it. */
function showViewer(title, content, actions = []) {
  $('viewer-title').textContent = title;
  $('viewer-body').replaceChildren(...content);
  $('viewer-actions').replaceChildren(...actions);
  $('viewer-dialog').showModal();
  $('viewer-body').scrollTop = 0;
}

async function viewSkill(id) {
  const skill = await api(`/api/skills/${id}`);
  const files = Object.entries(skill.files).map(([path, text]) => {
    const node = element('details', '');
    node.append(element('summary', path), element('pre', text));
    return node;
  });
  showViewer(skill.name, [element('p', skill.description, { className: 'activity' }), ...render(skill.body), ...files],
    [element('a', 'Export', { href: `/api/skills/${id}/export`, download: '', className: 'button' })]);
}

async function loadSkills() {
  state.skills = await api('/api/skills');
  fillList($('skills'), state.skills, 'No skills', skill => {
    const row = element('li', '');
    row.append(element('button', skill.name, { type: 'button', title: skill.description, onclick: guardForm($('skills-form'), () => viewSkill(skill.id)) }), removeButton(`Delete skill ${skill.name}`, async () => {
      if (!confirm(`Delete the skill "${skill.name}"? Agents lose it.`)) return;
      await api(`/api/skills/${skill.id}`, 'DELETE');
      await loadSkills();
    }));
    return row;
  });
}

/** @param mode 'setup', 'signIn' or 'signUp' */
function showGate(mode, canSignUp) {
  const needsSetup = mode === 'setup';
  const creates = mode !== 'signIn';
  $('gate').hidden = false;
  $('gate-text').textContent = `${needsSetup ? 'Create the administrator account.' : creates ? 'Create your account.' : 'Sign in to continue.'}${creates ? ' The password needs at least 10 characters.' : ''}`;
  $('gate-button').textContent = creates ? 'Create account' : 'Sign in';
  $('gate-error').hidden = true;
  $('gate-code').hidden = true;
  $('gate-form').elements.code.value = '';
  $('switch-gate').hidden = !canSignUp;
  $('switch-gate').textContent = creates ? 'I have an account' : 'Create an account';
  $('switch-gate').onclick = () => showGate(creates ? 'signIn' : 'signUp', canSignUp);
  const password = $('gate-form').elements.password;
  password.autocomplete = creates ? 'new-password' : 'current-password';
  if (creates) password.minLength = 10;
  else password.removeAttribute('minlength');
  $('gate-form').onsubmit = guardForm($('gate-form'), async data => {
    const result = await api({ setup: '/api/setup', signIn: '/api/login', signUp: '/api/sign-up' }[mode], 'POST', { name: data.get('name'), password: data.get('password'), code: data.get('code') }).catch(error => {
      if (error.needsCode) {
        $('gate-code').hidden = false;
        $('gate-form').elements.code.focus();
      }
      throw error;
    });
    if (!result?.waits) return location.reload();
    showGate('signIn', canSignUp);
    $('gate-form').reset();
    $('gate-text').textContent = 'Your account was created. You can sign in once an administrator approves it.';
  });
}

// ---- Statistics ----

async function loadStats() {
  const { from, to } = $('stats-form').elements;
  const chosen = !$('stats-days').value;
  $('stats-dates').hidden = !chosen;
  if (chosen && !from.value) {
    const day = ago => new Date(Date.now() - ago * 86400000).toISOString().slice(0, 10);
    [from.value, to.value] = [day(29), day(0)];
  }
  const range = chosen ? new URLSearchParams([['from', from.value], ['to', to.value]].filter(([, day]) => day)) : `days=${$('stats-days').value}`;
  const [stats, feedback] = await Promise.all([api(`/api/stats?${range}`), api('/api/feedback')]);
  const money = cost => cost === null ? '' : `$${cost.toLocaleString(undefined, { minimumFractionDigits: 2, maximumFractionDigits: cost < 1 ? 4 : 2 })}`;
  const priced = stats.total.cost !== null;
  $('stats-total').textContent = stats.total.replies
    ? `${stats.total.replies.toLocaleString()} replies, ${(stats.total.inputTokens + stats.total.outputTokens).toLocaleString()} tokens${priced ? `, ${money(stats.total.cost)}` : ''}` : '';
  const table = (title, rows) => {
    const node = element('table', '');
    const line = (tag, cells) => {
      const row = element('tr', '');
      row.append(...cells.map(cell => element(tag, typeof cell === 'number' ? cell.toLocaleString() : cell)));
      return row;
    };
    node.append(line('th', [title, 'Replies', 'Tokens in', 'Tokens out', ...(priced ? ['Cost'] : [])]),
      ...rows.map(r => line('td', [r.name, r.replies, r.inputTokens, r.outputTokens, ...(priced ? [money(r.cost)] : [])])));
    return node;
  };
  $('stats').replaceChildren(...(stats.byDay.length
    ? [table('Agent', stats.byAgent), table('Person', stats.byUser), table('Model', stats.byModel), table('Day', stats.byDay)]
    : [element('p', 'No replies in this period.')]));
  $('prices').replaceChildren(...(stats.prices.length ? stats.prices.map(price => {
    const row = element('fieldset', '');
    row.dataset.model = price.model;
    const field = (label, name) => {
      const node = element('label', `${label} `);
      node.append(element('input', '', { type: 'number', name, min: 0, step: 'any', value: price[name] ?? '' }));
      return node;
    };
    row.append(element('legend', price.model), field('Tokens in', 'input'), field('Tokens out', 'output'));
    return row;
  }) : [element('p', 'No model was used yet.')]));
  fillList($('feedback'), feedback, 'No ratings yet', item => {
    const row = element('li', '');
    row.append(element('span', `${item.rating > 0 ? 'Good' : 'Bad'}, ${item.agent}, ${new Date(item.ratedAt).toLocaleDateString()}${item.comment && `: ${item.comment}`}`));
    return row;
  });
}

/** Guests share a limit. It turns red when little is left. */
async function showGuestLimit() {
  const { today } = await api('/api/guest/limits');
  $('guest-left').textContent = `${today.left.toLocaleString()} of ${today.of.toLocaleString()} messages left today.`;
  $('guest-left').className = today.left <= today.of / 10 ? 'danger' : '';
}

async function enterAsGuest() {
  state.guest = true;
  $('gate').hidden = true;
  $('guest-note').hidden = false;
  for (const node of document.querySelectorAll('[data-admin], [data-member]')) node.hidden = true;
  for (const node of document.querySelectorAll('aside, main')) node.hidden = false;
  await Promise.all([loadAgents(), showGuestLimit()]);
}

// ---- Start ----

$('open-stats').onclick = guard(async () => { await loadStats(); $('stats-dialog').showModal(); });
$('stats-days').onchange = $('stats-form').onchange = guardForm($('stats-form'), loadStats);
$('stats-form').onsubmit = guardForm($('stats-form'), loadStats);
$('prices-form').onsubmit = guardForm($('prices-form'), async () => {
  const number = input => input.value === '' ? null : Number(input.value);
  for (const row of $('prices').querySelectorAll('fieldset')) {
    const [input, output] = [...row.querySelectorAll('input')];
    if (input.value === input.defaultValue && output.value === output.defaultValue) continue;
    await api('/api/prices', 'PUT', { model: row.dataset.model, input: number(input), output: number(output) });
  }
  await loadStats();
});
$('close-stats').onclick = () => $('stats-dialog').close();
$('enter-as-guest').onclick = guard(enterAsGuest);
$('guest-sign-in').onclick = () => location.reload();

$('sign-out').onclick = guard(async () => { await api('/api/logout', 'POST'); signedOut(); });
$('open-users').onclick = guard(async () => { await loadUsers(); editUser(null); $('users-dialog').showModal(); });
$('sign-up').onchange = guardForm($('user-form'), () => api('/api/settings', 'PUT', { signUp: $('sign-up').value }));
$('new-user').onclick = () => editUser(null);
$('close-users').onclick = () => $('users-dialog').close();
$('user-form').onsubmit = guardForm($('user-form'), saveUser);
$('open-roles').onclick = guard(async () => { await loadRoles(); editRole(null); $('roles-dialog').showModal(); });
$('new-role').onclick = () => editRole(null);
$('close-roles').onclick = () => $('roles-dialog').close();
$('role-form').onsubmit = guardForm($('role-form'), async data => {
  await api('/api/roles', 'PUT', { name: state.editingRole, newName: data.get('name'), users: data.getAll('users') });
  await loadRoles();
  await reloadAgents();
  editRole(null);
});
$('open-mcp').onclick = guard(async () => { await loadMcpServers(); editMcp(null); $('mcp-dialog').showModal(); });
$('new-mcp').onclick = () => editMcp(null);
$('close-mcp').onclick = () => $('mcp-dialog').close();
$('mcp-form').onsubmit = guardForm($('mcp-form'), saveMcp);
$('test-mcp').onclick = guardForm($('mcp-form'), async () => {
  $('mcp-tools').textContent = 'Connecting…';
  try {
    const tools = await api(`/api/mcp-servers/${state.editingMcpId}/tools`, 'POST');
    $('mcp-tools').textContent = tools.length ? `Tools: ${tools.map(t => t.name).join(', ')}` : 'The server has no tools.';
  } catch (error) { $('mcp-tools').textContent = ''; throw error; }
});
$('open-skills').onclick = guard(async () => { await loadSkills(); $('skills-dialog').showModal(); });
$('close-viewer').onclick = () => $('viewer-dialog').close();
$('close-skills').onclick = () => $('skills-dialog').close();
$('skill-file').onchange = guardForm($('skills-form'), async () => {
  const [file] = $('skill-file').files;
  try { if (file) await sendFile('/api/skills', file); } finally { $('skill-file').value = ''; }
  await loadSkills();
});
$('open-providers').onclick = guard(async () => { await loadProviders(); editProvider(null); $('providers-dialog').showModal(); });
$('new-provider').onclick = () => editProvider(null);
$('close-providers').onclick = () => $('providers-dialog').close();
$('provider-form').onsubmit = guardForm($('provider-form'), saveProvider);
$('provider-form').elements.kind.onchange = changeKind;
$('list-models').onclick = guardForm($('provider-form'), async () => {
  const models = await api(`/api/providers/${state.editingProviderId}/models`, 'POST');
  $('provider-form').elements.models.value = models.join('\n');
});
$('search').oninput = guard(async () => {
  clearTimeout(state.searchTimer);
  await new Promise(resolve => { state.searchTimer = setTimeout(resolve, 250); });
  await searchChats();
});
$('rename-chat').onclick = guard(async () => {
  const title = prompt('Title of this chat', $('chat-title').textContent);
  if (title === null) return;
  await api(`/api/conversations/${state.conversationId}`, 'PUT', { title });
  await loadChats();
});
$('open-graph').onclick = guard(async () => {
  state.graphThing = null;
  $('graph-form').reset();
  $('graph-form').querySelector('.error').hidden = true;
  $('graph-dialog').showModal();
  await loadGraph();
});
$('close-graph').onclick = () => $('graph-dialog').close();
$('graph-find').onchange = $('graph-form').onsubmit = guardForm($('graph-form'), async () => {
  const name = $('graph-find').value.trim();
  if (name && name !== state.graphThing) await showThing(name);
});
$('reset-graph').onclick = guardForm($('graph-form'), async () => {
  if (!confirm('Forget all connections of this agent and let the model read its documents again?')) return;
  await api(`/api/agents/${state.agentId}/graph`, 'DELETE');
  state.graphThing = null;
  await loadGraph();
});
$('messages').addEventListener('ask', guard(event => answerPanel(event.detail)));
$('share-chat').onclick = guard(() => openShare());
$('open-shares').onclick = guard(async () => {
  $('shares-form').querySelector('.error').hidden = true;
  await loadAllShares();
  $('shares-dialog').showModal();
});
$('close-shares').onclick = () => $('shares-dialog').close();
$('close-share').onclick = () => $('share-dialog').close();
$('share-form').onsubmit = guardForm($('share-form'), async data => {
  const { token } = await api(`/api/conversations/${state.conversationId}/shares`, 'POST', { days: Number(data.get('days')), messageId: state.sharedAnswer });
  $('share-link').value = `${location.origin}/shared.html#${token}`;
  $('share-link-row').hidden = false;
  $('share-link').select();
  await loadShares();
});
$('open-preferences').onclick = guard(async () => {
  $('preferences-form').elements.text.value = (await api('/api/preferences')).text;
  $('preferences-form').querySelector('.error').hidden = true;
  $('preferences-dialog').showModal();
});
$('close-preferences').onclick = () => $('preferences-dialog').close();
$('preferences-form').onsubmit = guardForm($('preferences-form'), async data => {
  await api('/api/preferences', 'PUT', { text: data.get('text') });
  $('preferences-dialog').close();
});
$('open-look').onclick = () => {
  for (const name of ['theme', 'accent', 'speech']) $('look-form').elements[name].value = look.read(name);
  $('look-dialog').showModal();
};
$('look-form').onchange = event => look.save(event.target.name, event.target.value);
$('open-password').onclick = () => { $('password-form').reset(); $('password-form').querySelector('.error').hidden = true; $('password-dialog').showModal(); };
$('open-second').onclick = guard(async () => {
  const status = await api('/api/two-factor');
  showSecond(status.on ? 'off' : 'start', status);
  $('second-dialog').showModal();
});
$('close-second').onclick = () => $('second-dialog').close();
$('second-dialog').onclose = () => showSecond('start'); // Leaves no key or recovery code in the page.
$('open-leave').onclick = () => {
  $('password-dialog').close();
  $('leave-form').reset();
  $('leave-form').querySelector('.error').hidden = true;
  $('leave-code').hidden = true;
  $('leave-dialog').showModal();
};
$('close-leave').onclick = () => $('leave-dialog').close();
$('leave-form').onsubmit = guardForm($('leave-form'), async data => {
  await api('/api/account/delete', 'POST', { password: data.get('password'), code: data.get('code') }).catch(error => {
    if (error.needsCode) $('leave-code').hidden = false;
    throw error;
  });
  location.reload();
});
$('close-password').onclick = () => $('password-dialog').close();
$('password-form').onsubmit = guardForm($('password-form'), async data => {
  await api('/api/password', 'POST', { current: data.get('current'), new: data.get('new') });
  $('password-dialog').close();
});
$('composer').onsubmit = event => {
  event.preventDefault();
  if (state.reply) state.reply.abort();
  else guard(send)();
};
function speak() {
  notify();
  $('speak').textContent = 'Stop listening';
  $('speak').setAttribute('aria-pressed', 'true');
  state.stopListening = listen($('input'), look.read('speech'), problem => {
    state.stopListening = null;
    $('speak').textContent = 'Speak';
    $('speak').setAttribute('aria-pressed', 'false');
    if (problem) notify(problem);
  });
  $('input').focus();
}
$('speak').hidden = $('speech-language').hidden = !canListen();
$('speak').onclick = guard(() => {
  if (state.stopListening) return state.stopListening();
  if (look.read('speechAccepted')) return speak();
  $('speech-dialog').returnValue = '';
  $('speech-dialog').showModal();
});
$('speech-dialog').onclose = guard(() => {
  if ($('speech-dialog').returnValue !== 'yes') return;
  look.save('speechAccepted', 'yes');
  speak();
});
$('attach').onclick = () => $('attach-files').click();
$('attach-files').onchange = () => {
  state.files = [...state.files, ...$('attach-files').files];
  $('attach-files').value = '';
  showAttached();
  $('input').focus();
};
$('input').onkeydown = event => {
  if (event.key !== 'Enter' || event.shiftKey || event.isComposing) return; // isComposing: Vietnamese and other IMEs
  event.preventDefault();
  guard(send)();
};
$('agent').onchange = guard(() => selectAgent($('agent').value));
$('new-chat').onclick = guard(() => openChat(null));
$('new-agent').onclick = guard(() => editAgent(null));
$('edit-agent').onclick = guard(() => editAgent(state.agents.find(a => a.id === state.agentId)));
$('copy-agent').onclick = guard(async () => {
  $('copy-agent').disabled = true;
  try {
    const copy = await api(`/api/agents/${state.agentId}/copy`, 'POST');
    await loadAgents(copy.id);
    await editAgent(copy);
  } finally { $('copy-agent').disabled = false; }
});
$('agent-form').onsubmit = guardForm($('agent-form'), saveAgent);
$('cancel-agent').onclick = () => $('agent-dialog').close();
$('delete-agent').onclick = guard(deleteAgent);
$('upload').onchange = guard(upload);
documentDialog('page');
documentDialog('text');

guard(async () => {
  const session = await api('/api/session');
  if (!session.user) {
    showGate(session.needsSetup ? 'setup' : 'signIn', session.canSignUp);
    $('enter-as-guest').hidden = session.needsSetup || !(await api('/api/guest/agents')).length;
    return;
  }
  state.user = session.user;
  $('me').textContent = session.user.name;
  for (const node of document.querySelectorAll('[data-admin]')) node.hidden = !session.user.isAdmin;
  for (const node of document.querySelectorAll('aside, main')) node.hidden = false;
  state.info = await api('/api/info');
  $('model').textContent = `${state.info.provider}: ${state.info.chatModel}`;
  await loadAgents();
})();
