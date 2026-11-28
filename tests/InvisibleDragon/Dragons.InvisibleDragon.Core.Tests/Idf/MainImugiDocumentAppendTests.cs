using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using Dragons.InvisibleDragon.Idd;
using Dragons.InvisibleDragon.Idf;
using Dragons.UpstreamTracker;

namespace Dragons.InvisibleDragon.Tests.Idf;

public sealed class MainImugiDocumentAppendTests
{
    [Fact]
    public void ComparesDuplicateNamesAcrossAuthoringCollectionsAndFileParsing()
    {
        using Stream input = typeof(MainImugiDocumentAppendTests).Assembly.GetManifestResourceStream("imugi-append-oracle.json")!;
        using JsonDocument fixture = JsonDocument.Parse(input);
        input.Position = 0;
        string hash = "sha256:" + Convert.ToHexString(SHA256.HashData(input)).ToLowerInvariant();
        JsonElement root = fixture.RootElement;
        var schema = IddParser.Parse("""
            !IDD_Version 26.2.0
            Version,
              A1; \field Version Identifier
            Zone,
              A1, \field Name
              N1; \field Direction of Relative North
            """);
        var cases = new List<(string Route, object Observation)>();
        foreach (JsonElement item in root.GetProperty("cases").EnumerateArray())
        {
            string type = item.GetProperty("kind").GetString()!;
            string route = item.GetProperty("route").GetString()!;
            var document = new IdfDocument(schema);
            if (route == "parse")
            {
                string path = Path.GetTempFileName();
                try
                {
                    File.WriteAllText(path, item.GetProperty("idf").GetString());
                    document = IdfParser.ParseFile(path, schema);
                }
                finally
                {
                    File.Delete(path);
                }
            }
            else
            {
                foreach (JsonElement fields in item.GetProperty("inputs").EnumerateArray())
                {
                    var obj = new IdfObject(type, fields.EnumerateArray().Select(f => f.ToString()));
                    switch (route)
                    {
                        case "document": document.Append(obj); break;
                        case "allow_duplicates": document.Insert(document.Count, obj); break;
                        case "collection": document[type].Append(obj); break;
                        default: throw new InvalidDataException(route);
                    }
                }
            }
            string[][] actual = document[type].Select(o => o.Fields.Select(f => f.Value).ToArray()).ToArray();
            JsonElement expected = item.GetProperty("result");
            Assert.Equal(expected.GetArrayLength(), actual.Length);
            for (int row = 0; row < actual.Length; row++)
            {
                Assert.Equal(expected[row].GetArrayLength(), actual[row].Length);
                for (int index = 0; index < actual[row].Length; index++)
                {
                    JsonElement value = expected[row][index];
                    if (value.ValueKind == JsonValueKind.Number)
                    {
                        Assert.Equal(value.GetDouble(), double.Parse(actual[row][index], CultureInfo.InvariantCulture));
                    }
                    else
                    {
                        Assert.Equal(value.GetString(), actual[row][index]);
                    }
                }
            }
            cases.Add((route, new { type, route, actual }));
        }
        Assert.Equal(8, cases.Count);
        foreach (var (symbol, selected) in new (string, string[])[]
        {
            ("IDF.append", ["document", "allow_duplicates"]), ("IdfObjectList.append", ["collection"]), ("IDF.read_idf", ["parse"]),
        })
        {
            string symbolHash = root.GetProperty("symbols").GetProperty(symbol).GetString()!;
            TrustedEvidenceRecorder.Record("imugi-append-" + symbol.Replace('.', '-').Replace("_", "").ToLowerInvariant() + "-" + symbolHash[7..15],
                typeof(MainImugiDocumentAppendTests).FullName + "." + nameof(ComparesDuplicateNamesAcrossAuthoringCollectionsAndFileParsing),
                "not_applicable", new { symbol, symbol_hash = symbolHash, fixture_sha256 = hash,
                    cases = cases.Where(c => selected.Contains(c.Route, StringComparer.Ordinal)).Select(c => c.Observation) });
        }
    }
}
