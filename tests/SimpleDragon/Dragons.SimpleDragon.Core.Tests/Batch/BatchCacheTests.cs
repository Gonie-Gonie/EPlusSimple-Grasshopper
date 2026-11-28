using Dragons.SimpleDragon.Batch;

namespace Dragons.SimpleDragon.Tests.Batch;

public sealed class BatchCacheTests
{
    [Fact]
    public async Task ReusesSuccessfulEntriesButFullWeatherContentAndRuntimeIdentityInvalidateThem()
    {
        using var directory = new TemporaryBatchDirectory();
        string weather = Path.Combine(directory.Path, "weather.epw");
        await File.WriteAllTextAsync(weather, "weather-A");
        IReadOnlyList<BatchCaseDefinition> cases = BatchTestSupport.Cases(1, weather);
        BatchRunOptions options = BatchTestSupport.Options(directory, parallelism: 1);

        var firstExecutor = SuccessExecutor("runtime-a");
        BatchRunResult first = await BatchRunner.RunAsync(cases, firstExecutor, options);
        var cachedExecutor = SuccessExecutor("runtime-a");
        BatchRunResult cached = await BatchRunner.RunAsync(cases, cachedExecutor, options);

        Assert.Equal(1, firstExecutor.InvocationCount);
        Assert.Equal(0, cachedExecutor.InvocationCount);
        Assert.True(cached.Cases[0].CacheHit);
        Assert.Equal(first.Cases[0].CacheKey, cached.Cases[0].CacheKey);

        await File.WriteAllTextAsync(weather, "weather-B");
        var changedWeatherExecutor = SuccessExecutor("runtime-a");
        BatchRunResult changedWeather = await BatchRunner.RunAsync(cases, changedWeatherExecutor, options);
        Assert.Equal(1, changedWeatherExecutor.InvocationCount);
        Assert.NotEqual(first.Cases[0].CacheKey, changedWeather.Cases[0].CacheKey);

        var changedRuntimeExecutor = SuccessExecutor("runtime-b");
        BatchRunResult changedRuntime = await BatchRunner.RunAsync(cases, changedRuntimeExecutor, options);
        Assert.Equal(1, changedRuntimeExecutor.InvocationCount);
        Assert.NotEqual(changedWeather.Cases[0].CacheKey, changedRuntime.Cases[0].CacheKey);
        Assert.Empty(Directory.EnumerateFiles(directory.Path, "*.tmp", SearchOption.AllDirectories));
    }

    [Fact]
    public async Task StatAppearanceChangesAndRemovalSelectTheMatchingCachedResult()
    {
        using var directory = new TemporaryBatchDirectory();
        string epw = Path.Combine(directory.Path, "wind.epw");
        string stat = Path.ChangeExtension(epw, ".stat");
        await File.WriteAllTextAsync(epw, "weather");
        var cases = BatchTestSupport.Cases(1, epw);
        var options = BatchTestSupport.Options(directory, parallelism: 1);
        var executor = SuccessExecutor("runtime");
        Task<BatchRunResult> Run() => BatchRunner.RunAsync(cases, executor, options);

        var noStat = await Run();
        await File.WriteAllTextAsync(stat, "first wind profile");
        var first = await Run();
        Assert.NotEqual(noStat.Cases[0].CacheKey, first.Cases[0].CacheKey);
        Assert.Contains(BatchDeterminism.Sha256File(stat), first.ReproducibilityManifest, StringComparison.Ordinal);
        Assert.True((await Run()).Cases[0].CacheHit);
        await File.WriteAllTextAsync(stat, "updated wind profile");
        Assert.NotEqual(first.Cases[0].CacheKey, (await Run()).Cases[0].CacheKey);
        File.Delete(stat);
        Assert.Equal(noStat.Cases[0].CacheKey, (await Run()).Cases[0].CacheKey);
        Assert.Equal(3, executor.InvocationCount);
    }

    private static TestBatchExecutor SuccessExecutor(string runtimeSeed)
    {
        return new TestBatchExecutor(
            (context, _) => Task.FromResult(BatchCaseExecution.Success(new Dictionary<string, double>
            {
                ["area"] = context.Model.Area,
            })),
            runtimeIdentity: TestBatchExecutor.Runtime(runtimeSeed));
    }
}
