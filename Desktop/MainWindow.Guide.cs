using Doctor;
using System.IO;
using System.Windows;

namespace Desktop;

public partial class MainWindow
{
    bool teaching;
    int step;

    void ShowHelp(object sender, RoutedEventArgs e) => Guide.Show(this);
    internal string? UpdateBlockReason(HelpWindow help)
    {
        // F1 works in every dialog and while a background operation is running.
        if (teaching || Owner != null || Application.Current.MainWindow != this || !IsVisible)
            return "Для обновления откройте справку из главного окна.";
        if (cancel != null) return "Дождитесь завершения текущей операции.";
        if (preview != null) return "Подтвердите или отмените изменения в предпросмотре.";
        if (Application.Current.Windows.Cast<Window>().Any(w => w.IsVisible && w != this && w != help))
            return "Закройте остальные окна DXF Doctor и повторите проверку.";
        return null;
    }

    internal void ShutdownForUpdate()
    {
        restartingForUpdate = true;
        Application.Current.Shutdown();
    }

    internal string HelpKey()
    {
        if (review == null) return "start";
        if (PrecisionBox.IsKeyboardFocusWithin || CopyLength.IsKeyboardFocusWithin || CopyMass.IsKeyboardFocusWithin) return "stats";
        if (preview != null) return preview.Changes[0].Kind switch
        {
            ActionKind.Mark => "mark", ActionKind.Optimize => "optimize", ActionKind.Close => "gap", _ => "clean"
        };
        if (View.Measuring) return "measure";
        if (ThicknessInput.IsKeyboardFocusWithin || DensityInput.IsKeyboardFocusWithin || MaterialList.IsKeyboardFocusWithin) return "stats";
        if (Issues.SelectedItem is Issue issue) return Guide.ForIssue(issue);
        if (pendingCut || review.Current.Check.Issues.Any(NeedsSetup)) return "layers";
        if (review.Current.Check.Issues.FirstOrDefault() is Issue first) return Guide.ForIssue(first);
        return "export";
    }

    void Learn(object sender, RoutedEventArgs e) => Teach(this);
    internal static void Teach(Window owner)
    {
        for (Window? current = owner; current != null; current = current.Owner)
            if (current is MainWindow { teaching: true })
            {
                owner.Close();
                return;
            }
        var window = new MainWindow { Owner = owner, WindowStartupLocation = WindowStartupLocation.CenterScreen };
        window.Loaded += async (_, _) => await window.StartLesson();
        window.ShowDialog();
    }
    internal async Task StartLesson()
    {
        teaching = true;
        AllowDrop = false;
        OpenButton.Visibility = BatchButton.Visibility = Visibility.Collapsed;
        await LoadDrawing(Path.Combine(AppContext.BaseDirectory, "Plate.dxf"), true);
        if (review == null) { Close(); return; }
        Title = "Обучение · DXF Doctor";
        LessonPanel.Visibility = Visibility.Visible;
        Workspace.UpdateLayout();
        View.Fit();
    }
    void ExitLesson(object sender, RoutedEventArgs e) => Close();

    void UpdateLesson()
    {
        if (!teaching || review == null) return;
        var issues = review.Current.Check.Issues;
        var cleanup = issues.Any(i => i.Fix is ActionKind.Duplicate or ActionKind.Merge);
        var gap = issues.FirstOrDefault(i => i.Fix == ActionKind.Close);
        step = preview != null ? preview.Changes[0].Kind == ActionKind.Close ? 4 : 2 :
            cleanup ? 1 : gap != null ? 3 : 5;
        var (title, hint, action) = step switch
        {
            1 => ("Проверьте замечания", "Слева найдите дубликат окружности и наложение линий. Откройте групповую очистку, чтобы увидеть обе правки.", "Показать очистку"),
            2 => ("Сравните контуры", "Пунктир показывает исходник. Убедитесь, что исчезнут лишние проходы, и подтвердите очистку. Esc вернёт вас на шаг назад.", "Применить очистку"),
            3 => ("Найдите разрыв", "Остался GEO-005. Посмотрите на стык двух линий и проверьте предложенное смещение конца на 0,04 мм.", "Показать разрыв"),
            4 => ("Проверьте замыкание", "Сравните стык до и после. Площадь замкнутого контура видна на вкладке «Деталь». Подтвердите перенос конца.", "Замкнуть контур"),
            _ => ("Пластина готова", "Включите «Заливка» и проверьте пять отверстий. В своей работе нажмите «Экспорт DXF» для записи копии и отчёта JSON. Пример можно закрыть.", "Завершить")
        };
        StepTitle.Text = $"Обучение   ·   {step} из 5     {title}";
        StepHint.Text = hint;
        NextStep.Content = action;
        // Keep the lesson on the sample, while allowing ordinary inspection, undo and redo.
        MarkButton.IsEnabled = OptimizeButton.IsEnabled = false;
        if (preview == null)
        {
            if (step == 3)
            {
                Filter.SelectedIndex = 0;
                Issues.SelectedItem = gap;
            }
            if (step == 5) View.Fit();
        }
    }

    async void LessonClick(object sender, RoutedEventArgs e) => await AdvanceLesson();
    internal async Task AdvanceLesson()
    {
        if (!teaching || review == null || cancel != null || stale) return;
        switch (step)
        {
            case 1: await Plan(null); break;
            case 2 or 4: Repair(Fix, new RoutedEventArgs()); break;
            case 3:
                var gap = review.Current.Check.Issues.First(i => i.Fix == ActionKind.Close);
                await Plan(gap);
                View.Locate(gap);
                break;
            case 5: Close(); break;
        }
    }
}
