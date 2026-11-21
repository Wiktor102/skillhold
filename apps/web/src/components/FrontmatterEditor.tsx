import { useEffect, useId, useMemo, useRef, useState, type Ref } from "react";
import {
	FRONTMATTER_SUGGESTIONS,
	insertFrontmatterTemplate,
	isValidFrontmatterKey,
	parseFrontmatterItems,
	serializeFrontmatterItems,
	spliceFrontmatterBlock,
	splitFrontmatter,
	type FrontmatterChild,
	type FrontmatterItem
} from "../editor/frontmatter";
import styles from "./FrontmatterEditor.module.css";

interface FrontmatterEditorProps {
	/** Complete SKILL.md text. */
	text: string;
	onChange: (next: string) => void;
	readOnly?: boolean;
}

function itemKey(item: FrontmatterItem, index: number): string {
	if (item.kind === "field") return `field:${item.key}:${index}`;
	if (item.kind === "group") return `group:${item.key}:${index}`;
	return `raw:${index}`;
}

function autoGrow(element: HTMLTextAreaElement | null) {
	if (!element) return;
	element.style.height = "auto";
	element.style.height = `${element.scrollHeight}px`;
}

export function FrontmatterEditor({ text, onChange, readOnly = false }: FrontmatterEditorProps) {
	const split = useMemo(() => splitFrontmatter(text), [text]);
	const items = useMemo(() => (split.hasBlock ? parseFrontmatterItems(split.blockLines) : []), [split]);
	const [rawOpen, setRawOpen] = useState(false);
	const [pickerOpen, setPickerOpen] = useState(false);
	const [draft, setDraft] = useState("");
	const [focusRequest, setFocusRequest] = useState<string | null>(null);
	const pickerRoot = useRef<HTMLDivElement>(null);
	const pickerTrigger = useRef<HTMLButtonElement>(null);
	const addId = useId();
	const valueRefs = useRef(new Map<string, HTMLElement>());

	// Focus follows an explicit insert-or-reveal request only. Depending on the
	// file text here would steal focus back from the body editor on every keystroke.
	useEffect(() => {
		if (focusRequest) valueRefs.current.get(focusRequest)?.focus();
	}, [focusRequest]);

	useEffect(() => {
		if (!pickerOpen) return;
		function outside(event: PointerEvent) {
			if (!pickerRoot.current?.contains(event.target as Node)) setPickerOpen(false);
		}
		function escape(event: KeyboardEvent) {
			if (event.key === "Escape") {
				event.preventDefault();
				setPickerOpen(false);
				pickerTrigger.current?.focus();
			}
		}
		document.addEventListener("pointerdown", outside);
		document.addEventListener("keydown", escape);
		return () => {
			document.removeEventListener("pointerdown", outside);
			document.removeEventListener("keydown", escape);
		};
	}, [pickerOpen]);

	if (!split.hasBlock) {
		if (readOnly) return null;
		return (
			<div className={styles.panel}>
				<button type="button" className={styles.addBlock} onClick={() => onChange(insertFrontmatterTemplate(text))}>
					Add name and description
				</button>
				<p className={styles.hint}>Inserts a four-line details block above the Markdown body.</p>
			</div>
		);
	}

	function commit(next: FrontmatterItem[]) {
		onChange(spliceFrontmatterBlock(split, serializeFrontmatterItems(next)));
	}

	function updateField(index: number, value: string) {
		commit(
			items.map((item, current) =>
				current === index && item.kind === "field" ? { ...item, value, edited: true } : item
			)
		);
	}

	function updateChild(index: number, childIndex: number, value: string) {
		commit(
			items.map((item, current) => {
				if (current !== index || item.kind !== "group") return item;
				return {
					...item,
					children: item.children.map((child, currentChild) =>
						currentChild === childIndex ? { ...child, value, edited: true } : child
					)
				};
			})
		);
	}

	function presentKeys(): Set<string> {
		const keys = new Set<string>();
		for (const item of items) {
			if (item.kind === "field" || item.kind === "group") keys.add(item.key.toLowerCase());
		}
		return keys;
	}

	function focusField(key: string, child?: string) {
		setFocusRequest(child ? `${key}.${child}` : key);
	}

	function registerRef(path: string) {
		return (element: HTMLElement | null) => {
			if (element) valueRefs.current.set(path, element);
			else valueRefs.current.delete(path);
		};
	}

	function insertTopLevel(key: string) {
		const lines = [...split.blockLines];
		let at = lines.length;
		while (at > 0 && lines[at - 1].trim() === "") at--;
		lines.splice(at, 0, `${key}:`);
		onChange(spliceFrontmatterBlock(split, lines));
		focusField(key);
	}

	function insertNested(groupKey: string, childKey: string) {
		const groupIndex = items.findIndex(item => item.kind === "group" && item.key === groupKey);
		if (groupIndex < 0) {
			const lines = [...split.blockLines];
			let at = lines.length;
			while (at > 0 && lines[at - 1].trim() === "") at--;
			lines.splice(at, 0, `${groupKey}:`, `  ${childKey}:`);
			onChange(spliceFrontmatterBlock(split, lines));
			focusField(groupKey, childKey);
			return;
		}
		commit(
			items.map((item, current) => {
				if (current !== groupIndex || item.kind !== "group") return item;
				const child: FrontmatterChild = { key: childKey, value: "", rawLine: `  ${childKey}:`, edited: true };
				return { ...item, children: [...item.children, child] };
			})
		);
		focusField(groupKey, childKey);
	}

	function insertSuggestion(insertLines: string[], key: string) {
		const lines = [...split.blockLines];
		let at = lines.length;
		while (at > 0 && lines[at - 1].trim() === "") at--;
		lines.splice(at, 0, ...insertLines);
		onChange(spliceFrontmatterBlock(split, lines));
		if (key === "metadata") focusField("metadata", "author");
		else focusField(key);
	}

	function submitDraft() {
		const trimmed = draft.trim();
		if (trimmed === "") return;
		const dot = trimmed.indexOf(".");
		if (dot > 0) {
			const head = trimmed.slice(0, dot);
			const tail = trimmed.slice(dot + 1);
			if (isValidFrontmatterKey(head) && isValidFrontmatterKey(tail)) {
				const group = items.find(item => item.kind === "group" && item.key.toLowerCase() === head.toLowerCase());
				if (group && group.kind === "group") {
					const child = group.children.find(entry => entry.key.toLowerCase() === tail.toLowerCase());
					setDraft("");
					setPickerOpen(false);
					if (child) focusField(group.key, child.key);
					else insertNested(group.key, tail);
					return;
				}
				setDraft("");
				setPickerOpen(false);
				insertNested(head, tail);
				return;
			}
		}
		// Prefer the top matching suggestion so a prefix inserts the known field.
		const top = FRONTMATTER_SUGGESTIONS.find(
			suggestion =>
				suggestion.key.toLowerCase().startsWith(trimmed.toLowerCase()) ||
				suggestion.label.toLowerCase().startsWith(trimmed.toLowerCase())
		);
		if (top) {
			const existingTop = items.find(
				item => (item.kind === "field" || item.kind === "group") && item.key.toLowerCase() === top.key.toLowerCase()
			);
			setDraft("");
			setPickerOpen(false);
			if (existingTop && (existingTop.kind === "field" || existingTop.kind === "group")) focusField(existingTop.key);
			else insertSuggestion(top.insertLines, top.key);
			return;
		}
		if (!isValidFrontmatterKey(trimmed)) return;
		const existing = items.find(
			item => (item.kind === "field" || item.kind === "group") && item.key.toLowerCase() === trimmed.toLowerCase()
		);
		setDraft("");
		setPickerOpen(false);
		if (existing && (existing.kind === "field" || existing.kind === "group")) focusField(existing.key);
		else insertTopLevel(trimmed);
	}

	const query = draft.trim().toLowerCase();
	const matches = FRONTMATTER_SUGGESTIONS.filter(
		suggestion => suggestion.key.toLowerCase().startsWith(query) || suggestion.label.toLowerCase().startsWith(query)
	).slice(0, 6);
	const present = presentKeys();
	const rawText = split.blockLines.join("\n");

	return (
		<div className={styles.panel} aria-label="Skill details">
			<div className={styles.delimiter} aria-hidden="true">
				---
			</div>
			{rawOpen && !readOnly ? (
				<textarea
					className={styles.rawInput}
					aria-label="Frontmatter raw YAML"
					rows={Math.max(4, split.blockLines.length + 1)}
					value={rawText}
					onChange={event => onChange(spliceFrontmatterBlock(split, event.target.value.split("\n")))}
				/>
			) : (
				<div className={styles.rows}>
					{items.map((item, index) => {
						if (item.kind === "raw") {
							return (
								<div key={itemKey(item, index)} className={styles.verbatim}>
									{item.lines.join("\n")}
								</div>
							);
						}
						if (item.kind === "group") {
							return (
								<div key={itemKey(item, index)} className={styles.group}>
									<span className={styles.key}>{item.key}:</span>
									{item.children.map((child, childIndex) =>
										readOnly ? (
											<div key={child.key} className={styles.row}>
												<span className={styles.key}>{child.key}:</span>
												<span className={styles.static}>
													{child.value === "" ? "—" : child.value}
												</span>
											</div>
										) : (
											<label key={child.key} className={`${styles.row} ${styles.nested}`}>
												<span className={styles.key}>{child.key}:</span>
												<input
													ref={registerRef(`${item.key}.${child.key}`) as Ref<HTMLInputElement>}
													className={styles.value}
													aria-label={`Frontmatter ${item.key}.${child.key}`}
													value={child.value}
													onChange={event => updateChild(index, childIndex, event.target.value)}
												/>
											</label>
										)
									)}
								</div>
							);
						}
						if (readOnly) {
							return (
								<div key={itemKey(item, index)} className={styles.row}>
									<span className={styles.key}>{item.key}:</span>
									<span className={styles.static}>{item.value === "" ? "—" : item.value}</span>
								</div>
							);
						}
						const multiline = item.key.toLowerCase() === "description";
						return (
							<label key={itemKey(item, index)} className={styles.row}>
								<span className={styles.key}>{item.key}:</span>
								{multiline ? (
									<textarea
										ref={registerRef(item.key) as Ref<HTMLTextAreaElement>}
										className={styles.value}
										aria-label={`Frontmatter ${item.key}`}
										rows={1}
										value={item.value}
										onChange={event => {
											updateField(index, event.target.value);
											autoGrow(event.target);
										}}
										onFocus={event => autoGrow(event.target)}
									/>
								) : (
									<input
										ref={registerRef(item.key) as Ref<HTMLInputElement>}
										className={styles.value}
										aria-label={`Frontmatter ${item.key}`}
										value={item.value}
										onChange={event => updateField(index, event.target.value)}
									/>
								)}
							</label>
						);
					})}
					{!readOnly && (
						<div className={styles.addRow}>
							<input
								className={styles.addInput}
								aria-label="Add a field by name"
								placeholder="Type a field name and press Enter"
								value={draft}
								onChange={event => setDraft(event.target.value)}
								onKeyDown={event => {
									if (event.key === "Enter") {
										event.preventDefault();
										submitDraft();
									} else if (event.key === "ArrowDown" && matches.length > 0) {
										event.preventDefault();
										document.getElementById(`${addId}-option-0`)?.focus();
									}
								}}
							/>
							<div ref={pickerRoot} className={styles.picker}>
								<button
									ref={pickerTrigger}
									type="button"
									className={styles.pickerTrigger}
									aria-label="Choose a field"
									aria-expanded={pickerOpen}
									onClick={() => setPickerOpen(value => !value)}
								>
									+
								</button>
								{pickerOpen && (
									<ul className={styles.pickerMenu} role="listbox" aria-label="Field suggestions">
										{FRONTMATTER_SUGGESTIONS.map(suggestion => {
											const added =
												present.has(suggestion.key.toLowerCase()) && suggestion.key !== "metadata";
											return (
												<li key={suggestion.key} role="option" aria-selected="false">
													<button
														type="button"
														onClick={() => {
															setPickerOpen(false);
															const existing = items.find(
																item =>
																	(item.kind === "field" || item.kind === "group") &&
																	item.key.toLowerCase() === suggestion.key.toLowerCase()
															);
															if (
																existing &&
																(existing.kind === "field" || existing.kind === "group")
															) {
																pickerTrigger.current?.focus();
																focusField(existing.key);
															} else {
																pickerTrigger.current?.focus();
																insertSuggestion(suggestion.insertLines, suggestion.key);
															}
														}}
													>
														<span className={styles.suggestKey}>{suggestion.label}</span>
														{suggestion.harnessSpecific && (
															<span className={styles.harnessBadge}>Harness-specific</span>
														)}
														{added && <span className={styles.addedBadge}>Added</span>}
														<span className={styles.suggestDetail}>{suggestion.detail}</span>
													</button>
												</li>
											);
										})}
									</ul>
								)}
							</div>
						</div>
					)}
					{query !== "" && !readOnly && (
						<ul className={styles.inlineMatches} aria-label="Matching fields">
							{matches.map((suggestion, matchIndex) => (
								<li key={suggestion.key}>
									<button
										id={matchIndex === 0 ? `${addId}-option-0` : undefined}
										type="button"
										onClick={() => {
											setDraft("");
											const existing = items.find(
												item =>
													(item.kind === "field" || item.kind === "group") &&
													item.key.toLowerCase() === suggestion.key.toLowerCase()
											);
											if (existing && (existing.kind === "field" || existing.kind === "group"))
												focusField(existing.key);
											else insertSuggestion(suggestion.insertLines, suggestion.key);
										}}
									>
										{suggestion.label}
										{suggestion.harnessSpecific && (
											<span className={styles.harnessBadge}>Harness-specific</span>
										)}
									</button>
								</li>
							))}
						</ul>
					)}
				</div>
			)}
			<div className={styles.delimiter} aria-hidden="true">
				{split.closed ? (split.closingLine ?? "---") : <span className={styles.missing}>--- missing</span>}
			</div>
			{!split.closed && (
				<p className={styles.hint}>The closing --- is missing. It stays as-is until body text is added.</p>
			)}
			{!readOnly && split.hasBlock && (
				<div className={styles.panelActions}>
					<button type="button" className={styles.rawToggle} onClick={() => setRawOpen(value => !value)}>
						{rawOpen ? "Show fields" : "Edit raw YAML"}
					</button>
				</div>
			)}
		</div>
	);
}
