namespace Statsarr.Services;

/// <summary>What changing files on the disk does now, and how far it is.</summary>
public sealed record FileStep(string Text, long Done, long Total)
{
    public double Percent => Total <= 0 ? 0 : Math.Min(100, 100.0 * Done / Total);

    /// <summary>Such as " · 2 of 7", or nothing for a single one.</summary>
    public static string Of(int number, int count) => count == 1 ? "" : $" · {number:N0} of {count:N0}";
}
