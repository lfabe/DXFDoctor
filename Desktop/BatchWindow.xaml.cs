using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Doctor;
using Microsoft.Win32;

namespace Desktop;

public partial class BatchWindow : Window
{
    readonly Profile defaults;
    BatchItem[] rows = [];
    BatchProposal[]? preview;
    readonly Stack<BatchProposal[]> history = new();
    CancellationTokenSource? operation;
    BatchItem[] Marked => rows.Where(i => i.Included).ToArray();
    BatchItem? Active => Table.SelectedItem as BatchItem;
    void ShowHelp(object sender, RoutedEventArgs e) => Guide.Show(this);

    public BatchWindow(Profile defaults, string[] paths)
    {
        this.defaults = defaults;
        InitializeComponent();
        Language = System.Windows.Markup.XmlLanguage.GetLanguage(CultureInfo.CurrentCulture.IetfLanguageTag);
        Width = Math.Min(Width, SystemParameters.WorkArea.Width);
        Height = Math.Min(Height, SystemParameters.WorkArea.Height);
        Materials.ItemsSource = new[] { "Не выбран" }.Concat(Material.Catalogue.Select(m => m.Name)).ToArray();
        Materials.SelectedIndex = 0;
        View.Dimensions = false;
        Refresh("Добавьте DXF. Флажки определяют состав расчёта, исправлений и экспорта.");
        if (paths.Length > 0) Loaded += async (_, _) => await Import(paths);
        Closing += (_, e) =>
        {
            if (operation != null) { operation.Cancel(); e.Cancel = true; }
            else if (!MayDiscard(rows)) e.Cancel = true;
        };
    }

    bool MayDiscard(IEnumerable<BatchItem> items) => !items.Any(i => i.Changed) ||
        MessageBox.Show(this, "Есть исправленные файлы без экспорта. Отбросить изменения?", Title,
            MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) == MessageBoxResult.Yes;

    async Task Run(string title, Func<CancellationToken, IProgress<string>, Task<string>> work)
    {
        if (operation != null) return;
        using var running = new CancellationTokenSource();
        operation = running;
        Root.IsEnabled = false;
        Busy.Visibility = Visibility.Visible;
        Operation.Text = title;
        ProgressText.Text = "";
        string result;
        try
        {
            result = await work(running.Token, new Progress<string>(s =>
            {
                if (operation == running) ProgressText.Text = s;
            }));
        }
        catch (OperationCanceledException) { result = "Операция отменена. Уже записанные копии сохранены."; }
        catch (Exception ex) { result = ex.Message; }
        finally
        {
            operation = null;
            Busy.Visibility = Visibility.Collapsed;
            Root.IsEnabled = true;
        }
        Refresh(result);
    }

    void Cancel(object sender, RoutedEventArgs e) => operation?.Cancel();
    void OnKey(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape) return;
        if (operation != null) operation.Cancel();
        else if (preview != null) Discard(sender, e);
    }

    async void AddFolder(object sender, RoutedEventArgs e)
    {
        var picker = new OpenFolderDialog { Title = "Папка с DXF" };
        if (picker.ShowDialog(this) == true) await Import([picker.FolderName]);
    }
    async void AddFiles(object sender, RoutedEventArgs e)
    {
        var picker = new OpenFileDialog { Filter = "Чертежи DXF|*.dxf", Multiselect = true };
        if (picker.ShowDialog(this) == true) await Import(picker.FileNames);
    }
    async void DropFiles(object sender, DragEventArgs e)
    {
        if (operation == null && preview == null && e.Data.GetData(DataFormats.FileDrop) is string[] paths)
            await Import(paths);
    }
    internal Task Import(string[] paths) => Run("Проверка чертежей", async (ct, progress) =>
    {
        var loaded = await Task.Run(() =>
        {
            var batch = Batch.Load(paths, defaults, rows, progress, ct);
            progress.Report("Сравнение контуров и гравировки…");
            BatchItem.RefreshMatches(batch, ct);
            return batch;
        }, ct);
        int count = loaded.Length - rows.Length;
        rows = loaded;
        return count == 0 ? "Новых DXF нет. Папка проверяется без подпапок." :
            $"Добавлено файлов — {count}. Для просмотра щёлкните строку. Для действий отметьте нужные файлы.";
    });

    async void Remove(object sender, RoutedEventArgs e)
    {
        var items = Marked;
        if (items.Length == 0 || !MayDiscard(items)) return;
        await Run("Обновление списка", async (ct, _) =>
        {
            var keep = rows.Except(items).ToArray();
            await Task.Run(() => BatchItem.RefreshMatches(keep, ct), ct);
            rows = keep;
            history.Clear();
            return "Строки убраны из списка. Исходные файлы сохранены.";
        });
    }

    void Refresh(string message)
    {
        var active = Active;
        bool planning = preview != null;
        PreviewBar.Visibility = planning ? Visibility.Visible : Visibility.Collapsed;
        SettingsBar.Visibility = Actions.Visibility = planning ? Visibility.Collapsed : Visibility.Visible;
        InputTools.IsEnabled = !planning;
        MarkColumn.Visibility = rows.Any(i => i.MarkText != null) ? Visibility.Visible : Visibility.Collapsed;
        Table.Columns[0].Visibility = planning ? Visibility.Collapsed : Visibility.Visible;
        ExportColumn.Visibility = rows.Any(i => i.Output.Length != 0) ? Visibility.Visible : Visibility.Collapsed;
        DfmColumn.Visibility = DfmProblems.Visibility = rows.Any(i => i.Review?.Profile.Dfm != null)
            ? Visibility.Visible : Visibility.Collapsed;
        DfmProblems.Content = $"DFM ({rows.Count(HasDfmIssues)})";
        DfmProblems.IsEnabled = rows.Any(HasDfmIssues);
        var visible = preview?.Select(p => p.Item).ToArray() ?? rows;
        Empty.Visibility = visible.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        Table.ItemsSource = null;
        Table.ItemsSource = visible;
        Table.SelectedItem = active != null && visible.Contains(active) ? active : visible.FirstOrDefault();
        if (Active != null) Table.ScrollIntoView(Active);
        Message.Text = message;
        UpdateTotals();
        ShowSelected();
    }

    void UpdateTotals()
    {
        var items = Marked;
        var totals = BatchTotals.Of(items);
        SelectedCount.Text = $"{items.Length} из {rows.Length}";
        CutTotal.Text = totals.Length.Display("мм");
        AreaTotal.Text = (totals.Area with { Value = totals.Area.Value / 1e6 }).Display("м²", "0.######");
        MassTotal.Text = totals.Mass.Display("кг");
        PierceTotal.Text = totals.Pierces.Display("");
        bool hasTariffs = rows.Any(i => i.Review?.Pricing != null);
        MetricsGrid.Columns = hasTariffs ? 6 : 5;
        CostPanel.Visibility = QuantityColumn.Visibility = CostColumn.Visibility = hasTariffs ? Visibility.Visible : Visibility.Collapsed;
        PriceButton.IsEnabled = items.Any(i => i.Review != null);
        if (hasTariffs)
        {
            var t = EstimateTotals.Of(items.Select(i => i.Estimate));
            CostTitle.Text = t.Priced == t.Files ? $"СТОИМОСТЬ · {t.Quantity} ШТ." : $"УЧТЕНО {t.Priced} ИЗ {t.Files}";
            CostTotal.Text = t.Total == null ? "—" : $"{t.Total:N2} ₽";
            CostPanel.ToolTip = $"Оценка по тиражам. Учтено файлов {t.Priced} из {t.Files}. Геометрия в соседних итогах — по одному экземпляру." +
                (t.MachineMinutes == null ? "" : $"\nВремя станка   {t.MachineMinutes:N3} мин · файлов {t.TimedFiles}");
        }
        OutputTools.IsEnabled = items.Length > 0 && preview == null;
        ExportButton.IsEnabled = items.Any(i => i.Ready);
        int pending = items.Count(i => i.Pending);
        ConfirmButton.IsEnabled = pending > 0;
        ConfirmButton.Content = pending == 0 ? "Слой «0» — резка" : $"Подтвердить резку ({pending})";
        bool CanFix(BatchItem i, bool returns) => !i.Pending && i.Check?.Issues.Any(x => returns ?
            x.Fix == ActionKind.TrimReturn : x.Fix is ActionKind.Duplicate or ActionKind.Merge) == true;
        ReturnsButton.IsEnabled = items.Any(i => CanFix(i, true));
        CleanButton.IsEnabled = items.Any(i => CanFix(i, false));
        OptimizeButton.IsEnabled = items.Any(i => i.Ready && i.Check?.Metrics.Nesting != null);
        UndoButton.IsEnabled = history.Count != 0;
        int matches = rows.Count(i => i.Match.Length > 0);
        MatchButton.Content = $"Сходные ({matches})";
        MatchButton.IsEnabled = matches > 0;
        int problems = rows.Count(i => i.Check is not { Incomplete: false, Blocking: false });
        Legend.Text = preview != null ? "В таблице и итогах — исходное состояние. Справа — результат для выбранного файла." :
            $"С ошибками или неполной диагностикой — {problems}.  " +
            (DfmColumn.Visibility == Visibility.Visible ? $"С замечаниями DFM — {rows.Count(HasDfmIssues)}.  " : "") +
            "Одинаковая метка — совпадение. А и Б — зеркальные варианты. Каждый файл учтён отдельно." +
            (pending > 0 ? "  До подтверждения слоя «0» расчёт предварительный." : "");
    }

    void SelectRows(Func<BatchItem, bool> select)
    {
        foreach (var row in rows) row.Included = select(row);
        Table.Items.Refresh();
        UpdateTotals();
        if (Marked.FirstOrDefault() is { } first)
        {
            Table.SelectedItem = first;
            Table.ScrollIntoView(first);
        }
    }
    void SelectAllRows(object sender, RoutedEventArgs e) => SelectRows(_ => true);
    void ClearRows(object sender, RoutedEventArgs e) => SelectRows(_ => false);
    void SelectMatches(object sender, RoutedEventArgs e) => SelectRows(i => i.Match.Length > 0);
    void SelectProblems(object sender, RoutedEventArgs e) => SelectRows(i => i.Check is not { Incomplete: false, Blocking: false });
    void Include(object sender, RoutedEventArgs e)
    {
        var box = (CheckBox)sender;
        ((BatchItem)box.DataContext).Included = box.IsChecked == true;
        UpdateTotals();
    }
    void ConfirmRoles(object sender, RoutedEventArgs e)
    {
        foreach (var row in Marked) row.ConfirmCut();
        Refresh("Для отмеченных чертежей с единственным слоем «0» подтверждена резка.");
    }
    static bool HasDfmIssues(BatchItem item) => item.Check?.Issues.Any(i => i.IsDfm) == true;
    void SelectDfm(object sender, RoutedEventArgs e) => SelectRows(HasDfmIssues);
    async void ConfigureDfm(object sender, RoutedEventArgs e)
    {
        var items = Marked.Where(i => i.Review != null).ToArray();
        if (items.Length == 0) { Message.Text = "Отметьте чертежи для проверки DFM."; return; }
        var dialog = new DfmWindow(items[0].Review!.Profile.Dfm) { Owner = this, Title = $"Технологичность · файлов {items.Length}" };
        if (dialog.ShowDialog() == true) await ApplyDfm(dialog.Choice);
    }
    internal Task ApplyDfm(DfmProfile? profile) => Run("Проверка технологичности", async (ct, progress) =>
    {
        var items = Marked.Where(i => i.Review != null).ToArray();
        var updated = await Task.Run(() => items.Select(i =>
        {
            ct.ThrowIfCancellationRequested();
            progress.Report(i.Name);
            Dxf.VerifySource(i.Review!.Document);
            return i.Review.WithDfm(profile, ct);
        }).ToArray(), ct);
        ct.ThrowIfCancellationRequested();
        for (int j = 0; j < items.Length; j++) items[j].SetDfm(updated[j]);
        return profile == null ? $"DFM отключена для {items.Length} файлов. Материалы сохранены." :
            $"DFM · {profile.Name}    Файлов с замечаниями — {items.Count(HasDfmIssues)} из {items.Length}.";
    });
    void ConfigurePrice(object sender, RoutedEventArgs e)
    {
        var dialog = new PriceWindow(Marked.Select(i => (i.Review, i.Pending)).ToArray()) { Owner = this };
        if (dialog.ShowDialog() == true) ApplyPrice(dialog.Choice, dialog.Quantity);
    }
    internal void ApplyPrice(Tariff? tariff, int? quantity)
    {
        var items = Marked;
        foreach (var item in items)
            item.SetPricing(tariff == null ? null : new(tariff, quantity ?? item.Quantity ?? 1));
        var t = EstimateTotals.Of(items.Select(i => i.Estimate));
        Refresh(tariff == null ? "Тариф снят с отмеченных файлов." :
            $"Тариф «{tariff.Name}» · рассчитано файлов {t.Priced} из {t.Files}. Стоимость учитывает тираж. Геометрия показана для одного экземпляра каждого файла.");
    }
    void SetMaterial(object sender, RoutedEventArgs e)
    {
        if (Marked.Any(i => i.Review?.Profile.Dfm?.Stock != null))
        {
            Message.Text = "Материал части выбранных файлов задан в DFM. Измените профиль или снимите отметки с этих файлов.";
            return;
        }
        Sheet? sheet = null;
        if (Materials.SelectedIndex > 0)
        {
            var m = Material.Catalogue[Materials.SelectedIndex - 1];
            if (!double.TryParse(Thickness.Text.Trim().Replace(',', '.'), NumberStyles.AllowDecimalPoint,
                CultureInfo.InvariantCulture, out var thickness) || thickness is <= 0 or > 10000)
            {
                Message.Text = "Укажите толщину листа больше нуля и не более 10 000 мм.";
                return;
            }
            sheet = new(m.Name, m.DensityKgM3, thickness);
        }
        foreach (var row in Marked) row.SetSheet(sheet);
        Refresh(sheet == null ? "Материал снят с отмеченных файлов." : "Масса пересчитана для отмеченных файлов с известной площадью.");
    }
    async void Configure(object sender, RoutedEventArgs e)
    {
        var items = Marked.Where(i => i.Review != null).ToArray();
        if (items.Length == 0) { Message.Text = "Отметьте чертежи для настройки."; return; }
        var first = items[0].Review!;
        if (items.Any(i => !i.Review!.Document.Layers.SequenceEqual(first.Document.Layers) ||
            i.Review.Document.UnitMm != first.Document.UnitMm))
        {
            Message.Text = "Для общего профиля отметьте файлы с одинаковыми слоями и единицами.";
            return;
        }
        var dialog = new ProfileWindow(first.Document, first.Profile) { Owner = this, Title = $"Профиль для файлов · {items.Length}" };
        if (dialog.ShowDialog() != true || !MayDiscard(items)) return;
        var profile = dialog.Choice!;
        await Run("Повторная проверка", async (ct, progress) =>
        {
            var updated = await Task.Run(() => items.Select(i =>
            {
                progress.Report(i.Name);
                var doc = i.Review!.Document;
                Dxf.VerifySource(doc);
                return new Review(doc, profile with { Dfm = i.Review.Profile.Dfm }, ct);
            }).ToArray(), ct);
            for (int j = 0; j < items.Length; j++) items[j].SetProfile(updated[j]);
            history.Clear();
            await Rematch(ct);
            return $"Профиль применён к {items.Length} файлам.";
        });
    }

    async Task Rematch(CancellationToken ct)
    {
        foreach (var row in rows) row.ClearMatch();
        try { await Task.Run(() => BatchItem.RefreshMatches(rows, ct), ct); }
        catch (OperationCanceledException)
        {
            throw new InvalidOperationException("Правки в памяти сохранены. Сравнение прервано. Для повторного поиска добавьте ту же папку ещё раз.");
        }
    }

    void ThumbnailLoaded(object sender, RoutedEventArgs e)
    {
        var view = (Viewport)sender;
        view.Thumbnail(view.DataContext as BatchItem);
    }
    void ThumbnailChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (sender is Viewport { IsLoaded: true } view) view.Thumbnail(e.NewValue as BatchItem);
    }
    void SelectionChangedRow(object sender, SelectionChangedEventArgs e) => ShowSelected();
    void Fit(object sender, RoutedEventArgs e) => View.Fit();
    void Locate(object sender, SelectionChangedEventArgs e)
    {
        if (Problems.SelectedItem is Issue { At: not null } issue && (issue.Code.StartsWith("GEO-") || issue.IsDfm)) View.Locate(issue);
    }
    void LocateChange(object sender, SelectionChangedEventArgs e)
    {
        if (Changes.SelectedItem is not Change change || Active?.Check == null) return;
        if (change.Kind is ActionKind.Optimize or ActionKind.Mark) { View.LocateChange(change); return; }
        var issue = Active.Check.Issues.FirstOrDefault(i => i.Fix == change.Kind &&
            i.Ids?.SequenceEqual(change.Affected) == true);
        if (issue != null) View.Locate(issue);
    }
    string RelatedParts(BatchItem item)
    {
        if (item.Match.Length == 0) return "";
        string group = item.Match.Split(' ')[0];
        var related = rows.Where(i => i != item && i.Match.Split(' ')[0] == group);
        return string.Join("", related.Select(i => (i.Match == item.Match ? "Совпадает" : "Зеркальная деталь") + " · " + i.Name + "\n"));
    }
    void ShowSelected()
    {
        var item = Active;
        var r = item?.Review;
        var proposal = preview?.FirstOrDefault(p => p.Item == item);
        var plan = proposal?.Plan;
        var rev = plan?.After ?? r?.Current;
        FileTitle.Text = item?.Name ?? "Просмотр";
        FileTitle.ToolTip = item?.Path;
        View.Objects = rev?.State.Entities ?? [];
        View.Profile = r?.Profile;
        View.ScaleMm = r?.Profile.Scale(r.Document);
        View.ShapeMetrics = rev?.Check.Metrics;
        View.Selected = [];
        View.Focused = null;
        View.Markers = rev?.Check.Issues ?? [];
        var affected = plan?.Changes.SelectMany(c => c.Affected).ToHashSet();
        View.Ghost = plan == null ? [] : plan.Before.State.Entities.Where(o => affected!.Contains(o.Id)).ToArray();
        View.MarkOptimization(plan);
        View.Selected = affected?.ToArray() ?? [];
        View.ReturnMarkers = plan?.Changes.Where(c => c.Kind == ActionKind.TrimReturn).Select(c => c.To!.Value).ToArray() ?? [];
        View.Fit();
        Problems.ItemsSource = View.Markers;
        Changes.ItemsSource = plan?.Changes;
        Detail.Text = item?.Error ?? proposal?.Summary ?? (item == null ? "Выберите строку" : $"{item.StatusText}    {item.Size} мм");
        string price = "";
        if (r?.Pricing is { } pricing && r.Estimate(rev, item!.Pending) is { } estimate)
            price = (estimate.Amount is { } cost ? $"Тираж   {cost.Total:N2} ₽\n" : "") +
                PriceWindow.Summary(pricing, estimate) + "\n";
        if (plan != null)
        {
            if (plan.Changes[0].Kind == ActionKind.Mark)
            {
                Detail.Text = "Маркировка · просмотр";
                DetailNotes.Text = plan.MarkSummary + "\nВыберите надпись для приближения.\n" + price;
                return;
            }
            if (plan.Changes[0].Kind == ActionKind.Optimize)
            {
                Detail.Text = "Оптимизация · просмотр";
                DetailNotes.Text = price + plan.OptimizationSummary + "\nЖёлтые точки — убираемые вершины. Выберите участок для приближения.";
                return;
            }
            DetailNotes.Text = price + $"Резка   {plan.Before.Check.Metrics.CutLengthMm:0.###} → {plan.After.Check.Metrics.CutLengthMm:0.###} мм\n" +
                "Выберите исправление, чтобы увидеть участок крупнее.";
            return;
        }
        DetailNotes.Text = item == null ? "" :
            (item.Pending ? "Предварительно · весь слой «0» учтён как резка.\n" : "") +
            price +
            RelatedParts(item) +
            (r?.Profile.Dfm is { } dfm ? $"DFM · {dfm.Name} · {rev!.Check.DfmStatus}\n" : "") +
            (r?.Sheet == null ? "" : item.MaterialText + "\n") +
            (r == null ? "" : r.Current.Check.Incomplete ? "Для настройки отметьте строку и нажмите «Профиль…».\n" :
                r.Current.Check.Issues.Length == 0 ? "Замечаний нет\n" : "Выберите замечание для приближения\n") +
            item.Output;
    }

    async void Clean(object sender, RoutedEventArgs e) => await Plan(false);
    async void MarkClick(object sender, RoutedEventArgs e)
    {
        if (Marked.Length == 0) return;
        var dialog = new MarkWindow(Marked[0].Path, Marked.Length) { Owner = this };
        if (dialog.ShowDialog() == true) await Plan(false, marking: dialog.Choice);
    }
    async void Trim(object sender, RoutedEventArgs e) => await Plan(true);
    async void OptimizeClick(object sender, RoutedEventArgs e)
    {
        var eligible = Marked.Where(i => i.Ready && i.Check?.Metrics.Nesting != null).ToArray();
        if (eligible.Length == 0) return;
        var dialog = new OptimizeWindow(eligible.Length, eligible.Min(i => i.Review!.Profile.Budget)) { Owner = this };
        if (dialog.ShowDialog() == true) await Plan(false, dialog.Choice);
    }
    internal Task Plan(bool returns, OptimizationOptions? optimization = null, Marking? marking = null) => Run("Проверка исправлений", async (ct, progress) =>
    {
        var items = Marked;
        var plans = await Task.Run(() => marking != null ? Batch.PreviewMarks(items, marking, progress, ct)
            : Batch.Preview(items, returns, progress, ct, optimization), ct);
        if (plans.Length == 0) return optimization != null ? "Нет подходящих участков для оптимизации. Файлы не изменены." :
            "Нет доступных исправлений. Проверьте назначение слоёв.";
        preview = plans;
        int count = plans.Count(p => p.Plan != null);
        ApplyButton.IsEnabled = count != 0;
        if (marking != null)
        {
            PreviewTitle.Text = $"Маркировка · готово {count} из {items.Length} · пропущено {items.Length - count}";
            return "Проверьте размещение в каждой строке. Применятся только успешно размещённые надписи.";
        }
        PreviewTitle.Text = $"Предпросмотр · файлов к изменению {count} из {items.Length} · операций {plans.Sum(p => p.Plan?.Changes.Length ?? 0)}";
        if (optimization != null)
        {
            var changes = plans.SelectMany(p => p.Plan?.Changes ?? []).ToArray();
            PreviewTitle.Text = $"Оптимизация · файлов {count} из {items.Length} · сегментов к удалению {changes.Sum(c => c.SavedSegments)}" +
                $" · макс. отклонение {changes.Select(c => c.DeviationMm).DefaultIfEmpty().Max():G8} мм";
        }
        return "Проверьте каждый предложенный результат. Исходная геометрия показана пунктиром. Изменения применятся в памяти.";
    });
    void Discard(object sender, RoutedEventArgs e)
    {
        preview = null;
        Refresh("Просмотр отменён. Изменений нет.");
    }
    async void Apply(object sender, RoutedEventArgs e) => await Accept();
    internal Task Accept() => Run("Применение исправлений", async (ct, _) =>
    {
        var accepted = preview!.Where(p => p.Plan != null).ToArray();
        await Task.Run(() => Batch.Apply(accepted), ct);
        int skipped = 0;
        if (accepted.Any(p => p.Plan!.Changes[0].Mark != null))
            foreach (var p in preview!.Where(p => p.Plan == null))
            {
                p.Item.Included = false;
                skipped++;
            }
        history.Push(accepted);
        preview = null;
        await Rematch(ct);
        string excluded = skipped == 0 ? "" : $"Снята отметка с файлов без маркировки — {skipped}. ";
        return $"Изменено файлов — {accepted.Length}. {excluded}Для сохранения копий нажмите «Экспорт DXF».";
    });
    async void Undo(object sender, RoutedEventArgs e)
    {
        if (!history.TryPop(out var last)) return;
        foreach (var p in last)
        {
            p.Item.Undo();
        }
        await Run("Сравнение деталей", async (ct, _) =>
        {
            await Rematch(ct);
            return "Последняя группа исправлений отменена.";
        });
    }
    async void SaveExcel(object sender, RoutedEventArgs e)
    {
        var picker = new SaveFileDialog { Filter = "Excel|*.xlsx", FileName = "DXF Doctor.xlsx", OverwritePrompt = false };
        if (picker.ShowDialog(this) != true) return;
        var items = Marked;
        string path = picker.FileName;
        await Run("Сводка Excel", async (ct, _) =>
        {
            await Task.Run(() => BatchWorkbook.Save(path, items, ct), ct);
            return $"Сводка сохранена · {path}";
        });
    }
    async void Export(object sender, RoutedEventArgs e)
    {
        var picker = new OpenFolderDialog { Title = "Отдельная папка для проверенных DXF и отчётов JSON" };
        if (picker.ShowDialog(this) == true) await ExportTo(picker.FolderName);
    }
    internal Task ExportTo(string path) => Run("Запись и проверка копий", async (ct, progress) =>
    {
        var items = Marked;
        int n = await Task.Run(() => Batch.Export(items, path, progress, ct), ct);
        return $"Сохранено {n} из {items.Length} · {path}   Подробности в столбце «Экспорт».";
    });
}
