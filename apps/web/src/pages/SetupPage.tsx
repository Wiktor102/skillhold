import { useMutation } from "@tanstack/react-query";
import { useRef, useState, type FormEvent } from "react";
import { ApiRequestError, describeApiError } from "../api/request";
import { setupAccount } from "../api/auth";
import styles from "./AuthPage.module.css";

type SetupPageProps = {
	onComplete: () => void;
};

export function SetupPage({ onComplete }: SetupPageProps) {
	const [bootstrapSecret, setBootstrapSecret] = useState("");
	const [password, setPassword] = useState("");
	const [bootstrapError, setBootstrapError] = useState<string | null>(null);
	const [passwordError, setPasswordError] = useState<string | null>(null);
	const [formError, setFormError] = useState<string | null>(null);
	const bootstrapInput = useRef<HTMLInputElement>(null);
	const passwordInput = useRef<HTMLInputElement>(null);
	const submitting = useRef(false);
	const setupMutation = useMutation({
		mutationFn: () => setupAccount(bootstrapSecret, password),
		onSuccess: onComplete,
		onError: error => {
			const message = describeApiError(error);
			if (error instanceof ApiRequestError && error.code === "invalid_password") {
				setPasswordError(message);
				passwordInput.current?.focus();
			} else if (error instanceof ApiRequestError && error.code === "setup_not_authorized") {
				setBootstrapError(message);
				bootstrapInput.current?.focus();
			} else {
				setFormError(message);
			}
		},
		onSettled: () => {
			submitting.current = false;
		}
	});

	function handleSubmit(event: FormEvent<HTMLFormElement>) {
		event.preventDefault();
		if (submitting.current) return;
		const nextBootstrapError = bootstrapSecret ? null : "Enter the bootstrap secret.";
		const nextPasswordError = validatePassword(password);
		setBootstrapError(nextBootstrapError);
		setPasswordError(nextPasswordError);
		setFormError(null);
		if (nextBootstrapError || nextPasswordError) {
			(nextBootstrapError ? bootstrapInput : passwordInput).current?.focus();
			return;
		}
		submitting.current = true;
		setupMutation.mutate();
	}

	return (
		<main className={styles.page}>
			<header className={styles.pageHeader}>
				<h1>Set up Skillhold</h1>
				<p>Create the single owner account for this server. The bootstrap secret comes from the server operator.</p>
			</header>

			<section className={styles.formPanel} aria-labelledby="setup-form-heading">
				<h2 className="visually-hidden" id="setup-form-heading">
					Create owner account
				</h2>
				<form className={styles.form} onSubmit={handleSubmit} noValidate>
					<div className={styles.field}>
						<label htmlFor="bootstrap-secret">Bootstrap secret</label>
						<input
							autoComplete="off"
							ref={bootstrapInput}
							readOnly={setupMutation.isPending}
							aria-invalid={bootstrapError ? true : undefined}
							aria-describedby={`bootstrap-hint${bootstrapError ? " bootstrap-error" : ""}`}
							id="bootstrap-secret"
							name="bootstrapSecret"
							required
							type="password"
							value={bootstrapSecret}
							onChange={event => {
								setBootstrapSecret(event.target.value);
								setBootstrapError(null);
								setFormError(null);
							}}
							onBlur={event => {
								if (
									event.relatedTarget instanceof HTMLButtonElement &&
									event.relatedTarget.type === "submit"
								)
									return;
								if (!bootstrapSecret) setBootstrapError("Enter the bootstrap secret.");
							}}
						/>
						<p className={styles.fieldHint} id="bootstrap-hint">
							This is used once to claim the unconfigured server.
						</p>
						{bootstrapError && (
							<p className={styles.fieldError} id="bootstrap-error" role="alert">
								{bootstrapError}
							</p>
						)}
					</div>

					<div className={styles.field}>
						<label htmlFor="setup-password">Owner password</label>
						<input
							autoComplete="new-password"
							ref={passwordInput}
							readOnly={setupMutation.isPending}
							aria-invalid={passwordError ? true : undefined}
							aria-describedby={`password-hint${passwordError ? " password-error" : ""}`}
							id="setup-password"
							name="password"
							required
							type="password"
							value={password}
							onChange={event => {
								setPassword(event.target.value);
								setPasswordError(null);
								setFormError(null);
							}}
							onBlur={event => {
								if (
									event.relatedTarget instanceof HTMLButtonElement &&
									event.relatedTarget.type === "submit"
								)
									return;
								const message = validatePassword(password);
								if (message) setPasswordError(message);
							}}
						/>
						<p className={styles.fieldHint} id="password-hint">
							Use at least 12 characters.
						</p>
						{passwordError && (
							<p className={styles.fieldError} id="password-error" role="alert">
								{passwordError}
							</p>
						)}
					</div>

					{formError && (
						<p className={styles.error} role="alert">
							{formError}
						</p>
					)}

					<div className={styles.actions}>
						<button className={styles.primaryButton} disabled={setupMutation.isPending} type="submit">
							{setupMutation.isPending ? "Creating account…" : "Create account"}
						</button>
					</div>
				</form>
			</section>
		</main>
	);
}

function validatePassword(password: string): string | null {
	if (!password) return "Enter an owner password.";
	return password.length < 12 ? "Use at least 12 characters." : null;
}
