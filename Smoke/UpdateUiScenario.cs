using System.IO;
using System.Net.Http;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Doctor;

namespace Desktop;

internal static class UpdateUiScenario
{
    internal static async Task Run(MainWindow owner, Action<string, Window?> capture)
    {
        var next = ReleaseCheck.Parse("""{"tag_name":"v99.1.0","draft":false,"prerelease":false}""");
        bool offer = false;
        int downloads = 0;
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var services = new UpdateUiServices(
            _ => Task.FromResult(next), () => UpdateKind.Portable, (_, kind) => offer && kind == UpdateKind.Portable,
            async (_, kind, progress, ct) =>
            {
                if (kind != UpdateKind.Portable) throw new InvalidOperationException("Wrong package");
                if (++downloads > 1) throw new InvalidDataException("Не совпадает контрольная сумма.");
                progress.Report(25);
                started.TrySetResult();
                await Task.Delay(Timeout.Infinite, ct);
                throw new InvalidOperationException("Expected cancellation");
            },
            (_, _) => throw new Exception("Unexpected loss of edits prompt"),
            (_, _, _, _) => throw new Exception("Unexpected installer launch"));
        var help = new HelpWindow("about", services) { Owner = owner, ShowActivated = false, Width = 695 };
        help.Show();
        try
        {
            await help.CheckAsync();
            Require(help.ReleaseButton.Visibility == Visibility.Collapsed && help.UpdateStatus.Text.Contains("не найден"), "Missing package offered");
            offer = true;
            Click(help.UpdateButton);
            Require(help.ReleaseButton.IsVisible && help.ReleaseButton.Content as string == "Обновить" &&
                help.UpdateStatus.Text.Contains("99.1.0"), "In-app update not offered");
            capture("update-available", help);
            var pending = help.InstallUpdateAsync();
            await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            Require(help.CancelUpdateButton.IsVisible && !help.UpdateButton.IsEnabled && !help.ReleaseButton.IsEnabled &&
                !help.Lesson.IsEnabled && help.UpdateProgress.IsVisible && help.UpdateProgress.Value == 25, "Download controls");
            capture("update-progress", help);
            await help.InstallUpdateAsync();
            Require(downloads == 1, "Duplicate transfer started");
            Click(help.CancelUpdateButton);
            await pending;
            Require(help.IsVisible && help.UpdateStatus.Text.Contains("отменена") && help.ReleaseButton.IsEnabled, "Download cancellation did not preserve app");
            Click(help.ReleaseButton);
            Require(help.IsVisible && help.UpdateStatus.Text.Contains("контрольная сумма") && help.ReleaseButton.IsEnabled, "Integrity error did not preserve app");

            var editor = new MarkWindow("Опора.dxf", 1) { Owner = owner, ShowActivated = false };
            editor.Show();
            try
            {
                await help.InstallUpdateAsync();
                var nested = new HelpWindow("about", services) { Owner = editor, ShowActivated = false };
                nested.Show();
                try
                {
                    await nested.CheckAsync();
                    await nested.InstallUpdateAsync();
                    Require(!nested.ReleaseButton.IsVisible && downloads == 2, "Install allowed with editor or from nested help");
                }
                finally { nested.Close(); }
            }
            finally { editor.Close(); }
        }
        finally { help.Close(); }

        int checks = 0;
        var offline = new HelpWindow("about", services with
        {
            Fetch = _ => ++checks switch
            {
                1 => Task.FromResult(next),
                2 => throw new HttpRequestException("test"),
                _ => throw new InvalidDataException("Контрольные суммы не подтверждены.")
            }
        }) { Owner = owner, ShowActivated = false };
        offline.Show();
        try
        {
            await offline.CheckAsync();
            await offline.CheckAsync();
            await offline.InstallUpdateAsync();
            Require(offline.UpdateButton.IsEnabled && !offline.ReleaseButton.IsVisible && downloads == 2, "Stale offer after failed check");
            await offline.CheckAsync();
            Require(!offline.ReleaseButton.IsVisible && offline.UpdateStatus.Text.Contains("суммы"), "Integrity error hidden during check");
        }
        finally { offline.Close(); }

        await VerifyClosedWindow(owner, services);
        await VerifyUnsavedEdits(owner, services);
    }

    static async Task VerifyClosedWindow(MainWindow owner, UpdateUiServices services)
    {
        var late = new TaskCompletionSource<StagedUpdate>(TaskCreationOptions.RunContinuationsAsynchronously);
        var token = CancellationToken.None;
        int launches = 0;
        var help = new HelpWindow("about", services with
        {
            Download = (_, _, _, ct) => { token = ct; return late.Task; },
            Start = (_, _, _, _) => { launches++; throw new IOException(); }
        }) { Owner = owner, ShowActivated = false };
        var dir = Directory.CreateTempSubdirectory();
        try
        {
            help.Show();
            await help.CheckAsync();
            var pending = help.InstallUpdateAsync();
            help.Close();
            Require(token.IsCancellationRequested, "Closing help did not cancel download");
            var package = Path.Combine(dir.FullName, "test.zip");
            File.WriteAllText(package, "fixture");
            late.SetResult(new StagedUpdate(package, new string('d', 64), new Version(99, 1, 0), UpdateKind.Portable));
            await pending;
            Require(launches == 0 && owner.IsVisible && !File.Exists(package), "Late download applied after help was closed");
        }
        finally
        {
            if (help.IsVisible) help.Close();
            if (Directory.Exists(dir.FullName)) dir.Delete(true);
        }
    }

    static async Task VerifyUnsavedEdits(MainWindow owner, UpdateUiServices services)
    {
        await owner.LoadDrawing(Path.Combine(AppContext.BaseDirectory, "Plate.dxf"), true);
        await owner.Plan(null);
        int prompts = 0, launches = 0;
        var ack = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var dir = Directory.CreateTempSubdirectory();
        var package = Path.Combine(dir.FullName, "update", "test.zip");
        var digest = new string('d', 64);
        var help = new HelpWindow("about", services with
        {
            Download = (release, kind, _, _) =>
            {
                Directory.CreateDirectory(Path.GetDirectoryName(package)!);
                File.WriteAllText(package, "fixture");
                return Task.FromResult(new StagedUpdate(package, digest, release.Latest, kind));
            },
            Confirm = (window, message) =>
            {
                Require(window is HelpWindow && message.Contains("неэкспортированные"), "Missing unsaved edit warning");
                prompts++;
                return prompts == 2;
            },
            Start = (version, path, sha256, _) =>
            {
                Require(version == new Version(99, 1, 0) && path == package && sha256 == digest &&
                    File.Exists(path), "Installer received incorrect staged update");
                launches++;
                return ack.Task;
            }
        }) { Owner = owner, ShowActivated = false };
        help.Show();
        try
        {
            await help.CheckAsync();
            Require(!help.ReleaseButton.IsVisible, "Pending preview allowed restart");
            Click(owner.Fix);
            await help.CheckAsync();
            await help.InstallUpdateAsync();
            Require(prompts == 1 && launches == 0 && owner.IsVisible && owner.Undo.IsEnabled &&
                help.ReleaseButton.IsEnabled && !File.Exists(package), "Declined restart ignored or edits lost");
            var pending = help.InstallUpdateAsync();
            help.Close();
            bool guarded = help.IsVisible && !help.CloseButton.IsEnabled && !help.CancelUpdateButton.IsVisible;
            ack.SetException(new IOException("No installer ACK"));
            await pending;
            Require(guarded && prompts == 2 && launches == 1 && owner.IsVisible && owner.Undo.IsEnabled &&
                help.CloseButton.IsEnabled && help.ReleaseButton.IsEnabled && !File.Exists(package), "Failed handoff closed app or left package");
        }
        finally
        {
            help.Close();
            if (owner.Undo.IsEnabled) Click(owner.Undo);
            dir.Delete(true);
        }
    }

    static void Click(Button button)
    {
        Require(button.IsEnabled, "Disabled " + button.Name);
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    }

    static void Require(bool condition, string message)
    {
        if (!condition) throw new Exception(message);
    }
}
