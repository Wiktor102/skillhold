using System.Collections.ObjectModel;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Skillhold.SyncCore;

/// <summary>
/// Scalar metadata extracted from a Markdown frontmatter block.  Values are kept as
/// strings intentionally: this parser never evaluates YAML tags, expressions, or
/// embedded content.
/// </summary>
public sealed class FrontmatterMetadata {
	public FrontmatterMetadata(IReadOnlyDictionary<string, string> values) {
		ArgumentNullException.ThrowIfNull(values);
		Values = new ReadOnlyDictionary<string, string>(
			new Dictionary<string, string>(values, StringComparer.OrdinalIgnoreCase));
	}

	public IReadOnlyDictionary<string, string> Values { get; }

	public string? Name => GetFirst("name", "title");

	public string? Description => GetFirst("description", "summary");

	public string? Get(string key) =>
		Values.TryGetValue(key, out var value) ? value : null;

	private string? GetFirst(params string[] keys) {
		foreach (var key in keys) {
			if (Values.TryGetValue(key, out var value)) {
				return value;
			}
		}

		return null;
	}
}

/// <summary>
/// Safe, scalar-only extraction of Markdown frontmatter. A value written over
/// several lines is returned as one line of text.
/// </summary>
public static partial class FrontmatterMetadataExtractor {
	private static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

	public static FrontmatterMetadata? Extract(
		ReadOnlySpan<byte> content,
		PortableLibraryLimits? limits = null) {
		limits ??= PortableLibraryLimits.Default;
		limits.Validate();

		if (content.Length > limits.MaxFrontmatterBytes) {
			return null;
		}

		string text;
		try {
			text = StrictUtf8.GetString(content);
		} catch (DecoderFallbackException) {
			return null;
		}

		if (text.Length > 0 && text[0] == '\ufeff') {
			text = text[1..];
		}

		var lines = text.Replace("\r\n", "\n", StringComparison.Ordinal)
			.Replace('\r', '\n')
			.Split('\n');
		if (lines.Length == 0 || !string.Equals(lines[0].Trim(), "---", StringComparison.Ordinal)) {
			return null;
		}

		var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
		var closed = false;
		int? fieldIndent = null;
		for (var index = 1; index < lines.Length; index++) {
			var line = lines[index].Trim();
			if (line is "---" or "...") {
				closed = true;
				break;
			}

			if (line.Length == 0 || line.StartsWith('#')) {
				continue;
			}

			var indent = Indent(lines[index]);
			fieldIndent ??= indent;
			var isBlock = BlockScalarHeader().IsMatch(line);
			if (indent > fieldIndent && !isBlock) {
				// Part of the value above, never a field.
				continue;
			}

			var colon = line.IndexOf(':');
			var key = colon < 0 ? string.Empty : line[..colon].Trim();
			var parts = new List<string>();
			if (!isBlock && colon >= 0 && line[(colon + 1)..].Trim() is { Length: > 0 } firstPart) {
				parts.Add(firstPart);
			}

			var startsOnNextLine = parts.Count == 0;
			var next = index + 1;
			for (; next < lines.Length; next++) {
				var part = lines[next].Trim();
				if (part.Length == 0) {
					continue;
				}

				if (Indent(lines[next]) <= indent || (!isBlock && part is "---" or "...")) {
					break;
				}

				var isComment = !isBlock && part[0] == '#' && !(parts.Count > 0 && parts[0][0] is '"' or '\'');
				if (!isComment) {
					parts.Add(part);
				}
			}

			if (isBlock) {
				// Block text can contain anything, including a `---` line.
				index = next - 1;
			}

			if (indent > fieldIndent || !IsSafeKey(key) || parts.Count == 0 ||
				(!isBlock && startsOnNextLine && NestedCollection().IsMatch(parts[0]))) {
				continue;
			}

			var rawValue = string.Join(' ', parts);
			var value = rawValue;
			if (isBlock ? ContainsUnsafeText(value) : !TryReadScalar(rawValue, out value)) {
				// Complex YAML values are deliberately ignored.  Treating a tag,
				// anchor, or collection as metadata would make this parser an
				// instruction/data execution boundary.
				continue;
			}

			if (value.Length > 16 * 1024) {
				continue;
			}

			values[key] = value;
			if (values.Count > 128) {
				return null;
			}
		}

		return closed ? new FrontmatterMetadata(values) : null;
	}

	public static FrontmatterMetadata? Extract(
		byte[] content,
		PortableLibraryLimits? limits = null) {
		ArgumentNullException.ThrowIfNull(content);
		return Extract(content.AsSpan(), limits);
	}

	public static FrontmatterMetadata? Extract(
		string content,
		PortableLibraryLimits? limits = null) {
		ArgumentNullException.ThrowIfNull(content);
		try {
			return Extract(StrictUtf8.GetBytes(content), limits);
		} catch (EncoderFallbackException) {
			return null;
		}
	}

	// Keep in step with findFrontmatterClose in the web editor.
	[GeneratedRegex("""^(?:[A-Za-z0-9_.-]+|"(?:[^"\\]|\\.)*"|'(?:[^']|'')*')\s*:\s*[|>](?:[+-]?[1-9]?|[1-9][+-]?)\s*(?:#.*)?$""")]
	private static partial Regex BlockScalarHeader();

	[GeneratedRegex("""^-(?:\s|$)|^[^"'].*:(?:\s|$)""")]
	private static partial Regex NestedCollection();

	private static int Indent(string line) {
		var indent = 0;
		foreach (var character in line) {
			if (character == ' ') {
				indent++;
			} else if (character == '\t') {
				indent += 8;
			} else {
				break;
			}
		}

		return indent;
	}

	private static bool IsSafeKey(string key) {
		foreach (var character in key) {
			if (char.IsLetterOrDigit(character) || character is '_' or '-' or '.') {
				continue;
			}

			return false;
		}

		return key.Length > 0;
	}

	private static bool TryReadScalar(string rawValue, out string value) {
		value = string.Empty;
		if (rawValue.StartsWith('!') || rawValue.StartsWith('&') || rawValue.StartsWith('*') ||
			rawValue.StartsWith('[') || rawValue.StartsWith('{') ||
			rawValue.StartsWith('|') || rawValue.StartsWith('>')) {
			return false;
		}

		if (rawValue.Length >= 2 && rawValue[0] == '"' && rawValue[^1] == '"') {
			try {
				value = (JsonSerializer.Deserialize(rawValue, LocalSyncJson.Default.String) ?? string.Empty).ReplaceLineEndings(" ");
				return !ContainsUnsafeText(value);
			} catch (JsonException) {
				return false;
			}
		}

		if (rawValue.Length >= 2 && rawValue[0] == '\'' && rawValue[^1] == '\'') {
			value = rawValue[1..^1].Replace("''", "'", StringComparison.Ordinal);
			return !ContainsUnsafeText(value);
		}

		value = rawValue;
		return !ContainsUnsafeText(value);
	}

	private static bool ContainsUnsafeText(string value) {
		foreach (var character in value) {
			if (char.IsControl(character) && character is not '\t') {
				return true;
			}
		}

		return false;
	}
}