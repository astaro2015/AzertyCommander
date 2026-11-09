using System.ComponentModel;
using System.Diagnostics;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using Microsoft.VisualBasic.FileIO;

namespace AzertyCommander;

internal enum PrivilegedFileAction
{
    CreateDirectory,
    CopyFile,
    MoveFile,
    MoveDirectory,
    DeleteFile,
    DeleteDirectory,
    RecycleFile,
    RecycleDirectory,
    ListFiles,
    ListDirectories,
    ListEntries,
    FileLength,
    Attributes,
    SetAttributes,
    SetCreationTime,
    SetLastWriteTime,
    PublishFile
}

internal sealed record PrivilegedFileRequest(PrivilegedFileAction Action, string Source, string Destination = "",
    bool Overwrite = false, bool Recursive = false, FileAttributes Attributes = default, DateTime Time = default, bool IsDirectory = false);

internal sealed record PrivilegedFileResponse
{
    public bool Finished { get; init; }
    public bool Canceled { get; init; }
    public string Error { get; init; } = "";
    public int ErrorCode { get; init; }
    public long Value { get; init; }
    public string[] Paths { get; init; } = [];
}

internal static class PrivilegedFileOperations
{
    private static readonly AsyncLocal<OperationScope?> Current = new();

    public static OperationScope BeginOperation(CancellationToken token) => new(token);

    internal static OperationScope BeginTestOperation(Func<PrivilegedFileRequest, Action<PrivilegedFileResponse>?, PrivilegedFileResponse> executor,
        CancellationToken token = default) => new(token, executor);

    internal static bool IsAccessDenied(Exception exception) => exception is UnauthorizedAccessException ||
        IsAccessDeniedHResult(exception.HResult) ||
        exception is Win32Exception win32 && IsAccessDeniedCode(win32.NativeErrorCode);

    private static bool IsAccessDeniedCode(int code) => code is 5 or 740 or 1314;
    private static bool IsAccessDeniedHResult(int code) => code == unchecked((int)0x80030005) ||
        ((uint)code & 0xFFFF0000) == 0x80070000 && IsAccessDeniedCode(code & 0xFFFF);

    public static void Execute(Action action, PrivilegedFileRequest request)
        => Execute(() => { action(); return new PrivilegedFileResponse { Finished = true }; }, request);

    private static PrivilegedFileResponse Execute(Func<PrivilegedFileResponse> action, PrivilegedFileRequest request)
    {
        try
        {
            Current.Value?.Token.ThrowIfCancellationRequested();
            return action();
        }
        catch (Exception exception) when (IsAccessDenied(exception) && Current.Value is not null)
        {
            return Current.Value!.Execute(request);
        }
    }

    public static void CreateDirectory(string path) => Execute(() => Directory.CreateDirectory(path), new(PrivilegedFileAction.CreateDirectory, path));
    public static void MoveFile(string source, string destination, bool overwrite = false)
        => Execute(() => File.Move(source, destination, overwrite), new(PrivilegedFileAction.MoveFile, source, destination, overwrite));
    public static void MoveDirectory(string source, string destination)
        => Execute(() => Directory.Move(source, destination), new(PrivilegedFileAction.MoveDirectory, source, destination));
    public static void DeleteFile(string path) => Execute(() => File.Delete(path), new(PrivilegedFileAction.DeleteFile, path));
    public static void DeleteDirectory(string path, bool recursive = false)
        => Execute(() => Directory.Delete(path, recursive), new(PrivilegedFileAction.DeleteDirectory, path, Recursive: recursive));

    public static void Recycle(string path, bool isDirectory)
        => Execute(() => RecycleCore(path, isDirectory), new(isDirectory ? PrivilegedFileAction.RecycleDirectory : PrivilegedFileAction.RecycleFile, path));

    public static string[] GetFiles(string path) => GetPaths(path, PrivilegedFileAction.ListFiles, () => Directory.GetFiles(path));
    public static string[] GetDirectories(string path) => GetPaths(path, PrivilegedFileAction.ListDirectories, () => Directory.GetDirectories(path));
    public static string[] GetEntries(string path) => GetPaths(path, PrivilegedFileAction.ListEntries, () => Directory.GetFileSystemEntries(path));
    private static string[] GetPaths(string path, PrivilegedFileAction action, Func<string[]> read)
        => Execute(() => new PrivilegedFileResponse { Finished = true, Paths = read() }, new(action, path)).Paths;

    public static long GetFileLength(string path)
        => Execute(() => new PrivilegedFileResponse { Finished = true, Value = new FileInfo(path).Length }, new(PrivilegedFileAction.FileLength, path)).Value;
    public static FileAttributes GetAttributes(string path)
        => (FileAttributes)Execute(() => new PrivilegedFileResponse { Finished = true, Value = (long)File.GetAttributes(path) }, new(PrivilegedFileAction.Attributes, path)).Value;

    public static FileAttributes? GetAttributesIfPresent(string path)
    {
        try { return GetAttributes(path); }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException) { return null; }
    }

    public static void SetAttributes(string path, FileAttributes attributes) =>
        Execute(() => File.SetAttributes(path, attributes), new(PrivilegedFileAction.SetAttributes, path, Attributes: attributes));

    public static void SetTime(string path, DateTime time, bool creation = false, bool isDirectory = false)
    {
        var request = new PrivilegedFileRequest(creation ? PrivilegedFileAction.SetCreationTime : PrivilegedFileAction.SetLastWriteTime,
            path, Time: time, IsDirectory: isDirectory);
        Execute(() => SetTimeCore(request), request);
    }

    public static void WriteFile(string destination, Action<string> write, Action? retrying = null) =>
        WriteFileAsync(destination, path => { write(path); return Task.CompletedTask; }, retrying).GetAwaiter().GetResult();

    public static async Task WriteFileAsync(string destination, Func<string, Task> write, Action? retrying = null)
    {
        try { await write(destination).ConfigureAwait(false); }
        catch (Exception ex) when (IsAccessDenied(ex) && Current.Value is not null)
        {
            var scope = Current.Value!;
            scope.PrepareHelper();
            retrying?.Invoke();
            using var staging = new StagingFile(destination);
            await write(staging.Path).ConfigureAwait(false);
            scope.Execute(new(PrivilegedFileAction.PublishFile, staging.Path, destination));
        }
    }

    public static void PublishFile(string source, string destination) =>
        Execute(() => PublishFileCore(source, destination), new(PrivilegedFileAction.PublishFile, source, destination));

    internal sealed class StagingFile : IDisposable
    {
        private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("AzertyCommander-");
        public string Path { get; }

        public StagingFile(string originalPath) =>
            Path = System.IO.Path.Combine(_directory.FullName, System.IO.Path.GetFileName(originalPath));

        public void Dispose()
        {
            try { _directory.Delete(recursive: true); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    private static void PublishFileCore(string source, string destination)
    {
        var temporary = Path.Combine(Path.GetDirectoryName(destination)!, ".azerty-" + Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            File.Copy(source, temporary);
            // ReplaceFile preserves the destination's ACL. A new file inherits the target folder's ACL.
            try { File.Replace(temporary, destination, null); }
            catch (FileNotFoundException) { File.Move(temporary, destination); }
        }
        finally
        {
            try { File.Delete(temporary); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    private static void SetTimeCore(PrivilegedFileRequest request)
    {
        if (request.Action == PrivilegedFileAction.SetCreationTime)
        {
            if (request.IsDirectory) Directory.SetCreationTime(request.Source, request.Time);
            else File.SetCreationTime(request.Source, request.Time);
        }
        else
        {
            if (request.IsDirectory) Directory.SetLastWriteTime(request.Source, request.Time);
            else File.SetLastWriteTime(request.Source, request.Time);
        }
    }

    public static void RollbackMove(string source, string destination, bool isDirectory)
    {
        try
        {
            if (isDirectory) Directory.Move(source, destination);
            else File.Move(source, destination);
        }
        catch (Exception ex) when (IsAccessDenied(ex) && Current.Value is { } scope)
        {
            scope.Rollback(new(isDirectory ? PrivilegedFileAction.MoveDirectory : PrivilegedFileAction.MoveFile, source, destination));
        }
    }

    public static void CopyFile(Action copy, string source, string destination, Action<long> bytesCompleted, Action resetProgress)
    {
        try
        {
            copy();
        }
        catch (Exception exception) when (IsAccessDenied(exception) && Current.Value is not null)
        {
            resetProgress();
            long previousBytes = 0;
            Current.Value!.Execute(new(PrivilegedFileAction.CopyFile, source, destination, Overwrite: true), response =>
            {
                bytesCompleted(Math.Max(0, response.Value - previousBytes));
                previousBytes = response.Value;
            });
        }
    }

    internal sealed class OperationScope : IDisposable
    {
        private readonly OperationScope? _previous;
        private readonly Func<PrivilegedFileRequest, Action<PrivilegedFileResponse>?, PrivilegedFileResponse>? _executor;
        private HelperSession? _session;
        internal CancellationToken Token { get; }

        internal OperationScope(CancellationToken token, Func<PrivilegedFileRequest, Action<PrivilegedFileResponse>?, PrivilegedFileResponse>? executor = null)
        {
            _previous = Current.Value;
            Token = token;
            _executor = executor;
            Current.Value = this;
        }

        internal PrivilegedFileResponse Execute(PrivilegedFileRequest request, Action<PrivilegedFileResponse>? progress = null)
        {
            PrepareHelper();
            if (_executor is not null) return _executor(request, progress);
            Token.ThrowIfCancellationRequested();
            // A move can commit before its reply. Wait for the result so batch rename can roll it back.
            var replyToken = request.Action is PrivilegedFileAction.MoveDirectory or PrivilegedFileAction.MoveFile or PrivilegedFileAction.PublishFile
                ? CancellationToken.None : Token;
            return _session!.Execute(request, progress, replyToken);
        }

        internal void PrepareHelper()
        {
            Token.ThrowIfCancellationRequested();
            if (_executor is null) _session ??= new HelperSession(elevate: true, Token);
        }

        internal void Rollback(PrivilegedFileRequest request)
        {
            if (_session is not null) _session.Execute(request, null, CancellationToken.None);
            else if (_executor is not null) _executor(request, null);
            else throw new UnauthorizedAccessException();
        }

        public void Dispose()
        {
            Current.Value = _previous;
            _session?.Dispose();
        }
    }

    private sealed class HelperSession : IDisposable
    {
        private readonly NamedPipeServerStream _pipe;
        private readonly StreamReader _reader;
        private readonly StreamWriter _writer;
        private readonly Process _process;

        internal HelperSession(bool elevate, CancellationToken token)
        {
            var pipeName = "AzertyFileOperation_" + Guid.NewGuid().ToString("N");
            var security = new PipeSecurity();
            security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
            security.AddAccessRule(new PipeAccessRule(WindowsIdentity.GetCurrent().User!, PipeAccessRights.FullControl, AccessControlType.Allow));
            security.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null), PipeAccessRights.FullControl, AccessControlType.Allow));
            _pipe = NamedPipeServerStreamAcl.Create(pipeName, PipeDirection.InOut, 1, PipeTransmissionMode.Byte,
                PipeOptions.Asynchronous, 0, 0, security);
            Process? process = null;
            try
            {
                var start = new ProcessStartInfo(Environment.ProcessPath ?? Application.ExecutablePath)
                {
                    UseShellExecute = elevate,
                    Verb = elevate ? "runas" : "",
                    WindowStyle = ProcessWindowStyle.Hidden
                };
                start.ArgumentList.Add(elevate ? "--file-operation-helper" : "--file-operation-helper-test");
                start.ArgumentList.Add(pipeName);
                start.ArgumentList.Add(Environment.ProcessId.ToString(System.Globalization.CultureInfo.InvariantCulture));
                process = Process.Start(start) ?? throw new IOException("Не удалось запустить операцию с правами администратора.");
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
                timeout.CancelAfter(TimeSpan.FromSeconds(30));
                _pipe.WaitForConnectionAsync(timeout.Token).GetAwaiter().GetResult();
                if (!GetNamedPipeClientProcessId(_pipe.SafePipeHandle, out var clientId) || clientId != process.Id)
                    throw new IOException("Не удалось проверить служебный процесс.");
                _reader = new StreamReader(_pipe, Encoding.UTF8, leaveOpen: true);
                _writer = new StreamWriter(_pipe, new UTF8Encoding(false), leaveOpen: true) { AutoFlush = true };
                _process = process;
            }
            catch (Win32Exception exception) when (exception.NativeErrorCode == 1223)
            {
                _pipe.Dispose();
                process?.Dispose();
                throw new OperationCanceledException("Запрос прав администратора отменён.", exception, token);
            }
            catch (Exception exception)
            {
                _pipe.Dispose();
                if (process is not null)
                {
                    try { if (!process.HasExited) process.Kill(); } catch { }
                    process.Dispose();
                }
                if (exception is OperationCanceledException && !token.IsCancellationRequested)
                    throw new IOException("Служебный процесс не подключился вовремя.", exception);
                throw;
            }
        }

        internal PrivilegedFileResponse Execute(PrivilegedFileRequest request, Action<PrivilegedFileResponse>? progress, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            _writer.WriteLine(JsonSerializer.Serialize(request));
            // Closing the pipe interrupts a long transfer in the helper at its next progress report.
            using var cancellation = token.Register(() => _pipe.Dispose());
            try
            {
                while (true)
                {
                    var line = _reader.ReadLineAsync(token).AsTask().GetAwaiter().GetResult();
                    if (line is null) throw new IOException("Служебный процесс завершился до окончания операции.");
                    var response = JsonSerializer.Deserialize<PrivilegedFileResponse>(line)
                        ?? throw new IOException("Некорректный ответ служебного процесса.");
                    if (!response.Finished)
                    {
                        progress?.Invoke(response);
                        token.ThrowIfCancellationRequested();
                        _writer.WriteLine("continue");
                        continue;
                    }
                    if (response.Canceled) throw new OperationCanceledException(token);
                    if (response.Error.Length > 0)
                    {
                        if (IsAccessDeniedHResult(response.ErrorCode))
                            throw new UnauthorizedAccessException(response.Error);
                        if (response.ErrorCode == unchecked((int)0x80070002))
                            throw new FileNotFoundException(response.Error);
                        if (response.ErrorCode == unchecked((int)0x80070003))
                            throw new DirectoryNotFoundException(response.Error);
                        throw new IOException(response.Error, response.ErrorCode);
                    }
                    return response;
                }
            }
            catch (Exception) when (token.IsCancellationRequested)
            {
                throw new OperationCanceledException(token);
            }
        }

        public void Dispose()
        {
            _pipe.Dispose();
            // The helper exits on EOF. Do not force-kill a file move or recycle-bin call in progress.
            _process.Dispose();
        }
    }

    internal static int RunHelper(string[] args, bool requireAdministrator)
    {
        if (args.Length != 3 || !args[1].StartsWith("AzertyFileOperation_", StringComparison.Ordinal) ||
            !Guid.TryParseExact(args[1]["AzertyFileOperation_".Length..], "N", out _) ||
            !int.TryParse(args[2], out var parentId)) return 2;
        if (requireAdministrator && !new WindowsPrincipal(WindowsIdentity.GetCurrent()).IsInRole(WindowsBuiltInRole.Administrator)) return 3;

        try
        {
            using var pipe = new NamedPipeClientStream(".", args[1], PipeDirection.InOut, PipeOptions.Asynchronous);
            pipe.Connect(30_000);
            if (!GetNamedPipeServerProcessId(pipe.SafePipeHandle, out var serverId) || serverId != parentId) return 4;
            using var reader = new StreamReader(pipe, Encoding.UTF8, leaveOpen: true);
            using var writer = new StreamWriter(pipe, new UTF8Encoding(false), leaveOpen: true) { AutoFlush = true };
            while (reader.ReadLine() is { } line)
            {
                PrivilegedFileResponse response;
                try
                {
                    var request = JsonSerializer.Deserialize<PrivilegedFileRequest>(line) ?? throw new InvalidDataException("Нет команды файловой операции.");
                    response = ExecuteRequest(request, update =>
                    {
                        writer.WriteLine(JsonSerializer.Serialize(update));
                        if (reader.ReadLine() != "continue") throw new OperationCanceledException();
                    });
                }
                catch (Exception exception)
                {
                    response = new PrivilegedFileResponse
                    {
                        Finished = true,
                        Canceled = exception is OperationCanceledException,
                        Error = exception.Message,
                        ErrorCode = exception is Win32Exception native && native.NativeErrorCode > 0
                            ? unchecked((int)0x80070000) | native.NativeErrorCode : exception.HResult
                    };
                }
                writer.WriteLine(JsonSerializer.Serialize(response));
            }
            return 0;
        }
        catch (IOException) { return 5; }
    }

    internal static PrivilegedFileResponse ExecuteRequest(PrivilegedFileRequest request, Action<PrivilegedFileResponse>? progress = null)
    {
        if (!Path.IsPathFullyQualified(request.Source) ||
            request.Destination.Length > 0 && !Path.IsPathFullyQualified(request.Destination))
            throw new InvalidDataException("Для служебной операции нужен полный путь.");
        switch (request.Action)
        {
            case PrivilegedFileAction.CreateDirectory: Directory.CreateDirectory(request.Source); break;
            case PrivilegedFileAction.CopyFile:
                CopyFileCore(request.Source, request.Destination, request.Overwrite, progress);
                break;
            case PrivilegedFileAction.MoveFile: File.Move(request.Source, request.Destination, request.Overwrite); break;
            case PrivilegedFileAction.MoveDirectory: Directory.Move(request.Source, request.Destination); break;
            case PrivilegedFileAction.DeleteFile:
                NormalizeAttributes(request.Source);
                File.Delete(request.Source);
                break;
            case PrivilegedFileAction.DeleteDirectory:
                NormalizeAttributes(request.Source);
                Directory.Delete(request.Source, request.Recursive);
                break;
            case PrivilegedFileAction.RecycleFile: RecycleCore(request.Source, false); break;
            case PrivilegedFileAction.RecycleDirectory: RecycleCore(request.Source, true); break;
            case PrivilegedFileAction.ListFiles: return new() { Finished = true, Paths = Directory.GetFiles(request.Source) };
            case PrivilegedFileAction.ListDirectories: return new() { Finished = true, Paths = Directory.GetDirectories(request.Source) };
            case PrivilegedFileAction.ListEntries: return new() { Finished = true, Paths = Directory.GetFileSystemEntries(request.Source) };
            case PrivilegedFileAction.FileLength: return new() { Finished = true, Value = new FileInfo(request.Source).Length };
            case PrivilegedFileAction.Attributes: return new() { Finished = true, Value = (long)File.GetAttributes(request.Source) };
            case PrivilegedFileAction.SetAttributes: File.SetAttributes(request.Source, request.Attributes); break;
            case PrivilegedFileAction.SetCreationTime:
            case PrivilegedFileAction.SetLastWriteTime: SetTimeCore(request); break;
            case PrivilegedFileAction.PublishFile: PublishFileCore(request.Source, request.Destination); break;
            default: throw new InvalidDataException("Неизвестная файловая операция.");
        }
        return new() { Finished = true };
    }

    private static void CopyFileCore(string sourcePath, string destinationPath, bool overwrite, Action<PrivilegedFileResponse>? progress)
    {
        using var source = new FileStream(sourcePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 1024 * 1024, FileOptions.SequentialScan);
        using var destination = new FileStream(destinationPath, overwrite ? FileMode.Create : FileMode.CreateNew, FileAccess.Write, FileShare.None, 1024 * 1024, FileOptions.SequentialScan);
        var buffer = new byte[1024 * 1024];
        long done = 0;
        var watch = Stopwatch.StartNew();
        while (source.Read(buffer, 0, buffer.Length) is var count && count > 0)
        {
            destination.Write(buffer, 0, count);
            done += count;
            if (watch.ElapsedMilliseconds >= 120)
            {
                progress?.Invoke(new() { Value = done });
                watch.Restart();
            }
        }
        progress?.Invoke(new() { Value = done });
    }

    private static void NormalizeAttributes(string path)
    {
        try { File.SetAttributes(path, FileAttributes.Normal); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    private static void RecycleCore(string path, bool isDirectory)
    {
        // The shell may report an aborted operation before exposing the access-denied error.
        // Probe only DELETE access, without changing the file or following a junction.
        const uint deleteAccess = 0x00010000;
        const uint openExisting = 3;
        const uint openReparsePoint = 0x00200000;
        const uint backupSemantics = 0x02000000;
        using (var handle = CreateFileW(path, deleteAccess, FileShare.ReadWrite | FileShare.Delete,
            IntPtr.Zero, openExisting, openReparsePoint | backupSemantics, IntPtr.Zero))
        {
            if (handle.IsInvalid) throw new Win32Exception(Marshal.GetLastWin32Error());
        }
        if (isDirectory)
            Microsoft.VisualBasic.FileIO.FileSystem.DeleteDirectory(path, UIOption.OnlyErrorDialogs, RecycleOption.SendToRecycleBin, UICancelOption.ThrowException);
        else
            Microsoft.VisualBasic.FileIO.FileSystem.DeleteFile(path, UIOption.OnlyErrorDialogs, RecycleOption.SendToRecycleBin, UICancelOption.ThrowException);
    }

    internal static void TestTransport(string root)
    {
        using var identity = WindowsIdentity.GetCurrent();
        var alreadyElevated = new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
        using var session = new HelperSession(elevate: alreadyElevated, CancellationToken.None);
        var target = Path.Combine(root, "helper-test");
        session.Execute(new(PrivilegedFileAction.CreateDirectory, target), null, CancellationToken.None);
        var source = Path.Combine(root, "helper-source.txt");
        File.WriteAllText(source, "helper bytes");
        var copied = Path.Combine(target, "copied.txt");
        long done = 0;
        session.Execute(new(PrivilegedFileAction.CopyFile, source, copied), update => done = update.Value, CancellationToken.None);
        if (File.ReadAllText(copied) != "helper bytes" || done != new FileInfo(source).Length)
            throw new InvalidOperationException("Helper copy/progress check failed.");
        var renamed = Path.Combine(target, "renamed.txt");
        session.Execute(new(PrivilegedFileAction.MoveFile, copied, renamed), null, CancellationToken.None);
        if (File.Exists(copied) || !File.Exists(renamed)) throw new InvalidOperationException("Helper rename check failed.");
        session.Execute(new(PrivilegedFileAction.SetAttributes, renamed, Attributes: FileAttributes.Hidden), null, CancellationToken.None);
        if (!File.GetAttributes(renamed).HasFlag(FileAttributes.Hidden)) throw new InvalidOperationException("Helper attributes check failed.");
        session.Execute(new(PrivilegedFileAction.SetAttributes, renamed, Attributes: FileAttributes.Normal), null, CancellationToken.None);
        File.WriteAllText(copied, "keep");
        try
        {
            session.Execute(new(PrivilegedFileAction.MoveFile, renamed, copied), null, CancellationToken.None);
            throw new InvalidOperationException("Helper conflict check failed.");
        }
        catch (IOException) { }
        if (File.ReadAllText(copied) != "keep" || !File.Exists(renamed)) throw new InvalidOperationException("Helper conflict changed files.");
        session.Execute(new(PrivilegedFileAction.DeleteDirectory, target, Recursive: true), null, CancellationToken.None);
        if (Directory.Exists(target)) throw new InvalidOperationException("Helper delete check failed.");
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetNamedPipeClientProcessId(Microsoft.Win32.SafeHandles.SafePipeHandle pipe, out uint processId);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetNamedPipeServerProcessId(Microsoft.Win32.SafeHandles.SafePipeHandle pipe, out uint processId);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern Microsoft.Win32.SafeHandles.SafeFileHandle CreateFileW(string fileName, uint access,
        FileShare share, IntPtr security, uint creation, uint flags, IntPtr template);
}
