using System.Globalization;

internal static class BenchmarkReport
{
    internal static string Summary(IReadOnlyList<string> failures, double seconds)
    {
        var result = FormattableString.Invariant(
            $"\nResult: {(failures.Count == 0 ? "PASS" : "FAIL")} | Harness total, excluding build: {seconds:F2} s");
        foreach (var failure in failures)
            result += $"\n  - {failure}";
        return result;
    }

    internal static string Measurement(string name, double medianMs, double p95Ms, long medianBytes, long maxBytes,
        long? sourceBytes, double? medianRatio, double? maxRatio, double? timeBudget, double? allocationCeiling)
    {
        var culture = CultureInfo.InvariantCulture;
        var status = timeBudget is not null && p95Ms > timeBudget ||
                     allocationCeiling is not null && maxRatio > allocationCeiling ? "FAIL" :
                     timeBudget is not null || allocationCeiling is not null ? "PASS" : "INFO";
        var result = FormattableString.Invariant(
            $"  [{status}] {name,-34} {medianMs,9:N2} / {p95Ms,9:N2} ms   {medianBytes / (1024.0 * 1024),9:N2} MiB");
        result += FormattableString.Invariant($"\n         Allocated: {medianBytes:N0} / {maxBytes:N0} B");
        if (sourceBytes is not null)
        {
            result += FormattableString.Invariant(
                $" | Source: {sourceBytes:N0} B | B/source: {medianRatio:N2} / {maxRatio:N2}");
            if (allocationCeiling is not null)
                result += $" (limit {allocationCeiling.Value.ToString("N2", culture)} B/B)";
        }
        if (timeBudget is not null)
            result += FormattableString.Invariant($" | p95 limit: {timeBudget:N0} ms");
        return result;
    }

    internal static string CompletionQuery(string name, int count, double medianUs, double maxUs,
        double medianBytes, double maxBytes, int results, double ceiling)
    {
        var status = maxBytes > ceiling ? "FAIL" : "PASS";
        return FormattableString.Invariant(
            $"  [{status}] {name} ({count:N0} queries, {results:N0} results)\n         Time: {medianUs:N2} / {maxUs:N2} us/query | Allocated: {medianBytes:N2} / {maxBytes:N2} B/query (limit {ceiling:N2})");
    }
}
