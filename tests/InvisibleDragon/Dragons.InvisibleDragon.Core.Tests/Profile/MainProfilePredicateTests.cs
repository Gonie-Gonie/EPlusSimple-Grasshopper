using System.Globalization;
using System.IO.Compression;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using Dragons.UpstreamTracker;

namespace Dragons.InvisibleDragon.Tests.Profile;

public sealed class MainProfilePredicateTests
{
    [Fact]
    public void MatchesCurrentPythonPredicateCases()
    {
        using Stream stream = typeof(MainProfilePredicateTests).Assembly.GetManifestResourceStream("SchedulePredicateOracle.gz")
            ?? throw new FileNotFoundException("The active schedule predicate oracle is missing.");
        string fixtureHash = "sha256:" + Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();
        stream.Position = 0;
        using var gzip = new GZipStream(stream, CompressionMode.Decompress);
        using var document = JsonDocument.Parse(gzip);
        Assert.Equal("dragons.python-reference.schedule-predicates.v1", document.RootElement.GetProperty("schema").GetString());

        CultureInfo previous = CultureInfo.CurrentCulture;
        CultureInfo previousUi = CultureInfo.CurrentUICulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo("fr-FR");
            var tested = new HashSet<string>(StringComparer.Ordinal);
            foreach (JsonElement family in document.RootElement.GetProperty("families").EnumerateArray())
            {
                string level = family.GetProperty("name").GetString()!;
                Type suite = level switch
                {
                    "DaySchedule" => typeof(DayScheduleOperationsOracleParityTests),
                    "RuleSet" => typeof(RuleSetOperationsOracleParityTests),
                    "Schedule" => typeof(ScheduleOperationsOracleParityTests),
                    _ => throw new InvalidDataException("Unknown schedule level " + level),
                };
                // The three historical test classes are source-hash-bound. Reuse their native
                // case executors without modifying those pinned files or replaying old outputs.
                MethodInfo validator = suite.GetMethod(
                    "AssertOperationCase", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.DeclaredOnly,
                    binder: null, types: [typeof(JsonElement)], modifiers: null)
                    ?? throw new MissingMethodException(suite.FullName, "AssertOperationCase");
                Assert.Same(suite.GetNestedType("CaseEvidence", BindingFlags.NonPublic), validator.ReturnType);
                var evaluate = validator.CreateDelegate<Func<JsonElement, object>>();
                int caseCount = 0;
                foreach (JsonElement entry in family.GetProperty("symbols").EnumerateArray())
                {
                    string name = entry.GetProperty("name").GetString()!;
                    Assert.True(tested.Add(name));
                    string symbolHash = entry.GetProperty("upstream_sha256").GetString()!;
                    JsonElement[] observations = entry.GetProperty("cases").EnumerateArray().Select(input =>
                    {
                        Assert.Equal(name, input.GetProperty("symbol").GetString());
                        Assert.False(input.TryGetProperty("expected_dotnet", out _));
                        JsonElement measured = JsonSerializer.SerializeToElement(evaluate(input));
                        Assert.Equal(name, measured.GetProperty("Symbol").GetString());
                        Assert.Equal(input.GetProperty("id").GetString(), measured.GetProperty("CaseId").GetString());
                        Assert.Equal(JsonValueKind.Null, measured.GetProperty("RegisteredAdaptation").ValueKind);
                        return measured;
                    }).ToArray();
                    Assert.NotEmpty(observations);
                    caseCount += observations.Length;
                    string member = name.Split('.')[1].Trim('_').Replace('_', '-');
                    string id = $"profile-{level.ToLowerInvariant()}-{member}-{symbolHash.AsSpan("sha256:".Length, 8)}";
                    TrustedEvidenceRecorder.Record(id, typeof(MainProfilePredicateTests).FullName + "." + nameof(MatchesCurrentPythonPredicateCases),
                        "not_applicable", new { upstream_symbol = name, upstream_symbol_sha256 = symbolHash, fixture_sha256 = fixtureHash, observations });
                }
                Assert.Equal(level == "Schedule" ? 92 : 82, caseCount);
            }
            Assert.Equal(50, tested.Count);
        }
        finally
        {
            CultureInfo.CurrentCulture = previous;
            CultureInfo.CurrentUICulture = previousUi;
        }
    }
}
