import CodeMirror from '@uiw/react-codemirror';
import { markdown } from '@codemirror/lang-markdown';
import { json } from '@codemirror/lang-json';
import { javascript } from '@codemirror/lang-javascript';
import { python } from '@codemirror/lang-python';
import { EditorView, keymap } from '@codemirror/view';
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
      theme="dark"
      readOnly={readOnly}
      editable={!readOnly}
      height="420px"
      extensions={[
        language,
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
