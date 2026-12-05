using Tarvis.Setup;

namespace Tarvis.Core.Tests;

public sealed class SetupVersionInfoTests
{
    [Theory]
    [InlineData("20.9.9.99", "21.0.0.0", "Older")]
    [InlineData("21.0.0.0", "21.0.1.0", "Older")]
    [InlineData("21.0.0.0", "21.0.0.0", "Same")]
    [InlineData("21.0.0.99", "21.0.0.0", "Same")]
    [InlineData("21.0.0", "21.0.0.0", "Same")]
    [InlineData("21.0.1.14", "21.0.0.0", "Newer")]
    [InlineData("22.0.0.0", "21.9.9.0", "Newer")]
    public void Compares_numeric_product_version(string installed, string package, string relation)
    {
        var result = SetupVersionInfo.Compare(true, installed, package);
        Assert.Equal(relation, result.Relation.ToString());
        Assert.Equal(Version.Parse(installed).ToString(3), result.InstalledVersion);
    }

    [Theory]
    [InlineData(null)] [InlineData("")] [InlineData("21.0")] [InlineData("broken")] [InlineData("21.0.0-beta.14")]
    public void Unreadable_version_does_not_claim_an_upgrade(string? installed)
    {
        var result = SetupVersionInfo.Compare(true, installed, "21.0.0.0");
        Assert.Equal(SetupVersionRelation.Unknown, result.Relation);
        Assert.Null(result.InstalledVersion);
    }

    [Fact]
    public void Missing_installation_does_not_use_stale_version() =>
        Assert.Equal(SetupVersionRelation.Missing, SetupVersionInfo.Compare(false, "22.0.0.0", "21.0.0.0").Relation);
}
