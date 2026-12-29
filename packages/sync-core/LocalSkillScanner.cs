using Skillhold.Contracts;

namespace Skillhold.SyncCore;

/// <summary>Options for a complete, stable working-tree scan.</summary>
public sealed record LocalSkillScannerOptions {
	public PortableLibraryLimits Limits { get; init; } = PortableLibraryLimits.Default;

	/// <summary>Whether the skill directory itself may be a symbolic link or junction.</summary>
	public bool AllowLinkedRoot { get; init; } = true;

	internal void Validate() {
		Limits.Validate();
	}
}

/// <summary>
/// Indicates that a file changed during a working-tree scan. The caller can
/// retry the complete scan without treating the partial read as skill content.
/// </summary>
public sealed class LocalSkillScanChangedException(string relativePath)
	: IOException($"The file '{relativePath}' changed while it was being scanned.") {
	public string RelativePath { get; } = relativePath;
}

/// <summary>
/// Produces a full immutable snapshot from one shared-skill working tree.  File
/// watcher events are hints; this scanner always walks the complete tree.
/// </summary>
public sealed class LocalSkillScanner {
	private readonly LocalSkillScannerOptions options;

	public LocalSkillScanner(LocalSkillScannerOptions? options = null) {
		this.options = options ?? new LocalSkillScannerOptions();
		this.options.Validate();
	}

	public PortableSkillSnapshot Scan(
		string workingDirectory,
		SkillId skillId,
		string? name = null,
		RevisionId? revisionId = null) {
		ArgumentException.ThrowIfNullOrWhiteSpace(workingDirectory);
		if (skillId.Value == Guid.Empty) {
			throw new ArgumentException("A stable skill ID is required.", nameof(skillId));
		}

		var rootInfo = new DirectoryInfo(Path.TrimEndingDirectorySeparator(Path.GetFullPath(workingDirectory)));
		if (!rootInfo.Exists) {
			throw new DirectoryNotFoundException($"The skill directory '{workingDirectory}' does not exist.");
		}

		var defaultName = rootInfo.Name;
		if ((rootInfo.Attributes & FileAttributes.ReparsePoint) != 0) {
			if (!options.AllowLinkedRoot) {
				throw new PortableLibraryValidationException(
					PortableLibraryErrorCode.Symlink,
					"The approved directory root cannot be a symbolic link or reparse point.",
					rootInfo.FullName);
			}
			var target = rootInfo.ResolveLinkTarget(returnFinalTarget: true);
			if (target is not DirectoryInfo { Exists: true } directoryTarget) {
				throw new DirectoryNotFoundException($"The skill directory '{workingDirectory}' has no existing directory target.");
			}
			if ((directoryTarget.Attributes & FileAttributes.ReparsePoint) != 0) {
				throw new PortableLibraryValidationException(
					PortableLibraryErrorCode.Symlink,
					"The resolved skill directory cannot be a reparse point.",
					rootInfo.FullName);
			}

			rootInfo = directoryTarget;
		}

		var root = rootInfo.FullName;
		// Check the whole tree first, so that a folder over the limits is refused without reading it.
		var found = new List<(FileInfo File, string RelativePath)>();
		var pendingDirectories = new Stack<string>();
		pendingDirectories.Push(root);
		long totalBytes = 0;

		while (pendingDirectories.Count > 0) {
			var currentDirectory = pendingDirectories.Pop();
			var entries = Directory
				.EnumerateFileSystemEntries(currentDirectory)
				.Order(StringComparer.Ordinal)
				.ToArray();

			foreach (var entry in entries) {
				var fullEntryPath = Path.GetFullPath(entry);
				EnsureWithinRoot(root, fullEntryPath);
				var relativePath = ToPortableRelativePath(root, fullEntryPath);
				var attributes = File.GetAttributes(fullEntryPath);
				if ((attributes & FileAttributes.ReparsePoint) != 0) {
					throw new PortableLibraryValidationException(
						PortableLibraryErrorCode.Symlink,
						$"Reparse points and symbolic links are not permitted: '{relativePath}'.",
						relativePath);
				}

				if ((attributes & FileAttributes.Directory) != 0) {
					pendingDirectories.Push(fullEntryPath);
					continue;
				}

				if (found.Count >= options.Limits.MaxFileCount) {
					throw new PortableLibraryLimitException(
						$"The directory contains more than the {options.Limits.MaxFileCount}-file limit.");
				}

				var fileInfo = new FileInfo(fullEntryPath);
				if (fileInfo.Length < 0 || fileInfo.Length > options.Limits.MaxFileBytes) {
					throw new PortableLibraryLimitException(
						$"The file '{relativePath}' exceeds the {options.Limits.MaxFileBytes}-byte limit.",
						relativePath);
				}

				if (fileInfo.Length > options.Limits.MaxTotalBytes - totalBytes) {
					throw new PortableLibraryLimitException(
						$"The directory exceeds the {options.Limits.MaxTotalBytes}-byte total limit.",
						relativePath);
				}

				totalBytes = checked(totalBytes + fileInfo.Length);
				found.Add((fileInfo, relativePath));
			}
		}

		var files = new List<PortableSkillFile>(found.Count);
		foreach (var (file, relativePath) in found) {
			var content = ReadFileStable(file.FullName, file, relativePath);
			var executable = ReadExecutableBit(
				file.FullName,
				relativePath,
				options.Limits.ExecutableBitPolicy);
			files.Add(PortableSkillFile.TakeOver(relativePath, content, executable, options.Limits));
		}

		return PortableSkillSnapshot.Create(
			skillId,
			revisionId ?? RevisionId.New(),
			name ?? defaultName,
			files,
			SkillScope.Shared,
			options.Limits);
	}

	private static byte[] ReadFileStable(
		string path,
		FileInfo before,
		string relativePath) {
		using var stream = new FileStream(
			path,
			FileMode.Open,
			FileAccess.Read,
			FileShare.Read,
			bufferSize: 0,
			options: FileOptions.SequentialScan);
		var content = new byte[before.Length];
		if (stream.ReadAtLeast(content, content.Length, throwOnEndOfStream: false) != content.Length || stream.ReadByte() != -1) {
			throw new LocalSkillScanChangedException(relativePath);
		}

		var after = new FileInfo(path);
		if (stream.Length != before.Length || after.Length != before.Length ||
			after.LastWriteTimeUtc != before.LastWriteTimeUtc) {
			throw new LocalSkillScanChangedException(relativePath);
		}

		return content;
	}

	private string ToPortableRelativePath(string root, string path) {
		var relative = Path.GetRelativePath(root, path);
		return PortablePath.NormalizeAndValidate(relative, options.Limits);
	}

	private static void EnsureWithinRoot(string root, string path) {
		var relative = Path.GetRelativePath(root, path);
		if (relative == ".." ||
			relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal) ||
			relative.StartsWith(".." + Path.AltDirectorySeparatorChar, StringComparison.Ordinal)) {
			throw new PortableLibraryValidationException(
				PortableLibraryErrorCode.Symlink,
				"A source entry escapes the approved directory root.",
				path);
		}
	}

	private static bool ReadExecutableBit(
		string path,
		string relativePath,
		ExecutableBitPolicy policy) {
		if (OperatingSystem.IsWindows()) {
			return ApplyExecutablePolicy(false, false, relativePath, policy);
		}

		try {
			var mode = File.GetUnixFileMode(path);
			return ApplyExecutablePolicy(
				available: true,
				(mode & (UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute)) != 0,
				relativePath,
				policy);
		} catch (PlatformNotSupportedException) {
			return ApplyExecutablePolicy(false, false, relativePath, policy);
		} catch (NotSupportedException) {
			return ApplyExecutablePolicy(false, false, relativePath, policy);
		} catch (UnauthorizedAccessException) {
			return ApplyExecutablePolicy(false, false, relativePath, policy);
		} catch (IOException) {
			return ApplyExecutablePolicy(false, false, relativePath, policy);
		}
	}

	private static bool ApplyExecutablePolicy(
		bool available,
		bool executable,
		string relativePath,
		ExecutableBitPolicy policy) =>
		policy switch {
			ExecutableBitPolicy.Ignore => false,
			ExecutableBitPolicy.PreserveWhenAvailable => available && executable,
			ExecutableBitPolicy.Require when available => executable,
			ExecutableBitPolicy.Require => throw new ExecutableMetadataUnavailableException(relativePath),
			_ => throw new ArgumentOutOfRangeException(nameof(policy)),
		};
}