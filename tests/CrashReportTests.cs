using System;
using System.Net.Http;
using TenantLens.Services;
using Xunit;

namespace TenantLens.Tests;

public class CrashReportTests
{
    private static Exception Thrown(Func<Exception> make)
    {
        try
        {
            throw make();
        }
        catch (Exception ex)
        {
            return ex;
        }
    }

    [Fact]
    public void The_log_holds_types_codes_and_stack_but_never_messages()
    {
        var inner = Thrown(() => new HttpRequestException("403 Access denied for jane.doe@contoso.com"));
        var outer = Thrown(() => new InvalidOperationException("Group 'Finance secrets' failed", inner));

        var text = CrashReport.Format(outer, new DateTime(2026, 12, 13, 10, 0, 0), "1.0.0");

        Assert.StartsWith("2026-12-13 10:00:00 Tenant Lens 1.0.0", text, StringComparison.Ordinal);
        Assert.Contains("System.InvalidOperationException (0x80131509)", text, StringComparison.Ordinal);
        Assert.Contains("Caused by:", text, StringComparison.Ordinal);
        Assert.Contains("System.Net.Http.HttpRequestException", text, StringComparison.Ordinal);
        Assert.Contains(nameof(Thrown), text, StringComparison.Ordinal);
        Assert.DoesNotContain("jane.doe", text, StringComparison.Ordinal);
        Assert.DoesNotContain("Finance", text, StringComparison.Ordinal);
    }

    [Fact]
    public void Every_error_inside_an_aggregate_is_listed()
    {
        var error = new AggregateException(new TimeoutException("a@contoso.com"), new FormatException("b@contoso.com"));

        var text = CrashReport.Format(error, DateTime.Now, "1.0.0");

        Assert.Contains("System.TimeoutException", text, StringComparison.Ordinal);
        Assert.Contains("System.FormatException", text, StringComparison.Ordinal);
        Assert.DoesNotContain("contoso", text, StringComparison.Ordinal);
    }
}
