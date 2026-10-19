using System.Globalization;
using System.Text.RegularExpressions;

namespace Skillhold.ReleaseTrust;

public static partial class WindowsPackageVersion {
	public static Version ToNumeric(string productVersion, int? developmentSequence = null) {
		var match = ProductPattern().Match(productVersion ?? "");
		if (!match.Success) throw new InvalidDataException("Windows packages support stable, rc.N and dev source versions only.");
		var major = Component(match.Groups[1].Value, 65534) + 1;
		var minor = Component(match.Groups[2].Value, 65535);
		var patch = Component(match.Groups[3].Value, 65535);
		int revision;
		if (match.Groups[4].Success) {
			if (developmentSequence is not null) throw new InvalidDataException("Development sequence is only valid for development packages.");
			revision = 10000 + Component(match.Groups[4].Value, 49999);
			if (revision == 10000) throw new InvalidDataException("Release candidates start at one.");
		} else if (match.Groups[5].Success) {
			if (developmentSequence is not (>= 1 and <= 9999))
				throw new InvalidDataException("Windows development packages require an explicit increasing sequence from 1 to 9999.");
			revision = developmentSequence.Value;
		} else {
			if (developmentSequence is not null && developmentSequence is not (>= 1 and <= 9999))
				throw new InvalidDataException("Development sequence must be from 1 to 9999.");
			revision = developmentSequence ?? 65535;
		}
		return new(major, minor, patch, revision);
	}

	private static int Component(string value, int maximum) {
		if (!int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var result) || result > maximum)
			throw new InvalidDataException("Product version exceeds the Windows package version range.");
		return result;
	}

	[GeneratedRegex(@"^(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)(?:-rc\.([1-9][0-9]*)|-dev\.([0-9A-Za-z-]+(?:\.[0-9A-Za-z-]+)*))?$", RegexOptions.CultureInvariant)]
	private static partial Regex ProductPattern();
}