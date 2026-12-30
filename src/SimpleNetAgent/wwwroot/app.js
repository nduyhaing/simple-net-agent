const $ = id => document.getElementById(id);
const state = { user: null, info: null, users: [], editingUserId: null, providers: [], editingProviderId: null, mcpServers: [], editingMcpId: null, skills: [], agents: [], agentId: null, conversationId: null, editingId: null, reply: null };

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
  if (!response.ok) throw new Error(await problem(response));
  return response.status === 204 ? null : response.json();
}

/** The session ended: reload to show the sign-in form. Never resolves, so callers do not carry on. */
function signedOut() {
  location.reload();
  return new Promise(() => {});
}

async function problem(response) {
  if (response.status === 429) return 'Too many attempts. Wait a minute and try again.';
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
    if (response.status === 401) return signedOut();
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
      } else if (type === 'warning') {
        activity.before(element('div', data.message, { className: 'message activity' }));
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
  if (!state.user.isAdmin) return;
  const agentId = state.agentId;
  const documents = await api(`/api/agents/${agentId}/documents`);
  const folders = [...new Set(documents.map(d => d.folder))];
  $('folders').replaceChildren(...folders.filter(Boolean).map(f => element('option', '', { value: f })));
  // The list comes sorted by folder; a heading goes before the first document of each.
  const rows = folders.flatMap(folder => [...(folder ? [{ folder }] : []), ...documents.filter(d => d.folder === folder)]);
  fillList($('documents'), rows, 'No documents yet', doc => {
    if (!doc.id) return element('li', doc.folder, { className: 'folder' });
    const row = element('li', '');
    const label = element('button', doc.searchable ? doc.name : `${doc.name} (add again)`, {
      type: 'button',
      onclick: guard(async () => {
        const folder = prompt(`Move "${doc.name}" to which folder? Leave empty for none.`, doc.folder);
        if (folder === null) return;
        await api(`/api/agents/${agentId}/documents/${doc.id}/folder`, 'PUT', { folder });
        await loadDocuments();
      }),
      title: doc.searchable ? `${doc.name}, ${doc.chunks} passages. Click to move it.` : 'Indexed with a different embedding model. Add the file again to search it.',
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
      await sendFile(`/api/agents/${agentId}/documents`, file, { 'X-Folder': encodeURIComponent($('folder').value) });
    }
  } finally {
    $('upload').value = '';
    $('upload').disabled = false;
    label.textContent = 'Add files';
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
  checkboxes($('agent-mcp'), 'mcpServers', state.mcpServers.map(s => ({ value: s.id, label: s.name, title: s.endpoint })),
    agent?.mcpServers ?? [], 'Add a server under MCP first.');
  checkboxes($('agent-skills'), 'skills', state.skills.map(s => ({ value: s.id, label: s.name, title: s.description })),
    agent?.skills ?? [], 'Add a skill under Skills first.');
  const models = state.providers.flatMap(p => p.models.map(m => ({ value: JSON.stringify([p.id, m]), label: `${p.name}: ${m}` })));
  form.elements.model.replaceChildren(
    element('option', `Default (${state.info.chatModel})`, { value: '' }),
    ...models.map(m => element('option', m.label, { value: m.value })));
  form.elements.model.value = agent?.providerId ? JSON.stringify([agent.providerId, agent.model]) : '';
  form.elements.temperature.value = agent?.temperature ?? '';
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
    skills: data.getAll('skills'),
    providerId,
    model,
    temperature: data.get('temperature') === '' ? null : Number(data.get('temperature')),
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
  form.elements.password.placeholder = user ? 'Leave empty to keep the current one' : 'At least 10 characters';
  form.querySelector('.error').hidden = true;
}

async function loadUsers() {
  state.users = await api('/api/users');
  fillList($('users'), state.users, 'No users', user => {
    const row = element('li', '');
    const label = [user.name, user.isAdmin && 'administrator', ...user.roles].filter(Boolean).join(', ');
    row.append(element('button', label, { type: 'button', className: user.disabled ? 'disabled' : '', onclick: () => editUser(user) }));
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
  });
  await loadUsers();
  editUser(null);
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

async function loadSkills() {
  state.skills = await api('/api/skills');
  fillList($('skills'), state.skills, 'No skills', skill => {
    const row = element('li', '');
    row.append(element('span', skill.name, { title: skill.description }), removeButton(`Delete skill ${skill.name}`, async () => {
      if (!confirm(`Delete the skill "${skill.name}"? Agents lose it.`)) return;
      await api(`/api/skills/${skill.id}`, 'DELETE');
      await loadSkills();
    }));
    return row;
  });
}

function showGate(needsSetup) {
  $('gate').hidden = false;
  $('gate-text').textContent = needsSetup ? 'Create the administrator account. The password needs at least 10 characters.' : 'Sign in to continue.';
  $('gate-button').textContent = needsSetup ? 'Create account' : 'Sign in';
  const password = $('gate-form').elements.password;
  password.autocomplete = needsSetup ? 'new-password' : 'current-password';
  if (needsSetup) password.minLength = 10;
  $('gate-form').onsubmit = guardForm($('gate-form'), async data => {
    await api(needsSetup ? '/api/setup' : '/api/login', 'POST', { name: data.get('name'), password: data.get('password') });
    location.reload();
  });
}

// ---- Start ----

$('sign-out').onclick = guard(async () => { await api('/api/logout', 'POST'); signedOut(); });
$('open-users').onclick = guard(async () => { await loadUsers(); editUser(null); $('users-dialog').showModal(); });
$('new-user').onclick = () => editUser(null);
$('close-users').onclick = () => $('users-dialog').close();
$('user-form').onsubmit = guardForm($('user-form'), saveUser);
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
$('open-password').onclick = () => { $('password-form').reset(); $('password-form').querySelector('.error').hidden = true; $('password-dialog').showModal(); };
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
$('input').onkeydown = event => {
  if (event.key !== 'Enter' || event.shiftKey || event.isComposing) return; // isComposing: Vietnamese and other IMEs
  event.preventDefault();
  guard(send)();
};
$('agent').onchange = guard(() => selectAgent($('agent').value));
$('new-chat').onclick = guard(() => openChat(null));
$('new-agent').onclick = guard(() => editAgent(null));
$('edit-agent').onclick = guard(() => editAgent(state.agents.find(a => a.id === state.agentId)));
$('agent-form').onsubmit = guardForm($('agent-form'), saveAgent);
$('cancel-agent').onclick = () => $('agent-dialog').close();
$('delete-agent').onclick = guard(deleteAgent);
$('upload').onchange = guard(upload);

guard(async () => {
  const session = await api('/api/session');
  if (!session.user) return showGate(session.needsSetup);
  state.user = session.user;
  $('me').textContent = session.user.name;
  for (const node of document.querySelectorAll('[data-admin]')) node.hidden = !session.user.isAdmin;
  for (const node of document.querySelectorAll('aside, main')) node.hidden = false;
  state.info = await api('/api/info');
  $('model').textContent = `${state.info.provider}: ${state.info.chatModel}`;
  await loadAgents();
})();
