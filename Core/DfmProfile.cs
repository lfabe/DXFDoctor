using System.Text.Json;

namespace Doctor;

public sealed record DfmProfile(string Name, string Machine = "", Sheet? Stock = null,
    double Hole = 0, double Slot = 0, double Web = 0, double EdgeClearance = 0, double Angle = 0,
    double MaxWidth = 0, double MaxHeight = 0, bool Rotate = true, double InsideRadius = 0, double Kerf = 0) : INamedPreset
{
    public static DfmProfile Example => new("Пример · сталь 3 мм", "Демонстрация",
        new Sheet("Сталь", 7850, 3), 6, 4, 3, 3, 35, 1500, 3000, true, 1.5, .2);

    public void Validate()
    {
        if (string.IsNullOrWhiteSpace(Name) || Name.Length > 80 || Machine == null || Machine.Length > 80 ||
            Stock is { IsValid: false } || Stock?.Material.Length > 80)
            throw new ArgumentException("Укажите название профиля и проверьте параметры материала.");
        double[] limits = [Hole, Slot, Web, EdgeClearance, Angle, MaxWidth, MaxHeight, InsideRadius, Kerf];
        if (limits.Any(x => !double.IsFinite(x) || x < 0 || x > 1e6) || Angle > 180)
            throw new ArgumentException("Укажите значения от 0 до 1 000 000 мм и угол от 0 до 180°.");
        if (limits.All(x => x == 0)) throw new ArgumentException("Включите хотя бы одно правило, задав положительный порог.");
    }
}

// Named presets are separate from per-document layer roles and unit overrides.
public interface INamedPreset
{
    string Name { get; }
    void Validate();
}

public sealed class DfmLibrary(string file) : PresetLibrary<DfmProfile>(file);

public class PresetLibrary<T>(string file) where T : class, INamedPreset
{
    public T[] Load()
    {
        if (!File.Exists(file)) return [];
        var profiles = JsonSerializer.Deserialize<T[]>(File.ReadAllBytes(file), Reports.Json)
            ?? throw new InvalidDataException("Не удалось прочитать сохранённые настройки.");
        foreach (var p in profiles)
            (p ?? throw new InvalidDataException("Пустой профиль.")).Validate();
        return profiles;
    }

    public void Save(T profile)
    {
        profile.Validate();
        Write(Load().Where(p => !StringComparer.OrdinalIgnoreCase.Equals(p.Name, profile.Name))
            .Append(profile).OrderBy(p => p.Name).ToArray());
    }

    public void Delete(string name) => Write(Load().Where(p => !StringComparer.OrdinalIgnoreCase.Equals(p.Name, name)).ToArray());

    void Write(T[] profiles)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(file))!);
        string tmp = file + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllBytes(tmp, JsonSerializer.SerializeToUtf8Bytes(profiles, Reports.Json));
            File.Move(tmp, file, true);
        }
        finally { File.Delete(tmp); }
    }
}
