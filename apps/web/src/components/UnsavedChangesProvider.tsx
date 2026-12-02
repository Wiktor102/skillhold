import { useCallback, useContext, useEffect, useRef, useState, type ReactNode } from "react";
import { UNSAFE_DataRouterContext, useBlocker } from "react-router-dom";

import { DraftContext, leaveMessage } from "../hooks/useUnsavedChanges";

function DraftBlocker({ isDirty }: { isDirty: () => boolean }) {
	// Library filter changes keep the create form mounted.
	const blocker = useBlocker(
		({ currentLocation, nextLocation }) =>
			isDirty() &&
			(currentLocation.pathname !== "/" ||
				nextLocation.pathname !== "/" ||
				currentLocation.search === nextLocation.search)
	);
	const dialog = useRef<HTMLDialogElement>(null);
	useEffect(() => {
		if (blocker.state === "blocked") dialog.current?.showModal();
	}, [blocker.state]);
	if (blocker.state !== "blocked") return null;
	return (
		<dialog
			ref={dialog}
			className="draft-dialog"
			aria-labelledby="draft-dialog-title"
			onCancel={event => {
				event.preventDefault();
				blocker.reset();
			}}
		>
			<h2 id="draft-dialog-title">{leaveMessage}</h2>
			<p>Save your edits before leaving, or discard them.</p>
			<div>
				<button autoFocus onClick={() => blocker.reset()}>
					Keep editing
				</button>{" "}
				<button onClick={() => blocker.proceed()}>Leave page</button>
			</div>
		</dialog>
	);
}

export function UnsavedChangesProvider({ children }: { children: ReactNode }) {
	const [drafts, setDrafts] = useState<Set<string>>(() => new Set());
	const draftsRef = useRef(new Set<string>());
	const router = useContext(UNSAFE_DataRouterContext);
	const register = useCallback((id: string, dirty: boolean) => {
		const current = draftsRef.current;
		if (current.has(id) === dirty) return;
		const next = new Set(current);
		if (dirty) next.add(id);
		else next.delete(id);
		draftsRef.current = next;
		setDrafts(next);
	}, []);
	const isDirty = useCallback(() => draftsRef.current.size > 0, []);
	const dirty = drafts.size > 0;
	return (
		<DraftContext.Provider value={{ register, dirty, isDirty }}>
			{router ? <DraftBlocker isDirty={isDirty} /> : null}
			{children}
		</DraftContext.Provider>
	);
}
