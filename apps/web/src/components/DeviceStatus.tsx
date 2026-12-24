import { useEffect, useId, useRef, useState, type ReactNode } from "react";
import { useQuery } from "@tanstack/react-query";
import { Link } from "react-router-dom";
import type { DeviceSummary } from "../api/devices";
import { deploymentQuery } from "../api/queries";
import { ApiRequestError, describeApiError, isNetworkError } from "../api/request";
import { useServerConnection } from "../hooks/useServerConnection";
import { lastSeenLabel } from "./lastSeenLabel";
import styles from "./DeviceStatus.module.css";

export function DeviceStatus({
	device,
	observedAt,
	children,
	onSessionExpired
}: {
	device: DeviceSummary;
	observedAt: number;
	children?: (status: ReactNode, online: boolean, count: number | undefined) => ReactNode;
	onSessionExpired?: () => void;
}) {
	const inventory = useQuery({ ...deploymentQuery(device.deviceId), refetchInterval: 30_000 });
	const { isUnavailable } = useServerConnection();
	const [open, setOpen] = useState(false);
	const id = useId();
	const wrapper = useRef<HTMLDivElement>(null);
	const pointerWasOpen = useRef(false);
	useEffect(() => {
		if (inventory.error instanceof ApiRequestError && inventory.error.status === 401) onSessionExpired?.();
	}, [inventory.error, onSessionExpired]);
	useEffect(() => {
		if (!open) return;
		const dismiss = (event: KeyboardEvent) => {
			if (event.key === "Escape") setOpen(false);
		};
		const outside = (event: PointerEvent) => {
			if (!wrapper.current?.contains(event.target as Node)) setOpen(false);
		};
		document.addEventListener("pointerdown", outside);
		document.addEventListener("keydown", dismiss);
		return () => {
			document.removeEventListener("keydown", dismiss);
			document.removeEventListener("pointerdown", outside);
		};
	}, [open]);
	const state = device.state.toLowerCase();
	const revoked = device.revokedAt !== null || state === "revoked";
	const health = state === "degraded" ? "Degraded" : state === "error" ? "Error" : null;
	const online =
		!isUnavailable &&
		!revoked &&
		device.lastSeenAt !== null &&
		observedAt - Date.parse(device.lastSeenAt) < 90_000 &&
		(state === "online" || health !== null);
	const label = revoked
		? "Revoked"
		: isUnavailable
			? lastSeenLabel(device.lastSeenAt)
			: online
				? health
					? `Online · ${health}`
					: "Online"
				: device.lastSeenAt
					? lastSeenLabel(device.lastSeenAt)
					: "Offline";
	const data = inventory.data;
	const attention = data
		? new Set([
				...data.observed.filter(item => item.needsAttention).map(item => item.skillId),
				...data.localSkills
					.filter(item => item.status === "conflict" || item.status === "invalid")
					.map(item => item.sharedSkillId ?? item.skillId)
			]).size
		: 0;
	const pending = data?.observed.filter(item => item.status === "pending").length ?? 0;
	const status = (
		<div
			ref={wrapper}
			className={styles.wrapper}
			onMouseEnter={() => setOpen(true)}
			onMouseLeave={event => {
				if (!event.currentTarget.contains(document.activeElement)) setOpen(false);
			}}
			onBlur={event => {
				if (!event.currentTarget.contains(event.relatedTarget)) setOpen(false);
			}}
		>
			<button
				type="button"
				className={`${styles.pill} ${revoked ? styles.revoked : online && health ? (state === "error" ? styles.error : styles.degraded) : ""}`}
				aria-expanded={open}
				aria-controls={id}
				onFocus={() => setOpen(true)}
				onPointerDown={() => {
					pointerWasOpen.current = open;
				}}
				onClick={event => setOpen(event.detail === 0 ? !open : !pointerWasOpen.current)}
			>
				{label}
			</button>
			{open && (
				<div id={id} className={styles.popover}>
					{revoked ? (
						<p>Access revoked. This device can no longer sync.</p>
					) : !isUnavailable && (!online || health) ? (
						<p>
							{online
								? health
									? `The device reports ${health.toLowerCase()} health.`
									: ""
								: "No current connection. Delivery cannot be confirmed."}
						</p>
					) : null}
					{inventory.isPending && !isUnavailable ? (
						<p role="status">Loading inventory…</p>
					) : inventory.isError && !isNetworkError(inventory.error) ? (
						<p role="alert">
							Inventory unavailable. {describeApiError(inventory.error)}{" "}
							<button type="button" onClick={() => void inventory.refetch()}>
								Retry inventory
							</button>
						</p>
					) : data ? (
						<>
							<p>
								{data.lastReportedAt
									? `Inventory reported ${new Date(data.lastReportedAt).toLocaleString(undefined, { dateStyle: "medium", timeStyle: "short" })}`
									: "Waiting for the first inventory."}
							</p>
							{data.lastReportedAt && (
								<p>
									{attention
										? `${attention} ${attention === 1 ? "skill needs" : "skills need"} attention.`
										: pending
											? `${pending} pending delivery ${pending === 1 ? "report" : "reports"}.`
											: "No pending delivery reports or errors in the last inventory."}
								</p>
							)}
							{attention > 0 && <Link to="/">Review skills in Library</Link>}
						</>
					) : null}
				</div>
			)}
		</div>
	);

	const count = data?.lastReportedAt
		? new Set([
				...data.observed
					.filter(item => !["disabled", "retained", "not-present"].includes(item.status))
					.map(item => item.skillId),
				...data.localSkills.map(item => item.sharedSkillId ?? item.skillId)
			]).size
		: undefined;
	return children ? children(status, online, count) : status;
}
