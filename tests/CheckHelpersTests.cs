using System.Text.Json;
using TenantLens.Services;
using Xunit;

namespace TenantLens.Tests;

/// <summary>The storage helpers shared by the Tenant check and the User checker.</summary>
public sealed class CheckHelpersTests
{
    [Theory]
    [InlineData(0, "0 bytes")]
    [InlineData(1023, "1,023 bytes")]
    [InlineData(1536, "1.5 KB")]
    [InlineData(10_485_760, "10 MB")]
    [InlineData(1_099_511_627_776, "1 TB")]
    [InlineData(1_649_267_441_664, "1.5 TB")]
    public void Size_shows_bytes_in_the_largest_whole_unit(long bytes, string expected)
    {
        Assert.Equal(expected, CheckHelpers.Size(bytes));
    }

    [Theory]
    [InlineData(899, 1000, 89)]
    [InlineData(8999, 10000, 89)]
    [InlineData(900, 1000, 90)]
    [InlineData(1000, 1000, 100)]
    public void Percent_rounds_down_so_a_share_just_under_the_limit_never_shows_as_reaching_it(long used, long total, int expected)
    {
        Assert.Equal(expected, CheckHelpers.Percent(used, total));
    }

    [Theory]
    [InlineData("""{"quota":{"total":1000,"used":250}}""", 250L, 1000L)]
    [InlineData("""{"quota":{"total":0,"used":250}}""", null, null)]
    [InlineData("""{"quota":{"used":250}}""", null, null)]
    [InlineData("""{"id":"drive"}""", null, null)]
    public void Quota_needs_a_storage_limit(string json, long? used, long? total)
    {
        using var document = JsonDocument.Parse(json);

        var quota = CheckHelpers.Quota(document.RootElement);

        Assert.Equal(used, quota?.Used);
        Assert.Equal(total, quota?.Total);
    }

    [Fact]
    public void The_warning_share_shows_as_a_whole_percentage()
    {
        Assert.Equal("90%", CheckHelpers.StorageWarningPercent);
    }
}
