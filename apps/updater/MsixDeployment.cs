using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using System.Xml.Linq;
using Skillhold.ReleaseTrust;

namespace Skillhold.Updater;

public sealed record MsixPackageState(string Version, string InstallRoot, string NumericVersion);

public interface IMsixDeployment {
	Task<MsixPackageState> InspectAsync(CancellationToken token);
	Task DeployAsync(string archive, CancellationToken token);
	Task StartAsync(CancellationToken token);
}

public sealed partial class MsixDeployment(UpdateInstallation installation) : IMsixDeployment {
	public async Task<MsixPackageState> InspectAsync(CancellationToken token) =>
		JsonSerializer.Deserialize<MsixPackageState>(await RunAsync("inspect", null, token), ReleaseVerifier.JsonOptions)
		?? throw new InvalidDataException("Windows returned no package state.");
	public async Task DeployAsync(string archive, CancellationToken token) => _ = await RunAsync("deploy", archive, token);
	public async Task StartAsync(CancellationToken token) => _ = await RunAsync("start", null, token);

	private async Task<string> RunAsync(string action, string? archive, CancellationToken token) {
		if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException("MSIX deployment requires Windows.");
		uint length = 0;
		if (GetCurrentPackageFullName(ref length, 0) != 15700)
			throw new InvalidDataException("The update helper must run outside the package identity through Task Scheduler.");
		var info = new ProcessStartInfo(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows),
			"System32", "WindowsPowerShell", "v1.0", "powershell.exe")) {
			UseShellExecute = false,
			CreateNoWindow = true,
			RedirectStandardOutput = true,
			RedirectStandardError = true,
		};
		foreach (var value in new[] { "-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-File", Path.Combine(Path.GetDirectoryName(installation.HelperPath)!, "MsixDeployment.ps1"),
			"-Action", action, "-PackageName", installation.PackageName!, "-Publisher", installation.PackagePublisher!,
			"-ConfigRoot", installation.ConfigRoot, "-DataRoot", installation.DataRoot }) info.ArgumentList.Add(value);
		if (archive is not null) { info.ArgumentList.Add("-Archive"); info.ArgumentList.Add(archive); }
		using var process = Process.Start(info) ?? throw new IOException("Windows package deployment could not start.");
		var output = process.StandardOutput.ReadToEndAsync(token);
		var error = process.StandardError.ReadToEndAsync(token);
		using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
		deadline.CancelAfter(TimeSpan.FromMinutes(5));
		try { await process.WaitForExitAsync(deadline.Token); } catch (OperationCanceledException) { process.Kill(true); throw new IOException("Windows package deployment timed out. Recovery state was retained."); }
		await error;
		if (process.ExitCode != 0) throw new IOException("Windows package deployment failed. Check Windows AppX deployment diagnostics.");
		return await output;
	}

	[LibraryImport("kernel32.dll", StringMarshalling = StringMarshalling.Utf16)]
	private static partial int GetCurrentPackageFullName(ref uint packageFullNameLength, nint packageFullName);

	[SupportedOSPlatform("windows")]
	public static Process? Launch(UpdateInstallation installation) {
		installation.Validate();
		// The scheduler creates a fresh interactive-user process without inheriting
		// the packaged parent's identity. The helper independently checks this.
		var taskName = "Skillhold.NativeUpdate." + Guid.NewGuid().ToString("N");
		var path = Path.Combine(installation.StateRoot, taskName + ".xml");
		NativePackageInstallation.EnsureNoLinks(path);
		Directory.CreateDirectory(installation.StateRoot);
		var sid = WindowsIdentity.GetCurrent().User!.Value;
		File.WriteAllText(path, CreateTaskXml(installation, sid, taskName), Encoding.Unicode);
		RunScheduler("/Create", "/TN", taskName, "/XML", path);
		try { RunScheduler("/Run", "/TN", taskName); } catch { DeleteTask(taskName); throw; } finally { File.Delete(path); }
		// The helper deletes its task after it runs. Deleting here can race the
		// scheduler's queued launch before a process exists.
		return null;
	}

	public static string CreateTaskXml(UpdateInstallation installation, string sid, string? taskName = null) {
		if (installation.ConfigRoot.Contains('"') || installation.ConfigRoot.Any(char.IsControl) || !sid.StartsWith("S-1-", StringComparison.Ordinal))
			throw new InvalidDataException("Invalid native updater launch context.");
		XNamespace ns = "http://schemas.microsoft.com/windows/2004/02/mit/task";
		return new XDocument(new XElement(ns + "Task", new XAttribute("version", "1.2"),
			new XElement(ns + "Principals", new XElement(ns + "Principal", new XAttribute("id", "User"),
				new XElement(ns + "UserId", sid), new XElement(ns + "LogonType", "InteractiveToken"), new XElement(ns + "RunLevel", "LeastPrivilege"))),
			new XElement(ns + "Settings", new XElement(ns + "MultipleInstancesPolicy", "IgnoreNew"),
				new XElement(ns + "DisallowStartIfOnBatteries", false), new XElement(ns + "StopIfGoingOnBatteries", false),
				new XElement(ns + "ExecutionTimeLimit", "PT15M")),
			new XElement(ns + "Actions", new XAttribute("Context", "User"), new XElement(ns + "Exec",
				new XElement(ns + "Command", installation.HelperPath),
				new XElement(ns + "Arguments", "--config-root \"" + installation.ConfigRoot.TrimEnd('\\') + "\"" +
					(taskName is null ? "" : " --task-name " + ValidateTaskName(taskName))))))).ToString();
	}

	private static string ValidateTaskName(string taskName) => taskName.StartsWith("Skillhold.NativeUpdate.", StringComparison.Ordinal) &&
		Guid.TryParseExact(taskName["Skillhold.NativeUpdate.".Length..], "N", out _) ? taskName : throw new InvalidDataException("Invalid native updater task name.");

	[SupportedOSPlatform("windows")]
	public static void DeleteTask(string taskName) => RunScheduler("/Delete", "/TN", ValidateTaskName(taskName), "/F");

	[SupportedOSPlatform("windows")]
	private static void RunScheduler(params string[] arguments) {
		var info = new ProcessStartInfo(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "schtasks.exe")) {
			UseShellExecute = false,
			CreateNoWindow = true,
			RedirectStandardOutput = true,
			RedirectStandardError = true,
		};
		foreach (var argument in arguments) info.ArgumentList.Add(argument);
		using var process = Process.Start(info) ?? throw new IOException("Cannot launch the native updater task.");
		var output = process.StandardOutput.ReadToEndAsync();
		var error = process.StandardError.ReadToEndAsync();
		if (!process.WaitForExit(30000)) { process.Kill(true); throw new IOException("Native updater task operation timed out."); }
		Task.WaitAll(output, error);
		if (process.ExitCode != 0) throw new IOException("Native updater task operation failed.");
	}
}