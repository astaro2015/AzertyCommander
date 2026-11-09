using System.IO.Compression;
using System.Text;
using SharpCompress.Archives;
using SharpCompress.Readers;

namespace AzertyCommander;

internal static class FileOperations
{
    private const int CompareBufferSize = 1024 * 1024;
    private const int TransferBufferSize = 1024 * 1024;
    private static readonly Encoding[] ZipNameEncodings =
    [
        Encoding.UTF8,
        Encoding.GetEncoding(866),
        Encoding.GetEncoding(1251),
        Encoding.GetEncoding(437)
    ];

    public static Task CopyAsync(IReadOnlyList<FileSystemEntry> entries, string targetDirectory, IProgress<OperationProgress> progress, CancellationToken token, FileConflictPlan? conflictPlan = null)
    {
        return Task.Run(() =>
        {
            var operations = PrepareOperationItems(entries, targetDirectory);
            var state = new TransferProgressState(
                progress,
                Math.Max(1, CountEntries(operations.Select(operation => operation.Entry))),
                CountBytes(operations.Select(operation => operation.Entry)));

            foreach (var (entry, destination) in operations)
            {
                token.ThrowIfCancellationRequested();
                if (entry.IsDirectory)
                {
                    CopyDirectory(entry.FullPath, destination, state, token, conflictPlan);
                }
                else
                {
                    CopyFile(entry.FullPath, destination, state, token, conflictPlan);
                }
            }
        }, token);
    }

    public static Task<FileCompareResult> CompareFilesByBytesAsync(string leftPath, string rightPath, IProgress<OperationProgress> progress, CancellationToken token)
    {
        return Task.Run(() =>
        {
            var leftInfo = new FileInfo(leftPath);
            var rightInfo = new FileInfo(rightPath);
            if (!leftInfo.Exists)
            {
                throw new FileNotFoundException("Левый файл не найден.", leftPath);
            }

            if (!rightInfo.Exists)
            {
                throw new FileNotFoundException("Правый файл не найден.", rightPath);
            }

            if (leftInfo.Length != rightInfo.Length)
            {
                progress.Report(new OperationProgress(1, 1, "Размеры файлов отличаются."));
                return new FileCompareResult(false, leftInfo.Length, rightInfo.Length, null);
            }

            if (leftInfo.Length == 0)
            {
                progress.Report(new OperationProgress(1, 1, "Пустые файлы одинаковы."));
                return new FileCompareResult(true, 0, 0, null);
            }

            var leftBuffer = new byte[CompareBufferSize];
            var rightBuffer = new byte[CompareBufferSize];
            var processed = 0L;

            using var leftStream = new FileStream(leftPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, CompareBufferSize, FileOptions.SequentialScan);
            using var rightStream = new FileStream(rightPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, CompareBufferSize, FileOptions.SequentialScan);

            while (processed < leftInfo.Length)
            {
                token.ThrowIfCancellationRequested();
                var leftRead = ReadBlock(leftStream, leftBuffer, token);
                var rightRead = ReadBlock(rightStream, rightBuffer, token);

                if (leftRead != rightRead)
                {
                    return new FileCompareResult(false, leftInfo.Length, rightInfo.Length, processed);
                }

                for (var index = 0; index < leftRead; index++)
                {
                    if (leftBuffer[index] != rightBuffer[index])
                    {
                        return new FileCompareResult(false, leftInfo.Length, rightInfo.Length, processed + index);
                    }
                }

                processed += leftRead;
                var progressValue = (int)Math.Clamp(processed * 1000 / leftInfo.Length, 0, 1000);
                progress.Report(new OperationProgress(progressValue, 1000, $"Сравнение: {FormatBytes(processed)} из {FormatBytes(leftInfo.Length)}", processed, leftInfo.Length));
            }

            return new FileCompareResult(true, leftInfo.Length, rightInfo.Length, null);
        }, token);
    }

    public static Task MoveAsync(IReadOnlyList<FileSystemEntry> entries, string targetDirectory, IProgress<OperationProgress> progress, CancellationToken token, FileConflictPlan? conflictPlan = null)
    {
        return Task.Run(() =>
        {
            var operations = PrepareOperationItems(entries, targetDirectory);
            var state = new TransferProgressState(
                progress,
                Math.Max(1, CountEntries(operations.Select(operation => operation.Entry))),
                CountBytes(operations.Select(operation => operation.Entry)));

            foreach (var (entry, destination) in operations)
            {
                token.ThrowIfCancellationRequested();
                if (entry.IsDirectory)
                {
                    MoveDirectory(entry.FullPath, destination, state, token, conflictPlan);
                }
                else
                {
                    MoveFile(entry.FullPath, destination, state, token, conflictPlan);
                }
            }
        }, token);
    }

    public static Task DeleteAsync(IReadOnlyList<FileSystemEntry> entries, bool permanent, IProgress<OperationProgress> progress, CancellationToken token)
    {
        return Task.Run(() =>
        {
            var items = entries
                .Where(entry => !entry.IsParent && !entry.IsRemote)
                .ToList();
            if (items.Count == 0)
            {
                return;
            }

            if (permanent)
            {
                DeletePermanently(items, progress, token);
            }
            else
            {
                MoveToRecycleBin(items, progress, token);
            }
        }, token);
    }

    public static Task CreateZipAsync(IReadOnlyList<FileSystemEntry> entries, string zipPath, IProgress<OperationProgress> progress, CancellationToken token)
    {
        return Task.Run(() =>
        {
            var zipFullPath = Path.GetFullPath(zipPath);
            PrivilegedFileOperations.CreateDirectory(Path.GetDirectoryName(zipFullPath)!);
            var items = Math.Max(1, CountEntries(entries));
            var bytes = CountBytes(entries);
            PrivilegedFileOperations.WriteFile(zipFullPath, output =>
            {
                var state = new TransferProgressState(progress, items, bytes);
                using var zipStream = new FileStream(output, FileMode.Create, FileAccess.ReadWrite, FileShare.None);
                using var archive = new ZipArchive(zipStream, ZipArchiveMode.Create, false, Encoding.UTF8);
                foreach (var entry in entries)
                {
                    token.ThrowIfCancellationRequested();
                    if (entry.IsDirectory)
                        AddDirectoryToZip(archive, entry.FullPath, entry.Name, zipFullPath, state, token);
                    else
                        AddFileToZip(archive, entry.FullPath, entry.Name, zipFullPath, state, token);
                }
            });
        }, token);
    }

    public static Task AddEntriesToZipAsync(
        string zipPath,
        string internalPath,
        IReadOnlyList<FileSystemEntry> entries,
        IProgress<OperationProgress> progress,
        CancellationToken token)
    {
        return Task.Run(() => EditZipSafely(zipPath, archive =>
        {
            var state = new TransferProgressState(progress, Math.Max(1, CountEntries(entries)), CountBytes(entries));
            var prefix = NormalizeZipEntryPath(internalPath);
            foreach (var entry in entries.Where(entry => !entry.IsParent && !entry.IsRemote && !entry.IsArchiveEntry))
            {
                token.ThrowIfCancellationRequested();
                var targetPath = prefix.Length == 0 ? entry.Name : prefix + "/" + entry.Name;
                DeleteZipPath(archive, targetPath);
                if (entry.IsDirectory)
                {
                    AddDirectoryToZip(archive, entry.FullPath, targetPath, Path.GetFullPath(zipPath), state, token);
                }
                else
                {
                    AddFileToZip(archive, entry.FullPath, targetPath, Path.GetFullPath(zipPath), state, token);
                }
            }
        }), token);
    }

    public static Task DeleteZipEntriesAsync(IReadOnlyList<FileSystemEntry> entries, IProgress<OperationProgress> progress, CancellationToken token)
    {
        return Task.Run(() =>
        {
            foreach (var group in entries.Where(entry => entry.IsArchiveEntry && !entry.IsParent).GroupBy(entry => entry.ArchivePath, StringComparer.OrdinalIgnoreCase))
            {
                if (!IsZipFile(group.Key)) throw new InvalidOperationException("Редактирование доступно только для ZIP.");
                EditZipSafely(group.Key, archive =>
                {
                    var selected = group.ToList();
                    for (var index = 0; index < selected.Count; index++)
                    {
                        token.ThrowIfCancellationRequested();
                        DeleteZipPath(archive, selected[index].ArchiveEntryPath);
                        progress.Report(new OperationProgress(index + 1, selected.Count, selected[index].Name));
                    }
                });
            }
        }, token);
    }

    public static Task RenameZipEntryAsync(FileSystemEntry entry, string newName, IProgress<OperationProgress> progress, CancellationToken token)
    {
        return Task.Run(() =>
        {
            if (!entry.IsArchiveEntry || !IsZipFile(entry.ArchivePath)) throw new InvalidOperationException("Редактирование доступно только для ZIP.");
            if (string.IsNullOrWhiteSpace(newName) || newName.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || newName.Contains('/') || newName.Contains('\\'))
            {
                throw new InvalidOperationException("Новое имя недопустимо.");
            }

            EditZipSafely(entry.ArchivePath, archive =>
            {
                var oldPath = NormalizeZipEntryPath(entry.ArchiveEntryPath);
                var parent = ParentArchiveEntryPath(oldPath);
                var newPath = parent.Length == 0 ? newName : parent + "/" + newName;
                var matching = archive.Entries.Where(item =>
                {
                    var path = NormalizeZipEntryPath(item.FullName);
                    return string.Equals(path, oldPath, StringComparison.OrdinalIgnoreCase) || path.StartsWith(oldPath + "/", StringComparison.OrdinalIgnoreCase);
                }).ToList();
                if (matching.Count == 0) throw new InvalidOperationException("Элемент ZIP не найден.");
                if (archive.Entries.Any(item =>
                {
                    var path = NormalizeZipEntryPath(item.FullName);
                    return !path.StartsWith(oldPath + "/", StringComparison.OrdinalIgnoreCase) &&
                        !string.Equals(path, oldPath, StringComparison.OrdinalIgnoreCase) &&
                        (string.Equals(path, newPath, StringComparison.OrdinalIgnoreCase) || path.StartsWith(newPath + "/", StringComparison.OrdinalIgnoreCase));
                }))
                {
                    throw new IOException("В ZIP уже есть элемент с таким именем.");
                }

                for (var index = 0; index < matching.Count; index++)
                {
                    token.ThrowIfCancellationRequested();
                    var sourceEntry = matching[index];
                    var sourcePath = NormalizeZipEntryPath(sourceEntry.FullName);
                    var suffix = sourcePath.Length == oldPath.Length ? string.Empty : sourcePath[oldPath.Length..];
                    var destinationName = newPath + suffix + (IsZipDirectoryEntry(sourceEntry) && !suffix.EndsWith('/') ? "/" : string.Empty);
                    var targetEntry = archive.CreateEntry(destinationName, CompressionLevel.Optimal);
                    if (!IsZipDirectoryEntry(sourceEntry))
                    {
                        using var source = sourceEntry.Open();
                        using var destination = targetEntry.Open();
                        source.CopyTo(destination);
                    }
                    progress.Report(new OperationProgress(index + 1, matching.Count, destinationName));
                }
                foreach (var sourceEntry in matching) sourceEntry.Delete();
            });
        }, token);
    }

    public static Task ExtractZipAsync(IReadOnlyList<string> zipPaths, string targetDirectory, IProgress<OperationProgress> progress, CancellationToken token)
    {
        return Task.Run(() =>
        {
            var total = Math.Max(1, CountZipEntries(zipPaths));
            var current = 0;

            foreach (var zipPath in zipPaths)
            {
                token.ThrowIfCancellationRequested();
                var destinationRoot = zipPaths.Count == 1
                    ? targetDirectory
                    : Path.Combine(targetDirectory, Path.GetFileNameWithoutExtension(zipPath));
                PrivilegedFileOperations.CreateDirectory(destinationRoot);

                if (!IsZipFile(zipPath))
                {
                    using var compressedArchive = ArchiveFactory.OpenArchive(zipPath, new ReaderOptions());
                    foreach (var entry in compressedArchive.Entries)
                    {
                        token.ThrowIfCancellationRequested();
                        var key = entry.Key ?? string.Empty;
                        var destinationPath = GetSafeExtractPath(destinationRoot, key);
                        if (entry.IsDirectory)
                        {
                            PrivilegedFileOperations.CreateDirectory(destinationPath);
                        }
                        else
                        {
                            PrivilegedFileOperations.CreateDirectory(Path.GetDirectoryName(destinationPath) ?? destinationRoot);
                            PrivilegedFileOperations.WriteFile(destinationPath, output =>
                            {
                                using var source = entry.OpenEntryStream();
                                using var destination = new FileStream(output, FileMode.Create, FileAccess.Write, FileShare.None, TransferBufferSize, FileOptions.SequentialScan);
                                source.CopyTo(destination);
                            });
                        }
                        current++;
                        progress.Report(new OperationProgress(current, total, key));
                    }
                    continue;
                }

                using var archive = OpenZipRead(zipPath);
                foreach (var entry in archive.Entries)
                {
                    token.ThrowIfCancellationRequested();
                    var destinationPath = GetSafeExtractPath(destinationRoot, entry.FullName);

                    if (entry.FullName.EndsWith("/", StringComparison.Ordinal) ||
                        entry.FullName.EndsWith("\\", StringComparison.Ordinal))
                    {
                        PrivilegedFileOperations.CreateDirectory(destinationPath);
                    }
                    else
                    {
                        PrivilegedFileOperations.CreateDirectory(Path.GetDirectoryName(destinationPath) ?? destinationRoot);
                        PrivilegedFileOperations.WriteFile(destinationPath, output => entry.ExtractToFile(output, true));
                    }

                    current++;
                    progress.Report(new OperationProgress(current, total, entry.FullName));
                }
            }
        }, token);
    }

    public static bool IsZipFile(string path)
    {
        return File.Exists(path) && string.Equals(Path.GetExtension(path), ".zip", StringComparison.OrdinalIgnoreCase);
    }

    public static bool IsArchiveFile(string path)
    {
        if (!File.Exists(path))
        {
            return false;
        }

        var extension = Path.GetExtension(path);
        return extension.Equals(".zip", StringComparison.OrdinalIgnoreCase) ||
            extension.Equals(".7z", StringComparison.OrdinalIgnoreCase) ||
            extension.Equals(".rar", StringComparison.OrdinalIgnoreCase);
    }

    public static bool IsEditableArchive(string path) => IsZipFile(path);

    public static string ParentZipEntryPath(string entryPath)
    {
        var clean = NormalizeZipEntryPath(entryPath);
        var separator = clean.LastIndexOf('/');
        return separator <= 0 ? string.Empty : clean[..separator];
    }

    public static string ParentArchiveEntryPath(string entryPath) => ParentZipEntryPath(entryPath);

    public static IReadOnlyList<FileSystemEntry> ListArchiveEntries(string archivePath, string internalPath)
    {
        return IsZipFile(archivePath)
            ? ListZipEntries(archivePath, internalPath)
            : ListCompressedArchiveEntries(archivePath, internalPath);
    }

    public static IReadOnlyList<FileSystemEntry> ListZipEntries(string zipPath, string internalPath)
    {
        var archivePath = Path.GetFullPath(zipPath);
        var currentPath = NormalizeZipEntryPath(internalPath);
        var prefix = currentPath.Length == 0 ? string.Empty : currentPath + "/";
        var items = new Dictionary<string, ZipListItem>(StringComparer.OrdinalIgnoreCase);

        using var archive = OpenZipRead(archivePath);
        foreach (var entry in archive.Entries)
        {
            var rawName = NormalizeZipName(entry.FullName);
            var entryIsDirectory = rawName.EndsWith("/", StringComparison.Ordinal);
            var fullName = NormalizeZipEntryPath(rawName);
            if (fullName.Length == 0)
            {
                continue;
            }

            if (prefix.Length > 0 && !fullName.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var remainder = prefix.Length == 0 ? fullName : fullName[prefix.Length..];
            if (remainder.Length == 0)
            {
                continue;
            }

            var separator = remainder.IndexOf('/');
            var name = separator >= 0 ? remainder[..separator] : remainder;
            var isDirectory = separator >= 0 || entryIsDirectory;
            var entryPath = prefix + name;

            if (!items.TryGetValue(name, out var item))
            {
                item = new ZipListItem(name, entryPath, isDirectory);
                items[name] = item;
            }

            item.IsDirectory |= isDirectory;
            if (!isDirectory)
            {
                item.Size = entry.Length;
            }

            if (entry.LastWriteTime.LocalDateTime > item.Modified)
            {
                item.Modified = entry.LastWriteTime.LocalDateTime;
            }
        }

        var loaded = new List<FileSystemEntry>();
        loaded.Add(CreateZipFileSystemEntry("..", archivePath, ParentZipEntryPath(currentPath), isDirectory: true, isParent: true, null, DateTime.MinValue));

        loaded.AddRange(items.Values
            .OrderByDescending(item => item.IsDirectory)
            .ThenBy(item => item.Name, StringComparer.CurrentCultureIgnoreCase)
            .Select(item => CreateZipFileSystemEntry(
                item.Name,
                archivePath,
                item.EntryPath,
                item.IsDirectory,
                isParent: false,
                item.IsDirectory ? null : item.Size,
                item.Modified == DateTime.MinValue ? File.GetLastWriteTime(archivePath) : item.Modified)));

        return loaded;
    }

    private static IReadOnlyList<FileSystemEntry> ListCompressedArchiveEntries(string archivePath, string internalPath)
    {
        var fullArchivePath = Path.GetFullPath(archivePath);
        var currentPath = NormalizeZipEntryPath(internalPath);
        var prefix = currentPath.Length == 0 ? string.Empty : currentPath + "/";
        var items = new Dictionary<string, ZipListItem>(StringComparer.OrdinalIgnoreCase);
        using var archive = ArchiveFactory.OpenArchive(fullArchivePath, new ReaderOptions());
        foreach (var entry in archive.Entries)
        {
            var rawName = NormalizeZipName(entry.Key ?? string.Empty);
            var fullName = NormalizeZipEntryPath(rawName);
            if (fullName.Length == 0 || prefix.Length > 0 && !fullName.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var remainder = prefix.Length == 0 ? fullName : fullName[prefix.Length..];
            if (remainder.Length == 0)
            {
                continue;
            }

            var separator = remainder.IndexOf('/');
            var name = separator >= 0 ? remainder[..separator] : remainder;
            var isDirectory = separator >= 0 || entry.IsDirectory;
            var entryPath = prefix + name;
            if (!items.TryGetValue(name, out var item))
            {
                item = new ZipListItem(name, entryPath, isDirectory);
                items[name] = item;
            }

            item.IsDirectory |= isDirectory;
            if (!isDirectory) item.Size = entry.Size;
            var modified = entry.LastModifiedTime ?? File.GetLastWriteTime(fullArchivePath);
            if (modified > item.Modified) item.Modified = modified;
        }

        var loaded = new List<FileSystemEntry>();
        loaded.Add(CreateZipFileSystemEntry("..", fullArchivePath, ParentArchiveEntryPath(currentPath), true, true, null, DateTime.MinValue));

        loaded.AddRange(items.Values
            .OrderByDescending(item => item.IsDirectory)
            .ThenBy(item => item.Name, StringComparer.CurrentCultureIgnoreCase)
            .Select(item => CreateZipFileSystemEntry(
                item.Name,
                fullArchivePath,
                item.EntryPath,
                item.IsDirectory,
                false,
                item.IsDirectory ? null : item.Size,
                item.Modified == DateTime.MinValue ? File.GetLastWriteTime(fullArchivePath) : item.Modified)));
        return loaded;
    }

    public static Task ExtractArchiveEntriesAsync(IReadOnlyList<FileSystemEntry> entries, string targetDirectory, IProgress<OperationProgress> progress, CancellationToken token)
    {
        return Task.Run(() =>
        {
            var archiveEntries = entries
                .Where(entry => entry.IsArchiveEntry && !entry.IsParent)
                .ToList();
            if (archiveEntries.Count == 0)
            {
                return;
            }

            PrivilegedFileOperations.CreateDirectory(targetDirectory);
            var state = new TransferProgressState(
                progress,
                Math.Max(1, CountArchiveSelectionItems(archiveEntries)),
                CountArchiveSelectionBytes(archiveEntries));

            foreach (var group in archiveEntries.GroupBy(entry => entry.ArchivePath, StringComparer.OrdinalIgnoreCase))
            {
                token.ThrowIfCancellationRequested();
                if (!IsZipFile(group.Key))
                {
                    ExtractCompressedArchiveEntries(group.Key, group.ToList(), targetDirectory, state, token);
                    continue;
                }

                using var archive = OpenZipRead(group.Key);
                foreach (var entry in group)
                {
                    token.ThrowIfCancellationRequested();
                    if (entry.IsDirectory)
                    {
                        ExtractArchiveDirectory(archive, entry, targetDirectory, state, token);
                    }
                    else
                    {
                        ExtractArchiveFile(archive, entry, targetDirectory, state, token);
                    }
                }
            }
        }, token);
    }

    public static bool HasTopLevelConflicts(IReadOnlyList<FileSystemEntry> entries, string targetDirectory)
    {
        return entries.Any(entry =>
        {
            var destination = Path.Combine(targetDirectory, entry.Name);
            if (!entry.IsArchiveEntry && IsSamePath(entry.FullPath, destination))
            {
                return false;
            }

            return entry.IsDirectory ? Directory.Exists(destination) : File.Exists(destination);
        });
    }

    public static Task<IReadOnlyList<FileConflict>> FindConflictsAsync(
        IReadOnlyList<FileSystemEntry> entries,
        string targetDirectory,
        IProgress<OperationProgress>? progress,
        CancellationToken token)
    {
        return Task.Run<IReadOnlyList<FileConflict>>(() =>
        {
            var conflicts = new List<FileConflict>();
            var pending = new Stack<(string Source, string Destination, bool IsDirectory)>();
            foreach (var entry in entries.Where(entry => !entry.IsParent && !entry.IsRemote && !entry.IsArchiveEntry))
            {
                pending.Push((entry.FullPath, Path.Combine(targetDirectory, entry.Name), entry.IsDirectory));
            }

            var scanned = 0;
            while (pending.Count > 0)
            {
                token.ThrowIfCancellationRequested();
                var item = pending.Pop();
                var destinationIsDirectory = Directory.Exists(item.Destination);
                var destinationIsFile = File.Exists(item.Destination);
                if (item.IsDirectory)
                {
                    if (destinationIsFile)
                    {
                        conflicts.Add(CreateConflict(item.Source, item.Destination, true, false));
                        continue;
                    }

                    string[] children;
                    try { children = Directory.GetFileSystemEntries(item.Source); } catch { children = []; }
                    foreach (var child in children)
                    {
                        try
                        {
                            var attributes = File.GetAttributes(child);
                            pending.Push((child, Path.Combine(item.Destination, Path.GetFileName(child)), attributes.HasFlag(FileAttributes.Directory)));
                        }
                        catch { }
                    }
                }
                else if (destinationIsFile || destinationIsDirectory)
                {
                    conflicts.Add(CreateConflict(item.Source, item.Destination, false, destinationIsDirectory));
                }

                scanned++;
                if (scanned % 64 == 0)
                {
                    progress?.Report(new OperationProgress(0, 0, "Проверка совпадений: " + item.Source));
                }
            }

            return conflicts;
        }, token);
    }

    private static List<(FileSystemEntry Entry, string Destination)> PrepareOperationItems(IReadOnlyList<FileSystemEntry> entries, string targetDirectory)
    {
        var operations = new List<(FileSystemEntry Entry, string Destination)>();

        foreach (var entry in entries)
        {
            var destination = Path.GetFullPath(Path.Combine(targetDirectory, entry.Name));
            if (IsSamePath(entry.FullPath, destination))
            {
                continue;
            }

            if (entry.IsDirectory && IsSameOrChildPath(destination, entry.FullPath))
            {
                throw new InvalidOperationException("Нельзя копировать или перемещать папку внутрь самой себя.");
            }

            operations.Add((entry, destination));
        }

        return operations;
    }

    private static FileConflict CreateConflict(string sourcePath, string destinationPath, bool sourceIsDirectory, bool destinationIsDirectory)
    {
        long? sourceSize = null;
        long? destinationSize = null;
        DateTime sourceModified;
        DateTime destinationModified;
        if (sourceIsDirectory)
        {
            sourceModified = Directory.GetLastWriteTime(sourcePath);
        }
        else
        {
            var info = new FileInfo(sourcePath);
            sourceSize = info.Length;
            sourceModified = info.LastWriteTime;
        }

        if (destinationIsDirectory)
        {
            destinationModified = Directory.GetLastWriteTime(destinationPath);
        }
        else
        {
            var info = new FileInfo(destinationPath);
            destinationSize = info.Length;
            destinationModified = info.LastWriteTime;
        }

        return new FileConflict(
            sourcePath,
            destinationPath,
            sourceIsDirectory,
            destinationIsDirectory,
            sourceSize,
            destinationSize,
            sourceModified,
            destinationModified);
    }

    private static void CopyDirectory(string sourceDirectory, string destinationDirectory, TransferProgressState state, CancellationToken token, FileConflictPlan? conflictPlan)
    {
        var resolved = conflictPlan is null ? destinationDirectory : conflictPlan.ResolveDestination(destinationDirectory);
        if (resolved is null)
        {
            state.CompleteItems(Math.Max(1, CountDirectoryEntries(sourceDirectory)), sourceDirectory);
            return;
        }
        destinationDirectory = resolved;

        if (File.Exists(destinationDirectory))
        {
            PrivilegedFileOperations.DeleteFile(destinationDirectory);
        }
        PrivilegedFileOperations.CreateDirectory(destinationDirectory);
        state.CompleteItem(sourceDirectory);

        foreach (var file in SafeFiles(sourceDirectory))
        {
            token.ThrowIfCancellationRequested();
            CopyFile(file, Path.Combine(destinationDirectory, Path.GetFileName(file)), state, token, conflictPlan);
        }

        foreach (var directory in SafeDirectories(sourceDirectory))
        {
            token.ThrowIfCancellationRequested();
            CopyDirectory(directory, Path.Combine(destinationDirectory, Path.GetFileName(directory)), state, token, conflictPlan);
        }
    }

    private static void CopyFile(string sourceFile, string destinationFile, TransferProgressState state, CancellationToken token, FileConflictPlan? conflictPlan)
    {
        token.ThrowIfCancellationRequested();
        var resolved = conflictPlan is null ? destinationFile : conflictPlan.ResolveDestination(destinationFile);
        if (resolved is null)
        {
            state.CompleteItem(sourceFile);
            return;
        }
        destinationFile = resolved;
        if (Directory.Exists(destinationFile))
        {
            PrivilegedFileOperations.DeleteDirectory(destinationFile, recursive: true);
        }
        PrivilegedFileOperations.CreateDirectory(Path.GetDirectoryName(destinationFile) ?? ".");
        CopyFileWithProgress(sourceFile, destinationFile, state, token);
        state.CompleteItem(sourceFile);
    }

    private static void MoveDirectory(string sourceDirectory, string destinationDirectory, TransferProgressState state, CancellationToken token, FileConflictPlan? conflictPlan)
    {
        token.ThrowIfCancellationRequested();
        var resolved = conflictPlan is null ? destinationDirectory : conflictPlan.ResolveDestination(destinationDirectory);
        if (resolved is null)
        {
            state.CompleteItems(Math.Max(1, CountDirectoryEntries(sourceDirectory)), sourceDirectory);
            return;
        }
        destinationDirectory = resolved;
        if (File.Exists(destinationDirectory))
        {
            PrivilegedFileOperations.DeleteFile(destinationDirectory);
        }

        try
        {
            if (!Directory.Exists(destinationDirectory))
            {
                var bytes = CountDirectoryBytes(sourceDirectory);
                var items = Math.Max(1, CountDirectoryEntries(sourceDirectory));
                PrivilegedFileOperations.MoveDirectory(sourceDirectory, destinationDirectory);
                state.AddCompletedBytes(bytes, sourceDirectory, force: true);
                state.CompleteItems(items, sourceDirectory);
                return;
            }
        }
        catch (IOException exception) when (!PrivilegedFileOperations.IsAccessDenied(exception))
        {
            // Cross-volume moves and existing targets fall back to copy + delete.
        }

        PrivilegedFileOperations.CreateDirectory(destinationDirectory);
        state.CompleteItem(sourceDirectory);
        foreach (var file in SafeFiles(sourceDirectory))
        {
            token.ThrowIfCancellationRequested();
            MoveFile(file, Path.Combine(destinationDirectory, Path.GetFileName(file)), state, token, conflictPlan);
        }
        foreach (var directory in SafeDirectories(sourceDirectory))
        {
            token.ThrowIfCancellationRequested();
            MoveDirectory(directory, Path.Combine(destinationDirectory, Path.GetFileName(directory)), state, token, conflictPlan);
        }
        if (PrivilegedFileOperations.GetEntries(sourceDirectory).Length == 0)
        {
            PrivilegedFileOperations.DeleteDirectory(sourceDirectory, recursive: false);
        }
    }

    private static void MoveFile(string sourceFile, string destinationFile, TransferProgressState state, CancellationToken token, FileConflictPlan? conflictPlan)
    {
        token.ThrowIfCancellationRequested();
        var resolved = conflictPlan is null ? destinationFile : conflictPlan.ResolveDestination(destinationFile);
        if (resolved is null)
        {
            state.CompleteItem(sourceFile);
            return;
        }
        destinationFile = resolved;
        if (Directory.Exists(destinationFile))
        {
            PrivilegedFileOperations.DeleteDirectory(destinationFile, recursive: true);
        }
        PrivilegedFileOperations.CreateDirectory(Path.GetDirectoryName(destinationFile) ?? ".");

        try
        {
            var bytes = GetFileLength(sourceFile);
            PrivilegedFileOperations.MoveFile(sourceFile, destinationFile, true);
            state.AddCompletedBytes(bytes, sourceFile, force: true);
            state.CompleteItem(sourceFile);
            return;
        }
        catch (IOException exception) when (!PrivilegedFileOperations.IsAccessDenied(exception))
        {
            CopyFileWithProgress(sourceFile, destinationFile, state, token);
            PrivilegedFileOperations.DeleteFile(sourceFile);
        }

        state.CompleteItem(sourceFile);
    }

    private static void CopyFileWithProgress(string sourceFile, string destinationFile, TransferProgressState state, CancellationToken token)
    {
        long localBytes = 0;
        PrivilegedFileOperations.CopyFile(() =>
        {
            var buffer = new byte[TransferBufferSize];
            state.Report(sourceFile, force: true);
            using var source = new FileStream(sourceFile, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, TransferBufferSize, FileOptions.SequentialScan);
            using var destination = new FileStream(destinationFile, FileMode.Create, FileAccess.Write, FileShare.None, TransferBufferSize, FileOptions.SequentialScan);

            while (true)
            {
                token.ThrowIfCancellationRequested();
                var read = source.Read(buffer, 0, buffer.Length);
                if (read == 0) break;
                destination.Write(buffer, 0, read);
                localBytes += read;
                state.AddCompletedBytes(read, sourceFile);
            }
        }, sourceFile, destinationFile,
            bytes => state.AddCompletedBytes(bytes, sourceFile),
            () => state.RemoveCompletedBytes(localBytes));

        state.Report(sourceFile, force: true);
    }

    private static void AddDirectoryToZip(ZipArchive archive, string sourceDirectory, string relativeRoot, string zipPath, TransferProgressState state, CancellationToken token)
    {
        var hadEntries = false;
        foreach (var file in SafeFiles(sourceDirectory))
        {
            token.ThrowIfCancellationRequested();
            hadEntries = true;
            var relativePath = Path.Combine(relativeRoot, Path.GetFileName(file));
            AddFileToZip(archive, file, relativePath, zipPath, state, token);
        }

        foreach (var directory in SafeDirectories(sourceDirectory))
        {
            token.ThrowIfCancellationRequested();
            hadEntries = true;
            AddDirectoryToZip(archive, directory, Path.Combine(relativeRoot, Path.GetFileName(directory)), zipPath, state, token);
        }

        if (!hadEntries)
        {
            archive.CreateEntry(NormalizeZipName(relativeRoot) + "/");
            state.CompleteItem(relativeRoot);
        }
    }

    private static void AddFileToZip(ZipArchive archive, string sourceFile, string relativePath, string zipPath, TransferProgressState state, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (string.Equals(Path.GetFullPath(sourceFile), zipPath, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        var buffer = new byte[TransferBufferSize];
        var entry = archive.CreateEntry(NormalizeZipName(relativePath), CompressionLevel.Optimal);
        state.Report(relativePath, force: true);

        using var source = new FileStream(sourceFile, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, TransferBufferSize, FileOptions.SequentialScan);
        using var destination = entry.Open();

        while (true)
        {
            token.ThrowIfCancellationRequested();
            var read = source.Read(buffer, 0, buffer.Length);
            if (read == 0)
            {
                break;
            }

            destination.Write(buffer, 0, read);
            state.AddCompletedBytes(read, relativePath);
        }

        state.CompleteItem(relativePath);
    }

    private static FileSystemEntry CreateZipFileSystemEntry(
        string name,
        string archivePath,
        string entryPath,
        bool isDirectory,
        bool isParent,
        long? size,
        DateTime modified)
    {
        var virtualPath = archivePath + "|" + NormalizeZipEntryPath(entryPath);
        return new FileSystemEntry(
            name,
            virtualPath,
            isDirectory,
            isParent,
            size,
            modified,
            isDirectory ? FileAttributes.Directory : FileAttributes.Archive,
            isArchiveEntry: true,
            archivePath: archivePath,
            archiveEntryPath: NormalizeZipEntryPath(entryPath));
    }

    private static int CountArchiveSelectionItems(IReadOnlyList<FileSystemEntry> entries)
    {
        var count = 0;
        foreach (var group in entries.GroupBy(entry => entry.ArchivePath, StringComparer.OrdinalIgnoreCase))
        {
            if (!IsZipFile(group.Key))
            {
                using var compressedArchive = ArchiveFactory.OpenArchive(group.Key, new ReaderOptions());
                foreach (var entry in group)
                {
                    count += entry.IsDirectory
                        ? Math.Max(1, MatchingCompressedEntries(compressedArchive, entry).Count())
                        : 1;
                }
                continue;
            }

            using var archive = OpenZipRead(group.Key);
            foreach (var entry in group)
            {
                count += entry.IsDirectory
                    ? Math.Max(1, MatchingZipEntries(archive, entry).Count())
                    : 1;
            }
        }

        return count;
    }

    private static long CountArchiveSelectionBytes(IReadOnlyList<FileSystemEntry> entries)
    {
        var bytes = 0L;
        foreach (var group in entries.GroupBy(entry => entry.ArchivePath, StringComparer.OrdinalIgnoreCase))
        {
            if (!IsZipFile(group.Key))
            {
                using var compressedArchive = ArchiveFactory.OpenArchive(group.Key, new ReaderOptions());
                foreach (var entry in group)
                {
                    bytes += MatchingCompressedEntries(compressedArchive, entry)
                        .Where(item => !item.IsDirectory)
                        .Sum(item => item.Size);
                }
                continue;
            }

            using var archive = OpenZipRead(group.Key);
            foreach (var entry in group)
            {
                if (entry.IsDirectory)
                {
                    bytes += MatchingZipEntries(archive, entry)
                        .Where(zipEntry => !IsZipDirectoryEntry(zipEntry))
                        .Sum(zipEntry => zipEntry.Length);
                }
                else if (FindZipEntry(archive, entry.ArchiveEntryPath) is { } zipEntry)
                {
                    bytes += zipEntry.Length;
                }
            }
        }

        return bytes;
    }

    private static IEnumerable<IArchiveEntry> MatchingCompressedEntries(IArchive archive, FileSystemEntry entry)
    {
        var selectionPath = NormalizeZipEntryPath(entry.ArchiveEntryPath);
        var prefix = selectionPath.Length == 0 ? string.Empty : selectionPath + "/";
        return archive.Entries.Where(item =>
        {
            var fullName = NormalizeZipEntryPath(item.Key ?? string.Empty);
            return string.Equals(fullName, selectionPath, StringComparison.OrdinalIgnoreCase) ||
                prefix.Length > 0 && fullName.StartsWith(prefix, StringComparison.OrdinalIgnoreCase);
        });
    }

    private static void ExtractCompressedArchiveEntries(
        string archivePath,
        IReadOnlyList<FileSystemEntry> selections,
        string targetDirectory,
        TransferProgressState state,
        CancellationToken token)
    {
        using var archive = ArchiveFactory.OpenArchive(archivePath, new ReaderOptions());
        foreach (var selection in selections)
        {
            token.ThrowIfCancellationRequested();
            var destinationRoot = selection.IsDirectory ? Path.Combine(targetDirectory, selection.Name) : targetDirectory;
            if (selection.IsDirectory)
            {
                PrivilegedFileOperations.CreateDirectory(destinationRoot);
                state.CompleteItem(selection.Name);
            }

            foreach (var entry in MatchingCompressedEntries(archive, selection))
            {
                token.ThrowIfCancellationRequested();
                var key = NormalizeZipEntryPath(entry.Key ?? string.Empty);
                var relativePath = selection.IsDirectory ? RelativeZipPath(selection.ArchiveEntryPath, key) : selection.Name;
                if (string.IsNullOrWhiteSpace(relativePath)) continue;
                var destinationPath = GetSafeExtractPath(destinationRoot, relativePath);
                if (entry.IsDirectory)
                {
                    PrivilegedFileOperations.CreateDirectory(destinationPath);
                    state.CompleteItem(relativePath);
                    continue;
                }

                ExtractStreamToPath(entry.OpenEntryStream, key, destinationPath, state, token);
            }
        }
    }

    private static void ExtractArchiveDirectory(ZipArchive archive, FileSystemEntry entry, string targetDirectory, TransferProgressState state, CancellationToken token)
    {
        var destinationRoot = Path.Combine(targetDirectory, entry.Name);
        PrivilegedFileOperations.CreateDirectory(destinationRoot);
        state.CompleteItem(entry.Name);

        foreach (var zipEntry in MatchingZipEntries(archive, entry))
        {
            token.ThrowIfCancellationRequested();
            var relativePath = RelativeZipPath(entry.ArchiveEntryPath, zipEntry.FullName);
            if (string.IsNullOrWhiteSpace(relativePath))
            {
                continue;
            }

            var destinationPath = GetSafeExtractPath(destinationRoot, relativePath);
            if (IsZipDirectoryEntry(zipEntry))
            {
                PrivilegedFileOperations.CreateDirectory(destinationPath);
                state.CompleteItem(relativePath);
            }
            else
            {
                ExtractZipArchiveEntryToPath(zipEntry, destinationPath, state, token);
            }
        }
    }

    private static void ExtractArchiveFile(ZipArchive archive, FileSystemEntry entry, string targetDirectory, TransferProgressState state, CancellationToken token)
    {
        var zipEntry = FindZipEntry(archive, entry.ArchiveEntryPath);
        if (zipEntry is null)
        {
            return;
        }

        var destinationPath = GetSafeExtractPath(targetDirectory, entry.Name);
        ExtractZipArchiveEntryToPath(zipEntry, destinationPath, state, token);
    }

    private static void ExtractZipArchiveEntryToPath(ZipArchiveEntry entry, string destinationPath, TransferProgressState state, CancellationToken token)
        => ExtractStreamToPath(entry.Open, entry.FullName, destinationPath, state, token);

    private static void ExtractStreamToPath(Func<Stream> open, string entryName, string destinationPath, TransferProgressState state, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        PrivilegedFileOperations.CreateDirectory(Path.GetDirectoryName(destinationPath)!);
        state.Report(entryName, force: true);

        var buffer = new byte[TransferBufferSize];
        long localBytes = 0;
        PrivilegedFileOperations.WriteFile(destinationPath, output =>
        {
            using var source = open();
            using var destination = new FileStream(output, FileMode.Create, FileAccess.Write, FileShare.None, TransferBufferSize, FileOptions.SequentialScan);
            while (true)
            {
                token.ThrowIfCancellationRequested();
                var read = source.Read(buffer, 0, buffer.Length);
                if (read == 0) break;
                destination.Write(buffer, 0, read);
                localBytes += read;
                state.AddCompletedBytes(read, entryName);
            }
        }, () => state.RemoveCompletedBytes(localBytes));
        state.CompleteItem(entryName);
    }

    private static ZipArchiveEntry? FindZipEntry(ZipArchive archive, string entryPath)
    {
        var normalizedPath = NormalizeZipEntryPath(entryPath);
        return archive.Entries.FirstOrDefault(entry =>
            !IsZipDirectoryEntry(entry) &&
            string.Equals(NormalizeZipEntryPath(entry.FullName), normalizedPath, StringComparison.OrdinalIgnoreCase));
    }

    private static IEnumerable<ZipArchiveEntry> MatchingZipEntries(ZipArchive archive, FileSystemEntry entry)
    {
        var selectionPath = NormalizeZipEntryPath(entry.ArchiveEntryPath);
        var prefix = selectionPath.Length == 0 ? string.Empty : selectionPath + "/";
        return archive.Entries.Where(zipEntry =>
        {
            var fullName = NormalizeZipEntryPath(zipEntry.FullName);
            return string.Equals(fullName, selectionPath, StringComparison.OrdinalIgnoreCase) ||
                (prefix.Length > 0 && fullName.StartsWith(prefix, StringComparison.OrdinalIgnoreCase));
        });
    }

    private static string RelativeZipPath(string parentPath, string childPath)
    {
        var parent = NormalizeZipEntryPath(parentPath);
        var child = NormalizeZipEntryPath(childPath);
        if (parent.Length == 0)
        {
            return child;
        }

        var prefix = parent + "/";
        return child.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
            ? child[prefix.Length..]
            : string.Empty;
    }

    private static bool IsZipDirectoryEntry(ZipArchiveEntry entry)
    {
        var name = NormalizeZipName(entry.FullName);
        return name.EndsWith("/", StringComparison.Ordinal);
    }

    private static void DeletePermanently(IReadOnlyList<FileSystemEntry> entries, IProgress<OperationProgress> progress, CancellationToken token)
    {
        progress.Report(new OperationProgress(0, 0, "Подсчет элементов для удаления..."));
        var total = Math.Max(1, entries.Sum(entry => CountDeleteEntries(entry.FullPath, entry.IsDirectory, token)));
        var state = new ItemProgressState(progress, total);
        state.Report("Удаление...", force: true);

        foreach (var entry in entries)
        {
            token.ThrowIfCancellationRequested();
            if (entry.IsDirectory)
            {
                DeleteDirectoryPermanently(entry.FullPath, state, token);
            }
            else
            {
                DeleteFilePermanently(entry.FullPath, state, token);
            }
        }
    }

    private static void MoveToRecycleBin(IReadOnlyList<FileSystemEntry> entries, IProgress<OperationProgress> progress, CancellationToken token)
    {
        var total = Math.Max(1, entries.Count);
        var current = 0;

        foreach (var entry in entries)
        {
            token.ThrowIfCancellationRequested();
            progress.Report(new OperationProgress(0, 0, "В корзину: " + entry.FullPath));
            PrivilegedFileOperations.Recycle(entry.FullPath, entry.IsDirectory);

            current++;
            progress.Report(new OperationProgress(current, total, entry.Name));
        }
    }

    private static int CountDeleteEntries(string path, bool isDirectory, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var attributes = PrivilegedFileOperations.GetAttributesIfPresent(path);
        if (attributes is null) return 0;
        if (!isDirectory || (attributes.Value & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != FileAttributes.Directory) return 1;

        var count = 1;
        foreach (var file in PrivilegedFileOperations.GetFiles(path))
        {
            token.ThrowIfCancellationRequested();
            count++;
        }

        foreach (var directory in PrivilegedFileOperations.GetDirectories(path))
        {
            count += CountDeleteEntries(directory, isDirectory: true, token);
        }

        return count;
    }

    private static void DeleteDirectoryPermanently(string directory, ItemProgressState state, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var attributes = PrivilegedFileOperations.GetAttributesIfPresent(directory);
        if (attributes is null)
        {
            state.Complete(directory);
            return;
        }

        if ((attributes.Value & FileAttributes.ReparsePoint) == 0)
        {
            foreach (var file in PrivilegedFileOperations.GetFiles(directory))
            {
                DeleteFilePermanently(file, state, token);
            }

            foreach (var childDirectory in PrivilegedFileOperations.GetDirectories(directory))
            {
                DeleteDirectoryPermanently(childDirectory, state, token);
            }
        }

        token.ThrowIfCancellationRequested();
        TrySetNormalAttributes(directory);
        PrivilegedFileOperations.DeleteDirectory(directory, recursive: false);
        state.Complete(directory);
    }

    private static void DeleteFilePermanently(string file, ItemProgressState state, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        TrySetNormalAttributes(file);
        PrivilegedFileOperations.DeleteFile(file);

        state.Complete(file);
    }

    private static void TrySetNormalAttributes(string path)
    {
        try
        {
            File.SetAttributes(path, FileAttributes.Normal);
        }
        catch
        {
            // Deletion will report the real error if attributes cannot be changed.
        }
    }

    private static string GetSafeExtractPath(string destinationRoot, string entryName)
    {
        var rootFullPath = Path.GetFullPath(destinationRoot);
        var destinationPath = Path.GetFullPath(Path.Combine(rootFullPath, entryName));
        var rootWithSeparator = rootFullPath.EndsWith(Path.DirectorySeparatorChar)
            ? rootFullPath
            : rootFullPath + Path.DirectorySeparatorChar;

        if (!destinationPath.StartsWith(rootWithSeparator, StringComparison.OrdinalIgnoreCase) &&
            !string.Equals(destinationPath, rootFullPath, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidDataException("ZIP содержит путь вне папки распаковки.");
        }

        return destinationPath;
    }

    private static int CountEntries(IEnumerable<FileSystemEntry> entries)
    {
        return entries.Sum(entry => entry.IsDirectory ? CountDirectoryEntries(entry.FullPath) : 1);
    }

    private static long CountBytes(IEnumerable<FileSystemEntry> entries)
    {
        long total = 0;
        foreach (var entry in entries)
        {
            total += entry.IsDirectory ? CountDirectoryBytes(entry.FullPath) : GetFileLength(entry.FullPath);
        }

        return total;
    }

    private static int CountDirectoryEntries(string directory)
    {
        var count = 1;

        foreach (var file in SafeFiles(directory))
        {
            count++;
        }

        foreach (var childDirectory in SafeDirectories(directory))
        {
            count += CountDirectoryEntries(childDirectory);
        }

        return count;
    }

    private static long CountDirectoryBytes(string directory)
    {
        long bytes = 0;

        foreach (var file in SafeFiles(directory))
        {
            bytes += GetFileLength(file);
        }

        foreach (var childDirectory in SafeDirectories(directory))
        {
            bytes += CountDirectoryBytes(childDirectory);
        }

        return bytes;
    }

    private static long GetFileLength(string file)
    {
        try
        {
            return PrivilegedFileOperations.GetFileLength(file);
        }
        catch (Exception exception) when (exception is FileNotFoundException or DirectoryNotFoundException)
        {
            return 0;
        }
    }

    private static int CountZipEntries(IEnumerable<string> zipPaths)
    {
        var count = 0;
        foreach (var zipPath in zipPaths)
        {
            if (!IsZipFile(zipPath))
            {
                using var compressedArchive = ArchiveFactory.OpenArchive(zipPath, new ReaderOptions());
                count += Math.Max(1, compressedArchive.Entries.Count());
                continue;
            }
            using var archive = OpenZipRead(zipPath);
            count += Math.Max(1, archive.Entries.Count);
        }

        return count;
    }

    private static ZipArchive OpenZipRead(string zipPath)
    {
        var encoding = DetectZipEntryNameEncoding(zipPath);
        var stream = new FileStream(zipPath, FileMode.Open, FileAccess.Read, FileShare.Read);
        try
        {
            return new ZipArchive(stream, ZipArchiveMode.Read, false, encoding);
        }
        catch
        {
            stream.Dispose();
            throw;
        }
    }

    private static ZipArchive OpenZipUpdate(string zipPath)
    {
        var encoding = DetectZipEntryNameEncoding(zipPath);
        var stream = new FileStream(zipPath, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        try
        {
            return new ZipArchive(stream, ZipArchiveMode.Update, false, encoding);
        }
        catch
        {
            stream.Dispose();
            throw;
        }
    }

    private static void EditZipSafely(string zipPath, Action<ZipArchive> edit)
    {
        var fullPath = Path.GetFullPath(zipPath);
        using var staging = new PrivilegedFileOperations.StagingFile(fullPath);
        PrivilegedFileOperations.CopyFile(() => File.Copy(fullPath, staging.Path), fullPath, staging.Path, _ => { }, () => { });
        using (var archive = OpenZipUpdate(staging.Path))
        {
            edit(archive);
        }
        PrivilegedFileOperations.PublishFile(staging.Path, fullPath);
    }

    private static void DeleteZipPath(ZipArchive archive, string entryPath)
    {
        var normalized = NormalizeZipEntryPath(entryPath);
        var prefix = normalized + "/";
        foreach (var item in archive.Entries.Where(item =>
        {
            var path = NormalizeZipEntryPath(item.FullName);
            return string.Equals(path, normalized, StringComparison.OrdinalIgnoreCase) || path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase);
        }).ToList())
        {
            item.Delete();
        }
    }

    private static Encoding DetectZipEntryNameEncoding(string zipPath)
    {
        var bestEncoding = Encoding.UTF8;
        var bestScore = int.MinValue;

        foreach (var encoding in ZipNameEncodings)
        {
            try
            {
                using var stream = new FileStream(zipPath, FileMode.Open, FileAccess.Read, FileShare.Read);
                using var archive = new ZipArchive(stream, ZipArchiveMode.Read, false, encoding);
                var score = ScoreZipEntryNames(archive.Entries.Select(entry => entry.FullName));
                if (score > bestScore)
                {
                    bestScore = score;
                    bestEncoding = encoding;
                }
            }
            catch
            {
                // Try the next legacy encoding candidate.
            }
        }

        return bestEncoding;
    }

    private static int ScoreZipEntryNames(IEnumerable<string> names)
    {
        var score = 0;
        foreach (var name in names)
        {
            if (string.IsNullOrWhiteSpace(name))
            {
                score -= 100;
                continue;
            }

            foreach (var ch in name)
            {
                if (ch == '\uFFFD')
                {
                    score -= 100;
                }
                else if (IsCommonCyrillic(ch))
                {
                    score += 10;
                }
                else if (IsRareCyrillicMojibake(ch) || IsBoxDrawing(ch))
                {
                    score -= 20;
                }
                else if (char.IsControl(ch))
                {
                    score -= 50;
                }
                else if (ch is '<' or '>' or ':' or '"' or '|' or '?' or '*')
                {
                    score -= 15;
                }
                else if (ch is '«' or '»' or '¤' or '¦' or '¬' or '°' or '±')
                {
                    score -= 6;
                }
                else if (ch < 128)
                {
                    score += 1;
                }
            }
        }

        return score;
    }

    private static bool IsCommonCyrillic(char ch)
    {
        return ch is >= 'А' and <= 'я' or 'Ё' or 'ё';
    }

    private static bool IsRareCyrillicMojibake(char ch)
    {
        return "ЉЊЃѓЄєЅѕІіЇїЈјЌќЎўЏџҐґ".Contains(ch);
    }

    private static bool IsBoxDrawing(char ch)
    {
        return ch is >= '\u2500' and <= '\u257F';
    }

    private static IEnumerable<string> SafeFiles(string directory)
    {
        try
        {
            return PrivilegedFileOperations.GetFiles(directory);
        }
        catch (DirectoryNotFoundException)
        {
            return Array.Empty<string>();
        }
    }

    private static IEnumerable<string> SafeDirectories(string directory)
    {
        try
        {
            return PrivilegedFileOperations.GetDirectories(directory);
        }
        catch (DirectoryNotFoundException)
        {
            return Array.Empty<string>();
        }
    }

    private static string NormalizeZipName(string path)
    {
        return path.Replace(Path.DirectorySeparatorChar, '/').Replace(Path.AltDirectorySeparatorChar, '/');
    }

    private static string NormalizeZipEntryPath(string path)
    {
        var clean = NormalizeZipName(path).Trim();
        if (clean.Length == 0)
        {
            return string.Empty;
        }

        var parts = new List<string>();
        foreach (var part in clean.Split('/', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (part == ".")
            {
                continue;
            }

            if (part == "..")
            {
                if (parts.Count > 0)
                {
                    parts.RemoveAt(parts.Count - 1);
                }

                continue;
            }

            parts.Add(part);
        }

        return string.Join('/', parts);
    }

    private static int ReadBlock(Stream stream, byte[] buffer, CancellationToken token)
    {
        var offset = 0;
        while (offset < buffer.Length)
        {
            token.ThrowIfCancellationRequested();
            var read = stream.Read(buffer, offset, buffer.Length - offset);
            if (read == 0)
            {
                break;
            }

            offset += read;
        }

        return offset;
    }

    private static string FormatBytes(long value)
    {
        string[] units = ["Б", "КБ", "МБ", "ГБ", "ТБ"];
        var size = (double)value;
        var unit = 0;
        while (size >= 1024 && unit < units.Length - 1)
        {
            size /= 1024;
            unit++;
        }

        return unit == 0 ? $"{value:N0} {units[unit]}" : $"{size:N1} {units[unit]}";
    }

    private static bool IsSamePath(string first, string second)
    {
        return string.Equals(NormalizePathForCompare(first), NormalizePathForCompare(second), StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsSameOrChildPath(string candidatePath, string rootPath)
    {
        var candidate = EnsureTrailingSeparator(NormalizePathForCompare(candidatePath));
        var root = EnsureTrailingSeparator(NormalizePathForCompare(rootPath));
        return candidate.StartsWith(root, StringComparison.OrdinalIgnoreCase);
    }

    private static string NormalizePathForCompare(string path)
    {
        return Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
    }

    private static string EnsureTrailingSeparator(string path)
    {
        return path.EndsWith(Path.DirectorySeparatorChar)
            ? path
            : path + Path.DirectorySeparatorChar;
    }

    private sealed class ItemProgressState
    {
        private readonly IProgress<OperationProgress> _progress;
        private readonly int _total;
        private DateTime _lastReportUtc = DateTime.MinValue;
        private int _current;

        public ItemProgressState(IProgress<OperationProgress> progress, int total)
        {
            _progress = progress;
            _total = Math.Max(1, total);
        }

        public void Complete(string message)
        {
            _current = Math.Min(_total, _current + 1);
            Report(message, force: _current == _total);
        }

        public void Report(string message, bool force = false)
        {
            var now = DateTime.UtcNow;
            if (!force && (now - _lastReportUtc).TotalMilliseconds < 120)
            {
                return;
            }

            _lastReportUtc = now;
            _progress.Report(new OperationProgress(Math.Min(_current, _total), _total, message));
        }
    }

    private sealed class TransferProgressState
    {
        private const int ProgressScale = 10_000;
        private readonly IProgress<OperationProgress> _progress;
        private readonly int _itemsTotal;
        private readonly long _bytesTotal;
        private DateTime _lastReportUtc = DateTime.MinValue;
        private int _itemsDone;
        private long _bytesDone;

        public TransferProgressState(IProgress<OperationProgress> progress, int itemsTotal, long bytesTotal)
        {
            _progress = progress;
            _itemsTotal = Math.Max(1, itemsTotal);
            _bytesTotal = Math.Max(0, bytesTotal);
        }

        public void AddCompletedBytes(long bytes, string message, bool force = false)
        {
            if (bytes > 0)
            {
                _bytesDone = Math.Min(_bytesTotal, _bytesDone + bytes);
            }

            Report(message, force);
        }

        public void RemoveCompletedBytes(long bytes)
        {
            _bytesDone = Math.Max(0, _bytesDone - bytes);
        }

        public void CompleteItem(string message)
        {
            CompleteItems(1, message);
        }

        public void CompleteItems(int count, string message)
        {
            if (count > 0)
            {
                _itemsDone = Math.Min(_itemsTotal, _itemsDone + count);
            }

            Report(message, force: true);
        }

        public void Report(string message, bool force = false)
        {
            var now = DateTime.UtcNow;
            if (!force && (now - _lastReportUtc).TotalMilliseconds < 120)
            {
                return;
            }

            _lastReportUtc = now;
            if (_bytesTotal > 0)
            {
                var current = (int)Math.Clamp(_bytesDone * ProgressScale / _bytesTotal, 0, ProgressScale);
                _progress.Report(new OperationProgress(current, ProgressScale, message, _bytesDone, _bytesTotal));
                return;
            }

            _progress.Report(new OperationProgress(Math.Min(_itemsDone, _itemsTotal), _itemsTotal, message));
        }
    }

    private sealed class ZipListItem
    {
        public ZipListItem(string name, string entryPath, bool isDirectory)
        {
            Name = name;
            EntryPath = entryPath;
            IsDirectory = isDirectory;
        }

        public string Name { get; }
        public string EntryPath { get; }
        public bool IsDirectory { get; set; }
        public long? Size { get; set; }
        public DateTime Modified { get; set; }
    }
}
