using System.Globalization;
using System.Text.Json.Nodes;
using Dragons.EnergyPlus.Runtime;
using Dragons.InvisibleDragon.Idd;
using Dragons.InvisibleDragon.Idf;

namespace Dragons.SimpleDragon.Tests;

public sealed class GreenRetrofitEnergyPlusIntegrationTests
{
    private static readonly string[] AllowedWarningFamilies =
    {
        "AirConditioner:VariableRefrigerantFlow",
        "CalculateZoneVolume:",
        "GetDXCoils:",
        "GetHTSurfaceData:",
        "GetVRFInput:",
        "GlycolProps::getDensity:",
        "GlycolProps::getSpecificHeat:",
        "InitVRF:",
        "Plant Loop: LOOP_FOR_SRCE-0X000001 Supply Side is storing excess heat the majority of the time.",
        "ProcessScheduleInput:",
        "Processing Monthly Tabular Reports:",
        "Temperature out of range [-100. to 200.]",
        "WetBulb not converged",
    };

    [EnergyPlusConvertedFixtureFact]
    public async Task ManagedSimulationMeasuresSensibleDemandInEnergyPlus262()
    {
        string root = Environment.GetEnvironmentVariable("DRAGONS_ENERGYPLUS_ROOT") ?? @"C:\EnergyPlusV26-2-0";
        var runtime = await new RuntimeResolver().ResolveAsync(new EnergyPlusRuntimeResolveOptions { RuntimeRoot = root });
        Assert.True(runtime.IsSuccess, runtime.Failure?.Message);
        string repository = FindRepositoryRoot();
        var request = new SimpleDragonSimulationRequest(
            GrmReader.ReadFile(Path.Combine(repository, "fixtures", "compatibility", "0.8.1",
                "two-zone-one-sided-adjacency-shared-hp.grm")).RequireModel(), runtime.Runtime!,
            Path.Combine(root, "WeatherData", "USA_IL_Chicago-OHare.Intl.AP.725300_TMY3.epw"),
            Path.Combine(repository, "temp", "integration", "simple-demand"))
        {
            Timeout = TimeSpan.FromMinutes(3),
        };
        var result = await new SimpleDragonSimulationExecutor().ExecuteAsync(request);
        Assert.True(result.IsSuccess, string.Join("\n", result.Diagnostics.Select(item => item.Code + " " + item.Message)));
        var demand = Assert.IsType<GreenRetrofitDemand>(result.Result!.Demand);
        Assert.True(demand.Monthly[EnergyEndUse.Heating].Sum > 0d);
        Assert.True(demand.Monthly[EnergyEndUse.Cooling].Sum > 0d);
        Assert.True(demand.Gross.AnnualTotal > demand.PerArea.AnnualTotal);
    }

    [EnergyPlusConvertedFixtureFact]
    public async Task ManagedElectricRadiantFloorMatchesUpstreamHeatingEnergy()
    {
        string repository = FindRepositoryRoot();
        string fixture = Path.Combine(repository, "fixtures", "compatibility", "0.8.1",
            "absorption-default-explicit-electric-radiant.grm");
        JsonNode input = JsonNode.Parse(await File.ReadAllTextAsync(fixture))!;
        JsonNode resources = input["resources"]!;
        JsonObject supply = resources["supply_systems"]!.AsObject();
        supply.Remove("fan_coil_unit");
        resources["source_systems"] = new JsonObject();
        JsonNode zone = input["building"]!["floors"]![0]!["zones"]![0]!;
        zone["profile_id"] = "@소규모사무실";
        zone["supply_system_ids"] = new JsonArray(supply["electric_radiant_floor"]![0]!["id"]!.DeepClone());

        string runtimeRoot = Environment.GetEnvironmentVariable("DRAGONS_ENERGYPLUS_ROOT") ?? @"C:\EnergyPlusV26-2-0";
        var runtime = await new RuntimeResolver().ResolveAsync(new EnergyPlusRuntimeResolveOptions { RuntimeRoot = runtimeRoot });
        Assert.True(runtime.IsSuccess, runtime.Failure?.Message);
        var request = new SimpleDragonSimulationRequest(
            GrmReader.Read(input.ToJsonString()).RequireModel(), runtime.Runtime!,
            Path.Combine(runtimeRoot, "WeatherData", "USA_IL_Chicago-OHare.Intl.AP.725300_TMY3.epw"),
            Path.Combine(repository, "temp", "integration", "electric-radiant-floor"));
        var simulation = await new SimpleDragonSimulationExecutor().ExecuteAsync(request);
        Assert.True(simulation.IsSuccess, string.Join("\n", simulation.Diagnostics.Select(item => item.Message)));
        var result = Assert.IsType<GreenRetrofitResult>(simulation.Result);

        // EPlusSimple 0.8.1 at 03183298, EnergyPlus 26.2.0, and the same Chicago weather file.
        var gross = result.GrossSummaries[GreenRetrofitMetric.SiteUses];
        Assert.Equal(1027.12d, gross.EndUseTotals[EnergyEndUse.Heating], 2);
        Assert.Equal(2523.38d, gross.AnnualTotal, 2);
        Assert.Equal(814.42d, result.Demand!.Gross.EndUseTotals[EnergyEndUse.Heating], 2);
    }

    [EnergyPlusConvertedFixtureFact]
    public async Task ConvertedAshraeFixtureRunsInEnergyPlus262()
    {
        string runtimeRoot = Environment.GetEnvironmentVariable("DRAGONS_ENERGYPLUS_ROOT")
            ?? @"C:\EnergyPlusV26-2-0";
        EnergyPlusRuntimeResolution resolution = await new RuntimeResolver().ResolveAsync(
            new EnergyPlusRuntimeResolveOptions
            {
                RuntimeRoot = runtimeRoot,
                SearchDefaultInstallLocation = false,
                SearchEnvironmentVariables = false,
            });
        Assert.True(resolution.IsSuccess, resolution.Failure?.Detail ?? resolution.Failure?.Message);

        string repository = FindRepositoryRoot();
        string inputDirectory = Path.Combine(
            repository,
            "temp",
            "integration",
            "simple-converted-fixture",
            Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(inputDirectory);
        string inputPath = Path.Combine(inputDirectory, "ashrae-140-modified.idf");
        try
        {
            GreenRetrofitModel source = GrmReader.ReadFile(Fixture(repository)).RequireModel();
            IddSchema schema = IddParser.ParseFile(resolution.Runtime!.IddPath);
            IdfWriter.WriteFile(inputPath, GreenRetrofitConverter.ToIdfDocument(source, schema: schema));
            string weatherPath = Path.Combine(
                runtimeRoot,
                "WeatherData",
                "USA_IL_Chicago-OHare.Intl.AP.725300_TMY3.epw");

            EnergyPlusRunResult result = await new EnergyPlusRunner().RunAsync(
                new EnergyPlusRunRequest(
                    resolution.Runtime,
                    inputPath,
                    weatherPath,
                    Path.Combine(repository, "temp", "integration", "simple-converted-fixture-runs"))
                {
                    Timeout = TimeSpan.FromMinutes(3),
                    CleanupPolicy = EnergyPlusCleanupPolicy.DeleteAlways,
                });

            Assert.True(result.IsSuccess, FormatFailure(result));
            Assert.Equal(0, result.Outputs.ErrorSummary.FatalCount);
            // The pinned Python 0.7 fixture intentionally emits this single severe
            // diagnostic for its 1.003 m / 0.04 W/(m K) material. Retaining the
            // original massive layer is required for simulation-result parity.
            Assert.Equal(1, result.Outputs.ErrorSummary.SevereCount);
            string errorLog = Assert.IsType<string>(result.Outputs.Error?.TextContent);
            Assert.Contains(
                "InitConductionTransferFunctions: Found Material that is too thin and/or too highly conductive",
                errorLog,
                StringComparison.Ordinal);
            Assert.DoesNotContain("Error parsing \"FenestrationSurface:Detailed\"", errorLog, StringComparison.Ordinal);
            Assert.DoesNotContain("carbon_dioxide_generation_rate", errorLog, StringComparison.Ordinal);
            Assert.DoesNotContain("multiple assignments for Zone Equipment", errorLog, StringComparison.Ordinal);
            AssertOnlyExpectedWarningFamilies(errorLog);
            AssertWarningCeilings(errorLog);
        }
        finally
        {
            Directory.Delete(inputDirectory, recursive: true);
        }
    }

    private static string Fixture(string repository)
    {
        return Path.Combine(
            repository,
            "fixtures",
            "simple-dragon",
            "grm",
            "ASHRAE 140 modified.grm");
    }

    private static string FindRepositoryRoot()
    {
        DirectoryInfo? directory = new(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "global.json")))
        {
            directory = directory.Parent;
        }

        return directory?.FullName ?? throw new DirectoryNotFoundException("Repository root was not found.");
    }

    private static string FormatFailure(EnergyPlusRunResult result)
    {
        return string.Join(
            Environment.NewLine,
            result.Failure?.Message,
            result.Failure?.Detail,
            result.Outputs.Error?.TextContent,
            result.ExpandObjectsProcess?.StandardError,
            result.EnergyPlusProcess?.StandardError);
    }

    private static void AssertOnlyExpectedWarningFamilies(string errorLog)
    {
        const string marker = "** Warning **";
        using var reader = new StringReader(errorLog);
        string? line;
        while ((line = reader.ReadLine()) is not null)
        {
            int markerIndex = line.IndexOf(marker, StringComparison.Ordinal);
            if (markerIndex < 0)
            {
                continue;
            }

            string header = line.Substring(markerIndex + marker.Length).Trim();
            Assert.True(AllowedWarningFamilies.Any(family => header.Contains(family, StringComparison.Ordinal)),
                "Unexpected EnergyPlus warning: " + header);
        }
    }

    private static void AssertWarningCeilings(string errorLog)
    {
        int totalWarnings = ReportedWarningCount(errorLog);
        int vrfHeatingTemperature = RecurringCount(
            errorLog,
            "Exceeded VRF Heat Pump min/max heating temperature limit");
        int vrfCoolingTemperature = RecurringCount(
            errorLog,
            "Exceeded VRF Heat Pump min/max cooling temperature limit");
        int psychrometricTemperature = RecurringCount(errorLog, "Temperature out of range [-100. to 200.]");
        int waterSpecificHeat = RecurringCount(errorLog, "GlycolProps::getSpecificHeat:");
        int waterDensity = RecurringCount(errorLog, "GlycolProps::getDensity:");
        int wetBulb = RecurringCount(errorLog, "WetBulb not converged");

        // Paired Python 0.8.1 / EnergyPlus 26.2 Chicago run on the same model and EPW.
        Assert.InRange(vrfHeatingTemperature, 0, 222);
        Assert.InRange(vrfCoolingTemperature, 0, 1322);
        Assert.InRange(psychrometricTemperature, 0, 5);
        Assert.InRange(waterSpecificHeat, 0, 38);
        Assert.InRange(waterDensity, 0, 123);
        Assert.InRange(wetBulb, 0, 5);
        int recurringWarnings = vrfHeatingTemperature
            + vrfCoolingTemperature
            + psychrometricTemperature
            + waterSpecificHeat
            + waterDensity
            + wetBulb;
        Assert.InRange(totalWarnings - recurringWarnings, 0, 15);
        Assert.InRange(totalWarnings, 0, 1719);
    }

    private static int ReportedWarningCount(string errorLog)
    {
        const string summaryPrefix = "EnergyPlus Completed Successfully-- ";
        const string warningSuffix = " Warning;";
        int summaryIndex = errorLog.LastIndexOf(summaryPrefix, StringComparison.Ordinal);
        Assert.True(summaryIndex >= 0, "EnergyPlus did not emit its successful completion summary.");
        int valueIndex = summaryIndex + summaryPrefix.Length;
        int valueEnd = errorLog.IndexOf(warningSuffix, valueIndex, StringComparison.Ordinal);
        Assert.True(valueEnd >= 0, "EnergyPlus did not report a warning count.");
        return ParseCount(errorLog, valueIndex, valueEnd);
    }

    private static int RecurringCount(string errorLog, string warningFragment)
    {
        const string recurringHeader = "===== Recurring Error Summary =====";
        const string countPrefix = "This error occurred ";
        const string countSuffix = " total times;";
        int recurringIndex = errorLog.IndexOf(recurringHeader, StringComparison.Ordinal);
        if (recurringIndex < 0)
        {
            return 0;
        }

        int warningIndex = errorLog.IndexOf(warningFragment, recurringIndex, StringComparison.Ordinal);
        if (warningIndex < 0)
        {
            return 0;
        }

        int countIndex = errorLog.IndexOf(countPrefix, warningIndex, StringComparison.Ordinal);
        if (countIndex < 0)
        {
            return 0;
        }

        int valueIndex = countIndex + countPrefix.Length;
        int valueEnd = errorLog.IndexOf(countSuffix, valueIndex, StringComparison.Ordinal);
        if (valueEnd < 0)
        {
            return 0;
        }

        return ParseCount(errorLog, valueIndex, valueEnd);
    }

    private static int ParseCount(string source, int valueIndex, int valueEnd)
    {
        return int.Parse(
            source.AsSpan(valueIndex, valueEnd - valueIndex),
            NumberStyles.None,
            CultureInfo.InvariantCulture);
    }

    public sealed class EnergyPlusConvertedFixtureFactAttribute : FactAttribute
    {
        public EnergyPlusConvertedFixtureFactAttribute()
        {
            if (!string.Equals(
                Environment.GetEnvironmentVariable("DRAGONS_RUN_ENERGYPLUS_INTEGRATION"),
                "1",
                StringComparison.Ordinal))
            {
                Skip = "Set DRAGONS_RUN_ENERGYPLUS_INTEGRATION=1 to run the converted fixture in EnergyPlus 26.2.";
            }
        }
    }
}
