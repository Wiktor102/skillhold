import { lazy, Suspense, useEffect, useState } from 'react';
import type { LibraryFileInput } from '../api/library';
import { bytesToBase64, decodeText, fileBytes, textFile, updateText } from '../editor/files';
import styles from './SkillFilesEditor.module.css';
const CodeEditor = lazy(() => import('../editor/CodeEditor'));
const MarkdownPreview = lazy(() => import('./MarkdownPreview'));
export interface SkillFilesEditorProps {
  files: LibraryFileInput[];
  onChange: (files: LibraryFileInput[]) => void;
  readOnly?: boolean;
  onSave?: () => void;
  saving?: boolean;
}
export function SkillFilesEditor({
  files,
  onChange,
  readOnly = false,
  onSave,
  saving = false,
}: SkillFilesEditorProps) {
  const [selected, setSelected] = useState('SKILL.md');
  const [preview, setPreview] = useState(false);
  const [path, setPath] = useState('');
  const [error, setError] = useState('');
  const file = files.find((item) => item.relativePath === selected) ?? files[0];
  const text = file ? decodeText(file) : null;
  useEffect(() => {
    function save(event: KeyboardEvent) {
      if (
        !event.defaultPrevented &&
        (event.ctrlKey || event.metaKey) &&
        event.key.toLowerCase() === 's'
      ) {
        event.preventDefault();
        if (!readOnly && !saving) onSave?.();
      }
    }
    window.addEventListener('keydown', save);
    return () => window.removeEventListener('keydown', save);
  }, [onSave, readOnly, saving]);
  function add(next: LibraryFileInput) {
    if (
      !next.relativePath ||
      files.some((item) => item.relativePath.toLowerCase() === next.relativePath.toLowerCase())
    ) {
      setError('Choose a new file path.');
      return;
    }
    onChange([...files, next]);
    setSelected(next.relativePath);
    setPath('');
    setError('');
  }
  function download() {
    if (!file) return;
    const url = URL.createObjectURL(new Blob([new Uint8Array(fileBytes(file)).buffer]));
    const anchor = document.createElement('a');
    anchor.href = url;
    anchor.download = file.relativePath.split('/').at(-1) ?? 'file';
    anchor.click();
    URL.revokeObjectURL(url);
  }
  const extension = file?.relativePath.split('.').at(-1)?.toLowerCase();
  return (
    <section className={styles.editor} aria-label="Skill files">
      <aside className={styles.files}>
        <label>
          File
          <select
            value={file?.relativePath ?? ''}
            onChange={(event) => setSelected(event.target.value)}
          >
            {files.map((item) => (
              <option key={item.relativePath}>{item.relativePath}</option>
            ))}
          </select>
        </label>
        <ul>
          {files.map((item) => (
            <li key={item.relativePath}>
              <button
                type="button"
                aria-pressed={file === item}
                onClick={() => setSelected(item.relativePath)}
              >
                {item.relativePath}
              </button>
            </li>
          ))}
        </ul>
        {!readOnly && (
          <>
            <form
              onSubmit={(event) => {
                event.preventDefault();
                add(textFile(path.trim(), ''));
              }}
            >
              <label>
                New file path
                <input
                  value={path}
                  onChange={(event) => setPath(event.target.value)}
                  placeholder="references/notes.md"
                />
              </label>
              <button disabled={!path.trim()}>Add text file</button>
            </form>
            {file && file.relativePath !== 'SKILL.md' && (
              <form
                key={file.relativePath}
                onSubmit={(event) => {
                  event.preventDefault();
                  const nextPath = String(
                    new FormData(event.currentTarget).get('path') ?? '',
                  ).trim();
                  if (
                    !nextPath ||
                    files.some(
                      (item) =>
                        item !== file && item.relativePath.toLowerCase() === nextPath.toLowerCase(),
                    )
                  ) {
                    setError('Choose a new file path.');
                    return;
                  }
                  onChange(
                    files.map((item) =>
                      item === file ? { ...item, relativePath: nextPath } : item,
                    ),
                  );
                  setSelected(nextPath);
                  setError('');
                }}
              >
                <label>
                  File path
                  <input name="path" required defaultValue={file.relativePath} />
                </label>
                <button>Rename file</button>
              </form>
            )}
            <label className={styles.upload}>
              Upload files
              <input
                type="file"
                multiple
                onChange={async (event) => {
                  const uploaded = Array.from(event.target.files ?? []);
                  const inputs = await Promise.all(
                    uploaded.map(async (item) => ({
                      relativePath: item.name,
                      contentBase64: bytesToBase64(new Uint8Array(await item.arrayBuffer())),
                      isExecutable: false,
                    })),
                  );
                  if (
                    inputs.some((item) =>
                      files.some(
                        (existing) =>
                          existing.relativePath.toLowerCase() === item.relativePath.toLowerCase(),
                      ),
                    )
                  ) {
                    setError('A file with that name already exists.');
                    return;
                  }
                  onChange([...files, ...inputs]);
                  if (inputs[0]) setSelected(inputs[0].relativePath);
                }}
              />
            </label>
          </>
        )}
        {error && <p role="alert">{error}</p>}
      </aside>
      <div className={styles.content}>
        {file ? (
          <>
            <div className={styles.toolbar}>
              <strong>{file.relativePath}</strong>
              <button type="button" onClick={download}>
                Download
              </button>
              {extension === 'md' && text !== null && (
                <button type="button" aria-pressed={preview} onClick={() => setPreview(!preview)}>
                  Preview
                </button>
              )}
              {!readOnly && (
                <>
                  <label>
                    <input
                      type="checkbox"
                      checked={file.isExecutable}
                      onChange={(event) =>
                        onChange(
                          files.map((item) =>
                            item === file ? { ...item, isExecutable: event.target.checked } : item,
                          ),
                        )
                      }
                    />
                    Executable
                  </label>
                  <button
                    type="button"
                    disabled={file.relativePath === 'SKILL.md'}
                    onClick={() => onChange(files.filter((item) => item !== file))}
                  >
                    Remove file
                  </button>
                </>
              )}
            </div>
            {text === null ? (
              <p className={styles.binary}>
                Binary file, {fileBytes(file).length} bytes. Download to inspect it.
              </p>
            ) : (
              <Suspense fallback={<p>Loading editor…</p>}>
                {preview && extension === 'md' ? (
                  <MarkdownPreview text={text} />
                ) : (
                  <CodeEditor
                    key={file.relativePath}
                    value={text}
                    readOnly={readOnly}
                    extension={extension}
                    onSave={() => {
                      if (!readOnly && !saving) onSave?.();
                    }}
                    onChange={(value) =>
                      onChange(
                        files.map((item) => (item === file ? updateText(item, value) : item)),
                      )
                    }
                    label={`Edit ${file.relativePath}`}
                  />
                )}
              </Suspense>
            )}
          </>
        ) : (
          <p>No files.</p>
        )}
      </div>
    </section>
  );
}
