using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace TenantLens.Services;

/// <summary>
/// The text error.log holds for a crash: each error's type, code and where in the code it happened. Messages are left
/// out, because an error from Microsoft Graph can quote tenant data such as a user's address or a group's name.
/// </summary>
public static class CrashReport
{
    public static string Format(Exception error, DateTime time, string version)
    {
        var text = new StringBuilder();
        text.Append(CultureInfo.InvariantCulture, $"{time:yyyy-MM-dd HH:mm:ss} Tenant Lens {version}").AppendLine();
        var seen = new HashSet<Exception>(ReferenceEqualityComparer.Instance);
        Append(text, error, 0, seen);
        return text.AppendLine().ToString();
    }

    private static void Append(StringBuilder text, Exception error, int depth, HashSet<Exception> seen)
    {
        // A cycle or a very deep chain must not stop the log from being written.
        if (depth > 10 || !seen.Add(error))
        {
            return;
        }

        var indent = new string(' ', depth * 2);
        text.Append(CultureInfo.InvariantCulture, $"{indent}{error.GetType().FullName} (0x{error.HResult:X8})").AppendLine();
        foreach (var line in (error.StackTrace ?? string.Empty).Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            text.Append(indent).Append("  ").AppendLine(line);
        }

        var inner = error is AggregateException all ? all.InnerExceptions : (IEnumerable<Exception>)(error.InnerException is { } one ? new[] { one } : System.Array.Empty<Exception>());
        foreach (var cause in inner)
        {
            text.Append(indent).AppendLine("Caused by:");
            Append(text, cause, depth + 1, seen);
        }
    }
}
