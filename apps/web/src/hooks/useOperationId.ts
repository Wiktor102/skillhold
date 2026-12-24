import { useRef } from "react";
import { newOperationId } from "../api/operationId";

/** Gives a repeated request the ID it had before, so the server returns the first result instead of acting twice. */
export function useOperationId() {
	const operation = useRef<{ key: string; id: string } | null>(null);
	return {
		idFor(...request: unknown[]) {
			const key = JSON.stringify(request);
			if (operation.current?.key !== key) operation.current = { key, id: newOperationId() };
			return operation.current.id;
		},
		/** The request is finished, so doing the same again is a new operation. */
		forget() {
			operation.current = null;
		}
	};
}
