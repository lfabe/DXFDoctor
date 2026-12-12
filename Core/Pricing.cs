namespace Doctor;

public enum PricingMode { PerMetre, MachineTime }
public enum MaterialBasis { None, Part, Blank }

public sealed record Tariff(string Name, PricingMode Mode = PricingMode.PerMetre,
    decimal CutPerMetre = 0, decimal EngravePerMetre = 0, decimal PerPierce = 0,
    decimal HourlyRate = 0, decimal CutMmPerMinute = 0, decimal EngraveMmPerMinute = 0, decimal PierceSeconds = 0,
    MaterialBasis Material = MaterialBasis.None, decimal PerKg = 0, decimal Setup = 0,
    decimal MarkupPercent = 0, decimal Minimum = 0) : INamedPreset
{
    public const decimal ValueLimit = 100000000;
    public static Tariff Example => new("Пример · условные ставки", PricingMode.PerMetre,
        50, 25, 2, 3600, 3000, 6000, .8m, MaterialBasis.None, 90, 100, 0, 150);

    public void Validate()
    {
        if (string.IsNullOrWhiteSpace(Name) || Name.Length > 80 || !Enum.IsDefined(Mode) || !Enum.IsDefined(Material))
            throw new ArgumentException("Укажите название тарифа и способ расчёта.");
        decimal[] values = [CutPerMetre, EngravePerMetre, PerPierce, HourlyRate, CutMmPerMinute, EngraveMmPerMinute,
            PierceSeconds, PerKg, Setup, MarkupPercent, Minimum];
        if (values.Any(x => x is < 0 or > ValueLimit) || MarkupPercent > 10000)
            throw new ArgumentException("Допустимы значения от 0 до 100 000 000 и наценка до 10 000%.");
        if (Mode == PricingMode.PerMetre && CutPerMetre <= 0)
            throw new ArgumentException("Укажите цену метра резки.");
        if (Mode == PricingMode.MachineTime && (HourlyRate <= 0 || CutMmPerMinute <= 0))
            throw new ArgumentException("Укажите цену часа и скорость резки.");
        if (Material != MaterialBasis.None && PerKg <= 0)
            throw new ArgumentException("Укажите цену килограмма материала.");
    }

    public string ModeLabel() => Mode == PricingMode.PerMetre ? "За метр" : "По времени";
    public string MaterialLabel() => Material switch
    {
        MaterialBasis.Part => "По массе детали",
        MaterialBasis.Blank => "По массе заготовки",
        _ => "Без материала"
    };
}

// All money amounts except UnitPrice are for the entire run of one drawing.
// Components are rounded once, after multiplying by quantity, to match the reports.
public sealed record CostBreakdown(int Quantity, decimal Cutting, decimal Engraving, decimal Piercing,
    decimal? MachineMinutes, decimal? ChargedKg, decimal Material, decimal Setup, decimal Markup, decimal MinimumExtra)
{
    public decimal Total => Cutting + Engraving + Piercing + Material + Setup + Markup + MinimumExtra;
    public decimal UnitPrice => Money(Total / Quantity);
    internal static decimal Money(decimal value) => decimal.Round(value, 2, MidpointRounding.AwayFromZero);
}

public sealed record CostResult(CostBreakdown? Amount, string? Reason = null);

public sealed record Pricing(Tariff Tariff, int Quantity = 1)
{
    public void Validate()
    {
        Tariff.Validate();
        if (Quantity is < 1 or > 1000000) throw new ArgumentException("Тираж — целое число от 1 до 1 000 000.");
    }

    public CostResult Calculate(Result check, double? scale, Sheet? sheet, bool pending = false)
    {
        Validate();
        if (pending) return new(null, "Подтвердите роль слоя «0».");
        if (check.Incomplete) return new(null, "Уточните единицы и роли слоёв. Проверка неполная.");
        var stats = ProductionStats.Calculate(check, scale, sheet);
        if (check.Blocking || stats.EstimatedPierces is not int pierces ||
            check.Metrics.CutLengthMm is not double cut || check.Metrics.EngravingLengthMm is not double engraving)
            return new(null, "Устраните ошибки и проверьте замкнутость контуров резки.");
        if (Tariff.Material != MaterialBasis.None && sheet is not { IsValid: true })
            return new(null, "Для стоимости материала выберите материал и задайте толщину.");
        if (Tariff.Mode == PricingMode.MachineTime && engraving > 0 && Tariff.EngraveMmPerMinute == 0)
            return new(null, "Задайте скорость гравировки для этого чертежа.");
        try
        {
            decimal cutMm = (decimal)cut * Quantity, engraveMm = (decimal)engraving * Quantity;
            decimal starts = (decimal)pierces * Quantity;
            decimal cutting, marking, piercing;
            decimal? minutes = null;
            if (Tariff.Mode == PricingMode.PerMetre)
            {
                cutting = cutMm / 1000 * Tariff.CutPerMetre;
                marking = engraveMm / 1000 * Tariff.EngravePerMetre;
                piercing = starts * Tariff.PerPierce;
            }
            else
            {
                decimal cutTime = cutMm / Tariff.CutMmPerMinute;
                decimal markTime = engraveMm == 0 ? 0 : engraveMm / Tariff.EngraveMmPerMinute;
                decimal pierceTime = starts * Tariff.PierceSeconds / 60;
                minutes = cutTime + markTime + pierceTime;
                cutting = cutTime * Tariff.HourlyRate / 60;
                marking = markTime * Tariff.HourlyRate / 60;
                piercing = pierceTime * Tariff.HourlyRate / 60;
            }
            decimal? kg = Tariff.Material switch
            {
                MaterialBasis.Part => (decimal?)stats.MassKg * Quantity,
                MaterialBasis.Blank => (decimal?)stats.BlankAreaMm2 * (decimal)sheet!.ThicknessMm *
                    (decimal)sheet.DensityKgM3 / 1000000000 * Quantity,
                _ => null
            };
            if (Tariff.Material != MaterialBasis.None && kg == null)
                return new(null, "Не удалось определить массу для расчёта.");
            var costs = new CostBreakdown(Quantity, CostBreakdown.Money(cutting), CostBreakdown.Money(marking),
                CostBreakdown.Money(piercing), minutes, kg, CostBreakdown.Money((kg ?? 0) * Tariff.PerKg),
                CostBreakdown.Money(Tariff.Setup), 0, 0);
            costs = costs with { Markup = CostBreakdown.Money(costs.Total * Tariff.MarkupPercent / 100) };
            costs = costs with { MinimumExtra = Math.Max(0, CostBreakdown.Money(Tariff.Minimum) - costs.Total) };
            if (costs.Total > 1e15m || minutes > 1e15m || kg > 1e15m) return TooLarge();
            return new(costs);
        }
        catch (OverflowException) { return TooLarge(); }
        static CostResult TooLarge() => new(null, "Расчёт превышает допустимый диапазон. Проверьте тариф и тираж.");
    }
}

public sealed record EstimateTotals(int Files, int Priced, int Quantity, decimal? Total,
    decimal? MachineMinutes, int TimedFiles)
{
    public static EstimateTotals Of(IEnumerable<CostResult?> results)
    {
        var rows = results.ToArray();
        var costs = rows.Select(row => row?.Amount).OfType<CostBreakdown>().ToArray();
        var times = costs.Select(c => c.MachineMinutes).OfType<decimal>().ToArray();
        return new(rows.Length, costs.Length, costs.Sum(c => c.Quantity), costs.Length == 0 ? null : costs.Sum(c => c.Total),
            times.Length == 0 ? null : times.Sum(), times.Length);
    }
}
