using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Doctor;

namespace Desktop;

public partial class HelpWindow : Window
{
    readonly CancellationTokenSource stop = new();
    string releaseUrl = "https://github.com/lfabe/DXFDoctor/releases/latest";
    public HelpWindow(string key)
    {
        InitializeComponent();
        Height = Math.Min(Height, SystemParameters.WorkArea.Height);
        Width = Math.Min(Width, SystemParameters.WorkArea.Width);
        VersionLabel.Text = $"DXF Doctor   {ReleaseCheck.Installed}";
        Topics.ItemsSource = Guide.Pages;
        Topics.SelectedItem = Guide.Pages.First(p => p.Key == key);
        Loaded += (_, _) => { Topics.ScrollIntoView(Topics.SelectedItem); Search.Focus(); };
        Closed += (_, _) => { stop.Cancel(); stop.Dispose(); };
        Search.TextChanged += (_, _) =>
        {
            Placeholder.Visibility = Search.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
            Topics.ItemsSource = Guide.Pages.Where(p => p.Matches(Search.Text)).ToArray();
            if (Topics.Items.Count > 0) Topics.SelectedIndex = 0;
            Topics.ScrollIntoView(Topics.SelectedItem);
        };
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.F && Keyboard.Modifiers == ModifierKeys.Control)
            {
                Search.Focus();
                Search.SelectAll();
                e.Handled = true;
            }
        };
    }

    void Choose(object sender, SelectionChangedEventArgs e)
    {
        var page = Topics.SelectedItem as Article;
        Heading.Text = page?.Title ?? "Ничего не найдено";
        Lead.Text = page?.Lead ?? "Попробуйте «слои», «врезки» или код замечания, например GEO-005.";
        Steps.ItemsSource = page?.Steps.Select((text, i) => new { Number = i + 1, Text = text });
        TipBox.Visibility = page == null ? Visibility.Collapsed : Visibility.Visible;
        Tip.Text = page?.Tip ?? "";
        Lesson.Visibility = page?.Key == "start" ? Visibility.Visible : Visibility.Collapsed;
        Reader.ScrollToTop();
    }
    void StartLesson(object sender, RoutedEventArgs e) => MainWindow.Teach(this);
    async void Check(object sender, RoutedEventArgs e) => await CheckAsync();
    internal async Task CheckAsync()
    {
        UpdateButton.IsEnabled = false;
        UpdateStatus.Text = "Проверяем последний стабильный выпуск…";
        ReleaseButton.Visibility = Visibility.Collapsed;
        try
        {
            var version = await ReleaseCheck.Fetch(stop.Token);
            UpdateStatus.Text = version.Available ? $"Доступна версия {version.Latest}. Установлена {ReleaseCheck.Installed}." :
                $"Установлена {ReleaseCheck.Installed}. Новых стабильных версий нет.";
            releaseUrl = version.Page;
            ReleaseButton.Visibility = version.Available ? Visibility.Visible : Visibility.Collapsed;
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or JsonException or InvalidDataException)
        {
            UpdateStatus.Text = "Не удалось проверить версию. Повторите позже или откройте GitHub.";
            releaseUrl = "https://github.com/lfabe/DXFDoctor/releases/latest";
            ReleaseButton.Visibility = Visibility.Visible;
        }
        finally { UpdateButton.IsEnabled = true; }
    }
    void OpenRelease(object sender, RoutedEventArgs e)
    {
        try { Process.Start(new ProcessStartInfo(releaseUrl) { UseShellExecute = true }); }
        catch (System.ComponentModel.Win32Exception) { UpdateStatus.Text = releaseUrl; }
    }
}
