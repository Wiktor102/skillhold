import { deploymentNeedsAttention } from "../api/deploymentStatus";
import { builtinLabel, isBuiltin } from "../api/skillLabels";
import { newOperationId } from "../api/operationId";
import { useDeferredValue, useEffect, useRef, useState } from "react";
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
	const [scope, setScope] = useState("all");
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
	const localRows =
		deleted || scope === "shared"
			? []
			: inventory.computers.flatMap(({ device, inventory }) =>
					(inventory.data?.localSkills ?? [])
						.filter(
							skill =>
								skill.relationship !== "alias" &&
								(!skill.sharedSkillId ||
									skill.relationship === "exception" ||
									(skill.relationship === "source" &&
										query.data !== undefined &&
										!query.data.skills.some(
											item =>
												item.skillId === skill.sharedSkillId &&
												!item.isDeleted &&
												item.isShared !== false
										)) ||
									skill.status === "conflict" ||
									skill.status === "invalid" ||
									inventory.data?.observed.some(
										item => item.skillId === skill.sharedSkillId && deploymentNeedsAttention(item)
									)) &&
								(scope === "all" || scope === device.deviceId) &&
								`${skill.name} ${device.name} ${skill.kind}`
									.toLowerCase()
									.includes(deferredSearch.toLowerCase())
						)
						.map(skill => ({ skill, device }))
				);
	const rows =
		query.data?.skills.filter(
			skill =>
				(deleted ? skill.isDeleted : !skill.isDeleted && skill.isShared !== false) &&
				(scope === "all" || scope === "shared") &&
				`${skill.name} ${skill.description ?? ""}`.toLowerCase().includes(deferredSearch.toLowerCase())
		) ?? [];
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
						<span className="visually-hidden">Location</span>
						<select value={scope} onChange={event => setScope(event.target.value)}>
							<option value="all">All skills</option>
							<option value="shared">Shared</option>
							{inventory.computers.map(({ device }) => (
								<option key={device.deviceId} value={device.deviceId}>
									{device.name}
								</option>
							))}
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
				scope !== "shared" &&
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
			{query.data &&
				(rows.length || localRows.length ? (
					<ul className={styles.rows}>
						{rows.map(skill => (
							<li key={skill.skillId} className={styles.card}>
								<Link to={`/skills/${skill.skillId}`}>
									<strong>{skill.name}</strong>
									<span className={styles.metadata}>Shared</span>
									<span className={styles.desc}>{skill.description ?? "No description"}</span>
									<span className={styles.status}>
										<span
											aria-hidden="true"
											className={`${styles.dot} ${skill.isDeleted ? styles.dotDeleted : ""}`}
										/>
										{skill.isDeleted ? "Deleted" : skill.validationStatus}
									</span>
								</Link>
							</li>
						))}
						{localRows.map(({ skill, device }) => (
							<li key={`${device.deviceId}:${skill.skillId}`} className={styles.card}>
								<Link
									to={
										skill.sharedSkillId &&
										skill.relationship !== "exception" &&
										skill.relationship !== "source"
											? `/skills/${skill.sharedSkillId}`
											: `/devices/${device.deviceId}/local/${skill.skillId}`
									}
								>
									<strong>{skill.name}</strong>
									<span className={styles.metadata}>
										{isBuiltin(skill) ? (
											<>
												<span>{builtinLabel(skill)}</span>
												<span>{device.name}</span>
											</>
										) : (
											<span>
												{skill.sharedSkillId &&
												skill.relationship !== "exception" &&
												skill.relationship !== "source"
													? `Needs attention on ${device.name}`
													: `Only on ${device.name}`}
											</span>
										)}
									</span>
									<span className={styles.status}>{skill.status}</span>
								</Link>
							</li>
						))}
					</ul>
				) : (
					<p className={styles.empty}>
						No {deleted ? "deleted " : ""}skills
						{search ? " match your search" : ". Create a skill or import a ZIP"}.
					</p>
				))}
		</div>
	);
}
