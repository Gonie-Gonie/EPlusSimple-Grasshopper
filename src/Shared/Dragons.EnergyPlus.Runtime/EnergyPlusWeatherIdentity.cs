using System.Security.Cryptography;
using System.Text;

namespace Dragons.EnergyPlus.Runtime;

/// <summary>Content identity of an EPW and the optional wind statistics used by EnergyPlus.</summary>
public sealed record EnergyPlusWeatherIdentity(string EpwSha256, string? StatSha256)
{
    public static EnergyPlusWeatherIdentity Read(string epwPath) => new(HashFile(epwPath), ReadStatSha256(epwPath));

    public static EnergyPlusWeatherIdentity ReadVerifiedEpw(string epwPath)
    {
        using var file = File.OpenRead(epwPath);
        using (var reader = new StreamReader(file, Encoding.UTF8, true, 1024, leaveOpen: true))
        {
            if (reader.ReadLine()?.StartsWith("LOCATION,", StringComparison.OrdinalIgnoreCase) != true)
            {
                throw new InvalidDataException("The weather artifact must begin with an EnergyPlus LOCATION header.");
            }
        }

        file.Position = 0;
        return new EnergyPlusWeatherIdentity(HashStream(file), ReadStatSha256(epwPath));
    }

    internal static string? ReadStatSha256(string epwPath)
    {
        string path = Path.ChangeExtension(epwPath, ".stat");
        return File.Exists(path) ? HashFile(path) : null;
    }

    public bool Matches(string epwPath) => Matches(Read(epwPath));

    public bool Matches(EnergyPlusWeatherIdentity? other) =>
        other is not null
        && string.Equals(EpwSha256, other.EpwSha256, StringComparison.OrdinalIgnoreCase)
        && string.Equals(StatSha256, other.StatSha256, StringComparison.OrdinalIgnoreCase);

    private static string HashFile(string path)
    {
        using var file = File.OpenRead(path);
        return HashStream(file);
    }

    private static string HashStream(Stream stream)
    {
#if NET6_0_OR_GREATER
        return Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();
#else
        using var hash = SHA256.Create();
        return BitConverter.ToString(hash.ComputeHash(stream)).Replace("-", string.Empty).ToLowerInvariant();
#endif
    }
}
