import { useCallback, useEffect, useRef, useState } from "react";
import { useQueryClient } from "@tanstack/react-query";
import { useNavigate } from "react-router-dom";
import { localCommand, newLocalCommand, promotedSkillId, SkillTooLargeError, type LocalCommand } from "../api/deployments";
import { refreshResources } from "../api/queries";
import type { LibraryFileInput } from "../api/library";

/**
 * One device's skill, read from the device and edited here. The device runs one command at a time. A failed command
 * stays pending, so it can be retried as the same operation, unless the skill is too large for any retry to work.
 */
export function useLocalSkillDraft({
	deviceId,
	skillId,
	inventoryRevision,
	online,
	csrfToken
}: {
	deviceId: string;
	skillId: string;
	/** The revision the device last reported. Undefined until it reports the skill, null when it gave none. */
	inventoryRevision: string | null | undefined;
	online: boolean;
	csrfToken: string | null;
}) {
	const client = useQueryClient();
	const navigate = useNavigate();
	const [files, setFiles] = useState<LibraryFileInput[] | null>(null);
	const [revision, setRevision] = useState<string | null>(null);
	const [name, setName] = useState("");
	const [dirty, setDirty] = useState(false);
	const [busy, setBusy] = useState(false);
	const [error, setError] = useState<unknown>(null);
	const [pending, setPending] = useState<LocalCommand | null>(null);
	const [message, setMessage] = useState("");
	const [sharingSkillId, setSharingSkillId] = useState<string | null>(null);
	const mounted = useRef(false);
	const autoReadStarted = useRef(false);
	useEffect(() => {
		mounted.current = true;
		return () => {
			mounted.current = false;
		};
	}, []);
	const execute = useCallback(
		async (request: LocalCommand) => {
			if (!online) return;
			if (!csrfToken) {
				setError(new Error("Sign in again to access this device. Your draft remains here."));
				return;
			}
			setBusy(true);
			setError(null);
			setPending(request);
			setMessage("");
			try {
				const result = await localCommand(deviceId, request, csrfToken);
				if (!mounted.current) return;
				if (request.action === "read" || request.action === "edit") {
					if (!result.revisionId || !result.name || (!result.files && request.action === "read"))
						throw new Error("The device returned incomplete skill content.");
					if (result.files) setFiles(result.files);
					setRevision(result.revisionId);
					setName(result.name);
					setDirty(false);
					if (request.action === "edit") setMessage("Saved on this device.");
				} else if (request.action === "delete") {
					setDirty(false);
					navigate("/");
				} else {
					setSharingSkillId(promotedSkillId(result));
					setMessage("Sharing queued. Opening the shared skill when publication completes.");
				}
				setPending(null);
				void client.invalidateQueries({ queryKey: ["deployment", deviceId] });
				if (request.action === "promote") void refreshResources(client, "library");
			} catch (failure) {
				if (!mounted.current) return;
				setError(failure);
				if (failure instanceof SkillTooLargeError) setPending(null);
			} finally {
				if (mounted.current) setBusy(false);
			}
		},
		[csrfToken, online, deviceId, navigate, client]
	);
	const reported = inventoryRevision !== undefined;
	useEffect(() => {
		if (!reported || !online || !csrfToken || autoReadStarted.current) return;
		autoReadStarted.current = true;
		void execute(newLocalCommand(skillId, "read", inventoryRevision));
	}, [reported, online, csrfToken, inventoryRevision, skillId, execute]);
	const expectedRevision = revision ?? inventoryRevision;

	return {
		files,
		revision,
		name,
		dirty,
		busy,
		error,
		pending,
		message,
		/** The shared skill this one is becoming, until the device publishes it. */
		sharingSkillId,
		edit(next: LibraryFileInput[]) {
			setFiles(next);
			setDirty(true);
		},
		run: (action: "read" | "promote" | "delete") => void execute(newLocalCommand(skillId, action, expectedRevision)),
		save(as = name) {
			setName(as);
			setDirty(true);
			void execute(newLocalCommand(skillId, "edit", expectedRevision, { name: as, files }));
		},
		discard() {
			setFiles(null);
			setRevision(null);
			setDirty(false);
			if (csrfToken && online) void execute(newLocalCommand(skillId, "read", inventoryRevision));
		},
		retry() {
			if (pending) void execute(pending);
		},
		dismissError() {
			setPending(null);
			setError(null);
		}
	};
}
