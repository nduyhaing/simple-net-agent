// Runs before the page is drawn, so that it never flashes in the wrong colors. That is why it is no module.
// The choice belongs to the browser, not to the account: it also counts for guests, shared chats and the sign-in page.
const look = {
  read: name => { try { return localStorage.getItem(name) ?? ''; } catch { return ''; } }, // Browsers can forbid storage.
  save(name, value) {
    try { value ? localStorage.setItem(name, value) : localStorage.removeItem(name); } catch { /* It lasts until the page closes. */ }
    document.documentElement.dataset[name] = value;
  },
  apply() { for (const name of ['theme', 'accent']) document.documentElement.dataset[name] = look.read(name); },
};
look.apply();
addEventListener('storage', look.apply); // Another tab changed it.
