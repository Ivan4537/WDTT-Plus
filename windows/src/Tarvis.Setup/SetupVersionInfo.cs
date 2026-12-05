namespace Tarvis.Setup;

internal enum SetupVersionRelation { Missing, Unknown, Older, Same, Newer }

internal sealed record SetupVersionInfo(SetupVersionRelation Relation, string? InstalledVersion)
{
    internal static SetupVersionInfo Compare(bool installed, string? installedVersion, string packageVersion)
    {
        if (!Version.TryParse(packageVersion, out var package) || package.Build < 0)
            throw new ArgumentException("Invalid package version.", nameof(packageVersion));
        if (!installed) return new(SetupVersionRelation.Missing, null);
        if (!Version.TryParse(installedVersion, out var current) || current.Build < 0)
            return new(SetupVersionRelation.Unknown, null);
        // Windows Installer compares the three numeric product-version parts.
        // The file revision is a build detail, not a newer product release.
        int comparison = new Version(current.Major, current.Minor, current.Build)
            .CompareTo(new Version(package.Major, package.Minor, package.Build));
        return new(comparison < 0 ? SetupVersionRelation.Older : comparison > 0 ? SetupVersionRelation.Newer : SetupVersionRelation.Same,
            current.ToString(3));
    }
}
