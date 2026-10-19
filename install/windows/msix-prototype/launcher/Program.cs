using System.Diagnostics;

// Only the disposable feasibility package uses this launcher. Production
// lifecycle and graphical enrollment are owned by the Windows application.
var executable = Path.Combine(AppContext.BaseDirectory, "Skillhold.Agent.exe");
using var process = Process.Start(new ProcessStartInfo(executable) {
	UseShellExecute = false,
	CreateNoWindow = true,
	WorkingDirectory = AppContext.BaseDirectory,
	ArgumentList = { "run" },
}) ?? throw new InvalidOperationException("The prototype agent did not start.");
await process.WaitForExitAsync();
return process.ExitCode;