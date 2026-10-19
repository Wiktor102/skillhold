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
	public string Status { get; private set; } = "Startup is managed by the advanced installation.";
	private StartupTask? _task;

	public async Task RefreshAsync() {
		if (!IsPackaged) return;
		_task = await StartupTask.GetAsync("SkillholdStartup");
		Status = _task.State switch {
			StartupTaskState.Enabled => "Start at sign-in is enabled.",
			StartupTaskState.DisabledByUser => "Start at sign-in is disabled in Windows Settings.",
			StartupTaskState.DisabledByPolicy => "Start at sign-in is disabled by your administrator.",
			StartupTaskState.EnabledByPolicy => "Start at sign-in is enabled by your administrator.",
			_ => "Start at sign-in is disabled. Enable it to start background sync at sign-in.",
		};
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
		await RefreshAsync();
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