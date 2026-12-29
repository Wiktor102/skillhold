using System.Globalization;
using System.Runtime.InteropServices;

namespace Skillhold.Agent;

/// <summary>
/// Returns the memory that starting up or transferring skills took, which an idle service would otherwise
/// keep for good. Call it whenever the service is about to wait.
/// </summary>
internal sealed partial class IdleMemory(TimeProvider clock) {
	private const long Tolerated = 4 * 1024 * 1024;
	private static readonly TimeSpan Startup = TimeSpan.FromMinutes(1);
	private readonly long started = clock.GetTimestamp();
	private long needed;
	private bool released;

	public void ReleaseUnused() {
		// The first passes still load code for the first time.
		if (clock.GetElapsedTime(started) < Startup) return;
		var used = Environment.WorkingSet;
		if (released) {
			// The pass after a release loads back what an idle service keeps using.
			needed = used;
			released = false;
			return;
		}
		if (used <= needed + Tolerated) return;
		GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, blocking: true, compacting: true);
		if (OperatingSystem.IsLinux()) {
			// The C library keeps what the runtime frees.
			_ = TrimHeap(0);
			UnloadCode();
		}
		released = true;
	}

	// Much of the loaded machine code only runs at startup. Linux reads a page back when it runs again.
	private static void UnloadCode() {
		const int PageOut = 21;
		try {
			foreach (var line in File.ReadLines("/proc/self/maps")) {
				// start-end permissions offset device inode path
				if (!line.Contains(" r-xp ", StringComparison.Ordinal) || !line.Contains('/')) continue;
				var range = line[..line.IndexOf(' ')].Split('-');
				var start = nuint.Parse(range[0], NumberStyles.HexNumber, CultureInfo.InvariantCulture);
				var end = nuint.Parse(range[1], NumberStyles.HexNumber, CultureInfo.InvariantCulture);
				// Only a hint: a kernel that does not know it changes nothing, and code that other programs use stays.
				_ = Advise(start, end - start, PageOut);
			}
		} catch (Exception exception) when (exception is IOException or UnauthorizedAccessException) {
			// Without the list of loaded code, all of it stays loaded.
		}
	}

	[LibraryImport("libc", EntryPoint = "malloc_trim")]
	private static partial int TrimHeap(nuint padding);

	[LibraryImport("libc", EntryPoint = "madvise")]
	private static partial int Advise(nuint address, nuint length, int advice);
}