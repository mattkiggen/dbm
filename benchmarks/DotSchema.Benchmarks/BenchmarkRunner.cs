using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;

namespace DotSchema.Benchmarks;

public sealed record BenchmarkResult(
    string Name,
    string Category,
    int UnitCount,
    string UnitLabel,
    int WarmupIterations,
    int MeasuredIterations,
    double MedianMs,
    double MinMs,
    double MaxMs,
    double MeanMs,
    double OpsPerSec,
    double IterationsPerSec,
    long MedianAllocatedBytes,
    long MinAllocatedBytes,
    long MaxAllocatedBytes);

public sealed class BenchmarkSuiteRunner
{
    private readonly List<BenchmarkResult> _results = [];

    public IReadOnlyList<BenchmarkResult> Results => _results;

    public BenchmarkResult RunSync(
        string name,
        string category,
        int unitCount,
        string unitLabel,
        int warmupIterations,
        int measuredIterations,
        Action? iterationSetup,
        Action action,
        Action? iterationCleanup = null)
    {
        for (var i = 0; i < warmupIterations; i++)
        {
            iterationSetup?.Invoke();
            try
            {
                action();
            }
            finally
            {
                iterationCleanup?.Invoke();
            }
        }

        ForceGc();

        var durations = new double[measuredIterations];
        var allocations = new long[measuredIterations];

        for (var i = 0; i < measuredIterations; i++)
        {
            iterationSetup?.Invoke();
            try
            {
                var allocBefore = GC.GetAllocatedBytesForCurrentThread();
                var tsBefore = Stopwatch.GetTimestamp();

                action();

                var elapsedMs = Stopwatch.GetElapsedTime(tsBefore).TotalMilliseconds;
                var allocAfter = GC.GetAllocatedBytesForCurrentThread();

                durations[i] = elapsedMs;
                allocations[i] = Math.Max(0L, allocAfter - allocBefore);
            }
            finally
            {
                iterationCleanup?.Invoke();
            }
        }

        return RecordResult(name, category, unitCount, unitLabel, warmupIterations, measuredIterations, durations, allocations);
    }

    public async Task<BenchmarkResult> RunAsync(
        string name,
        string category,
        int unitCount,
        string unitLabel,
        int warmupIterations,
        int measuredIterations,
        Func<Task>? iterationSetup,
        Func<Task> action,
        Func<Task>? iterationCleanup = null)
    {
        for (var i = 0; i < warmupIterations; i++)
        {
            if (iterationSetup is not null)
            {
                await iterationSetup().ConfigureAwait(false);
            }

            try
            {
                await action().ConfigureAwait(false);
            }
            finally
            {
                if (iterationCleanup is not null)
                {
                    await iterationCleanup().ConfigureAwait(false);
                }
            }
        }

        ForceGc();

        var durations = new double[measuredIterations];
        var allocations = new long[measuredIterations];

        for (var i = 0; i < measuredIterations; i++)
        {
            if (iterationSetup is not null)
            {
                await iterationSetup().ConfigureAwait(false);
            }

            try
            {
                var allocBefore = GC.GetTotalAllocatedBytes(precise: true);
                var tsBefore = Stopwatch.GetTimestamp();

                await action().ConfigureAwait(false);

                var elapsedMs = Stopwatch.GetElapsedTime(tsBefore).TotalMilliseconds;
                var allocAfter = GC.GetTotalAllocatedBytes(precise: true);

                durations[i] = elapsedMs;
                allocations[i] = Math.Max(0L, allocAfter - allocBefore);
            }
            finally
            {
                if (iterationCleanup is not null)
                {
                    await iterationCleanup().ConfigureAwait(false);
                }
            }
        }

        return RecordResult(name, category, unitCount, unitLabel, warmupIterations, measuredIterations, durations, allocations);
    }

    private BenchmarkResult RecordResult(
        string name,
        string category,
        int unitCount,
        string unitLabel,
        int warmupIterations,
        int measuredIterations,
        double[] durations,
        long[] allocations)
    {
        Array.Sort(durations);
        Array.Sort(allocations);

        var medianMs = ComputeMedian(durations);
        var minMs = durations[0];
        var maxMs = durations[^1];
        var meanMs = durations.Average();

        var medianAlloc = ComputeMedian(allocations);
        var minAlloc = allocations[0];
        var maxAlloc = allocations[^1];

        var safeMedianSec = Math.Max(medianMs / 1000.0, 1e-9);
        var opsPerSec = unitCount / safeMedianSec;
        var iterPerSec = 1.0 / safeMedianSec;

        var result = new BenchmarkResult(
            Name: name,
            Category: category,
            UnitCount: unitCount,
            UnitLabel: unitLabel,
            WarmupIterations: warmupIterations,
            MeasuredIterations: measuredIterations,
            MedianMs: Math.Round(medianMs, 4),
            MinMs: Math.Round(minMs, 4),
            MaxMs: Math.Round(maxMs, 4),
            MeanMs: Math.Round(meanMs, 4),
            OpsPerSec: Math.Round(opsPerSec, 2),
            IterationsPerSec: Math.Round(iterPerSec, 4),
            MedianAllocatedBytes: medianAlloc,
            MinAllocatedBytes: minAlloc,
            MaxAllocatedBytes: maxAlloc);

        _results.Add(result);
        Console.WriteLine(string.Create(
            CultureInfo.InvariantCulture,
            $"  [ok] {name,-48} median={result.MedianMs,10:F3} ms | {result.OpsPerSec,13:N1} {unitLabel,-13} | alloc={FormatBytes(result.MedianAllocatedBytes),11}"));

        return result;
    }

    public void PrintSummaryTable()
    {
        Console.WriteLine();
        Console.WriteLine("| Benchmark | Median (ms) | Min (ms) | Ops/sec | Unit | Alloc (bytes) | Alloc (human) |");
        Console.WriteLine("|---|---:|---:|---:|---|---:|---:|");
        foreach (var r in _results)
        {
            Console.WriteLine(string.Create(
                CultureInfo.InvariantCulture,
                $"| `{r.Name}` | {r.MedianMs:F3} | {r.MinMs:F3} | {r.OpsPerSec:N1} | {r.UnitLabel} | {r.MedianAllocatedBytes:N0} | {FormatBytes(r.MedianAllocatedBytes)} |"));
        }
    }

    public void WriteJsonReport(string outputPath, string? gitCommit)
    {
        var fullPath = Path.GetFullPath(outputPath);
        var dir = Path.GetDirectoryName(fullPath);
        if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
        {
            Directory.CreateDirectory(dir);
        }

        using var stream = new FileStream(fullPath, FileMode.Create, FileAccess.Write, FileShare.None);
        using var writer = new Utf8JsonWriter(stream, new JsonWriterOptions { Indented = true });

        writer.WriteStartObject();
        writer.WriteString("timestampUtc", DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture));
        if (!string.IsNullOrEmpty(gitCommit))
        {
            writer.WriteString("gitCommit", gitCommit);
        }

        writer.WriteStartObject("environment");
        writer.WriteString("osDescription", RuntimeInformation.OSDescription);
        writer.WriteString("osArchitecture", RuntimeInformation.OSArchitecture.ToString());
        writer.WriteString("processArchitecture", RuntimeInformation.ProcessArchitecture.ToString());
        writer.WriteString("frameworkDescription", RuntimeInformation.FrameworkDescription);
        writer.WriteNumber("processorCount", Environment.ProcessorCount);
        writer.WriteEndObject();

        writer.WriteStartArray("benchmarks");
        foreach (var r in _results)
        {
            writer.WriteStartObject();
            writer.WriteString("name", r.Name);
            writer.WriteString("category", r.Category);
            writer.WriteNumber("unitCount", r.UnitCount);
            writer.WriteString("unitLabel", r.UnitLabel);
            writer.WriteNumber("warmupIterations", r.WarmupIterations);
            writer.WriteNumber("measuredIterations", r.MeasuredIterations);
            writer.WriteNumber("medianMs", r.MedianMs);
            writer.WriteNumber("minMs", r.MinMs);
            writer.WriteNumber("maxMs", r.MaxMs);
            writer.WriteNumber("meanMs", r.MeanMs);
            writer.WriteNumber("opsPerSec", r.OpsPerSec);
            writer.WriteNumber("iterationsPerSec", r.IterationsPerSec);
            writer.WriteNumber("medianAllocatedBytes", r.MedianAllocatedBytes);
            writer.WriteNumber("minAllocatedBytes", r.MinAllocatedBytes);
            writer.WriteNumber("maxAllocatedBytes", r.MaxAllocatedBytes);
            writer.WriteEndObject();
        }

        writer.WriteEndArray();
        writer.WriteEndObject();
        writer.Flush();
    }

    private static double ComputeMedian(double[] sorted)
    {
        var mid = sorted.Length / 2;
        return sorted.Length % 2 == 1
            ? sorted[mid]
            : (sorted[mid - 1] + sorted[mid]) * 0.5;
    }

    private static long ComputeMedian(long[] sorted)
    {
        var mid = sorted.Length / 2;
        return sorted.Length % 2 == 1
            ? sorted[mid]
            : (sorted[mid - 1] + sorted[mid]) / 2L;
    }

    private static void ForceGc()
    {
        GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, blocking: true, compacting: true);
        GC.WaitForPendingFinalizers();
        GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, blocking: true, compacting: true);
    }

    public static string FormatBytes(long bytes)
    {
        if (bytes < 1024)
        {
            return string.Create(CultureInfo.InvariantCulture, $"{bytes} B");
        }

        if (bytes < 1024 * 1024)
        {
            return string.Create(CultureInfo.InvariantCulture, $"{bytes / 1024.0:F1} KB");
        }

        return string.Create(CultureInfo.InvariantCulture, $"{bytes / (1024.0 * 1024.0):F2} MB");
    }
}
