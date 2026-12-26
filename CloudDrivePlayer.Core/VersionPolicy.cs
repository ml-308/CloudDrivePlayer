using System.Text.RegularExpressions;

namespace CloudDrivePlayer.Core;

public static partial class VersionPolicy
{
    private sealed record SemanticVersion(int Major, int Minor, int Patch, string[] PreRelease) : IComparable<SemanticVersion>
    {
        public int CompareTo(SemanticVersion? other)
        {
            if (other is null) return 1;
            var core = Major.CompareTo(other.Major);
            if (core == 0) core = Minor.CompareTo(other.Minor);
            if (core == 0) core = Patch.CompareTo(other.Patch);
            if (core != 0) return core;
            if (PreRelease.Length == 0 || other.PreRelease.Length == 0) return PreRelease.Length == other.PreRelease.Length ? 0 : PreRelease.Length == 0 ? 1 : -1;
            for (var i = 0; i < Math.Min(PreRelease.Length, other.PreRelease.Length); i++)
            {
                var leftNumeric = int.TryParse(PreRelease[i], out var left);
                var rightNumeric = int.TryParse(other.PreRelease[i], out var right);
                var compare = leftNumeric && rightNumeric ? left.CompareTo(right) : leftNumeric ? -1 : rightNumeric ? 1 : string.CompareOrdinal(PreRelease[i], other.PreRelease[i]);
                if (compare != 0) return compare;
            }
            return PreRelease.Length.CompareTo(other.PreRelease.Length);
        }
    }

    [GeneratedRegex(@"^[vV]?(0|[1-9]\d*)\.(0|[1-9]\d*)\.(0|[1-9]\d*)(?:-([0-9A-Za-z-]+(?:\.[0-9A-Za-z-]+)*))?(?:\+[0-9A-Za-z-]+(?:\.[0-9A-Za-z-]+)*)?$")]
    private static partial Regex SemVerPattern();

    private static bool TryParse(string value, out SemanticVersion version)
    {
        version = new SemanticVersion(0, 0, 0, Array.Empty<string>());
        var match = SemVerPattern().Match(value.Trim());
        if (!match.Success || !int.TryParse(match.Groups[1].Value, out var major) || !int.TryParse(match.Groups[2].Value, out var minor) || !int.TryParse(match.Groups[3].Value, out var patch)) return false;
        version = new SemanticVersion(major, minor, patch, match.Groups[4].Success ? match.Groups[4].Value.Split('.') : Array.Empty<string>());
        return true;
    }

    public static bool IsValid(string value) => TryParse(value, out _);

    public static bool IsNewer(string candidate, string current) => TryParse(candidate, out var remote) && TryParse(current, out var local) && remote.CompareTo(local) > 0;

    public static bool ShouldPrompt(AppSettings settings, UpdateManifest manifest, string currentVersion)
    {
        var httpsLinks = Uri.TryCreate(manifest.ReleasePage, UriKind.Absolute, out var release) && release.Scheme == Uri.UriSchemeHttps && Uri.TryCreate(manifest.DownloadPage, UriKind.Absolute, out var download) && download.Scheme == Uri.UriSchemeHttps;
        var integrity = manifest.Sha256 is { Length: 64 } hash && hash.All(Uri.IsHexDigit);
        var validVersions = IsValid(manifest.Version) && IsValid(manifest.MinimumSupportedVersion) && IsValid(currentVersion);
        return httpsLinks && integrity && validVersions && IsNewer(manifest.Version, currentVersion) && !IsNewer(manifest.MinimumSupportedVersion, currentVersion) && !string.Equals(settings.IgnoredVersion, manifest.Version, StringComparison.OrdinalIgnoreCase);
    }
}
