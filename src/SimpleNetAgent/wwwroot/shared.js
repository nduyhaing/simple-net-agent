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
  document.getElementById('messages').append(...chat.messages.map(m =>
    Object.assign(document.createElement('div'), { className: `message ${m.role}`, textContent: m.content })));
} catch (error) {
  title.textContent = error.message || 'This chat could not be opened.';
}
window.onhashchange = () => location.reload();
