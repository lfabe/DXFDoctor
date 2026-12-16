using System.IO.Compression;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;

[assembly: InternalsVisibleTo("DXFDoctor")]

namespace Doctor;

/// <summary>Published file identities, not a list of everything found beside the executable.</summary>
internal sealed class UpdateFiles
{
    const string Manifest = "DXFDoctor.payload";
    const int MaxFiles = 4096, MaxManifest = 1024 * 1024;
    const long MaxFile = 128L << 20, MaxTotal = 512L << 20;
    readonly byte[] inventory;
    readonly Dictionary<string, string> hashes = new(StringComparer.OrdinalIgnoreCase);
    internal string Digest { get; }

    UpdateFiles(byte[] bytes)
    {
        inventory = bytes;
        Digest = Convert.ToHexStringLower(SHA256.HashData(bytes));
        using StringReader lines = new(new UTF8Encoding(false, true).GetString(bytes));
        while (lines.ReadLine() is string line)
        {
            if (line.Length < 67 || line[64..66] != "  " || !ValidHash(line[..64]) ||
                !SafeName(line[66..]) || !hashes.TryAdd(line[66..], line[..64]) || hashes.Count > MaxFiles)
                throw InvalidPayload();
        }
        foreach (var name in new[] { "DXFDoctor.exe", "DXFDoctor.dll", "DXFDoctor.runtimeconfig.json",
                                     "DXFDoctor.deps.json", "Core.dll", "DXFDoctor.Cli.exe" })
            if (!hashes.ContainsKey(name))
                throw InvalidPayload();
        if (!hashes.TryAdd(Manifest, Digest))
            throw InvalidPayload();
    }

    static InvalidDataException InvalidPayload() => new("Неверный состав файлов DXF Doctor.");
    static bool ValidHash(string value) => value.Length == 64 && value.All(char.IsAsciiHexDigit);

    // Both published formats contain files directly at the root or one language directory below.
    static bool SafeName(string name)
    {
        if (name.Length > 160 || name.Count(c => c == '/') > 1)
            return false;
        foreach (string part in name.Split('/'))
        {
            if (part.Length == 0 || part[0] == '.' || part[^1] == '.' ||
                part.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not ('.' or '_' or '-' or '+')))
                return false;
            var device = part.Split('.')[0].ToUpperInvariant();
            if (device is "CON" or "AUX" or "NUL" or "PRN" ||
                device.Length == 4 && device[..3] is "COM" or "LPT" && char.IsAsciiDigit(device[3]))
                return false;
        }
        return true;
    }

    internal static void CheckDirectory(string root)
    {
        for (DirectoryInfo? dir = new(root); dir != null; dir = dir.Parent)
            if (!dir.Exists || dir.Attributes.HasFlag(FileAttributes.ReparsePoint))
                throw new IOException("Папка обновления отсутствует или перенаправлена.");
    }

    static FileStream OpenRegular(string path)
    {
        if ((File.GetAttributes(path) & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0)
            throw InvalidPayload();
        return File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read);
    }

    // Keep this exact file locked for the whole read/application. Do not hash and then reopen by name.
    internal static FileStream OpenVerified(string path, string digest)
    {
        var file = OpenRegular(path);
        try
        {
            if (!ValidHash(digest) || file.Length is <= 0 or > MaxTotal ||
                !Convert.ToHexStringLower(SHA256.HashData(file)).Equals(digest, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Контрольная сумма файла не совпадает. Установка отменена.");
            file.Position = 0;
            return file;
        }
        catch
        {
            file.Dispose();
            throw;
        }
    }

    internal static UpdateFiles Read(string root)
    {
        CheckDirectory(root);
        using var stream = OpenRegular(Path.Combine(root, Manifest));
        if (stream.Length > MaxManifest)
            throw InvalidPayload();
        var bytes = new byte[stream.Length];
        stream.ReadExactly(bytes);
        return new(bytes);
    }

    internal bool IsClean(string root)
    {
        CheckDirectory(root);
        var expected = new HashSet<string>(hashes.Keys, StringComparer.OrdinalIgnoreCase);
        var dirs = hashes.Keys.Where(n => n.Contains('/')).Select(n => n.Split('/')[0])
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        return Matches(root, "") && expected.Count == 0 && dirs.Count == 0;

        bool Matches(string dir, string prefix)
        {
            foreach (var path in Directory.EnumerateFileSystemEntries(dir))
            {
                string name = prefix + Path.GetFileName(path);
                var attributes = File.GetAttributes(path);
                if (attributes.HasFlag(FileAttributes.ReparsePoint))
                    return false;
                if (attributes.HasFlag(FileAttributes.Directory))
                {
                    if (!dirs.Remove(name) || !Matches(path, name + "/"))
                        return false;
                }
                else
                {
                    if (!expected.Remove(name))
                        return false;
                    try { using var file = OpenVerified(path, hashes[name]); }
                    catch (InvalidDataException) { return false; }
                }
            }
            return true;
        }
    }

    static void CheckEmpty(string root)
    {
        CheckDirectory(root);
        if (Directory.EnumerateFileSystemEntries(root).Any())
            throw new IOException("Для обновления требуется пустая служебная папка.");
    }

    internal FileStream HoldImage(string root) =>
        OpenVerified(Path.Combine(root, "DXFDoctor.exe"), hashes["DXFDoctor.exe"]);

    internal void CopyRuntime(string root, string helper, CancellationToken ct)
    {
        CheckDirectory(root);
        CheckEmpty(helper);
        using (var output = NewFile(helper, Manifest))
            output.Write(inventory);
        foreach (var (name, digest) in hashes)
        {
            ct.ThrowIfCancellationRequested();
            if (Path.GetExtension(name).ToLowerInvariant() is not (".dll" or ".exe" or ".json"))
                continue;
            var path = Path.Combine(root, name);
            CheckDirectory(Path.GetDirectoryName(path)!);
            using var source = OpenVerified(path, digest);
            using var output = NewFile(helper, name);
            source.CopyTo(output);
        }
    }

    static FileStream NewFile(string root, string name)
    {
        string path = Path.Combine(root, name);
        var dir = Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        CheckDirectory(dir.FullName);
        return File.Open(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
    }

    internal static UpdateFiles Extract(Stream package, string root)
    {
        CheckEmpty(root);
        using ZipArchive archive = new(package, ZipArchiveMode.Read, leaveOpen: true);
        Dictionary<string, ZipArchiveEntry> entries = new(StringComparer.OrdinalIgnoreCase);
        long total = 0;
        foreach (var entry in archive.Entries)
        {
            const string prefix = "DXFDoctor/";
            var name = entry.FullName.Replace('\\', '/');
            if (!name.StartsWith(prefix, StringComparison.Ordinal) || !SafeName(name[prefix.Length..]) ||
                !entries.TryAdd(name[prefix.Length..], entry) || entries.Count > MaxFiles + 1 ||
                entry.Length is <= 0 or > MaxFile || (total += entry.Length) > MaxTotal ||
                (entry.ExternalAttributes & (int)FileAttributes.ReparsePoint) != 0 ||
                ((entry.ExternalAttributes >> 16) & 0xf000) is not (0 or 0x8000))
                throw InvalidPayload();
        }
        if (!entries.TryGetValue(Manifest, out var list) || list.Length > MaxManifest)
            throw InvalidPayload();
        byte[] bytes = new byte[list.Length];
        using (var stream = list.Open()) stream.ReadExactly(bytes);
        UpdateFiles files = new(bytes);
        if (entries.Count != files.hashes.Count || entries.Keys.Any(name => !files.hashes.ContainsKey(name)))
            throw InvalidPayload();

        byte[] buffer = new byte[81920];
        try
        {
            foreach (var (name, entry) in entries)
            {
                using var source = entry.Open();
                using var output = NewFile(root, name);
                for (long remaining = entry.Length; remaining > 0;)
                {
                    int count = (int)Math.Min(remaining, buffer.Length);
                    source.ReadExactly(buffer.AsSpan(0, count));
                    output.Write(buffer, 0, count);
                    remaining -= count;
                }
                if (source.ReadByte() != -1)
                    throw InvalidPayload();
            }
            if (!files.IsClean(root))
                throw InvalidPayload();
            return files;
        }
        catch
        {
            files.RemoveOwnedFiles(root);
            throw;
        }
    }

    // Only call for private staging. A changed file, junction or nonempty directory is never removed.
    internal void RemoveOwnedFiles(string root)
    {
        foreach (var (name, digest) in hashes)
        {
            string path = Path.Combine(root, name);
            try
            {
                CheckDirectory(Path.GetDirectoryName(path)!);
                using (OpenVerified(path, digest)) { }
                File.Delete(path);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException) { }
        }
        foreach (string dir in hashes.Keys.Where(n => n.Contains('/')).Select(n => n.Split('/')[0])
                     .Distinct(StringComparer.OrdinalIgnoreCase).Append(""))
            try
            {
                string path = Path.Combine(root, dir);
                CheckDirectory(path);
                Directory.Delete(path, recursive: false);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    // A running application must not have its files moved out from under it.
    internal sealed class StartupPending(string message) : IOException(message);

    internal static void Swap(string root, string next, string backup, Action launch)
    {
        Directory.Move(root, backup);
        try
        {
            Directory.Move(next, root);
            try { launch(); }
            catch (StartupPending) { throw; }
            catch
            {
                Directory.Move(root, next);
                throw;
            }
        }
        catch
        {
            if (!Directory.Exists(root))
                Directory.Move(backup, root);
            throw;
        }
    }
}
