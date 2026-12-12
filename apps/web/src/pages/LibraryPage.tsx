import { deploymentNeedsAttention } from "../api/deploymentStatus";
import { builtinLabel, isBuiltin } from "../api/skillLabels";
import { newOperationId } from "../api/operationId";
import { useDeferredValue, useEffect, useRef, useState, type ReactNode } from "react";
import { Link, useLocation, useNavigate, useNavigationType, useSearchParams } from "react-router-dom";
import { useQuery, useQueryClient } from "@tanstack/react-query";
import { mutateLibrary } from "../api/library";
import { ApiRequestError, describeApiError, isNetworkError } from "../api/request";
import { useServerConnection } from "../hooks/useServerConnection";
import { bytesToBase64, textFile } from "../editor/files";
import { libraryQuery } from "../api/queries";
import { CompactList, CompactListGroup, CompactListRow, CompactListStatus } from "../components/CompactList";
import styles from "./LibraryPage.module.css";
import { useComputerInventory } from "../hooks/useComputerInventory";
import { useUnsavedChanges } from "../hooks/useUnsavedChanges";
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
	const grouping = params.get("group") === "computer" ? "computer" : "type";
	const showBuiltins = params.get("builtins") === "1";
	const computerId = !deleted && grouping === "computer" ? params.get("device") || null : null;
	const hasFilters = search !== "" || deleted || grouping === "computer" || showBuiltins;
	const librarySearch = params.toString();
	const [openGroups, setOpenGroups] = useState<Record<string, boolean>>({ shared: true, local: false });
	const inventory = useComputerInventory(computerId);
	const selectedComputer = computerId ? inventory.computers[0] : undefined;
	const missingComputer = !!computerId && inventory.devices.isSuccess && !selectedComputer;
	const [creating, setCreating] = useState(false);
	const [name, setName] = useState("");
	const [description, setDescription] = useState("");
	const [archive, setArchive] = useState<File | null>(null);
	const [busy, setBusy] = useState(false);
	const [error, setError] = useState<unknown>(null);
	const [createdId, setCreatedId] = useState<string | null>(null);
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
	const query = useQuery(libraryQuery(deleted));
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
		updateFilters({ q: "", show: "", group: "", device: "", builtins: "" });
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
	const searchTerm = deferredSearch.trim().toLowerCase();
	const searching = searchTerm !== "";
	const reportedAttention = new Set<string>();
	for (const { inventory: computerInventory } of inventory.computers) {
		for (const observation of computerInventory.data?.observed ?? []) {
			if (deploymentNeedsAttention(observation)) reportedAttention.add(observation.skillId);
		}
		for (const skill of computerInventory.data?.localSkills ?? []) {
			if (skill.sharedSkillId && (skill.status === "conflict" || skill.status === "invalid"))
				reportedAttention.add(skill.sharedSkillId);
		}
	}
	const activeSharedIds = new Set(
		query.data?.skills.filter(skill => !skill.isDeleted && skill.isShared !== false).map(skill => skill.skillId)
	);
	const localRows = deleted
		? []
		: inventory.computers
				.flatMap(({ device, inventory }) =>
					(inventory.data?.localSkills ?? [])
						.filter(skill => {
							if (skill.relationship === "alias" || (!showBuiltins && isBuiltin(skill))) return false;
							const independent =
								!skill.sharedSkillId ||
								skill.relationship === "exception" ||
								(skill.relationship === "source" &&
									query.data !== undefined &&
									!activeSharedIds.has(skill.sharedSkillId));
							return (
								independent &&
								`${skill.name} ${device.name} ${isBuiltin(skill) ? builtinLabel(skill) : skill.kind}`
									.toLowerCase()
									.includes(searchTerm)
							);
						})
						.map(skill => ({ skill, device }))
				)
				.sort(
					(left, right) =>
						left.skill.name.localeCompare(right.skill.name) || left.device.name.localeCompare(right.device.name)
				);
	const sortedRows = (computerId ? [] : (query.data?.skills ?? []))
		.filter(
			skill =>
				(deleted
					? skill.isDeleted
					: !skill.isDeleted && (skill.isShared !== false || reportedAttention.has(skill.skillId))) &&
				`${skill.name} ${skill.description ?? ""}`.toLowerCase().includes(searchTerm)
		)
		.sort((left, right) => left.name.localeCompare(right.name));
	const computerGroups = inventory.computers
		.map(({ device }) => ({ device, rows: localRows.filter(row => row.device.deviceId === device.deviceId) }))
		.sort((left, right) => left.device.name.localeCompare(right.device.name));
	const inventoriesPending =
		inventory.devices.isPending || inventory.computers.some(({ inventory }) => inventory.isPending);

	const firstSkill =
		!hasFilters &&
		!creating &&
		query.isSuccess &&
		!query.data.skills.length &&
		inventory.devices.isSuccess &&
		!inventory.enrolledComputers.length;

	function renderGroup(id: string, title: string, count: number, defaultOpen: boolean, contents: ReactNode) {
		if (!count) return null;
		const open = searching || (openGroups[id] ?? defaultOpen);
		return (
			<CompactListGroup
				key={id}
				title={title}
				meta={count}
				disclosure={
					searching ? undefined : { open, onToggle: () => setOpenGroups(current => ({ ...current, [id]: !open })) }
				}
			>
				<CompactList>{contents}</CompactList>
			</CompactListGroup>
		);
	}
	function renderSharedRow(skill: (typeof sortedRows)[number]) {
		const needsAttention = reportedAttention.has(skill.skillId);
		const status = skill.isDeleted ? "Deleted" : needsAttention ? "Needs attention" : "Shared";
		return (
			<CompactListRow
				key={skill.skillId}
				to={`/skills/${skill.skillId}`}
				linkState={{ librarySearch }}
				title={skill.name}
				description={skill.description || undefined}
				secondary={skill.isShared === false && !skill.isDeleted ? "Sharing stopped" : undefined}
				end={<CompactListStatus tone={needsAttention ? "danger" : "good"}>{status}</CompactListStatus>}
			/>
		);
	}
	function renderLocalRow({ skill, device }: (typeof localRows)[number]) {
		const builtin = isBuiltin(skill);
		const destination = `/devices/${device.deviceId}/local/${skill.skillId}`;
		const kindLabel = builtin
			? builtinLabel(skill)
			: skill.relationship === "source"
				? "Original"
				: skill.sharedSkillId
					? "Computer-specific"
					: null;
		const source =
			grouping === "computer" ? kindLabel : kindLabel ? `${kindLabel} · ${device.name}` : `Only on ${device.name}`;
		const invalid = skill.status === "invalid" || skill.status === "conflict";
		return (
			<CompactListRow
				key={`${device.deviceId}:${skill.skillId}`}
				to={destination}
				linkState={{ librarySearch }}
				title={skill.name}
				secondary={source}
				end={<CompactListStatus tone={invalid ? "danger" : "good"}>{skill.status}</CompactListStatus>}
			/>
		);
	}
	return (
		<div className={styles.page}>
			<header className={styles.header}>
				<div className={styles.titleBlock}>
					<h1>Library</h1>
				</div>
				{!firstSkill && (
					<button className={styles.primary} onClick={() => setCreating(!creating)}>
						{creating ? "Close" : "Create or import"}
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
				<div className={styles.segmented}>
					<label>
						<span className="visually-hidden">Group by</span>
						<select
							value={grouping}
							onChange={event =>
								updateFilters(
									event.target.value === "computer" ? { group: "computer" } : { group: "", device: "" }
								)
							}
						>
							<option value="type">Group by type</option>
							<option value="computer">Group by computer</option>
						</select>
					</label>
				</div>
				<div className={styles.segmented}>
					<label>
						<span className="visually-hidden">Show</span>
						<select
							value={deleted ? "deleted" : "live"}
							onChange={event =>
								updateFilters(
									event.target.value === "deleted" ? { show: "deleted", device: "" } : { show: "" }
								)
							}
						>
							<option value="live">Live skills</option>
							<option value="deleted">Deleted skills</option>
						</select>
					</label>
				</div>
				{!deleted && grouping === "computer" && (
					<div className={styles.segmented}>
						<label>
							<span className="visually-hidden">Computer</span>
							<select
								value={computerId ?? ""}
								onChange={event => updateFilters({ device: event.target.value })}
							>
								<option value="">All computers</option>
								{computerId && !selectedComputer && (
									<option value={computerId} disabled>
										{missingComputer ? "Unavailable computer" : "Selected computer"}
									</option>
								)}
								{inventory.enrolledComputers.map(device => (
									<option key={device.deviceId} value={device.deviceId}>
										{device.name}
									</option>
								))}
							</select>
						</label>
					</div>
				)}
				<label className={styles.builtinToggle}>
					<input
						type="checkbox"
						checked={showBuiltins}
						onChange={event => {
							const checked = event.target.checked;
							if (checked) setOpenGroups(current => ({ ...current, builtin: true }));
							updateFilters({ builtins: checked ? "1" : "" });
						}}
					/>
					Show built-in skills
				</label>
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
			{(missingComputer || query.data || localRows.length > 0) &&
				(sortedRows.length || localRows.length ? (
					<>
						{renderGroup(
							"shared",
							deleted ? "Deleted" : "Shared",
							sortedRows.length,
							true,
							sortedRows.map(renderSharedRow)
						)}
						{grouping === "type" ? (
							<>
								{[false, true].map(builtIn => {
									const rows = localRows.filter(row => isBuiltin(row.skill) === builtIn);
									return renderGroup(
										builtIn ? "builtin" : "local",
										builtIn ? "Built-in" : "Local",
										rows.length,
										builtIn,
										rows.map(renderLocalRow)
									);
								})}
							</>
						) : (
							computerGroups.map(({ device, rows }) =>
								renderGroup(
									`${computerId ? "selected" : "computer"}-${device.deviceId}`,
									device.name,
									rows.length,
									device.deviceId === computerId,
									rows.map(renderLocalRow)
								)
							)
						)}
					</>
				) : missingComputer ? (
					<p className={styles.empty}>
						This computer is no longer available. Choose another computer or view all computers.
					</p>
				) : computerId ? (
					selectedComputer?.inventory.data &&
					query.data && (
						<p className={styles.empty}>
							{searching
								? "No skills on this computer match your search."
								: "No skills to show on this computer."}
						</p>
					)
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
						No {deleted ? "deleted " : ""}skills{searching ? " match your search" : ""}.
					</p>
				) : null)}
		</div>
	);
}
