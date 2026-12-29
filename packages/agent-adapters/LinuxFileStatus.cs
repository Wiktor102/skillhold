using System.Runtime.InteropServices;

namespace Skillhold.AgentAdapters;

/// <summary>The parts of the kernel's statx result that Skillhold uses.</summary>
[StructLayout(LayoutKind.Explicit, Size = 256)]
internal partial struct LinuxFileStatus {
	[FieldOffset(0)] public uint Mask;
	[FieldOffset(28)] public ushort Mode;
	[FieldOffset(32)] public ulong Inode;
	[FieldOffset(40)] public ulong Size;
	[FieldOffset(80)] public long CreatedSeconds;
	[FieldOffset(88)] public uint CreatedNanoseconds;
	[FieldOffset(96)] public long ChangedSeconds;
	[FieldOffset(104)] public uint ChangedNanoseconds;
	[FieldOffset(112)] public long ModifiedSeconds;
	[FieldOffset(120)] public uint ModifiedNanoseconds;
	[FieldOffset(136)] public uint DeviceMajor;
	[FieldOffset(140)] public uint DeviceMinor;

	/// <summary>Reads an entry without following a link. Null when it or its inode number is unavailable.</summary>
	public static LinuxFileStatus? Read(string path, uint mask) {
		const int CurrentDirectory = -100, NoFollow = 0x100;
		const uint InodeMask = 0x100;
		return Statx(CurrentDirectory, path, NoFollow, mask, out var status) == 0 && (status.Mask & InodeMask) != 0 ? status : null;
	}

	[LibraryImport("libc", EntryPoint = "statx", StringMarshalling = StringMarshalling.Utf8)]
	private static partial int Statx(int directory, string path, int flags, uint mask, out LinuxFileStatus status);
}