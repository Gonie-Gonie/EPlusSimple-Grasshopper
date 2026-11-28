using System.Collections.ObjectModel;

namespace Dragons.SimpleDragon;

/// <summary>Monthly demands in kWh/m² and their annual and monthly summaries.</summary>
public sealed class GreenRetrofitDemand
{
    internal static readonly EnergyEndUse[] EndUses =
        { EnergyEndUse.Heating, EnergyEndUse.Cooling, EnergyEndUse.HotWater, EnergyEndUse.Lighting };

    internal GreenRetrofitDemand(
        IDictionary<EnergyEndUse, MonthlySeries> monthly,
        GreenRetrofitDemandSummary perArea,
        GreenRetrofitDemandSummary gross)
    {
        Monthly = new ReadOnlyDictionary<EnergyEndUse, MonthlySeries>(monthly);
        PerArea = perArea;
        Gross = gross;
    }

    public IReadOnlyDictionary<EnergyEndUse, MonthlySeries> Monthly { get; }

    public GreenRetrofitDemandSummary PerArea { get; }

    public GreenRetrofitDemandSummary Gross { get; }

    internal static GreenRetrofitDemand FromBuildingTotals(Dictionary<EnergyEndUse, MonthlySeries> totals, double area)
    {
        var perArea = totals.ToDictionary(pair => pair.Key, pair => new MonthlySeries(pair.Value.Select(v => v / area)));
        var rounded = perArea.ToDictionary(pair => pair.Key,
            pair => new MonthlySeries(pair.Value.Select(v => Math.Round(v, GreenRetrofitResult.ValidDigits, MidpointRounding.ToEven))));
        return new GreenRetrofitDemand(rounded, Summarize(perArea), Summarize(totals));
    }

    private static GreenRetrofitDemandSummary Summarize(Dictionary<EnergyEndUse, MonthlySeries> series)
    {
        var totals = series.ToDictionary(pair => pair.Key, pair => GreenRetrofitResult.Round(pair.Value.Sum));
        double[] months = Enumerable.Range(0, MonthlySeries.MonthCount)
            .Select(month => series.Values.Sum(values => values[month])).ToArray();
        return new GreenRetrofitDemandSummary(totals, new MonthlySeries(months.Select(v => GreenRetrofitResult.Round(v))),
            GreenRetrofitResult.Round(months.Sum()));
    }
}

public sealed class GreenRetrofitDemandSummary
{
    internal GreenRetrofitDemandSummary(Dictionary<EnergyEndUse, double> totals, MonthlySeries monthlyTotal, double annualTotal)
    {
        EndUseTotals = new ReadOnlyDictionary<EnergyEndUse, double>(totals);
        MonthlyTotal = monthlyTotal;
        AnnualTotal = annualTotal;
    }

    public IReadOnlyDictionary<EnergyEndUse, double> EndUseTotals { get; }

    public MonthlySeries MonthlyTotal { get; }

    public double AnnualTotal { get; }
}
