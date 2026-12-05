using System.Globalization;
using System.Text.Json;
using Tarvis.Admin;
using Tarvis.Core;

namespace Tarvis.Core.Tests;

public sealed class DataSizeTests
{
    [Theory]
    [InlineData(0L, "0 Б")]
    [InlineData(1L, "1 Б")]
    [InlineData(1023L, "1023 Б")]
    [InlineData(1024L, "1 КБ")]
    [InlineData(1536L, "1,5 КБ")]
    [InlineData(1048575L, "1 МБ")]
    [InlineData(1048576L, "1 МБ")]
    [InlineData(1073741824L, "1 ГБ")]
    [InlineData(6301247056L, "5,87 ГБ")]
    [InlineData(4539763893L, "4,23 ГБ")]
    [InlineData(1099511627776L, "1 ТБ")]
    [InlineData(1125899906842624L, "1 ПБ")]
    [InlineData(1152921504606846976L, "1 ЭБ")]
    [InlineData(long.MaxValue, "8 ЭБ")]
    [InlineData(-1L, "—")]
    public void ChoosesReadableUnitsWithoutOverflow(long bytes, string expected) =>
        Assert.Equal(expected, DataSize.Format(bytes, CultureInfo.GetCultureInfo("ru-RU")));

    [Fact]
    public void RespectsDecimalSeparator() =>
        Assert.Equal("1.5 КБ", DataSize.Format(1536, CultureInfo.InvariantCulture));

    [Fact]
    public void ClientListDetailsAndPeriodHistoryUseScaledCounters()
    {
        var period = new { down = 6301247056L, up = 4539763893L };
        var client = new { password = AdminTests.ClientPassword, label = "Test client", ports = "56000,56001,9000",
            status = "active", down_bytes = period.down, up_bytes = period.up,
            traffic = new { today = period, week = period, month = period, all = period } };
        var reply = AdminReply.Parse(AdminTests.Response(client), AdminOperation.List(), AdminTests.Access().MainPassword);
        foreach (string text in new[] { reply.DescribeClients(AdminTests.Access()).Single(),
            reply.Describe(reply.Clients[0], AdminTests.Access()), reply.DescribeHistory(reply.Clients[0], AdminTests.Access()) })
        {
            Assert.Contains("ГБ", text);
            Assert.DoesNotContain("6301247056", text);
            Assert.DoesNotContain("4539763893", text);
        }
        Assert.Contains("Сегодня:", reply.Clients[0].Traffic);
        Assert.Contains("ГБ /", reply.Clients[0].Traffic);
        Assert.Equal(period.down, reply.Clients[0].DownBytes);
        Assert.Equal(period.up, reply.Clients[0].UpBytes);
    }

    [Fact]
    public void BackupSizesUseTheSameUnits()
    {
        Assert.Contains("1 ТБ", new AdminBackupInfo { Id = "test", Bytes = 1L << 40 }.Describe());
        Assert.Contains("1 ПБ", new AdminBackupStatus { Bytes = 1L << 50 }.Describe());
    }
}
