using System.Globalization;
using System.IO.Compression;
using System.Text.Json;
using Dragons.UpstreamTracker;

namespace Dragons.Tests;

internal static class CurrentShapeOracle
{
    private static readonly char[] SymbolSeparators = { '.', '_' };

    internal static void Verify(string suite, string testCase, string upstreamCommit,
        Func<int, string, string, string[]> observe)
    {
        using Stream resource = typeof(CurrentShapeOracle).Assembly.GetManifestResourceStream("shape-cases.json.gz")
            ?? throw new FileNotFoundException("The current Python shape observations are missing.");
        using var uncompressed = new GZipStream(resource, CompressionMode.Decompress);
        using JsonDocument document = JsonDocument.Parse(uncompressed);
        Assert.Equal(upstreamCommit, document.RootElement.GetProperty("upstream_commit").GetString());
        JsonElement family = document.RootElement.GetProperty("suites").GetProperty(suite);
        var comparisons = new Dictionary<int, object>();
        foreach (JsonProperty property in family.GetProperty("cases").EnumerateObject())
        {
            int index = int.Parse(property.Name, CultureInfo.InvariantCulture);
            JsonElement item = property.Value;
            string id = item.GetProperty("id").GetString()!;
            string pythonHash = item.GetProperty("python_sha256").GetString()!;
            string[] observed = observe(index, id, pythonHash);
            comparisons.Add(index, new { id, python_sha256 = pythonHash, native = observed });
        }

        foreach (JsonElement target in family.GetProperty("targets").EnumerateArray())
        {
            string symbol = target.GetProperty("symbol").GetString()!;
            string hash = target.GetProperty("sha256").GetString()!;
            IEnumerable<object> cases = target.GetProperty("cases").EnumerateArray()
                .Select(index => comparisons[index.GetInt32()]);
            string assertion = $"{suite}-{string.Join("-", symbol.ToLowerInvariant().Split(SymbolSeparators, StringSplitOptions.RemoveEmptyEntries))}-{hash.Substring(7, 8)}";
            TrustedEvidenceRecorder.Record(assertion, testCase, "not_applicable",
                new { upstream_commit = upstreamCommit, symbol, symbol_sha256 = hash, cases });
        }
    }
}
