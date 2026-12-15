using Xunit;

namespace SupplierSelectionDSS.Tests.Integration;

/// <summary>
/// Skips live demo database verification cleanly when DSS_DEMO_CONNECTION_STRING is not configured.
/// Prevents false-positive Pass results on machines or pipelines without a seeded demo database.
/// </summary>
[AttributeUsage(AttributeTargets.Method, AllowMultiple = false)]
public sealed class DemoDatabaseFactAttribute : FactAttribute
{
    public DemoDatabaseFactAttribute()
    {
        var connStr = Environment.GetEnvironmentVariable("DSS_DEMO_CONNECTION_STRING");
        if (string.IsNullOrWhiteSpace(connStr))
        {
            Skip = "Skipped: DSS_DEMO_CONNECTION_STRING is not set.";
        }
    }
}
