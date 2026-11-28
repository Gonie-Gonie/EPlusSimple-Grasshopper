using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using Dragons.InvisibleDragon.Idf;
using Dragons.InvisibleDragon.Profile;
using Dragons.UpstreamTracker;

namespace Dragons.InvisibleDragon.Tests.Profile;

public sealed class CurrentScheduleTypeTests
{
    [Fact]
    public void MatchesTypeLimitsAndScalarValidation()
    {
        using Stream stream = typeof(CurrentScheduleTypeTests).Assembly.GetManifestResourceStream("CurrentScheduleTypeCases.json")
            ?? throw new FileNotFoundException("The current Python schedule types fixture is missing.");
        string fixtureHash = "sha256:" + Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();
        stream.Position = 0;
        using JsonDocument document = JsonDocument.Parse(stream);
        var measurements = new Dictionary<string, List<object>>(StringComparer.Ordinal);
        Type suite = typeof(ScheduleTypeOracleParityTests);
        const BindingFlags flags = BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.DeclaredOnly;
        MethodInfo check = suite.GetMethod("AssertValidationCase", flags, null, [typeof(ScheduleType), typeof(JsonElement)], null)!;
        Assert.Same(suite.GetNestedType("ValidationObservation", BindingFlags.NonPublic), check.ReturnType);
        var validate = check.CreateDelegate<Func<ScheduleType, JsonElement, object>>();
        MethodInfo idfMethod = suite.GetMethod("AssertIdfObject", flags, null, [typeof(IdfObject), typeof(JsonElement)], null)!;
        var compareIdf = idfMethod.CreateDelegate<Action<IdfObject, JsonElement>>();
        JsonElement[] rows = document.RootElement.GetProperty("types").EnumerateArray().ToArray();
        ScheduleType[] types = Enum.GetValues<ScheduleType>();
        Assert.Equal(types.Length, rows.Length);
        for (int i = 0; i < types.Length; i++)
        {
            ScheduleType type = types[i];
            JsonElement row = rows[i];
            string name = type.ToString().ToUpperInvariant();
            Assert.Equal(name, row.GetProperty("enum_name").GetString());
            Assert.Equal(type.CanonicalName(), row.GetProperty("type").GetString());
            var member = new { ordinal = i, name, value = type.CanonicalName() };
            Add("ScheduleType", member);
            Add("ScheduleType." + name, member);
            CompareText("idf_objname", type.IdfObjectName());
            CompareText("numeric_type", type.NumericType());
            CompareText("unit_type", type.UnitType());
            CompareNumber("lower_limit", type.LowerLimit());
            CompareNumber("upper_limit", type.UpperLimit());
            IdfObject actual = type.ToIdfObject();
            compareIdf(actual, row.GetProperty("idf_object"));
            Add("ScheduleType.to_idf_object", new { type = actual.ObjectType, fields = actual.Fields.Select(f => f.Value).ToArray() });
            foreach (JsonElement value in row.GetProperty("validation_cases").EnumerateArray())
            {
                Add("ScheduleType.validate", validate(type, value));
            }

            void CompareText(string symbol, string native)
            {
                Assert.Equal(native, row.GetProperty(symbol).GetString());
                Add("ScheduleType." + symbol, new { name, value = native });
            }
            void CompareNumber(string symbol, double? native)
            {
                JsonElement python = row.GetProperty(symbol);
                double? expected = python.ValueKind == JsonValueKind.Null ? null : python.GetDouble();
                Assert.Equal(expected, native);
                Add("ScheduleType." + symbol, new { name, value = native });
            }
        }
        Assert.Equal(12, measurements.Count);
        Assert.Equal(44, measurements["ScheduleType.validate"].Count);
        JsonElement symbols = document.RootElement.GetProperty("symbols");
        foreach ((string symbol, List<object> observations) in measurements)
        {
            string hash = symbols.GetProperty(symbol).GetString()!;
            string slug = symbol.Replace('.', '-').Replace('_', '-').ToLowerInvariant();
            TrustedEvidenceRecorder.Record($"profile-current-{slug}-{hash.AsSpan(7, 8)}",
                typeof(CurrentScheduleTypeTests).FullName + "." + nameof(MatchesTypeLimitsAndScalarValidation),
                "not_applicable", new { upstream_symbol = symbol, upstream_symbol_sha256 = hash, fixture_sha256 = fixtureHash, observations });
        }

        void Add(string symbol, object observation)
        {
            if (!measurements.TryGetValue(symbol, out List<object>? values))
            {
                values = new List<object>();
                measurements.Add(symbol, values);
            }
            values.Add(observation);
        }
    }
}
