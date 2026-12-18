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

// A script error in a page is written to the host's log (prostir.log), so a blank or stuck
// desktop can be explained afterwards. At most 20 a page, each cut to 2000 characters.
let errorsSent = 0;
function reportError(text) {
  if (!host || errorsSent++ >= 20) return;
  try { host.postMessage({ type: 'pageError', page: location.pathname.split('/').pop(), text: String(text).slice(0, 2000) }); } catch { /* nothing to do */ }
}
window.addEventListener('error', (e) => reportError(e.error?.stack || `${e.message} @ ${e.filename}:${e.lineno}:${e.colno}`));
window.addEventListener('unhandledrejection', (e) => reportError(e.reason?.stack || e.reason));

/** For tests and browser previews: deliver a message as if the host had sent it. */
export function receive(message) {
  handlers.get(message?.type)?.(message);
}
