using System.Text.Json;
using Tarvis.Core;

namespace Tarvis.Core.Tests;

public sealed class WindowsDeviceMetadataTests
{
    [Fact] public void MetadataHasOnlyGenericNamePlatformVersionsAndArchitecture()
    {
        using var document = JsonDocument.Parse(WindowsDeviceMetadata.Create()); var value = document.RootElement;
        Assert.Equal(new[] { "app_version", "arch", "name", "os_version", "platform" }, value.EnumerateObject().Select(x => x.Name).OrderBy(x => x));
        Assert.Equal("Windows", value.GetProperty("name").GetString()); Assert.Equal("windows", value.GetProperty("platform").GetString());
        Assert.True(Version.TryParse(value.GetProperty("os_version").GetString(), out _));
        Assert.Contains(value.GetProperty("arch").GetString(), new[] { "x64", "arm64", "x86", "arm", "wasm", "s390x", "loongarch64", "ppc64le", "armv6", "riscv64" });
        string version = value.GetProperty("app_version").GetString()!;
        Assert.True(Version.TryParse(version.Split('-')[0], out _)); Assert.InRange(version.Length, 1, 32);
    }
}
