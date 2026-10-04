import { newOperationId } from '../api/operationId';

// Only tab identifiers travel over this channel. File contents stay in IndexedDB.
export function createDraftNamespace(storage: () => Storage = () => sessionStorage) {
  let namespace: string | null = null;
  let pending: Promise<string> | null = null;
  let channel: BroadcastChannel | null = null;
  let established = false;
  let releaseLock: (() => void) | null = null;
  const owner = newOperationId();
  function close() {
    releaseLock?.();
    releaseLock = null;
    channel?.close();
    channel = null;
    namespace = null;
    established = false;
    pending = null;
  }
  async function get(): Promise<string> {
    const stored = storage().getItem('skillhold-draft-tab');
    if ((channel || releaseLock) && namespace && stored === namespace) return namespace;
    if (pending) return pending;
    if (namespace && stored !== namespace) close();
    const locks = navigator.locks;
    if (locks) {
      pending = (async () => {
        let candidate = stored ?? newOperationId();
        function claim(identity: string): Promise<boolean> {
          return new Promise((resolve, reject) => {
            void locks
              .request(`skillhold-draft-tab:${identity}`, { ifAvailable: true }, async (lock) => {
                if (!lock) {
                  resolve(false);
                  return;
                }
                const held = new Promise<void>((release) => {
                  releaseLock = release;
                });
                resolve(true);
                await held;
              })
              .catch(reject);
          });
        }
        try {
          while (!(await claim(candidate))) candidate = newOperationId();
          namespace = candidate;
          storage().setItem('skillhold-draft-tab', candidate);
          established = true;
          return candidate;
        } catch (error) {
          close();
          throw error;
        }
      })();
      try {
        return await pending;
      } finally {
        pending = null;
      }
    }
    pending = new Promise<string>((resolve, reject) => {
      try {
        const candidate = stored ?? newOperationId();
        channel?.close();
        channel = new BroadcastChannel('skillhold-draft-tab-owners');
        let claimed = false;
        channel.onmessage = (event: MessageEvent<unknown>) => {
          const message = event.data as {
            kind?: string;
            namespace?: string;
            owner?: string;
            established?: boolean;
          };
          if (!message || message.owner === owner) return;
          if (message.kind === 'probe' && message.namespace === namespace) {
            if (established || (typeof message.owner === 'string' && owner < message.owner)) {
              channel?.postMessage({ kind: 'claimed', namespace, owner, established });
            } else if (typeof message.owner === 'string' && message.owner < owner) {
              claimed = true;
            }
          }
          if (
            message.kind === 'claimed' &&
            message.namespace === candidate &&
            (message.established || (typeof message.owner === 'string' && message.owner < owner))
          )
            claimed = true;
        };
        // Established owners retain their identity. Concurrent probes use owner IDs to select one owner.
        namespace = candidate;
        channel.postMessage({ kind: 'probe', namespace: candidate, owner });
        // In contexts without Web Locks, a suspended tab may miss this bounded discovery window.
        const ownershipChannel = channel;
        setTimeout(() => {
          try {
            if (channel !== ownershipChannel)
              throw new Error('Draft tab ownership was interrupted.');
            namespace = claimed ? newOperationId() : candidate;
            storage().setItem('skillhold-draft-tab', namespace);
            established = true;
            resolve(namespace);
          } catch (error) {
            close();
            reject(error);
          }
        }, 50);
      } catch (error) {
        close();
        reject(error);
      }
    });
    try {
      return await pending;
    } finally {
      pending = null;
    }
  }
  return { get, close };
}
