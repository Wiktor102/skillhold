using System.Diagnostics;
using Windows.ApplicationModel;

namespace Skillhold.Tray;

internal sealed class NativePackageLifecycle {
	public static string? FamilyName {
		get {
			try { return Package.Current.Id.FamilyName; } catch (InvalidOperationException) { return null; } catch (System.Runtime.InteropServices.COMException) { return null; }
		}
	}

	public bool IsPackaged { get; } = FamilyName is not null;
	public string Status { get; private set; } = "Startup settings have not been checked.";
	private StartupTask? _task;

	public async Task<TrayStartupState> ReadStartupAsync() {
		if (!IsPackaged) { Status = TrayStartupChoice.From(TrayStartupState.Unpackaged).Guidance; return TrayStartupState.Unpackaged; }
		_task = await StartupTask.GetAsync("SkillholdStartup");
		var state = _task.State switch {
			StartupTaskState.Enabled => TrayStartupState.Enabled,
			StartupTaskState.DisabledByUser => TrayStartupState.DisabledByUser,
			StartupTaskState.DisabledByPolicy => TrayStartupState.DisabledByPolicy,
			StartupTaskState.EnabledByPolicy => TrayStartupState.EnabledByPolicy,
			_ => TrayStartupState.Disabled,
		};
		Status = state == TrayStartupState.Disabled
			? "Start at sign-in is disabled. Enable it from the tray menu."
			: TrayStartupChoice.From(state).Guidance;
		return state;
	}

	public Task<string> CompletePairingAsync(TrayPaths paths, string? agentPath, bool selected, Func<Task>? startSession = null) {
		// Keep the existing migration guard ahead of any native startup changes.
		if (IsPackaged) TrayEnrollmentSafety.EnsureNativeLifecycleCompatible(paths);
		return TrayStartupPreference.CompletePairingAsync(selected, ReadStartupAsync,
			async () => { if (_task is not null) await _task.RequestEnableAsync(); },
			() => _task?.Disable(), startSession ?? (() => StartEnrolledAgentAsync(paths, agentPath, pairedNow: true)));
	}

	public async Task RefreshAsync() {
		await ReadStartupAsync();
	}

	public async Task SetStartupAsync(bool enabled) {
		var state = await ReadStartupAsync();
		if (enabled && state == TrayStartupState.Disabled && _task is not null) await _task.RequestEnableAsync();
		else if (!enabled && state == TrayStartupState.Enabled) _task?.Disable();
		await ReadStartupAsync();
	}

	public async Task RequestEnableAsync() {
		await RefreshAsync();
		if (_task?.State == StartupTaskState.DisabledByUser) {
			Process.Start(new ProcessStartInfo("ms-settings:startupapps") { UseShellExecute = true });
		} else if (_task?.State == StartupTaskState.Disabled) {
			await _task.RequestEnableAsync();
		}
		await RefreshAsync();
	}

	public async Task StartEnrolledAgentAsync(TrayPaths paths, string? agentPath, bool pairedNow = false) {
		if (!File.Exists(paths.ConfigPath) || (!IsPackaged && !pairedNow)) return;
		if (IsPackaged) TrayEnrollmentSafety.EnsureNativeLifecycleCompatible(paths);
		if (!pairedNow) await RefreshAsync();
		if (!pairedNow && _task?.State is not (StartupTaskState.Enabled or StartupTaskState.EnabledByPolicy)) return;
		var start = new ProcessStartInfo(agentPath ?? Path.Combine(AppContext.BaseDirectory, "Skillhold.Agent.exe")) {
			UseShellExecute = false,
			CreateNoWindow = true,
			WorkingDirectory = AppContext.BaseDirectory,
		};
		foreach (var argument in new[] { "run", "--config-root", paths.ConfigRoot, "--data-root", paths.DataRoot }) start.ArgumentList.Add(argument);
		using var process = Process.Start(start) ?? throw new IOException("The background agent could not be started.");
	}
}