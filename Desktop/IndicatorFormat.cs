using System.Globalization;
using System.IO;
using System.Text.Json;

namespace Desktop;

// These are presentation preferences, never part of a drawing, profile, or report.
internal sealed record IndicatorFormat(int? Digits = null)
{
    internal const int MaxDigits = 6;

    public string Number(double value) => value.ToString(Digits is int n ? $"F{n}" : "0.###", CultureInfo.CurrentCulture);

    public IndicatorReading Measure(double? value, string unit) =>
        new(value is double n && double.IsFinite(n) ? Number(n) : null, unit);

    public IndicatorReading Mass(double? kg) => kg is > 0 and < .001 ? Measure(kg * 1000, "г") : Measure(kg, "кг");

    public static IndicatorFormat Load(string path)
    {
        try
        {
            var saved = JsonSerializer.Deserialize<IndicatorFormat>(File.ReadAllBytes(path));
            return saved is { Digits: >= 0 and <= MaxDigits } ? saved : new();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return new();
        }
    }

    public bool TrySave(string path)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
            string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                File.WriteAllBytes(temp, JsonSerializer.SerializeToUtf8Bytes(this));
                File.Move(temp, path, true);
            }
            finally { File.Delete(temp); }
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }
}

internal readonly record struct IndicatorReading(string? Number, string Unit)
{
    public string Display => Number == null ? "—" : $"{Number} {Unit}";
}
