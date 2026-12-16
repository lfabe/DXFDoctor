using Doctor;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

namespace Desktop;

public partial class MainWindow
{
    IndicatorFormat format = new();
    readonly DispatcherTimer feedbackTimer = new() { Interval = TimeSpan.FromSeconds(3) };

    void SetUpIndicators(string settingsPath)
    {
        format = IndicatorFormat.Load(settingsPath);
        PrecisionBox.ItemsSource = new[] { "Авто" }
            .Concat(Enumerable.Range(0, IndicatorFormat.MaxDigits + 1).Select(n => n.ToString())).ToArray();
        PrecisionBox.SelectedIndex = (format.Digits ?? -1) + 1;
        PrecisionBox.SelectionChanged += (_, _) =>
        {
            if (PrecisionBox.SelectedIndex < 0) return;
            format = new(PrecisionBox.SelectedIndex == 0 ? null : PrecisionBox.SelectedIndex - 1);
            if (review != null)
            {
                var revision = preview?.After ?? review.Current;
                ShowIndicators(revision);
                ShowGeometry(revision);
            }
            if (!format.TrySave(settingsPath)) Notify("Не удалось сохранить точность. Она действует до закрытия окна.");
        };
        feedbackTimer.Tick += (_, _) =>
        {
            feedbackTimer.Stop();
            Feedback.Text = "";
        };
    }

    void Notify(string message)
    {
        Feedback.Text = message;
        feedbackTimer.Stop();
        feedbackTimer.Start();
    }

    void CopyIndicator(object sender, RoutedEventArgs e)
    {
        if (stale || sender is not Button { IsEnabled: true, Tag: string number }) return;
        try
        {
            Clipboard.SetText(number);
            Notify($"Скопировано: {number}");
        }
        catch (ExternalException)
        {
            Notify("Буфер обмена занят. Попробуйте ещё раз.");
        }
    }

    void ShowIndicators(Revision revision)
    {
        feedbackTimer.Stop();
        Feedback.Text = "";
        var metrics = revision.Check.Metrics;
        var data = ProductionStats.Calculate(revision.Check, View.ScaleMm, review!.Sheet);
        bool partial = revision.Check.Incomplete;
        void ShowReading(TextBlock text, Button copy, string label, IndicatorReading value)
        {
            text.Text = $"{label}   {value.Display}" + (partial && value.Number != null ? " (частично)" : "");
            copy.Tag = partial || stale ? null : value.Number;
            copy.IsEnabled = copy.Tag != null;
            copy.ToolTip = stale ? "Откройте исходный файл заново." :
                partial ? "Копирование недоступно до завершения проверки." :
                value.Number == null ? "Нет значения для копирования." :
                $"Скопировать число без единиц ({value.Unit})";
        }
        ShowReading(CutLength, CopyLength, "Длина резки", format.Measure(metrics.CutLengthMm, "мм"));
        ShowReading(Mass, CopyMass, "Масса", format.Mass(data.MassKg));

        string Unit(double? value, string unit) => format.Measure(value, unit).Display;
        Indicators.ItemsSource = new Dictionary<string, string>
        {
            ["Габариты"] = data.WidthMm is double width && data.HeightMm is double height
                ? $"{format.Number(width)} × {format.Number(height)} мм" : "—",
            ["Гравировка"] = Unit(metrics.EngravingLengthMm, "мм") +
                (partial && metrics.EngravingLengthMm != null ? " (частично)" : ""),
            ["Площадь детали"] = Unit(metrics.CutAreaMm2, "мм²"),
            ["Заготовка"] = Unit(data.BlankAreaMm2, "мм²"),
            ["Использование"] = Unit(data.UtilizationPercent, "%"),
            ["Внешние контуры"] = data.OutsideContours?.ToString() ?? "—",
            ["Отверстия"] = metrics.Holes?.ToString() ?? "—",
            ["Врезки (оценка)"] = data.EstimatedPierces?.ToString() ?? "—"
        };
    }

    void ShowGeometry(Revision revision)
    {
        var b = review!.Initial.Check.Metrics;
        var a = revision.Check.Metrics;
        static string Delta(int b, int a) => a == b ? $"{a}" : $"{b} → {a}";
        Stats.Text = $"Объекты   {Delta(b.Objects, a.Objects)}\nСегменты   {Delta(b.Segments, a.Segments)}\nКомпоненты   {Delta(b.Components, a.Components)}" +
            $"\nСвободные концы   {Delta(b.FreeEnds, a.FreeEnds)}\nПересечения   {Delta(b.Intersections, a.Intersections)}" +
            (a.LengthMm == null ? "" : "\n" + string.Join("\n", a.LengthMm.Select(pair => $"{pair.Key}   {format.Number(pair.Value)} мм")));
    }

    void ShowSelection()
    {
        SelectionTab.IsSelected = true;
        DetailScroll.ScrollToTop();
    }

    void ShowSummary()
    {
        SummaryTab.IsSelected = true;
        SummaryScroll.ScrollToTop();
    }
}
