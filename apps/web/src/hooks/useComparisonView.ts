import { useSyncExternalStore } from "react";

export type ComparisonView = "inline" | "split";

const storageKey = "skillhold.comparison-view";
const listeners = new Set<() => void>();
let view: ComparisonView | undefined;

function read(): ComparisonView {
	if (view) return view;
	try {
		view = localStorage.getItem(storageKey) === "split" ? "split" : "inline";
	} catch {
		view = "inline";
	}
	return view;
}

function choose(next: ComparisonView) {
	view = next;
	try {
		localStorage.setItem(storageKey, next);
	} catch {
		// The choice still holds until the page closes.
	}
	for (const listener of listeners) listener();
}

function subscribe(listener: () => void) {
	listeners.add(listener);
	return () => void listeners.delete(listener);
}

/** How comparisons are laid out. Every comparison in this browser follows the same choice. */
export const useComparisonView = () => [useSyncExternalStore(subscribe, read), choose] as const;
