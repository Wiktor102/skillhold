using System.Globalization;
using System.Numerics;
using System.Text.RegularExpressions;

namespace Skillhold.ReleaseTrust;

public static partial class ReleaseVersion
{
    public static bool IsUpgrade(string current, string target) => Compare(target, current) > 0;

    public static int Compare(string left, string right)
    {
        var a = Parse(left);
        var b = Parse(right);
        for (var i = 1; i <= 3; i++)
        {
            var result = BigInteger.Parse(a.Groups[i].Value, CultureInfo.InvariantCulture)
                .CompareTo(BigInteger.Parse(b.Groups[i].Value, CultureInfo.InvariantCulture));
            if (result != 0) return result;
        }
        var ap = a.Groups[4].Value;
        var bp = b.Groups[4].Value;
        if (ap.Length == 0 || bp.Length == 0)
            return ap.Length == bp.Length ? 0 : ap.Length == 0 ? 1 : -1;
        var aa = ap.Split('.');
        var bb = bp.Split('.');
        for (var i = 0; i < Math.Min(aa.Length, bb.Length); i++)
        {
            var an = aa[i].All(char.IsAsciiDigit);
            var bn = bb[i].All(char.IsAsciiDigit);
            var result = an && bn ? BigInteger.Parse(aa[i], NumberStyles.None, CultureInfo.InvariantCulture)
                .CompareTo(BigInteger.Parse(bb[i], NumberStyles.None, CultureInfo.InvariantCulture)) : an != bn ? an ? -1 : 1
                : StringComparer.Ordinal.Compare(aa[i], bb[i]);
            if (result != 0) return result;
        }
        return aa.Length.CompareTo(bb.Length);
    }

    private static Match Parse(string version)
    {
        var match = VersionPattern().Match(version ?? "");
        if (!match.Success || match.Groups[4].Value.Split('.').Any(part =>
            part.Length > 1 && part[0] == '0' && part.All(char.IsAsciiDigit)))
            throw new InvalidDataException("Automatic updates require a valid semantic version.");
        return match;
    }

    [GeneratedRegex(@"^(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)(?:-([0-9A-Za-z-]+(?:\.[0-9A-Za-z-]+)*))?$", RegexOptions.CultureInvariant)]
    private static partial Regex VersionPattern();
}
