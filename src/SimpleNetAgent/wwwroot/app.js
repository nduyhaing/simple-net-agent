const $ = id => document.getElementById(id);
const state = { info: null, agents: [], agentId: null, conversationId: null, editingId: null, reply: null };

// ---- Helpers ----

async function api(path, method = 'GET', body) {
  const response = await fetch(path, {
    method,
    headers: body ? { 'Content-Type': 'application/json' } : {},
    body: body && JSON.stringify(body),
  });
  if (!response.ok) throw new Error(await problem(response));
  return response.status === 204 ? null : response.json();
}

async function problem(response) {
  const details = await response.json().catch(() => null);
  return details?.detail ?? `The request failed (${response.status}).`;
}

function element(tag, text, props = {}) {
  return Object.assign(document.createElement(tag), { textContent: text }, props);
}

function notify(message) {
  $('notice').textContent = message ?? '';
  $('notice').hidden = !message;
}

/** Runs a UI action and shows its failure instead of losing it in the console. */
const guard = action => async event => {
  notify();
  try { await action(event); } catch (error) { notify(error.message); }
};

// ---- Chat ----

function addMessage(role, text) {
  const node = element('div', text, { className: `message ${role}` });
  $('messages').append(node);
  node.scrollIntoView({ block: 'end' });
  return node;
}

function showWelcome() {
  const agent = state.agents.find(a => a.id === state.agentId);
  $('messages').replaceChildren(element('p', `Start a chat with ${agent?.name ?? 'an agent'}.`, { className: 'welcome' }));
}

async function openChat(id) {
  state.reply?.abort();
  state.conversationId = id;
  const messages = id ? await api(`/api/conversations/${id}/messages`) : [];
  if (state.conversationId !== id) return; // Another chat was opened meanwhile.
  if (messages.length) {
    $('messages').replaceChildren();
    messages.forEach(m => addMessage(m.role, m.content));
  } else showWelcome();
  markCurrentChat();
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

async function send() {
  const message = $('input').value.trim();
  if (!message || state.reply) return;
  const reply = state.reply = new AbortController();
  $('send').textContent = 'Stop';
  $('messages').querySelector('.welcome')?.remove();
  $('input').value = '';
  addMessage('user', message);
  const activity = addMessage('activity', 'Thinking…');
  let answer = null;
  let finished = false;

  try {
    const response = await fetch('/api/chat', {
      method: 'POST',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify({ agentId: state.agentId, conversationId: state.conversationId, message }),
      signal: reply.signal,
    });
    if (!response.ok) throw new Error(await problem(response));
    const tools = [];
    for await (const { type, data } of readEvents(response)) {
      if (reply.signal.aborted) break;
      if (type === 'tool') {
        tools.push(data.name);
        activity.textContent = `Used ${tools.join(', ')}`;
      } else if (type === 'text') {
        if (!tools.length) activity.remove();
        answer ??= addMessage('assistant', '');
        answer.textContent += data.text;
        answer.scrollIntoView({ block: 'end' });
      } else if (type === 'error') {
        throw new Error(data.message);
      } else if (type === 'done') {
        finished = true;
        state.conversationId = data.conversationId;
      }
    }
    if (!finished && !reply.signal.aborted) throw new Error('The connection closed before the reply was complete.');
    await loadChats();
  } catch (error) {
    activity.remove();
    if (error.name === 'AbortError') addMessage('activity', 'Stopped. This exchange was not saved.');
    else {
      if (!$('input').value) $('input').value = message; // Keep the question so it can be sent again.
      throw error;
    }
  } finally {
    state.reply = null;
    $('send').textContent = 'Send';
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
}

async function loadChats() {
  const chats = await api(`/api/agents/${state.agentId}/conversations`);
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

async function loadDocuments() {
  const agentId = state.agentId;
  const documents = await api(`/api/agents/${agentId}/documents`);
  fillList($('documents'), documents, 'No documents yet', doc => {
    const row = element('li', '');
    const label = element('span', doc.searchable ? doc.name : `${doc.name} (add again)`, {
      title: doc.searchable ? `${doc.name}, ${doc.chunks} passages` : 'Indexed with a different embedding model. Add the file again to search it.',
      className: doc.searchable ? '' : 'stale',
    });
    row.append(label, removeButton(`Delete document ${doc.name}`, async () => {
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
      await api(`/api/agents/${agentId}/documents`, 'POST', { name: file.name, text: await file.text() });
    }
  } finally {
    $('upload').value = '';
    $('upload').disabled = false;
    label.textContent = 'Add text files';
    await loadDocuments();
  }
}

// ---- Agents ----

async function selectAgent(id) {
  state.agentId = id;
  $('agent').value = id;
  await openChat(null);
  await Promise.all([loadChats(), loadDocuments()]);
}

async function loadAgents(preferredId) {
  state.agents = await api('/api/agents');
  $('agent').replaceChildren(...state.agents.map(a => element('option', a.name, { value: a.id })));
  const next = state.agents.find(a => a.id === preferredId) ?? state.agents[0];
  if (next) await selectAgent(next.id);
}

function checkboxes(container, name, options, selected, emptyText) {
  container.replaceChildren(...(options.length ? options.map(option => {
    const label = element('label', ` ${option.label}`, { title: option.title });
    label.prepend(element('input', '', { type: 'checkbox', name, value: option.value, checked: selected.includes(option.value) }));
    return label;
  }) : [element('span', emptyText, { className: 'activity' })]));
}

function editAgent(agent) {
  state.editingId = agent?.id ?? null;
  const form = $('agent-form');
  $('agent-dialog-title').textContent = agent ? 'Edit agent' : 'New agent';
  for (const field of ['name', 'description', 'instructions']) form.elements[field].value = agent?.[field] ?? '';
  checkboxes($('tools'), 'tools', state.info.tools.map(t => ({ value: t.name, label: t.name, title: t.description })), agent?.tools ?? [], '');
  checkboxes($('helpers'), 'helpers',
    state.agents.filter(a => a.id !== agent?.id).map(a => ({ value: a.id, label: a.name, title: a.description })),
    agent?.helpers ?? [], 'Create another agent first.');
  $('delete-agent').hidden = !agent || state.agents.length < 2;
  $('agent-dialog').showModal();
}

async function saveAgent() {
  const data = new FormData($('agent-form'));
  const saved = await api(state.editingId ? `/api/agents/${state.editingId}` : '/api/agents', state.editingId ? 'PUT' : 'POST', {
    name: data.get('name'),
    description: data.get('description'),
    instructions: data.get('instructions'),
    tools: data.getAll('tools'),
    helpers: data.getAll('helpers'),
  });
  await loadAgents(saved.id);
}

async function deleteAgent() {
  if (!confirm('Delete this agent with all its chats and documents?')) return;
  $('agent-dialog').close();
  await api(`/api/agents/${state.editingId}`, 'DELETE');
  await loadAgents();
}

// ---- Start ----

$('composer').onsubmit = event => {
  event.preventDefault();
  if (state.reply) state.reply.abort();
  else guard(send)();
};
$('input').onkeydown = event => {
  if (event.key !== 'Enter' || event.shiftKey || event.isComposing) return; // isComposing: Vietnamese and other IMEs
  event.preventDefault();
  guard(send)();
};
$('agent').onchange = guard(() => selectAgent($('agent').value));
$('new-chat').onclick = guard(() => openChat(null));
$('new-agent').onclick = () => editAgent(null);
$('edit-agent').onclick = () => editAgent(state.agents.find(a => a.id === state.agentId));
$('agent-form').onsubmit = guard(saveAgent);
$('cancel-agent').onclick = () => $('agent-dialog').close();
$('delete-agent').onclick = guard(deleteAgent);
$('upload').onchange = guard(upload);

guard(async () => {
  state.info = await api('/api/info');
  $('model').textContent = `${state.info.provider}: ${state.info.chatModel}`;
  await loadAgents();
})();
