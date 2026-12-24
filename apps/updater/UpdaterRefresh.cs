using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;

namespace Skillhold.Updater;

/// <summary>
/// Keeps the Linux updater current. It lives outside the release folders so it survives a broken release,
/// which also means an update does not replace it. The new agent does that once the update has finished.
/// </summary>
public static partial class UpdaterRefresh {
	private const uint ExchangePaths = 2;
	private const int CurrentDirectory = -100;

	/// <returns>False while the updater is still running, so the caller can try again later.</returns>
	public static bool TryRun(string binaryRoot, UpdateInstallation installation) {
		var packaged = Path.Combine(binaryRoot, "updater");
		if (!OperatingSystem.IsLinux() || installation.Lifecycle == "msix" || !Directory.Exists(packaged)) return true;
		var installed = Path.GetDirectoryName(installation.HelperPath)!;
		if (installed != Path.Combine(installation.InstallRoot, "updater")) throw new InvalidDataException("The installed updater is outside its owned folder.");
		if (SameFiles(packaged, installed)) return true;

		FileStream running;
		try {
			running = new FileStream(Path.Combine(installation.StateRoot, "updater.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
		} catch (IOException) { return false; }
		using (running) {
			var next = installed + ".next";
			if (Directory.Exists(next)) Directory.Delete(next, true);
			Copy(packaged, next);
			if (!SameFiles(packaged, next)) throw new InvalidDataException("The new updater was not copied correctly.");
			EnsureStarts(Path.Combine(next, Path.GetFileName(installation.HelperPath)));
			// Swap both folders in one step so an interruption never leaves the computer without an updater.
			if (RenameAt2(CurrentDirectory, next, CurrentDirectory, installed, ExchangePaths) != 0)
				throw new IOException("The new updater could not be put in place.");
			Directory.Delete(next, true);
		}
		return true;
	}

	// Without arguments the updater prints nothing, changes nothing and exits with 2.
	private static void EnsureStarts(string updater) {
		using var process = Process.Start(new ProcessStartInfo(updater) { UseShellExecute = false })
			?? throw new IOException("The new updater did not start.");
		if (!process.WaitForExit(30000)) {
			process.Kill(true);
			throw new IOException("The new updater did not respond.");
		}
		if (process.ExitCode != 2) throw new IOException("The new updater does not run on this computer.");
	}

	private static void Copy(string source, string destination) {
		Directory.CreateDirectory(destination);
		foreach (var file in Files(source)) {
			var from = Path.Combine(source, file);
			var target = Path.Combine(destination, file);
			Directory.CreateDirectory(Path.GetDirectoryName(target)!);
			using var input = File.OpenRead(from);
			using var output = new FileStream(target, FileMode.CreateNew, FileAccess.Write, FileShare.None);
			input.CopyTo(output);
			if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(output.SafeFileHandle, File.GetUnixFileMode(input.SafeFileHandle));
			output.Flush(true);
		}
	}

	private static bool SameFiles(string left, string right) {
		var files = Files(left);
		return files.SequenceEqual(Files(right), StringComparer.Ordinal) &&
			files.All(file => new FileInfo(Path.Combine(left, file)).Length == new FileInfo(Path.Combine(right, file)).Length) &&
			files.All(file => Hash(Path.Combine(left, file)).SequenceEqual(Hash(Path.Combine(right, file))));
	}

	private static string[] Files(string root) => [.. Directory.GetFiles(root, "*", SearchOption.AllDirectories)
		.Select(file => Path.GetRelativePath(root, file)).Order(StringComparer.Ordinal)];

	private static byte[] Hash(string path) {
		using var stream = File.OpenRead(path);
		return SHA256.HashData(stream);
	}

	[LibraryImport("libc", EntryPoint = "renameat2", StringMarshalling = StringMarshalling.Utf8, SetLastError = true)]
	private static partial int RenameAt2(int oldDirectory, string oldPath, int newDirectory, string newPath, uint flags);
}