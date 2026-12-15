// Messages between the page and the native host (DesktopWindow.cs).
// Outside WebView2 (e.g. opened in a normal browser for layout work) messages are logged.

const host = window.chrome?.webview;
const handlers = new Map();

export function send(type, payload = {}) {
  const message = { type, ...payload };
  if (host) host.postMessage(message);
  else console.debug('→ host', message);
}

export function on(type, handler) {
  handlers.set(type, handler);
}

host?.addEventListener('message', (event) => {
  const message = event.data;
  handlers.get(message?.type)?.(message);
});

/** For tests and browser previews: deliver a message as if the host had sent it. */
export function receive(message) {
  handlers.get(message?.type)?.(message);
}
