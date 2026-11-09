using System.IO.Compression;
using System.Diagnostics;
using System.Net;
using System.Reflection;
using System.Text;
using System.Security.AccessControl;
using System.Security.Principal;
using System.ComponentModel;
using System.Runtime.InteropServices;

namespace AzertyCommander;

internal static class SelfTest
{
    public static bool Run()
    {
        var root = Path.Combine(Path.GetTempPath(), "AzertyCommanderSelfTest_" + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(root);
            if (!CheckPrivilegedFileOperations(root)) return false;
            var left = Path.Combine(root, "left");
            var right = Path.Combine(root, "right");
            Directory.CreateDirectory(left);
            Directory.CreateDirectory(right);
            File.WriteAllText(Path.Combine(left, "one.txt"), "hello");
            Directory.CreateDirectory(Path.Combine(left, "folder"));
            File.WriteAllText(Path.Combine(left, "folder", "two.txt"), "world");

            var entries = new[]
            {
                new FileSystemEntry("one.txt", Path.Combine(left, "one.txt"), false, false, 5, DateTime.Now, FileAttributes.Archive),
                new FileSystemEntry("folder", Path.Combine(left, "folder"), true, false, null, DateTime.Now, FileAttributes.Directory)
            };

            var progress = new RecordedProgress();
            FileOperations.CopyAsync(entries, right, progress, CancellationToken.None).GetAwaiter().GetResult();
            if (!File.Exists(Path.Combine(right, "one.txt")) || !File.Exists(Path.Combine(right, "folder", "two.txt")))
            {
                Console.Error.WriteLine("Copy check failed.");
                return false;
            }

            if (!progress.Items.Any(item => item.BytesTotal >= 10 && item.BytesDone > 0))
            {
                Console.Error.WriteLine("Copy byte progress check failed.");
                return false;
            }

            var hash = FileHashService.ComputeAsync(Path.Combine(left, "one.txt"), null, CancellationToken.None).GetAwaiter().GetResult();
            if (hash.Crc32 != "3610A686" ||
                hash.Md5 != "5D41402ABC4B2A76B9719D911017C592" ||
                hash.Sha256 != "2CF24DBA5FB0A30E26E83B2AC5B9E29E1B161E5C1FA7425E73043362938B9824")
            {
                Console.Error.WriteLine("Hash calculation check failed.");
                return false;
            }

            File.WriteAllText(Path.Combine(right, "one.txt"), "target");
            var conflicts = FileOperations.FindConflictsAsync([entries[0]], right, null, CancellationToken.None).GetAwaiter().GetResult();
            if (conflicts.Count != 1)
            {
                Console.Error.WriteLine("Conflict scan check failed.");
                return false;
            }
            FileOperations.CopyAsync([entries[0]], right, progress, CancellationToken.None,
                new FileConflictPlan([(conflicts[0].DestinationPath, FileConflictAction.Skip)])).GetAwaiter().GetResult();
            if (File.ReadAllText(Path.Combine(right, "one.txt")) != "target")
            {
                Console.Error.WriteLine("Conflict skip check failed.");
                return false;
            }
            FileOperations.CopyAsync([entries[0]], right, progress, CancellationToken.None,
                new FileConflictPlan([(conflicts[0].DestinationPath, FileConflictAction.KeepBoth)])).GetAwaiter().GetResult();
            if (!File.Exists(Path.Combine(right, "one - копия.txt")))
            {
                Console.Error.WriteLine("Conflict keep-both check failed.");
                return false;
            }
            File.WriteAllText(Path.Combine(right, "one.txt"), "hello");

            var sameCompare = FileOperations.CompareFilesByBytesAsync(
                Path.Combine(left, "one.txt"),
                Path.Combine(right, "one.txt"),
                progress,
                CancellationToken.None).GetAwaiter().GetResult();
            if (!sameCompare.AreEqual)
            {
                Console.Error.WriteLine("Byte compare equal check failed.");
                return false;
            }

            var differentSameSize = Path.Combine(right, "different.txt");
            File.WriteAllText(differentSameSize, "jello");
            var contentCompare = FileOperations.CompareFilesByBytesAsync(
                Path.Combine(left, "one.txt"),
                differentSameSize,
                progress,
                CancellationToken.None).GetAwaiter().GetResult();
            if (contentCompare.AreEqual || contentCompare.FirstDifferenceOffset != 0)
            {
                Console.Error.WriteLine("Byte compare content difference check failed.");
                return false;
            }

            var differentSize = Path.Combine(right, "different-size.txt");
            File.WriteAllText(differentSize, "hello!");
            var sizeCompare = FileOperations.CompareFilesByBytesAsync(
                Path.Combine(left, "one.txt"),
                differentSize,
                progress,
                CancellationToken.None).GetAwaiter().GetResult();
            if (sizeCompare.AreEqual || sizeCompare.FirstDifferenceOffset is not null)
            {
                Console.Error.WriteLine("Byte compare size difference check failed.");
                return false;
            }

            FileOperations.CopyAsync(new[] { entries[0] }, left, progress, CancellationToken.None).GetAwaiter().GetResult();
            try
            {
                FileOperations.CopyAsync(new[] { entries[1] }, Path.Combine(left, "folder"), progress, CancellationToken.None).GetAwaiter().GetResult();
                Console.Error.WriteLine("Nested directory guard check failed.");
                return false;
            }
            catch (InvalidOperationException)
            {
                // Expected: a folder cannot be copied into itself.
            }

            var renameRoot = Path.Combine(root, "rename");
            Directory.CreateDirectory(renameRoot);
            var alphaPath = Path.Combine(renameRoot, "alpha.txt");
            var betaPath = Path.Combine(renameRoot, "beta.txt");
            File.WriteAllText(alphaPath, "a");
            File.WriteAllText(betaPath, "b");
            var renameEntries = new[]
            {
                CreateEntry(alphaPath),
                CreateEntry(betaPath)
            };
            var renameOptions = new BatchRenameOptions("[N]_[C]", "a", "x", "pre-", "", BatchRenameCaseMode.Unchanged, 1, 2);
            var renamePlans = BatchRenameEngine.BuildPlans(renameEntries, renameOptions);
            if (renamePlans.Any(plan => !plan.IsValid) || renamePlans.Count(plan => plan.HasChange) != 2)
            {
                Console.Error.WriteLine("Batch rename preview check failed.");
                return false;
            }

            BatchRenameEngine.ApplyAsync(renamePlans, progress, CancellationToken.None).GetAwaiter().GetResult();
            if (!File.Exists(Path.Combine(renameRoot, "pre-xlphx_01.txt")) ||
                !File.Exists(Path.Combine(renameRoot, "pre-betx_02.txt")))
            {
                Console.Error.WriteLine("Batch rename apply check failed.");
                return false;
            }

            var renameHistory = BatchRenameStore.LoadHistory();
            if (renameHistory is null || renameHistory.Entries.Count != 2)
            {
                Console.Error.WriteLine("Batch rename history check failed.");
                return false;
            }
            BatchRenameEngine.UndoAsync(renameHistory.Entries, progress, CancellationToken.None).GetAwaiter().GetResult();
            if (!File.Exists(alphaPath) || !File.Exists(betaPath))
            {
                Console.Error.WriteLine("Batch rename undo check failed.");
                return false;
            }
            BatchRenameStore.ClearHistory();

            var regexPlans = BatchRenameEngine.BuildPlans(renameEntries, new BatchRenameOptions(
                "[N]", "^(a|b)", "item-", "", "", BatchRenameCaseMode.Unchanged, 1, 2, UseRegex: true));
            if (regexPlans.Any(plan => !plan.NewName.StartsWith("item-", StringComparison.Ordinal)))
            {
                Console.Error.WriteLine("Batch rename regular expression check failed.");
                return false;
            }

            var duplicatePlans = BatchRenameEngine.BuildPlans(renameEntries, renameOptions with
            {
                NameMask = "same",
                SearchText = string.Empty,
                Prefix = string.Empty
            });
            if (duplicatePlans.All(plan => plan.IsValid))
            {
                Console.Error.WriteLine("Batch rename duplicate guard check failed.");
                return false;
            }

            var compareLeft = Path.Combine(root, "compare-left");
            var compareRight = Path.Combine(root, "compare-right");
            Directory.CreateDirectory(Path.Combine(compareLeft, "nested"));
            Directory.CreateDirectory(compareRight);
            File.WriteAllText(Path.Combine(compareLeft, "common.txt"), "left");
            File.WriteAllText(Path.Combine(compareRight, "common.txt"), "right");
            File.WriteAllText(Path.Combine(compareLeft, "only-left.txt"), "left only");
            File.WriteAllText(Path.Combine(compareRight, "only-right.txt"), "right only");
            File.WriteAllText(Path.Combine(compareLeft, "nested", "child.txt"), "nested");
            var comparison = DirectoryComparisonService.CompareAsync(
                compareLeft,
                compareRight,
                compareContents: true,
                progress,
                CancellationToken.None).GetAwaiter().GetResult();
            if (!comparison.Any(item => item.RelativePath == "common.txt" && item.Kind == DirectoryComparisonKind.Different) ||
                !comparison.Any(item => item.RelativePath == "only-left.txt" && item.Kind == DirectoryComparisonKind.OnlyLeft) ||
                !comparison.Any(item => item.RelativePath == "only-right.txt" && item.Kind == DirectoryComparisonKind.OnlyRight))
            {
                Console.Error.WriteLine("Directory comparison check failed.");
                return false;
            }

            var syncItems = comparison
                .Where(item => item.Kind is DirectoryComparisonKind.OnlyLeft or DirectoryComparisonKind.Different)
                .ToList();
            DirectoryComparisonService.CopyAsync(
                new DirectorySyncRequest(compareLeft, compareRight, DirectorySyncDirection.LeftToRight, syncItems),
                progress,
                CancellationToken.None).GetAwaiter().GetResult();
            if (File.ReadAllText(Path.Combine(compareRight, "common.txt")) != "left" ||
                !File.Exists(Path.Combine(compareRight, "only-left.txt")) ||
                !File.Exists(Path.Combine(compareRight, "nested", "child.txt")))
            {
                Console.Error.WriteLine("Directory synchronization check failed.");
                return false;
            }

            DirectoryComparisonService.CopyAsync(
                new DirectorySyncRequest(compareLeft, compareRight, DirectorySyncDirection.LeftToRight, comparison, Mirror: true),
                progress,
                CancellationToken.None).GetAwaiter().GetResult();
            if (File.Exists(Path.Combine(compareRight, "only-right.txt")))
            {
                Console.Error.WriteLine("Directory mirror check failed.");
                return false;
            }

            using (var operationQueue = new OperationQueueManager())
            {
                var queued = operationQueue.Enqueue(
                    "Self-test",
                    "Queue",
                    (queueProgress, token) => Task.Run(() => queueProgress.Report(new OperationProgress(1, 1, "OK", 4, 4)), token));
                operationQueue.WaitForIdleAsync().GetAwaiter().GetResult();
                if (queued.Status != QueuedOperationStatus.Completed || queued.ProgressText != "100%")
                {
                    Console.Error.WriteLine("Operation queue check failed.");
                    return false;
                }

                var failed = operationQueue.Enqueue("Retry", "Queue", (_, _) => Task.FromException(new IOException("planned")));
                operationQueue.WaitForIdleAsync().GetAwaiter().GetResult();
                if (failed.Status != QueuedOperationStatus.Failed)
                {
                    Console.Error.WriteLine("Operation queue failure check failed.");
                    return false;
                }
            }

            var zipPath = Path.Combine(root, "packed.zip");
            var zipProgress = new RecordedProgress();
            FileOperations.CreateZipAsync(entries, zipPath, zipProgress, CancellationToken.None).GetAwaiter().GetResult();
            if (!File.Exists(zipPath))
            {
                Console.Error.WriteLine("ZIP create check failed.");
                return false;
            }

            if (!zipProgress.Items.Any(item => item.BytesDone > 0 && item.BytesTotal >= 10))
            {
                Console.Error.WriteLine("ZIP byte progress check failed.");
                return false;
            }

            using (var archive = ZipFile.OpenRead(zipPath))
            {
                if (archive.GetEntry("one.txt") is null || archive.GetEntry("folder/two.txt") is null)
                {
                    Console.Error.WriteLine("ZIP content check failed.");
                    return false;
                }
            }

            var extract = Path.Combine(root, "extract");
            FileOperations.ExtractZipAsync(new[] { zipPath }, extract, progress, CancellationToken.None).GetAwaiter().GetResult();
            if (!File.Exists(Path.Combine(extract, "one.txt")) || !File.Exists(Path.Combine(extract, "folder", "two.txt")))
            {
                Console.Error.WriteLine("ZIP extract check failed.");
                return false;
            }

            var archiveRootEntries = FileOperations.ListZipEntries(zipPath, string.Empty);
            var archiveFolderEntry = archiveRootEntries.FirstOrDefault(entry => entry.Name == "folder" && entry.IsDirectory);
            if (archiveFolderEntry is null || archiveRootEntries.All(entry => entry.Name != "one.txt") ||
                archiveRootEntries.FirstOrDefault() is not { IsParent: true })
            {
                Console.Error.WriteLine("ZIP virtual list check failed.");
                return false;
            }

            var archiveFolderEntries = FileOperations.ListZipEntries(zipPath, "folder");
            if (archiveFolderEntries.All(entry => entry.Name != "two.txt") ||
                archiveFolderEntries.All(entry => entry.IsParent))
            {
                Console.Error.WriteLine("ZIP virtual nested list check failed.");
                return false;
            }

            var addToZipPath = Path.Combine(root, "added.txt");
            File.WriteAllText(addToZipPath, "added");
            FileOperations.AddEntriesToZipAsync(zipPath, "folder", [CreateEntry(addToZipPath)], progress, CancellationToken.None).GetAwaiter().GetResult();
            var addedEntry = FileOperations.ListArchiveEntries(zipPath, "folder").FirstOrDefault(entry => entry.Name == "added.txt");
            if (addedEntry is null)
            {
                Console.Error.WriteLine("ZIP add check failed.");
                return false;
            }
            FileOperations.RenameZipEntryAsync(addedEntry, "renamed.txt", progress, CancellationToken.None).GetAwaiter().GetResult();
            var renamedEntry = FileOperations.ListArchiveEntries(zipPath, "folder").FirstOrDefault(entry => entry.Name == "renamed.txt");
            if (renamedEntry is null)
            {
                Console.Error.WriteLine("ZIP rename check failed.");
                return false;
            }
            FileOperations.DeleteZipEntriesAsync([renamedEntry], progress, CancellationToken.None).GetAwaiter().GetResult();
            if (FileOperations.ListArchiveEntries(zipPath, "folder").Any(entry => entry.Name == "renamed.txt"))
            {
                Console.Error.WriteLine("ZIP delete check failed.");
                return false;
            }

            var archiveCopy = Path.Combine(root, "archive-copy");
            var archiveProgress = new RecordedProgress();
            FileOperations.ExtractArchiveEntriesAsync(new[] { archiveFolderEntry }, archiveCopy, archiveProgress, CancellationToken.None).GetAwaiter().GetResult();
            if (!File.Exists(Path.Combine(archiveCopy, "folder", "two.txt")) ||
                !archiveProgress.Items.Any(item => item.BytesTotal >= 5 && item.BytesDone > 0))
            {
                Console.Error.WriteLine("ZIP virtual copy extract check failed.");
                return false;
            }

            var legacyZip = Path.Combine(root, "legacy-cp866.zip");
            var legacyName = "Кулер июль 26_2К.mp4";
            CreateSingleEntryZip(legacyZip, legacyName, Encoding.GetEncoding(866));
            var legacyExtract = Path.Combine(root, "legacy-extract");
            FileOperations.ExtractZipAsync(new[] { legacyZip }, legacyExtract, progress, CancellationToken.None).GetAwaiter().GetResult();
            if (!File.Exists(Path.Combine(legacyExtract, legacyName)))
            {
                Console.Error.WriteLine("Legacy ZIP name encoding check failed.");
                return false;
            }

            var deleteRoot = Path.Combine(root, "delete-me");
            Directory.CreateDirectory(Path.Combine(deleteRoot, "child"));
            File.WriteAllText(Path.Combine(deleteRoot, "a.txt"), "a");
            File.WriteAllText(Path.Combine(deleteRoot, "child", "b.txt"), "bb");
            var deleteProgress = new RecordedProgress();
            FileOperations.DeleteAsync(
                new[]
                {
                    new FileSystemEntry(
                        "delete-me",
                        deleteRoot,
                        true,
                        false,
                        null,
                        Directory.GetLastWriteTime(deleteRoot),
                        FileAttributes.Directory)
                },
                permanent: true,
                deleteProgress,
                CancellationToken.None).GetAwaiter().GetResult();
            if (Directory.Exists(deleteRoot) ||
                !deleteProgress.Items.Any(item => item.Total >= 3 && item.Current > 0))
            {
                Console.Error.WriteLine("Permanent folder delete progress check failed.");
                return false;
            }

            if (!ShellContextMenu.CanCreateForPaths(new[] { Path.Combine(left, "one.txt") }))
            {
                Console.Error.WriteLine("Shell context menu check failed.");
                return false;
            }

            var ftpRoot = Path.Combine(root, "ftp-root");
            Directory.CreateDirectory(ftpRoot);
            File.WriteAllText(Path.Combine(ftpRoot, "remote.txt"), "remote");
            using (var ftpServer = new SimpleFtpServer(new SimpleFtpServerOptions
            {
                RootDirectory = ftpRoot,
                ListenAddress = IPAddress.Loopback,
                Port = 0,
                PassivePortStart = 0,
                PassivePortEnd = 0,
                AllowAnonymous = true,
                ReadOnly = false
            }))
            {
                ftpServer.Start();
                using var ftpClient = new FtpClientSession();
                ftpClient.ConnectAsync(new FtpConnectionOptions
                {
                    Host = "127.0.0.1",
                    Port = ftpServer.ActualPort
                }, CancellationToken.None).GetAwaiter().GetResult();

                var remoteList = ftpClient.ListAsync(CancellationToken.None).GetAwaiter().GetResult();
                if (!remoteList.Any(entry => entry.Name == "remote.txt"))
                {
                    Console.Error.WriteLine("FTP list check failed.");
                    return false;
                }

                var ftpDownload = Path.Combine(root, "ftp-download");
                Directory.CreateDirectory(ftpDownload);
                ftpClient.DownloadFileAsync("/remote.txt", Path.Combine(ftpDownload, "remote.txt"), null, CancellationToken.None).GetAwaiter().GetResult();
                if (File.ReadAllText(Path.Combine(ftpDownload, "remote.txt")) != "remote")
                {
                    Console.Error.WriteLine("FTP download check failed.");
                    return false;
                }

                var uploadSource = Path.Combine(root, "upload.txt");
                File.WriteAllText(uploadSource, "upload");
                ftpClient.UploadFileAsync(uploadSource, "/uploaded.txt", null, CancellationToken.None).GetAwaiter().GetResult();
                ftpClient.CreateDirectoryAsync("/made", CancellationToken.None).GetAwaiter().GetResult();
                ftpClient.RenameAsync("/uploaded.txt", "/renamed.txt", CancellationToken.None).GetAwaiter().GetResult();
                ftpClient.DeleteFileAsync("/renamed.txt", CancellationToken.None).GetAwaiter().GetResult();
                ftpClient.RemoveDirectoryAsync("/made", CancellationToken.None).GetAwaiter().GetResult();
                if (File.Exists(Path.Combine(ftpRoot, "renamed.txt")) || Directory.Exists(Path.Combine(ftpRoot, "made")))
                {
                    Console.Error.WriteLine("FTP write operations check failed.");
                    return false;
                }
            }

            using var form = new MainForm();
            if (!form.Text.StartsWith("AZERTY Commander ", StringComparison.Ordinal))
            {
                Console.Error.WriteLine("Main form check failed.");
                return false;
            }

            if (form.MainMenuStrip is not null && form.MainMenuStrip.Height < 32)
            {
                Console.Error.WriteLine("Main menu height check failed.");
                return false;
            }

            if (DescendantControls(form).OfType<StatusStrip>().Any())
            {
                Console.Error.WriteLine("Main status strip removal check failed.");
                return false;
            }

            if (!DescendantControls(form).OfType<Label>().Any(label => label.Text.EndsWith('>')))
            {
                Console.Error.WriteLine("Command path label check failed.");
                return false;
            }

            var defaultTheme = new AppThemeSettings();
            if (!string.Equals(defaultTheme.SelectedBackgroundColor, "#5AB9F0", StringComparison.OrdinalIgnoreCase) ||
                !string.Equals(defaultTheme.SelectedTextColor, "#000000", StringComparison.OrdinalIgnoreCase))
            {
                Console.Error.WriteLine("Selection color defaults check failed.");
                return false;
            }

            var toolbarTips = DescendantControls(form)
                .OfType<ToolStrip>()
                .SelectMany(toolStrip => toolStrip.Items.OfType<ToolStripButton>())
                .Select(button => button.ToolTipText)
                .ToHashSet(StringComparer.Ordinal);
            if (!toolbarTips.Contains("Добавить выделение (Num+)") || !toolbarTips.Contains("Убрать выделение (Num-)"))
            {
                Console.Error.WriteLine("Selection toolbar buttons check failed.");
                return false;
            }

            if (!ExecutableIconLooksBlue())
            {
                Console.Error.WriteLine("Executable icon color check failed.");
                return false;
            }

            form.ShowInTaskbar = false;
            form.StartPosition = FormStartPosition.Manual;
            form.Location = new Point(-32000, -32000);
            form.Show();
            Application.DoEvents();
            var mainFavoritesButton = DescendantControls(form).OfType<Button>().FirstOrDefault(button => button.Text == "*");
            if (mainFavoritesButton is null)
            {
                Console.Error.WriteLine("Main favorite directories button check failed.");
                return false;
            }

            mainFavoritesButton.PerformClick();
            Application.DoEvents();
            mainFavoritesButton.PerformClick();
            Application.DoEvents();

            using var settingsForm = new SettingsForm(new AppThemeSettings());
            if (settingsForm.Text != "Настройки")
            {
                Console.Error.WriteLine("Settings form check failed.");
                return false;
            }

            if (settingsForm.ClientSize.Height < 560 || settingsForm.ClientSize.Width < 620)
            {
                Console.Error.WriteLine("Settings form size check failed.");
                return false;
            }

            var settingsButtonTexts = DescendantControls(settingsForm)
                .OfType<Button>()
                .Select(button => button.Text)
                .ToHashSet(StringComparer.Ordinal);
            if (!settingsButtonTexts.Contains("Сбросить") || !settingsButtonTexts.Contains("Применить"))
            {
                Console.Error.WriteLine("Settings form button text check failed.");
                return false;
            }

            var ftpProfile = new FtpConnectionProfile
            {
                Name = "Self-test",
                Host = "127.0.0.1",
                Port = 2121,
                Anonymous = true,
                LocalDirectory = left,
                Group = "LAN",
                Protocol = RemoteConnectionProtocol.Sftp,
                ResumeTransfers = true,
                AutoReconnect = true,
                SpeedLimitKbps = 512
            };
            using var ftpConnections = new FtpConnectionManagerForm(new[] { ftpProfile }, new[] { "LAN" }, left);
            if (ftpConnections.Text != "Соединение с FTP-сервером" || ftpConnections.Profiles.Count != 1)
            {
                Console.Error.WriteLine("FTP connection manager check failed.");
                return false;
            }

            using var ftpEditor = new FtpConnectionEditorForm(ftpProfile, ftpConnections.Groups, left);
            if (ftpEditor.Text != "Настройка удалённого соединения")
            {
                Console.Error.WriteLine("FTP editor check failed.");
                return false;
            }

            using var ftpBrowser = new FtpClientForm(ftpProfile, () => left, () => { });
            if (!ftpBrowser.Text.StartsWith("FTP: ", StringComparison.Ordinal))
            {
                Console.Error.WriteLine("FTP browser form check failed.");
                return false;
            }

            using var searchForm = new SearchForm(left);
            if (searchForm.Text != "Поиск файлов" ||
                searchForm.ClientSize.Width < 980 ||
                searchForm.AutoScaleMode != AutoScaleMode.Dpi ||
                searchForm.MinimumSize.Height < 700)
            {
                Console.Error.WriteLine("Search form check failed.");
                return false;
            }

            using var batchRenameForm = new BatchRenameForm(new[] { entries[0] });
            if (batchRenameForm.Text != "Групповое переименование" || batchRenameForm.MinimumSize.Height < 600)
            {
                Console.Error.WriteLine("Batch rename form check failed.");
                return false;
            }

            using var directoryCompareForm = new DirectoryCompareForm(left, right);
            if (directoryCompareForm.Text != "Сравнение и синхронизация каталогов" || directoryCompareForm.MinimumSize.Width < 900)
            {
                Console.Error.WriteLine("Directory compare form check failed.");
                return false;
            }

            using var hashesForm = new HashesForm([Path.Combine(left, "one.txt")]);
            using var duplicateFinderForm = new DuplicateFinderForm(left);
            using var propertiesForm = new FilePropertiesForm(Path.Combine(left, "one.txt"));
            if (hashesForm.Text != "Контрольные суммы" || duplicateFinderForm.Text != "Поиск одинаковых файлов" || !propertiesForm.Text.StartsWith("Свойства:", StringComparison.Ordinal))
            {
                Console.Error.WriteLine("File tools forms check failed.");
                return false;
            }

            using var queueForForm = new OperationQueueManager();
            using var queueForm = new OperationQueueForm(queueForForm);
            if (queueForm.Text != "Очередь операций" || queueForm.MinimumSize.Width < 800)
            {
                Console.Error.WriteLine("Operation queue form check failed.");
                return false;
            }

            using var selectionMaskForm = new SelectionMaskForm(true);
            if (selectionMaskForm.Text != "Добавить выделение" || selectionMaskForm.SelectedPattern != "*.*")
            {
                Console.Error.WriteLine("Selection mask form check failed.");
                return false;
            }

            using var driveSelection = new DriveSelectionForm(new[] { Path.GetPathRoot(left) ?? left });
            if (driveSelection.Text != "Выбор дисков")
            {
                Console.Error.WriteLine("Drive selection form check failed.");
                return false;
            }

            using var host = new Form
            {
                ShowInTaskbar = false,
                StartPosition = FormStartPosition.Manual,
                Location = new Point(-32000, -32000),
                Size = new Size(800, 600)
            };
            using var panel = new FilePanel { Dock = DockStyle.Fill };
            var favoritesMenuRaised = false;
            panel.FavoritesMenuRequested += (_, args) =>
            {
                favoritesMenuRaised = args.ScreenLocation != Point.Empty;
            };
            host.Controls.Add(panel);
            host.Show();
            Application.DoEvents();
            if (!CheckPanelAutoRefresh(panel, root)) return false;

            using (var operationProgressForm = new OperationProgressForm(queueForForm))
            {
                var releaseOperation = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                var running = queueForForm.Enqueue("Проверка", "Тестовый файл", async (operationProgress, _) =>
                {
                    operationProgress.Report(new OperationProgress(1, 2, "Тестовый файл", 5, 10));
                    await releaseOperation.Task;
                });
                operationProgressForm.ShowFor(host, running);
                Application.DoEvents();
                var labels = DescendantControls(operationProgressForm).OfType<Label>().ToList();
                if (labels.All(label => !label.Text.Contains("50%", StringComparison.Ordinal)) ||
                    !DescendantControls(operationProgressForm).OfType<ProgressBar>().Any() ||
                    DescendantControls(operationProgressForm).OfType<DataGridView>().Any())
                {
                    Console.Error.WriteLine("Compact operation progress check failed.");
                    return false;
                }

                releaseOperation.SetResult();
                WaitWithMessagePump(queueForForm.WaitForIdleAsync());
                operationProgressForm.ClosePermanently();
            }

            panel.LoadPath(left);
            panel.FocusList();
            var favoritesButton = DescendantControls(panel).OfType<Button>().FirstOrDefault(button => button.Text == "*");
            if (favoritesButton is null)
            {
                Console.Error.WriteLine("Favorite directories button check failed.");
                return false;
            }

            favoritesButton.PerformClick();
            if (!favoritesMenuRaised)
            {
                Console.Error.WriteLine("Favorite directories menu event check failed.");
                return false;
            }

            panel.LoadSearchResults(new[]
            {
                new FileSystemEntry(
                    "one.txt",
                    Path.Combine(left, "one.txt"),
                    false,
                    false,
                    5,
                    DateTime.Now,
                    FileAttributes.Archive,
                    displayName: Path.Combine(left, "one.txt"))
            }, "Self-test");
            if (!panel.IsSearchMode ||
                !panel.CommandPathText.StartsWith("[Поиск]", StringComparison.Ordinal) ||
                panel.FocusedEntry?.DisplayName != Path.Combine(left, "one.txt"))
            {
                Console.Error.WriteLine("Search results panel mode check failed.");
                return false;
            }

            panel.LoadPath(left);

            var markCount = panel.MarkByPattern("*.txt", true);
            if (markCount == 0 || panel.SelectedEntries.Count == 0)
            {
                Console.Error.WriteLine("Selection by mask check failed.");
                return false;
            }

            var unmarkCount = panel.MarkByPattern("<one.*", false);
            if (unmarkCount == 0 || panel.SelectedEntries.Count != 0)
            {
                Console.Error.WriteLine("Unselect by regex check failed.");
                return false;
            }

            var folderPath = Path.Combine(left, "folder");
            if (!panel.SelectPath(folderPath))
            {
                Console.Error.WriteLine("Folder selection check failed.");
                return false;
            }

            WaitWithMessagePump(panel.ToggleFocusedSelectionAndCalculateDirectorySizeAsync());
            var folderEntry = panel.SelectedEntries.FirstOrDefault(entry => string.Equals(entry.FullPath, folderPath, StringComparison.OrdinalIgnoreCase));
            if (folderEntry?.Size != 5 || string.IsNullOrWhiteSpace(folderEntry.SizeText))
            {
                Console.Error.WriteLine("Space folder size check failed.");
                return false;
            }

            panel.OpenFocusedEntry();
            Application.DoEvents();
            if (panel.CurrentPath != folderPath || panel.FocusedEntry is not { IsParent: true })
            {
                Console.Error.WriteLine("Folder enter top-row focus check failed.");
                return false;
            }

            panel.NavigateUp();
            Application.DoEvents();
            if (panel.CurrentPath != left ||
                panel.FocusedEntry is not { IsDirectory: true } returnedEntry ||
                !string.Equals(returnedEntry.FullPath, folderPath, StringComparison.OrdinalIgnoreCase))
            {
                Console.Error.WriteLine("Folder leave return focus check failed.");
                return false;
            }

            panel.ClearSelection();
            panel.ToggleFocusedSelectionAndMoveNext();
            panel.ToggleFocusedSelectionAndMoveNext();
            if (panel.SelectedEntries.Count == 0)
            {
                Console.Error.WriteLine("Insert selection check failed.");
                return false;
            }

            panel.LoadArchive(zipPath);
            if (!panel.IsArchiveMode || panel.Entries.All(entry => entry.Name != "folder") ||
                panel.FocusedEntry is not { IsParent: true })
            {
                Console.Error.WriteLine("ZIP panel mode check failed.");
                return false;
            }

            panel.OpenFocusedEntry();
            if (panel.IsArchiveMode || panel.FocusedEntry?.FullPath != zipPath)
            {
                Console.Error.WriteLine("ZIP root parent navigation check failed.");
                return false;
            }

            panel.LoadArchive(zipPath);

            if (!panel.SelectPath("folder"))
            {
                Console.Error.WriteLine("ZIP panel folder selection check failed.");
                return false;
            }

            panel.OpenFocusedEntry();
            if (!panel.IsArchiveMode ||
                panel.Entries.All(entry => entry.Name != "two.txt") ||
                panel.FocusedEntry is not { IsParent: true })
            {
                Console.Error.WriteLine("ZIP panel enter check failed.");
                return false;
            }

            panel.NavigateUp();
            if (!panel.IsArchiveMode || panel.FocusedEntry?.Name != "folder")
            {
                Console.Error.WriteLine("ZIP panel leave nested check failed.");
                return false;
            }

            panel.NavigateUp();
            if (panel.IsArchiveMode || panel.CurrentPath != root || panel.FocusedEntry?.FullPath != zipPath)
            {
                Console.Error.WriteLine("ZIP panel leave archive check failed.");
                return false;
            }

            panel.LoadPath(left);

            if (!CheckSlowRenameClick(panel, Path.Combine(left, "one.txt")))
            {
                return false;
            }

            panel.ApplyTheme(new AppThemeSettings
            {
                FileFontSize = 10,
                FolderFontStyle = (int)FontStyle.Bold,
                MarkedTextColor = "#CC0000",
                ListBackgroundColor = "#FFFFFF"
            });
            panel.ApplyColumnWidths(new Dictionary<string, int> { [nameof(FileSystemEntry.DisplayName)] = 220 });
            if (!panel.GetColumnWidths().TryGetValue(nameof(FileSystemEntry.DisplayName), out var nameWidth) || nameWidth < 220)
            {
                Console.Error.WriteLine("Column settings check failed.");
                return false;
            }

            var panelGrid = DescendantControls(panel).OfType<DataGridView>().Single();
            foreach (var spacing in new[] { 0, 12, 0, 4 })
            {
                panel.ApplyTheme(new AppThemeSettings { RowSpacing = spacing });
                panel.LoadPath(left);
                var font = panelGrid.DefaultCellStyle.Font;
                var height = Math.Max(16, (int)Math.Ceiling(font.GetHeight())) + 2 + spacing;
                if (panelGrid.RowTemplate.Height != height ||
                    panelGrid.Rows.Cast<DataGridViewRow>().Any(row => row.Height != height) ||
                    Math.Abs(font.SizeInPoints - 9.75F) > 0.01F)
                {
                    Console.Error.WriteLine($"Row spacing check failed: spacing={spacing}, expectedHeight={height}, template={panelGrid.RowTemplate.Height}, rows={string.Join(',', panelGrid.Rows.Cast<DataGridViewRow>().Select(row => row.Height))}, font={font.GetHeight()}.");
                    return false;
                }
            }
            var nameColumn = panelGrid.Columns[nameof(FileSystemEntry.DisplayName)];
            if (!panelGrid.AllowUserToResizeColumns ||
                panelGrid.AutoSizeColumnsMode != DataGridViewAutoSizeColumnsMode.None ||
                panelGrid.ShowCellToolTips ||
                nameColumn.AutoSizeMode != DataGridViewAutoSizeColumnMode.NotSet ||
                nameColumn.Resizable != DataGridViewTriState.True)
            {
                Console.Error.WriteLine("Column resize check failed.");
                return false;
            }

            Application.DoEvents();
            var initialFillTarget = GridFillTargetWidth(panelGrid);
            var initialColumnsWidth = VisibleColumnWidthSum(panelGrid);
            if (initialFillTarget > 0 && initialColumnsWidth < initialFillTarget - 6)
            {
                Console.Error.WriteLine("Column fill initial width check failed.");
                return false;
            }

            var narrowedNameWidth = nameColumn.Width - 60;
            nameColumn.Width = narrowedNameWidth;
            Application.DoEvents();
            if (nameColumn.Width != narrowedNameWidth ||
                Math.Abs(VisibleColumnWidthSum(panelGrid) - GridFillTargetWidth(panelGrid)) > 6)
            {
                Console.Error.WriteLine("Column fill after manual resize check failed.");
                return false;
            }

            var savedWidths = panel.GetColumnWidths();
            if (savedWidths[nameof(FileSystemEntry.DisplayName)] != narrowedNameWidth)
            {
                Console.Error.WriteLine("Manual column width persistence check failed.");
                return false;
            }

            var previousNameWidth = nameColumn.Width;
            host.Size = new Size(1100, 600);
            Application.DoEvents();
            Application.DoEvents();
            var expandedFillTarget = GridFillTargetWidth(panelGrid);
            var expandedColumnsWidth = VisibleColumnWidthSum(panelGrid);
            if (expandedFillTarget > initialFillTarget + 50 &&
                (expandedColumnsWidth < expandedFillTarget - 6 || nameColumn.Width <= previousNameWidth))
            {
                Console.Error.WriteLine("Column proportional resize check failed.");
                return false;
            }

            var ftpPathRequested = string.Empty;
            panel.FtpPathRequested += (_, args) => ftpPathRequested = args.Path;
            panel.LoadFtpEntries("test", "/pub", new[]
            {
                new FtpRemoteEntry
                {
                    Name = "remote.txt",
                    FullPath = "/pub/remote.txt",
                    IsDirectory = false,
                    Size = 4,
                    Modified = DateTime.Now
                }
            });
            if (!panel.IsFtpMode ||
                panel.CurrentPath != "/pub" ||
                panel.CommandPathText != "ftp:test:/pub" ||
                panel.SettingsPath != left ||
                panel.Entries.Count != 1)
            {
                Console.Error.WriteLine("FTP panel mode check failed.");
                return false;
            }

            panel.NavigateUp();
            if (ftpPathRequested != "/")
            {
                Console.Error.WriteLine("FTP panel navigation event check failed.");
                return false;
            }

            panel.LoadPath(left);
            if (panel.IsFtpMode || panel.CurrentPath != left)
            {
                Console.Error.WriteLine("FTP panel local restore check failed.");
                return false;
            }

            Console.WriteLine("OK");
            return true;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine(ex);
            return false;
        }
        finally
        {
            try
            {
                if (Directory.Exists(root))
                {
                    Directory.Delete(root, true);
                }
            }
            catch
            {
                // Temporary self-test cleanup is best effort.
            }
        }
    }

    private static bool CheckPrivilegedFileOperations(string root)
    {
        PrivilegedFileOperations.TestTransport(root);
        var sourceRoot = Path.Combine(root, "denied-source");
        var targetRoot = Path.Combine(root, "denied-target");
        Directory.CreateDirectory(sourceRoot);
        Directory.CreateDirectory(targetRoot);
        var first = Path.Combine(sourceRoot, "first.txt");
        var second = Path.Combine(sourceRoot, "second.txt");
        File.WriteAllText(first, "first bytes");
        File.WriteAllText(second, "second bytes");
        var deniedPath = Path.Combine(targetRoot, "second.txt");
        File.WriteAllText(deniedPath, "old");
        var info = new FileInfo(deniedPath);
        var originalAcl = info.GetAccessControl().GetSecurityDescriptorSddlForm(AccessControlSections.Access);
        void RestoreAcl()
        {
            var restored = new FileSecurity();
            restored.SetSecurityDescriptorSddlForm(originalAcl, AccessControlSections.Access);
            info.SetAccessControl(restored);
        }
        void Deny(FileSystemRights rights)
        {
            var denied = info.GetAccessControl();
            denied.AddAccessRule(new FileSystemAccessRule(WindowsIdentity.GetCurrent().User!, rights, AccessControlType.Deny));
            info.SetAccessControl(denied);
        }
        Deny(FileSystemRights.WriteData);
        var requests = new List<PrivilegedFileRequest>();
        var progress = new RecordedProgress();
        try
        {
            try
            {
                using var deniedStream = new FileStream(deniedPath, FileMode.Open, FileAccess.Write);
                Console.Error.WriteLine("Access-denied test setup failed.");
                return false;
            }
            catch (UnauthorizedAccessException) { }

            using (PrivilegedFileOperations.BeginTestOperation((request, update) =>
            {
                requests.Add(request);
                RestoreAcl();
                return PrivilegedFileOperations.ExecuteRequest(request, update);
            }))
            {
                FileOperations.CopyAsync([CreateEntry(first), CreateEntry(second)], targetRoot, progress, CancellationToken.None).GetAwaiter().GetResult();
            }
            if (requests.Count != 1 || requests[0].Action != PrivilegedFileAction.CopyFile ||
                requests[0].Source != second || requests[0].Destination != deniedPath ||
                File.ReadAllText(deniedPath) != "second bytes" ||
                File.ReadAllText(Path.Combine(targetRoot, "first.txt")) != "first bytes" ||
                !progress.Items.Any(item => item.BytesTotal == 23 && item.BytesDone == 23))
            {
                Console.Error.WriteLine("Access-denied copy continuation check failed.");
                return false;
            }
        }
        finally { RestoreAcl(); }

        var zipPath = Path.Combine(root, "protected-extract.zip");
        FileOperations.CreateZipAsync([CreateEntry(second)], zipPath, progress, CancellationToken.None).GetAwaiter().GetResult();
        Deny(FileSystemRights.WriteData);
        requests.Clear();
        try
        {
            using (PrivilegedFileOperations.BeginTestOperation((request, update) =>
            {
                requests.Add(request);
                RestoreAcl();
                return PrivilegedFileOperations.ExecuteRequest(request, update);
            }))
            {
                FileOperations.ExtractZipAsync([zipPath], targetRoot, progress, CancellationToken.None).GetAwaiter().GetResult();
            }
            if (requests.Count != 1 || requests[0].Action != PrivilegedFileAction.PublishFile ||
                requests[0].Destination != deniedPath || File.Exists(requests[0].Source) ||
                File.ReadAllText(deniedPath) != "second bytes")
            {
                Console.Error.WriteLine("Protected archive extraction did not retry the denied destination.");
                return false;
            }
        }
        finally { RestoreAcl(); }

        Deny(FileSystemRights.WriteAttributes);
        requests.Clear();
        try
        {
            using var scope = PrivilegedFileOperations.BeginTestOperation((request, update) =>
            {
                requests.Add(request);
                RestoreAcl();
                return PrivilegedFileOperations.ExecuteRequest(request, update);
            });
            PrivilegedFileOperations.SetAttributes(deniedPath, FileAttributes.Hidden);
            if (requests.Count != 1 || requests[0].Action != PrivilegedFileAction.SetAttributes ||
                !File.GetAttributes(deniedPath).HasFlag(FileAttributes.Hidden)) return false;
        }
        finally { RestoreAcl(); }

        if (!PrivilegedFileOperations.IsAccessDenied(new Win32Exception(740)) ||
            !PrivilegedFileOperations.IsAccessDenied(new COMException("Access denied", unchecked((int)0x80070005))))
        {
            Console.Error.WriteLine("Windows elevation errors were not recognized.");
            return false;
        }

        using (PrivilegedFileOperations.BeginTestOperation((request, update) => throw new InvalidOperationException("Unrelated errors must not request elevation.")))
        {
            try
            {
                PrivilegedFileOperations.Execute(() => throw new IOException("File is in use.", unchecked((int)0x80070020)), new(PrivilegedFileAction.DeleteFile, second));
                return false;
            }
            catch (IOException exception) when ((exception.HResult & 0xFFFF) == 32) { }
        }
        using (PrivilegedFileOperations.BeginTestOperation((request, update) => throw new OperationCanceledException()))
        {
            try
            {
                PrivilegedFileOperations.Execute(() => throw new UnauthorizedAccessException(), new(PrivilegedFileAction.DeleteFile, second));
                return false;
            }
            catch (OperationCanceledException) { }
        }
        if (!File.Exists(second)) return false;
        return CheckProtectedRenameRollback(root);
    }

    private static bool CheckProtectedRenameRollback(string root)
    {
        var folder = Directory.CreateDirectory(Path.Combine(root, "protected-rename"));
        var source = Path.Combine(folder.FullName, "original.txt");
        var destination = Path.Combine(folder.FullName, "new.txt");
        File.WriteAllText(source, "rename contents");
        using var identity = WindowsIdentity.GetCurrent();
        var user = identity.User!;
        var originalDirectoryAcl = folder.GetAccessControl().GetSecurityDescriptorSddlForm(AccessControlSections.Access);
        var originalFileAcl = new FileInfo(source).GetAccessControl().GetSecurityDescriptorSddlForm(AccessControlSections.Access);
        var directoryAcl = folder.GetAccessControl();
        directoryAcl.AddAccessRule(new FileSystemAccessRule(user, FileSystemRights.DeleteSubdirectoriesAndFiles, AccessControlType.Deny));
        folder.SetAccessControl(directoryAcl);

        void DenyDelete(string path)
        {
            var file = new FileInfo(path);
            var acl = file.GetAccessControl();
            acl.AddAccessRule(new FileSystemAccessRule(user, FileSystemRights.Delete, AccessControlType.Deny));
            file.SetAccessControl(acl);
        }
        void RestoreFile(string path)
        {
            var acl = new FileSecurity();
            acl.SetSecurityDescriptorSddlForm(originalFileAcl, AccessControlSections.Access);
            new FileInfo(path).SetAccessControl(acl);
        }

        try
        {
            DenyDelete(source);
            var recycleRequested = false;
            using (PrivilegedFileOperations.BeginTestOperation((request, _) =>
            {
                recycleRequested = request.Action == PrivilegedFileAction.RecycleFile && request.Source == source;
                throw new OperationCanceledException();
            }))
            {
                try { PrivilegedFileOperations.Recycle(source, isDirectory: false); }
                catch (OperationCanceledException) { }
            }
            if (!recycleRequested || !File.Exists(source))
            {
                Console.Error.WriteLine("Recycle delete-access check failed.");
                return false;
            }

            var moves = 0;
            using var cancellation = new CancellationTokenSource();
            using (PrivilegedFileOperations.BeginTestOperation((request, update) =>
            {
                RestoreFile(request.Source);
                var response = PrivilegedFileOperations.ExecuteRequest(request, update);
                if (++moves == 1)
                {
                    DenyDelete(request.Destination);
                    cancellation.Cancel();
                }
                return response;
            }, cancellation.Token))
            {
                var plan = new BatchRenamePlan(source, destination, "original.txt", "new.txt", false, "", true);
                try
                {
                    BatchRenameEngine.ApplyAsync([plan], new RecordedProgress(), cancellation.Token).GetAwaiter().GetResult();
                    return false;
                }
                catch (OperationCanceledException) { }
            }
            if (moves == 2 && File.ReadAllText(source) == "rename contents" && Directory.GetFiles(folder.FullName).Length == 1)
                return true;
            Console.Error.WriteLine("Protected batch rename did not roll back on cancellation.");
            return false;
        }
        finally
        {
            var acl = new DirectorySecurity();
            acl.SetSecurityDescriptorSddlForm(originalDirectoryAcl, AccessControlSections.Access);
            folder.SetAccessControl(acl);
            foreach (var file in Directory.GetFiles(folder.FullName)) RestoreFile(file);
        }
    }

    private static bool CheckPanelAutoRefresh(FilePanel panel, string root)
    {
        var folder = Path.Combine(root, "watched");
        Directory.CreateDirectory(folder);
        var first = Path.Combine(folder, "a.txt");
        var second = Path.Combine(folder, "b.txt");
        var renamed = Path.Combine(folder, "renamed.txt");
        File.WriteAllText(first, "x");
        panel.LoadPath(folder, first);
        panel.MarkByPattern("a.txt", mark: true);
        File.WriteAllText(second, "new");
        File.WriteAllText(first, "longer");
        if (!WaitFor(() => panel.Entries.Any(entry => entry.FullPath == second) &&
                panel.Entries.Any(entry => entry.FullPath == first && entry.Size == 6)) ||
            panel.FocusedEntry?.FullPath != first || !panel.SelectedEntries.Any(entry => entry.FullPath == first))
        {
            Console.Error.WriteLine("External create/write or selection preservation check failed.");
            return false;
        }
        File.Move(second, renamed);
        File.Delete(first);
        if (!WaitFor(() => panel.Entries.Count == 1 && panel.Entries[0].FullPath == renamed))
        {
            Console.Error.WriteLine("External rename/delete check failed.");
            return false;
        }
        Directory.Delete(folder, recursive: true);
        if (WaitFor(() => panel.CurrentPath == root && panel.Entries.All(entry => entry.FullPath != renamed))) return true;
        Console.Error.WriteLine($"Deleted current directory recovery check failed: {panel.CurrentPath}, exists={Directory.Exists(folder)}.");
        return false;

        static bool WaitFor(Func<bool> condition)
        {
            var watch = Stopwatch.StartNew();
            while (!condition() && watch.Elapsed < TimeSpan.FromSeconds(8))
            {
                Application.DoEvents();
                Thread.Sleep(15);
            }
            return condition();
        }
    }

    private static bool CheckSlowRenameClick(FilePanel panel, string path)
    {
        if (!panel.SelectPath(path)) return false;
        var grid = DescendantControls(panel).OfType<DataGridView>().Single();
        var row = grid.Rows.Cast<DataGridViewRow>().First(row =>
            row.DataBoundItem is FileSystemEntry entry && entry.FullPath == path);
        var click = typeof(FilePanel).GetMethod("HandleSlowRenameClick", BindingFlags.Instance | BindingFlags.NonPublic)!;
        var reset = typeof(FilePanel).GetMethod("ResetSlowRenameClick", BindingFlags.Instance | BindingFlags.NonPublic)!;
        var lastPath = typeof(FilePanel).GetField("_lastRenameClickPath", BindingFlags.Instance | BindingFlags.NonPublic)!;
        var lastTick = typeof(FilePanel).GetField("_lastRenameClickTick", BindingFlags.Instance | BindingFlags.NonPublic)!;
        var mouse = new MouseEventArgs(MouseButtons.Left, 1, 0, 0, 0);
        var args = new DataGridViewCellMouseEventArgs(1, row.Index, 0, 0, mouse);
        var renameCount = 0;
        panel.RenameRequested += (_, _) => renameCount++;

        void SecondClickAfter(int milliseconds)
        {
            lastPath.SetValue(panel, path);
            lastTick.SetValue(panel, Environment.TickCount64 - milliseconds);
            click.Invoke(panel, [args]);
        }

        void PumpPastDoubleClick()
        {
            var watch = Stopwatch.StartNew();
            while (watch.ElapsedMilliseconds < SystemInformation.DoubleClickTime + 150)
            {
                Application.DoEvents();
                Thread.Sleep(10);
            }
            Application.DoEvents();
        }

        SecondClickAfter(SystemInformation.DoubleClickTime + 100);
        reset.Invoke(panel, null);
        PumpPastDoubleClick();
        if (renameCount != 0)
        {
            Console.Error.WriteLine("Double-click canceled rename check failed.");
            return false;
        }

        SecondClickAfter(SystemInformation.DoubleClickTime + 100);
        PumpPastDoubleClick();
        if (renameCount != 1)
        {
            Console.Error.WriteLine("Slow rename click check failed.");
            return false;
        }

        SecondClickAfter(6000);
        PumpPastDoubleClick();
        if (renameCount != 1)
        {
            Console.Error.WriteLine("Rename click timeout check failed.");
            return false;
        }

        return true;
    }

    private static void CreateSingleEntryZip(string zipPath, string entryName, Encoding entryNameEncoding)
    {
        using var stream = new FileStream(zipPath, FileMode.Create, FileAccess.ReadWrite, FileShare.None);
        using var archive = new ZipArchive(stream, ZipArchiveMode.Create, false, entryNameEncoding);
        var entry = archive.CreateEntry(entryName);
        using var writer = new StreamWriter(entry.Open(), Encoding.UTF8);
        writer.Write("zip");
    }

    private static FileSystemEntry CreateEntry(string path)
    {
        if (Directory.Exists(path))
        {
            var directory = new DirectoryInfo(path);
            return new FileSystemEntry(directory.Name, directory.FullName, true, false, null, directory.LastWriteTime, directory.Attributes);
        }

        var file = new FileInfo(path);
        return new FileSystemEntry(file.Name, file.FullName, false, false, file.Length, file.LastWriteTime, file.Attributes);
    }

    private static IEnumerable<Control> DescendantControls(Control root)
    {
        foreach (Control child in root.Controls)
        {
            yield return child;
            foreach (var descendant in DescendantControls(child))
            {
                yield return descendant;
            }
        }
    }

    private static void WaitWithMessagePump(Task task)
    {
        while (!task.IsCompleted)
        {
            Application.DoEvents();
            Thread.Sleep(10);
        }

        task.GetAwaiter().GetResult();
    }

    private static int VisibleColumnWidthSum(DataGridView grid)
    {
        return grid.Columns
            .Cast<DataGridViewColumn>()
            .Where(column => column.Visible)
            .Sum(column => column.Width);
    }

    private static int GridFillTargetWidth(DataGridView grid)
    {
        var width = grid.ClientSize.Width;
        if (grid.Controls.OfType<VScrollBar>().Any(scrollBar => scrollBar.Visible))
        {
            width -= SystemInformation.VerticalScrollBarWidth;
        }

        return Math.Max(0, width - 2);
    }

    private static bool ExecutableIconLooksBlue()
    {
        try
        {
            using var icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
            if (icon is null)
            {
                return false;
            }

            using var bitmap = icon.ToBitmap();
            long red = 0;
            long green = 0;
            long blue = 0;
            long count = 0;
            for (var y = 0; y < bitmap.Height; y++)
            {
                for (var x = 0; x < bitmap.Width; x++)
                {
                    var pixel = bitmap.GetPixel(x, y);
                    if (pixel.A < 16)
                    {
                        continue;
                    }

                    red += pixel.R;
                    green += pixel.G;
                    blue += pixel.B;
                    count++;
                }
            }

            return count > 0 && blue > green && green > red;
        }
        catch
        {
            return false;
        }
    }

    private sealed class RecordedProgress : IProgress<OperationProgress>
    {
        public List<OperationProgress> Items { get; } = new();

        public void Report(OperationProgress value)
        {
            Items.Add(value);
        }
    }
}
