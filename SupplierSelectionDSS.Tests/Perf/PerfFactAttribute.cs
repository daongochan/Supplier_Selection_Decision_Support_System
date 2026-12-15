using System;
using Xunit;

namespace SupplierSelectionDSS.Tests.Perf;

/// <summary>
/// Marks performance benchmark facts so non-perf runs accurately report them as Skipped
/// unless DSS_RUN_PERF=1 (or true) is configured.
/// </summary>
[AttributeUsage(AttributeTargets.Method, AllowMultiple = false)]
public sealed class PerfFactAttribute : FactAttribute
{
    public PerfFactAttribute()
    {
        var flag = Environment.GetEnvironmentVariable("DSS_RUN_PERF");
        var enabled = string.Equals(flag, "1", StringComparison.OrdinalIgnoreCase)
            || string.Equals(flag, "true", StringComparison.OrdinalIgnoreCase);

        if (!enabled)
        {
            Skip = "Performance benchmarks are disabled by default. Set DSS_RUN_PERF=1 and DSS_PERF_CONNECTION_STRING (or DSS_TEST_SQL_SERVER) to execute.";
        }
    }
}
