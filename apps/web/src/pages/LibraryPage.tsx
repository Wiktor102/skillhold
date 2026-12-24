import { useDeferredValue, useEffect, useRef, useState } from "react";
import { Link, useLocation, useNavigationType, useSearchParams } from "react-router-dom";
import { useQuery, useQueryClient } from "@tanstack/react-query";
import { localCommand, promotedSkillId } from "../api/deployments";
import { conflictsQuery, refreshResources } from "../api/queries";
import { describeApiError, isNetworkError } from "../api/request";
import { CompactList } from "../components/CompactList";
import { CreateSkillDialog } from "../components/CreateSkillDialog";
import { SkillActions } from "../components/SkillActions";
import { useComputerInventory } from "../hooks/useComputerInventory";
import { useOperationId } from "../hooks/useOperationId";
import { useServerConnection } from "../hooks/useServerConnection";
import { useSharedLibrary } from "../hooks/useSharedLibrary";
import styles from "./LibraryPage.module.css";
import { LibrarySkillRow } from "./LibrarySkillRow";
import { buildLibraryRows, type LibraryRow, type SkillCopy } from "./libraryRows";

const categories = [
	{ id: "", label: "All", matches: () => true },
	{ id: "shared", label: "Shared", matches: (row: LibraryRow) => !!row.shared && !row.shared.isDeleted },
	{ id: "local", label: "On one device", matches: (row: LibraryRow) => !row.shared },
	{ id: "attention", label: "Needs attention", matches: (row: LibraryRow) => row.attention }
];

/** The library, and sharing one device's skill from its row until the shared skill appears in the list. */
function useRowSharing(csrfToken: string | null) {
	const client = useQueryClient();
	const { isUnavailable } = useServerConnection();
	const [sharing, setSharing] = useState<{ name: string; skillId?: string } | null>(null);
	const [sharedId, setSharedId] = useState<string | null>(null);
	const shareOperation = useOperationId();
	const [shareError, setShareError] = useState<unknown>(null);
	// A deleted skill still belongs in the default list while a device has edits to settle.
	const { library, published } = useSharedLibrary(sharing?.skillId);
	if (sharing?.skillId && published) {
		setSharing(null);
		setSharedId(sharing.skillId);
	}
	// Refresh computers once so the shared original folds into the new shared row.
	useEffect(() => {
		if (sharedId) void client.invalidateQueries({ queryKey: ["deployment"] });
	}, [sharedId, client]);

	// The same local "promote" command the computer's skill page sends when it starts sharing.
	async function share(row: LibraryRow, copy: SkillCopy) {
		if (!csrfToken || isUnavailable || sharing || !copy.local) return;
		setSharing({ name: row.name });
		setShareError(null);
		try {
			const result = await localCommand(
				copy.device.deviceId,
				{
					operationId: shareOperation.idFor(copy.device.deviceId, copy.local.skillId, copy.local.revisionId),
					skillId: copy.local.skillId,
					action: "promote",
					expectedRevisionId: copy.local.revisionId ?? null
				},
				csrfToken
			);
			setSharing({ name: row.name, skillId: promotedSkillId(result) });
			shareOperation.forget();
			void refreshResources(client, "library");
		} catch (failure) {
			setSharing(null);
			setShareError(failure);
		}
	}

	return { library, sharing, shareError, share };
}

export function LibraryPage({ csrfToken = null }: { csrfToken?: string | null }) {
	const { isUnavailable } = useServerConnection();
	const [params, setParams] = useSearchParams();
	const search = params.get("q") ?? "";
	const { key: locationKey } = useLocation();
	const navigationType = useNavigationType();
	const [searchInputKey, setSearchInputKey] = useState(locationKey);
	// Keep the input mounted while typing replaces the current history entry.
	if (navigationType !== "REPLACE" && searchInputKey !== locationKey) setSearchInputKey(locationKey);
	const searchInput = useRef<HTMLInputElement>(null);
	const deferredSearch = useDeferredValue(search);
	const deleted = params.get("show") === "deleted";
	const showBuiltins = params.get("builtins") === "1";
	// The deleted view has no categories, so a remembered category must not hide its rows.
	const category = (!deleted && categories.find(item => item.id === params.get("filter"))) || categories[0];
	const computerId = deleted ? null : params.get("device") || null;
	const hasFilters = search !== "" || deleted || showBuiltins || !!category.id || params.has("device");
	const librarySearch = params.toString();
	const inventory = useComputerInventory();
	const computers = [...inventory.computers].sort((left, right) => left.device.name.localeCompare(right.device.name));
	const selectedComputer = computerId
		? inventory.enrolledComputers.find(device => device.deviceId === computerId)
		: undefined;
	const missingComputer = !!computerId && inventory.devices.isSuccess && !selectedComputer;
	const [creating, setCreating] = useState(false);
	const { library: query, sharing, shareError, share } = useRowSharing(csrfToken);
	const conflicts = useQuery(conflictsQuery);
	// Devices links still use the earlier `group=computer&device=<id>` form; the device alone selects the filter now.
	useEffect(() => {
		if (!params.has("group")) return;
		const next = new URLSearchParams(params);
		next.delete("group");
		setParams(next, { replace: true });
	}, [params, setParams]);

	function updateFilters(changes: Record<string, string>) {
		const next = new URLSearchParams(params);
		for (const [key, value] of Object.entries(changes)) {
			if (value) next.set(key, value);
			else next.delete(key);
		}
		setParams(next, { replace: true });
	}

	function clearFilters() {
		if (searchInput.current) {
			searchInput.current.value = "";
			searchInput.current.focus();
		}
		updateFilters({ q: "", show: "", group: "", device: "", builtins: "", filter: "" });
	}

	const searchTerm = deferredSearch.trim().toLowerCase();
	const searching = searchTerm !== "";
	const rows = buildLibraryRows({
		skills: query.data?.skills,
		conflicts: conflicts.data?.conflicts,
		computers: computers.map(({ device, inventory }) => ({ device, state: inventory.data })),
		deviceId: computerId,
		deleted,
		showBuiltins
	});
	const scoped = rows.filter(
		row =>
			(!computerId || row.copies.some(copy => copy.device.deviceId === computerId)) &&
			`${row.name} ${row.description ?? ""}`.toLowerCase().includes(searchTerm)
	);
	const visibleRows = scoped.filter(category.matches);
	const inventoriesPending =
		inventory.devices.isPending || inventory.computers.some(({ inventory }) => inventory.isPending);

	const firstSkill =
		!hasFilters &&
		query.isSuccess &&
		query.data.skills.every(skill => skill.isDeleted) &&
		!rows.length &&
		inventory.devices.isSuccess &&
		!inventory.enrolledComputers.length;

	const activeOptions = [
		computerId && {
			param: "device",
			label: selectedComputer
				? `On ${selectedComputer.name}`
				: missingComputer
					? "Unavailable device"
					: "Selected device"
		},
		deleted && { param: "show", label: "Deleted skills" },
		showBuiltins && !deleted && { param: "builtins", label: "Built-in skills shown" }
	].filter(option => !!option);

	return (
		<div className={styles.page}>
			<header className={styles.header}>
				<div className={styles.titleBlock}>
					<h1>Library</h1>
				</div>
				{!firstSkill && (
					<button className={styles.primary} onClick={() => setCreating(true)}>
						New skill
					</button>
				)}
			</header>

			<div className={styles.filters}>
				<div className={styles.search}>
					<input
						key={searchInputKey}
						ref={searchInput}
						aria-label="Search skills"
						type="search"
						defaultValue={search}
						onChange={event => updateFilters({ q: event.target.value })}
						placeholder="Search skills…"
					/>
					{hasFilters && (
						<button
							type="button"
							className={styles.clearFilters}
							aria-label="Clear filters"
							title="Clear filters"
							onClick={clearFilters}
						>
							<svg aria-hidden="true" focusable="false" viewBox="0 0 24 24">
								<path d="M3 4h18l-7 8v2m-4 4v-6L3 4m12 13 5 5m0-5-5 5" />
							</svg>
						</button>
					)}
				</div>
				<div className={styles.more}>
					<SkillActions label="More Library options">
						<button
							type="button"
							aria-pressed={deleted}
							onClick={() => updateFilters(deleted ? { show: "" } : { show: "deleted", device: "" })}
						>
							<Check on={deleted} />
							Show deleted skills
						</button>
						<button
							type="button"
							aria-pressed={showBuiltins}
							onClick={() => updateFilters({ builtins: showBuiltins ? "" : "1" })}
						>
							<Check on={showBuiltins} />
							Show built-in skills
						</button>
					</SkillActions>
				</div>
			</div>
			<div className={styles.chips}>
				{!deleted && query.data && (
					<div className={styles.chipGroup} role="group" aria-label="Show">
						{categories.map(item => {
							const total = scoped.filter(item.matches).length;
							return (
								<button
									key={item.id || "all"}
									type="button"
									className={styles.filterChip}
									aria-pressed={item === category}
									data-alert={(item.id === "attention" && total > 0) || undefined}
									onClick={() => updateFilters({ filter: item.id })}
								>
									<span className={styles.pillLabel}>{item.label}</span>
									<span className={`${styles.pillLabel} ${styles.count}`}>{total}</span>
								</button>
							);
						})}
					</div>
				)}
				{activeOptions.map(option => (
					<button
						key={option.param}
						type="button"
						className={styles.optionChip}
						aria-label={`Remove filter: ${option.label}`}
						onClick={() => updateFilters({ [option.param]: "" })}
					>
						<span className={styles.pillLabel}>{option.label}</span>
						<span className={styles.removeIcon} aria-hidden="true">
							×
						</span>
					</button>
				))}
			</div>
			{/* An open dialog would block signing in again, so it waits until the session returns. */}
			<CreateSkillDialog open={creating && !!csrfToken} csrfToken={csrfToken} onClose={() => setCreating(false)} />
			{!!shareError && (
				<p role="alert" className={styles.alert}>
					{isNetworkError(shareError)
						? "The connection interrupted sharing. Share again to check its result."
						: describeApiError(shareError)}
				</p>
			)}
			{inventory.devices.isError && !isNetworkError(inventory.devices.error) && (
				<p role="alert">
					{describeApiError(inventory.devices.error)}{" "}
					<button className={styles.quiet} onClick={() => void inventory.devices.refetch()}>
						Retry devices
					</button>
				</p>
			)}
			{inventory.computers
				.filter(({ inventory }) => inventory.isError && !isNetworkError(inventory.error))
				.map(({ device, inventory }) => (
					<p role="alert" key={device.deviceId}>
						Could not load skills on {device.name}.{" "}
						<button className={styles.quiet} onClick={() => void inventory.refetch()}>
							Retry inventory
						</button>
					</p>
				))}
			{conflicts.isError && !isNetworkError(conflicts.error) && (
				<p role="alert">
					Couldn't check for conflicting versions.{" "}
					<button className={styles.quiet} onClick={() => void conflicts.refetch()}>
						Retry conflicts
					</button>
				</p>
			)}
			{!deleted && !isUnavailable && inventoriesPending && <p role="status">Loading device skills…</p>}
			{query.isPending && !isUnavailable && (
				<p role="status" className={styles.statusLine}>
					Loading skills…
				</p>
			)}
			{query.isError && !isNetworkError(query.error) && (
				<p role="alert" className={styles.alert}>
					{describeApiError(query.error)}{" "}
					<button className={styles.quiet} onClick={() => void query.refetch()}>
						Retry
					</button>
				</p>
			)}
			{isUnavailable && !query.data && (
				<p className={styles.statusLine}>This library will load when the connection returns.</p>
			)}
			{(missingComputer || query.data || rows.length > 0) &&
				(visibleRows.length && !missingComputer ? (
					<div className={styles.listFrame}>
						<CompactList aligned className={styles.skillList}>
							{visibleRows.map(row => (
								<LibrarySkillRow
									key={row.key}
									row={row}
									librarySearch={librarySearch}
									csrfToken={csrfToken}
									sharing={sharing?.name}
									onShare={(row, copy) => void share(row, copy)}
								/>
							))}
						</CompactList>
					</div>
				) : missingComputer ? (
					<p className={styles.empty}>This device is no longer available. Remove the filter to see all skills.</p>
				) : firstSkill ? (
					<div className={styles.empty}>
						No skills yet
						<div className={styles.actions}>
							<button className={styles.primary} onClick={() => setCreating(true)}>
								Create skill or import ZIP
							</button>
							<Link to="/devices">Pair a device for local use</Link>
						</div>
					</div>
				) : deleted || !(inventoriesPending || conflicts.isPending) ? (
					<p className={styles.empty}>
						{searching
							? `No ${deleted ? "deleted " : ""}skills match your search${selectedComputer ? ` on ${selectedComputer.name}` : ""}.`
							: category.id === "attention"
								? "Nothing needs attention."
								: deleted
									? "No deleted skills."
									: selectedComputer
										? `No skills to show on ${selectedComputer.name}.`
										: "No skills to show."}
					</p>
				) : null)}
		</div>
	);
}

function Check({ on }: { on: boolean }) {
	return (
		<svg aria-hidden="true" focusable="false" viewBox="0 0 24 24" style={{ visibility: on ? "visible" : "hidden" }}>
			<path d="m5 12 5 5L20 7" />
		</svg>
	);
}
