import { useEffect, useRef, useState } from "react";
import { useQuery, useQueryClient } from "@tanstack/react-query";
import { devicesQuery } from "../api/queries";
import { stopSharing } from "../api/library";
import { newOperationId } from "../api/operationId";
import { ApiRequestError, describeApiError, isNetworkError } from "../api/request";
import { useServerConnection } from "../hooks/useServerConnection";

export function StopSharingDialog({
	skillId,
	revisionId,
	csrfToken,
	onClose,
	onStopped,
	onSessionExpired
}: {
	skillId: string;
	revisionId: string;
	csrfToken: string;
	onClose: () => void;
	onStopped: () => void;
	onSessionExpired?: () => void;
}) {
	const dialog = useRef<HTMLDialogElement>(null);
	const { isUnavailable } = useServerConnection();
	const devices = useQuery(devicesQuery);
	const client = useQueryClient();
	const [retention, setRetention] = useState("keep-all");
	const [deviceId, setDeviceId] = useState("");
	const [busy, setBusy] = useState(false);
	const [error, setError] = useState<unknown>(null);
	const operation = useRef<{ key: string; id: string } | null>(null);
	useEffect(() => {
		dialog.current?.showModal();
	}, []);
	function close() {
		dialog.current?.close();
		onClose();
	}
	async function submit() {
		if (isUnavailable || busy || (retention === "keep-one" && !deviceId)) return;
		const key = JSON.stringify([retention, deviceId, revisionId]);
		if (operation.current?.key !== key) operation.current = { key, id: newOperationId() };
		setBusy(true);
		setError("");
		try {
			await stopSharing(
				skillId,
				{
					operationId: operation.current.id,
					expectedSharedRevisionId: revisionId,
					retention,
					keepOnDeviceId: retention === "keep-one" ? deviceId : null
				},
				csrfToken
			);
			await Promise.all([
				client.invalidateQueries({ queryKey: ["library"] }),
				client.invalidateQueries({ queryKey: ["deployment"] })
			]);
			onStopped();
			close();
		} catch (error) {
			setError(error);
			if (error instanceof ApiRequestError && error.status === 401) onSessionExpired?.();
		} finally {
			setBusy(false);
		}
	}
	return (
		<dialog
			className="draft-dialog sharing-dialog"
			ref={dialog}
			aria-labelledby="stop-sharing-title"
			onCancel={event => {
				event.preventDefault();
				if (!busy) close();
			}}
		>
			<form
				onSubmit={event => {
					event.preventDefault();
					void submit();
				}}
			>
				<h2 id="stop-sharing-title">Stop sharing this skill?</h2>
				<label>
					Keep copies
					<select value={retention} disabled={busy} onChange={event => setRetention(event.target.value)}>
						<option value="keep-all">Existing copies on all computers</option>
						<option value="keep-one">Only on one computer</option>
					</select>
				</label>
				{retention === "keep-one" && (
					<label>
						Computer
						<select
							required
							value={deviceId}
							disabled={busy}
							onChange={event => setDeviceId(event.target.value)}
						>
							<option value="">Choose a computer</option>
							{devices.data?.devices
								.filter(device => device.revokedAt === null)
								.map(device => (
									<option value={device.deviceId} key={device.deviceId}>
										{device.name}
									</option>
								))}
						</select>
					</label>
				)}
				{devices.isError && !isNetworkError(devices.error) && (
					<p role="alert">
						{describeApiError(devices.error)}{" "}
						<button type="button" onClick={() => void devices.refetch()}>
							Retry computers
						</button>
					</p>
				)}
				<p>
					{retention === "keep-all"
						? "Existing shared copies become independent and stop receiving updates."
						: "The selected computer keeps an independent copy. Other computers remove their shared copies once any unsent edits are resolved."}{" "}
					Computer-specific versions stay separate. Offline computers apply the change when they reconnect.
				</p>
				{!!error && (!isNetworkError(error) || !isUnavailable) && (
					<p role="alert">
						{isNetworkError(error)
							? "The connection interrupted this action. Retry to check its result."
							: describeApiError(error)}
					</p>
				)}
				<div className="dialog-actions">
					<button type="button" disabled={busy} onClick={close}>
						Cancel
					</button>
					<button disabled={isUnavailable || busy || (retention === "keep-one" && !deviceId)}>
						{busy ? "Stopping…" : "Stop sharing"}
					</button>
				</div>
			</form>
		</dialog>
	);
}
