using System.Diagnostics;

namespace Skillhold.Updater;

public static class UpdateLauncher
{
    public static Process? Start(UpdateInstallation installation)
    {
        var info = new ProcessStartInfo(installation.Lifecycle switch
        {
            "systemd-user" => "/usr/bin/systemctl",
            "task-scheduler" => "pwsh.exe",
            _ => installation.HelperPath,
        })
        { UseShellExecute = false };
        if (installation.Lifecycle == "systemd-user")
            foreach (var argument in new[] { "--user", "start", "skillhold-updater.service" }) info.ArgumentList.Add(argument);
        else if (installation.Lifecycle == "task-scheduler")
            foreach (var argument in new[] { "-NoProfile", "-NonInteractive", "-File",
                Path.Combine(installation.InstallRoot, "updater", "UpdateLifecycle.ps1"), "-Action", "launch",
                "-InstallRoot", installation.InstallRoot, "-DataRoot", installation.DataRoot, "-Version", installation.CurrentVersion }) info.ArgumentList.Add(argument);
        else { info.ArgumentList.Add("--config-root"); info.ArgumentList.Add(installation.ConfigRoot); }
        return Process.Start(info);
    }
}
