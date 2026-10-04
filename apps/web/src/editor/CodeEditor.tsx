import CodeMirror from '@uiw/react-codemirror';
import { markdown } from '@codemirror/lang-markdown';
import { json } from '@codemirror/lang-json';
import { javascript } from '@codemirror/lang-javascript';
import { python } from '@codemirror/lang-python';
import { EditorView, keymap } from '@codemirror/view';

const studioTheme = EditorView.theme(
  {
    '&': {
      backgroundColor: 'var(--card)',
      color: 'var(--ink)',
      borderRadius: '0 0 14px 14px',
      fontFamily: "'IBM Plex Mono', ui-monospace, monospace",
      fontSize: '0.85rem',
    },
    '.cm-content': { caretColor: 'var(--brand)' },
    '.cm-gutters': {
      backgroundColor: 'var(--paper-deep)',
      color: 'var(--ink-faint)',
      borderRight: '1px solid var(--line)',
    },
    '.cm-activeLineGutter': { backgroundColor: 'var(--paper-deep)' },
    '.cm-activeLine': { backgroundColor: 'color-mix(in srgb, var(--sun) 18%, transparent)' },
    '.cm-selectionBackground, ::selection': {
      backgroundColor: 'color-mix(in srgb, var(--sun) 45%, transparent)',
    },
    '.cm-cursor': { borderLeftColor: 'var(--brand)' },
  },
  { dark: false },
);

export default function CodeEditor({
  value,
  readOnly,
  extension,
  onSave,
  onChange,
  label,
}: {
  value: string;
  readOnly: boolean;
  extension?: string;
  onSave: () => void;
  onChange: (value: string) => void;
  label: string;
}) {
  const language =
    extension === 'md'
      ? markdown()
      : extension === 'json'
        ? json()
        : ['js', 'jsx', 'ts', 'tsx'].includes(extension ?? '')
          ? javascript({
              typescript: extension === 'ts' || extension === 'tsx',
              jsx: extension === 'jsx' || extension === 'tsx',
            })
          : extension === 'py'
            ? python()
            : [];
  return (
    <CodeMirror
      value={value}
      theme="light"
      readOnly={readOnly}
      editable={!readOnly}
      height="420px"
      extensions={[
        language,
        studioTheme,
        EditorView.lineWrapping,
        EditorView.contentAttributes.of({ 'aria-label': label }),
        keymap.of([
          {
            key: 'Mod-s',
            run: () => {
              onSave();
              return true;
            },
          },
        ]),
      ].flat()}
      onChange={onChange}
      aria-label={label}
    />
  );
}
