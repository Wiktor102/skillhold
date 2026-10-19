using Skillhold.Contracts.Transport;

namespace Skillhold.Updater;

public static class Program {
	public static async Task<int> Main(string[] args) {
		if (args.Length is not (2 or 4) || args[0] != "--config-root" || args.Length == 4 && args[2] != "--task-name") return 2;
		try {
			var installation = UpdateInstallation.Load(args[1]) ?? throw new InvalidDataException("Update installation is missing.");
			var request = Path.Combine(installation.StateRoot, "update-request.json");
			if (!File.Exists(request) && !File.Exists(Path.Combine(installation.StateRoot, "update-journal.json"))) return 0;
			var command = File.Exists(request) ? UpdateFiles.Read<UpdateCommandResponse>(request) : null;
			await new UpdateEngine(installation).RunAsync(command, CancellationToken.None);
			File.Delete(request);
			return 0;
		} catch (Exception exception) when (exception is IOException or InvalidDataException or UnauthorizedAccessException or System.ComponentModel.Win32Exception) {
			Console.Error.WriteLine("Update helper could not complete. Durable recovery state was retained.");
			return 3;
		} finally {
			if (args.Length == 4 && OperatingSystem.IsWindows()) {
				try { MsixDeployment.DeleteTask(args[3]); } catch (Exception exception) when (exception is IOException or InvalidDataException or System.ComponentModel.Win32Exception) { }
			}
		}
	}
}