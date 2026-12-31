import { setPanels } from './cards.js';
import { render } from './markdown.js';

// The token sits after the # of the address, which browsers never send to a server or write to its logs.
const token = location.hash.slice(1);
const title = document.getElementById('title');
try {
  const response = await fetch('/api/shared', {
    method: 'POST',
    headers: { 'Content-Type': 'application/json' },
    body: JSON.stringify({ token }),
  });
  const chat = await response.json();
  if (!response.ok) throw new Error(chat.detail);
  title.textContent = chat.title;
  for (const { role, content } of chat.messages) {
    const node = Object.assign(document.createElement('div'), { className: `message ${role}` });
    node.append(...(role === 'assistant' ? render(content) : [content]));
    setPanels(node, false);
    document.getElementById('messages').append(node);
  }
} catch (error) {
  title.textContent = error.message || 'This chat could not be opened.';
}
window.onhashchange = () => location.reload();
