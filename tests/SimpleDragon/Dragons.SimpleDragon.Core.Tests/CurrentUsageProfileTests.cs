using System.Globalization;
using System.IO.Compression;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using Dragons.UpstreamTracker;

namespace Dragons.SimpleDragon.Tests;

public sealed class CurrentUsageProfileTests
{
    [Fact]
    public void ComparesUsageProfilesAndCurrentGrmInputs()
    {
        using Stream stream = typeof(CurrentUsageProfileTests).Assembly.GetManifestResourceStream("CurrentUsageProfiles.gz")
            ?? throw new FileNotFoundException("The current Python usage profile reference is missing.");
        string fixtureHash = "sha256:" + Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();
        stream.Position = 0;
        using var gzip = new GZipStream(stream, CompressionMode.Decompress);
        using JsonDocument document = JsonDocument.Parse(gzip);
        JsonElement root = document.RootElement;
        Assert.Equal("dragons.python-reference.current-usage-profile.v1", root.GetProperty("schema").GetString());
        Type suite = typeof(UsageProfileCoreOracleParityTests);
        const BindingFlags flags = BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;
        Type bindingType = suite.GetNestedType("CaseBinding", BindingFlags.NonPublic)!;
        FieldInfo expected = suite.GetField("ExpectedCases", flags)!;
        Assert.Same(bindingType.MakeArrayType(), expected.FieldType);
        PropertyInfo caseId = bindingType.GetProperty("CaseId")!;
        var bindings = ((Array)expected.GetValue(null)!).Cast<object>()
            .ToDictionary(c => (string)caseId.GetValue(c)!, StringComparer.Ordinal);
        MethodInfo validate = suite.GetMethod("ValidateCase", flags, null, [typeof(JsonElement), bindingType], null)!;
        MethodInfo execute = suite.GetMethod("ExecuteCase", flags, null, [bindingType, typeof(JsonElement)], null)!;
        Assert.Same(suite.GetNestedType("NativeCall", BindingFlags.NonPublic), execute.ReturnType);
        var equivalent = suite.GetMethod("AssertJsonEquivalent", flags, null, [typeof(JsonElement), typeof(JsonElement)], null)!
            .CreateDelegate<Action<JsonElement, JsonElement>>();
        var profileDescriptor = suite.GetMethod("ConvertedProfileDescriptor", flags, null, [typeof(UsageProfile), typeof(bool)], null)!
            .CreateDelegate<Func<UsageProfile, bool, object>>();
        var slots = (string[])suite.GetField("ScheduleSlots", flags)!.GetValue(null)!;
        var collected = new Dictionary<string, List<object>>(StringComparer.Ordinal);
        UsageProfileDatabase database = SimpleDragonDatabase.Default.UsageProfiles;
        CultureInfo previous = CultureInfo.CurrentCulture;
        CultureInfo previousUi = CultureInfo.CurrentUICulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo("fr-FR");
            foreach (JsonElement item in root.GetProperty("cases").EnumerateArray())
            {
                string id = item.GetProperty("id").GetString()!;
                string name = item.GetProperty("symbol").GetString()!;
                JsonElement result;
                if (name == "KoreanUsageProfile.from_json")
                {
                    using Stream grm = typeof(CurrentUsageProfileTests).Assembly.GetManifestResourceStream("CurrentUsageKitchen.grm")!;
                    JsonNode baseline = JsonNode.Parse(grm)!;
                    baseline["resources"]!["profiles"]![0] = JsonNode.Parse(item.GetProperty("input").GetRawText())!;
                    UsageProfile custom = Assert.Single(GrmReader.Read(baseline.ToJsonString()).RequireModel().CustomProfiles);
                    JsonElement python = item.GetProperty("python");
                    Assert.Equal(python.GetProperty("id").GetString(), custom.Id.Value);
                    result = JsonSerializer.SerializeToElement(custom.ToDictionary());
                    equivalent(python.GetProperty("dictionary"), result);
                }
                else
                {
                    object binding = bindings[id];
                    validate.Invoke(null, BindingFlags.DoNotWrapExceptions, null, [item, binding], CultureInfo.InvariantCulture);
                    JsonElement facts = item.GetProperty("python").GetProperty("facts");
                    if (id.StartsWith("usage-profile-database.", StringComparison.Ordinal))
                    {
                        Assert.Equal(25, database.Items.Count);
                        if (id.EndsWith("alias-topology", StringComparison.Ordinal))
                        {
                            result = JsonSerializer.SerializeToElement(new
                            {
                                all_values_are_registry_values = database.Items.All(v => ReferenceEquals(v, database.Find(v.Name).Require())),
                                found_is_registry_value = ReferenceEquals(database.Items[0], database.Find(database.Items[0].Name).Require()),
                                registry_count = database.Items.Count,
                            });
                            equivalent(facts, result);
                        }
                        else if (id.EndsWith("mutable-registry", StringComparison.Ordinal))
                        {
                            Assert.True(facts.GetProperty("temporary_value_was_observable").GetBoolean());
                            Assert.Equal(database.Items.Count + 1, facts.GetProperty("count_during_change").GetInt32());
                            Assert.Equal(database.Items.Count, facts.GetProperty("count_after_restore").GetInt32());
                            var list = Assert.IsAssignableFrom<IList<UsageProfile>>(database.Items);
                            Assert.True(list.IsReadOnly);
                            Assert.Throws<NotSupportedException>(() => list.Add(list[0]));
                            Assert.False(database.Find("__ORACLE_TEMPORARY_PROFILE__").Found);
                            result = JsonSerializer.SerializeToElement(new { count = list.Count, list.IsReadOnly });
                        }
                        else
                        {
                            Assert.True(facts.GetProperty("database_attribute_is_shared").GetBoolean());
                            Assert.Equal(database.Items.Count, facts.GetProperty("registry_count").GetInt32());
                            Assert.Equal(database.Items.Count, facts.GetProperty("profile_instances_in_registry").GetInt32());
                            Assert.True(typeof(UsageProfileDatabase).IsSealed);
                            Assert.Same(database, SimpleDragonDatabase.Default.UsageProfiles);
                            result = JsonSerializer.SerializeToElement(database.Items.Select(v => v.Source.ToString()));
                        }
                    }
                    else if (id == "usage-profile-dragon.all-database-profiles")
                    {
                        result = JsonSerializer.SerializeToElement(new { profile_count = database.Items.Count,
                            profiles = database.Items.Select(v => profileDescriptor(v, true)).ToArray(), schedule_slots = slots });
                        equivalent(facts, result);
                    }
                    else
                    {
                        object call = execute.Invoke(null, BindingFlags.DoNotWrapExceptions, null, [binding, facts], CultureInfo.InvariantCulture)!;
                        result = JsonSerializer.SerializeToElement(call);
                        JsonElement expectedCall = item.TryGetProperty("expected_dotnet", out JsonElement adapted)
                            ? adapted : item.GetProperty("python");
                        Assert.Equal(expectedCall.GetProperty("outcome").GetString(), result.GetProperty("Outcome").GetString());
                        Assert.Equal(expectedCall.TryGetProperty("error_category", out JsonElement cat) ? cat.GetString() : null,
                            result.GetProperty("ErrorCategory").GetString());
                        Assert.NotEmpty(result.GetProperty("Facts").EnumerateArray());
                    }
                }
                if (!collected.TryGetValue(name, out List<object>? listForSymbol))
                {
                    listForSymbol = new List<object>();
                    collected.Add(name, listForSymbol);
                }
                listForSymbol.Add(new { id, native = result });
            }
        }
        finally
        {
            CultureInfo.CurrentCulture = previous;
            CultureInfo.CurrentUICulture = previousUi;
        }
        Assert.Equal(14, collected.Count);
        foreach ((string name, List<object> observations) in collected)
        {
            string hash = root.GetProperty("symbols").GetProperty(name).GetString()!;
            string slug = name.Replace("__", "", StringComparison.Ordinal).Replace('.', '-').Replace('_', '-').ToLowerInvariant();
            TrustedEvidenceRecorder.Record($"epsimple-usage-{slug}-{hash.AsSpan(7, 8)}",
                typeof(CurrentUsageProfileTests).FullName + "." + nameof(ComparesUsageProfilesAndCurrentGrmInputs),
                "not_applicable", new { upstream_symbol = name, upstream_symbol_sha256 = hash, fixture_sha256 = fixtureHash, observations });
        }
    }
}
