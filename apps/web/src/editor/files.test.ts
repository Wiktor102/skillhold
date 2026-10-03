import { beforeEach, describe, expect, it } from 'vitest';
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
  beforeEach(() => sessionStorage.clear());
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
  it('retains the stale base and retry identity across a browser refresh', () => {
    const draft = {
      version: 1 as const,
      baseRevisionId: 'old-revision',
      name: 'skill',
      files: [textFile('SKILL.md', 'unsaved\r\n')],
      operationId: 'retry-operation',
    };
    writeDraft('one', draft);
    expect(readDraft('one')).toEqual(draft);
    expect(readDraft('two')).toBeNull();
    writeDraft('one', null);
    expect(readDraft('one')).toBeNull();
  });
  it('ignores corrupted or older browser drafts', () => {
    sessionStorage.setItem('skillhold-draft:one', '{"version":1,"files":[]}');
    expect(readDraft('one')).toBeNull();
  });
});
