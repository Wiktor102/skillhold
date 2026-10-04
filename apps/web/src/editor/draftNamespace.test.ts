import { expect, it, vi } from 'vitest';
import { createDraftNamespace } from './draftNamespace';

function tabStorage(identity: string | null = null): Storage {
  const entries = new Map<string, string>(identity ? [['skillhold-draft-tab', identity]] : []);
  return {
    get length() {
      return entries.size;
    },
    clear: () => entries.clear(),
    getItem: (key) => entries.get(key) ?? null,
    key: (index) => [...entries.keys()][index] ?? null,
    removeItem: (key) => {
      entries.delete(key);
    },
    setItem: (key, value) => {
      entries.set(key, value);
    },
  };
}
it('separates copied tab namespaces while retaining the original namespace after reload', async () => {
  const storage = tabStorage();
  const original = createDraftNamespace(() => storage);
  const first = await original.get();
  const copiedStorage = tabStorage(first);
  const copied = createDraftNamespace(() => copiedStorage);
  try {
    expect(await copied.get()).not.toBe(first);
    expect(await original.get()).toBe(first);
    original.close();
    const reloaded = createDraftNamespace(() => storage);
    try {
      expect(await reloaded.get()).toBe(first);
    } finally {
      reloaded.close();
    }
  } finally {
    original.close();
    copied.close();
  }
});
it('reports unavailable tab identity storage', async () => {
  const storage = tabStorage();
  storage.setItem = () => {
    throw new Error('session storage unavailable');
  };
  const tab = createDraftNamespace(() => storage);
  try {
    await expect(tab.get()).rejects.toThrow('session storage unavailable');
  } finally {
    tab.close();
  }
});

it('uses exclusive Web Locks when available, including while a sibling tab cannot process messages', async () => {
  const held = new Set<string>();
  const locks = {
    request: async (
      name: string,
      _options: unknown,
      callback: (lock: unknown) => Promise<void>,
    ) => {
      if (held.has(name)) return callback(null);
      held.add(name);
      try {
        await callback({ name });
      } finally {
        held.delete(name);
      }
    },
  };
  vi.stubGlobal('navigator', { locks });
  vi.stubGlobal('BroadcastChannel', undefined);
  const storage = tabStorage();
  const original = createDraftNamespace(() => storage);
  const copiedStorage = tabStorage();
  const copied = createDraftNamespace(() => copiedStorage);
  try {
    const first = await original.get();
    copiedStorage.setItem('skillhold-draft-tab', first);
    expect(await copied.get()).not.toBe(first);
    storage.setItem('skillhold-draft-tab', 'changed-tab-token');
    expect(await original.get()).toBe('changed-tab-token');
    await new Promise((resolve) => setTimeout(resolve, 0));
    expect(held.has(`skillhold-draft-tab:${first}`)).toBe(false);
    original.close();
    storage.setItem('skillhold-draft-tab', first);
    await new Promise((resolve) => setTimeout(resolve, 0));
    const reloaded = createDraftNamespace(() => storage);
    try {
      expect(await reloaded.get()).toBe(first);
    } finally {
      reloaded.close();
    }
  } finally {
    original.close();
    copied.close();
    vi.unstubAllGlobals();
  }
});

it('retains one original namespace when two copied tabs begin probing simultaneously', async () => {
  const retained = 'retained-draft-namespace';
  const first = createDraftNamespace(() => tabOne);
  const second = createDraftNamespace(() => tabTwo);
  const tabOne = tabStorage(retained);
  const tabTwo = tabStorage(retained);
  try {
    const identities = await Promise.all([first.get(), second.get()]);
    expect(new Set(identities).size).toBe(2);
    expect(identities.filter((identity) => identity === retained)).toHaveLength(1);
  } finally {
    first.close();
    second.close();
  }
});
