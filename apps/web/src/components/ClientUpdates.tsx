import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import { useEffect, useRef, useState, type ReactNode } from "react";
import type { DeviceSummary } from "../api/devices";
import { ApiRequestError, describeApiError, isNetworkError } from "../api/request";
import { newOperationId } from "../api/operationId";
import {
	cancelUpdate,
	createUpdates,
	fetchReleases,
	fetchUpdates,
	type CreateUpdates,
	type ReleaseSummary,
	type UpdateJob,
	type UpdateJobs
} from "../api/updates";
import { newer, terminalStates, updateEligibility } from "../api/updateEligibility";
import { useServerConnection } from "../hooks/useServerConnection";
import { Dialog } from "./Dialog";
import styles from "../pages/DevicesPage.module.css";

function count(n: number) {
	return n + " device" + (n === 1 ? "" : "s");
}

export function ClientUpdates({
	devices,
	csrfToken,
	onSessionExpired,
	onInstall,
	children
}: {
	devices: DeviceSummary[];
	csrfToken: string | null;
	onSessionExpired?: () => void;
	onInstall: () => void;
	children: (version: (device: DeviceSummary) => ReactNode, releases: ReleaseSummary[]) => ReactNode;
}) {
	const client = useQueryClient();
	const { isUnavailable } = useServerConnection();
	const releases = useQuery({
		queryKey: ["releases"],
		queryFn: ({ signal }) => fetchReleases(signal),
		staleTime: 60_000,
		retry: false
	});
	const updates = useQuery({
		queryKey: ["updates"],
		queryFn: ({ signal }) => fetchUpdates(signal),
		refetchInterval: 5_000,
		retry: false
	});

	const [picker, setPicker] = useState<string | null>(null);
	const [checked, setChecked] = useState<string[]>([]);
	const [failure, setFailure] = useState<UpdateJob | null>(null);
	const requests = useRef<CreateUpdates[]>([]);
	const submitting = useRef(false);
	const jobs = updates.data?.jobs ?? [];
	const latestJob = new Map(jobs.map(job => [job.deviceId, job]));
	const catalog = releases.data?.releases ?? [];
	// The signed catalog is ordered by descending semantic version.
	const options = catalog.map(release => {
		const reasons = devices.map(device => {
			const job = latestJob.get(device.deviceId);
			return updateEligibility(device, release, job ? [job] : []);
		});
		const ids = devices.filter((_, i) => !reasons[i]).map(d => d.deviceId);
		return { release, reasons, ids };
	});
	const available = options.find(option => option.ids.length);
	const selected = options.find(option => option.release.releaseId === picker);
	const ids = selected?.ids.filter(id => checked.includes(id)) ?? [];
	const loadFailed = [releases.error, updates.error].some(error => error && !isNetworkError(error));
	const expire = (error: unknown) => {
		if (error instanceof ApiRequestError && error.status === 401) onSessionExpired?.();
	};
	const mutation = useMutation({
		mutationFn: async (batches: CreateUpdates[]) => {
			if (!csrfToken) throw new Error("Refresh the page and sign in again before updating devices.");
			for (const batch of batches) {
				const result = await createUpdates(batch, csrfToken);
				await client.cancelQueries({ queryKey: ["updates"] });
				client.setQueryData(["updates"], (previous: UpdateJobs | undefined) => ({
					jobs: [
						...(previous?.jobs ?? []).filter(job => !result.jobs.some(next => next.jobId === job.jobId)),
						...result.jobs
					]
				}));
			}
		},
		onError: expire,
		onSuccess: () => {
			requests.current = [];
			setPicker(null);
			setFailure(null);
			void client.invalidateQueries({ queryKey: ["devices"] });
		},
		onSettled: () => {
			submitting.current = false;
		}
	});
	const cancel = useMutation({
		mutationFn: (id: string) => {
			if (!csrfToken) throw new Error("Refresh the page and sign in again.");
			return cancelUpdate(id, csrfToken);
		},
		onError: expire,
		onSuccess: () => {
			void client.invalidateQueries({ queryKey: ["updates"] });
		}
	});
	useEffect(() => {
		if (
			(releases.error instanceof ApiRequestError && releases.error.status === 401) ||
			(updates.error instanceof ApiRequestError && updates.error.status === 401)
		)
			onSessionExpired?.();
	}, [releases.error, updates.error, onSessionExpired]);
	const retryTarget = failure && options.find(option => option.ids.includes(failure.deviceId));
	function closePicker() {
		setPicker(null);
		mutation.reset();
	}
	const disabled = isUnavailable || !csrfToken || !releases.isSuccess || !updates.isSuccess || mutation.isPending;
	function submit(release: ReleaseSummary, selection: string[]) {
		if (submitting.current || disabled || !selection.length) return;
		submitting.current = true;
		const deviceIds = [...selection].sort();
		// The server accepts at most 100 devices per operation. Retry identical batches with their original IDs.
		const batches: CreateUpdates[] = [];
		for (let i = 0; i < deviceIds.length; i += 100) {
			const ids = deviceIds.slice(i, i + 100);
			const previous = requests.current.find(
				batch => batch.releaseId === release.releaseId && batch.deviceIds.join() === ids.join()
			);
			batches.push(previous ?? { operationId: newOperationId(), releaseId: release.releaseId, deviceIds: ids });
		}
		requests.current = batches;
		mutation.mutate(batches);
	}
	function version(device: DeviceSummary) {
		if (device.revokedAt || device.state.toLowerCase() === "revoked") return device.agentVersion;
		const job = latestJob.get(device.deviceId);
		if (job?.state === "queued")
			return (
				<button
					className={styles.queued}
					disabled={isUnavailable || cancel.isPending || !csrfToken}
					onClick={() => cancel.mutate(job.jobId)}
				>
					Queued · Cancel
				</button>
			);
		if (job && !terminalStates.has(job.state))
			return (
				<div
					role="status"
					className={styles.progress}
					title={job.localHealthy ? "Waiting for server acknowledgement" : job.state.replaceAll("-", " ")}
				>
					Updating to {job.version}
					<progress
						aria-label={job.localHealthy ? "Waiting for server acknowledgement" : job.state.replaceAll("-", " ")}
					/>
				</div>
			);
		// Reinstalling only helps when the server has working updates to offer.
		if (releases.data && !releases.data.unavailableReason && !device.capabilities.includes("remote-updates-v1"))
			return (
				<button className={styles.link} onClick={onInstall}>
					Reinstall to enable updates
				</button>
			);
		if (job && (job.state === "failed" || job.state === "rolled-back") && !newer(device.agentVersion, job.version))
			return (
				<button className={styles.failed} onClick={() => setFailure(job)}>
					Update failed · Details
				</button>
			);
		const target = options.find(o => o.ids.includes(device.deviceId));
		if (target)
			return (
				<button
					className={styles.update}
					disabled={disabled}
					onClick={() => submit(target.release, [device.deviceId])}
				>
					Update to {target.release.version}
				</button>
			);
		return (
			<span>
				{device.agentVersion}
				{options[0]?.reasons[devices.indexOf(device)] === "Already on this version or newer" ? " · up to date" : ""}
			</span>
		);
	}
	const failedRow =
		mutation.variables?.length === 1 && mutation.variables[0].deviceIds.length === 1
			? mutation.variables[0].deviceIds[0]
			: null;
	const error = mutation.isError && (!isNetworkError(mutation.error) || !isUnavailable) && (
		<p role="alert">
			{isNetworkError(mutation.error) ? "The connection interrupted this action." : describeApiError(mutation.error)}{" "}
			{failedRow
				? "Check the update status before retrying."
				: "Retry the same selection to check or reuse the original job."}
		</p>
	);
	return (
		<>
			{loadFailed && (
				<p role="alert" className={styles.notice}>
					Could not check for device updates.{" "}
					<button
						className={styles.link}
						onClick={() => {
							void releases.refetch();
							void updates.refetch();
						}}
					>
						Try again
					</button>
				</p>
			)}
			{cancel.isError && (!isNetworkError(cancel.error) || !isUnavailable) && (
				<p role="alert">
					{isNetworkError(cancel.error)
						? "Cancellation is unconfirmed. Retry to check its result."
						: describeApiError(cancel.error)}
				</p>
			)}
			{releases.data?.isConfigured && releases.data.unavailableReason && devices.length > 0 && (
				<p className={styles.notice}>
					Devices can’t be updated right now. The server’s update settings or files have a problem.
				</p>
			)}
			{available && updates.data && (
				<div className={styles.offer}>
					<strong>Skillhold {available.release.version} is available</strong>
					<span>{count(available.ids.length)} can update</span>
					<button
						className={styles.link}
						onClick={() => {
							mutation.reset();
							setPicker(available.release.releaseId);
							setChecked(available.ids);
						}}
						disabled={disabled}
					>
						Choose version…
					</button>
					<button
						className={styles.primaryButton}
						disabled={disabled}
						onClick={() => submit(available.release, available.ids)}
					>
						Update {count(available.ids.length)}
					</button>
				</div>
			)}
			{!picker && !failure && error && (
				<div>
					{failedRow && <strong>{devices.find(d => d.deviceId === failedRow)?.name}</strong>}
					{error}
				</div>
			)}
			{children(version, catalog)}
			{picker && (
				<Dialog title="Update devices" onClose={closePicker} busy={mutation.isPending}>
					<p>Offline devices update the next time they connect.</p>
					{options.map(({ release, reasons, ids }, i) => (
						<label className={styles.option} key={release.releaseId}>
							<input
								type="radio"
								name="release"
								checked={picker === release.releaseId}
								disabled={!ids.length || disabled}
								onChange={() => {
									setPicker(release.releaseId);
									setChecked(ids);
									mutation.reset();
								}}
							/>
							<b>{release.version}</b>
							{i === 0 && <small>Latest</small>}
							<span>
								{ids.length
									? count(ids.length)
									: reasons.every(r => r === "Already on this version or newer")
										? "Every device already has this or newer"
										: new Set(reasons).size === 1
											? reasons[0]
											: "No eligible devices"}
							</span>
						</label>
					))}
					<h3>Devices</h3>
					{devices.map((d, i) => (
						<label key={d.deviceId} className={styles.choice}>
							<input
								type="checkbox"
								checked={ids.includes(d.deviceId)}
								disabled={disabled || !selected || !!selected.reasons[i]}
								onChange={() => {
									setChecked(current =>
										current.includes(d.deviceId)
											? current.filter(id => id !== d.deviceId)
											: [...current, d.deviceId]
									);
									mutation.reset();
								}}
							/>
							{d.name} <span>{selected?.reasons[i] ?? d.agentVersion}</span>
						</label>
					))}
					{error}
					<footer>
						<button className={styles.secondaryButton} disabled={mutation.isPending} onClick={closePicker}>
							Cancel
						</button>
						<button
							className={styles.primaryButton}
							disabled={disabled || !ids.length}
							onClick={() => selected && submit(selected.release, ids)}
						>
							Update {count(ids.length)}
						</button>
					</footer>
				</Dialog>
			)}
			{failure && (
				<Dialog
					title={"Update to " + failure.version + " failed"}
					busy={mutation.isPending}
					onClose={() => {
						setFailure(null);
						mutation.reset();
					}}
				>
					{failure.state === "rolled-back" && (
						<p>Rolled back{failure.observedVersion ? " · restored " + failure.observedVersion : ""}</p>
					)}
					{failure.errorCode === "msix-repair-required" ? (
						<p>
							Windows package repair is required on this device. Reinstall the trusted signed MSIX and reopen
							Skillhold. Keep enrollment and pending edits. Automatic rollback is not guaranteed for Windows
							packages.
						</p>
					) : (
						<p>Check the device diagnostics before retrying.</p>
					)}
					{failure.errorCode && <code>{failure.errorCode}</code>}
					{error}
					<footer>
						{failure.errorCode === "msix-repair-required" ? (
							<button
								className={styles.primaryButton}
								onClick={() => {
									setFailure(null);
									onInstall();
								}}
							>
								Reinstall Skillhold
							</button>
						) : (
							retryTarget && (
								<button
									className={styles.primaryButton}
									disabled={disabled}
									onClick={() => submit(retryTarget.release, [failure.deviceId])}
								>
									Update to {retryTarget.release.version}
								</button>
							)
						)}
					</footer>
				</Dialog>
			)}
		</>
	);
}
