export const sessionChangedEvent = 'skillhold-session-changed';
export function notifySessionChanged() {
  window.dispatchEvent(new Event(sessionChangedEvent));
  if (typeof BroadcastChannel !== 'undefined') {
    const channel = new BroadcastChannel('skillhold-session');
    channel.postMessage('changed');
    channel.close();
  }
}
