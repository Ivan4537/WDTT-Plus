using Tarvis.Core;

namespace Tarvis.Core.Tests;

public sealed class RuntimeContractTests
{
    [Theory]
    [InlineData("WDTT_RUNTIME_V1|current|development|startup=1|proxy=1", true)]
    [InlineData("WDTT_RUNTIME_V1|19|development|startup=1|proxy=1", false)]
    [InlineData("WDTT_RUNTIME_V2|current|development|startup=1|proxy=1", false)]
    [InlineData("WDTT_RUNTIME_V1|current|development|startup=2|proxy=1", false)]
    [InlineData("WDTT_RUNTIME_V1|current|development|startup=1|proxy=2", false)]
    [InlineData("WDTT_RUNTIME_V1|current||startup=1|proxy=1", false)]
    [InlineData("WDTT_RUNTIME_V1|current|development|startup=1|proxy=1|extra", false)]
    [InlineData("secret WDTT_RUNTIME_V1|current|development|startup=1|proxy=1", false)]
    public void RejectsUnsupportedRuntimeBeforeSendingSecrets(string input, bool accepted) =>
        Assert.Equal(accepted, RuntimeContract.IsCompatible(input.Replace("|current|", "|" + RuntimeContract.Version + "|", StringComparison.Ordinal)));
}
