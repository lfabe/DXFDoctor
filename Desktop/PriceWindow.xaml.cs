using Doctor;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;

namespace Desktop;

public partial class PriceWindow : Window
{
    readonly (Review? Review, bool Pending)[] rows;
    readonly PresetLibrary<Tariff> library;
    bool loading;
    public Tariff? Choice { get; private set; }
    public int? Quantity { get; private set; }

    public PriceWindow((Review? Review, bool Pending)[] items, PresetLibrary<Tariff>? storage = null)
    {
        InitializeComponent();
        Width = Math.Min(Width, SystemParameters.WorkArea.Width);
        Height = Math.Min(Height, SystemParameters.WorkArea.Height);
        rows = items;
        library = storage ?? new(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "DXFDoctor", "tariffs.json"));
        var current = items.Select(i => i.Review?.Pricing).FirstOrDefault(p => p != null);
        bool mixed = items.Select(i => i.Review?.Pricing?.Tariff).Distinct().Count() > 1;
        Scope.Text = $"Файлов — {items.Length}. " + (mixed ? "Разные тарифы будут заменены выбранным. " : "") +
            "Пример содержит условные ставки. Укажите свои цены перед расчётом.";
        Copies.Text = (current?.Quantity ?? 1).ToString();
        KeepCopies.Visibility = rows.Length > 1 ? Visibility.Visible : Visibility.Collapsed;
        KeepCopies.IsChecked = rows.Select(i => i.Review?.Pricing?.Quantity ?? 1).Distinct().Count() > 1;
        Form.AddHandler(TextBoxBase.TextChangedEvent, new TextChangedEventHandler((_, _) => Update()));
        Form.AddHandler(ToggleButton.CheckedEvent, new RoutedEventHandler((_, _) => Update()));
        Form.AddHandler(ToggleButton.UncheckedEvent, new RoutedEventHandler((_, _) => Update()));
        Basis.SelectionChanged += (_, _) => Update();
        ShowTariff(current?.Tariff ?? new("Новый тариф"));
        Loaded += (_, _) => Try(() => Reload(current?.Tariff));
    }

    void Reload(Tariff? selected)
    {
        var tariffs = library.Load();
        Presets.ItemsSource = tariffs;
        Presets.SelectedItem = tariffs.FirstOrDefault(t => t == selected);
    }

    void Try(Action action)
    {
        try { action(); }
        catch (Exception ex) { MessageBox.Show(this, ex.Message, Title, MessageBoxButton.OK, MessageBoxImage.Warning); }
    }

    void Choose(object sender, SelectionChangedEventArgs e)
    {
        RemovePreset.IsEnabled = Presets.SelectedItem != null;
        Placeholder.Visibility = Presets.SelectedItem == null ? Visibility.Visible : Visibility.Collapsed;
        if (Presets.SelectedItem is Tariff t) ShowTariff(t);
    }

    void Example(object sender, RoutedEventArgs e)
    {
        Presets.SelectedIndex = -1;
        ShowTariff(Tariff.Example);
    }

    internal void ShowTariff(Tariff t)
    {
        loading = true;
        TitleInput.Text = t.Name;
        if (t.Mode == PricingMode.PerMetre) Metre.IsChecked = true;
        else Hourly.IsChecked = true;
        CutPrice.Text = t.CutPerMetre.ToString();
        MarkPrice.Text = t.EngravePerMetre.ToString();
        PiercePrice.Text = t.PerPierce.ToString();
        HourPrice.Text = t.HourlyRate.ToString();
        CutSpeed.Text = t.CutMmPerMinute.ToString();
        MarkSpeed.Text = t.EngraveMmPerMinute.ToString();
        PierceTime.Text = t.PierceSeconds.ToString();
        Basis.SelectedIndex = (int)t.Material;
        KgPrice.Text = t.PerKg.ToString();
        Setup.Text = t.Setup.ToString();
        Markup.Text = t.MarkupPercent.ToString();
        Minimum.Text = t.Minimum.ToString();
        loading = false;
        Update();
    }

    internal Tariff Read()
    {
        static decimal Number(TextBox input, bool active = true)
        {
            string text = input.Text.Trim().Replace(',', '.');
            if (decimal.TryParse(text, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out decimal n))
                return active || n <= Tariff.ValueLimit ? n : 0;
            if (!active) return 0;
            throw new ArgumentException("Заполните поля неотрицательными числами. Для пропуска расхода укажите 0.");
        }
        bool timed = Hourly.IsChecked == true;
        var tariff = new Tariff(TitleInput.Text.Trim(), timed ? PricingMode.MachineTime : PricingMode.PerMetre,
            Number(CutPrice, !timed), Number(MarkPrice, !timed), Number(PiercePrice, !timed),
            Number(HourPrice, timed), Number(CutSpeed, timed), Number(MarkSpeed, timed), Number(PierceTime, timed),
            (MaterialBasis)Basis.SelectedIndex, Number(KgPrice, Basis.SelectedIndex > 0),
            Number(Setup), Number(Markup), Number(Minimum));
        tariff.Validate();
        return tariff;
    }

    int? ReadCopies()
    {
        if (KeepCopies.IsChecked == true) return null;
        if (!int.TryParse(Copies.Text, out int n) || n is < 1 or > 1000000)
            throw new ArgumentException("Укажите тираж от 1 до 1 000 000 экземпляров на файл.");
        return n;
    }

    void Update()
    {
        if (loading) return;
        bool timed = Hourly.IsChecked == true;
        MetreFields.Visibility = timed ? Visibility.Collapsed : Visibility.Visible;
        TimeFields.Visibility = timed ? Visibility.Visible : Visibility.Collapsed;
        Copies.IsEnabled = KeepCopies.IsChecked != true;
        KgPrice.IsEnabled = Basis.SelectedIndex > 0;
        ModeHint.Text = timed ? "Время резки, гравировки и врезок оплачивается по одной часовой ставке."
            : "Стоимость по длине в метрах плюс плата за каждую врезку. Укажите 0 для бесплатной операции.";
        Caveat.Text = (Basis.SelectedIndex == 2 ? "Заготовка — прямоугольник по габаритам резки. " : "") +
            "Одна врезка на контур. Оценка без раскладки, холостых ходов и ускорений. Налоги отдельно не начисляются.";
        ResultTitle.Text = "Оценка тиража";
        Amount.Text = "—";
        QuantityHint.Text = "";
        Breakdown.ItemsSource = null;
        ApplyButton.IsEnabled = false;
        try
        {
            var tariff = Read();
            int? qty = ReadCopies();
            var results = rows.Select(i => i.Review is { } r
                ? new Pricing(tariff, qty ?? r.Pricing?.Quantity ?? 1)
                    .Calculate(r.Current.Check, r.Profile.Scale(r.Document), r.Sheet, i.Pending)
                : new CostResult(null, "Не удалось прочитать DXF.")).ToArray();
            var totals = EstimateTotals.Of(results);
            var costs = results.Select(r => r.Amount).OfType<CostBreakdown>().ToArray();
            Notice.Text = string.Join("\n", results.Where(r => r.Reason != null).Select(r => r.Reason).Distinct());
            ApplyButton.IsEnabled = true;
            if (totals.Priced != rows.Length) ResultTitle.Text = "Неполный расчёт";
            QuantityHint.Text = $"Учтено файлов {totals.Priced} из {totals.Files} · {totals.Quantity} экз.";
            if (totals.Total == null) return;
            Amount.Text = $"{totals.Total:N2} ₽";
            if (rows.Length == 1) QuantityHint.Text += $"\nЗа экземпляр   {costs[0].UnitPrice:N2} ₽";
            var parts = new Dictionary<string,string>();
            void Add(string caption, Func<CostBreakdown,decimal> selector) => parts[caption] = $"{costs.Sum(selector):N2} ₽";
            Add("Резка", c => c.Cutting);
            Add("Гравировка", c => c.Engraving);
            Add("Врезки", c => c.Piercing);
            if (totals.MachineMinutes != null) parts["Работа станка"] = $"{totals.MachineMinutes:N3} мин";
            if (tariff.Material != MaterialBasis.None)
            {
                parts["Учтено металла"] = $"{costs.Sum(c => c.ChargedKg):N3} кг";
                Add("Материал", c => c.Material);
            }
            Add("Подготовка", c => c.Setup);
            if (tariff.MarkupPercent != 0) Add("Наценка", c => c.Markup);
            if (costs.Any(c => c.MinimumExtra > 0)) Add("До минимума", c => c.MinimumExtra);
            Breakdown.ItemsSource = parts;
        }
        catch (ArgumentException ex) { Notice.Text = ex.Message; }
    }

    bool Confirm(string text) => MessageBox.Show(this, text, Title, MessageBoxButton.YesNo,
        MessageBoxImage.Question, MessageBoxResult.No) == MessageBoxResult.Yes;
    void Save(object sender, RoutedEventArgs e) => Try(() =>
    {
        var tariff = Read();
        if (library.Load().Any(t => string.Equals(t.Name, tariff.Name, StringComparison.OrdinalIgnoreCase)) &&
            !Confirm($"Заменить тариф «{tariff.Name}»?")) return;
        library.Save(tariff);
        Reload(tariff);
    });
    void Delete(object sender, RoutedEventArgs e) => Try(() =>
    {
        if (Presets.SelectedItem is not Tariff t || !Confirm($"Удалить сохранённый тариф «{t.Name}»?")) return;
        library.Delete(t.Name);
        Reload(null);
    });
    void Disable(object sender, RoutedEventArgs e) => DialogResult = true;
    void Apply(object sender, RoutedEventArgs e) => Try(() =>
    {
        Choice = Read();
        Quantity = ReadCopies();
        DialogResult = true;
    });

    internal static string Summary(Pricing pricing, CostResult result)
    {
        string title = $"{pricing.Tariff.Name} · {pricing.Tariff.ModeLabel()}";
        if (result.Amount is not { } cost) return $"{title}\n{result.Reason}";
        return $"{title}\n{cost.Quantity} экз. · {cost.UnitPrice:N2} ₽ за шт." +
            (cost.MachineMinutes == null ? "" : $"\nСтанок   {cost.MachineMinutes:N3} мин") +
            $"\n{pricing.Tariff.MaterialLabel()}";
    }
}
