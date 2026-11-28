import { deploymentNeedsAttention } from "../api/deploymentStatus";
import { builtinLabel, isBuiltin } from "../api/skillLabels";
import { newOperationId } from "../api/operationId";
import { useDeferredValue, useEffect, useRef, useState, type ReactNode } from "react";
import { Link, useNavigate } from "react-router-dom";
import { useQuery, useQueryClient } from "@tanstack/react-query";
import { mutateLibrary } from "../api/library";
import { ApiRequestError, describeApiError, isNetworkError } from "../api/request";
import { useServerConnection } from "../hooks/useServerConnection";
import { bytesToBase64, textFile } from "../editor/files";
import { libraryQuery } from "../api/queries";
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
	const [search, setSearch] = useState("");
	const deferredSearch = useDeferredValue(search);
	const [deleted, setDeleted] = useState(false);
	const [grouping, setGrouping] = useState<"type" | "computer">("type");
	const [showBuiltins, setShowBuiltins] = useState(false);
	const [openGroups, setOpenGroups] = useState<Record<string, boolean>>({ shared: true, local: false, builtin: false });
	const inventory = useComputerInventory();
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
	const sortedRows = (query.data?.skills ?? [])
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

	function renderGroup(id: string, title: string, count: number, defaultOpen: boolean, contents: ReactNode) {
		if (!count) return null;
		const open = searching || (openGroups[id] ?? defaultOpen);
		const contentId = `library-group-${id}`;
		const label = (
			<>
				<span>{title}</span>
				<small>{count}</small>
			</>
		);
		return (
			<section key={id} className={styles.group}>
				<h2>
					{searching ? (
						<span className={styles.groupLabel}>{label}</span>
					) : (
						<button
							type="button"
							className={styles.groupToggle}
							aria-expanded={open}
							aria-controls={contentId}
							onClick={() => setOpenGroups(current => ({ ...current, [id]: !open }))}
						>
							{label}
						</button>
					)}
				</h2>
				<div id={contentId} hidden={!open}>
					{open && contents}
				</div>
			</section>
		);
	}
	function renderSharedRow(skill: (typeof sortedRows)[number]) {
		const needsAttention = reportedAttention.has(skill.skillId);
		const status = skill.isDeleted ? "Deleted" : needsAttention ? "Needs attention" : skill.validationStatus;
		const warning = needsAttention || status.toLowerCase() === "invalid";
		return (
			<li key={skill.skillId} className={styles.skillRow}>
				<Link to={`/skills/${skill.skillId}`} className={styles.skillLink}>
					<strong>{skill.name}</strong>
					{skill.description && <span className={styles.rowDescription}>{skill.description}</span>}
					{skill.isShared === false && !skill.isDeleted && (
						<span className={styles.rowSource}>Sharing stopped</span>
					)}
					<span className={`${styles.rowStatus} ${warning ? styles.invalidStatus : ""}`}>
						<span aria-hidden="true" className={`${styles.dot} ${warning ? styles.dotInvalid : ""}`} />
						{status}
					</span>
				</Link>
			</li>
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
			<li key={`${device.deviceId}:${skill.skillId}`} className={styles.skillRow}>
				<Link to={destination} className={styles.skillLink}>
					<strong>{skill.name}</strong>
					{source && <span className={styles.rowSource}>{source}</span>}
					<span className={`${styles.rowStatus} ${invalid ? styles.invalidStatus : ""}`}>
						<span aria-hidden="true" className={`${styles.dot} ${invalid ? styles.dotInvalid : ""}`} />
						{skill.status}
					</span>
				</Link>
			</li>
		);
	}
	return (
		<div className={styles.page}>
			<header className={styles.header}>
				<div className={styles.titleBlock}>
					<h1>Library</h1>
				</div>
				<button className={styles.primary} onClick={() => setCreating(!creating)}>
					{creating ? "Close" : "Create or import"}
				</button>
			</header>

			<div className={styles.filters}>
				<div className={styles.search}>
					<input
						aria-label="Search skills"
						type="search"
						value={search}
						onChange={event => setSearch(event.target.value)}
						placeholder="Search skills…"
					/>
				</div>
				<div className={styles.segmented}>
					<label>
						<span className="visually-hidden">Group by</span>
						<select value={grouping} onChange={event => setGrouping(event.target.value as "type" | "computer")}>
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
							onChange={event => setDeleted(event.target.value === "deleted")}
						>
							<option value="live">Live skills</option>
							<option value="deleted">Deleted skills</option>
						</select>
					</label>
				</div>
				<label className={styles.builtinToggle}>
					<input
						type="checkbox"
						checked={showBuiltins}
						onChange={event => setShowBuiltins(event.target.checked)}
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
			{!deleted &&
				!isUnavailable &&
				(inventory.devices.isPending || inventory.computers.some(({ inventory }) => inventory.isPending)) && (
					<p role="status">Loading computer skills…</p>
				)}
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
			{(query.data || localRows.length > 0) &&
				(sortedRows.length || localRows.length ? (
					<div className={styles.groups}>
						{renderGroup(
							"shared",
							deleted ? "Deleted" : "Shared",
							sortedRows.length,
							true,
							<ul className={styles.skillRows}>{sortedRows.map(renderSharedRow)}</ul>
						)}
						{grouping === "type" ? (
							<>
								{[false, true].map(builtIn => {
									const rows = localRows.filter(row => isBuiltin(row.skill) === builtIn);
									return renderGroup(
										builtIn ? "builtin" : "local",
										builtIn ? "Built-in" : "Local",
										rows.length,
										false,
										<ul className={styles.skillRows}>{rows.map(renderLocalRow)}</ul>
									);
								})}
							</>
						) : (
							computerGroups.map(({ device, rows }) =>
								renderGroup(
									`computer-${device.deviceId}`,
									device.name,
									rows.length,
									false,
									<ul className={styles.skillRows}>{rows.map(renderLocalRow)}</ul>
								)
							)
						)}
					</div>
				) : (
					<p className={styles.empty}>
						No {deleted ? "deleted " : ""}skills
						{searching ? " match your search" : ". Create a skill or import a ZIP"}.
					</p>
				))}
		</div>
	);
}
