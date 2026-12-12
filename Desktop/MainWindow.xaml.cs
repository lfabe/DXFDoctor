using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Microsoft.Win32;
using Doctor;

namespace Desktop;

public partial class MainWindow : Window
{
    Review? review;
    Preview? preview;
    CancellationTokenSource? cancel;
    bool comparing;
    Revision? saved;
    bool stale;
    bool pendingCut;
    static readonly string Settings = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DXFDoctor", "laser.json");
    public MainWindow()
    {
        InitializeComponent();
        SizeChanged += (_, _) => BrandName.Visibility = ActualWidth < 1110 && review != null ? Visibility.Collapsed : Visibility.Visible;
        MaterialList.ItemsSource = new[] { "Не выбран" }.Concat(Material.Catalogue.Select(m => m.Name))
            .Append("Свой материал").ToArray();
        MaterialList.SelectedIndex = 0;
        Width = Math.Min(Width, SystemParameters.WorkArea.Width);
        Height = Math.Min(Height, SystemParameters.WorkArea.Height);
        Commands.Visibility = SaveTools.Visibility = Visibility.Collapsed;
        View.Coordinates += s => Position.Text = s;
        View.Pick += SelectEntity;
        PreviewKeyDown += UpdateShift;
        PreviewKeyUp += UpdateShift;
        Activated += async (_, _) =>
        {
            if (review == null || stale || cancel != null)
                return;
            var current = review;
            try
            {
                await Task.Run(() => Dxf.VerifySource(current.Document));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                if (current == review && cancel == null)
                    InvalidateReview();
            }
        };
        Closing += (_, e) =>
        {
            if (cancel != null)
            {
                cancel.Cancel();
                e.Cancel = true;
            }
            else if (!teaching && !Leave())
                e.Cancel = true;
        };
    }
    void InvalidateReview()
    {
        stale = true;
        StatusText.Text = "Не проверен · откройте исходник заново";
        StatusText.Foreground = Brushes.Firebrick;
        SaveTools.IsEnabled = Commands.IsEnabled = CleanButton.IsEnabled = Fix.IsEnabled = false;
        SetupPanel.IsEnabled = false;
        ReturnsButton.IsEnabled = OptimizeButton.IsEnabled = MarkButton.IsEnabled = false;
        Overlay.Visibility = Visibility.Visible;
        OverlayText.Text = "Исходный файл изменён или недоступен";
    }
    bool Confirm(string text) => MessageBox.Show(this, text, "DXF Doctor", MessageBoxButton.YesNo,
        MessageBoxImage.Warning, MessageBoxResult.No) == MessageBoxResult.Yes;
    bool Leave() => review == null || !review.CanUndo || review.Current.State == saved?.State ||
        Confirm("В сеансе есть неэкспортированные изменения. Закрыть чертёж и потерять их?");
    void Alert(string message) => MessageBox.Show(this, message, "DXF Doctor", MessageBoxButton.OK, MessageBoxImage.Information);
    async Task Run(string name, Func<CancellationToken, Task> work)
    {
        if (cancel != null)
            return;
        cancel = new();
        Shell.IsEnabled = false;
        Busy.Visibility = Visibility.Visible;
        Operation.Text = name;
        try
        {
            await work(cancel.Token);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { Alert(ex.Message); }
        finally { cancel.Dispose(); cancel = null; Busy.Visibility = Visibility.Collapsed; Shell.IsEnabled = true; }
    }
    void Cancel(object sender, RoutedEventArgs e) => cancel?.Cancel();
    static Profile DefaultProfile()
    {
        try
        {
            var p = JsonSerializer.Deserialize<Profile>(File.ReadAllBytes(Settings), Reports.Json)!;
            p.Validate();
            return p with
            {
                Layers = new(),
                Dfm = null,
                UnitMm = null
            };
        }
        catch { return new(new()); }
    }
    async void OpenFile(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog { Filter = "Чертёж DXF|*.dxf", Multiselect = true };
        if (dialog.ShowDialog(this) == true)
            await OpenPaths(dialog.FileNames);
    }
    void ShowBatch(object sender, RoutedEventArgs e) => OpenBatch([]);
    void OpenFolder(object sender, RoutedEventArgs e)
    {
        var picker = new OpenFolderDialog { Title = "Папка с DXF" };
        if (picker.ShowDialog(this) == true) OpenBatch([picker.FolderName]);
    }
    void OpenBatch(string[] paths)
    {
        if (cancel != null) return;
        new BatchWindow(DefaultProfile(), paths) { Owner = this }.ShowDialog();
    }
    internal async Task OpenPaths(string[] paths)
    {
        if (paths.Length == 1 && !Directory.Exists(paths[0])) await LoadDrawing(paths[0]);
        else OpenBatch(paths);
    }
    async void DropFile(object sender, DragEventArgs e)
    {
        if (cancel == null && e.Data.GetData(DataFormats.FileDrop) is string[] { Length: > 0 } paths)
            await OpenPaths(paths);
    }
    async void Example(object sender, RoutedEventArgs e) => await LoadDrawing(Path.Combine(AppContext.BaseDirectory, "Plate.dxf"), true);
    internal async Task LoadDrawing(string path, bool sample = false)
    {
        if (!Leave())
            return;
        await Run("Открытие и диагностика…", async ct =>
        {
            var loaded = await Task.Run(() =>
            {
                var doc = Dxf.Open(path, ct);
                var p = sample ? new Profile(new()
                {
                    ["CUT"] = Role.Cut,
                    ["MARK"] = Role.Engrave
                }) : DefaultProfile();
                bool suggestCut = !sample && doc.Layers.Where(l => l != Marking.Layer).ToArray() is ["0"];
                if (suggestCut)
                    p.Layers["0"] = Role.Cut;
                return (Review: new Review(doc, p, ct), SuggestCut: suggestCut);
            }, ct);
            ct.ThrowIfCancellationRequested();
            review = loaded.Review;
            pendingCut = loaded.SuggestCut;
            saved = null;
            stale = false;
            Fix.IsEnabled = true;
            View.Hidden.Clear();
            View.SetMeasuring(false);
            MeasureTools.Visibility = Visibility.Collapsed;
            MeasureChoice.SelectedIndex = 0;
            MaterialList.SelectedIndex = sample ? 1 : 0;
            DensityInput.Text = sample ? Material.Catalogue[0].DensityKgM3.ToString() : "";
            ThicknessInput.Text = sample ? "3" : "";
            Position.Text = "Колесо — масштаб    •    Перетаскивание — панорама";
            Ruler.Content = "Линейка";
            Filter.SelectedIndex = 0;
            Title = Path.GetFileName(path) + "   ·   DXF Doctor";
            Welcome.Visibility = Visibility.Collapsed;
            Workspace.Visibility = Commands.Visibility = SaveTools.Visibility = Visibility.Visible;
            Refresh();
            Workspace.UpdateLayout();
            View.Fit();
        });
    }
    static bool NeedsSetup(Issue issue) => issue.Code is "STR-001" or "STR-003" or "STR-005";
    void CompleteSetup(object sender, RoutedEventArgs e)
    {
        if (review == null || stale || preview != null) return;
        if (!pendingCut || review.Current.Check.Issues.Any(NeedsSetup))
        {
            Configure(sender, e);
            return;
        }
        // The preview already used this exact profile. Keep the view and sheet inputs.
        var selected = Issues.SelectedItem;
        Issues.SelectedItem = null;
        pendingCut = false;
        Refresh();
        Issues.SelectedItem = selected;
    }
    async void Configure(object sender, RoutedEventArgs e)
    {
        if (teaching) { new HelpWindow("layers") { Owner = this }.ShowDialog(); return; }
        if (review == null || preview != null || stale)
            return;
        var dialog = new ProfileWindow(review.Document, review.Profile) { Owner = this };
        if (dialog.ShowDialog() != true || stale || !Leave())
            return;
        var profile = dialog.Choice!;
        await Run("Проверка по профилю…", async ct =>
        {
            var next = await Task.Run(() => new Review(review.Document, profile, ct) { Pricing = review.Pricing }, ct);
            ct.ThrowIfCancellationRequested();
            review = next;
            pendingCut = false;
            saved = null;
            Refresh();
            View.Fit();
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(Settings)!);
                File.WriteAllBytes(Settings, JsonSerializer.SerializeToUtf8Bytes(profile with
                {
                    Layers = new(),
                    Dfm = null,
                    UnitMm = null
                }, Reports.Json));
            }
            catch (IOException) { Alert("Профиль действует только в этом сеансе. Не удалось записать настройки."); }
        });
    }
    internal PriceWindow PriceDialog(PresetLibrary<Tariff>? library = null) => new([(review, pendingCut)], library) { Owner = this };
    void ConfigurePrice(object sender, RoutedEventArgs e)
    {
        if (review == null || preview != null || stale) return;
        var dialog = PriceDialog();
        if (dialog.ShowDialog() == true && !stale)
            ApplyPrice(dialog.Choice == null ? null : new Pricing(dialog.Choice, dialog.Quantity ?? 1));
    }
    internal void ApplyPrice(Pricing? pricing)
    {
        if (review == null || preview != null) return;
        review.Pricing = pricing;
        UpdateStock(review.Current);
        PropertiesPanel.ScrollToTop();
    }
    async void ConfigureDfm(object sender, RoutedEventArgs e)
    {
        if (review == null || preview != null || stale) return;
        var dialog = new DfmWindow(review.Profile.Dfm) { Owner = this };
        if (dialog.ShowDialog() == true && !stale) await ApplyDfm(dialog.Choice);
    }
    internal Task ApplyDfm(DfmProfile? profile) => Run("Проверка технологичности…", async ct =>
    {
        var current = review!;
        var next = await Task.Run(() =>
        {
            Dxf.VerifySource(current.Document);
            return current.WithDfm(profile, ct);
        }, ct);
        ct.ThrowIfCancellationRequested();
        review = next;
        if (profile?.Stock is Sheet stock)
        {
            if (!MaterialList.Items.Contains(stock.Material))
                MaterialList.ItemsSource = MaterialList.Items.Cast<string>().Append(stock.Material).ToArray();
            MaterialList.SelectedItem = stock.Material;
            DensityInput.Text = stock.DensityKgM3.ToString("0.###############");
            ThicknessInput.Text = stock.ThicknessMm.ToString("0.###############");
        }
        Filter.SelectedIndex = 0;
        Refresh();
        View.Fit();
    });
    async void Recheck(object sender, RoutedEventArgs e)
    {
        if (review == null || preview != null)
            return;
        await Run("Повторная диагностика…", async ct =>
        {
            try
            {
                await Task.Run(() => Dxf.VerifySource(review.Document), ct);
            }
            catch (IOException) { InvalidateReview(); throw; }
            var state = review.Current.State;
            var check = await Task.Run(() => Inspector.Run(review.Document, state, review.Profile, ct), ct);
            if (check.Status != review.Current.Check.Status || check.Issues.Length != review.Current.Check.Issues.Length)
                throw new InvalidDataException("Диагностика изменилась. Откройте файл заново.");
            Refresh();
            Position.Text = "Повторная проверка завершена  ·  " + StatusText.Text;
        });
    }
    static string Label(Status status) => status switch
    {
        Status.Incomplete => "Проверка неполная",
        Status.Failed => "Требует исправления",
        Status.Warnings => "Проверен с предупреждениями",
        _ => "Проверка пройдена"
    };
    static string Units(double? mm) => mm switch { 1 => "мм", 25.4 => "дюймы", 10 => "см", 1000 => "м", _ => "единицы не заданы" };
    static string Size(Box? box, double? scale) => box is Box b ?
        $"{b.Width * (scale ?? 1):0.####} × {b.Height * (scale ?? 1):0.####} " + (scale == null ? "ед." : "мм") : "—";
    void Refresh()
    {
        if (review == null)
            return;
        preview = null;
        comparing = false;
        var doc = review.Document;
        var p = review.Profile;
        var rev = review.Current;
        BrandName.Visibility = ActualWidth < 1110 ? Visibility.Collapsed : Visibility.Visible;
        var check = rev.Check;
        OptimizationList.Visibility = Visibility.Collapsed;
        OptimizationList.ItemsSource = null;
        Issues.Visibility = Visibility.Visible;
        OptimizeButton.IsEnabled = !pendingCut && check.Metrics.Nesting != null;
        MarkButton.IsEnabled = OptimizeButton.IsEnabled && !rev.State.Entities.Any(o => o.Layer == Marking.Layer);
        MarkButton.ToolTip = MarkButton.IsEnabled ? "Добавить обозначение на слой гравировки DD_MARK" :
            "Подтвердите резку и проверьте контуры. Повторная маркировка недоступна.";
        OptimizeButton.ToolTip = OptimizeButton.IsEnabled ? "Объединение отрезков и упрощение с контролем отклонения" :
            "Подтвердите роли слоёв и устраните ошибки контуров резки";
        View.Objects = rev.State.Entities;
        View.Profile = p;
        View.ScaleMm = check.Issues.Any(i => i.Code == "STR-001") ? null : p.Scale(doc);
        View.Ghost = [];
        View.MarkOptimization(null);
        View.ReturnMarkers = [];
        View.Markers = check.Issues;
        View.Selected = [];
        View.Focused = null;
        View.InvalidateVisual();
        Overlay.Visibility = CancelPreview.Visibility = Visibility.Collapsed;
        Compare.Content = "Сравнить";
        Compare.IsEnabled = review.CanUndo;
        Issues.IsEnabled = Commands.IsEnabled = Filter.IsEnabled = Layers.IsEnabled = true;
        SaveTools.IsEnabled = !pendingCut;
        bool setup = check.Issues.Any(NeedsSetup);
        SetupPanel.IsEnabled = true;
        SetupPanel.Visibility = pendingCut || setup ? Visibility.Visible : Visibility.Collapsed;
        SetupHint.Text = setup
            ? check.Issues.Any(i => i.Code == "STR-001") ? "Уточните единицы чертежа и роли слоёв для расчёта в миллиметрах."
                : "Назначьте роли всем слоям. Для расчёта детали нужен хотя бы один слой резки."
            : "Весь слой «0» учтён как резка. Подтвердите роль для исправлений и экспорта.";
        SetupButton.Content = setup ? "Настроить профиль" : "Подтвердить резку";
        StatsTitle.Text = pendingCut ? "Предварительный расчёт" : "Показатели";
        Undo.IsEnabled = review.CanUndo;
        Redo.IsEnabled = review.CanRedo;
        CleanButton.IsEnabled = !pendingCut && check.Issues.Any(i => i.Fix is ActionKind.Duplicate or ActionKind.Merge);
        int returns = check.Issues.Count(i => i.Fix == ActionKind.TrimReturn);
        ReturnsButton.Visibility = returns > 0 && !pendingCut ? Visibility.Visible : Visibility.Collapsed;
        ReturnsButton.Content = $"Убрать возвраты ({returns})";
        ReturnsButton.IsEnabled = !pendingCut;
        ExportButton.IsEnabled = !pendingCut && !check.Incomplete && (!check.Blocking || p.Draft);
        int N(Level l) => check.Issues.Count(i => i.Level == l);
        Counts.Text = $"Ошибки  {N(Level.Error)}    •    Внимание  {N(Level.Warning)}\nНе проверено  {N(Level.Incomplete)}";
        FileText.Text = $"{Path.GetFileName(doc.Path)}    /    {doc.Version}    /    {Units(View.ScaleMm)}    /    {Size(check.Metrics.Bounds, View.ScaleMm)}    /    {p.Name}";
        FileText.ToolTip = doc.Path + "  ·  " + doc.EncodingName;
        StatusText.Text = pendingCut && !setup ? "Подтвердите роль слоя «0»" : Label(check.Status);
        StatusText.Foreground = !pendingCut && check.Status == Status.Passed ? (Brush)FindResource("Teal") : Brushes.SaddleBrown;
        Journal.Text = rev.State.Changes.Length == 0 ? "Изменений пока нет" : string.Join("\n", rev.State.Changes.Select((c, i) => $"{i + 1}. {c.Description}" + (c.DeviationMm > 0 ? $" · {c.DeviationMm:0.######} мм" : "")));
        Layers.Children.Clear();
        foreach (var layer in doc.Layers.Union(rev.State.Entities.Select(o => o.Layer)))
        {
            var cb = new CheckBox
            {
                IsChecked = !View.Hidden.Contains(layer),
                Margin = new(3, 4, 0, 4),
                Content = new TextBlock { Text = layer + "  ·  " + ProfileWindow.Label(p.Of(layer)), TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 190 },
                ToolTip = layer
            };
            cb.Click += (_, _) =>
            {
                if (cb.IsChecked == true) View.Hidden.Remove(layer);
                else View.Hidden.Add(layer);
                View.SetMeasuring(View.Measuring);
                View.InvalidateVisual();
            };
            Layers.Children.Add(cb);
        }
        SetStats(rev);
        FilterList();
        ClearSelection();
        UpdateLesson();
        if (stale)
            InvalidateReview();
    }
    void SetStats(Revision revision)
    {
        var b = review!.Initial.Check.Metrics;
        var a = revision.Check.Metrics;
        View.ShapeMetrics = a;
        FillButton.IsEnabled = a.Nesting != null;
        FillButton.Content = View.FillMaterial && FillButton.IsEnabled ? "Заливка ✓" : "Заливка";
        FillButton.ToolTip = FillButton.IsEnabled ? "Материал и отверстия. Покажите все слои резки для заливки."
            : "Заливка доступна после определения замкнутых контуров и площади.";
        View.InvalidateVisual();
        UpdateStock(revision);
        CutLength.Text = a.CutLengthMm is double length
            ? $"Длина резки   {length:0.###} мм" + (revision.Check.Incomplete ? " (частично)" : "")
            : "Длина резки   —";
        static string Delta(int b, int a) => a == b ? $"{a}" : $"{b} → {a}";
        Stats.Text = $"Объекты   {Delta(b.Objects, a.Objects)}\nСегменты   {Delta(b.Segments, a.Segments)}\nКомпоненты   {Delta(b.Components, a.Components)}" +
            $"\nСвободные концы   {Delta(b.FreeEnds, a.FreeEnds)}\nПересечения   {Delta(b.Intersections, a.Intersections)}" +
            (a.LengthMm == null ? "" : "\n" + string.Join("\n", a.LengthMm.Select(pair => $"{pair.Key}   {pair.Value:0.###} мм")));
    }
    void MaterialChanged(object sender, SelectionChangedEventArgs e)
    {
        int index = MaterialList.SelectedIndex - 1;
        DensityInput.IsEnabled = index >= 0;
        DensityInput.Text = index >= 0 && index < Material.Catalogue.Count
            ? Material.Catalogue[index].DensityKgM3.ToString() : "";
        if (review != null) UpdateStock(preview?.After ?? review.Current);
    }
    void SheetChanged(object sender, TextChangedEventArgs e)
    {
        if (review != null) UpdateStock(preview?.After ?? review.Current);
    }
    void UpdateStock(Revision revision)
    {
        if (review == null) return;
        static double Number(TextBox input) =>
            double.TryParse(input.Text.Trim().Replace(',', '.'), System.Globalization.NumberStyles.AllowDecimalPoint,
                System.Globalization.CultureInfo.InvariantCulture, out double value) ? value : 0;
        var sheet = new Sheet(MaterialList.SelectedItem as string ?? "", Number(DensityInput), Number(ThicknessInput));
        var dfm = review.Profile.Dfm;
        review.Sheet = dfm?.Stock ?? (MaterialList.SelectedIndex > 0 && sheet.IsValid ? sheet : null);
        MaterialList.IsEnabled = ThicknessInput.IsEnabled = dfm?.Stock == null;
        DensityInput.IsEnabled = MaterialList.IsEnabled && MaterialList.SelectedIndex > 0;
        DfmHint.Visibility = dfm == null ? Visibility.Collapsed : Visibility.Visible;
        DfmHint.Text = $"DFM · {dfm?.Name}\n{revision.Check.DfmStatus}";
        var data = ProductionStats.Calculate(revision.Check, View.ScaleMm, review.Sheet);
        CostTotal.Visibility = CostNotes.Visibility = review.Pricing == null ? Visibility.Collapsed : Visibility.Visible;
        if (review.Pricing is { } pricing && review.Estimate(revision, pendingCut) is { } estimate)
        {
            CostTotal.Text = estimate.Amount is { } cost ? $"Тираж   {cost.Total:N2} ₽" : "Стоимость   —";
            CostNotes.Text = PriceWindow.Summary(pricing, estimate);
        }
        var metrics = revision.Check.Metrics;
        static string Unit(double? n, string unit) => n is double value ? $"{value:0.###} {unit}" : "—";
        Mass.Text = "Масса   " + (data.MassKg is > 0 and < .001 ? Unit(data.MassKg * 1000, "г") : Unit(data.MassKg, "кг"));
        Indicators.ItemsSource = new Dictionary<string, string>
        {
            ["Габариты"] = data.WidthMm == null ? "—" : $"{data.WidthMm:0.###} × {data.HeightMm:0.###} мм",
            ["Гравировка"] = Unit(metrics.EngravingLengthMm, "мм") +
                (revision.Check.Incomplete && metrics.EngravingLengthMm != null ? " (частично)" : ""),
            ["Площадь детали"] = Unit(metrics.CutAreaMm2, "мм²"),
            ["Заготовка"] = Unit(data.BlankAreaMm2, "мм²"),
            ["Использование"] = Unit(data.UtilizationPercent, "%"),
            ["Внешние контуры"] = data.OutsideContours?.ToString() ?? "—",
            ["Отверстия"] = metrics.Holes?.ToString() ?? "—",
            ["Врезки (оценка)"] = data.EstimatedPierces?.ToString() ?? "—"
        };
        StockHint.Text = revision.Check.Issues.Any(NeedsSetup)
            ? "Нажмите «Настроить профиль» в панели диагностики."
            : metrics.CutAreaMm2 == null
            ? "Площадь и масса недоступны. Проверьте роли, единицы и замкнутость контуров."
            : "Заготовка по габаритам резки. Одна врезка на контур.";
        SheetHint.Text = dfm?.Stock != null ? "Материал и толщина заданы в профиле DFM."
            : MaterialList.SelectedIndex == 0 ? "Для массы выберите материал и задайте толщину."
            : review.Sheet == null ? "Укажите толщину до 10 000 мм и плотность до 100 000 кг/м³. Оба значения должны быть больше нуля."
            : "Уточните плотность для вашей марки.";
    }
    void FilterChanged(object sender, SelectionChangedEventArgs e)
    {
        if (review != null && preview == null)
        {
            FilterList();
            ClearSelection();
        }
    }
    void FilterList()
    {
        var items = review!.Current.Check.Issues.Where(i => Filter.SelectedIndex switch
        {
            1 => i.Level == Level.Error,
            2 => i.Level == Level.Warning,
            3 => i.Level == Level.Incomplete,
            4 => i.Fix != ActionKind.None,
            5 => i.IsDfm,
            _ => true
        }).ToArray();
        Issues.ItemsSource = items;
        NoIssues.Visibility = items.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
    }
    void ClearSelection()
    {
        View.Selected = [];
        View.Focused = null;
        View.InvalidateVisual();
        DetailTitle.Text = "Свойства";
        Detail.Text = review!.Current.Check.Incomplete ?
            "Проверка неполная. Уточните единицы и роли в профиле. Замечания «?» блокируют экспорт DXF." :
            "Выберите замечание в списке или объект на чертеже.";
        Fix.Visibility = Visibility.Collapsed;
    }
    void SelectEntity(Entity? entity)
    {
        if (preview != null)
            return;
        Issues.SelectedItem = null;
        ClearSelection();
        if (entity == null)
            return;
        View.Selected = [entity.Id];
        DetailTitle.Text = $"#{entity.Id}   {entity.Type}";
        Detail.Text = $"Слой   {entity.Layer}\nРоль   {ProfileWindow.Label(review!.Profile.Of(entity.Layer))}\nHandle   {entity.Handle}\nСегменты   {entity.Edges.Length}" +
            $"\nДлина   {entity.Edges.Sum(e => e.Length):0.######} {Units(View.ScaleMm)}";
        if (entity.Edges.Length == 1)
        {
            var edge = entity.Edges[0];
            if (!edge.Circle)
                Detail.Text += $"\nНачало   {edge.A}\nКонец   {edge.B}";
            if (!edge.Line)
                Detail.Text += $"\nЦентр   {edge.C}\nРадиус   {edge.Radius:0.######}";
        }
        View.InvalidateVisual();
    }
    Issue RepairFor(Issue issue) =>
        View.RelatedOverlap(issue) is { Fix: ActionKind.TrimReturn } trim ? trim : issue;

    void SelectIssue(object sender, SelectionChangedEventArgs e)
    {
        if (preview != null || Issues.SelectedItem is not Issue issue)
            return;
        PropertiesPanel.ScrollToTop();
        var repair = RepairFor(issue);
        bool trim = repair.Fix == ActionKind.TrimReturn;
        DetailTitle.Text = issue.Code + "   " + issue.Text;
        Detail.Text = (issue.Ids == null ? "" : "Объекты   #" + string.Join(", #", issue.Ids) + "\n") +
            (issue.At == null ? "" : "X / Y   " + issue.At + "\n") +
            (issue.Target == null ? "" : "К точке   " + issue.Target + "\n") +
            (issue.ValueMm == null ? "" : issue.OverlapSpan != null ? $"Длина наложения   {issue.ValueMm:0.########} мм\n" : $"Величина   {issue.ValueMm:0.########} мм\n") +
            (trim ? $"Предел возврата   {review!.Profile.ReturnLimit:0.########} мм\n" :
                issue.LimitMm == null ? "" : issue.OverlapSpan != null ? $"Допуск по линии   {issue.LimitMm:G6} мм\n" : $"Порог   {issue.LimitMm:0.########} мм\n") +
            (issue.Fix == ActionKind.Close ? $"Бюджет   {review!.Profile.Budget} мм\n" : "") +
            (trim ? $"\nУкоротить #{repair.Ids![0]} до угла и удалить обратный отрезок #{repair.Ids[1]}.\n" : "") +
            (repair.Fix == ActionKind.None ? "\n" + (NeedsSetup(issue) ? "Нажмите «Настроить профиль» в панели диагностики." : "Требуется ручная проверка.") :
                pendingCut ? "\nДля исправления подтвердите роль слоя." : "");
        if (issue.IsDfm)
            Detail.Text = $"DFM · {review!.Profile.Dfm?.Name}\n{issue.Measurement}\n" +
                (issue.At == null ? "" : $"X / Y   {issue.At}\n") +
                (issue.Ids == null ? "" : "Объекты   #" + string.Join(", #", issue.Ids) + "\n") +
                "\nПроверьте чертёж и пороги в меню DFM.";
        Fix.Content = trim ? "Предпросмотр возврата" : "Предпросмотр";
        Fix.Visibility = pendingCut || repair.Fix == ActionKind.None ? Visibility.Collapsed : Visibility.Visible;
        if (NeedsSetup(issue))
        {
            View.Selected = [];
            View.Focused = null;
            View.Fit();
            return;
        }
        if (issue.Ids != null)
            foreach (var o in review!.Current.State.Entities.Where(o => issue.Ids.Contains(o.Id)))
                View.Hidden.Remove(o.Layer);
        foreach (CheckBox box in Layers.Children)
            box.IsChecked = !View.Hidden.Contains((string)box.ToolTip);
        View.Locate(issue);
    }
    async void Clean(object sender, RoutedEventArgs e) => await Plan(null);
    async void MarkClick(object sender, RoutedEventArgs e)
    {
        if (review == null || stale || preview != null) return;
        var dialog = new MarkWindow(review.Document.Path, 1) { Owner = this };
        if (dialog.ShowDialog() == true) await Plan(null, marking: dialog.Choice);
    }
    async void OptimizeClick(object sender, RoutedEventArgs e)
    {
        if (review == null || stale || preview != null) return;
        var dialog = new OptimizeWindow(1, review.Profile.Budget) { Owner = this };
        if (dialog.ShowDialog() == true) await Plan(null, optimization: dialog.Choice);
    }
    void LocateOptimization(object sender, SelectionChangedEventArgs e)
    {
        if (OptimizationList.SelectedItem is Change change) View.LocateChange(change);
    }
    async void TrimReturns(object sender, RoutedEventArgs e) => await Plan(null, allReturns: true);
    async void Repair(object sender, RoutedEventArgs e)
    {
        if (preview != null)
        {
            try { Dxf.VerifySource(review!.Document); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Refresh();
                InvalidateReview();
                return;
            }
            review!.Apply(preview);
            Refresh();
            View.Fit();
        }
        else if (Issues.SelectedItem is Issue issue)
            await Plan(RepairFor(issue));
    }
    internal async Task Plan(Issue? issue, bool allReturns = false, OptimizationOptions? optimization = null, Marking? marking = null)
    {
        if (pendingCut || stale || preview != null) return;
        await Run("Проверка исправлений…", async ct =>
        {
            var plan = await Task.Run(() =>
            {
                Dxf.VerifySource(review!.Document);
                if (marking != null) return marking.Prepare(review, ct: ct);
                return optimization != null ? review.Optimize(optimization, ct) :
                    allReturns ? review.PrepareReturns(ct) : review.Prepare(issue, ct);
            }, ct);
            ct.ThrowIfCancellationRequested();
            if (plan == null)
            {
                ClearSelection();
                PropertiesPanel.ScrollToTop();
                DetailTitle.Text = "Оптимизация";
                Detail.Text = "Нет подходящих участков в пределах заданного допуска. Чертёж не изменён.";
                return;
            }
            preview = plan;
            PropertiesPanel.ScrollToTop();
            ReturnsButton.IsEnabled = OptimizeButton.IsEnabled = MarkButton.IsEnabled = false;
            Commands.IsEnabled = SaveTools.IsEnabled = Layers.IsEnabled = Filter.IsEnabled = Issues.IsEnabled = CleanButton.IsEnabled = Compare.IsEnabled = false;
            Fix.Visibility = CancelPreview.Visibility = Overlay.Visibility = Visibility.Visible;
            Fix.Content = "Подтвердить изменения";
            var ids = plan.Changes.SelectMany(c => c.Affected).ToHashSet();
            View.Objects = plan.After.State.Entities;
            View.Ghost = plan.Before.State.Entities.Where(o => ids.Contains(o.Id)).ToArray();
            View.MarkOptimization(plan);
            View.ReturnMarkers = allReturns ? plan.Changes.Select(c => c.To!.Value).ToArray() : [];
            View.Selected = ids.ToArray();
            View.Markers = plan.After.Check.Issues;
            View.Focused = issue;
            foreach (var o in View.Ghost)
                View.Hidden.Remove(o.Layer);
            OverlayText.Text = allReturns ? "Предпросмотр   •   жёлтым отмечены места возвратов" :
                "Предпросмотр   •   пунктир — до, бирюзовый — после";
            DetailTitle.Text = "Предпросмотр";
            var lengthChange = allReturns || issue?.Fix == ActionKind.TrimReturn
                ? $"Длина резки   {plan.Before.Check.Metrics.CutLengthMm:0.###} → {plan.After.Check.Metrics.CutLengthMm:0.###} мм\n" : "";
            Detail.Text = $"Замечания   {plan.Before.Check.Issues.Length} → {plan.After.Check.Issues.Length}\n" +
                lengthChange +
                $"Изменения   {plan.Changes.Length}\nОтклонение   {plan.Changes.Max(c => c.DeviationMm):0.########} мм\n" +
                string.Join("\n", plan.Changes.Take(6).Select(c => c.Description)) + (plan.Changes.Length > 6 ? "\n…" : "");
            if (marking != null)
            {
                View.Hidden.Remove(Marking.Layer);
                Issues.Visibility = NoIssues.Visibility = Visibility.Collapsed;
                OptimizationList.ItemsSource = plan.Changes;
                OptimizationList.Visibility = Visibility.Visible;
                Counts.Text = "Маркировка · гравировка\nВыберите надпись для приближения";
                DetailTitle.Text = "Маркировка · просмотр";
                OverlayText.Text = "Бирюзовый — штрихи маркировки";
                Detail.Text = plan.MarkSummary;
            }
            if (optimization != null)
            {
                Issues.Visibility = NoIssues.Visibility = Visibility.Collapsed;
                OptimizationList.ItemsSource = plan.Changes;
                OptimizationList.Visibility = Visibility.Visible;
                Counts.Text = $"Оптимизация · участков {plan.Changes.Length}\nВыберите участок для приближения";
                DetailTitle.Text = "Оптимизация · просмотр";
                OverlayText.Text = "Пунктир — исходник   •   жёлтые точки — убираемые вершины";
                Detail.Text = plan.OptimizationSummary;
            }
            SetStats(plan.After);
            UpdateLesson();
            if (issue == null)
                View.Fit();
            else
                View.InvalidateVisual();
        });
    }
    void Discard(object sender, RoutedEventArgs e)
    {
        Refresh();
        View.Fit();
    }
    void UndoClick(object sender, RoutedEventArgs e)
    {
        review?.Undo();
        Refresh();
        View.Fit();
    }
    void RedoClick(object sender, RoutedEventArgs e)
    {
        review?.Redo();
        Refresh();
        View.Fit();
    }
    void Fit(object sender, RoutedEventArgs e) => View.Fit();
    void ZoomIn(object sender, RoutedEventArgs e) => View.Zoom(1.4);
    void ZoomOut(object sender, RoutedEventArgs e) => View.Zoom(1 / 1.4);
    void Measure(object sender, RoutedEventArgs e)
    {
        View.SetMeasuring(!View.Measuring);
        Ruler.Content = View.Measuring ? "Завершить" : "Линейка";
        MeasureTools.Visibility = View.Measuring ? Visibility.Visible : Visibility.Collapsed;
        if (View.Measuring) View.Focus();
    }
    void MeasureChanged(object sender, SelectionChangedEventArgs e)
    {
        if (View == null || MeasureChoice.SelectedIndex < 0) return;
        View.Mode = (MeasureMode)MeasureChoice.SelectedIndex;
        Magnet.Visibility = View.Mode == MeasureMode.Distance ? Visibility.Visible : Visibility.Collapsed;
        View.SetMeasuring(View.Measuring);
    }
    void ToggleFill(object sender, RoutedEventArgs e)
    {
        View.FillMaterial = !View.FillMaterial;
        FillButton.Content = View.FillMaterial ? "Заливка ✓" : "Заливка";
        View.InvalidateVisual();
    }
    void ToggleDimensions(object sender, RoutedEventArgs e)
    {
        View.Dimensions = !View.Dimensions;
        DimsButton.Content = View.Dimensions ? "Габариты ✓" : "Габариты";
        View.InvalidateVisual();
    }
    void UpdateShift(object sender, KeyEventArgs e)
    {
        if (e.Key is Key.LeftShift or Key.RightShift) View.RefreshPointer();
    }
    void ToggleMagnet(object sender, RoutedEventArgs e)
    {
        View.ToggleSnap();
        Magnet.Content = View.SnapEnabled ? "Магнит ✓" : "Магнит выкл.";
        View.Focus();
    }
    void ToggleCompare(object sender, RoutedEventArgs e)
    {
        comparing = !comparing;
        Compare.Content = comparing ? "Скрыть исходник" : "Сравнить";
        Overlay.Visibility = comparing ? Visibility.Visible : Visibility.Collapsed;
        OverlayText.Text = "Пунктир — исходные объекты";
        var changed = review!.Current.State.Changes.SelectMany(c => c.Affected).ToHashSet();
        View.Ghost = comparing ? review.Document.Original.Where(o => changed.Contains(o.Id)).ToArray() : [];
        View.InvalidateVisual();
    }
    async void SaveReport(object sender, RoutedEventArgs e)
    {
        if (review == null || pendingCut)
            return;
        var picker = new SaveFileDialog { Filter = "Отчёт JSON|*.json", FileName = Path.GetFileNameWithoutExtension(review.Document.Path) + "_review.json", OverwritePrompt = false };
        if (picker.ShowDialog(this) == true)
            await Run("Запись отчёта…", ct => Task.Run(() => Reports.Save(review, picker.FileName), ct));
    }
    async void Export(object sender, RoutedEventArgs e)
    {
        if (review == null || pendingCut)
            return;
        bool draft = review.Current.Check.Blocking;
        if (draft && !Confirm("Остались ошибки. Сохранить промежуточный DXF со статусом «Требует исправления»?"))
            return;
        var picker = new SaveFileDialog { Filter = "DXF и отчёт JSON|*.dxf", FileName = Path.GetFileNameWithoutExtension(review.Document.Path) + (draft ? "_draft" : "_checked") + ".dxf", OverwritePrompt = false };
        if (picker.ShowDialog(this) != true)
            return;
        var path = picker.FileName;
        await Run("Экспорт и повторное чтение…", async ct =>
        {
            var result = await Task.Run(() => Reports.Export(review, path, draft, ct), ct);
            saved = review.Current;
            Alert($"DXF повторно открыт. {Label(result.Status)}.\n\n{path}\n{Path.ChangeExtension(path, ".json")}");
        });
    }
    void OnKey(object sender, KeyEventArgs e)
    {
        if (e.OriginalSource is TextBox && e.Key != Key.Escape) return;
        if (e.Key == Key.Escape)
        {
            if (cancel != null)
                cancel.Cancel();
            else if (preview != null)
                Discard(sender, e);
            else if (View.Measuring)
                Measure(sender, e);
            return;
        }
        if (cancel != null || preview != null)
            return;
        if (Keyboard.Modifiers == ModifierKeys.Control)
        {
            if (e.Key == Key.O && !teaching)
                OpenFile(sender, e);
            if (review == null || stale)
                return;
            if (e.Key == Key.S && ExportButton.IsEnabled)
                Export(sender, e);
            if (e.Key == Key.Z && review.CanUndo)
                UndoClick(sender, e);
            if (e.Key == Key.Y && review.CanRedo)
                RedoClick(sender, e);
        }
        else if (review != null)
        {
            if (e.Key == Key.F5 && !stale)
                Recheck(sender, e);
            if (e.Key == Key.F)
                View.Fit();
        }
    }
}
