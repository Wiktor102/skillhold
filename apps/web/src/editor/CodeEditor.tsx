import CodeMirror from "@uiw/react-codemirror";
import { useMemo } from "react";
import { markdown } from "@codemirror/lang-markdown";
import { json } from "@codemirror/lang-json";
import { javascript } from "@codemirror/lang-javascript";
import { python } from "@codemirror/lang-python";
import { defaultHighlightStyle, HighlightStyle, syntaxHighlighting } from "@codemirror/language";
import { EditorView } from "@codemirror/view";
import { frontmatterSyntax, skillFrontmatter } from "./skillFrontmatter";

const studioTheme = EditorView.theme(
	{
		"&": {
			backgroundColor: "var(--card)",
			color: "var(--ink)",
			borderRadius: "0 0 14px 14px",
			fontFamily: "'IBM Plex Mono', ui-monospace, monospace",
			fontSize: "0.85rem"
		},
		".cm-content": { caretColor: "var(--brand)" },
		".cm-gutters": {
			backgroundColor: "var(--paper-deep)",
			color: "var(--ink-faint)",
			borderRight: "1px solid var(--line)"
		},
		".cm-activeLineGutter": { backgroundColor: "var(--paper-deep)" },
		".cm-activeLine": { backgroundColor: "color-mix(in srgb, var(--sun) 8%, transparent)" },
		"&.cm-focused > .cm-scroller > .cm-selectionLayer .cm-selectionBackground, .cm-selectionBackground, .cm-content ::selection":
			{
				backgroundColor: "color-mix(in srgb, var(--sun) 12%, transparent)"
			},
		// The selection layer supplies the fill. Override the page's native
		// selection foreground without painting another fill over that layer.
		".cm-content ::selection": { color: "var(--ink)", backgroundColor: "transparent" },
		".cm-cursor": { borderLeftColor: "var(--brand)" }
	},
	{ dark: false }
);

// Preserve CodeMirror's syntax emphasis while using the Studio palette in both
// modes. The fallback highlight colors assume a light canvas.
// Headings, the only bold and underlined style, stay bold without the line.
const studioHighlighting = syntaxHighlighting(
	HighlightStyle.define(
		defaultHighlightStyle.specs.map(spec => ({
			...spec,
			...(spec.fontWeight ? { textDecoration: undefined } : {}),
			...(spec.color
				? { color: ["#164", "#a11", "#085", "#167"].includes(spec.color) ? "var(--pine)" : "var(--ink-soft)" }
				: {})
		}))
	)
);

export default function CodeEditor({
	value,
	readOnly,
	extension,
	onChange,
	label,
	inlineFrontmatter = false
}: {
	value: string;
	readOnly: boolean;
	extension?: string;
	onChange: (value: string) => void;
	label: string;
	inlineFrontmatter?: boolean;
}) {
	const extensions = useMemo(() => {
		const language =
			extension === "md"
				? markdown({ extensions: inlineFrontmatter ? frontmatterSyntax : [] })
				: extension === "json"
					? json()
					: ["js", "jsx", "ts", "tsx"].includes(extension ?? "")
						? javascript({
								typescript: extension === "ts" || extension === "tsx",
								jsx: extension === "jsx" || extension === "tsx"
							})
						: extension === "py"
							? python()
							: [];
		return [
			language,
			studioHighlighting,
			EditorView.lineWrapping,
			EditorView.contentAttributes.of({ "aria-label": label }),
			...(inlineFrontmatter ? [skillFrontmatter({ readOnly })] : [])
		].flat();
	}, [extension, label, inlineFrontmatter, readOnly]);
	return (
		<CodeMirror
			value={value}
			theme={studioTheme}
			readOnly={readOnly}
			editable={!readOnly}
			height="100%"
			extensions={extensions}
			onChange={onChange}
			aria-label={label}
		/>
	);
}
