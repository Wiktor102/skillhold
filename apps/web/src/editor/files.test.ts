import 'fake-indexeddb/auto';
import { beforeEach, describe, expect, it, vi } from 'vitest';
import {
  bytesToBase64,
  decodeText,
  fileBytes,
  readDraft,
  textFile,
  updateText,
  writeDraft,
} from './files';
describe('complete-folder editor preservation', () => {
  beforeEach(async () => {
    await writeDraft('one', null);
    await writeDraft('two', null);
  });
  it('leaves untouched CRLF, BOM and executable bytes identical', () => {
    const file = { ...textFile('script.py', '\ufefffirst\r\nsecond\r\n'), isExecutable: true };
    expect(updateText(file, decodeText(file)!)).toBe(file);
    expect(updateText(file, '\ufefffirst\nchanged\n').isExecutable).toBe(true);
    expect(decodeText(updateText(file, '\ufefffirst\nchanged\n'))).toBe(
      '\ufefffirst\r\nchanged\r\n',
    );
  });
  it('refuses to decode invalid UTF8 and NUL binary assets', () => {
    for (const bytes of [new Uint8Array([255, 254, 128]), new Uint8Array([65, 0, 66])]) {
      const file = {
        relativePath: 'asset.bin',
        contentBase64: bytesToBase64(bytes),
        isExecutable: false,
      };
      expect(decodeText(file)).toBeNull();
      expect(fileBytes(file)).toEqual(bytes);
    }
  });
  it('keeps ASCII PDF and control-byte assets out of the text editor', () => {
    expect(decodeText(textFile('manual.pdf', '%PDF-1.4\nASCII document'))).toBeNull();
    expect(decodeText(textFile('asset.dat', 'header\u0001payload'))).toBeNull();
    expect(decodeText(textFile('drawing.svg', '<svg></svg>'))).toBe('<svg></svg>');
  });
  it('preserves untouched mixed line endings byte for byte', () => {
    const file = textFile('notes.md', '\ufeffone\r\ntwo\nthree\r\n');
    expect(updateText(file, decodeText(file)!)).toBe(file);
  });
  it('retains the stale base and retry identity across a browser refresh', async () => {
    const draft = {
      version: 1 as const,
      baseRevisionId: 'old-revision',
      name: 'skill',
      files: [textFile('SKILL.md', 'unsaved\r\n')],
      operationId: 'retry-operation',
    };
    await writeDraft('one', draft);
    expect(await readDraft('one')).toEqual(draft);
    expect(await readDraft('two')).toBeNull();
    await writeDraft('one', null);
    expect(await readDraft('one')).toBeNull();
  });
  it('keeps a valid 4 MiB asset that exceeds Web Storage quotas', async () => {
    const draft = {
      version: 1 as const,
      baseRevisionId: 'base',
      name: 'large',
      operationId: 'retry',
      files: [
        { relativePath: 'asset.bin', contentBase64: 'AAAA'.repeat(1398102), isExecutable: true },
      ],
    };
    await writeDraft('one', draft);
    expect(await readDraft('one')).toEqual(draft);
  });
  it('orders rapid writes, reads and removal without resurrecting discarded bytes', async () => {
    const draft = {
      version: 1 as const,
      baseRevisionId: 'old',
      name: 'first',
      files: [],
      operationId: 'first',
    };
    const first = writeDraft('one', draft);
    const second = writeDraft('one', { ...draft, name: 'second', operationId: 'second' });
    const read = readDraft('one');
    const remove = writeDraft('one', null);
    await Promise.all([first, second, remove]);
    expect((await read)?.operationId).toBe('second');
    expect(await readDraft('one')).toBeNull();
  });
  it('reports unavailable storage and quota errors instead of silently losing edits', async () => {
    const draft = {
      version: 1 as const,
      baseRevisionId: 'base',
      name: 'draft',
      files: [],
      operationId: 'retry',
    };
    const open = vi.spyOn(indexedDB, 'open').mockImplementation(() => {
      throw new Error('unavailable');
    });
    await expect(readDraft('one')).rejects.toThrow('unavailable');
    await expect(writeDraft('one', draft)).rejects.toThrow('unavailable');
    open.mockRestore();
    const put = vi.spyOn(IDBObjectStore.prototype, 'put').mockImplementation(() => {
      throw new DOMException('full', 'QuotaExceededError');
    });
    await expect(writeDraft('one', draft)).rejects.toThrow('full');
    put.mockRestore();
  });
  it('migrates an existing session draft without changing bytes or retry identity', async () => {
    const draft = {
      version: 1 as const,
      baseRevisionId: 'old',
      name: 'legacy',
      files: [textFile('SKILL.md', 'retained')],
      operationId: 'retry',
    };
    sessionStorage.setItem('skillhold-draft:one', JSON.stringify(draft));
    expect(await readDraft('one')).toEqual(draft);
    expect(sessionStorage.getItem('skillhold-draft:one')).toBeNull();
    expect(await readDraft('one')).toEqual(draft);
  });
  it('isolates drafts between tabs', async () => {
    const tab = sessionStorage.getItem('skillhold-draft-tab')!;
    const draft = {
      version: 1 as const,
      baseRevisionId: 'old',
      name: 'tab one',
      files: [],
      operationId: 'retry',
    };
    await writeDraft('one', draft);
    sessionStorage.setItem('skillhold-draft-tab', 'another-tab');
    expect(await readDraft('one')).toBeNull();
    await writeDraft('one', null);
    sessionStorage.setItem('skillhold-draft-tab', tab);
    expect(await readDraft('one')).toEqual(draft);
  });
  it('reports failed removal and keeps the previous draft recoverable', async () => {
    const draft = {
      version: 1 as const,
      baseRevisionId: 'base',
      name: 'retained',
      files: [],
      operationId: 'retry',
    };
    await writeDraft('one', draft);
    const remove = vi.spyOn(IDBObjectStore.prototype, 'delete').mockImplementation(() => {
      throw new Error('unavailable');
    });
    await expect(writeDraft('one', null)).rejects.toThrow('unavailable');
    remove.mockRestore();
    expect(await readDraft('one')).toEqual(draft);
  });
});
