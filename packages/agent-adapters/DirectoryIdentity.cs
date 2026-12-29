using System.Globalization;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Skillhold.AgentAdapters;

/// <summary>
/// Identifies a directory independently of its path. Editing files keeps the identity; moving the
/// folder away, or deleting it and creating another one at the same path, does not. On Linux the
/// creation time is included where the filesystem records it, so a reused inode number differs.
/// Null when the platform or filesystem cannot say.
/// </summary>
internal static partial class DirectoryIdentity {
	public static string? Read(string path) {
		if (OperatingSystem.IsLinux()) {
			const int CurrentDirectory = -100, NoFollow = 0x100;
			const uint Inode = 0x100, Created = 0x800;
			if (Statx(CurrentDirectory, path, NoFollow, Inode | Created, out var status) != 0 || (status.Mask & Inode) == 0) return null;
			var identity = string.Create(CultureInfo.InvariantCulture, $"{status.DeviceMajor}:{status.DeviceMinor}:{status.Inode}");
			return (status.Mask & Created) == 0 ? identity
				: string.Create(CultureInfo.InvariantCulture, $"{identity}:{status.CreatedSeconds}.{status.CreatedNanoseconds}");
		}
		if (OperatingSystem.IsWindows()) {
			const uint ShareAll = 7, OpenExisting = 3, BackupSemantics = 0x02000000, OpenReparsePoint = 0x00200000;
			// CreateFileW needs extended paths even when managed file operations already succeed.
			if (!path.StartsWith(@"\\?\", StringComparison.Ordinal))
				path = path.StartsWith(@"\\", StringComparison.Ordinal) ? @"\\?\UNC\" + path[2..] : @"\\?\" + path;
			using var handle = CreateFile(path, 0, ShareAll, 0, OpenExisting, BackupSemantics | OpenReparsePoint, 0);
			if (handle.IsInvalid || !GetFileInformationByHandle(handle, out var info)) return null;
			return string.Create(CultureInfo.InvariantCulture, $"{info.VolumeSerialNumber}:{info.FileIndexHigh}:{info.FileIndexLow}");
		}
		return null;
	}

	[LibraryImport("libc", EntryPoint = "statx", StringMarshalling = StringMarshalling.Utf8)]
	private static partial int Statx(int directory, string path, int flags, uint mask, out LinuxFileStatus status);

	[LibraryImport("kernel32.dll", EntryPoint = "CreateFileW", StringMarshalling = StringMarshalling.Utf16, SetLastError = true)]
	private static partial SafeFileHandle CreateFile(string path, uint access, uint share, nint security, uint disposition,
		uint flags, nint template);

	[LibraryImport("kernel32.dll", SetLastError = true)]
	[return: MarshalAs(UnmanagedType.Bool)]
	private static partial bool GetFileInformationByHandle(SafeFileHandle handle, out WindowsFileInformation information);

	[StructLayout(LayoutKind.Explicit, Size = 256)]
	private struct LinuxFileStatus {
		[FieldOffset(0)] public uint Mask;
		[FieldOffset(32)] public ulong Inode;
		[FieldOffset(80)] public long CreatedSeconds;
		[FieldOffset(88)] public uint CreatedNanoseconds;
		[FieldOffset(136)] public uint DeviceMajor;
		[FieldOffset(140)] public uint DeviceMinor;
	}

	[StructLayout(LayoutKind.Explicit, Size = 52)]
	private struct WindowsFileInformation {
		[FieldOffset(28)] public uint VolumeSerialNumber;
		[FieldOffset(44)] public uint FileIndexHigh;
		[FieldOffset(48)] public uint FileIndexLow;
	}
}