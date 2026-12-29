using System.Runtime.InteropServices;
using System.Security.Cryptography;

namespace Skillhold.AgentAdapters;

/// <summary>
/// Tells whether a file or folder changed since it was last read, without reading it again. Linux moves an
/// entry's change time on every write, rename and permission change, and programs cannot set it back.
/// </summary>
internal static class ChangeStamp {
	// A second write inside the filesystem's clock step would leave the same change time.
	private const long ClockStepSeconds = 2;

	/// <summary>
	/// Returns equal stamps only for unchanged contents. Null means the contents must be read: the platform
	/// keeps no change time, something changed moments ago, or there are more than <paramref name="maximumFiles"/> files.
	/// Take the stamp before reading, so that a change during the read is noticed next time.
	/// </summary>
	public static string? Read(string path, int maximumFiles) {
		if (!OperatingSystem.IsLinux()) return null;
		try {
			if (new DirectoryInfo(path).ResolveLinkTarget(returnFinalTarget: true) is { } target) path = target.FullName;
			using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
			var newest = long.MinValue;
			var files = 0;
			var folders = new Stack<string>();

			// False when the entry cannot be described.
			bool Add(string entry) {
				const uint Basic = 0x7ff, Changed = 0x80;
				const int TypeMask = 0xf000, Folder = 0x4000;
				if (LinuxFileStatus.Read(entry, Basic) is not { } status || (status.Mask & Changed) == 0) return false;
				hash.AppendData(MemoryMarshal.AsBytes(entry.AsSpan()));
				hash.AppendData(MemoryMarshal.AsBytes<long>([status.DeviceMajor, status.DeviceMinor, (long)status.Inode, status.Mode,
					(long)status.Size, status.ModifiedSeconds, status.ModifiedNanoseconds, status.ChangedSeconds, status.ChangedNanoseconds]));
				newest = Math.Max(newest, status.ChangedSeconds);
				if ((status.Mode & TypeMask) == Folder) folders.Push(entry);
				else files++;
				return files <= maximumFiles;
			}

			if (!Add(path)) return null;
			while (folders.TryPop(out var folder))
				foreach (var entry in Directory.EnumerateFileSystemEntries(folder))
					if (!Add(entry)) return null;
			return DateTimeOffset.UtcNow.ToUnixTimeSeconds() - newest > ClockStepSeconds
				? Convert.ToHexString(hash.GetHashAndReset()) : null;
		} catch (Exception exception) when (exception is IOException or UnauthorizedAccessException) {
			return null;
		}
	}
}