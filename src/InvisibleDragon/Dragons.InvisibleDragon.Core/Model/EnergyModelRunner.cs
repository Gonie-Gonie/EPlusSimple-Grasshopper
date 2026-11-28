using Dragons.EnergyPlus.Runtime;
using Dragons.InvisibleDragon.Idd;
using Dragons.InvisibleDragon.Idf;
using Dragons.InvisibleDragon.Internal;
using Dragons.InvisibleDragon.Results;

namespace Dragons.InvisibleDragon.Model;

/// <summary>Compile and simulate an authored model using a verified EnergyPlus installation.</summary>
public static class EnergyModelRunner
{
    public static async Task<EnergyPlusSimulationResult> RunAsync(this EnergyModel model,
        EnergyPlusRuntimeLayout runtime, string weatherFilePath, string tempRootPath,
        EnergyModelIdfOptions? options = null, IProgress<EnergyPlusRunTransition>? progress = null,
        CancellationToken cancellationToken = default)
    {
        Guard.NotNull(model, nameof(model));
        Guard.NotNull(runtime, nameof(runtime));
        Guard.NotNull(weatherFilePath, nameof(weatherFilePath));
        Guard.NotNull(tempRootPath, nameof(tempRootPath));
        cancellationToken.ThrowIfCancellationRequested();
        IddSchema schema = IddParser.ParseFile(runtime.IddPath);
        if (!string.Equals(schema.SourceSha256, runtime.Manifest.EnergyPlusIddSha256, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidDataException("The EnergyPlus IDD differs from the verified runtime manifest.");
        }
        IdfDocument document = model.ToIdfDocument(schema, options);
        Directory.CreateDirectory(tempRootPath);
        string input = Path.Combine(tempRootPath, "idragon-input-" + Guid.NewGuid().ToString("N") + ".idf");
        try
        {
            IdfWriter.WriteFile(input, document);
            var run = await new EnergyPlusRunner().RunAsync(
                new EnergyPlusRunRequest(runtime, input, weatherFilePath, tempRootPath) { CleanupPolicy = EnergyPlusCleanupPolicy.DeleteAlways },
                progress, cancellationToken).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            if (!run.IsSuccess)
            {
                throw new InvalidOperationException(run.Failure?.Detail ?? run.Failure?.Message ?? $"EnergyPlus ended with {run.State}.");
            }
            return EnergyPlusResultParser.Parse(run);
        }
        finally
        {
            File.Delete(input);
        }
    }
}
