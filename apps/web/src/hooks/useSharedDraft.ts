import { useCallback, useEffect, useRef, useState } from "react";
import { newOperationId } from "../api/operationId";
import { readDraft, writeDraft, type SharedDraft } from "../editor/files";

/** Unsaved edits to one shared skill, kept in this browser until they are saved or discarded. */
export function useSharedDraft(skillId: string) {
	const [draft, setDraft] = useState<SharedDraft | null>(null);
	const [loaded, setLoaded] = useState(false);
	const [storageError, setStorageError] = useState("");
	// The newest edit, before React has rendered it.
	const latest = useRef<SharedDraft | null>(null);
	const loadGeneration = useRef(0);
	const storageGeneration = useRef(0);

	const load = useCallback(() => {
		const generation = ++loadGeneration.current;
		void readDraft(skillId)
			.then(saved => {
				if (generation === loadGeneration.current) {
					latest.current = saved;
					setDraft(saved);
					setLoaded(true);
					setStorageError("");
				}
			})
			.catch(() => {
				if (generation === loadGeneration.current) {
					setStorageError(
						"Could not load your browser draft. Retry to recover it, or continue with an in-memory draft."
					);
				}
			});
	}, [skillId]);
	useEffect(() => {
		const loadState = loadGeneration;
		load();
		return () => {
			loadState.current++;
		};
	}, [load]);

	function persist(next: SharedDraft | null) {
		const generation = ++storageGeneration.current;
		void writeDraft(skillId, next)
			.then(() => {
				if (generation === storageGeneration.current) setStorageError("");
			})
			.catch(() => {
				if (generation === storageGeneration.current)
					setStorageError(
						next
							? "Could not store your draft in this browser. Keep this page open until you save on the server or retry storage."
							: "Could not remove your browser draft. Retry removal before leaving, or it may reappear."
					);
			});
	}
	function replace(next: SharedDraft | null) {
		// A stored draft that is still loading is out of date now.
		loadGeneration.current++;
		latest.current = next;
		setDraft(next);
		persist(next);
	}

	return {
		draft,
		loaded,
		storageError,
		latest: () => latest.current,
		/** Changes the draft, starting one from `base` when there is none. Every edit is a new operation to save. */
		edit(base: SharedDraft, patch: Partial<Pick<SharedDraft, "baseRevisionId" | "name" | "files">>) {
			const next = { ...(latest.current ?? base), ...patch, operationId: newOperationId() };
			replace(next);
			return next;
		},
		clear: () => replace(null),
		retryStorage() {
			if (loaded) persist(draft);
			else load();
		},
		continueWithoutStored() {
			loadGeneration.current++;
			setLoaded(true);
		}
	};
}
