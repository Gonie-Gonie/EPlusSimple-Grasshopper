using System.Text;
using System.Text.Json;
using Dragons.SimpleDragon.Internal;

namespace Dragons.SimpleDragon;

/// <summary>
/// Writes deterministic UTF-8 GRR JSON with stable property and array order.
/// </summary>
public static class GrrWriter
{
    public static string Serialize(GreenRetrofitResult result, bool writeIndented = true)
    {
        DomainSupport.NotNull(result, nameof(result));
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(
            stream,
            new JsonWriterOptions
            {
                Indented = writeIndented,
                SkipValidation = false,
            }))
        {
            Write(writer, result);
        }

        return Encoding.UTF8.GetString(stream.ToArray()).Replace("\r\n", "\n") + "\n";
    }

    public static void WriteFile(
        string path,
        GreenRetrofitResult result,
        bool writeIndented = true)
    {
        string target = DomainSupport.RequiredText(path, nameof(path));
        File.WriteAllText(target, Serialize(result, writeIndented), new UTF8Encoding(false));
    }

    private static void Write(Utf8JsonWriter writer, GreenRetrofitResult result)
    {
        writer.WriteStartObject();
        writer.WritePropertyName("building");
        writer.WriteStartObject();
        CanonicalDouble.Write(writer, "total_area", result.TotalArea);
        writer.WriteEndObject();
        EnergyCarrier[] carriers = result.Legacy ? GrrVocabulary.LegacyCarriers : GrrVocabulary.Carriers;
        WriteConstants(writer, carriers);
        if (!result.Legacy)
        {
            writer.WritePropertyName("demands");
            if (result.Demand is null)
            {
                writer.WriteNullValue();
            }
            else
            {
                writer.WriteStartObject();
                foreach (EnergyEndUse use in GreenRetrofitDemand.EndUses)
                {
                    writer.WritePropertyName(GrrVocabulary.EndUseName(use));
                    WriteMonthly(writer, result.Demand.Monthly[use].Select(value =>
                        Math.Round(value, GreenRetrofitResult.ValidDigits, MidpointRounding.ToEven)));
                }

                writer.WriteEndObject();
            }
        }

        foreach (GreenRetrofitMetric metric in GrrVocabulary.Metrics)
        {
            writer.WritePropertyName(GrrVocabulary.MetricName(metric));
            WriteBreakdown(writer, result.Metrics[metric], carriers);
        }

        WriteSummarySet(writer, "summary_per_area", result.PerAreaSummaries, result.Demand?.PerArea, result.Legacy, carriers);
        WriteSummarySet(writer, "summary_gross", result.GrossSummaries, result.Demand?.Gross, result.Legacy, carriers);
        writer.WriteEndObject();
    }

    private static void WriteConstants(Utf8JsonWriter writer, EnergyCarrier[] carriers)
    {
        writer.WritePropertyName("constants");
        writer.WriteStartObject();
        WriteFactorGroup(writer, "site2source", EnergyConversionFactors.SiteToSource, carriers);
        WriteFactorGroup(writer, "site2co2", EnergyConversionFactors.SiteToCarbon, carriers);
        WriteFactorGroup(writer, "site2cost", EnergyConversionFactors.SiteToCost, carriers);
        writer.WriteEndObject();
    }

    private static void WriteFactorGroup(
        Utf8JsonWriter writer,
        string name,
        Func<EnergyCarrier, double> factor, EnergyCarrier[] carriers)
    {
        writer.WritePropertyName(name);
        writer.WriteStartObject();
        foreach (EnergyCarrier carrier in carriers)
        {
            CanonicalDouble.Write(writer, GrrVocabulary.CarrierConstantName(carrier), factor(carrier));
        }

        writer.WriteEndObject();
    }

    private static void WriteBreakdown(Utf8JsonWriter writer, EnergyUseBreakdown breakdown, EnergyCarrier[] carriers)
    {
        writer.WriteStartObject();
        foreach (EnergyEndUse endUse in GrrVocabulary.EndUses)
        {
            writer.WritePropertyName(GrrVocabulary.EndUseName(endUse));
            writer.WriteStartObject();
            foreach (EnergyCarrier carrier in carriers)
            {
                writer.WritePropertyName(GrrVocabulary.CarrierDataName(carrier));
                WriteMonthly(writer, breakdown[endUse, carrier]);
            }

            writer.WriteEndObject();
        }

        writer.WriteEndObject();
    }

    private static void WriteSummarySet(
        Utf8JsonWriter writer,
        string name,
        IReadOnlyDictionary<GreenRetrofitMetric, GreenRetrofitSummary> summaries,
        GreenRetrofitDemandSummary? demand, bool legacy, EnergyCarrier[] carriers)
    {
        writer.WritePropertyName(name);
        writer.WriteStartObject();
        foreach (GreenRetrofitMetric metric in GrrVocabulary.Metrics)
        {
            writer.WritePropertyName(GrrVocabulary.MetricName(metric));
            GreenRetrofitSummary summary = summaries[metric];
            writer.WriteStartObject();
            foreach (EnergyCarrier carrier in carriers)
            {
                CanonicalDouble.Write(
                    writer,
                    GrrVocabulary.CarrierDataName(carrier),
                    summary.CarrierTotals[carrier]);
            }

            foreach (EnergyEndUse endUse in GrrVocabulary.EndUses)
            {
                CanonicalDouble.Write(
                    writer,
                    GrrVocabulary.EndUseName(endUse),
                    summary.EndUseTotals[endUse]);
            }

            writer.WritePropertyName("total_monthly");
            WriteMonthly(writer, summary.MonthlyTotal);
            CanonicalDouble.Write(writer, "total_annual", summary.AnnualTotal);
            writer.WriteEndObject();
        }

        if (!legacy)
        {
            writer.WritePropertyName("demands");
            if (demand is null)
            {
                writer.WriteNullValue();
            }
            else
            {
                writer.WriteStartObject();
                foreach (EnergyEndUse use in GreenRetrofitDemand.EndUses)
                {
                    CanonicalDouble.Write(writer, GrrVocabulary.EndUseName(use), demand.EndUseTotals[use]);
                }

                writer.WritePropertyName("total_monthly");
                WriteMonthly(writer, demand.MonthlyTotal);
                CanonicalDouble.Write(writer, "total_annual", demand.AnnualTotal);
                writer.WriteEndObject();
            }
        }

        writer.WriteEndObject();
    }

    private static void WriteMonthly(Utf8JsonWriter writer, IEnumerable<double> monthly)
    {
        writer.WriteStartArray();
        foreach (double value in monthly)
        {
            CanonicalDouble.WriteValue(writer, value);
        }

        writer.WriteEndArray();
    }
}
