using System;
using System.Collections;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace AzertyCommander;

internal sealed class FilePanel : UserControl
{
	private sealed record DirectorySnapshot(string Path, string? SelectPath, List<FileSystemEntry> Entries, string Space, string? Warning);

	private sealed class BufferedFileGrid : DataGridView
	{
		public BufferedFileGrid()
		{
			DoubleBuffered = true;
		}
	}

	private sealed class DriveItem
	{
		public string Root { get; }

		public string Text { get; }

		public DriveItem(DriveInfo drive)
		{
			Root = drive.Name;
			Text = BuildText(drive);
		}

		public override string ToString()
		{
			return Text;
		}

		private static string BuildText(DriveInfo drive)
		{
			try
			{
				string text = drive.Name.TrimEnd(Path.DirectorySeparatorChar);
				string text2 = (drive.IsReady ? drive.VolumeLabel.Trim() : string.Empty);
				return (text2.Length == 0) ? text : (text + "  " + text2);
			}
			catch
			{
				return drive.Name.TrimEnd(Path.DirectorySeparatorChar);
			}
		}
	}

	private const string PreferredDropEffectFormat = "Preferred DropEffect";

	private readonly ComboBox _driveBox = new ComboBox();

	private readonly Button _favoritesButton = new Button();

	private readonly Button _favoritesDropButton = new Button();

	private readonly TextBox _pathBox = new TextBox();

	private readonly Label _spaceLabel = new Label();

	private readonly BufferedFileGrid _grid = new BufferedFileGrid();

	private readonly Label _statusLabel = new Label();

	private readonly BindingList<FileSystemEntry> _entries = new BindingList<FileSystemEntry>();

	private readonly HashSet<string> _markedPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

	private readonly System.Windows.Forms.Timer _slowRenameTimer = new System.Windows.Forms.Timer();

	private const int RefreshDelayMs = 250;

	private const int WatchCheckMs = 15000;

	private const int PollWithoutWatcherMs = 20000;

	private readonly System.Windows.Forms.Timer _localRefreshTimer = new System.Windows.Forms.Timer();

	private int _watchWakePosted;

	private FileSystemWatcher? _directoryWatcher;

	private CancellationTokenSource? _localRead;

	private bool _navigating;

	private bool _applyingLocalRows;

	private bool _checkingWatchedDirectory;

	private string? _directorySummary;

	private string? _pendingSelection;

	private string _watchedPath = string.Empty;

	private long _lastLocalChange;

	private long _lastLocalRefresh;

	private long _nextWatchCheck;

	private int _watchFailed;

	private Point _dragStartPoint;

	private bool _canStartFileDrag;

	private long _lastRenameClickTick;

	private string? _lastRenameClickPath;

	private FileSystemEntry? _pendingRenameEntry;

	private AppThemeSettings _theme = new AppThemeSettings();

	private Font _fileFont = new Font("Segoe UI", 9.75f, FontStyle.Regular, GraphicsUnit.Point);

	private Font _folderFont = new Font("Segoe UI", 9.75f, FontStyle.Regular, GraphicsUnit.Point);

	private Color _fileTextColor = Color.Black;

	private Color _folderTextColor = Color.Black;

	private Color _markedTextColor = Color.Red;

	private Color _listBackgroundColor = Color.White;

	private Color _selectedBackgroundColor = SystemColors.Highlight;

	private Color _selectedTextColor = SystemColors.HighlightText;

	private Color _activePanelBackgroundColor = Color.FromArgb(212, 232, 247);

	private Color _activePathBackgroundColor = Color.FromArgb(232, 246, 255);

	private bool _isActivePanel;

	private bool _loadingDrives;

	private bool _fillingColumnWidths;

	private bool _columnFillPending;

	private bool _forcePendingColumnFill;

	private bool _isFtpMode;

	private bool _isSearchMode;

	private bool _isArchiveMode;

	private int _lastColumnFillWidth;

	private string _ftpConnectionName = string.Empty;

	private string _searchCaption = string.Empty;

	private string _archivePath = string.Empty;

	private string _archiveInternalPath = string.Empty;

	private string _lastLocalPath = string.Empty;

	private string _sortColumn = "DisplayName";

	private bool _sortAscending = true;

	private const int IndividualIconLimit = 192;

	private readonly Dictionary<(string Path, DateTime Modified), Image> _individualIcons = new Dictionary<(string, DateTime), Image>();

	private readonly Queue<(string Path, DateTime Modified)> _individualIconOrder = new Queue<(string, DateTime)>();

	private bool _readingIndividualIcon;

	private const string IconColumnName = "IconColumn";

	public string CurrentPath { get; private set; } = string.Empty;

	public bool IsFtpMode => _isFtpMode;

	public bool IsSearchMode => _isSearchMode;

	public bool IsArchiveMode => _isArchiveMode;

	public string ArchivePath => _archivePath;

	public string ArchiveInternalPath => _archiveInternalPath;

	public string SettingsPath
	{
		get
		{
			if (!_isFtpMode && !_isSearchMode && !_isArchiveMode)
			{
				return CurrentPath;
			}
			return _lastLocalPath;
		}
	}

	public string CommandPathText
	{
		get
		{
			if (!_isFtpMode)
			{
				if (!_isSearchMode)
				{
					if (!_isArchiveMode)
					{
						return CurrentPath;
					}
					return "[АРХИВ] " + _archivePath + ((_archiveInternalPath.Length == 0) ? string.Empty : ("\\" + _archiveInternalPath.Replace('/', '\\')));
				}
				return "[Поиск] " + _searchCaption;
			}
			return "ftp:" + _ftpConnectionName + ":" + CurrentPath;
		}
	}

	public IReadOnlyList<FileSystemEntry> Entries => _entries.Where((FileSystemEntry entry) => !entry.IsParent).ToList();

	public IReadOnlyList<FileSystemEntry> SelectedEntries
	{
		get
		{
			if (_markedPaths.Count == 0 && _grid.SelectedRows.Count <= 1)
			{
				return Array.Empty<FileSystemEntry>();
			}
			Dictionary<string, FileSystemEntry> dictionary = new Dictionary<string, FileSystemEntry>(StringComparer.OrdinalIgnoreCase);
			foreach (FileSystemEntry item in _entries.Where((FileSystemEntry entry) => !entry.IsParent && _markedPaths.Contains(entry.FullPath)))
			{
				dictionary[item.FullPath] = item;
			}
			List<FileSystemEntry> list = (from entry in (from DataGridViewRow row in _grid.SelectedRows
					orderby row.Index
					select row.DataBoundItem).OfType<FileSystemEntry>()
				where !entry.IsParent
				select entry).ToList();
			if (list.Count > 1)
			{
				foreach (FileSystemEntry item2 in list)
				{
					dictionary[item2.FullPath] = item2;
				}
			}
			return dictionary.Values.OrderBy((FileSystemEntry entry) => _entries.IndexOf(entry)).ToList();
		}
	}

	public FileSystemEntry? FocusedEntry => _grid.CurrentRow?.DataBoundItem as FileSystemEntry;

	public IReadOnlyList<FileSystemEntry> MarkedOrFocusedEntries
	{
		get
		{
			IReadOnlyList<FileSystemEntry> selectedEntries = SelectedEntries;
			if (selectedEntries.Count > 0)
			{
				return selectedEntries;
			}
			FileSystemEntry focusedEntry = FocusedEntry;
			if (focusedEntry == null || focusedEntry.IsParent)
			{
				return Array.Empty<FileSystemEntry>();
			}
			return new FileSystemEntry[1] { focusedEntry };
		}
	}

	public event EventHandler? ActivatedPanel;

	public event EventHandler? PathChanged;

	public event EventHandler<FilePanelEntryEventArgs>? RenameRequested;

	public event EventHandler<FilePanelDropEventArgs>? FilesDropped;

	public event EventHandler<FilePanelShellContextMenuEventArgs>? ShellContextMenuRequested;

	public event EventHandler<FilePanelFavoritesMenuEventArgs>? FavoritesMenuRequested;

	public event EventHandler<FilePanelEntryEventArgs>? FtpEntryOpenRequested;

	public event EventHandler<FilePanelPathEventArgs>? FtpPathRequested;

	public event EventHandler? FtpDisconnectRequested;

	public FilePanel()
	{
		DoubleBuffered = true;
		_entries.ListChanged += delegate
		{
			_directorySummary = null;
		};
		InitializeUi();
		_slowRenameTimer.Interval = SystemInformation.DoubleClickTime + 50;
		_slowRenameTimer.Tick += delegate
		{
			CompleteSlowRenameClick();
		};
		_localRefreshTimer.Tick += delegate
		{
			RefreshLocalChanges();
		};
		base.Disposed += delegate
		{
			StopDirectoryWatch();
			_localRefreshTimer.Dispose();
			_slowRenameTimer.Dispose();
			foreach (Image value in _individualIcons.Values)
			{
				value.Dispose();
			}
			_individualIcons.Clear();
			_individualIconOrder.Clear();
		};
		ReloadDrives();
	}

	public void LoadPath(string path, string? selectPathAfterLoad = null)
	{
		if (!string.IsNullOrWhiteSpace(path))
		{
			ResetSlowRenameClick();
			ReadLocalList(path, preserveState: false, selectPathAfterLoad);
		}
	}

	public void LoadFtpEntries(string connectionName, string remotePath, IReadOnlyList<FtpRemoteEntry> remoteEntries, string? selectPathAfterLoad = null)
	{
		StopDirectoryWatch();
		ResetSlowRenameClick();
		ExitSearchMode();
		ExitArchiveMode();
		string text = FtpClientSession.NormalizeRemotePath(remotePath);
		if (!_isFtpMode || !string.Equals(CurrentPath, text, StringComparison.OrdinalIgnoreCase))
		{
			_markedPaths.Clear();
		}
		if (!_isFtpMode)
		{
			_lastLocalPath = CurrentPath;
		}
		_isFtpMode = true;
		_ftpConnectionName = (string.IsNullOrWhiteSpace(connectionName) ? "FTP" : connectionName.Trim());
		CurrentPath = text;
		List<FileSystemEntry> list = new List<FileSystemEntry>();
		if (text != "/")
		{
			list.Add(CreateFtpFileSystemEntry(new FtpRemoteEntry
			{
				Name = "..",
				FullPath = FtpClientSession.ParentRemotePath(text),
				IsDirectory = true,
				IsParent = true
			}));
		}
		list.AddRange(remoteEntries.Where((FtpRemoteEntry entry) => !entry.IsParent).Select(CreateFtpFileSystemEntry));
		list = SortEntries(list);
		_entries.RaiseListChangedEvents = false;
		_entries.Clear();
		foreach (FileSystemEntry item in list)
		{
			_entries.Add(item);
		}
		_entries.RaiseListChangedEvents = true;
		_entries.ResetBindings();
		_markedPaths.IntersectWith(from entry in list
			where !entry.IsParent
			select entry.FullPath);
		_grid.Invalidate();
		_pathBox.Text = text;
		_loadingDrives = true;
		_driveBox.SelectedIndex = -1;
		_loadingDrives = false;
		_spaceLabel.Text = "FTP: " + _ftpConnectionName;
		UpdateStatus(null);
		ScheduleFillColumnsToGridWidth(force: true);
		if (!string.IsNullOrWhiteSpace(selectPathAfterLoad) && SelectPathCore(selectPathAfterLoad, focusList: false))
		{
			this.PathChanged?.Invoke(this, EventArgs.Empty);
			return;
		}
		SelectFirstRow();
		this.PathChanged?.Invoke(this, EventArgs.Empty);
	}

	public void LoadArchive(string archivePath)
	{
		LoadArchivePath(archivePath, string.Empty, null);
	}

	private void LoadArchivePath(string archivePath, string internalPath, string? selectPathAfterLoad)
	{
		ResetSlowRenameClick();
		if (_isFtpMode)
		{
			this.FtpDisconnectRequested?.Invoke(this, EventArgs.Empty);
			ExitFtpMode();
		}
		ExitSearchMode();
		ExitArchiveMode();
		string fullPath = Path.GetFullPath(archivePath);
		if (!FileOperations.IsArchiveFile(fullPath))
		{
			MessageBox.Show(this, "Поддерживаемый архив не найден.", "Архив", MessageBoxButtons.OK, MessageBoxIcon.Exclamation);
			return;
		}
		string directoryName = Path.GetDirectoryName(fullPath);
		if (string.IsNullOrWhiteSpace(directoryName) || !Directory.Exists(directoryName))
		{
			MessageBox.Show(this, "Папка архива не найдена.", "Архив", MessageBoxButtons.OK, MessageBoxIcon.Exclamation);
			return;
		}
		IReadOnlyList<FileSystemEntry> readOnlyList;
		try
		{
			readOnlyList = FileOperations.ListArchiveEntries(fullPath, internalPath);
		}
		catch (Exception ex)
		{
			MessageBox.Show(this, ex.Message, "Архив", MessageBoxButtons.OK, MessageBoxIcon.Hand);
			return;
		}
		StopDirectoryWatch();
		_isArchiveMode = true;
		_archivePath = fullPath;
		_archiveInternalPath = NormalizeArchivePanelPath(internalPath);
		CurrentPath = directoryName;
		_lastLocalPath = directoryName;
		_markedPaths.Clear();
		_entries.RaiseListChangedEvents = false;
		_entries.Clear();
		foreach (FileSystemEntry item in readOnlyList)
		{
			_entries.Add(item);
		}
		_entries.RaiseListChangedEvents = true;
		_entries.ResetBindings();
		_grid.Invalidate();
		_pathBox.Text = CommandPathText;
		UpdateDriveSelection();
		UpdateSpaceLabel();
		UpdateStatus(null);
		ScheduleFillColumnsToGridWidth(force: true);
		if (!string.IsNullOrWhiteSpace(selectPathAfterLoad) && SelectPathCore(selectPathAfterLoad, focusList: false))
		{
			this.PathChanged?.Invoke(this, EventArgs.Empty);
			return;
		}
		SelectFirstRow();
		this.PathChanged?.Invoke(this, EventArgs.Empty);
	}

	public void LoadSearchResults(IReadOnlyList<FileSystemEntry> results, string caption)
	{
		ResetSlowRenameClick();
		if (_isFtpMode)
		{
			this.FtpDisconnectRequested?.Invoke(this, EventArgs.Empty);
			ExitFtpMode();
		}
		ExitArchiveMode();
		string text = (Directory.Exists(CurrentPath) ? CurrentPath : (results.Select((FileSystemEntry entry) => (!entry.IsDirectory) ? Path.GetDirectoryName(entry.FullPath) : entry.FullPath).FirstOrDefault((string path) => !string.IsNullOrWhiteSpace(path) && Directory.Exists(path)) ?? _lastLocalPath));
		if (string.IsNullOrWhiteSpace(text) || !Directory.Exists(text))
		{
			text = Environment.GetFolderPath(Environment.SpecialFolder.Personal);
		}
		StopDirectoryWatch();
		_isSearchMode = true;
		_searchCaption = (string.IsNullOrWhiteSpace(caption) ? "Результаты поиска" : caption.Trim());
		CurrentPath = text;
		_lastLocalPath = text;
		_markedPaths.Clear();
		_entries.RaiseListChangedEvents = false;
		_entries.Clear();
		foreach (FileSystemEntry item in results.Where((FileSystemEntry entry) => !entry.IsParent))
		{
			_entries.Add(item);
		}
		_entries.RaiseListChangedEvents = true;
		_entries.ResetBindings();
		_grid.Invalidate();
		_pathBox.Text = "[Поиск] " + _searchCaption;
		UpdateDriveSelection();
		UpdateSpaceLabel();
		UpdateStatus(null);
		ScheduleFillColumnsToGridWidth(force: true);
		SelectFirstRow();
		this.PathChanged?.Invoke(this, EventArgs.Empty);
	}

	public void ExitFtpMode()
	{
		if (_isFtpMode)
		{
			_isFtpMode = false;
			_ftpConnectionName = string.Empty;
			_markedPaths.Clear();
			_entries.Clear();
			CurrentPath = _lastLocalPath;
			_pathBox.Text = CurrentPath;
			UpdateDriveSelection();
			UpdateSpaceLabel();
			UpdateStatus(null);
			this.PathChanged?.Invoke(this, EventArgs.Empty);
		}
	}

	private void ExitSearchMode()
	{
		if (_isSearchMode)
		{
			_isSearchMode = false;
			_searchCaption = string.Empty;
		}
	}

	private void ExitArchiveMode()
	{
		if (_isArchiveMode)
		{
			_isArchiveMode = false;
			_archivePath = string.Empty;
			_archiveInternalPath = string.Empty;
		}
	}

	private static FileSystemEntry CreateFtpFileSystemEntry(FtpRemoteEntry entry)
	{
		FileAttributes attributes = (entry.IsDirectory ? FileAttributes.Directory : FileAttributes.Archive);
		return new FileSystemEntry(entry.Name, entry.FullPath, entry.IsDirectory, entry.IsParent, entry.IsDirectory ? ((long?)null) : entry.Size, entry.Modified ?? DateTime.MinValue, attributes, isRemote: true);
	}

	private CommanderTheme? _preset;

	public void ApplyTheme(AppThemeSettings theme, CommanderTheme? preset = null)
	{
		_preset = preset;
		var previousFileFont = _fileFont;
		var previousFolderFont = _folderFont;
		_theme = theme.Clone();
		_fileFont = CreateFont(_theme.FileFontFamily, _theme.FileFontSize, _theme.FileFontStyle);
		_folderFont = CreateFont(_theme.FolderFontFamily, _theme.FolderFontSize, _theme.FolderFontStyle);
		_fileTextColor = ColorTools.FromHtml(_theme.FileTextColor, Color.Black);
		_folderTextColor = ColorTools.FromHtml(_theme.FolderTextColor, Color.Black);
		_markedTextColor = ColorTools.FromHtml(_theme.MarkedTextColor, Color.Red);
		_listBackgroundColor = ColorTools.FromHtml(_theme.ListBackgroundColor, Color.White);
		_selectedBackgroundColor = ColorTools.FromHtml(_theme.SelectedBackgroundColor, SystemColors.Highlight);
		_selectedTextColor = ColorTools.FromHtml(_theme.SelectedTextColor, SystemColors.HighlightText);
		_activePanelBackgroundColor = ColorTools.FromHtml(_theme.ActivePanelBackgroundColor, Color.FromArgb(212, 232, 247));
		_activePathBackgroundColor = ColorTools.FromHtml(_theme.ActivePathBackgroundColor, Color.FromArgb(232, 246, 255));
		int num = Math.Max(16, (int)Math.Ceiling(Math.Max(_fileFont.GetHeight(), _folderFont.GetHeight())));
		int height = num + 2 + Math.Clamp(_theme.RowSpacing, 0, 96);
		((DataGridViewImageColumn)_grid.Columns["IconColumn"]).ImageLayout = DataGridViewImageCellLayout.Normal;
		if (_grid.RowTemplate.Height != height)
		{
			_grid.RowTemplate.Height = height;
			foreach (DataGridViewRow row in _grid.Rows)
				row.Height = height;
		}
		_grid.ColumnHeadersHeight = Math.Max(32, num + 4);
		_grid.BackgroundColor = _listBackgroundColor;
		_grid.DefaultCellStyle = new DataGridViewCellStyle(_grid.DefaultCellStyle)
		{
			Font = _fileFont
		};
		_grid.DefaultCellStyle.BackColor = _listBackgroundColor;
		_grid.DefaultCellStyle.ForeColor = _fileTextColor;
		ApplySelectionColors();
		_grid.ColumnHeadersDefaultCellStyle.Font = _fileFont;
		_grid.EnableHeadersVisualStyles = preset is null;
		_grid.ColumnHeadersDefaultCellStyle.BackColor = preset?.PanelColor ?? SystemColors.Control;
		_grid.ColumnHeadersDefaultCellStyle.ForeColor = preset?.TextColor ?? SystemColors.ControlText;
		_grid.ColumnHeadersDefaultCellStyle.SelectionBackColor = _grid.ColumnHeadersDefaultCellStyle.BackColor;
		_grid.ColumnHeadersDefaultCellStyle.SelectionForeColor = _grid.ColumnHeadersDefaultCellStyle.ForeColor;
		ForeColor = preset?.TextColor ?? SystemColors.ControlText;
		_pathBox.ForeColor = preset?.TextColor ?? SystemColors.WindowText;
		_driveBox.BackColor = preset?.InputColor ?? SystemColors.Window;
		_driveBox.ForeColor = preset?.TextColor ?? SystemColors.WindowText;
		CommanderTheme.ApplyButton(_favoritesButton, preset);
		CommanderTheme.ApplyButton(_favoritesDropButton, preset);
		previousFileFont.Dispose();
		previousFolderFont.Dispose();
		_grid.Invalidate();
	}

	public Dictionary<string, int> GetColumnWidths()
	{
		FillColumnsToGridWidth(force: false);
		return (from DataGridViewColumn column in _grid.Columns
			where column.Visible
			select column).ToDictionary<DataGridViewColumn, string, int>((DataGridViewColumn column) => column.Name, (DataGridViewColumn column) => column.Width, StringComparer.OrdinalIgnoreCase);
	}

	public void ApplyColumnWidths(Dictionary<string, int>? widths)
	{
		if (widths == null || widths.Count == 0)
		{
			ScheduleFillColumnsToGridWidth(force: true);
			return;
		}
		_fillingColumnWidths = true;
		try
		{
			foreach (DataGridViewColumn column in _grid.Columns)
			{
				if (widths.TryGetValue(column.Name, out var value))
				{
					column.Width = Math.Clamp(value, Math.Max(24, column.MinimumWidth), 1200);
				}
			}
		}
		finally
		{
			_fillingColumnWidths = false;
		}
		ScheduleFillColumnsToGridWidth(force: true);
	}

	public void RefreshList()
	{
		if (_isFtpMode || _isSearchMode || _isArchiveMode)
		{
			if (_isSearchMode)
			{
				UpdateStatus(null);
			}
			else if (_isArchiveMode && !string.IsNullOrWhiteSpace(_archivePath))
			{
				LoadArchivePath(_archivePath, _archiveInternalPath, FocusedEntry?.ArchiveEntryPath);
			}
		}
		else
		{
			ReadLocalList(CurrentPath, preserveState: true);
		}
	}

	public void RequestLocalRefresh()
	{
		if (!_isFtpMode && !_isSearchMode && !_isArchiveMode && _watchedPath.Length != 0)
		{
			Interlocked.Exchange(ref _lastLocalChange, Environment.TickCount64);
			_localRefreshTimer.Interval = 250;
		}
	}

	private bool StartDirectoryWatch()
	{
		if (!string.Equals(_watchedPath, CurrentPath, StringComparison.OrdinalIgnoreCase))
		{
			StopDirectoryWatch(cancelRead: false);
			_watchedPath = CurrentPath;
		}
		if (_directoryWatcher != null)
		{
			return false;
		}
		try
		{
			FileSystemWatcher fileSystemWatcher = (_directoryWatcher = new FileSystemWatcher(CurrentPath)
			{
				NotifyFilter = (NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.Attributes | NotifyFilters.Size | NotifyFilters.LastWrite | NotifyFilters.Security)
			});
			fileSystemWatcher.Changed += OnLocalChange;
			fileSystemWatcher.Created += OnLocalChange;
			fileSystemWatcher.Deleted += OnLocalChange;
			fileSystemWatcher.Renamed += OnLocalChange;
			fileSystemWatcher.Error += delegate(object sender, ErrorEventArgs _)
			{
				if (sender == Volatile.Read(in _directoryWatcher))
				{
					Interlocked.Exchange(ref _watchFailed, 1);
					WakeLocalRefresh();
				}
			};
			fileSystemWatcher.EnableRaisingEvents = true;
		}
		catch (Exception ex) when (((ex is IOException || ex is UnauthorizedAccessException || ex is ArgumentException || ex is Win32Exception) ? 1 : 0) != 0)
		{
			Interlocked.Exchange(ref _directoryWatcher, null)?.Dispose();
		}
		_localRefreshTimer.Interval = ((_directoryWatcher == null) ? 20000 : 15000);
		_nextWatchCheck = Environment.TickCount64 + _localRefreshTimer.Interval;
		_localRefreshTimer.Start();
		return _directoryWatcher != null;
	}

	private void StopDirectoryWatch(bool cancelRead = true)
	{
		if (cancelRead)
		{
			_localRead?.Cancel();
			_localRead = null;
			_navigating = false;
			_pendingSelection = null;
		}
		_localRefreshTimer.Stop();
		Interlocked.Exchange(ref _directoryWatcher, null)?.Dispose();
		_watchedPath = string.Empty;
		Interlocked.Exchange(ref _lastLocalChange, 0L);
		Interlocked.Exchange(ref _watchFailed, 0);
	}

	private void OnLocalChange(object sender, FileSystemEventArgs args)
	{
		if (sender == Volatile.Read(in _directoryWatcher) && Interlocked.Exchange(ref _lastLocalChange, Environment.TickCount64) == 0L)
		{
			WakeLocalRefresh();
		}
	}

	private void WakeLocalRefresh()
	{
		if (!base.IsHandleCreated || Interlocked.Exchange(ref _watchWakePosted, 1) != 0)
		{
			return;
		}
		try
		{
			BeginInvoke(delegate
			{
				Interlocked.Exchange(ref _watchWakePosted, 0);
				if (!base.IsDisposed && !base.Disposing && _localRefreshTimer.Enabled && (Interlocked.Read(in _lastLocalChange) != 0L || Volatile.Read(in _watchFailed) != 0))
				{
					_localRefreshTimer.Interval = 250;
				}
			});
		}
		catch (InvalidOperationException)
		{
			Interlocked.Exchange(ref _watchWakePosted, 0);
		}
	}

	private async void RefreshLocalChanges()
	{
		if (_isFtpMode || _isSearchMode || _isArchiveMode || _localRead != null || Control.MouseButtons != MouseButtons.None || _grid.IsCurrentCellInEditMode)
		{
			return;
		}
		long tickCount = Environment.TickCount64;
		long num = Interlocked.Read(in _lastLocalChange);
		bool num2 = Interlocked.Exchange(ref _watchFailed, 0) != 0;
		if (num2)
		{
			Interlocked.Exchange(ref _directoryWatcher, null)?.Dispose();
		}
		if (num2 || (num != 0L && (tickCount - num >= 200 || tickCount - _lastLocalRefresh >= 1500)))
		{
			ReadLocalList(CurrentPath, preserveState: true);
		}
		else
		{
			if (num != 0L)
			{
				return;
			}
			FileSystemWatcher watcher = _directoryWatcher;
			int num3 = ((watcher == null) ? 20000 : 15000);
			_localRefreshTimer.Interval = num3;
			if (tickCount < _nextWatchCheck || _checkingWatchedDirectory)
			{
				return;
			}
			_nextWatchCheck = tickCount + num3;
			string path = CurrentPath;
			if (watcher != null)
			{
				_checkingWatchedDirectory = true;
				bool flag;
				try
				{
					flag = await Task.Run(() => Directory.Exists(path));
				}
				finally
				{
					_checkingWatchedDirectory = false;
				}
				if (base.IsDisposed || base.Disposing || watcher != _directoryWatcher || _localRead != null || !string.Equals(path, CurrentPath, StringComparison.OrdinalIgnoreCase) || flag)
				{
					return;
				}
				Interlocked.Exchange(ref _directoryWatcher, null)?.Dispose();
			}
			ReadLocalList(path, preserveState: true);
		}
	}

	private async void ReadLocalList(string path, bool preserveState, string? selectPath = null)
	{
		if (string.IsNullOrWhiteSpace(path))
		{
			return;
		}
		if (preserveState && _localRead != null)
		{
			RequestLocalRefresh();
			return;
		}
		_localRead?.Cancel();
		CancellationTokenSource request = new CancellationTokenSource();
		try
		{
			_localRead = request;
			_navigating = !preserveState;
			if (!preserveState)
			{
				_pendingSelection = selectPath;
			}
			if (preserveState)
			{
				Interlocked.Exchange(ref _lastLocalChange, 0L);
				_lastLocalRefresh = Environment.TickCount64;
			}
			else
			{
				_statusLabel.Text = "Чтение папки…";
			}
			try
			{
				string sortColumn = _sortColumn;
				bool sortAscending = _sortAscending;
				DirectorySnapshot directorySnapshot = await Task.Run(() => ReadDirectory(path, preserveState, sortColumn, sortAscending, request.Token));
				if (base.IsDisposed || base.Disposing || request != _localRead)
				{
					return;
				}
				if (!preserveState)
				{
					if (_isFtpMode)
					{
						this.FtpDisconnectRequested?.Invoke(this, EventArgs.Empty);
						ExitFtpMode();
					}
					ExitSearchMode();
					ExitArchiveMode();
				}
				bool flag = !string.Equals(CurrentPath, directorySnapshot.Path, StringComparison.OrdinalIgnoreCase);
				if (flag)
				{
					_markedPaths.Clear();
				}
				CurrentPath = directorySnapshot.Path;
				_lastLocalPath = directorySnapshot.Path;
				if (StartDirectoryWatch())
				{
					RequestLocalRefresh();
				}
				List<FileSystemEntry> loaded = ((sortColumn == _sortColumn && sortAscending == _sortAscending) ? directorySnapshot.Entries : SortEntries(directorySnapshot.Entries));
				_applyingLocalRows = true;
				try
				{
					ApplyLocalSnapshot(loaded, preserveState && !flag);
					string text = _pendingSelection ?? directorySnapshot.SelectPath;
					if (text != null && SelectPathCore(text, focusList: false))
					{
						_pendingSelection = null;
					}
					else if (!preserveState || flag)
					{
						SelectFirstRow();
					}
				}
				finally
				{
					_applyingLocalRows = false;
				}
				if (!preserveState || flag || !_pathBox.Focused)
				{
					_pathBox.Text = CurrentPath;
				}
				UpdateDriveSelection();
				_spaceLabel.Text = directorySnapshot.Space;
				UpdateStatus(directorySnapshot.Warning);
				ScheduleFillColumnsToGridWidth(force: false);
				if (!preserveState || flag)
				{
					this.PathChanged?.Invoke(this, EventArgs.Empty);
				}
			}
			catch (OperationCanceledException) when (request.IsCancellationRequested)
			{
			}
			catch (Exception ex2) when (((ex2 is IOException || ex2 is UnauthorizedAccessException || ex2 is ArgumentException || ex2 is NotSupportedException) ? 1 : 0) != 0)
			{
				if (request == _localRead && !base.IsDisposed && !base.Disposing)
				{
					if (preserveState)
					{
						UpdateStatus("Не удалось обновить папку. " + ex2.Message);
						return;
					}
					UpdateDriveSelection();
					UpdateStatus(null);
					MessageBox.Show(this, ex2.Message, "Переход", MessageBoxButtons.OK, MessageBoxIcon.Exclamation);
				}
			}
			finally
			{
				if (request == _localRead)
				{
					_localRead = null;
					_navigating = false;
					if (Interlocked.Read(in _lastLocalChange) == 0L)
					{
						_pendingSelection = null;
					}
				}
			}
		}
		finally
		{
			if (request != null)
			{
				((IDisposable)request).Dispose();
			}
		}
	}

	private static DirectorySnapshot ReadDirectory(string path, bool preserveState, string sortColumn, bool sortAscending, CancellationToken token)
	{
		string text = Path.GetFullPath(path);
		string selectPath = null;
		try
		{
			if ((File.GetAttributes(text) & FileAttributes.Directory) == 0)
			{
				selectPath = text;
				text = Path.GetDirectoryName(text);
			}
		}
		catch (IOException) when (preserveState)
		{
			for (DirectoryInfo parent = Directory.GetParent(text); parent != null; parent = parent.Parent)
			{
				token.ThrowIfCancellationRequested();
				if (Directory.Exists(parent.FullName))
				{
					text = parent.FullName;
					break;
				}
			}
		}
		token.ThrowIfCancellationRequested();
		DirectoryInfo directoryInfo = new DirectoryInfo(text);
		List<FileSystemEntry> list = new List<FileSystemEntry>();
		DirectoryInfo parent2 = directoryInfo.Parent;
		if (parent2 != null)
		{
			list.Add(new FileSystemEntry("[..]", parent2.FullName, isDirectory: true, isParent: true, null, DateTime.MinValue, FileAttributes.Directory));
		}
		string text2 = null;
		foreach (FileSystemInfo item in directoryInfo.EnumerateFileSystemInfos())
		{
			token.ThrowIfCancellationRequested();
			try
			{
				FileAttributes attributes = item.Attributes;
				bool isDirectory = (attributes & FileAttributes.Directory) != 0;
				list.Add(new FileSystemEntry(item.Name, item.FullName, isDirectory, isParent: false, (item is FileInfo fileInfo) ? new long?(fileInfo.Length) : ((long?)null), item.LastWriteTime, attributes));
			}
			catch (Exception ex2) when (((ex2 is IOException || ex2 is UnauthorizedAccessException) ? 1 : 0) != 0)
			{
				if (text2 == null)
				{
					text2 = "Часть элементов не прочитана: " + ex2.Message;
				}
			}
		}
		token.ThrowIfCancellationRequested();
		return new DirectorySnapshot(text, selectPath, SortEntries(list, sortColumn, sortAscending), ReadDriveSpace(text), text2);
	}

	private void ApplyLocalSnapshot(List<FileSystemEntry> loaded, bool preserveState)
	{
		string focusedPath = ((!preserveState) ? null : FocusedEntry?.FullPath);
		int value = _grid.CurrentRow?.Index ?? 0;
		int firstDisplayedScrollingRowIndex = _grid.FirstDisplayedScrollingRowIndex;
		string topPath = ((firstDisplayedScrollingRowIndex >= 0 && _grid.Rows[firstDisplayedScrollingRowIndex].DataBoundItem is FileSystemEntry fileSystemEntry) ? fileSystemEntry.FullPath : null);
		HashSet<string> selectedPaths = (preserveState ? (from DataGridViewRow row in _grid.SelectedRows
			select (row.DataBoundItem as FileSystemEntry)?.FullPath).ToHashSet<string>(StringComparer.OrdinalIgnoreCase) : new HashSet<string>());
		if (preserveState)
		{
			Dictionary<string, FileSystemEntry> dictionary = _entries.ToDictionary<FileSystemEntry, string>((FileSystemEntry entry) => entry.FullPath, StringComparer.Ordinal);
			for (int num = 0; num < loaded.Count; num++)
			{
				FileSystemEntry fileSystemEntry2 = loaded[num];
				if (dictionary.TryGetValue(fileSystemEntry2.FullPath, out var value2) && fileSystemEntry2.IsDirectory == value2.IsDirectory && fileSystemEntry2.IsParent == value2.IsParent && fileSystemEntry2.Modified == value2.Modified && fileSystemEntry2.Attributes == value2.Attributes && (fileSystemEntry2.IsDirectory || fileSystemEntry2.Size == value2.Size))
				{
					loaded[num] = value2;
				}
			}
			if (_entries.SequenceEqual(loaded))
			{
				return;
			}
		}
		if (!preserveState || !ApplySmallRowChanges(loaded))
		{
			_entries.RaiseListChangedEvents = false;
			try
			{
				_entries.Clear();
				foreach (FileSystemEntry item in loaded)
				{
					_entries.Add(item);
				}
			}
			finally
			{
				_entries.RaiseListChangedEvents = true;
			}
			_entries.ResetBindings();
		}
		_markedPaths.IntersectWith(from entry in loaded
			where !entry.IsParent
			select entry.FullPath);
		if (!preserveState || _grid.Rows.Count <= 0)
		{
			return;
		}
		int num2 = loaded.FindIndex((FileSystemEntry entry) => string.Equals(entry.FullPath, focusedPath, StringComparison.OrdinalIgnoreCase));
		if (num2 < 0 && selectedPaths.Count > 1)
		{
			num2 = loaded.FindIndex((FileSystemEntry entry) => selectedPaths.Contains(entry.FullPath));
		}
		SelectRow((num2 >= 0) ? num2 : Math.Clamp(value, 0, _grid.Rows.Count - 1));
		if (selectedPaths.Count > 1)
		{
			_grid.ClearSelection();
			foreach (DataGridViewRow item2 in (IEnumerable)_grid.Rows)
			{
				if (item2.DataBoundItem is FileSystemEntry fileSystemEntry3 && selectedPaths.Contains(fileSystemEntry3.FullPath))
				{
					item2.Selected = true;
				}
			}
		}
		int num3 = loaded.FindIndex((FileSystemEntry entry) => string.Equals(entry.FullPath, topPath, StringComparison.OrdinalIgnoreCase));
		if (num3 >= 0)
		{
			try
			{
				_grid.FirstDisplayedScrollingRowIndex = num3;
			}
			catch (InvalidOperationException)
			{
			}
		}
	}

	private bool ApplySmallRowChanges(List<FileSystemEntry> loaded)
	{
		HashSet<FileSystemEntry> existing = new HashSet<FileSystemEntry>(_entries);
		HashSet<FileSystemEntry> desired = new HashSet<FileSystemEntry>(loaded);
		int[] array = (from tuple2 in _entries.Select((FileSystemEntry entry, int item2) => (entry: entry, index: item2))
			where !desired.Contains(tuple2.entry)
			select tuple2.index).ToArray();
		(FileSystemEntry, int)[] array2 = (from tuple2 in loaded.Select((FileSystemEntry entry, int item2) => (entry: entry, index: item2))
			where !existing.Contains(tuple2.entry)
			select tuple2).ToArray();
		if (array.Length + array2.Length > 12 || !_entries.Where(desired.Contains).SequenceEqual(loaded.Where(existing.Contains)))
		{
			return false;
		}
		for (int num = array.Length - 1; num >= 0; num--)
		{
			_entries.RemoveAt(array[num]);
		}
		(FileSystemEntry, int)[] array3 = array2;
		for (int num2 = 0; num2 < array3.Length; num2++)
		{
			var (item, index) = array3[num2];
			_entries.Insert(index, item);
		}
		return true;
	}

	public void FocusList()
	{
		_grid.Focus();
		if (_grid.CurrentCell == null && _grid.Rows.Count > 0)
		{
			SelectFirstRow();
		}
	}

	public void SelectAllItems()
	{
		FocusList();
		foreach (FileSystemEntry item in _entries.Where((FileSystemEntry entry) => !entry.IsParent))
		{
			_markedPaths.Add(item.FullPath);
		}
		_grid.Invalidate();
		UpdateStatus(null);
	}

	public void ClearSelection()
	{
		_markedPaths.Clear();
		_grid.ClearSelection();
		_grid.Invalidate();
		UpdateStatus(null);
	}

	private void SelectFirstRow()
	{
		if (_grid.Rows.Count > 0)
		{
			SelectRow(0);
		}
	}

	private void SelectRow(int index)
	{
		if (index < 0 || index >= _grid.Rows.Count)
		{
			return;
		}
		_grid.ClearSelection();
		_grid.CurrentCell = _grid.Rows[index].Cells["DisplayName"];
		_grid.Rows[index].Selected = true;
		try
		{
			_grid.FirstDisplayedScrollingRowIndex = index;
		}
		catch
		{
		}
	}

	public int MarkByPattern(string pattern, bool mark)
	{
		Func<string, bool> matcher = CreateSelectionMatcher(pattern);
		int num = 0;
		foreach (FileSystemEntry item in _entries.Where((FileSystemEntry entry) => !entry.IsParent && matcher(entry.Name)))
		{
			if (mark)
			{
				if (_markedPaths.Add(item.FullPath))
				{
					num++;
				}
			}
			else if (_markedPaths.Remove(item.FullPath))
			{
				num++;
			}
		}
		FocusList();
		_grid.Invalidate();
		UpdateStatus(null);
		return num;
	}

	public bool SelectPath(string path)
	{
		if (_localRead != null)
		{
			_pendingSelection = path;
			if (_navigating)
			{
				return true;
			}
		}
		if (!SelectPathCore(path, focusList: true))
		{
			return _localRead != null;
		}
		return true;
	}

	private bool SelectPathCore(string path, bool focusList)
	{
		string text = NormalizeSelectionPath(path);
		string entryNameFromPath = GetEntryNameFromPath(text);
		if (string.IsNullOrWhiteSpace(entryNameFromPath))
		{
			return false;
		}
		for (int i = 0; i < _grid.Rows.Count; i++)
		{
			if (_grid.Rows[i].DataBoundItem is FileSystemEntry fileSystemEntry && (string.Equals(NormalizeSelectionPath(fileSystemEntry.FullPath), text, StringComparison.OrdinalIgnoreCase) || string.Equals(fileSystemEntry.Name, entryNameFromPath, StringComparison.OrdinalIgnoreCase)))
			{
				SelectRow(i);
				if (focusList)
				{
					FocusList();
				}
				return true;
			}
		}
		return false;
	}

	private static string NormalizeSelectionPath(string path)
	{
		string text = path.Trim();
		if (text.Contains('/', StringComparison.Ordinal))
		{
			return text.Replace('\\', '/').TrimEnd('/');
		}
		try
		{
			return Path.GetFullPath(text).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
		}
		catch
		{
			return text.Replace('\\', '/').TrimEnd('/');
		}
	}

	private static string GetEntryNameFromPath(string path)
	{
		string text = path.TrimEnd('\\', '/');
		int num = Math.Max(text.LastIndexOf('\\'), text.LastIndexOf('/'));
		if (num < 0)
		{
			return text;
		}
		string text2 = text;
		int num2 = num + 1;
		return text2.Substring(num2, text2.Length - num2);
	}

	public void OpenFocusedEntry()
	{
		FileSystemEntry focusedEntry = FocusedEntry;
		if (focusedEntry == null)
		{
			return;
		}
		if (_isFtpMode)
		{
			this.FtpEntryOpenRequested?.Invoke(this, new FilePanelEntryEventArgs(focusedEntry));
			return;
		}
		if (_isArchiveMode)
		{
			OpenArchiveEntry(focusedEntry);
			return;
		}
		if (focusedEntry.IsDirectory)
		{
			if (focusedEntry.IsParent)
			{
				NavigateUp();
			}
			else
			{
				LoadPath(focusedEntry.FullPath);
			}
			return;
		}
		try
		{
			if (FileOperations.IsArchiveFile(focusedEntry.FullPath))
			{
				LoadArchive(focusedEntry.FullPath);
				return;
			}
			Process.Start(new ProcessStartInfo(focusedEntry.FullPath)
			{
				UseShellExecute = true
			});
		}
		catch (Exception ex)
		{
			MessageBox.Show(this, ex.Message, "Открытие файла", MessageBoxButtons.OK, MessageBoxIcon.Hand);
		}
	}

	public void ShowFavoritesMenu()
	{
		ActivatePanel();
		Point screenLocation = _favoritesButton.PointToScreen(new Point(0, _favoritesButton.Height));
		this.FavoritesMenuRequested?.Invoke(this, new FilePanelFavoritesMenuEventArgs(screenLocation));
	}

	public void EnterFocusedDirectory()
	{
		if (_isFtpMode)
		{
			FileSystemEntry focusedEntry = FocusedEntry;
			if (focusedEntry != null && focusedEntry.IsDirectory)
			{
				this.FtpEntryOpenRequested?.Invoke(this, new FilePanelEntryEventArgs(focusedEntry));
			}
			return;
		}
		if (_isArchiveMode)
		{
			FileSystemEntry focusedEntry2 = FocusedEntry;
			if (focusedEntry2 != null && focusedEntry2.IsDirectory)
			{
				OpenArchiveEntry(focusedEntry2);
			}
			return;
		}
		FileSystemEntry focusedEntry3 = FocusedEntry;
		if (focusedEntry3 != null && focusedEntry3.IsDirectory)
		{
			if (focusedEntry3.IsParent)
			{
				NavigateUp();
			}
			else
			{
				LoadPath(focusedEntry3.FullPath);
			}
		}
	}

	public void NavigateUp()
	{
		if (_isFtpMode)
		{
			this.FtpPathRequested?.Invoke(this, new FilePanelPathEventArgs(FtpClientSession.ParentRemotePath(CurrentPath)));
			return;
		}
		if (_isArchiveMode)
		{
			NavigateArchiveUp();
			return;
		}
		if (_isSearchMode)
		{
			LoadPath(CurrentPath);
			return;
		}
		DirectoryInfo parent = Directory.GetParent(CurrentPath);
		if (parent != null)
		{
			string currentPath = CurrentPath;
			LoadPath(parent.FullName, currentPath);
		}
	}

	private void OpenArchiveEntry(FileSystemEntry entry)
	{
		if (!entry.IsDirectory)
		{
			MessageBox.Show(this, "Файл из ZIP можно распаковать в соседнюю панель клавишей F5.", "ZIP", MessageBoxButtons.OK, MessageBoxIcon.Asterisk);
		}
		else if (entry.IsParent)
		{
			NavigateArchiveUp();
		}
		else
		{
			LoadArchivePath(_archivePath, entry.ArchiveEntryPath, null);
		}
	}

	private void NavigateArchiveUp()
	{
		if (!_isArchiveMode)
		{
			return;
		}
		if (string.IsNullOrWhiteSpace(_archiveInternalPath))
		{
			string archivePath = _archivePath;
			string directoryName = Path.GetDirectoryName(archivePath);
			if (!string.IsNullOrWhiteSpace(directoryName))
			{
				LoadPath(directoryName, archivePath);
			}
		}
		else
		{
			string archiveInternalPath = _archiveInternalPath;
			string internalPath = FileOperations.ParentArchiveEntryPath(archiveInternalPath);
			LoadArchivePath(_archivePath, internalPath, archiveInternalPath);
		}
	}

	private static string NormalizeArchivePanelPath(string path)
	{
		List<string> list = new List<string>();
		string[] array = path.Replace('\\', '/').Split('/', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
		foreach (string text in array)
		{
			if (text == ".")
			{
				continue;
			}
			if (text == "..")
			{
				if (list.Count > 0)
				{
					list.RemoveAt(list.Count - 1);
				}
			}
			else
			{
				list.Add(text);
			}
		}
		return string.Join('/', list);
	}

	public void ToggleFocusedSelectionAndMoveNext()
	{
		FocusList();
		if (_grid.CurrentRow != null && _grid.Rows.Count != 0)
		{
			DataGridViewRow currentRow = _grid.CurrentRow;
			if (currentRow.DataBoundItem is FileSystemEntry { IsParent: false } fileSystemEntry)
			{
				ToggleEntrySelection(fileSystemEntry);
			}
			int num = Math.Min(currentRow.Index + 1, _grid.Rows.Count - 1);
			if (num != currentRow.Index)
			{
				_grid.CurrentCell = _grid.Rows[num].Cells["DisplayName"];
			}
			_grid.ClearSelection();
			if (_grid.CurrentRow != null)
			{
				_grid.CurrentRow.Selected = true;
			}
			_grid.Invalidate();
			UpdateStatus(null);
		}
	}

	public async Task ToggleFocusedSelectionAndCalculateDirectorySizeAsync()
	{
		FocusList();
		if (_grid.CurrentRow == null || _grid.Rows.Count == 0)
		{
			return;
		}
		int index = _grid.CurrentRow.Index;
		object dataBoundItem = _grid.CurrentRow.DataBoundItem;
		if (!(dataBoundItem is FileSystemEntry { IsParent: false } entry))
		{
			return;
		}
		ToggleEntrySelection(entry);
		_grid.ClearSelection();
		_grid.Rows[index].Selected = true;
		_grid.InvalidateRow(index);
		UpdateStatus(null);
		if (!entry.IsDirectory || entry.Size.HasValue || !Directory.Exists(entry.FullPath))
		{
			return;
		}
		_statusLabel.Text = "считаю размер: " + entry.Name;
		string path = entry.FullPath;
		long size = await Task.Run(() => CountDirectoryBytes(path));
		if (!base.IsDisposed && !base.Disposing)
		{
			int num = _entries.IndexOf(entry);
			if (num >= 0)
			{
				entry.SetSize(size);
				_entries.ResetItem(num);
				_grid.InvalidateRow(num);
				UpdateStatus(null);
			}
		}
	}

	public void MarkActive(bool active)
	{
		_isActivePanel = active;
		BackColor = (active ? _activePanelBackgroundColor : _preset?.PanelColor ?? SystemColors.Control);
		_pathBox.BackColor = (active ? _activePathBackgroundColor : _preset?.InputColor ?? SystemColors.Window);
		ApplySelectionColors();
		_grid.Invalidate();
	}

	private void ApplySelectionColors()
	{
		_grid.DefaultCellStyle.SelectionBackColor = (_isActivePanel ? _selectedBackgroundColor : _listBackgroundColor);
		_grid.DefaultCellStyle.SelectionForeColor = (_isActivePanel ? _selectedTextColor : _fileTextColor);
	}

	private void ScheduleFillColumnsToGridWidth(bool force)
	{
		if (_fillingColumnWidths || base.IsDisposed || base.Disposing)
		{
			return;
		}
		if (!base.IsHandleCreated)
		{
			FillColumnsToGridWidth(force);
			return;
		}
		_forcePendingColumnFill |= force;
		if (_columnFillPending)
		{
			return;
		}
		_columnFillPending = true;
		BeginInvoke(delegate
		{
			_columnFillPending = false;
			bool forcePendingColumnFill = _forcePendingColumnFill;
			_forcePendingColumnFill = false;
			if (!base.IsDisposed && !base.Disposing)
			{
				FillColumnsToGridWidth(forcePendingColumnFill);
			}
		});
	}

	private void FillColumnsToGridWidth(bool force, DataGridViewColumn? resizedColumn = null)
	{
		if (_fillingColumnWidths || _grid.Columns.Count == 0)
		{
			return;
		}
		int columnFillWidth = GetColumnFillWidth();
		if (columnFillWidth <= 0 || (!force && columnFillWidth == _lastColumnFillWidth))
		{
			return;
		}
		List<DataGridViewColumn> list = (from DataGridViewColumn column in _grid.Columns
			where column.Visible
			select column).ToList();
		List<DataGridViewColumn> list2 = list.Where((DataGridViewColumn column) => column.Resizable != DataGridViewTriState.False && column.Name != "IconColumn" && column != resizedColumn).ToList();
		if (list2.Count == 0)
		{
			return;
		}
		int num = list.Except(list2).Sum((DataGridViewColumn column) => column.Width);
		int num2 = columnFillWidth - num;
		int num3 = ((IEnumerable<DataGridViewColumn>)list2).Sum((Func<DataGridViewColumn, int>)GetColumnMinimumWidth);
		if (num2 < num3)
		{
			num2 = num3;
		}
		if (list2.Sum((DataGridViewColumn column) => column.Width) <= 0)
		{
			return;
		}
		int[] array = ScaleColumnWidths(list2, num2);
		_fillingColumnWidths = true;
		try
		{
			for (int num4 = 0; num4 < list2.Count; num4++)
			{
				if (list2[num4].Width != array[num4])
				{
					list2[num4].Width = array[num4];
				}
			}
			_lastColumnFillWidth = columnFillWidth;
		}
		finally
		{
			_fillingColumnWidths = false;
		}
	}

	private int GetColumnFillWidth()
	{
		int num = _grid.ClientSize.Width;
		if (num <= 0)
		{
			num = _grid.Width;
		}
		if (IsVerticalScrollBarVisible())
		{
			num -= SystemInformation.VerticalScrollBarWidth;
		}
		return Math.Max(0, num - 2);
	}

	private bool IsVerticalScrollBarVisible()
	{
		return _grid.Controls.OfType<VScrollBar>().Any((VScrollBar scrollBar) => scrollBar.Visible);
	}

	private static int[] ScaleColumnWidths(IReadOnlyList<DataGridViewColumn> columns, int targetWidth)
	{
		int[] array = new int[columns.Count];
		int num = columns.Sum((DataGridViewColumn column) => Math.Max(1, column.Width));
		int num2 = 0;
		for (int num3 = 0; num3 < columns.Count; num3++)
		{
			int columnMinimumWidth = GetColumnMinimumWidth(columns[num3]);
			int val = ((num3 == columns.Count - 1) ? (targetWidth - num2) : ((int)Math.Round((double)(columns[num3].Width * targetWidth) / (double)num)));
			array[num3] = Math.Max(columnMinimumWidth, val);
			num2 += array[num3];
		}
		BalanceScaledColumnWidths(columns, array, targetWidth);
		return array;
	}

	private static void BalanceScaledColumnWidths(IReadOnlyList<DataGridViewColumn> columns, int[] widths, int targetWidth)
	{
		int num = targetWidth - widths.Sum();
		while (num != 0)
		{
			bool flag = false;
			for (int i = 0; i < widths.Length; i++)
			{
				if (num == 0)
				{
					break;
				}
				int columnMinimumWidth = GetColumnMinimumWidth(columns[i]);
				if (num > 0)
				{
					widths[i]++;
					num--;
					flag = true;
				}
				else if (widths[i] > columnMinimumWidth)
				{
					widths[i]--;
					num++;
					flag = true;
				}
			}
			if (!flag)
			{
				break;
			}
		}
	}

	private static int GetColumnMinimumWidth(DataGridViewColumn column)
	{
		return Math.Max(24, column.MinimumWidth);
	}

	private void ToggleEntrySelection(FileSystemEntry entry)
	{
		if (!_markedPaths.Add(entry.FullPath))
		{
			_markedPaths.Remove(entry.FullPath);
		}
	}

	private void InitializeUi()
	{
		base.AutoScaleMode = AutoScaleMode.Dpi;
		Dock = DockStyle.Fill;
		Font = new Font("Segoe UI", 9f, FontStyle.Regular, GraphicsUnit.Point);
		TableLayoutPanel tableLayoutPanel = new TableLayoutPanel
		{
			Dock = DockStyle.Fill,
			ColumnCount = 1,
			RowCount = 4,
			Padding = new Padding(2)
		};
		tableLayoutPanel.RowStyles.Add(new RowStyle(SizeType.Absolute, 38f));
		tableLayoutPanel.RowStyles.Add(new RowStyle(SizeType.Absolute, 36f));
		tableLayoutPanel.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));
		tableLayoutPanel.RowStyles.Add(new RowStyle(SizeType.Absolute, 32f));
		TableLayoutPanel tableLayoutPanel2 = new TableLayoutPanel
		{
			Dock = DockStyle.Fill,
			ColumnCount = 2,
			Margin = Padding.Empty
		};
		tableLayoutPanel2.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 230f));
		tableLayoutPanel2.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
		_driveBox.DropDownStyle = ComboBoxStyle.DropDownList;
		_driveBox.Dock = DockStyle.Fill;
		_driveBox.Margin = new Padding(0, 4, 8, 4);
		_driveBox.SelectedIndexChanged += delegate
		{
			if (!_loadingDrives && _driveBox.SelectedItem is DriveItem driveItem)
			{
				LoadPath(driveItem.Root);
			}
		};
		_driveBox.DropDown += delegate
		{
			ReloadDrives();
		};
		_driveBox.Enter += delegate
		{
			ActivatePanel();
		};
		tableLayoutPanel2.Controls.Add(_driveBox, 0, 0);
		_spaceLabel.Dock = DockStyle.Fill;
		_spaceLabel.Margin = new Padding(0, 4, 0, 4);
		_spaceLabel.TextAlign = ContentAlignment.MiddleLeft;
		_spaceLabel.AutoEllipsis = true;
		tableLayoutPanel2.Controls.Add(_spaceLabel, 1, 0);
		TableLayoutPanel tableLayoutPanel3 = new TableLayoutPanel
		{
			Dock = DockStyle.Fill,
			ColumnCount = 3,
			RowCount = 1,
			Margin = Padding.Empty
		};
		tableLayoutPanel3.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 28f));
		tableLayoutPanel3.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 22f));
		tableLayoutPanel3.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
		_favoritesButton.Text = "*";
		_favoritesButton.Dock = DockStyle.Fill;
		_favoritesButton.Margin = new Padding(0, 2, 1, 4);
		_favoritesButton.FlatStyle = FlatStyle.System;
		_favoritesButton.Click += delegate
		{
			ShowFavoritesMenu();
		};
		_favoritesButton.Enter += delegate
		{
			ActivatePanel();
		};
		tableLayoutPanel3.Controls.Add(_favoritesButton, 0, 0);
		_favoritesDropButton.Text = "v";
		_favoritesDropButton.Dock = DockStyle.Fill;
		_favoritesDropButton.Margin = new Padding(0, 2, 3, 4);
		_favoritesDropButton.FlatStyle = FlatStyle.System;
		_favoritesDropButton.Click += delegate
		{
			ShowFavoritesMenu();
		};
		_favoritesDropButton.Enter += delegate
		{
			ActivatePanel();
		};
		tableLayoutPanel3.Controls.Add(_favoritesDropButton, 1, 0);
		_pathBox.Dock = DockStyle.Fill;
		_pathBox.Margin = new Padding(0, 2, 0, 4);
		_pathBox.BorderStyle = BorderStyle.FixedSingle;
		_pathBox.KeyDown += delegate(object? _, KeyEventArgs args)
		{
			if (args.KeyCode == Keys.Return)
			{
				args.SuppressKeyPress = true;
				if (_isFtpMode)
				{
					this.FtpPathRequested?.Invoke(this, new FilePanelPathEventArgs(_pathBox.Text));
				}
				else if (_isArchiveMode || _isSearchMode)
				{
					LoadPath(CurrentPath);
				}
				else
				{
					LoadPath(_pathBox.Text);
				}
			}
		};
		_pathBox.Enter += delegate
		{
			ActivatePanel();
		};
		tableLayoutPanel3.Controls.Add(_pathBox, 2, 0);
		_grid.Dock = DockStyle.Fill;
		_grid.AllowDrop = true;
		_grid.AutoGenerateColumns = false;
		_grid.AllowUserToAddRows = false;
		_grid.AllowUserToDeleteRows = false;
		_grid.AllowUserToResizeColumns = true;
		_grid.AllowUserToResizeRows = false;
		_grid.AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.None;
		_grid.BackgroundColor = SystemColors.Window;
		_grid.BorderStyle = BorderStyle.FixedSingle;
		_grid.CellBorderStyle = DataGridViewCellBorderStyle.None;
		_grid.ColumnHeadersHeightSizeMode = DataGridViewColumnHeadersHeightSizeMode.DisableResizing;
		_grid.ColumnHeadersHeight = 32;
		_grid.DataSource = _entries;
		_grid.DefaultCellStyle = new DataGridViewCellStyle
		{
			Font = new Font("Segoe UI", 9.75f, FontStyle.Regular, GraphicsUnit.Point),
			Padding = new Padding(0),
			SelectionBackColor = SystemColors.Highlight,
			SelectionForeColor = SystemColors.HighlightText
		};
		_grid.ColumnHeadersDefaultCellStyle = new DataGridViewCellStyle
		{
			Font = new Font("Segoe UI", 9.75f, FontStyle.Regular, GraphicsUnit.Point),
			Padding = new Padding(0)
		};
		_grid.EditMode = DataGridViewEditMode.EditProgrammatically;
		_grid.MultiSelect = true;
		_grid.ReadOnly = true;
		_grid.RowHeadersVisible = false;
		_grid.RowTemplate.Height = 30;
		_grid.ScrollBars = ScrollBars.Both;
		_grid.SelectionMode = DataGridViewSelectionMode.FullRowSelect;
		_grid.ShowCellToolTips = false;
		_grid.StandardTab = true;
		_grid.Columns.Add(new DataGridViewImageColumn
		{
			DefaultCellStyle = new DataGridViewCellStyle
			{
				NullValue = null
			},
			HeaderText = string.Empty,
			Name = "IconColumn",
			Width = 26,
			Resizable = DataGridViewTriState.False,
			ImageLayout = DataGridViewImageCellLayout.Normal,
			SortMode = DataGridViewColumnSortMode.NotSortable
		});
		_grid.Columns.Add(new DataGridViewTextBoxColumn
		{
			DataPropertyName = "DisplayName",
			HeaderText = "Имя",
			Name = "DisplayName",
			MinimumWidth = 180,
			Width = 420,
			Resizable = DataGridViewTriState.True
		});
		_grid.Columns.Add(new DataGridViewTextBoxColumn
		{
			DataPropertyName = "TypeText",
			HeaderText = "Тип",
			Name = "TypeText",
			Width = 76,
			Resizable = DataGridViewTriState.True
		});
		_grid.Columns.Add(new DataGridViewTextBoxColumn
		{
			DataPropertyName = "SizeText",
			HeaderText = "Размер",
			Name = "SizeText",
			Width = 96,
			Resizable = DataGridViewTriState.True,
			DefaultCellStyle = new DataGridViewCellStyle
			{
				Alignment = DataGridViewContentAlignment.MiddleRight,
				Padding = new Padding(0)
			}
		});
		_grid.Columns.Add(new DataGridViewTextBoxColumn
		{
			DataPropertyName = "DateText",
			HeaderText = "Дата",
			Name = "DateText",
			Width = 112,
			Resizable = DataGridViewTriState.True
		});
		_grid.Columns.Add(new DataGridViewTextBoxColumn
		{
			DataPropertyName = "AttributesText",
			HeaderText = "Атрибуты",
			Name = "AttributesText",
			Width = 64,
			Resizable = DataGridViewTriState.True
		});
		_grid.SizeChanged += delegate
		{
			ScheduleFillColumnsToGridWidth(force: false);
		};
		_grid.ColumnWidthChanged += delegate(object? _, DataGridViewColumnEventArgs args)
		{
			if (!_fillingColumnWidths && args.Column.Name != "IconColumn")
			{
				FillColumnsToGridWidth(force: true, args.Column);
			}
		};
		_grid.CellDoubleClick += delegate(object? _, DataGridViewCellEventArgs args)
		{
			ResetSlowRenameClick();
			if (args.RowIndex >= 0)
			{
				OpenFocusedEntry();
			}
		};
		_grid.CellMouseClick += delegate(object? _, DataGridViewCellMouseEventArgs args)
		{
			HandleGridCellMouseClick(args);
		};
		_grid.CellPainting += PaintFileIcon;
		_grid.CellFormatting += delegate(object? _, DataGridViewCellFormattingEventArgs args)
		{
			if (args.RowIndex >= 0 && args.CellStyle != null && _grid.Rows[args.RowIndex].DataBoundItem is FileSystemEntry fileSystemEntry)
			{
				bool flag = !fileSystemEntry.IsParent && _markedPaths.Contains(fileSystemEntry.FullPath);
				Color color = (flag ? _markedTextColor : (fileSystemEntry.IsDirectory ? _folderTextColor : _fileTextColor));
				args.CellStyle.Font = (fileSystemEntry.IsDirectory ? _folderFont : _fileFont);
				args.CellStyle.BackColor = _listBackgroundColor;
				args.CellStyle.ForeColor = color;
				args.CellStyle.SelectionBackColor = (_isActivePanel ? _selectedBackgroundColor : _listBackgroundColor);
				args.CellStyle.SelectionForeColor = ((!_isActivePanel) ? color : (flag ? _markedTextColor : _selectedTextColor));
			}
		};
		_grid.ColumnHeaderMouseClick += delegate(object? _, DataGridViewCellMouseEventArgs args)
		{
			string name = _grid.Columns[args.ColumnIndex].Name;
			if (!(name == "IconColumn"))
			{
				if (_sortColumn == name)
				{
					_sortAscending = !_sortAscending;
				}
				else
				{
					_sortColumn = name;
					_sortAscending = true;
				}
				SortVisibleEntries();
			}
		};
		_grid.Enter += delegate
		{
			ActivatePanel();
		};
		base.MouseUp += delegate(object? _, MouseEventArgs args)
		{
			HandleMouseNavigation(args);
		};
		tableLayoutPanel.MouseUp += delegate(object? _, MouseEventArgs args)
		{
			HandleMouseNavigation(args);
		};
		tableLayoutPanel2.MouseUp += delegate(object? _, MouseEventArgs args)
		{
			HandleMouseNavigation(args);
		};
		tableLayoutPanel3.MouseUp += delegate(object? _, MouseEventArgs args)
		{
			HandleMouseNavigation(args);
		};
		_driveBox.MouseUp += delegate(object? _, MouseEventArgs args)
		{
			HandleMouseNavigation(args);
		};
		_favoritesButton.MouseUp += delegate(object? _, MouseEventArgs args)
		{
			HandleMouseNavigation(args);
		};
		_favoritesDropButton.MouseUp += delegate(object? _, MouseEventArgs args)
		{
			HandleMouseNavigation(args);
		};
		_spaceLabel.MouseUp += delegate(object? _, MouseEventArgs args)
		{
			HandleMouseNavigation(args);
		};
		_pathBox.MouseUp += delegate(object? _, MouseEventArgs args)
		{
			HandleMouseNavigation(args);
		};
		_statusLabel.MouseUp += delegate(object? _, MouseEventArgs args)
		{
			HandleMouseNavigation(args);
		};
		_grid.MouseDown += delegate(object? _, MouseEventArgs args)
		{
			ActivatePanel();
			_canStartFileDrag = false;
			if (args.Clicks >= 2)
			{
				ResetSlowRenameClick();
			}
			if (args.Button == MouseButtons.Left)
			{
				_dragStartPoint = args.Location;
				DataGridView.HitTestInfo hitTestInfo = _grid.HitTest(args.X, args.Y);
				_canStartFileDrag = !_isArchiveMode && hitTestInfo.RowIndex >= 0 && _grid.Rows[hitTestInfo.RowIndex].DataBoundItem is FileSystemEntry fileSystemEntry && !fileSystemEntry.IsParent;
			}
		};
		_grid.MouseUp += delegate(object? _, MouseEventArgs args)
		{
			_canStartFileDrag = false;
			HandleMouseNavigation(args);
		};
		_grid.MouseMove += delegate(object? _, MouseEventArgs args)
		{
			if (_canStartFileDrag && (args.Button & MouseButtons.Left) != MouseButtons.None)
			{
				Size dragSize = SystemInformation.DragSize;
				if (!new Rectangle(_dragStartPoint.X - dragSize.Width / 2, _dragStartPoint.Y - dragSize.Height / 2, dragSize.Width, dragSize.Height).Contains(args.Location))
				{
					string[] array = MarkedOrFocusedEntries.Select((FileSystemEntry entry) => entry.FullPath).ToArray();
					if (array.Length != 0)
					{
						DataObject data = new DataObject(DataFormats.FileDrop, array);
						SetPreferredDropEffect(data, DragDropEffects.Copy);
						DragDropEffects dragDropEffects = _grid.DoDragDrop(data, DragDropEffects.Copy | DragDropEffects.Move);
						if ((uint)(dragDropEffects - 1) <= 1u)
						{
							RefreshList();
						}
					}
				}
			}
		};
		RegisterDropTarget(this, useGridHitTest: false);
		RegisterDropTarget(tableLayoutPanel, useGridHitTest: false);
		RegisterDropTarget(tableLayoutPanel2, useGridHitTest: false);
		RegisterDropTarget(tableLayoutPanel3, useGridHitTest: false);
		RegisterDropTarget(_driveBox, useGridHitTest: false);
		RegisterDropTarget(_favoritesButton, useGridHitTest: false);
		RegisterDropTarget(_favoritesDropButton, useGridHitTest: false);
		RegisterDropTarget(_spaceLabel, useGridHitTest: false);
		RegisterDropTarget(_pathBox, useGridHitTest: false);
		RegisterDropTarget(_grid, useGridHitTest: true);
		RegisterDropTarget(_statusLabel, useGridHitTest: false);
		_grid.SelectionChanged += delegate
		{
			if (!_applyingLocalRows)
			{
				UpdateStatus(null);
			}
		};
		_grid.KeyDown += delegate(object? _, KeyEventArgs args)
		{
			if (args.KeyCode == Keys.Return)
			{
				args.SuppressKeyPress = true;
				OpenFocusedEntry();
			}
			else if (args.KeyCode == Keys.Insert)
			{
				args.SuppressKeyPress = true;
				ToggleFocusedSelectionAndMoveNext();
			}
			else if (args.KeyCode == Keys.Space)
			{
				args.SuppressKeyPress = true;
				_ = ToggleFocusedSelectionAndCalculateDirectorySizeAsync();
			}
		};
		_statusLabel.Dock = DockStyle.Fill;
		_statusLabel.Margin = new Padding(0, 3, 0, 3);
		_statusLabel.TextAlign = ContentAlignment.MiddleLeft;
		_statusLabel.AutoEllipsis = true;
		tableLayoutPanel.Controls.Add(tableLayoutPanel2, 0, 0);
		tableLayoutPanel.Controls.Add(tableLayoutPanel3, 0, 1);
		tableLayoutPanel.Controls.Add(_grid, 0, 2);
		tableLayoutPanel.Controls.Add(_statusLabel, 0, 3);
		base.Controls.Add(tableLayoutPanel);
	}

	private void RegisterDropTarget(Control control, bool useGridHitTest)
	{
		control.AllowDrop = true;
		control.DragEnter += delegate(object? _, DragEventArgs args)
		{
			HandleFileDragOver(args);
		};
		control.DragOver += delegate(object? _, DragEventArgs args)
		{
			HandleFileDragOver(args);
		};
		control.DragDrop += delegate(object? _, DragEventArgs args)
		{
			HandleFileDragDrop(args, useGridHitTest);
		};
	}

	private void HandleFileDragOver(DragEventArgs args)
	{
		args.Effect = DragDropEffects.None;
		if (_isFtpMode || string.IsNullOrWhiteSpace(CurrentPath) || args.Data is null) return;

		if (!_isArchiveMode && ShellFolderDrop.CanCopy(args))
			args.Effect = DragDropEffects.Copy;
		else if (args.Data.GetDataPresent(DataFormats.FileDrop, autoConvert: false))
			args.Effect = ChooseDropEffect(args);
	}

	private void HandleFileDragDrop(DragEventArgs args, bool useGridHitTest)
	{
		args.Effect = DragDropEffects.None;
		if (_isFtpMode || args.Data is null) return;

		var virtualCopy = !_isArchiveMode && ShellFolderDrop.CanCopy(args);
		if (!virtualCopy && !args.Data.GetDataPresent(DataFormats.FileDrop, autoConvert: false)) return;

		var dropTargetDirectory = GetDropTargetDirectory(args, useGridHitTest);
		var dragDropEffects = virtualCopy ? DragDropEffects.Copy : ChooseDropEffect(args);
		if (dragDropEffects == DragDropEffects.None || !Directory.Exists(dropTargetDirectory)) return;

		if (virtualCopy)
		{
			try
			{
				if (ShellFolderDrop.CopyInto(args, dropTargetDirectory))
				{
					ActivatePanel();
					args.Effect = DragDropEffects.Copy;
					RequestLocalRefresh();
					return;
				}
				UpdateStatus("Проводник не завершил извлечение файлов.");
			}
			catch (ExternalException ex)
			{
				UpdateStatus("Не удалось извлечь файлы. " + ex.Message);
			}
			return;
		}

		string[] array2;
		try
		{
			if (!(args.Data.GetData(DataFormats.FileDrop, autoConvert: false) is string[] array) || array.Length == 0)
			{
				UpdateStatus("Источник не передал файлы.");
				return;
			}
			array2 = array;
		}
		catch (ExternalException)
		{
			UpdateStatus("Не удалось получить файлы от источника перетаскивания.");
			return;
		}
		int num = Array.FindIndex(array2, (string path) => !File.Exists(path) && !Directory.Exists(path));
		if (num >= 0)
		{
			UpdateStatus("Источник не предоставил файл или папку: " + Path.GetFileName(array2[num]));
			return;
		}
		ActivatePanel();
		args.Effect = dragDropEffects;
		this.FilesDropped?.Invoke(this, new FilePanelDropEventArgs(array2, dropTargetDirectory, dragDropEffects));
	}

	private string GetDropTargetDirectory(DragEventArgs args, bool useGridHitTest)
	{
		if (_isArchiveMode)
		{
			return CurrentPath;
		}
		if (!useGridHitTest)
		{
			return CurrentPath;
		}
		Point point = _grid.PointToClient(new Point(args.X, args.Y));
		DataGridView.HitTestInfo hitTestInfo = _grid.HitTest(point.X, point.Y);
		if (hitTestInfo.RowIndex >= 0 && _grid.Rows[hitTestInfo.RowIndex].DataBoundItem is FileSystemEntry { IsDirectory: not false } fileSystemEntry)
		{
			return fileSystemEntry.FullPath;
		}
		return CurrentPath;
	}

	private static void SetPreferredDropEffect(DataObject data, DragDropEffects effect)
	{
		data.SetData("Preferred DropEffect", new MemoryStream(BitConverter.GetBytes((int)effect)));
	}

	private static DragDropEffects ChooseDropEffect(DragEventArgs args)
	{
		bool flag = (args.AllowedEffect & DragDropEffects.Copy) == DragDropEffects.Copy;
		bool flag2 = (args.AllowedEffect & DragDropEffects.Move) == DragDropEffects.Move;
		if (!flag && !flag2)
		{
			return DragDropEffects.None;
		}
		if ((args.KeyState & 4) == 4 && flag2)
		{
			return DragDropEffects.Move;
		}
		if (flag)
		{
			return DragDropEffects.Copy;
		}
		if (!flag2)
		{
			return DragDropEffects.None;
		}
		return DragDropEffects.Move;
	}

	private void ActivatePanel()
	{
		this.ActivatedPanel?.Invoke(this, EventArgs.Empty);
	}

	private void HandleSlowRenameClick(DataGridViewCellMouseEventArgs args)
	{
		if (args.Button == MouseButtons.Left && args.Clicks == 1 && args.RowIndex >= 0 && _grid.Rows[args.RowIndex].DataBoundItem is FileSystemEntry { IsParent: false } fileSystemEntry)
		{
			long tickCount = Environment.TickCount64;
			long num = tickCount - _lastRenameClickTick;
			int doubleClickTime = SystemInformation.DoubleClickTime;
			if (string.Equals(_lastRenameClickPath, fileSystemEntry.FullPath, StringComparison.OrdinalIgnoreCase) && num > doubleClickTime && num <= 5000)
			{
				_pendingRenameEntry = fileSystemEntry;
				_slowRenameTimer.Stop();
				_slowRenameTimer.Start();
			}
			else
			{
				_lastRenameClickPath = fileSystemEntry.FullPath;
				_lastRenameClickTick = tickCount;
			}
		}
		else
		{
			ResetSlowRenameClick();
		}
	}

	private void HandleGridCellMouseClick(DataGridViewCellMouseEventArgs args)
	{
		if (args.Button == MouseButtons.Right)
		{
			HandleShellContextMenuClick(args);
		}
		else
		{
			HandleSlowRenameClick(args);
		}
	}

	private void HandleShellContextMenuClick(DataGridViewCellMouseEventArgs args)
	{
		ResetSlowRenameClick();
		if (_isFtpMode || _isArchiveMode || args.RowIndex < 0)
		{
			return;
		}
		object dataBoundItem = _grid.Rows[args.RowIndex].DataBoundItem;
		FileSystemEntry entry = dataBoundItem as FileSystemEntry;
		if (entry != null && !entry.IsParent)
		{
			ActivatePanel();
			IReadOnlyList<FileSystemEntry> source = SelectedEntries;
			if (!source.Any((FileSystemEntry selected) => string.Equals(selected.FullPath, entry.FullPath, StringComparison.OrdinalIgnoreCase)))
			{
				_markedPaths.Clear();
				_grid.ClearSelection();
				_grid.Rows[args.RowIndex].Selected = true;
				_grid.CurrentCell = _grid.Rows[args.RowIndex].Cells["DisplayName"];
				source = new FileSystemEntry[1] { entry };
				_grid.Invalidate();
				UpdateStatus(null);
			}
			else
			{
				_grid.CurrentCell = _grid.Rows[args.RowIndex].Cells["DisplayName"];
			}
			string[] array = (from selected in source
				where !selected.IsParent && (File.Exists(selected.FullPath) || Directory.Exists(selected.FullPath))
				select selected.FullPath).ToArray();
			if (array.Length != 0)
			{
				Point screenLocation = _grid.PointToScreen(new Point(args.X, args.Y));
				this.ShellContextMenuRequested?.Invoke(this, new FilePanelShellContextMenuEventArgs(array, screenLocation));
			}
		}
	}

	private void ResetSlowRenameClick()
	{
		_slowRenameTimer.Stop();
		_pendingRenameEntry = null;
		_lastRenameClickPath = null;
		_lastRenameClickTick = 0L;
	}

	private void CompleteSlowRenameClick()
	{
		FileSystemEntry pendingRenameEntry = _pendingRenameEntry;
		ResetSlowRenameClick();
		if (pendingRenameEntry != null && string.Equals(FocusedEntry?.FullPath, pendingRenameEntry.FullPath, StringComparison.OrdinalIgnoreCase))
		{
			this.RenameRequested?.Invoke(this, new FilePanelEntryEventArgs(pendingRenameEntry));
		}
	}

	private void HandleMouseNavigation(MouseEventArgs args)
	{
		if (args.Button == MouseButtons.XButton1)
		{
			NavigateUp();
		}
		else if (args.Button == MouseButtons.XButton2)
		{
			EnterFocusedDirectory();
		}
	}

	private void PaintFileIcon(object? sender, DataGridViewCellPaintingEventArgs args)
	{
		if (args.RowIndex < 0 || args.ColumnIndex < 0 || _grid.Columns[args.ColumnIndex].Name != "IconColumn" || !(_grid.Rows[args.RowIndex].DataBoundItem is FileSystemEntry fileSystemEntry) || args.Graphics == null)
		{
			return;
		}
		Image value = null;
		if (!fileSystemEntry.IsDirectory && !fileSystemEntry.IsRemote && !fileSystemEntry.IsArchiveEntry && ShellIconProvider.HasIndividualIcon(fileSystemEntry.FullPath))
		{
			(string, DateTime) key = (fileSystemEntry.FullPath, fileSystemEntry.Modified);
			if (!_individualIcons.TryGetValue(key, out value) && !_readingIndividualIcon)
			{
				QueueIndividualIcon(key);
			}
		}
		if (value == null)
		{
			value = ShellIconProvider.GetTypeIcon(fileSystemEntry.FullPath, fileSystemEntry.IsDirectory);
		}
		args.Paint(args.ClipBounds, args.PaintParts & ~DataGridViewPaintParts.ContentForeground);
		int x = args.CellBounds.X + (args.CellBounds.Width - value.Width) / 2;
		int y = args.CellBounds.Y + (args.CellBounds.Height - value.Height) / 2;
		args.Graphics.DrawImageUnscaled(value, x, y);
		args.Handled = true;
	}

	private async void QueueIndividualIcon((string Path, DateTime Modified) key)
	{
		_readingIndividualIcon = true;
		try
		{
			Image image = await Task.Run(() => ShellIconProvider.ReadIndividualIcon(key.Path));
			if (base.IsDisposed || base.Disposing)
			{
				image.Dispose();
				return;
			}
			if (_individualIcons.Count >= 192)
			{
				(string, DateTime) key2 = _individualIconOrder.Dequeue();
				if (_individualIcons.Remove(key2, out Image value))
				{
					value.Dispose();
				}
			}
			_individualIcons.Add(key, image);
			_individualIconOrder.Enqueue(key);
		}
		finally
		{
			_readingIndividualIcon = false;
		}
		if (!base.IsDisposed && !base.Disposing)
		{
			_grid.InvalidateColumn(_grid.Columns["IconColumn"].Index);
		}
	}

	public void ReloadDrives()
	{
		DriveItem[] array = (from drive in DriveInfo.GetDrives()
			orderby drive.Name
			select new DriveItem(drive)).ToArray();
		if (array.Select((DriveItem item) => item.Text).SequenceEqual(from DriveItem item in _driveBox.Items
			select item.Text))
		{
			return;
		}
		_loadingDrives = true;
		_driveBox.BeginUpdate();
		try
		{
			_driveBox.Items.Clear();
			ComboBox.ObjectCollection items = _driveBox.Items;
			object[] items2 = array;
			items.AddRange(items2);
			_driveBox.DropDownWidth = Math.Max(_driveBox.Width, Math.Min(420, array.Select((DriveItem item) => TextRenderer.MeasureText(item.Text, _driveBox.Font).Width + 36).DefaultIfEmpty(_driveBox.Width).Max()));
			if (!_isFtpMode)
			{
				SelectCurrentDrive();
			}
		}
		finally
		{
			_loadingDrives = false;
			_driveBox.EndUpdate();
		}
	}

	private void UpdateDriveSelection()
	{
		if (_isFtpMode)
		{
			return;
		}
		_loadingDrives = true;
		try
		{
			SelectCurrentDrive();
		}
		finally
		{
			_loadingDrives = false;
		}
	}

	private void SelectCurrentDrive()
	{
		string pathRoot = Path.GetPathRoot(CurrentPath);
		int selectedIndex = -1;
		for (int i = 0; i < _driveBox.Items.Count; i++)
		{
			if (_driveBox.Items[i] is DriveItem driveItem && string.Equals(driveItem.Root, pathRoot, StringComparison.OrdinalIgnoreCase))
			{
				selectedIndex = i;
				break;
			}
		}
		_driveBox.SelectedIndex = selectedIndex;
	}

	private void UpdateSpaceLabel()
	{
		if (_isFtpMode)
		{
			_spaceLabel.Text = "FTP: " + _ftpConnectionName;
		}
		else if (_isSearchMode)
		{
			_spaceLabel.Text = $"Результаты поиска: {_entries.Count((FileSystemEntry entry) => !entry.IsParent):N0}";
		}
		else if (_isArchiveMode)
		{
			_spaceLabel.Text = "Архив: " + Path.GetFileName(_archivePath);
		}
		else
		{
			_spaceLabel.Text = ReadDriveSpace(CurrentPath);
		}
	}

	private static string ReadDriveSpace(string path)
	{
		try
		{
			string pathRoot = Path.GetPathRoot(path);
			if (string.IsNullOrWhiteSpace(pathRoot))
			{
				return string.Empty;
			}
			DriveInfo driveInfo = new DriveInfo(pathRoot);
			if (!driveInfo.IsReady)
			{
				return "диск не готов";
			}
			return FormatKb(driveInfo.AvailableFreeSpace) + " Кб из " + FormatKb(driveInfo.TotalSize) + " Кб свободно";
		}
		catch
		{
			return string.Empty;
		}
	}

	private void UpdateStatus(string? warning)
	{
		IReadOnlyList<FileSystemEntry> selectedEntries = SelectedEntries;
		if (warning == null && selectedEntries.Count > 0)
		{
			int value = selectedEntries.Count((FileSystemEntry entry) => !entry.IsDirectory);
			int value2 = selectedEntries.Count((FileSystemEntry entry) => entry.IsDirectory);
			long bytes = selectedEntries.Where((FileSystemEntry entry) => entry.Size.HasValue).Sum((FileSystemEntry entry) => entry.Size.Value);
			_statusLabel.Text = $"выделено: {FormatKb(bytes)} Кб, файлов: {value}, папок: {value2}";
		}
		else
		{
			_statusLabel.Text = warning ?? _directorySummary ?? (_directorySummary = BuildDirectorySummary());
		}
	}

	private string BuildDirectorySummary()
	{
		int num = 0;
		int num2 = 0;
		long num3 = 0L;
		foreach (FileSystemEntry entry in _entries)
		{
			if (!entry.IsParent)
			{
				if (entry.IsDirectory)
				{
					num2++;
				}
				else
				{
					num++;
				}
				num3 += entry.Size.GetValueOrDefault();
			}
		}
		return $"{FormatKb(num3)} Кб, файлов: {num}, папок: {num2}";
	}

	private void SortVisibleEntries()
	{
		List<FileSystemEntry> loaded = SortEntries(_entries);
		_applyingLocalRows = true;
		try
		{
			ApplyLocalSnapshot(loaded, preserveState: true);
		}
		finally
		{
			_applyingLocalRows = false;
		}
		UpdateStatus(null);
	}

	private List<FileSystemEntry> SortEntries(IEnumerable<FileSystemEntry> loaded)
	{
		return SortEntries(loaded, _sortColumn, _sortAscending);
	}

	private static List<FileSystemEntry> SortEntries(IEnumerable<FileSystemEntry> loaded, string sortColumn, bool sortAscending)
	{
		IEnumerable<FileSystemEntry> first = loaded.Where((FileSystemEntry entry) => entry.IsParent);
		IEnumerable<FileSystemEntry> source = loaded.Where((FileSystemEntry entry) => !entry.IsParent);
		IOrderedEnumerable<FileSystemEntry> source2 = sortColumn switch
		{
			"TypeText" => from entry in source
				orderby entry.IsDirectory descending, entry.TypeText
				select entry,
			"SizeText" => from entry in source
				orderby entry.IsDirectory descending, entry.Size ?? (-1)
				select entry,
			"DateText" => from entry in source
				orderby entry.IsDirectory descending, entry.Modified
				select entry,
			"AttributesText" => from entry in source
				orderby entry.IsDirectory descending, entry.AttributesText
				select entry,
			_ => source.OrderByDescending((FileSystemEntry entry) => entry.IsDirectory).ThenBy<FileSystemEntry, string>((FileSystemEntry entry) => entry.Name, StringComparer.CurrentCultureIgnoreCase),
		};
		if (!sortAscending)
		{
			source2 = sortColumn switch
			{
				"TypeText" => from entry in source
					orderby entry.IsDirectory descending, entry.TypeText descending
					select entry,
				"SizeText" => from entry in source
					orderby entry.IsDirectory descending, entry.Size ?? (-1) descending
					select entry,
				"DateText" => from entry in source
					orderby entry.IsDirectory descending, entry.Modified descending
					select entry,
				"AttributesText" => from entry in source
					orderby entry.IsDirectory descending, entry.AttributesText descending
					select entry,
				_ => source.OrderByDescending((FileSystemEntry entry) => entry.IsDirectory).ThenByDescending<FileSystemEntry, string>((FileSystemEntry entry) => entry.Name, StringComparer.CurrentCultureIgnoreCase),
			};
		}
		return first.Concat(source2.ThenBy<FileSystemEntry, string>((FileSystemEntry entry) => entry.Name, StringComparer.CurrentCultureIgnoreCase)).ToList();
	}

	private static long CountDirectoryBytes(string directory)
	{
		long num = 0L;
		try
		{
			foreach (string item in Directory.EnumerateFiles(directory))
			{
				try
				{
					num += new FileInfo(item).Length;
				}
				catch
				{
				}
			}
			foreach (string item2 in Directory.EnumerateDirectories(directory))
			{
				num += CountDirectoryBytes(item2);
			}
		}
		catch
		{
		}
		return num;
	}

	private static string FormatKb(long bytes)
	{
		return Math.Max(0L, bytes / 1024).ToString("N0");
	}

	private static Font CreateFont(string family, float size, int style)
	{
		try
		{
			return new Font(family, Math.Clamp(size, 8f, 32f), (FontStyle)style, GraphicsUnit.Point);
		}
		catch
		{
			return new Font("Segoe UI", 9.75f, FontStyle.Regular, GraphicsUnit.Point);
		}
	}

	private static Func<string, bool> CreateSelectionMatcher(string pattern)
	{
		pattern = pattern.Trim();
		if (pattern.Length == 0)
		{
			throw new ArgumentException("Укажите маску выделения.");
		}
		if (pattern.StartsWith('<'))
		{
			string text = pattern;
			string text2 = text.Substring(1, text.Length - 1).Trim();
			if (text2.Length == 0)
			{
				throw new ArgumentException("После символа < нужно указать регулярное выражение.");
			}
			Regex regex = new Regex(text2, RegexOptions.IgnoreCase | RegexOptions.Compiled);
			return (string name) => regex.IsMatch(name);
		}
		string[] array = pattern.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
		if (array.Length == 0)
		{
			array = new string[1] { "*.*" };
		}
		IEnumerable<string> values = array.Select((string part) => ((part == "*" || part == "*.*") ? true : false) ? ".*" : Regex.Escape(part).Replace("\\*", ".*", StringComparison.Ordinal).Replace("\\?", ".", StringComparison.Ordinal));
		Regex regexMatcher = new Regex("^(?:" + string.Join("|", values) + ")$", RegexOptions.IgnoreCase | RegexOptions.Compiled);
		return (string name) => regexMatcher.IsMatch(name);
	}
}
