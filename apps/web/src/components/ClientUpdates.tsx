import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import { useRef, useState, type ReactNode } from "react";
import { isRevoked, type DeviceSummary } from "../api/devices";
import { describeActionError, isNetworkError } from "../api/request";
import { newOperationId } from "../api/operationId";
import { cancelUpdate, createUpdates, type CreateUpdates, type ReleaseSummary, type UpdateJob } from "../api/updates";
import { devicesQuery, releasesQuery, updatesQuery } from "../api/queries";
import { newer, terminalStates, updateEligibility } from "../api/updateEligibility";
import { useServerConnection } from "../hooks/useServerConnection";
import { Dialog } from "./Dialog";
import { lastSeenLabel } from "./lastSeenLabel";
import styles from "../pages/DevicesPage.module.css";

// An update stops the background service, and Windows may take five minutes to replace the app.
const quietUpdateMs = 6 * 60 * 1000;

function count(n: number) {
	return n + " device" + (n === 1 ? "" : "s");
}

/** Release candidates are offered, but never chosen for you. */
function isPrerelease(release: ReleaseSummary) {
	return release.version.includes("-");
}

function isWindows(device: DeviceSummary) {
	return /^win/i.test(device.platform);
}

function UnconfirmedUpdate({ device, version }: { device: DeviceSummary; version: string }) {
	return (
		<>
			<p>
				{device.name} stopped responding while updating to {version}. {lastSeenLabel(device.lastSeenAt)}. The update
				may have finished or failed. This page will show the result when the device reconnects.
			</p>
			<p>Check that the device is on and connected to the internet.</p>
			{isWindows(device) ? (
				<p>Then open Skillhold from the Start menu. If it does not open, reinstall it.</p>
			) : (
				<p>
					Then check Skillhold with <code>systemctl --user status skillhold-agent</code>, or without{" "}
					<code>--user</code> if it was installed for root. If it is stopped, start it with <code>start</code> in
					place of <code>status</code>.
				</p>
			)}
			<p>Skills and unsent edits stay on the device, even if you reinstall.</p>
		</>
	);
}

function FailedUpdate({ job, device }: { job: UpdateJob; device: DeviceSummary }) {
	const current = device.agentVersion;
	if (job.state === "rolled-back")
		return (
			<p>
				Version {job.version} did not start, so Skillhold went back to {job.observedVersion ?? current}.
			</p>
		);
	if (job.errorCode === "rollback-health-failed")
		return (
			<>
				<p>
					Version {job.version} did not start. Skillhold tried to go back to the previous version, but could not
					confirm that it works.
				</p>
				<p>If {device.name} stays offline, reinstall Skillhold on it. Its skills and unsent edits are safe.</p>
			</>
		);
	return (
		<>
			<p>
				{job.errorCode === "download-failed"
					? "The download did not finish. Check the device's internet connection."
					: job.errorCode === "msix-repair-required"
						? "Windows did not install the new version. If trying again does not help, reinstall Skillhold."
						: "The new version could not be verified or prepared, so it was not installed."}
			</p>
			<p>
				{device.name} still runs {current}. Its skills and unsent edits are safe.
			</p>
		</>
	);
}

type UpdateOption = {
	release: ReleaseSummary;
	/** Why each device can't take this release, in the order of the device list. */
	reasons: (string | null)[];
	/** The devices that can. */
	ids: string[];
};

function UpdatePicker({
	devices,
	options,
	initial,
	disabled,
	busy,
	error,
	onChange,
	onUpdate,
	onClose
}: {
	devices: DeviceSummary[];
	options: UpdateOption[];
	initial: UpdateOption;
	disabled: boolean;
	busy: boolean;
	error: ReactNode;
	onChange: () => void;
	onUpdate: (release: ReleaseSummary, deviceIds: string[]) => void;
	onClose: () => void;
}) {
	const [releaseId, setReleaseId] = useState(isPrerelease(initial.release) ? "" : initial.release.releaseId);
	const [checked, setChecked] = useState(isPrerelease(initial.release) ? [] : initial.ids);
	const latest = options.find(option => !isPrerelease(option.release))?.release;
	const selected = options.find(option => option.release.releaseId === releaseId);
	const ids = selected?.ids.filter(id => checked.includes(id)) ?? [];
	return (
		<Dialog title="Update devices" onClose={onClose} busy={busy}>
			<p>Offline devices update the next time they connect.</p>
			{options.map(({ release, reasons, ids }) => (
				<label className={styles.option} key={release.releaseId}>
					<input
						type="radio"
						name="release"
						checked={releaseId === release.releaseId}
						disabled={!ids.length || disabled}
						onChange={() => {
							setReleaseId(release.releaseId);
							setChecked(ids);
							onChange();
						}}
					/>
					<b>{release.version}</b>
					{isPrerelease(release) && <small>Prerelease · choose explicitly</small>}
					{release === latest && <small>Latest</small>}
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
							onChange();
						}}
					/>
					{d.name} <span>{selected?.reasons[i] ?? d.agentVersion}</span>
				</label>
			))}
			{error}
			<footer>
				<button className={styles.secondaryButton} disabled={busy} onClick={onClose}>
					Cancel
				</button>
				<button
					className={styles.primaryButton}
					disabled={disabled || !ids.length}
					onClick={() => selected && onUpdate(selected.release, ids)}
				>
					Update {count(ids.length)}
				</button>
			</footer>
		</Dialog>
	);
}

export function ClientUpdates({
	devices,
	csrfToken,
	onInstall,
	children
}: {
	devices: DeviceSummary[];
	csrfToken: string | null;
	onInstall: () => void;
	children: (version: (device: DeviceSummary) => ReactNode, releases: ReleaseSummary[]) => ReactNode;
}) {
	const client = useQueryClient();
	const { isUnavailable } = useServerConnection();
	const releases = useQuery(releasesQuery);
	const updates = useQuery({ ...updatesQuery, refetchInterval: 5_000 });

	const [picker, setPicker] = useState<UpdateOption | null>(null);
	const [detailsId, setDetailsId] = useState<string | null>(null);
	const requests = useRef<CreateUpdates[]>([]);
	const submitting = useRef(false);
	const jobs = updates.data?.jobs ?? [];
	const latestJob = new Map(jobs.map(job => [job.deviceId, job]));
	const catalog = releases.data?.releases ?? [];
	// The signed catalog is ordered by descending semantic version.
	const options: UpdateOption[] = catalog.map(release => {
		const reasons = devices.map(device => {
			const job = latestJob.get(device.deviceId);
			return updateEligibility(device, release, job ? [job] : []);
		});
		const ids = devices.filter((_, i) => !reasons[i]).map(d => d.deviceId);
		return { release, reasons, ids };
	});
	const stable = options.find(option => option.ids.length && !isPrerelease(option.release));
	const available = stable ?? options.find(option => option.ids.length);
	const loadFailed = [releases.error, updates.error].some(error => error && !isNetworkError(error));
	const mutation = useMutation({
		mutationFn: async (batches: CreateUpdates[]) => {
			if (!csrfToken) throw new Error("Refresh the page and sign in again before updating devices.");
			for (const batch of batches) {
				const result = await createUpdates(batch, csrfToken);
				await client.cancelQueries({ queryKey: updatesQuery.queryKey });
				client.setQueryData(updatesQuery.queryKey, previous => ({
					jobs: [
						...(previous?.jobs ?? []).filter(job => !result.jobs.some(next => next.jobId === job.jobId)),
						...result.jobs
					]
				}));
			}
		},
		onSuccess: () => {
			requests.current = [];
			setPicker(null);
			setDetailsId(null);
			void client.invalidateQueries({ queryKey: devicesQuery.queryKey });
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
		onSuccess: () => {
			void client.invalidateQueries({ queryKey: updatesQuery.queryKey });
		}
	});
	const problem = (device: DeviceSummary) => {
		const job = latestJob.get(device.deviceId);
		if (!job || isRevoked(device)) return null;
		// The device can reach the target version after a failed job, for example through a reinstall.
		if (job.state === "failed" || job.state === "rolled-back")
			return newer(job.version, device.agentVersion) ? { job, isUnconfirmed: false } : null;
		if (job.state === "queued" || terminalStates.has(job.state) || isUnavailable) return null;
		const lastSign = Math.max(Date.parse(device.lastSeenAt ?? "") || 0, Date.parse(job.updatedAt));
		return updates.dataUpdatedAt - lastSign > quietUpdateMs ? { job, isUnconfirmed: true } : null;
	};
	const detailsDevice = devices.find(device => device.deviceId === detailsId);
	const details = detailsDevice && problem(detailsDevice);
	const retryTarget =
		details && !details.isUnconfirmed
			? (options.find(
					option => option.ids.includes(details.job.deviceId) && option.release.version === details.job.version
				) ?? options.find(option => option.ids.includes(details.job.deviceId) && !isPrerelease(option.release)))
			: undefined;
	const canReinstall =
		detailsDevice &&
		details &&
		isWindows(detailsDevice) &&
		(details.isUnconfirmed || details.job.errorCode === "msix-repair-required");
	const closeDetails = () => {
		setDetailsId(null);
		mutation.reset();
	};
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
		if (isRevoked(device)) return device.agentVersion;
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
		const issue = problem(device);
		if (issue?.isUnconfirmed)
			return (
				<button className={styles.failed} onClick={() => setDetailsId(device.deviceId)}>
					Update not confirmed · Details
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
		if (issue)
			return (
				<button className={styles.failed} onClick={() => setDetailsId(device.deviceId)}>
					Update failed · Details
				</button>
			);
		const target = options.find(o => !isPrerelease(o.release) && o.ids.includes(device.deviceId));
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
	const errorMessage = describeActionError(mutation.error, isUnavailable, "The connection interrupted this action.");
	const cancelError = describeActionError(
		cancel.error,
		isUnavailable,
		"Cancellation is unconfirmed. Retry to check its result."
	);
	const error = errorMessage && (
		<p role="alert">
			{errorMessage}{" "}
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
			{cancelError && <p role="alert">{cancelError}</p>}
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
							setPicker(available);
						}}
						disabled={disabled}
					>
						Choose version…
					</button>
					{stable && (
						<button
							className={styles.primaryButton}
							disabled={disabled}
							onClick={() => submit(stable.release, stable.ids)}
						>
							Update {count(stable.ids.length)}
						</button>
					)}
				</div>
			)}
			{!picker && !details && error && (
				<div>
					{failedRow && <strong>{devices.find(d => d.deviceId === failedRow)?.name}</strong>}
					{error}
				</div>
			)}
			{children(version, catalog)}
			{picker && (
				<UpdatePicker
					devices={devices}
					options={options}
					initial={picker}
					disabled={disabled}
					busy={mutation.isPending}
					error={error}
					onChange={mutation.reset}
					onUpdate={submit}
					onClose={() => {
						setPicker(null);
						mutation.reset();
					}}
				/>
			)}
			{detailsDevice && details && (
				<Dialog
					title={
						details.isUnconfirmed
							? "Update to " + details.job.version + " not confirmed"
							: "Update to " + details.job.version + " failed"
					}
					busy={mutation.isPending}
					onClose={closeDetails}
				>
					{details.isUnconfirmed ? (
						<UnconfirmedUpdate device={detailsDevice} version={details.job.version} />
					) : (
						<FailedUpdate device={detailsDevice} job={details.job} />
					)}
					{details.job.errorCode && <code>{details.job.errorCode}</code>}
					{error}
					<footer>
						{canReinstall && (
							<button
								className={retryTarget ? styles.secondaryButton : styles.primaryButton}
								onClick={() => {
									closeDetails();
									onInstall();
								}}
							>
								Reinstall Skillhold
							</button>
						)}
						{retryTarget && (
							<button
								className={styles.primaryButton}
								disabled={disabled}
								onClick={() => submit(retryTarget.release, [detailsDevice.deviceId])}
							>
								{retryTarget.release.version === details.job.version
									? "Try again"
									: "Update to " + retryTarget.release.version}
							</button>
						)}
					</footer>
				</Dialog>
			)}
		</>
	);
}
