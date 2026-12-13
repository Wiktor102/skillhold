import { newOperationId } from "../api/operationId";
import { useDeferredValue, useEffect, useRef, useState, type CSSProperties } from "react";
import { Link, useLocation, useNavigate, useNavigationType, useSearchParams } from "react-router-dom";
import { useQuery, useQueryClient } from "@tanstack/react-query";
import { mutateLibrary } from "../api/library";
import { localCommand } from "../api/deployments";
import { ApiRequestError, describeApiError, isNetworkError } from "../api/request";
import { useServerConnection } from "../hooks/useServerConnection";
import { bytesToBase64, textFile } from "../editor/files";
import { libraryQuery } from "../api/queries";
import { CompactList, CompactListRow, CompactListStatus } from "../components/CompactList";
import { SkillActions } from "../components/SkillActions";
import styles from "./LibraryPage.module.css";
import { useComputerInventory } from "../hooks/useComputerInventory";
import { useUnsavedChanges } from "../hooks/useUnsavedChanges";
import { buildLibraryRows, type LibraryRow, type SkillCopy } from "./libraryRows";

const categories = [
	{ id: "", label: "All", matches: () => true },
	{ id: "shared", label: "Shared", matches: (row: LibraryRow) => !!row.shared },
	{ id: "local", label: "On one computer", matches: (row: LibraryRow) => !row.shared },
	{ id: "attention", label: "Needs attention", matches: (row: LibraryRow) => row.attention }
];
// Every computer keeps one column. Past this many, the last column counts the remaining computers.
const maxSlots = 4;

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
	const [creating, setCreating] = useState(false);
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
		...libraryQuery(deleted),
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
			const content = archive ? bytesToBase64(new Uint8Array(await archive.arrayBuffer())) : "";
			const key = JSON.stringify([name, description, content]);
			if (operation.current?.key !== key) operation.current = { key, id: newOperationId() };
			const result = await mutateLibrary(
				archive ? "imports/archive" : "skills",
				archive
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
		deleted,
		showBuiltins
	});
	const scoped = rows.filter(
		row =>
			(!computerId || row.copies.has(computerId)) &&
			`${row.name} ${row.description ?? ""}`.toLowerCase().includes(searchTerm)
	);
	const visibleRows = scoped.filter(category.matches);
	const overflow = computers.length > maxSlots;
	// A filtered computer always keeps a named column, taking the last one if it would fall into "+N".
	const named = computers.slice(0, maxSlots - 1);
	const selected = computers.find(({ device }) => device.deviceId === computerId);
	const slots = !overflow ? computers : selected && !named.includes(selected) ? [...named.slice(0, -1), selected] : named;
	const slotCount = Math.max(1, slots.length + Number(overflow));
	const inventoriesPending =
		inventory.devices.isPending || inventory.computers.some(({ inventory }) => inventory.isPending);

	const firstSkill =
		!hasFilters &&
		!creating &&
		query.isSuccess &&
		!query.data.skills.length &&
		inventory.devices.isSuccess &&
		!inventory.enrolledComputers.length;

	function renderCopy(row: LibraryRow, copy: SkillCopy) {
		const label =
			copy.kind === "shared"
				? `${copy.device.name}: shared copy${copy.delivered ? "" : " not delivered yet"}, ${copy.online ? "online" : "offline"}`
				: `${copy.device.name}: copy only on this computer`;
		return (
			<Link
				key={copy.device.deviceId}
				className={styles.chip}
				data-kind={copy.kind}
				data-attention={copy.attention || undefined}
				to={copy.to}
				state={{ librarySearch }}
				aria-label={`${row.name} on ${label}`}
				title={label}
			>
				{copy.kind === "shared" && (
					<span
						className={styles.chipDot}
						data-online={copy.online || undefined}
						data-delivered={copy.delivered || undefined}
						aria-hidden="true"
					/>
				)}
				<span className={styles.chipLabel}>{copy.device.name}</span>
			</Link>
		);
	}

	function renderRow(row: LibraryRow) {
		const others = overflow
			? computers.filter(item => !slots.includes(item)).flatMap(({ device }) => row.copies.get(device.deviceId) ?? [])
			: [];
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
				secondary={
					<>
						{slots.map(({ device }) => {
							const copy = row.copies.get(device.deviceId);
							return copy ? (
								renderCopy(row, copy)
							) : (
								<span key={device.deviceId} className={styles.emptySlot} aria-hidden="true" />
							);
						})}
						{overflow &&
							(others.length ? (
								<span
									className={styles.chip}
									data-kind="more"
									title={others.map(copy => copy.device.name).join(", ")}
								>
									+{others.length}
									<span className="visually-hidden">
										{" "}
										more: {others.map(copy => copy.device.name).join(", ")}
									</span>
								</span>
							) : (
								<span className={styles.emptySlot} aria-hidden="true" />
							))}
					</>
				}
				end={
					status && (
						<span className={styles.statusCell} title={status.title}>
							<CompactListStatus tone={status.tone}>{status.label}</CompactListStatus>
						</span>
					)
				}
				action={
					shareable && (
						<button
							type="button"
							className={styles.share}
							disabled={!!shareBlocked || !!sharing}
							title={shareBlocked ?? `Share ${row.name} with all computers`}
							aria-label={`Share ${row.name}`}
							onClick={() => void share(row, shareable)}
						>
							Share
						</button>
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
					? "Unavailable computer"
					: "Selected computer"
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
					<button className={styles.primary} onClick={() => setCreating(!creating)}>
						{creating ? "Close" : "New skill"}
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
									{item.label}
									<span className={styles.count}>{total}</span>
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
						{option.label}
						<span aria-hidden="true">×</span>
					</button>
				))}
			</div>
			{creating && (
				<form
					className={styles.form}
					onSubmit={event => {
						event.preventDefault();
						void create();
					}}
				>
					<label>
						Name
						<input
							autoFocus
							required
							value={name}
							onChange={event => setName(event.target.value)}
							pattern={"[a-z0-9][a-z0-9\\-]*"}
							placeholder="my-skill"
						/>
					</label>
					<label>
						Description
						<input
							required={!archive}
							value={description}
							onChange={event => setDescription(event.target.value)}
						/>
					</label>
					<label>
						Import ZIP, optional
						<input
							type="file"
							accept=".zip,application/zip"
							onChange={event => setArchive(event.target.files?.[0] ?? null)}
						/>
					</label>
					<button className={styles.primary} disabled={isUnavailable || busy || !csrfToken}>
						{busy ? "Saving…" : archive ? "Import ZIP" : "Create skill"}
					</button>
				</form>
			)}
			{!!error && (!isNetworkError(error) || !isUnavailable) && (
				<p role="alert" className={styles.alert}>
					{isNetworkError(error)
						? "The connection interrupted this action. Submit again to check its result."
						: describeApiError(error)}{" "}
					<Link to="/conflicts">Conflicts</Link>
				</p>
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
						Retry computers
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
			{!deleted && !isUnavailable && inventoriesPending && <p role="status">Loading computer skills…</p>}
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
						<CompactList
							aligned
							className={styles.skillList}
							style={{ "--slots": slotCount, "--stack-columns": Math.max(2, slotCount) } as CSSProperties}
						>
							{visibleRows.map(renderRow)}
						</CompactList>
						{!deleted && (
							<p className={styles.legend}>
								<span>
									<span className={styles.chip} data-kind="shared" aria-hidden="true">
										<span className={styles.chipDot} data-online data-delivered />
										Computer
									</span>
									Shared copy, kept in sync (dot shows online)
								</span>
								<span>
									<span className={styles.chip} data-kind="local" aria-hidden="true">
										Computer
									</span>
									Only on that computer
								</span>
							</p>
						)}
					</div>
				) : missingComputer ? (
					<p className={styles.empty}>
						This computer is no longer available. Remove the filter to see all skills.
					</p>
				) : firstSkill ? (
					<div className={styles.empty}>
						No skills yet
						<div className={styles.actions}>
							<button className={styles.primary} onClick={() => setCreating(true)}>
								Create skill or import ZIP
							</button>
							<Link to="/devices">Pair a computer for local use</Link>
						</div>
					</div>
				) : !creating && (deleted || !inventoriesPending) ? (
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
