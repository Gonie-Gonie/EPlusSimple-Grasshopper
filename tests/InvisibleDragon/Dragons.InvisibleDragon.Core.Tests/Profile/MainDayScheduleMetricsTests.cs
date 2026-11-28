using System.Security.Cryptography;
using System.Text.Json;
using Dragons.InvisibleDragon.Profile;
using Dragons.UpstreamTracker;

namespace Dragons.InvisibleDragon.Tests.Profile;

public sealed class MainDayScheduleMetricsTests
{
    private sealed record MetricCase(string Id, DaySchedule Schedule, JsonElement Expected);

    [Fact]
    public void MatchesPinnedPythonMetrics()
    {
        using Stream stream = typeof(MainDayScheduleMetricsTests).Assembly
            .GetManifestResourceStream("DayScheduleMetricsOracle.json")
            ?? throw new FileNotFoundException("The pinned DaySchedule oracle is missing.");
        string fixtureHash = "sha256:" + Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();
        stream.Position = 0;
        using JsonDocument document = JsonDocument.Parse(stream);
        JsonElement fixture = document.RootElement;
        Assert.Equal("dragons.python-reference.day-schedule-metrics.v1", fixture.GetProperty("schema").GetString());
        JsonElement symbols = fixture.GetProperty("symbols");
        JsonElement grid = fixture.GetProperty("grid");
        MetricCase[] cases = fixture.GetProperty("cases").EnumerateArray().Select(item =>
        {
            string id = item.GetProperty("id").GetString()!;
            double[] values = item.GetProperty("values").Deserialize<double[]>()!;
            return new MetricCase(id, new DaySchedule(id, values, ScheduleType.Real), item.GetProperty("metrics"));
        }).ToArray();
        Assert.Equal(8, cases.Length);
        Assert.Equal(8, cases.Select(item => item.Id).Distinct(StringComparer.Ordinal).Count());
        Assert.Equal(13, symbols.EnumerateObject().Count());

        Check("DATA_INTERVAL", _ => DaySchedule.IntervalsPerHour, grid);
        Check("fixed_length", _ => DaySchedule.FixedLength, grid);
        Check("step_in_hours", _ => DaySchedule.Step.TotalHours, grid);
        Check("average", schedule => schedule.Average);
        Check("has_nonzero", schedule => schedule.HasNonzero);
        Check("has_positive", schedule => schedule.HasPositive);
        Check("integral", schedule => schedule.IntegralHours);
        Check("is_constant", schedule => schedule.IsConstant);
        Check("max", schedule => schedule.Maximum);
        Check("min", schedule => schedule.Minimum);
        Check("nonzero_hours", schedule => schedule.NonzeroHours);
        Check("positive_average", schedule => schedule.PositiveAverage);
        Check("positive_hours", schedule => schedule.PositiveHours);

        void Check<T>(string name, Func<DaySchedule, T> measure, JsonElement? shared = null) where T : struct
        {
            string symbol = "DaySchedule." + name;
            string symbolHash = symbols.GetProperty(symbol).GetString()!;
            string token = name.ToLowerInvariant().Replace('_', '-');
            string assertionId = $"profile-dayschedule-{token}-{symbolHash.AsSpan("sha256:".Length, 8)}";
            var observations = cases.Select(item =>
            {
                T python = (shared ?? item.Expected).GetProperty(name).Deserialize<T>();
                T native = measure(item.Schedule);
                Assert.Equal(python, native);
                return new { case_id = item.Id, python, native };
            }).ToArray();
            TrustedEvidenceRecorder.Record(
                assertionId,
                typeof(MainDayScheduleMetricsTests).FullName + "." + nameof(MatchesPinnedPythonMetrics),
                "not_applicable",
                new { upstream_symbol = symbol, upstream_symbol_sha256 = symbolHash, fixture_sha256 = fixtureHash, observations });
        }
    }
}
