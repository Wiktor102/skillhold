import { useId, useLayoutEffect, useRef } from "react";
import styles from "../pages/SkillPage.module.css";

export function RenameSkillDialog({
	name,
	currentName,
	disabled,
	submitLabel,
	onChange,
	onClose,
	onRename
}: {
	/** What is typed so far. */
	name: string;
	currentName: string;
	disabled: boolean;
	submitLabel: string;
	onChange: (name: string) => void;
	onClose: () => void;
	onRename: (name: string) => void;
}) {
	const ref = useRef<HTMLDialogElement>(null);
	const titleId = useId();
	const next = name.trim();
	const blocked = disabled || !next || next === currentName;
	// Closing before React removes the dialog lets the browser return focus to the button that opened it.
	useLayoutEffect(() => {
		const dialog = ref.current!;
		dialog.showModal();
		return () => dialog.close();
	}, []);
	return (
		<dialog
			ref={ref}
			className="draft-dialog"
			aria-labelledby={titleId}
			onCancel={event => {
				event.preventDefault();
				onClose();
			}}
		>
			<form
				className={styles.renameForm}
				onSubmit={event => {
					event.preventDefault();
					if (!blocked) onRename(next);
				}}
			>
				<h2 id={titleId}>Rename skill</h2>
				<label>
					Skill name
					<input value={name} onChange={event => onChange(event.target.value)} required />
				</label>
				<div className="dialog-actions">
					<button className={styles.ghost} type="button" onClick={onClose}>
						Cancel
					</button>
					<button className={styles.save} disabled={blocked}>
						{submitLabel}
					</button>
				</div>
			</form>
		</dialog>
	);
}
