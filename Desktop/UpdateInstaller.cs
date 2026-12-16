using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows;
using Doctor;
using Microsoft.Win32.SafeHandles;

namespace Desktop;

internal static class UpdateInstaller
{
    const string Exe = "DXFDoctor.exe";
    const string ReturnKey = "DXFDOCTOR_UPDATE_RETURN";
    const string Retry = "Не удалось подготовить обновление. Закройте другие экземпляры программы и повторите попытку.";
    static readonly string Local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
    static string Root => Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory);
    static string Stage(string id) => Path.Combine(Local, "DXFDoctor", "Updates", id);
    static string Helper(string id) => Path.Combine(Stage(id), "helper");
    static string Separate(string id, Version version) => Path.Combine(Local, "DXFDoctor", "Portable", $"DXFDoctor-{version}-{id}");
    static bool Same(string? a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
    static bool ValidId(string id) => Guid.TryParseExact(id, "N", out var guid) && id == guid.ToString("N");
    static string Package(string id, Version version, bool msi)
    {
        if (!ValidId(id) || version.Build < 0 || version.Revision >= 0 || version <= ReleaseCheck.Installed)
            throw new InvalidDataException("Неверная версия или папка обновления.");
        UpdateFiles.CheckDirectory(Stage(id));
        return Path.Combine(Stage(id), $"DXFDoctor-{version}-win-x64.{(msi ? "msi" : "zip")}");
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    static extern bool CreateDirectory(string path, nint security);
    [DllImport("kernel32.dll")]
    static extern bool GetNamedPipeClientProcessId(SafePipeHandle pipe, out int pid);
    [DllImport("kernel32.dll")]
    static extern bool GetNamedPipeServerProcessId(SafePipeHandle pipe, out int pid);

    internal static bool IsMsiInstallation() => WindowsInstaller.Installed(Root, ReleaseCheck.Installed);

    static void CheckVersion(string root, Version expected)
    {
        foreach (var name in new[] { "DXFDoctor", "Core", "DXFDoctor.Cli" })
        {
            var assembly = AssemblyName.GetAssemblyName(Path.Combine(root, name + ".dll"));
            if (assembly.Name != name || assembly.Version?.ToString(3) != expected.ToString())
                throw new InvalidDataException("Версия приложения не совпадает с ожидаемой.");
        }
    }

    static void CheckIdle(string root)
    {
        foreach (var name in new[] { "DXFDoctor", "DXFDoctor.Cli" })
        foreach (var p in Process.GetProcessesByName(name))
        {
            using (p)
            {
                if (p.Id == Environment.ProcessId || p.HasExited) continue;
                try
                {
                    if (Same(Path.GetDirectoryName(p.MainModule?.FileName), root))
                        throw new IOException("Закройте другие окна DXF Doctor и завершите работу CLI в этой папке.");
                }
                catch (InvalidOperationException) when (p.HasExited) { }
                catch (Win32Exception) { throw new IOException(Retry); }
            }
        }
    }

    static ProcessStartInfo StartInfo(string root)
    {
        ProcessStartInfo info = new(Path.Combine(root, Exe)) { WorkingDirectory = root, UseShellExecute = false };
        info.Environment.Remove("DOTNET_STARTUP_HOOKS");
        info.Environment.Remove("DOTNET_ADDITIONAL_DEPS");
        info.Environment.Remove(ReturnKey);
        return info;
    }

    // Transfer only the expected version and SHA, not a command line or caller-selected path.
    // The two peers check one another's OS process identifiers before committing the handoff.
    internal static Task<string?> StartAsync(Version target, string packagePath, string sha256, CancellationToken ct) =>
        Task.Run(async () =>
        {
            string id = Path.GetFileName(Path.GetDirectoryName(packagePath)) ?? "";
            if (!Same(Environment.ProcessPath, Path.Combine(Root, Exe)) ||
                !Same(packagePath, Package(id, target, IsMsiInstallation())))
                throw new InvalidDataException("Файл не соответствует типу установки DXF Doctor.");
            using var package = UpdateFiles.OpenVerified(packagePath, sha256);
            CheckIdle(Root);
            CheckVersion(Root, ReleaseCheck.Installed);
            var files = UpdateFiles.Read(Root);
            var folder = Helper(id);
            if (!CreateDirectory(folder, 0))
                throw new IOException("Не удалось создать отдельную папку для программы обновления.");
            Process? child = null;
            bool committed = false;
            try
            {
                files.CopyRuntime(Root, folder, ct);
                using NamedPipeServerStream pipe = new($"DXFDoctor-{id}", PipeDirection.InOut, 1,
                    PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                var start = StartInfo(folder);
                start.ArgumentList.Add("--update-helper");
                start.ArgumentList.Add(id);
                ct.ThrowIfCancellationRequested();
                using var held = files.HoldImage(folder);
                child = Process.Start(start) ?? throw new IOException(Retry);
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
                timeout.CancelAfter(TimeSpan.FromMinutes(2));
                await pipe.WaitForConnectionAsync(timeout.Token);
                if (!GetNamedPipeClientProcessId(pipe.SafePipeHandle, out int peer) || peer != child.Id || child.HasExited)
                    throw new IOException(Retry);
                using StreamWriter writer = new(pipe, leaveOpen: true) { AutoFlush = true };
                using StreamReader reader = new(pipe, leaveOpen: true);
                writer.WriteLine($"{target} {sha256}");
                string? response = await reader.ReadLineAsync(timeout.Token);
                if (response is not ("READY" or "SEPARATE"))
                    throw new InvalidDataException(response ?? Retry);
                ct.ThrowIfCancellationRequested();
                writer.WriteLine("COMMIT");
                if (await reader.ReadLineAsync(timeout.Token) != "OK")
                    throw new IOException(Retry);
                ct.ThrowIfCancellationRequested();
                writer.WriteLine("EXIT");
                committed = true;
                return response == "SEPARATE" ? Separate(id, target) : null;
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                throw new IOException("Программа обновления не ответила вовремя.");
            }
            finally
            {
                if (!committed && (child == null || child.WaitForExit(10000)))
                    files.RemoveOwnedFiles(folder);
                child?.Dispose();
            }
        }, ct);

    internal static int RunHelper(string id)
    {
        if (!ValidId(id) || !Same(Root, Helper(id)) || !Same(Environment.ProcessPath, Path.Combine(Root, Exe)))
            return 1;
        try
        {
            using NamedPipeClientStream pipe = new(".", $"DXFDoctor-{id}", PipeDirection.InOut,
                PipeOptions.CurrentUserOnly);
            pipe.Connect(10000);
            if (!GetNamedPipeServerProcessId(pipe.SafePipeHandle, out int owner))
                return 1;
            using var parent = Process.GetProcessById(owner);
            var image = parent.MainModule?.FileName;
            if (image == null || !Same(Path.GetFileName(image), Exe) || parent.HasExited)
                return 1;
            string root = Path.GetDirectoryName(image)!;
            using StreamWriter writer = new(pipe, leaveOpen: true) { AutoFlush = true };
            using StreamReader reader = new(pipe, leaveOpen: true);
            if (reader.ReadLine()?.Split(' ') is not [var number, var digest] ||
                !Version.TryParse(number, out var target) || target.ToString() != number)
                return 1;
            bool committed = false;
            string? next = null, package = null;
            UpdateFiles? old = null, fresh = null;
            try
            {
                CheckVersion(root, ReleaseCheck.Installed);
                old = UpdateFiles.Read(root);
                if (old.Digest != UpdateFiles.Read(Root).Digest)
                    throw new InvalidDataException(Retry);
                using (old.HoldImage(root)) { }
                using (old.HoldImage(Root)) { }
                bool msi = WindowsInstaller.Installed(root, ReleaseCheck.Installed);
                package = Package(id, target, msi);
                using var locked = UpdateFiles.OpenVerified(package, digest);
                string? expected = null;
                bool separate = false;
                if (msi)
                {
                    if (!old.IsClean(root))
                        throw new IOException("В папке установки есть изменённые или посторонние файлы. Сохраните их в другой папке и восстановите программу через MSI.");
                    expected = WindowsInstaller.ReadExpectedDigest(package, target);
                }
                else
                {
                    string sibling = root + ".next-" + id;
                    if (old.IsClean(root) && CreateDirectory(sibling, 0))
                        next = sibling;
                    else
                    {
                        separate = true;
                        var destination = Separate(id, target);
                        var parentDir = Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
                        UpdateFiles.CheckDirectory(parentDir.FullName);
                        if (!CreateDirectory(destination, 0))
                            throw new IOException("Не удалось создать отдельную папку для новой версии.");
                        next = destination;
                    }
                    fresh = UpdateFiles.Extract(locked, next);
                    CheckVersion(next, target);
                }
                writer.WriteLine(separate ? "SEPARATE" : "READY");
                if (reader.ReadLine() != "COMMIT")
                    return 1;
                writer.WriteLine("OK");
                if (reader.ReadLine() != "EXIT")
                    return 1;
                committed = true;
                if (!parent.WaitForExit(120000))
                    throw new IOException("Программа не закрылась вовремя. Установка отменена.");
                CheckIdle(root);
                if (WindowsInstaller.Installed(root, ReleaseCheck.Installed) != msi)
                    throw new IOException("Тип установки изменился. Обновление отменено.");

                if (msi)
                {
                    if (!old.IsClean(root))
                        throw new IOException("Состав текущей установки изменился.");
                    if (!WindowsInstaller.Install(package))
                    {
                        MessageBox.Show("Для завершения обновления перезагрузите Windows.", "DXF Doctor");
                        return 0;
                    }
                    if (!WindowsInstaller.Installed(root, target))
                        throw new IOException("Регистрация новой версии не подтверждена.");
                    var installed = UpdateFiles.Read(root);
                    if (!Same(installed.Digest, expected!))
                        throw new InvalidDataException("Состав установки не совпадает с проверенным MSI.");
                    Launch(root, target, installed, id, false);
                }
                else if (separate)
                {
                    Launch(next!, target, fresh!, id, true);
                    next = null;
                }
                else
                {
                    if (!old.IsClean(root))
                        throw new IOException("Содержимое исходной папки изменилось. Обновление отменено.");
                    UpdateFiles.Swap(root, next!, root + ".backup-" + id, () => Launch(root, target, fresh!, id, false));
                    next = null;
                }
                return 0;
            }
            catch (UpdateFiles.StartupPending ex)
            {
                // Keep both copies. The new process may be busy; never close it or roll back under it.
                next = null;
                MessageBox.Show(ex.Message, "DXF Doctor", MessageBoxButton.OK, MessageBoxImage.Warning);
                return 1;
            }
            catch (Exception ex) when (!committed)
            {
                writer.WriteLine(ex.Message.ReplaceLineEndings(" "));
                return 1;
            }
            catch (Exception ex)
            {
                MessageBox.Show($"Не удалось завершить обновление.\n\n{ex.Message}", "DXF Doctor",
                    MessageBoxButton.OK, MessageBoxImage.Warning);
                if (parent.HasExited && old != null)
                {
                    CheckIdle(root);
                    WindowsInstaller.Installed(root, ReleaseCheck.Installed);
                    Launch(root, ReleaseCheck.Installed, old, id, false);
                }
                return 1;
            }
            finally
            {
                if (next != null) fresh?.RemoveOwnedFiles(next);
                if (committed && package != null)
                {
                    UpdateFiles.CheckDirectory(Stage(id));
                    using (UpdateFiles.OpenVerified(package, digest)) { }
                    File.Delete(package);
                }
            }
        }
        catch (Exception) { return 1; } // No trusted peer or no verified executable to recover.
    }

    static void Launch(string root, Version version, UpdateFiles files, string id, bool separate)
    {
        using var held = files.HoldImage(root);
        if (!files.IsClean(root))
            throw new IOException("Состав файлов программы не подтверждён. Автоматический запуск отменён.");
        CheckVersion(root, version);

        // A process handle alone is not success. The new WPF window confirms ContentRendered
        // over a one-use channel. Do not roll back underneath an unresponsive, still-live process.
        using NamedPipeServerStream ready = new($"DXFDoctor-ready-{id}", PipeDirection.InOut, 1,
            PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        var start = StartInfo(root);
        start.Environment[ReturnKey] = $"{id}:{UpdateFiles.Read(Root).Digest}:{(separate ? "copy" : "app")}";
        using var process = Process.Start(start) ?? throw new IOException("Не удалось открыть DXF Doctor.");
        try
        {
            using CancellationTokenSource limit = new(TimeSpan.FromSeconds(45));
            var connected = ready.WaitForConnectionAsync(limit.Token);
            while (!connected.IsCompleted)
                if (process.WaitForExit(100))
                    throw new IOException();
            connected.GetAwaiter().GetResult();
            var signal = new byte[1];
            if (!GetNamedPipeClientProcessId(ready.SafePipeHandle, out int pid) || pid != process.Id ||
                ready.ReadAsync(signal.AsMemory(), limit.Token).AsTask().GetAwaiter().GetResult() != 1 ||
                signal[0] != 1 || process.HasExited)
                throw new IOException();
        }
        catch (Exception ex)
        {
            if (!process.HasExited)
                throw new UpdateFiles.StartupPending($"Не удалось подтвердить открытие окна DXF Doctor. Программа ещё выполняется. Папка: {root}");
            throw new IOException("Новая версия закрылась, не открыв окно.", ex);
        }
    }

    // The helper cannot unlink its own mapped EXE. Wait for that specific process before
    // reclaiming its private, verified copy. No cleanup path comes from the command line.
    internal static bool AfterRestart(Window window)
    {
        var value = Environment.GetEnvironmentVariable(ReturnKey);
        Environment.SetEnvironmentVariable(ReturnKey, null);
        if (value?.Split(':') is not [var id, var digest, var mode] || !ValidId(id))
            return false;
        window.ContentRendered += Ready;
        return mode == "copy";

        void Ready(object? sender, EventArgs e)
        {
            window.ContentRendered -= Ready;
            try
            {
                using NamedPipeClientStream pipe = new(".", $"DXFDoctor-ready-{id}", PipeDirection.InOut,
                    PipeOptions.CurrentUserOnly);
                pipe.Connect(5000);
                if (!GetNamedPipeServerProcessId(pipe.SafePipeHandle, out int pid))
                    return;
                using var owner = Process.GetProcessById(pid);
                var helper = Helper(id);
                if (!Same(owner.MainModule?.FileName, Path.Combine(helper, Exe)))
                    return;
                var files = UpdateFiles.Read(helper);
                if (files.Digest != digest) return;
                pipe.WriteByte(1);
                if (!owner.WaitForExit(5000)) return;
                files.RemoveOwnedFiles(helper);
                Directory.Delete(Stage(id), recursive: false);
            }
            catch (Exception e2) when (e2 is IOException or UnauthorizedAccessException or InvalidDataException
                       or InvalidOperationException or Win32Exception or ArgumentException or TimeoutException) { }
        }
    }
}
