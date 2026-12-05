using Tarvis.Setup;

namespace Tarvis.Core.Tests;

public sealed class SetupPackageNameTests
{
    [Theory]
    [InlineData("Tarvis.msi")]
    [InlineData("TARVIS-21.0.1-x64-beta.14.msi")]
    [InlineData("TARVIS (1).MSI")]
    [InlineData("Установка TARVIS.msi")]
    public void Preserves_original_source_filename(string name) => Assert.Equal(name, SetupWorkflow.ValidatePackageName(name));

    [Theory]
    [InlineData("../outside.msi")]
    [InlineData("..\\outside.msi")]
    [InlineData("C:\\outside.msi")]
    [InlineData("\\\\server\\outside.msi")]
    [InlineData("source:payload.msi")]
    [InlineData("package\".msi")]
    [InlineData("source\n.msi")]
    [InlineData("CON.msi")]
    [InlineData("NUL .msi")]
    [InlineData("com1.copy.msi")]
    [InlineData("LPT².msi")]
    [InlineData("CONOUT$.msi")]
    [InlineData("*.msi")]
    [InlineData("package.exe")]
    [InlineData(".msi")]
    public void Rejects_paths_streams_devices_and_non_packages(string name) =>
        Assert.Throws<SetupFailure>(() => SetupWorkflow.ValidatePackageName(name));

    [Fact]
    public void Rejects_oversized_source_name() =>
        Assert.Throws<SetupFailure>(() => SetupWorkflow.ValidatePackageName(new string('a', 125) + ".msi"));
}
