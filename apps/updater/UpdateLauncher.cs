using System.Diagnostics;

namespace Skillhold.Updater;

public static class UpdateLauncher {
	public static Process? Start(UpdateInstallation installation) {
		if (installation.Lifecycle == "msix") {
			if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException("MSIX updates require Windows.");
			return MsixDeployment.Launch(installation);
		}
		return SystemdLifecycle.IsSystemd(installation) ? SystemdLifecycle.Start(installation, "start", updater: true) : Process.Start(CreateStartInfo(installation));
	}

	internal static ProcessStartInfo CreateStartInfo(UpdateInstallation installation) {
		installation.Validate();
		if (SystemdLifecycle.IsSystemd(installation)) return SystemdLifecycle.CreateStartInfo(installation, "start", updater: true);
		var info = new ProcessStartInfo(installation.Lifecycle switch {
			"task-scheduler" => "pwsh.exe",
			_ => installation.HelperPath,
		}) { UseShellExecute = false };
		if (installation.Lifecycle == "task-scheduler")
			foreach (var argument in new[] { "-NoProfile", "-NonInteractive", "-File",
				Path.Combine(installation.InstallRoot, "updater", "UpdateLifecycle.ps1"), "-Action", "launch",
				"-InstallRoot", installation.InstallRoot, "-DataRoot", installation.DataRoot, "-Version", installation.CurrentVersion }) info.ArgumentList.Add(argument);
		else { info.ArgumentList.Add("--config-root"); info.ArgumentList.Add(installation.ConfigRoot); }
		return info;
	}
}