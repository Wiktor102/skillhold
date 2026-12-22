import { newOperationId } from "../api/operationId";
import { useDeferredValue, useEffect, useRef, useState } from "react";
import { Link, useLocation, useNavigate, useNavigationType, useSearchParams } from "react-router-dom";
import { useQuery, useQueryClient } from "@tanstack/react-query";
import { mutateLibrary } from "../api/library";
import { localCommand } from "../api/deployments";
import { ApiRequestError, describeApiError, isNetworkError } from "../api/request";
import { useServerConnection } from "../hooks/useServerConnection";
import { bytesToBase64, textFile } from "../editor/files";
import { libraryQuery } from "../api/queries";
import { CompactList, CompactListRow, CompactListStatus } from "../components/CompactList";
import { Dialog } from "../components/Dialog";
import dialog from "../components/Dialog.module.css";
import { SkillActions, SkillPopover } from "../components/SkillActions";
import styles from "./LibraryPage.module.css";
import { useComputerInventory } from "../hooks/useComputerInventory";
import { useUnsavedChanges } from "../hooks/useUnsavedChanges";
import { buildLibraryRows, type LibraryRow, type SkillCopy } from "./libraryRows";

const categories = [
	{ id: "", label: "All", matches: () => true },
	{ id: "shared", label: "Shared", matches: (row: LibraryRow) => !!row.shared && !row.shared.isDeleted },
	{ id: "local", label: "On one device", matches: (row: LibraryRow) => !row.shared },
	{ id: "attention", label: "Needs attention", matches: (row: LibraryRow) => row.attention }
];

export function LibraryPage({
	csrfToken = null,
	onSessionExpired
}: {
	csrfToken?: string | null;
	onSessionExpired?: () => void;
}) {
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
	// The page keeps the draft, so closing the dialog does not lose it.
	const [creating, setCreating] = useState(false);
	const [importing, setImporting] = useState(false);
	const firstField = useRef<HTMLInputElement>(null);
	const [name, setName] = useState("");
	const [description, setDescription] = useState("");
	const [archive, setArchive] = useState<File | null>(null);
	const [busy, setBusy] = useState(false);
	const [error, setError] = useState<unknown>(null);
	const [createdId, setCreatedId] = useState<string | null>(null);
	const [sharing, setSharing] = useState<{ name: string; skillId?: string } | null>(null);
	const [sharedId, setSharedId] = useState<string | null>(null);
	const shareOperation = useRef<{ key: string; id: string } | null>(null);
	const [shareError, setShareError] = useState<unknown>(null);
	const clearUnsaved = useUnsavedChanges(!createdId && !!(name || description || archive));
	const operation = useRef<{ key: string; id: string } | null>(null);
	const navigate = useNavigate();
	const client = useQueryClient();
	useEffect(() => {
		if (createdId) {
			clearUnsaved();
			navigate(`/skills/${createdId}`);
		}
	}, [createdId, navigate, clearUnsaved]);
	// Devices links still use the earlier `group=computer&device=<id>` form; the device alone selects the filter now.
	useEffect(() => {
		if (!params.has("group")) return;
		const next = new URLSearchParams(params);
		next.delete("group");
		setParams(next, { replace: true });
	}, [params, setParams]);
	const isPublished = (skills: { skillId: string; isShared: boolean; isDeleted: boolean }[] = []) =>
		skills.some(skill => skill.skillId === sharing?.skillId && skill.isShared && !skill.isDeleted);
	// Poll like the computer's skill page does until the shared skill appears.
	const query = useQuery({
		// A deleted skill still belongs in the default list while a device has edits to settle.
		...libraryQuery(true),
		refetchInterval: ({ state }) => (sharing?.skillId && !isPublished(state.data?.skills) ? 1_000 : false)
	});
	if (sharing?.skillId && isPublished(query.data?.skills)) {
		setSharing(null);
		setSharedId(sharing.skillId);
	}
	// Refresh computers once so the shared original folds into the new shared row.
	useEffect(() => {
		if (sharedId) void client.invalidateQueries({ queryKey: ["deployment"] });
	}, [sharedId, client]);
	useEffect(() => {
		if (
			[query.error, inventory.devices.error, ...inventory.computers.map(({ inventory }) => inventory.error)].some(
				error => error instanceof ApiRequestError && error.status === 401
			)
		)
			onSessionExpired?.();
	}, [query.error, inventory.devices.error, inventory.computers, onSessionExpired]);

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

	async function create() {
		if (isUnavailable || !csrfToken || busy) return;
		setBusy(true);
		setError("");
		try {
			const content = importing && archive ? bytesToBase64(new Uint8Array(await archive.arrayBuffer())) : "";
			const key = JSON.stringify([importing, name, importing ? content : description]);
			if (operation.current?.key !== key) operation.current = { key, id: newOperationId() };
			const result = await mutateLibrary(
				importing ? "imports/archive" : "skills",
				importing
					? { operationId: operation.current.id, name, archiveBase64: content }
					: {
							operationId: operation.current.id,
							name,
							files: [
								textFile(
									"SKILL.md",
									`---\nname: ${name}\ndescription: ${JSON.stringify(description)}\n---\n\n# ${name}\n\n`
								)
							]
						},
				csrfToken
			);
			if (result.outcome === "conflict") {
				setError("This change created a conflict. Open Conflicts to resolve it.");
				return;
			}
			await client.invalidateQueries({ queryKey: ["library"] });
			setCreatedId(result.skillId);
		} catch (error) {
			setError(error);
			if (error instanceof ApiRequestError && error.status === 401) onSessionExpired?.();
		} finally {
			setBusy(false);
		}
	}

	// The same local "promote" command the computer's skill page sends when it starts sharing.
	async function share(row: LibraryRow, copy: SkillCopy) {
		if (!csrfToken || isUnavailable || sharing || !copy.local) return;
		setSharing({ name: row.name });
		setShareError(null);
		// Retrying the same copy and revision replays the operation, so the device reports the earlier result.
		const key = JSON.stringify([copy.device.deviceId, copy.local.skillId, copy.local.revisionId]);
		if (shareOperation.current?.key !== key) shareOperation.current = { key, id: newOperationId() };
		try {
			const result = await localCommand(
				copy.device.deviceId,
				{
					operationId: shareOperation.current.id,
					skillId: copy.local.skillId,
					action: "promote",
					expectedRevisionId: copy.local.revisionId ?? null
				},
				csrfToken
			);
			if (!result.skillId) throw new Error("The device returned no shared skill identity.");
			shareOperation.current = null;
			setSharing({ name: row.name, skillId: result.skillId });
			void client.invalidateQueries({ queryKey: ["library"] });
		} catch (failure) {
			setSharing(null);
			setShareError(failure);
			if (failure instanceof ApiRequestError && failure.status === 401) onSessionExpired?.();
		}
	}

	const searchTerm = deferredSearch.trim().toLowerCase();
	const searching = searchTerm !== "";
	const rows = buildLibraryRows({
		skills: query.data?.skills,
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
		inventory.devices.isSuccess &&
		!inventory.enrolledComputers.length;

	function renderWhere(row: LibraryRow) {
		const where = row.where;
		if (!where) return null;
		const synced = !!row.shared && !row.shared.isDeleted;
		return (
			<span className={styles.where} data-kind={synced ? "shared" : "local"} title={where.title}>
				{synced ? <SyncedIcon /> : <ComputerIcon />}
				<span className={styles.whereLabel}>
					{where.linked ? (
						<>
							{where.linked.length === 1 && "Only "}
							{where.linked.map((copy, index) => (
								<span key={copy.device.deviceId}>
									{index > 0 && ", "}
									<Link
										to={copy.to}
										state={{ librarySearch }}
										aria-label={`${row.name} on ${copy.device.name}`}
									>
										{copy.device.name}
									</Link>
								</span>
							))}
						</>
					) : (
						where.label
					)}
				</span>
				{!where.linked && where.title && where.label !== where.title && (
					<span className="visually-hidden">: {where.title}</span>
				)}
			</span>
		);
	}

	// Rows the name alone cannot open in full list every copy, with the folder that tells same-device copies apart.
	function renderCopies(row: LibraryRow) {
		const separate = row.copies.filter(copy => copy.kind === "local");
		if (separate.length < (row.shared ? 1 : 2)) return null;
		return (
			<div className={styles.copies}>
				<SkillPopover
					label={`Copies of ${row.name}`}
					triggerContent={<span className={styles.pillLabel}>Copies</span>}
				>
					{row.shared && (
						<Link to={`/skills/${row.shared.skillId}`} state={{ librarySearch }}>
							<SyncedIcon />
							<strong>Shared skill</strong>
						</Link>
					)}
					{separate.map(copy => (
						<Link key={copy.to} to={copy.to} state={{ librarySearch }}>
							<ComputerIcon />
							<span>
								<strong>{copy.device.name}</strong>{" "}
								{copy.local?.location && <code className={styles.location}>{copy.local.location}</code>}
							</span>
						</Link>
					))}
				</SkillPopover>
			</div>
		);
	}

	function renderRow(row: LibraryRow) {
		const rowSharing = sharing?.name === row.name;
		const status = rowSharing ? { label: "Sharing…" } : row.status;
		const shareable = row.shareable;
		const shareBlocked = !shareable
			? null
			: !csrfToken
				? "Sign in again to share this skill"
				: isUnavailable
					? "Sharing is available when the connection returns"
					: !shareable.online
						? `${shareable.device.name} is offline`
						: null;
		return (
			<CompactListRow
				key={row.key}
				to={row.to}
				linkState={{ librarySearch }}
				title={row.name}
				description={row.description}
				secondary={renderWhere(row)}
				end={
					status && (
						<span
							className={styles.statusCell}
							data-wrap={row.shared?.isDeleted || undefined}
							title={status.title}
						>
							<CompactListStatus tone={status.tone}>{status.label}</CompactListStatus>
						</span>
					)
				}
				action={
					shareable ? (
						<button
							type="button"
							className={styles.share}
							disabled={!!shareBlocked || !!sharing}
							title={shareBlocked ?? `Share ${row.name} with all devices`}
							aria-label={`Share ${row.name}`}
							onClick={() => void share(row, shareable)}
						>
							<span className={styles.pillLabel}>Share</span>
						</button>
					) : (
						renderCopies(row)
					)
				}
			/>
		);
	}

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
			{creating && csrfToken && (
				<Dialog title="New skill" busy={busy} initialFocus={firstField} onClose={() => setCreating(false)}>
					<form
						onSubmit={event => {
							event.preventDefault();
							void create();
						}}
					>
						<div className={dialog.tabs}>
							{["From scratch", "Import a ZIP"].map((label, i) => (
								<button
									key={label}
									type="button"
									aria-pressed={importing === !!i}
									disabled={busy}
									onClick={() => {
										setImporting(!!i);
										setError(null);
									}}
								>
									{label}
								</button>
							))}
						</div>
						{importing && (
							<label>
								ZIP file
								<input
									// A reopened dialog has a new, empty file input.
									ref={input => {
										if (input && archive && !input.files?.length) {
											const chosen = new DataTransfer();
											chosen.items.add(archive);
											input.files = chosen.files;
										}
									}}
									required
									disabled={busy}
									type="file"
									accept=".zip,application/zip"
									onChange={event => setArchive(event.target.files?.[0] ?? null)}
								/>
							</label>
						)}
						<label>
							Name
							<input
								ref={firstField}
								required
								readOnly={busy}
								value={name}
								onChange={event => setName(event.target.value)}
								pattern={"[a-z0-9][a-z0-9\\-]*"}
								placeholder="my-skill"
							/>
						</label>
						{importing ? (
							<p>The description comes from SKILL.md in the ZIP.</p>
						) : (
							<label>
								Description
								<input
									required
									readOnly={busy}
									value={description}
									onChange={event => setDescription(event.target.value)}
								/>
							</label>
						)}
						{!!error && (!isNetworkError(error) || !isUnavailable) && (
							<p role="alert">
								{isNetworkError(error)
									? "The connection interrupted this action. Submit again to check its result."
									: describeApiError(error)}{" "}
								<Link to="/conflicts">Conflicts</Link>
							</p>
						)}
						<footer>
							<button className={styles.primary} disabled={isUnavailable || busy}>
								{busy ? "Saving…" : importing ? "Import ZIP" : "Create skill"}
							</button>
						</footer>
					</form>
				</Dialog>
			)}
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
							{visibleRows.map(renderRow)}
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
				) : deleted || !inventoriesPending ? (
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

function SyncedIcon() {
	return (
		<svg className={styles.whereIcon} aria-hidden="true" focusable="false" viewBox="0 0 24 24">
			<path d="M20 11a8 8 0 0 0-14.3-4.9L4 8m0-4v4h4M4 13a8 8 0 0 0 14.3 4.9L20 16m0 4v-4h-4" />
		</svg>
	);
}

function ComputerIcon() {
	return (
		<svg className={styles.whereIcon} aria-hidden="true" focusable="false" viewBox="0 0 24 24">
			<rect x="3" y="4.5" width="18" height="12" rx="2" />
			<path d="M12 16.5v3.5m-4 0h8" />
		</svg>
	);
}
