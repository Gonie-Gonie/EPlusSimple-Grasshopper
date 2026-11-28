using System.Globalization;
using System.IO.Compression;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using Dragons.UpstreamTracker;

namespace Dragons.InvisibleDragon.Tests.Profile;

public sealed class CurrentProfileCasesTests
{
    [Fact]
    public void MatchesCurrentCoreAndArithmeticCases()
    {
        using Stream stream = typeof(CurrentProfileCasesTests).Assembly.GetManifestResourceStream("CurrentProfileCoreArithmetic.gz")
            ?? throw new FileNotFoundException("The current Python profile cases are missing.");
        string fixtureHash = "sha256:" + Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();
        stream.Position = 0;
        using var gzip = new GZipStream(stream, CompressionMode.Decompress);
        using JsonDocument document = JsonDocument.Parse(gzip);
        Assert.Equal("dragons.python-reference.profile-core-and-arithmetic.v1",
            document.RootElement.GetProperty("schema").GetString());

        CultureInfo previous = CultureInfo.CurrentCulture;
        CultureInfo previousUi = CultureInfo.CurrentUICulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo("fr-FR");
            var covered = new HashSet<string>(StringComparer.Ordinal);
            foreach (JsonElement group in document.RootElement.GetProperty("groups").EnumerateArray())
            {
                Func<JsonElement, object> run = group.GetProperty("name").GetString() switch
                {
                    "day_schedule_core" => BoundCaseExecutor(typeof(DayScheduleCoreOracleParityTests)),
                    "rule_set_core" => BoundCaseExecutor(typeof(RuleSetCoreParityTests)),
                    "profile_residual" => BoundCaseExecutor(typeof(ProfileResidualOracleParityTests)),
                    "schedule_core" => DirectExecutor(typeof(ScheduleCoreOracleParityTests), "ExecuteCase", "NativeObservation"),
                    "day_schedule_operations" => DirectExecutor(typeof(DayScheduleOperationsOracleParityTests), "AssertOperationCase", "CaseEvidence"),
                    "rule_set_operations" => DirectExecutor(typeof(RuleSetOperationsOracleParityTests), "AssertOperationCase", "CaseEvidence"),
                    "schedule_operations" => DirectExecutor(typeof(ScheduleOperationsOracleParityTests), "AssertOperationCase", "CaseEvidence"),
                    string unknown => throw new InvalidDataException("Unknown profile suite " + unknown),
                    null => throw new InvalidDataException("Missing profile suite name."),
                };
                foreach (JsonElement symbol in group.GetProperty("symbols").EnumerateArray())
                {
                    string name = symbol.GetProperty("name").GetString()!;
                    Assert.True(covered.Add(name));
                    string hash = symbol.GetProperty("symbol_sha256").GetString()!;
                    var observations = new List<object>();
                    var executed = new HashSet<string>(StringComparer.Ordinal);
                    foreach (JsonElement item in symbol.GetProperty("cases").EnumerateArray())
                    {
                        string id = item.GetProperty("id").GetString()!;
                        Assert.True(executed.Add(id));
                        Assert.Equal(name, item.GetProperty("symbol").GetString());
                        object native = run(item);
                        observations.Add(new { id, native });
                    }
                    Assert.NotEmpty(observations);
                    string slug = name.Replace("__", "", StringComparison.Ordinal).Replace('.', '-').Replace('_', '-').ToLowerInvariant();
                    TrustedEvidenceRecorder.Record($"profile-current-{slug}-{hash.AsSpan(7, 8)}",
                        typeof(CurrentProfileCasesTests).FullName + "." + nameof(MatchesCurrentCoreAndArithmeticCases),
                        "not_applicable", new { upstream_symbol = name, upstream_symbol_sha256 = hash, fixture_sha256 = fixtureHash, observations });
                }
            }
            Assert.Equal(99, covered.Count);
        }
        finally
        {
            CultureInfo.CurrentCulture = previous;
            CultureInfo.CurrentUICulture = previousUi;
        }
    }

    // The historical test sources are pinned byte for byte. Bind only their case execution
    // routines; the data and every engineering comparison here use the current pin.
    private const BindingFlags PrivateStatic = BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;

    private static Func<JsonElement, object> DirectExecutor(Type suite, string name, string resultType)
    {
        MethodInfo method = suite.GetMethod(name, PrivateStatic, null, [typeof(JsonElement)], null)
            ?? throw new MissingMethodException(suite.FullName, name);
        Assert.Same(suite.GetNestedType(resultType, BindingFlags.NonPublic), method.ReturnType);
        return method.CreateDelegate<Func<JsonElement, object>>();
    }

    private static Func<JsonElement, object> BoundCaseExecutor(Type suite)
    {
        Type bindingType = suite.GetNestedType("CaseBinding", BindingFlags.NonPublic)!;
        Type nativeType = suite.GetNestedType("NativeCall", BindingFlags.NonPublic)!;
        FieldInfo expected = suite.GetField("ExpectedCases", PrivateStatic)!;
        Assert.Same(bindingType.MakeArrayType(), expected.FieldType);
        PropertyInfo id = bindingType.GetProperty("CaseId")!;
        Assert.Same(typeof(string), id.PropertyType);
        var bindings = ((Array)expected.GetValue(null)!).Cast<object>()
            .ToDictionary(item => (string)id.GetValue(item)!, StringComparer.Ordinal);
        MethodInfo validate = suite.GetMethod("ValidateCase", PrivateStatic, null, [typeof(JsonElement), bindingType], null)!;
        Assert.Same(typeof(void), validate.ReturnType);
        MethodInfo execute = suite.GetMethod("ExecuteCase", PrivateStatic, null, [bindingType, typeof(JsonElement)], null)!;
        Assert.Same(nativeType, execute.ReturnType);
        return item =>
        {
            object binding = bindings[item.GetProperty("id").GetString()!];
            validate.Invoke(null, BindingFlags.DoNotWrapExceptions, null, [item, binding], CultureInfo.InvariantCulture);
            object result = execute.Invoke(null, BindingFlags.DoNotWrapExceptions, null,
                [binding, item.GetProperty("python").GetProperty("facts")], CultureInfo.InvariantCulture)!;
            JsonElement observation = JsonSerializer.SerializeToElement(result);
            JsonElement expectedOutcome = item.TryGetProperty("expected_dotnet", out JsonElement adapted)
                ? adapted : item.GetProperty("python");
            Assert.Equal(expectedOutcome.GetProperty("outcome").GetString(), observation.GetProperty("Outcome").GetString());
            string? category = expectedOutcome.TryGetProperty("error_category", out JsonElement error) ? error.GetString() : null;
            Assert.Equal(category, observation.GetProperty("ErrorCategory").GetString());
            Assert.NotEmpty(observation.GetProperty("Facts").EnumerateArray());
            return observation;
        };
    }
}
