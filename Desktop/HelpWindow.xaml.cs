using System.IO;
using System.Net.Http;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Doctor;

namespace Desktop;

internal sealed record UpdateUiServices(
    Func<CancellationToken, Task<ReleaseCheck>> Fetch,
    Func<UpdateKind> Kind,
    Func<ReleaseCheck, UpdateKind, bool> CanDownload,
    Func<ReleaseCheck, UpdateKind, IProgress<int>, CancellationToken, Task<StagedUpdate>> Download,
    Func<Window, string, bool> Confirm,
    Func<Version, string, string, CancellationToken, Task<string?>> Start)
{
    internal static readonly UpdateUiServices Default = new(
        ReleaseCheck.Fetch,
        () => UpdateInstaller.IsMsiInstallation() ? UpdateKind.Msi : UpdateKind.Portable,
        (release, kind) => release.CanDownload(kind),
        (release, kind, progress, ct) => release.DownloadAsync(kind, progress, ct),
        MainWindow.Confirm,
        UpdateInstaller.StartAsync);
}

public partial class HelpWindow : Window
{
    readonly UpdateUiServices updates;
    CancellationTokenSource? operation;
    (ReleaseCheck Release, UpdateKind Kind)? offer;
    internal bool HandingOff { get; private set; }

    public HelpWindow(string key) : this(key, UpdateUiServices.Default) { }

    internal HelpWindow(string key, UpdateUiServices updates)
    {
        this.updates = updates;
        InitializeComponent();
        Height = Math.Min(Height, SystemParameters.WorkArea.Height);
        Width = Math.Min(Width, SystemParameters.WorkArea.Width);
        VersionLabel.Text = $"DXF Doctor   {ReleaseCheck.Installed}";
        Topics.ItemsSource = Guide.Pages;
        Topics.SelectedItem = Guide.Pages.First(p => p.Key == key);
        Loaded += (_, _) => { Topics.ScrollIntoView(Topics.SelectedItem); Search.Focus(); };
        Closing += (_, e) => { if (HandingOff) e.Cancel = true; };
        Closed += (_, _) => operation?.Cancel();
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

    string? UpdateBlockReason() => Owner is MainWindow main ? main.UpdateBlockReason(this) :
        "Для обновления откройте справку из главного окна.";

    async void Check(object sender, RoutedEventArgs e) => await CheckAsync();
    internal async Task CheckAsync()
    {
        if (operation != null || !IsVisible) return;
        using var check = new CancellationTokenSource();
        operation = check;
        offer = null;
        UpdateButton.IsEnabled = false;
        UpdateStatus.Text = "Проверяем последний стабильный выпуск…";
        ReleaseButton.Visibility = UpdateNotice.Visibility = Visibility.Collapsed;
        try
        {
            var release = await updates.Fetch(check.Token);
            check.Token.ThrowIfCancellationRequested();
            if (!release.Available)
            {
                UpdateStatus.Text = $"Установлена {ReleaseCheck.Installed}. Новых стабильных версий нет.";
                return;
            }
            UpdateStatus.Text = $"Доступна версия {release.Latest}.";
            var kind = updates.Kind();
            if (!updates.CanDownload(release, kind))
            {
                UpdateStatus.Text += " Подходящий пакет с контрольной суммой не найден. Повторите проверку позже.";
                return;
            }
            if (UpdateBlockReason() is string reason)
            {
                UpdateStatus.Text += " " + reason;
                return;
            }
            offer = (release, kind);
            UpdateNotice.Text = "Программа перезапустится." + (kind == UpdateKind.Portable ?
                " Если в папке есть ваши файлы или нет прав на запись, новая версия откроется из отдельной папки." : "");
            ReleaseButton.Visibility = UpdateNotice.Visibility = Visibility.Visible;
        }
        catch (InvalidDataException ex) { UpdateStatus.Text = ex.Message; }
        catch (Exception) { UpdateStatus.Text = "Не удалось проверить версию. Повторите проверку позже."; }
        finally { operation = null; UpdateButton.IsEnabled = true; }
    }

    void CancelDownload(object sender, RoutedEventArgs e)
    {
        if (HandingOff || !CancelUpdateButton.IsVisible) return;
        CancelUpdateButton.IsEnabled = false;
        UpdateStatus.Text = "Отменяем загрузку…";
        operation?.Cancel();
    }

    async void InstallUpdate(object sender, RoutedEventArgs e) => await InstallUpdateAsync();
    internal async Task InstallUpdateAsync()
    {
        if (operation != null || !IsVisible || offer is not { } selected) return;
        if (UpdateBlockReason() is string blocked) { UpdateStatus.Text = blocked; return; }
        var main = (MainWindow)Owner;
        using var download = new CancellationTokenSource();
        operation = download;
        UpdateButton.IsEnabled = ReleaseButton.IsEnabled = Lesson.IsEnabled = false;
        UpdateButton.Visibility = ReleaseButton.Visibility = UpdateNotice.Visibility = Visibility.Collapsed;
        CancelUpdateButton.IsEnabled = true;
        CancelUpdateButton.Visibility = UpdateProgress.Visibility = Visibility.Visible;
        UpdateProgress.Value = 0;
        UpdateProgress.IsIndeterminate = true;
        UpdateStatus.Text = $"Загружаем версию {selected.Release.Latest}…";
        StagedUpdate? staged = null;
        bool acknowledged = false;
        try
        {
            var progress = new Progress<int>(percent =>
            {
                // Posted callbacks must not overwrite a cancellation, result or later transfer.
                if (operation != download || download.IsCancellationRequested || !CancelUpdateButton.IsVisible) return;
                UpdateProgress.IsIndeterminate = false;
                UpdateProgress.Value = percent;
                UpdateStatus.Text = $"Загрузка версии {selected.Release.Latest}: {percent} %";
            });
            staged = await updates.Download(selected.Release, selected.Kind, progress, download.Token);
            download.Token.ThrowIfCancellationRequested();
            CancelUpdateButton.Visibility = Visibility.Collapsed;
            UpdateProgress.IsIndeterminate = true;
            if (staged.Kind != selected.Kind || staged.Version != selected.Release.Latest || updates.Kind() != selected.Kind)
                throw new InvalidDataException("Тип установки или версия пакета изменились. Повторите проверку.");
            if (UpdateBlockReason() is string reason) { UpdateStatus.Text = reason; return; }
            if (!main.Leave(text => updates.Confirm(this, text)))
            {
                UpdateStatus.Text = "Установка отменена. Чертёж остался открытым.";
                return;
            }
            download.Token.ThrowIfCancellationRequested();
            HandingOff = true;
            CloseButton.IsEnabled = false;
            UpdateStatus.Text = "Запускаем установку. Программа перезапустится…";
            await updates.Start(staged.Version, staged.FilePath, staged.Sha256, download.Token);
            acknowledged = true; // Only the acknowledged installer takes ownership of the staged package.
        }
        catch (Exception ex)
        {
            UpdateStatus.Text = ex switch
            {
                OperationCanceledException when download.IsCancellationRequested => "Загрузка отменена.",
                InvalidDataException => ex.Message,
                _ when HandingOff => "Не удалось запустить установку. Повторите попытку.",
                HttpRequestException or OperationCanceledException => "Ошибка загрузки. Проверьте соединение и повторите попытку.",
                _ => "Не удалось сохранить обновление. Проверьте права на запись и свободное место."
            };
        }
        finally
        {
            operation = null;
            HandingOff = false;
            if (!acknowledged)
            {
                staged?.Dispose();
                CancelUpdateButton.Visibility = UpdateProgress.Visibility = Visibility.Collapsed;
                UpdateButton.Visibility = ReleaseButton.Visibility = UpdateNotice.Visibility = Visibility.Visible;
                UpdateButton.IsEnabled = ReleaseButton.IsEnabled = Lesson.IsEnabled = CloseButton.IsEnabled = true;
            }
        }
        if (acknowledged) main.ShutdownForUpdate();
    }
}
