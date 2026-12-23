import { useEffect } from "react";
import { useQuery } from "@tanstack/react-query";
import { Navigate } from "react-router-dom";
import { conflictsQuery } from "../api/queries";
import { ApiRequestError } from "../api/request";
import { useServerConnection } from "../hooks/useServerConnection";

/** Older companions and bookmarks open /conflicts. Conflicts are settled on the skill's own page now. */
export function ConflictsRedirect({ onSessionExpired }: { onSessionExpired?: () => void }) {
	const { isUnavailable } = useServerConnection();
	const { data, error, isPending } = useQuery(conflictsQuery);
	const signedOut = error instanceof ApiRequestError && error.status === 401;
	useEffect(() => {
		if (signedOut) onSessionExpired?.();
	}, [signedOut, onSessionExpired]);
	if (isPending || (!data && (isUnavailable || signedOut)))
		return <p role="status">{isUnavailable ? "This will open when the connection returns." : "Finding the skill…"}</p>;
	const [skillId, ...others] = new Set(data?.conflicts.map(conflict => conflict.skillId));
	return <Navigate replace to={skillId && !others.length ? `/skills/${skillId}` : "/?filter=attention"} />;
}
