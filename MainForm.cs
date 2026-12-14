using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace AzertyCommander;

internal sealed class MainForm : Form
{
	private sealed record OperationContext(IProgress<OperationProgress> Progress, CancellationToken CancellationToken);

	private readonly ToolStripMenuItem _themeMenu = new("Тема");

	private readonly AppSettings _settings = AppSettingsStore.Load();

	private readonly FilePanel _leftPanel = new FilePanel();

	private readonly FilePanel _rightPanel = new FilePanel();

	private readonly Label _commandPathLabel = new Label();

	private readonly ToolTip _toolTip = new ToolTip();

	private readonly TextBox _commandBox = new TextBox();

	private readonly SplitContainer _splitContainer = new SplitContainer();

	private readonly ToolStrip _quickLaunchToolbar = new ToolStrip();

	private readonly Dictionary<FilePanel, IRemoteFileSession> _ftpSessions = new Dictionary<FilePanel, IRemoteFileSession>();

	private readonly Dictionary<FilePanel, FtpConnectionProfile> _ftpProfiles = new Dictionary<FilePanel, FtpConnectionProfile>();

	private readonly List<QuickLaunchEntry> _quickLaunchEntries = QuickLaunchStore.Load();

	private readonly OperationQueueManager _operationQueue = new OperationQueueManager();

	private ContextMenuStrip? _favoriteDirectoriesMenu;

	private OperationQueueForm? _operationQueueForm;

	private OperationProgressForm? _operationProgressForm;

	private DirectoryCompareForm? _directoryCompareForm;

	private FilePanel _activePanel;

	private bool _centeringSplitter;

	private bool _splitterMovedByUser;

	private bool _centerSplitterPending;

	private readonly System.Windows.Forms.Timer _driveRefreshTimer = new System.Windows.Forms.Timer
	{
		Interval = 500
	};

	private FilePanel PassivePanel
	{
		get
		{
			if (_activePanel != _leftPanel)
			{
				return _leftPanel;
			}
			return _rightPanel;
		}
	}

	public MainForm()
	{
		_driveRefreshTimer.Tick += delegate
		{
			_driveRefreshTimer.Stop();
			_leftPanel.ReloadDrives();
			_rightPanel.ReloadDrives();
		};
		base.Disposed += delegate
		{
			_driveRefreshTimer.Dispose();
		};
		DoubleBuffered = true;
		_activePanel = _leftPanel;
		BuildUi();
		ApplySavedSettings();
		WirePanels();
		LoadInitialPaths();
		SetActivePanel(_leftPanel);
	}

	private void BuildUi()
	{
		Text = "AZERTY Commander 0.1.0.161";
		base.AutoScaleMode = AutoScaleMode.Dpi;
		base.StartPosition = FormStartPosition.CenterScreen;
		MinimumSize = new Size(1180, 700);
		base.Size = CalculateDefaultWindowSize();
		base.KeyPreview = true;
		Font = new Font("Segoe UI", 9f, FontStyle.Regular, GraphicsUnit.Point);
		try
		{
			base.Icon = System.Drawing.Icon.ExtractAssociatedIcon(Application.ExecutablePath) ?? base.Icon;
		}
		catch
		{
		}
		TableLayoutPanel tableLayoutPanel = new TableLayoutPanel
		{
			Dock = DockStyle.Fill,
			ColumnCount = 1,
			RowCount = 5
		};
		tableLayoutPanel.RowStyles.Add(new RowStyle(SizeType.Absolute, 36f));
		tableLayoutPanel.RowStyles.Add(new RowStyle(SizeType.Absolute, 42f));
		tableLayoutPanel.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));
		tableLayoutPanel.RowStyles.Add(new RowStyle(SizeType.Absolute, 40f));
		tableLayoutPanel.RowStyles.Add(new RowStyle(SizeType.Absolute, 42f));
		MenuStrip control = (base.MainMenuStrip = BuildMenu());
		tableLayoutPanel.Controls.Add(control, 0, 0);
		tableLayoutPanel.Controls.Add(BuildQuickLaunchBar(), 0, 1);
		_splitContainer.Dock = DockStyle.Fill;
		_splitContainer.Orientation = Orientation.Vertical;
		_splitContainer.SplitterWidth = 2;
		_splitContainer.Panel1MinSize = 1;
		_splitContainer.Panel2MinSize = 1;
		_splitContainer.SplitterMoved += delegate
		{
			if (!_centeringSplitter && base.Visible)
			{
				_splitterMovedByUser = true;
			}
		};
		_splitContainer.Panel1.Controls.Add(_leftPanel);
		_splitContainer.Panel2.Controls.Add(_rightPanel);
		tableLayoutPanel.Controls.Add(_splitContainer, 0, 2);
		TableLayoutPanel tableLayoutPanel2 = new TableLayoutPanel
		{
			Dock = DockStyle.Fill,
			ColumnCount = 2,
			Padding = new Padding(4, 5, 4, 5)
		};
		tableLayoutPanel2.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 330f));
		tableLayoutPanel2.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
		_commandPathLabel.TextAlign = ContentAlignment.MiddleRight;
		_commandPathLabel.Dock = DockStyle.Fill;
		_commandPathLabel.AutoEllipsis = true;
		tableLayoutPanel2.Controls.Add(_commandPathLabel, 0, 0);
		_commandBox.Dock = DockStyle.Fill;
		_commandBox.KeyDown += delegate(object? _, KeyEventArgs args)
		{
			if (args.KeyCode == Keys.Return && args.Control && args.Shift)
			{
				args.SuppressKeyPress = true;
				InsertFocusedPathIntoCommandLine();
			}
			else if (args.KeyCode == Keys.Return)
			{
				args.SuppressKeyPress = true;
				RunCommandLine();
			}
		};
		tableLayoutPanel2.Controls.Add(_commandBox, 1, 0);
		tableLayoutPanel.Controls.Add(tableLayoutPanel2, 0, 3);
		tableLayoutPanel.Controls.Add(BuildFunctionBar(), 0, 4);
		base.Controls.Add(tableLayoutPanel);
	}

	protected override void OnShown(EventArgs e)
	{
		base.OnShown(e);
		if (_settings.Window.SplitterRatio > 0.0)
		{
			SetSplitterRatio(_settings.Window.SplitterRatio);
			_splitterMovedByUser = true;
		}
		else
		{
			CenterSplitter();
		}
	}

	protected override void OnActivated(EventArgs e)
	{
		base.OnActivated(e);
		ScheduleDriveRefresh();
	}

	protected override void OnResize(EventArgs e)
	{
		base.OnResize(e);
		if (!base.IsHandleCreated || _splitterMovedByUser || _centerSplitterPending || base.WindowState == FormWindowState.Minimized)
		{
			return;
		}
		_centerSplitterPending = true;
		BeginInvoke(delegate
		{
			_centerSplitterPending = false;
			if (!_splitterMovedByUser && base.WindowState != FormWindowState.Minimized)
			{
				CenterSplitter();
			}
		});
	}

	protected override void WndProc(ref Message message)
	{
		bool flag = message.Msg == 537;
		if (flag)
		{
			long num = message.WParam;
			bool flag2 = ((num == 7 || num == 32768 || num == 32772) ? true : false);
			flag = flag2;
		}
		if (flag)
		{
			ScheduleDriveRefresh();
		}
		base.WndProc(ref message);
	}

	private void ScheduleDriveRefresh()
	{
		_driveRefreshTimer.Stop();
		_driveRefreshTimer.Start();
	}

	protected override void OnFormClosing(FormClosingEventArgs e)
	{
		if (_operationQueue.HasActiveOperations && e.CloseReason == CloseReason.UserClosing && MessageBox.Show(this, "В очереди ещё есть операции. Отменить их и выйти?", "Очередь операций", MessageBoxButtons.YesNo, MessageBoxIcon.Exclamation) != DialogResult.Yes)
		{
			e.Cancel = true;
			return;
		}
		SaveCurrentSettings();
		DisposeFtpSessions();
		_operationProgressForm?.ClosePermanently();
		_operationQueue.Dispose();
		_operationQueueForm?.ClosePermanently();
		base.OnFormClosing(e);
	}

	private MenuStrip BuildMenu()
	{
		MenuStrip menuStrip = new MenuStrip
		{
			Dock = DockStyle.Fill,
			AutoSize = false,
			Padding = new Padding(4, 4, 4, 4),
			Margin = Padding.Empty
		};
		ToolStripMenuItem toolStripMenuItem = new ToolStripMenuItem("Файлы");
		toolStripMenuItem.DropDownItems.Add(CreateMenuItem("Просмотр\tF3", delegate
		{
			ViewFile();
		}));
		toolStripMenuItem.DropDownItems.Add(CreateMenuItem("Переименовать\tF2", delegate
		{
			RenameSelected();
		}));
		toolStripMenuItem.DropDownItems.Add(CreateMenuItem("Групповое переименование...\tCtrl+M", delegate
		{
			ShowBatchRename();
		}));
		toolStripMenuItem.DropDownItems.Add(CreateMenuItem("Отменить последнее групповое переименование", async delegate
		{
			await UndoBatchRenameAsync();
		}));
		toolStripMenuItem.DropDownItems.Add(new ToolStripSeparator());
		toolStripMenuItem.DropDownItems.Add(CreateMenuItem("Копировать\tF5", async delegate
		{
			await CopySelectedAsync();
		}));
		toolStripMenuItem.DropDownItems.Add(CreateMenuItem("Переместить\tF6", async delegate
		{
			await MoveSelectedAsync();
		}));
		toolStripMenuItem.DropDownItems.Add(CreateMenuItem("Удалить\tF8/Del", delegate
		{
			DeleteSelected(permanent: false);
		}));
		toolStripMenuItem.DropDownItems.Add(CreateMenuItem("Удалить безвозвратно\tShift+Del", delegate
		{
			DeleteSelected(permanent: true);
		}));
		toolStripMenuItem.DropDownItems.Add(CreateMenuItem("Свойства...\tAlt+Enter", delegate
		{
			ShowProperties();
		}));
		toolStripMenuItem.DropDownItems.Add(new ToolStripSeparator());
		toolStripMenuItem.DropDownItems.Add(CreateMenuItem("Копировать в буфер\tCtrl+C", delegate
		{
			CopySelectionToClipboard(cut: false);
		}));
		toolStripMenuItem.DropDownItems.Add(CreateMenuItem("Вырезать в буфер\tCtrl+X", delegate
		{
			CopySelectionToClipboard(cut: true);
		}));
		toolStripMenuItem.DropDownItems.Add(CreateMenuItem("Вставить из буфера\tCtrl+V", async delegate
		{
			await PasteFromClipboardAsync();
		}));
		toolStripMenuItem.DropDownItems.Add(new ToolStripSeparator());
		toolStripMenuItem.DropDownItems.Add(CreateMenuItem("Выход\tAlt+F4", delegate
		{
			Close();
		}));
		ToolStripMenuItem toolStripMenuItem2 = new ToolStripMenuItem("Выделение");
		toolStripMenuItem2.DropDownItems.Add(CreateMenuItem("Добавить выделение...\tNum+", delegate
		{
			ShowSelectionMaskDialog(mark: true);
		}));
		toolStripMenuItem2.DropDownItems.Add(CreateMenuItem("Убрать выделение...\tNum-", delegate
		{
			ShowSelectionMaskDialog(mark: false);
		}));
		toolStripMenuItem2.DropDownItems.Add(new ToolStripSeparator());
		toolStripMenuItem2.DropDownItems.Add(CreateMenuItem("Выделить всё\tCtrl+A / Num*", delegate
		{
			_activePanel.SelectAllItems();
		}));
		toolStripMenuItem2.DropDownItems.Add(CreateMenuItem("Снять выделение", delegate
		{
			_activePanel.ClearSelection();
		}));
		ToolStripMenuItem toolStripMenuItem3 = new ToolStripMenuItem("Команды");
		toolStripMenuItem3.DropDownItems.Add(CreateMenuItem("Избранные каталоги\tCtrl+D", delegate
		{
			_activePanel.ShowFavoritesMenu();
		}));
		toolStripMenuItem3.DropDownItems.Add(new ToolStripSeparator());
		toolStripMenuItem3.DropDownItems.Add(CreateMenuItem("Поиск\tCtrl+F", delegate
		{
			ShowSearch();
		}));
		toolStripMenuItem3.DropDownItems.Add(CreateMenuItem("Сравнить файлы побайтово", async delegate
		{
			await CompareSelectedFilesAsync();
		}));
		toolStripMenuItem3.DropDownItems.Add(CreateMenuItem("Сравнить каталоги...", delegate
		{
			ShowDirectoryComparison();
		}));
		toolStripMenuItem3.DropDownItems.Add(CreateMenuItem("Контрольные суммы...", delegate
		{
			ShowHashes();
		}));
		toolStripMenuItem3.DropDownItems.Add(CreateMenuItem("Найти одинаковые файлы...", delegate
		{
			ShowDuplicateFinder();
		}));
		toolStripMenuItem3.DropDownItems.Add(CreateMenuItem("Очередь операций...", delegate
		{
			ShowOperationQueue();
		}));
		toolStripMenuItem3.DropDownItems.Add(new ToolStripSeparator());
		toolStripMenuItem3.DropDownItems.Add(CreateMenuItem("Упаковать ZIP", async delegate
		{
			await CreateZipAsync();
		}));
		toolStripMenuItem3.DropDownItems.Add(CreateMenuItem("Распаковать ZIP", async delegate
		{
			await ExtractZipAsync();
		}));
		ToolStripMenuItem toolStripMenuItem4 = new ToolStripMenuItem("FTP");
		toolStripMenuItem4.DropDownItems.Add(CreateMenuItem("Подключиться к FTP...", delegate
		{
			ShowFtpClient();
		}));
		toolStripMenuItem4.DropDownItems.Add(CreateMenuItem("Создать FTP сервер...", delegate
		{
			ShowFtpServer();
		}));
		ToolStripMenuItem toolStripMenuItem5 = new ToolStripMenuItem("Вид");
		toolStripMenuItem5.DropDownItems.Add(CreateMenuItem("Обновить\tCtrl+R", delegate
		{
			RefreshPanels();
		}));
		_themeMenu.DropDownItems.Add(CreateThemeItem("", "Пользовательская"));
		foreach (var theme in CommanderTheme.Presets)
			_themeMenu.DropDownItems.Add(CreateThemeItem(theme.Id, theme.Title));
		toolStripMenuItem5.DropDownItems.Add(_themeMenu);
		ToolStripMenuItem toolStripMenuItem6 = new ToolStripMenuItem("Настройки");
		toolStripMenuItem6.DropDownItems.Add(CreateMenuItem("Оформление...", delegate
		{
			ShowSettings();
		}));
		toolStripMenuItem6.DropDownItems.Add(CreateMenuItem("Запомнить текущий вид", delegate
		{
			SaveCurrentSettings();
		}));
		ToolStripMenuItem toolStripMenuItem7 = new ToolStripMenuItem("Справка");
		toolStripMenuItem7.DropDownItems.Add(CreateMenuItem("О программе", delegate
		{
			ShowAbout();
		}));
		menuStrip.Items.AddRange(new ToolStripItem[7] { toolStripMenuItem, toolStripMenuItem2, toolStripMenuItem3, toolStripMenuItem4, toolStripMenuItem5, toolStripMenuItem6, toolStripMenuItem7 });
		return menuStrip;
	}

	private ToolStrip BuildQuickLaunchBar()
	{
		_quickLaunchToolbar.Dock = DockStyle.Fill;
		_quickLaunchToolbar.GripStyle = ToolStripGripStyle.Hidden;
		_quickLaunchToolbar.ImageScalingSize = new Size(24, 24);
		_quickLaunchToolbar.Padding = new Padding(4, 2, 4, 2);
		_quickLaunchToolbar.AllowDrop = true;
		_quickLaunchToolbar.MouseUp += delegate(object? _, MouseEventArgs args)
		{
			if (args.Button == MouseButtons.Right && _quickLaunchToolbar.GetItemAt(args.Location) == null)
			{
				ShowQuickLaunchEmptyMenu(_quickLaunchToolbar.PointToScreen(args.Location));
			}
		};
		_quickLaunchToolbar.DragEnter += delegate(object? _, DragEventArgs args)
		{
			IDataObject? data = args.Data;
			args.Effect = ((data != null && data.GetDataPresent(DataFormats.FileDrop)) ? DragDropEffects.Link : DragDropEffects.None);
		};
		_quickLaunchToolbar.DragDrop += delegate(object? _, DragEventArgs args)
		{
			if (args.Data?.GetData(DataFormats.FileDrop) is string[] paths)
			{
				AddQuickLaunchPaths(paths);
			}
		};
		RebuildQuickLaunchBar();
		return _quickLaunchToolbar;
	}

	private void RebuildQuickLaunchBar()
	{
		_quickLaunchToolbar.Items.Clear();
		_quickLaunchToolbar.Items.Add(CreateQuickButton("Обновить", ToolbarIconFactory.Refresh(), delegate
		{
			RefreshPanels();
		}));
		_quickLaunchToolbar.Items.Add(CreateQuickButton("Вверх", ToolbarIconFactory.Up(), delegate
		{
			_activePanel.NavigateUp();
		}));
		_quickLaunchToolbar.Items.Add(CreateQuickButton("Добавить выделение (Num+)", ToolbarIconFactory.SelectAdd(), delegate
		{
			ShowSelectionMaskDialog(mark: true);
		}));
		_quickLaunchToolbar.Items.Add(CreateQuickButton("Убрать выделение (Num-)", ToolbarIconFactory.SelectRemove(), delegate
		{
			ShowSelectionMaskDialog(mark: false);
		}));
		_quickLaunchToolbar.Items.Add(new ToolStripSeparator());
		_quickLaunchToolbar.Items.Add(CreateQuickButton("Просмотр файла (F3)", ToolbarIconFactory.View(), delegate
		{
			ViewFile();
		}));
		_quickLaunchToolbar.Items.Add(CreateQuickButton("Копировать (F5)", ToolbarIconFactory.Copy(), async delegate
		{
			await CopySelectedAsync();
		}));
		_quickLaunchToolbar.Items.Add(CreateQuickButton("Переместить (F6)", ToolbarIconFactory.Move(), async delegate
		{
			await MoveSelectedAsync();
		}));
		_quickLaunchToolbar.Items.Add(CreateQuickButton("Новая папка (F7)", ToolbarIconFactory.NewFolder(), delegate
		{
			CreateFolder();
		}));
		_quickLaunchToolbar.Items.Add(CreateQuickButton("Удалить в корзину (F8/Del)", ToolbarIconFactory.Delete(), delegate
		{
			DeleteSelected(permanent: false);
		}));
		_quickLaunchToolbar.Items.Add(new ToolStripSeparator());
		_quickLaunchToolbar.Items.Add(CreateQuickButton("Поиск (Ctrl+F)", ToolbarIconFactory.Search(), delegate
		{
			ShowSearch();
		}));
		_quickLaunchToolbar.Items.Add(CreateQuickButton("Сравнить файлы побайтово", ToolbarIconFactory.Compare(), async delegate
		{
			await CompareSelectedFilesAsync();
		}));
		_quickLaunchToolbar.Items.Add(CreateQuickButton("Упаковать ZIP", ToolbarIconFactory.ZipPack(), async delegate
		{
			await CreateZipAsync();
		}));
		_quickLaunchToolbar.Items.Add(CreateQuickButton("Распаковать ZIP", ToolbarIconFactory.ZipExtract(), async delegate
		{
			await ExtractZipAsync();
		}));
		_quickLaunchToolbar.Items.Add(CreateQuickButton("FTP подключение", ToolbarIconFactory.FtpClient(), delegate
		{
			ShowFtpClient();
		}));
		_quickLaunchToolbar.Items.Add(CreateQuickButton("Создать FTP сервер", ToolbarIconFactory.FtpServer(), delegate
		{
			ShowFtpServer();
		}));
		_quickLaunchToolbar.Items.Add(new ToolStripSeparator());
		foreach (QuickLaunchEntry item in _quickLaunchEntries.ToList())
		{
			if (File.Exists(item.Path) || Directory.Exists(item.Path))
			{
				_quickLaunchToolbar.Items.Add(CreateUserQuickButton(item));
			}
		}
	}

	private TableLayoutPanel BuildFunctionBar()
	{
		TableLayoutPanel tableLayoutPanel = new TableLayoutPanel
		{
			Dock = DockStyle.Fill,
			ColumnCount = 7,
			RowCount = 1,
			Padding = new Padding(0)
		};
		for (int i = 0; i < 7; i++)
		{
			tableLayoutPanel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 14.285714f));
		}
		tableLayoutPanel.Controls.Add(CreateBottomButton("F3 Просмотр", delegate
		{
			ViewFile();
		}), 0, 0);
		tableLayoutPanel.Controls.Add(CreateBottomButton("F5 Копирование", async delegate
		{
			await CopySelectedAsync();
		}), 1, 0);
		tableLayoutPanel.Controls.Add(CreateBottomButton("F6 Перемещение", async delegate
		{
			await MoveSelectedAsync();
		}), 2, 0);
		tableLayoutPanel.Controls.Add(CreateBottomButton("F7 Каталог", delegate
		{
			CreateFolder();
		}), 3, 0);
		tableLayoutPanel.Controls.Add(CreateBottomButton("F8/Del Удаление", delegate
		{
			DeleteSelected(permanent: false);
		}), 4, 0);
		tableLayoutPanel.Controls.Add(CreateBottomButton("Ctrl+F Поиск", delegate
		{
			ShowSearch();
		}), 5, 0);
		tableLayoutPanel.Controls.Add(CreateBottomButton("Alt+F4 Выход", delegate
		{
			Close();
		}), 6, 0);
		return tableLayoutPanel;
	}

	private void WirePanels()
	{
		_leftPanel.ActivatedPanel += delegate
		{
			SetActivePanel(_leftPanel);
		};
		_rightPanel.ActivatedPanel += delegate
		{
			SetActivePanel(_rightPanel);
		};
		_leftPanel.PathChanged += delegate
		{
			UpdateStatus();
		};
		_rightPanel.PathChanged += delegate
		{
			UpdateStatus();
		};
		_leftPanel.RenameRequested += delegate(object? _, FilePanelEntryEventArgs args)
		{
			RenamePanelEntry(_leftPanel, args.Entry);
		};
		_rightPanel.RenameRequested += delegate(object? _, FilePanelEntryEventArgs args)
		{
			RenamePanelEntry(_rightPanel, args.Entry);
		};
		_leftPanel.FilesDropped += async delegate(object? _, FilePanelDropEventArgs args)
		{
			await DropFilesIntoPanelAsync(args);
		};
		_rightPanel.FilesDropped += async delegate(object? _, FilePanelDropEventArgs args)
		{
			await DropFilesIntoPanelAsync(args);
		};
		_leftPanel.ShellContextMenuRequested += delegate(object? _, FilePanelShellContextMenuEventArgs args)
		{
			ShowShellContextMenu(args);
		};
		_rightPanel.ShellContextMenuRequested += delegate(object? _, FilePanelShellContextMenuEventArgs args)
		{
			ShowShellContextMenu(args);
		};
		_leftPanel.FavoritesMenuRequested += delegate(object? _, FilePanelFavoritesMenuEventArgs args)
		{
			ShowFavoriteDirectoriesMenu(_leftPanel, args.ScreenLocation);
		};
		_rightPanel.FavoritesMenuRequested += delegate(object? _, FilePanelFavoritesMenuEventArgs args)
		{
			ShowFavoriteDirectoriesMenu(_rightPanel, args.ScreenLocation);
		};
		_leftPanel.FtpEntryOpenRequested += async delegate(object? _, FilePanelEntryEventArgs args)
		{
			await OpenFtpEntryAsync(_leftPanel, args.Entry);
		};
		_rightPanel.FtpEntryOpenRequested += async delegate(object? _, FilePanelEntryEventArgs args)
		{
			await OpenFtpEntryAsync(_rightPanel, args.Entry);
		};
		_leftPanel.FtpPathRequested += async delegate(object? _, FilePanelPathEventArgs args)
		{
			await ChangeFtpDirectoryAsync(_leftPanel, args.Path);
		};
		_rightPanel.FtpPathRequested += async delegate(object? _, FilePanelPathEventArgs args)
		{
			await ChangeFtpDirectoryAsync(_rightPanel, args.Path);
		};
		_leftPanel.FtpDisconnectRequested += delegate
		{
			DisconnectFtpPanel(_leftPanel);
		};
		_rightPanel.FtpDisconnectRequested += delegate
		{
			DisconnectFtpPanel(_rightPanel);
		};
	}

	private void LoadInitialPaths()
	{
		string folderPath = Environment.GetFolderPath(Environment.SpecialFolder.Personal);
		string folderPath2 = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
		string text = (Directory.Exists(_settings.LeftPanel.Path) ? _settings.LeftPanel.Path : (Directory.Exists(folderPath) ? folderPath : folderPath2));
		string path = (Directory.Exists(_settings.RightPanel.Path) ? _settings.RightPanel.Path : (Directory.Exists(Environment.CurrentDirectory) ? Environment.CurrentDirectory : text));
		_leftPanel.LoadPath(text);
		_rightPanel.LoadPath(path);
	}

	protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
	{
		switch (keyData)
		{
		case Keys.Tab:
		case Keys.Tab | Keys.Shift:
			ToggleActivePanel();
			return true;
		case Keys.Return | Keys.Shift | Keys.Control:
			if (base.ActiveControl == _commandBox)
			{
				InsertFocusedPathIntoCommandLine();
				return true;
			}
			break;
		case Keys.F2:
			RenameSelected();
			return true;
		case Keys.F3:
			ViewFile();
			return true;
		case Keys.F5:
			CopySelectedAsync();
			return true;
		case Keys.F6:
			MoveSelectedAsync();
			return true;
		case Keys.F7:
			CreateFolder();
			return true;
		case Keys.F8:
			DeleteSelected(permanent: false);
			return true;
		case Keys.Delete:
			if (!IsInputControlFocused())
			{
				DeleteSelected(permanent: false);
				return true;
			}
			break;
		case Keys.Insert:
			_activePanel.ToggleFocusedSelectionAndMoveNext();
			return true;
		case Keys.Space:
			if (!IsInputControlFocused())
			{
				_activePanel.ToggleFocusedSelectionAndCalculateDirectorySizeAsync();
				return true;
			}
			break;
		case Keys.Add:
			ShowSelectionMaskDialog(mark: true);
			return true;
		case Keys.Subtract:
			ShowSelectionMaskDialog(mark: false);
			return true;
		case Keys.Multiply:
			_activePanel.SelectAllItems();
			return true;
		case Keys.BrowserBack:
			_activePanel.NavigateUp();
			return true;
		case Keys.BrowserForward:
			_activePanel.EnterFocusedDirectory();
			return true;
		case Keys.Delete | Keys.Shift:
			if (!IsInputControlFocused())
			{
				DeleteSelected(permanent: true);
				return true;
			}
			break;
		case Keys.Insert | Keys.Control:
		case Keys.C | Keys.Control:
			CopySelectionToClipboard(cut: false);
			return true;
		case Keys.X | Keys.Control:
			CopySelectionToClipboard(cut: true);
			return true;
		case Keys.Insert | Keys.Shift:
		case Keys.V | Keys.Control:
			PasteFromClipboardAsync();
			return true;
		case Keys.F | Keys.Control:
			ShowSearch();
			return true;
		case Keys.M | Keys.Control:
			ShowBatchRename();
			return true;
		case Keys.Return | Keys.Alt:
			ShowProperties();
			return true;
		case Keys.R | Keys.Control:
			RefreshPanels();
			return true;
		case Keys.A | Keys.Control:
			_activePanel.SelectAllItems();
			return true;
		case Keys.D | Keys.Control:
			_activePanel.ShowFavoritesMenu();
			return true;
		case Keys.Back:
			if (!(base.ActiveControl is TextBox))
			{
				_activePanel.NavigateUp();
				return true;
			}
			break;
		}
		return base.ProcessCmdKey(ref msg, keyData);
	}

	private bool IsInputControlFocused()
	{
		Control control = FindFocusedControl(this);
		if (control is TextBoxBase || control is ComboBox || control is NumericUpDown)
		{
			return true;
		}
		return false;
	}

	private static Control? FindFocusedControl(Control root)
	{
		if (root.Focused)
		{
			return root;
		}
		foreach (Control control2 in root.Controls)
		{
			Control control = FindFocusedControl(control2);
			if (control != null)
			{
				return control;
			}
		}
		return null;
	}

	private void SetActivePanel(FilePanel panel)
	{
		_activePanel = panel;
		_leftPanel.MarkActive(panel == _leftPanel);
		_rightPanel.MarkActive(panel == _rightPanel);
		UpdateStatus();
	}

	private void ToggleActivePanel()
	{
		SetActivePanel(PassivePanel);
		_activePanel.FocusList();
	}

	private void UpdateStatus()
	{
		_commandPathLabel.Text = FormatCommandPath(_activePanel.CommandPathText);
		_toolTip.SetToolTip(_commandPathLabel, _commandPathLabel.Text);
	}

	private void RefreshPanels()
	{
		RefreshPanel(_leftPanel);
		RefreshPanel(_rightPanel);
	}

	private void RefreshPanel(FilePanel panel)
	{
		if (panel.IsFtpMode)
		{
			RefreshFtpPanelAsync(panel);
		}
		else
		{
			panel.RefreshList();
		}
	}

	private void CenterSplitter()
	{
		if (_splitContainer.Width <= 10)
		{
			return;
		}
		_centeringSplitter = true;
		try
		{
			int num = _splitContainer.ClientSize.Width - _splitContainer.SplitterWidth;
			if (num > 0 && _splitContainer.SplitterDistance != num / 2)
			{
				_splitContainer.SplitterDistance = num / 2;
			}
		}
		finally
		{
			_centeringSplitter = false;
		}
	}

	private void SetSplitterRatio(double ratio)
	{
		if (_splitContainer.Width <= 10)
		{
			return;
		}
		_centeringSplitter = true;
		try
		{
			int num = _splitContainer.ClientSize.Width - _splitContainer.SplitterWidth;
			if (num > 0)
			{
				_splitContainer.SplitterDistance = Math.Clamp((int)((double)num * ratio), 1, Math.Max(1, num - 1));
			}
		}
		finally
		{
			_centeringSplitter = false;
		}
	}

	private void ApplySavedSettings()
	{
		ApplyTheme();
		ApplySavedWindowBounds();
		_leftPanel.ApplyColumnWidths(_settings.LeftPanel.ColumnWidths);
		_rightPanel.ApplyColumnWidths(_settings.RightPanel.ColumnWidths);
	}

	private ToolStripMenuItem CreateThemeItem(string id, string title)
	{
		var item = CreateMenuItem(title, (_, _) =>
		{
			_settings.ThemePreset = id;
			ApplyTheme();
			SaveCurrentSettings();
		});
		item.Tag = id;
		return item;
	}

	private void ApplyTheme()
	{
		var preset = CommanderTheme.Find(_settings.ThemePreset);
		var palette = preset?.ApplyTo(_settings.Theme) ?? _settings.Theme;
		CommanderTheme.ApplyChrome(this, preset);
		_leftPanel.ApplyTheme(palette, preset);
		_rightPanel.ApplyTheme(palette, preset);
		_leftPanel.MarkActive(_activePanel == _leftPanel);
		_rightPanel.MarkActive(_activePanel == _rightPanel);

		foreach (ToolStripMenuItem item in _themeMenu.DropDownItems)
			item.Checked = (string?)item.Tag == (preset?.Id ?? "");
	}

	private void ApplySavedWindowBounds()
	{
		if (_settings.Window.Width >= MinimumSize.Width && _settings.Window.Height >= MinimumSize.Height)
		{
			Rectangle bounds = EnsureVisible(new Rectangle(_settings.Window.X, _settings.Window.Y, _settings.Window.Width, _settings.Window.Height));
			base.StartPosition = FormStartPosition.Manual;
			base.Bounds = bounds;
			if (_settings.Window.Maximized)
			{
				base.WindowState = FormWindowState.Maximized;
			}
		}
	}

	private void SaveCurrentSettings()
	{
		Rectangle rectangle = ((base.WindowState == FormWindowState.Normal) ? base.Bounds : base.RestoreBounds);
		_settings.Window.X = rectangle.X;
		_settings.Window.Y = rectangle.Y;
		_settings.Window.Width = rectangle.Width;
		_settings.Window.Height = rectangle.Height;
		_settings.Window.Maximized = base.WindowState == FormWindowState.Maximized;
		int num = _splitContainer.ClientSize.Width - _splitContainer.SplitterWidth;
		_settings.Window.SplitterRatio = ((num > 0) ? Math.Clamp((double)_splitContainer.SplitterDistance / (double)num, 0.05, 0.95) : 0.5);
		_settings.LeftPanel.Path = _leftPanel.SettingsPath;
		_settings.RightPanel.Path = _rightPanel.SettingsPath;
		_settings.LeftPanel.ColumnWidths = _leftPanel.GetColumnWidths();
		_settings.RightPanel.ColumnWidths = _rightPanel.GetColumnWidths();
		AppSettingsStore.Save(_settings);
	}

	private void ShowSettings()
	{
		SettingsForm dialog = new SettingsForm(_settings.Theme);
		try
		{
			dialog.ApplyRequested += delegate
			{
				_settings.Theme = dialog.Theme.Clone();
				_settings.ThemePreset = "";
				ApplyTheme();
				SaveCurrentSettings();
			};
			if (dialog.ShowDialog(this) == DialogResult.OK)
			{
				_settings.Theme = dialog.Theme.Clone();
				_settings.ThemePreset = "";
				ApplyTheme();
				SaveCurrentSettings();
			}
		}
		finally
		{
			if (dialog != null)
			{
				((IDisposable)dialog).Dispose();
			}
		}
	}

	private void ShowFavoriteDirectoriesMenu(FilePanel panel, Point screenLocation)
	{
		SetActivePanel(panel);
		ContextMenuStrip favoriteDirectoriesMenu = _favoriteDirectoriesMenu;
		if (favoriteDirectoriesMenu != null && !favoriteDirectoriesMenu.IsDisposed)
		{
			favoriteDirectoriesMenu.Close(ToolStripDropDownCloseReason.CloseCalled);
			return;
		}
		ContextMenuStrip menu = new ContextMenuStrip();
		_favoriteDirectoriesMenu = menu;
		menu.Closed += delegate
		{
			if (_favoriteDirectoriesMenu == menu)
			{
				_favoriteDirectoriesMenu = null;
			}
			DisposeContextMenuLater(menu);
		};
		List<string> list = _settings.FavoriteDirectories.ToList();
		List<string> list2 = list.Where(Directory.Exists).ToList();
		if (list2.Count == 0)
		{
			menu.Items.Add(new ToolStripMenuItem("(нет избранных каталогов)")
			{
				Enabled = false
			});
		}
		else
		{
			foreach (string path in list2)
			{
				ToolStripMenuItem toolStripMenuItem = new ToolStripMenuItem(FavoriteDirectoryName(path))
				{
					ToolTipText = path,
					Image = ShellIconProvider.GetSmallIcon(path, isDirectory: true, isParent: false)
				};
				toolStripMenuItem.Click += delegate
				{
					SetActivePanel(panel);
					panel.LoadPath(path);
					SaveCurrentSettings();
				};
				menu.Items.Add(toolStripMenuItem);
			}
		}
		menu.Items.Add(new ToolStripSeparator());
		string currentPath = panel.CurrentPath;
		bool flag = list.Any((string first) => IsSamePath(first, currentPath));
		ToolStripMenuItem toolStripMenuItem2 = new ToolStripMenuItem("+ Добавить текущий каталог")
		{
			Enabled = (Directory.Exists(currentPath) && !flag)
		};
		toolStripMenuItem2.Click += delegate
		{
			AddFavoriteDirectory(currentPath);
		};
		menu.Items.Add(toolStripMenuItem2);
		ToolStripMenuItem toolStripMenuItem3 = new ToolStripMenuItem("- Удалить текущий каталог")
		{
			Enabled = flag
		};
		toolStripMenuItem3.Click += delegate
		{
			RemoveFavoriteDirectory(currentPath);
		};
		menu.Items.Add(toolStripMenuItem3);
		if (list.Count > 0)
		{
			ToolStripMenuItem toolStripMenuItem4 = new ToolStripMenuItem("Удалить из избранного");
			foreach (string path2 in list)
			{
				ToolStripMenuItem toolStripMenuItem5 = new ToolStripMenuItem(FavoriteDirectoryName(path2))
				{
					ToolTipText = path2,
					Image = (Directory.Exists(path2) ? ShellIconProvider.GetSmallIcon(path2, isDirectory: true, isParent: false) : null)
				};
				toolStripMenuItem5.Click += delegate
				{
					RemoveFavoriteDirectory(path2);
				};
				toolStripMenuItem4.DropDownItems.Add(toolStripMenuItem5);
			}
			menu.Items.Add(toolStripMenuItem4);
		}
		menu.Show(screenLocation);
	}

	private void DisposeContextMenuLater(ContextMenuStrip menu)
	{
		if (menu.IsDisposed)
		{
			return;
		}
		if (!base.IsHandleCreated || base.IsDisposed || base.Disposing)
		{
			menu.Dispose();
			return;
		}
		try
		{
			BeginInvoke(delegate
			{
				if (!menu.IsDisposed)
				{
					menu.Dispose();
				}
			});
		}
		catch
		{
			if (!menu.IsDisposed)
			{
				menu.Dispose();
			}
		}
	}

	private void AddFavoriteDirectory(string path)
	{
		if (string.IsNullOrWhiteSpace(path) || !Directory.Exists(path))
		{
			MessageBox.Show(this, "Текущий каталог не найден.", "Избранные каталоги", MessageBoxButtons.OK, MessageBoxIcon.Exclamation);
			return;
		}
		string fullPath = Path.GetFullPath(path);
		if (!_settings.FavoriteDirectories.Any((string item) => IsSamePath(item, fullPath)))
		{
			_settings.FavoriteDirectories.Add(fullPath);
			SaveCurrentSettings();
		}
	}

	private void RemoveFavoriteDirectory(string path)
	{
		_settings.FavoriteDirectories.RemoveAll((string item) => IsSamePath(item, path));
		SaveCurrentSettings();
	}

	private static string FavoriteDirectoryName(string path)
	{
		string fileName = Path.GetFileName(path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
		if (!string.IsNullOrWhiteSpace(fileName))
		{
			return fileName;
		}
		return path;
	}

	private void ShowSelectionMaskDialog(bool mark)
	{
		using SelectionMaskForm selectionMaskForm = new SelectionMaskForm(mark);
		if (selectionMaskForm.ShowDialog(this) != DialogResult.OK)
		{
			return;
		}
		try
		{
			if (_activePanel.MarkByPattern(selectionMaskForm.SelectedPattern, mark) == 0)
			{
				MessageBox.Show(this, mark ? "По этой маске новых элементов не выделено." : "По этой маске ничего не снято.", selectionMaskForm.Text, MessageBoxButtons.OK, MessageBoxIcon.Asterisk);
			}
		}
		catch (Exception ex)
		{
			MessageBox.Show(this, ex.Message, selectionMaskForm.Text, MessageBoxButtons.OK, MessageBoxIcon.Exclamation);
		}
	}

	private void ViewFile()
	{
		if (_activePanel.IsFtpMode || _activePanel.IsArchiveMode)
		{
			MessageBox.Show(this, _activePanel.IsArchiveMode ? "Файл из ZIP сначала распакуйте в соседнюю панель клавишей F5." : "FTP-файл сначала скачайте в соседнюю панель клавишей F5.", "Просмотр", MessageBoxButtons.OK, MessageBoxIcon.Asterisk);
			return;
		}
		FileSystemEntry focusedEntry = _activePanel.FocusedEntry;
		if (focusedEntry == null || focusedEntry.IsDirectory)
		{
			return;
		}
		using Form form = (ImageViewerForm.Supports(focusedEntry.FullPath) ? ((Form)new ImageViewerForm(focusedEntry.FullPath)) : ((Form)new TextViewerForm(focusedEntry.FullPath)));
		if (CommanderTheme.Find(_settings.ThemePreset) is { } preset)
			CommanderTheme.ApplyChrome(form, preset);
		form.ShowDialog(this);
	}

	private async Task CopySelectedAsync()
	{
		if (_activePanel.IsArchiveMode)
		{
			await ExtractArchiveSelectionAsync();
			return;
		}
		if (PassivePanel.IsArchiveMode)
		{
			await AddSelectionToArchiveAsync();
			return;
		}
		if (_activePanel.IsFtpMode || PassivePanel.IsFtpMode)
		{
			await CopyOrMoveWithFtpAsync(move: false);
			return;
		}
		IReadOnlyList<FileSystemEntry> entries = GetSelectedEntries("Копирование");
		if (entries == null)
		{
			return;
		}
		FileConflictPlan conflictPlan = await ResolveConflictsAsync(entries, PassivePanel.CurrentPath, "Копирование");
		if (conflictPlan != null)
		{
			string targetDirectory = PassivePanel.CurrentPath;
			QueueOperation("Копирование", $"{entries.Count} элемент(ов) -> {targetDirectory}", (IProgress<OperationProgress> progress, CancellationToken token) => FileOperations.CopyAsync(entries, targetDirectory, progress, token, conflictPlan), RefreshPanels);
		}
	}

	private async Task MoveSelectedAsync()
	{
		if (_activePanel.IsArchiveMode || PassivePanel.IsArchiveMode)
		{
			MessageBox.Show(this, "Для архивов F5 копирует внутрь ZIP или распаковывает наружу. F6 не удаляет исходник.", "Архив", MessageBoxButtons.OK, MessageBoxIcon.Asterisk);
			return;
		}
		if (_activePanel.IsFtpMode || PassivePanel.IsFtpMode)
		{
			await CopyOrMoveWithFtpAsync(move: true);
			return;
		}
		IReadOnlyList<FileSystemEntry> entries = GetSelectedEntries("Перемещение");
		if (entries == null)
		{
			return;
		}
		FileConflictPlan conflictPlan = await ResolveConflictsAsync(entries, PassivePanel.CurrentPath, "Перемещение");
		if (conflictPlan != null)
		{
			string targetDirectory = PassivePanel.CurrentPath;
			QueueOperation("Перемещение", $"{entries.Count} элемент(ов) -> {targetDirectory}", (IProgress<OperationProgress> progress, CancellationToken token) => FileOperations.MoveAsync(entries, targetDirectory, progress, token, conflictPlan), RefreshPanels);
		}
	}

	private async Task ExtractArchiveSelectionAsync()
	{
		if (PassivePanel.IsFtpMode || PassivePanel.IsArchiveMode)
		{
			MessageBox.Show(this, "Распаковка из архива работает в соседнюю обычную локальную панель.", "Архив", MessageBoxButtons.OK, MessageBoxIcon.Asterisk);
			return;
		}
		IReadOnlyList<FileSystemEntry> entries = GetSelectedEntries("Распаковка архива");
		if (entries == null)
		{
			return;
		}
		string targetDirectory = PassivePanel.SettingsPath;
		if (!Directory.Exists(targetDirectory))
		{
			MessageBox.Show(this, "Соседняя локальная папка не найдена.", "Архив", MessageBoxButtons.OK, MessageBoxIcon.Exclamation);
		}
		else if (ConfirmConflicts(entries, targetDirectory, "Распаковка архива"))
		{
			QueueOperation("Распаковка архива", $"{entries.Count} элемент(ов) -> {targetDirectory}", (IProgress<OperationProgress> progress, CancellationToken token) => FileOperations.ExtractArchiveEntriesAsync(entries, targetDirectory, progress, token), RefreshPanels);
			await Task.CompletedTask;
		}
	}

	private async Task AddSelectionToArchiveAsync()
	{
		IReadOnlyList<FileSystemEntry> selectedEntries = GetSelectedEntries("Добавление в ZIP");
		if (selectedEntries != null)
		{
			await AddEntriesToArchiveAsync(PassivePanel, selectedEntries);
		}
	}

	private async Task AddEntriesToArchiveAsync(FilePanel archivePanel, IReadOnlyList<FileSystemEntry> entries)
	{
		if (!archivePanel.IsArchiveMode || !FileOperations.IsEditableArchive(archivePanel.ArchivePath))
		{
			MessageBox.Show(this, "Добавление, удаление и переименование поддерживаются только внутри ZIP. 7z и RAR доступны для просмотра и распаковки.", "Архив", MessageBoxButtons.OK, MessageBoxIcon.Asterisk);
			return;
		}
		string archivePath = archivePanel.ArchivePath;
		string internalPath = archivePanel.ArchiveInternalPath;
		if (entries.Any((FileSystemEntry entry) => string.Equals(Path.GetFullPath(entry.FullPath), Path.GetFullPath(archivePath), StringComparison.OrdinalIgnoreCase)))
		{
			MessageBox.Show(this, "Нельзя добавить ZIP-файл внутрь самого себя.", "ZIP", MessageBoxButtons.OK, MessageBoxIcon.Exclamation);
			return;
		}
		QueueOperation("Добавление в ZIP", $"{entries.Count} элемент(ов) -> {Path.GetFileName(archivePath)}", (IProgress<OperationProgress> progress, CancellationToken token) => FileOperations.AddEntriesToZipAsync(archivePath, internalPath, entries, progress, token), archivePanel.RefreshList);
		await Task.CompletedTask;
	}

	private async Task RenameArchiveEntryAsync(FilePanel panel, FileSystemEntry entry)
	{
		if (!FileOperations.IsEditableArchive(panel.ArchivePath))
		{
			MessageBox.Show(this, "Переименование поддерживается только внутри ZIP.", "Архив", MessageBoxButtons.OK, MessageBoxIcon.Asterisk);
			return;
		}
		string name = InputDialog.Show(this, "Переименовать в ZIP", "Новое имя:", entry.Name);
		if (!string.IsNullOrWhiteSpace(name) && !string.Equals(name, entry.Name, StringComparison.Ordinal))
		{
			QueueOperation("Переименование в ZIP", entry.Name + " -> " + name, (IProgress<OperationProgress> progress, CancellationToken token) => FileOperations.RenameZipEntryAsync(entry, name.Trim(), progress, token), panel.RefreshList);
			await Task.CompletedTask;
		}
	}

	private void DeleteArchiveSelection()
	{
		List<FileSystemEntry> entries = _activePanel.MarkedOrFocusedEntries.Where((FileSystemEntry entry) => entry.IsArchiveEntry && !entry.IsParent).ToList();
		if (entries.Count == 0)
		{
			return;
		}
		if (!FileOperations.IsEditableArchive(_activePanel.ArchivePath))
		{
			MessageBox.Show(this, "Удаление поддерживается только внутри ZIP.", "Архив", MessageBoxButtons.OK, MessageBoxIcon.Asterisk);
		}
		else if (MessageBox.Show(this, $"Удалить из ZIP {entries.Count} элемент(ов)? Архив будет безопасно пересобран.", "Удаление из ZIP", MessageBoxButtons.YesNo, MessageBoxIcon.Exclamation) == DialogResult.Yes)
		{
			FilePanel activePanel = _activePanel;
			QueueOperation("Удаление из ZIP", $"Элементов: {entries.Count}", (IProgress<OperationProgress> progress, CancellationToken token) => FileOperations.DeleteZipEntriesAsync(entries, progress, token), activePanel.RefreshList);
		}
	}

	private async Task CopyOrMoveWithFtpAsync(bool move)
	{
		if (_activePanel.IsFtpMode && PassivePanel.IsFtpMode)
		{
			MessageBox.Show(this, "Прямое копирование FTP -> FTP пока не поддержано.", move ? "FTP перемещение" : "FTP копирование", MessageBoxButtons.OK, MessageBoxIcon.Asterisk);
		}
		else if (_activePanel.IsFtpMode)
		{
			await DownloadFromFtpAsync(move);
		}
		else if (PassivePanel.IsFtpMode)
		{
			await UploadToFtpAsync(move);
		}
	}

	private async Task DownloadFromFtpAsync(bool move)
	{
		string text = (move ? "FTP перемещение: скачивание" : "FTP скачивание");
		if (!TryGetFtpSession(_activePanel, out IRemoteFileSession session, out FtpConnectionProfile _))
		{
			MessageBox.Show(this, "FTP-панель не подключена.", text, MessageBoxButtons.OK, MessageBoxIcon.Exclamation);
			return;
		}
		IReadOnlyList<FileSystemEntry> entries = GetFtpSelectedEntries(_activePanel, text);
		if (entries == null)
		{
			return;
		}
		string targetDirectory = PassivePanel.SettingsPath;
		FilePanel ftpPanel = _activePanel;
		FilePanel localPanel = PassivePanel;
		if (!Directory.Exists(targetDirectory))
		{
			MessageBox.Show(this, "Соседняя локальная папка не найдена.", text, MessageBoxButtons.OK, MessageBoxIcon.Exclamation);
		}
		else
		{
			if (!ConfirmLocalConflicts(entries, targetDirectory, text))
			{
				return;
			}
			QueueOperation(text, $"{entries.Count} элемент(ов) -> {targetDirectory}", async delegate(IProgress<OperationProgress> progress, CancellationToken token)
			{
				int completed = 0;
				int total = Math.Max(1, entries.Count);
				foreach (FileSystemEntry item in entries)
				{
					await DownloadFtpEntryAsync(session, item, targetDirectory, progress, token, total, () => ++completed, countAsItem: true);
				}
				if (move)
				{
					foreach (FileSystemEntry item2 in entries)
					{
						await DeleteFtpEntryAsync(session, item2, token);
					}
				}
			}, delegate
			{
				localPanel.RefreshList();
				RefreshFtpPanelAsync(ftpPanel);
			});
			await Task.CompletedTask;
		}
	}

	private async Task UploadToFtpAsync(bool move)
	{
		string text = (move ? "FTP перемещение: закачка" : "FTP закачка");
		if (!TryGetFtpSession(PassivePanel, out IRemoteFileSession session, out FtpConnectionProfile _))
		{
			MessageBox.Show(this, "Соседняя FTP-панель не подключена.", text, MessageBoxButtons.OK, MessageBoxIcon.Exclamation);
			return;
		}
		IReadOnlyList<FileSystemEntry> entries = GetSelectedEntries(text);
		if (entries == null)
		{
			return;
		}
		if (entries.Any((FileSystemEntry entry) => entry.IsRemote))
		{
			MessageBox.Show(this, "Для FTP -> FTP используйте сначала локальную панель.", text, MessageBoxButtons.OK, MessageBoxIcon.Asterisk);
		}
		else
		{
			if (!ConfirmFtpConflicts(entries, PassivePanel, text))
			{
				return;
			}
			FilePanel localPanel = _activePanel;
			FilePanel ftpPanel = PassivePanel;
			string remoteDirectory = ftpPanel.CurrentPath;
			QueueOperation(text, $"{entries.Count} элемент(ов) -> {remoteDirectory}", async delegate(IProgress<OperationProgress> progress, CancellationToken token)
			{
				int completed = 0;
				int total = Math.Max(1, entries.Count);
				foreach (FileSystemEntry item in entries)
				{
					await UploadLocalEntryAsync(session, item.FullPath, remoteDirectory, progress, token, total, () => ++completed, countAsItem: true);
				}
				if (move)
				{
					foreach (FileSystemEntry item2 in entries)
					{
						DeleteLocalEntryAfterUpload(item2);
					}
				}
			}, delegate
			{
				localPanel.RefreshList();
				RefreshFtpPanelAsync(ftpPanel);
			});
			await Task.CompletedTask;
		}
	}

	private async Task DownloadFtpEntryAsync(IRemoteFileSession session, FileSystemEntry entry, string localDirectory, IProgress<OperationProgress> progress, CancellationToken token, int total, Func<int> completeItem, bool countAsItem)
	{
		token.ThrowIfCancellationRequested();
		progress.Report(new OperationProgress(0, total, "FTP: " + entry.FullPath, 0L, 0L));
		if (entry.IsDirectory)
		{
			string targetDirectory = Path.Combine(localDirectory, entry.Name);
			await Task.Run(delegate
			{
				PrivilegedFileOperations.CreateDirectory(targetDirectory);
			}, token);
			foreach (FtpRemoteEntry item in await session.ListAsync(entry.FullPath, token))
			{
				await DownloadFtpEntryAsync(session, CreateEntryFromFtp(item), targetDirectory, progress, token, total, completeItem, countAsItem: false);
			}
		}
		else
		{
			Progress<RemoteTransferProgress> remoteProgress = new Progress<RemoteTransferProgress>(delegate(RemoteTransferProgress item)
			{
				progress.Report(new OperationProgress(0, total, "Скачивание: " + item.Name, item.BytesTransferred, item.TotalBytes.GetValueOrDefault()));
			});
			string destination = Path.Combine(localDirectory, entry.Name);
			await Task.Run(() => PrivilegedFileOperations.WriteFileAsync(destination, (string path) => session.DownloadFileAsync(entry.FullPath, path, remoteProgress, token)), token);
		}
		if (countAsItem)
		{
			int val = completeItem();
			progress.Report(new OperationProgress(Math.Min(val, total), total, entry.Name, 0L, 0L));
		}
	}

	private async Task UploadLocalEntryAsync(IRemoteFileSession session, string localPath, string remoteDirectory, IProgress<OperationProgress> progress, CancellationToken token, int total, Func<int> completeItem, bool countAsItem)
	{
		token.ThrowIfCancellationRequested();
		progress.Report(new OperationProgress(0, total, "FTP: " + localPath, 0L, 0L));
		if (Directory.Exists(localPath))
		{
			string remotePath = FtpClientSession.CombineRemotePath(remoteDirectory, Path.GetFileName(localPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)));
			try
			{
				await session.CreateDirectoryAsync(remotePath, token);
			}
			catch
			{
			}
			foreach (string item in Directory.EnumerateFiles(localPath))
			{
				await UploadLocalEntryAsync(session, item, remotePath, progress, token, total, completeItem, countAsItem: false);
			}
			foreach (string item2 in Directory.EnumerateDirectories(localPath))
			{
				await UploadLocalEntryAsync(session, item2, remotePath, progress, token, total, completeItem, countAsItem: false);
			}
		}
		else
		{
			string remotePath2 = FtpClientSession.CombineRemotePath(remoteDirectory, Path.GetFileName(localPath));
			Progress<RemoteTransferProgress> progress2 = new Progress<RemoteTransferProgress>(delegate(RemoteTransferProgress item)
			{
				progress.Report(new OperationProgress(0, total, "Закачка: " + item.Name, item.BytesTransferred, item.TotalBytes.GetValueOrDefault()));
			});
			await session.UploadFileAsync(localPath, remotePath2, progress2, token);
		}
		if (countAsItem)
		{
			int val = completeItem();
			progress.Report(new OperationProgress(Math.Min(val, total), total, Path.GetFileName(localPath), 0L, 0L));
		}
	}

	private IReadOnlyList<FileSystemEntry>? GetFtpSelectedEntries(FilePanel panel, string title)
	{
		List<FileSystemEntry> list = panel.MarkedOrFocusedEntries.Where((FileSystemEntry entry) => entry.IsRemote && !entry.IsParent).ToList();
		if (list.Count == 0)
		{
			MessageBox.Show(this, "Ничего не выделено на FTP-панели.", title, MessageBoxButtons.OK, MessageBoxIcon.Asterisk);
			return null;
		}
		return list;
	}

	private bool ConfirmLocalConflicts(IReadOnlyList<FileSystemEntry> entries, string localDirectory, string title)
	{
		if (entries.Any(delegate(FileSystemEntry entry)
		{
			string path = Path.Combine(localDirectory, entry.Name);
			return (!entry.IsDirectory) ? File.Exists(path) : Directory.Exists(path);
		}))
		{
			return MessageBox.Show(this, "В соседней локальной панели уже есть элементы с такими именами. Файлы будут заменены, папки объединены. Продолжить?", title, MessageBoxButtons.YesNo, MessageBoxIcon.Exclamation) == DialogResult.Yes;
		}
		return true;
	}

	private bool ConfirmFtpConflicts(IReadOnlyList<FileSystemEntry> entries, FilePanel ftpPanel, string title)
	{
		HashSet<string> remoteNames = ftpPanel.Entries.Select((FileSystemEntry entry) => entry.Name).ToHashSet<string>(StringComparer.OrdinalIgnoreCase);
		if (entries.Any((FileSystemEntry entry) => remoteNames.Contains(entry.Name)))
		{
			return MessageBox.Show(this, "В FTP-панели уже есть элементы с такими именами. Файлы будут заменены, папки объединены. Продолжить?", title, MessageBoxButtons.YesNo, MessageBoxIcon.Exclamation) == DialogResult.Yes;
		}
		return true;
	}

	private async Task DeleteFtpEntryAsync(IRemoteFileSession session, FileSystemEntry entry, CancellationToken token)
	{
		token.ThrowIfCancellationRequested();
		if (entry.IsDirectory)
		{
			foreach (FtpRemoteEntry item in await session.ListAsync(entry.FullPath, token))
			{
				await DeleteFtpEntryAsync(session, CreateEntryFromFtp(item), token);
			}
			await session.RemoveDirectoryAsync(entry.FullPath, token);
		}
		else
		{
			await session.DeleteFileAsync(entry.FullPath, token);
		}
	}

	private static FileSystemEntry CreateEntryFromFtp(FtpRemoteEntry entry)
	{
		return new FileSystemEntry(entry.Name, entry.FullPath, entry.IsDirectory, entry.IsParent, entry.IsDirectory ? ((long?)null) : entry.Size, entry.Modified ?? DateTime.MinValue, entry.IsDirectory ? FileAttributes.Directory : FileAttributes.Archive, isRemote: true);
	}

	private static void DeleteLocalEntryAfterUpload(FileSystemEntry entry)
	{
		if (entry.IsDirectory)
		{
			PrivilegedFileOperations.DeleteDirectory(entry.FullPath, recursive: true);
		}
		else
		{
			PrivilegedFileOperations.DeleteFile(entry.FullPath);
		}
	}

	private async Task CompareSelectedFilesAsync()
	{
		if (_leftPanel.IsFtpMode || _rightPanel.IsFtpMode || _leftPanel.IsArchiveMode || _rightPanel.IsArchiveMode)
		{
			MessageBox.Show(this, "Побайтовое сравнение работает для обычных локальных файлов. FTP/ZIP-файл сначала скачайте или распакуйте.", "Сравнение файлов", MessageBoxButtons.OK, MessageBoxIcon.Asterisk);
			return;
		}
		FileSystemEntry left = GetSingleCompareFile(_leftPanel, "левой");
		if (left == null)
		{
			return;
		}
		FileSystemEntry right = GetSingleCompareFile(_rightPanel, "правой");
		if (right == null)
		{
			return;
		}
		CancellationTokenSource cancellation = new CancellationTokenSource();
		try
		{
			using ProgressForm progressForm = new ProgressForm("Сравнение файлов");
			progressForm.CancelRequested += delegate
			{
				cancellation.Cancel();
			};
			Progress<OperationProgress> progress = new Progress<OperationProgress>(progressForm.SetProgress);
			progressForm.ShowCentered(this);
			try
			{
				FileCompareResult result = await FileOperations.CompareFilesByBytesAsync(left.FullPath, right.FullPath, progress, cancellation.Token);
				progressForm.Close();
				ShowCompareResult(left, right, result);
			}
			catch (OperationCanceledException)
			{
				progressForm.Close();
				MessageBox.Show(this, "Сравнение отменено.", "Сравнение файлов", MessageBoxButtons.OK, MessageBoxIcon.Asterisk);
			}
			catch (Exception ex2)
			{
				progressForm.Close();
				MessageBox.Show(this, ex2.Message, "Сравнение файлов", MessageBoxButtons.OK, MessageBoxIcon.Hand);
			}
		}
		finally
		{
			if (cancellation != null)
			{
				((IDisposable)cancellation).Dispose();
			}
		}
	}

	private void ShowDirectoryComparison()
	{
		if (_leftPanel.IsFtpMode || _rightPanel.IsFtpMode || _leftPanel.IsArchiveMode || _rightPanel.IsArchiveMode || _leftPanel.IsSearchMode || _rightPanel.IsSearchMode)
		{
			MessageBox.Show(this, "Сравнение каталогов работает между двумя обычными локальными панелями.", "Сравнение каталогов", MessageBoxButtons.OK, MessageBoxIcon.Asterisk);
			return;
		}
		if (!Directory.Exists(_leftPanel.CurrentPath) || !Directory.Exists(_rightPanel.CurrentPath))
		{
			MessageBox.Show(this, "Один из каталогов недоступен.", "Сравнение каталогов", MessageBoxButtons.OK, MessageBoxIcon.Exclamation);
			return;
		}
		DirectoryCompareForm directoryCompareForm = _directoryCompareForm;
		if (directoryCompareForm != null && !directoryCompareForm.IsDisposed)
		{
			_directoryCompareForm.Show();
			_directoryCompareForm.BringToFront();
			return;
		}
		DirectoryCompareForm form = new DirectoryCompareForm(_leftPanel.CurrentPath, _rightPanel.CurrentPath);
		_directoryCompareForm = form;
		form.FormClosed += delegate
		{
			_directoryCompareForm = null;
		};
		form.SynchronizationRequested += delegate(object? _, DirectorySyncRequest request)
		{
			string value = ((request.Direction == DirectorySyncDirection.LeftToRight) ? "слева направо" : "справа налево");
			QueueOperation("Синхронизация каталогов", $"{request.Items.Count} элемент(ов), {value}", (IProgress<OperationProgress> progress, CancellationToken token) => DirectoryComparisonService.CopyAsync(request, progress, token), delegate
			{
				RefreshPanels();
				if (!form.IsDisposed)
				{
					_ = form.ReloadAsync();
				}
			});
		};
		form.ShowCentered(this);
	}

	private async Task DropFilesIntoPanelAsync(FilePanelDropEventArgs args)
	{
		List<FileSystemEntry> entries = (from FileSystemEntry entry in from entry in args.Paths.Where((string path) => File.Exists(path) || Directory.Exists(path)).Select(CreateEntryFromPath)
				where entry != null
				select entry
			where !entry.IsParent
			select entry).ToList();
		if (entries.Count == 0)
		{
			return;
		}
		if (_activePanel.IsArchiveMode)
		{
			await AddEntriesToArchiveAsync(_activePanel, entries);
			return;
		}
		if (!Directory.Exists(args.TargetDirectory))
		{
			MessageBox.Show(this, "Папка назначения не найдена.", "Drag && Drop", MessageBoxButtons.OK, MessageBoxIcon.Exclamation);
			return;
		}
		entries.RemoveAll((FileSystemEntry entry) => IsSamePath(entry.FullPath, Path.Combine(args.TargetDirectory, entry.Name)));
		if (entries.Count == 0)
		{
			UpdateStatus();
			return;
		}
		string title = ((args.Effect == DragDropEffects.Move) ? "Drag && Drop: перемещение" : "Drag && Drop: копирование");
		if (!ValidateDropTarget(entries, args.TargetDirectory, title))
		{
			return;
		}
		FileConflictPlan conflictPlan = await ResolveConflictsAsync(entries, args.TargetDirectory, title);
		if (conflictPlan != null)
		{
			QueueOperation(title, $"{entries.Count} элемент(ов) -> {args.TargetDirectory}", (IProgress<OperationProgress> progress, CancellationToken token) => (args.Effect != DragDropEffects.Move) ? FileOperations.CopyAsync(entries, args.TargetDirectory, progress, token, conflictPlan) : FileOperations.MoveAsync(entries, args.TargetDirectory, progress, token, conflictPlan), RefreshPanels);
			UpdateStatus();
			await Task.CompletedTask;
		}
	}

	private async void CreateFolder()
	{
		if (_activePanel.IsFtpMode)
		{
			CreateFtpFolderAsync();
			return;
		}
		string text = InputDialog.Show(this, "Новая папка", "Имя папки:", "Новая папка");
		if (string.IsNullOrWhiteSpace(text))
		{
			return;
		}
		FilePanel panel = _activePanel;
		try
		{
			string path = Path.GetFullPath(Path.Combine(panel.CurrentPath, text));
			using (PrivilegedFileOperations.BeginOperation(CancellationToken.None))
			{
				await Task.Run(delegate
				{
					PrivilegedFileOperations.CreateDirectory(path);
				});
				panel.RefreshList();
				panel.SelectPath(path);
			}
		}
		catch (OperationCanceledException)
		{
		}
		catch (Exception ex2)
		{
			MessageBox.Show(this, ex2.Message, "Новая папка", MessageBoxButtons.OK, MessageBoxIcon.Hand);
		}
	}

	private void RenameSelected()
	{
		if (_activePanel.IsArchiveMode)
		{
			FileSystemEntry fileSystemEntry = _activePanel.MarkedOrFocusedEntries.FirstOrDefault() ?? _activePanel.FocusedEntry;
			if (fileSystemEntry != null && !fileSystemEntry.IsParent)
			{
				RenameArchiveEntryAsync(_activePanel, fileSystemEntry);
			}
			return;
		}
		FileSystemEntry fileSystemEntry2 = _activePanel.MarkedOrFocusedEntries.FirstOrDefault() ?? _activePanel.FocusedEntry;
		if (fileSystemEntry2 != null && !fileSystemEntry2.IsParent)
		{
			if (_activePanel.IsFtpMode)
			{
				RenameFtpEntryAsync(fileSystemEntry2);
			}
			else
			{
				RenameEntry(fileSystemEntry2);
			}
		}
	}

	private void ShowBatchRename()
	{
		if (_activePanel.IsFtpMode || _activePanel.IsArchiveMode)
		{
			MessageBox.Show(this, "Групповое переименование сейчас работает с локальными файлами и папками.", "Групповое переименование", MessageBoxButtons.OK, MessageBoxIcon.Asterisk);
			return;
		}
		List<FileSystemEntry> list = _activePanel.MarkedOrFocusedEntries.ToList();
		if (list.Count == 0)
		{
			MessageBox.Show(this, "Ничего не выделено.", "Групповое переименование", MessageBoxButtons.OK, MessageBoxIcon.Asterisk);
			return;
		}
		using BatchRenameForm batchRenameForm = new BatchRenameForm(list);
		if (batchRenameForm.ShowDialog(this) != DialogResult.OK)
		{
			return;
		}
		List<BatchRenamePlan> plans = batchRenameForm.Plans.Where((BatchRenamePlan plan) => plan.HasChange).ToList();
		if (plans.Count == 0)
		{
			return;
		}
		FilePanel panel = _activePanel;
		QueueOperation("Групповое переименование", $"Элементов: {plans.Count}", (IProgress<OperationProgress> progress, CancellationToken token) => BatchRenameEngine.ApplyAsync(plans, progress, token), delegate
		{
			if (panel.IsSearchMode)
			{
				panel.LoadPath(panel.SettingsPath);
			}
			else
			{
				panel.RefreshList();
			}
			if (plans.Count == 1)
			{
				panel.SelectPath(plans[0].DestinationPath);
			}
		});
	}

	private async Task UndoBatchRenameAsync()
	{
		BatchRenameHistory history = BatchRenameStore.LoadHistory();
		if ((object)history == null || history.Entries.Count == 0)
		{
			MessageBox.Show(this, "Нет сохранённого массового переименования для отмены.", "Групповое переименование", MessageBoxButtons.OK, MessageBoxIcon.Asterisk);
		}
		else if (MessageBox.Show(this, $"Вернуть прежние имена для {history.Entries.Count} элемент(ов)?", "Отмена переименования", MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes)
		{
			QueueOperation("Отмена группового переименования", $"Элементов: {history.Entries.Count}", (IProgress<OperationProgress> progress, CancellationToken token) => BatchRenameEngine.UndoAsync(history.Entries, progress, token), delegate
			{
				BatchRenameStore.ClearHistory();
				RefreshPanels();
			});
			await Task.CompletedTask;
		}
	}

	private void RenamePanelEntry(FilePanel panel, FileSystemEntry entry)
	{
		SetActivePanel(panel);
		if (panel.IsArchiveMode)
		{
			RenameArchiveEntryAsync(panel, entry);
		}
		else if (panel.IsFtpMode)
		{
			RenameFtpEntryAsync(entry);
		}
		else
		{
			RenameEntry(entry);
		}
	}

	private async void RenameEntry(FileSystemEntry entry)
	{
		if (entry.IsParent)
		{
			return;
		}
		string text = InputDialog.Show(this, "Переименовать", "Новое имя:", entry.Name);
		if (string.IsNullOrWhiteSpace(text) || string.Equals(text, entry.Name, StringComparison.Ordinal))
		{
			return;
		}
		FilePanel panel = _activePanel;
		try
		{
			string destination = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(entry.FullPath) ?? panel.CurrentPath, text));
			using (PrivilegedFileOperations.BeginOperation(CancellationToken.None))
			{
				await Task.Run(delegate
				{
					if (entry.IsDirectory)
					{
						PrivilegedFileOperations.MoveDirectory(entry.FullPath, destination);
					}
					else
					{
						PrivilegedFileOperations.MoveFile(entry.FullPath, destination);
					}
				});
				panel.RefreshList();
				panel.SelectPath(destination);
			}
		}
		catch (OperationCanceledException)
		{
		}
		catch (Exception ex2)
		{
			MessageBox.Show(this, ex2.Message, "Переименовать", MessageBoxButtons.OK, MessageBoxIcon.Hand);
		}
	}

	private async Task CreateFtpFolderAsync()
	{
		if (!TryGetFtpSession(_activePanel, out IRemoteFileSession session, out FtpConnectionProfile _))
		{
			MessageBox.Show(this, "FTP-панель не подключена.", "FTP новая папка", MessageBoxButtons.OK, MessageBoxIcon.Exclamation);
			return;
		}
		string name = InputDialog.Show(this, "FTP новая папка", "Имя папки:", "Новая папка");
		if (!string.IsNullOrWhiteSpace(name))
		{
			await RunOperationAsync("FTP новая папка", async delegate(OperationContext context)
			{
				await session.CreateDirectoryAsync(FtpClientSession.CombineRemotePath(_activePanel.CurrentPath, name), context.CancellationToken);
			});
			await RefreshFtpPanelAsync(_activePanel);
			_activePanel.SelectPath(FtpClientSession.CombineRemotePath(_activePanel.CurrentPath, name));
		}
	}

	private async Task RenameFtpEntryAsync(FileSystemEntry entry)
	{
		if (!TryGetFtpSession(_activePanel, out IRemoteFileSession session, out FtpConnectionProfile _))
		{
			MessageBox.Show(this, "FTP-панель не подключена.", "FTP переименование", MessageBoxButtons.OK, MessageBoxIcon.Exclamation);
			return;
		}
		string text = InputDialog.Show(this, "FTP переименовать", "Новое имя:", entry.Name);
		if (!string.IsNullOrWhiteSpace(text) && !string.Equals(text, entry.Name, StringComparison.Ordinal))
		{
			string newPath = FtpClientSession.CombineRemotePath(FtpClientSession.ParentRemotePath(entry.FullPath), text);
			await RunOperationAsync("FTP переименование", async delegate(OperationContext context)
			{
				await session.RenameAsync(entry.FullPath, newPath, context.CancellationToken);
			});
			await RefreshFtpPanelAsync(_activePanel);
			_activePanel.SelectPath(newPath);
		}
	}

	private void DeleteSelected(bool permanent)
	{
		if (_activePanel.IsArchiveMode)
		{
			DeleteArchiveSelection();
			return;
		}
		if (_activePanel.IsFtpMode)
		{
			DeleteFtpSelectedAsync();
			return;
		}
		IReadOnlyList<FileSystemEntry> entries = GetSelectedEntries(permanent ? "Удаление безвозвратно" : "Удаление");
		if (entries == null)
		{
			return;
		}
		string text = (permanent ? $"Удалить безвозвратно: {entries.Count} элемент(ов)?" : $"Переместить в корзину: {entries.Count} элемент(ов)?");
		if (MessageBox.Show(this, text, "Удаление", MessageBoxButtons.YesNo, MessageBoxIcon.Exclamation) == DialogResult.Yes)
		{
			FilePanel activePanel = _activePanel;
			QueueOperation(permanent ? "Удаление безвозвратно" : "Удаление в корзину", $"Элементов: {entries.Count}", (IProgress<OperationProgress> progress, CancellationToken token) => FileOperations.DeleteAsync(entries, permanent, progress, token), activePanel.RefreshList);
		}
	}

	private async Task DeleteFtpSelectedAsync()
	{
		if (!TryGetFtpSession(_activePanel, out IRemoteFileSession session, out FtpConnectionProfile _))
		{
			MessageBox.Show(this, "FTP-панель не подключена.", "FTP удаление", MessageBoxButtons.OK, MessageBoxIcon.Exclamation);
			return;
		}
		IReadOnlyList<FileSystemEntry> entries = GetFtpSelectedEntries(_activePanel, "FTP удаление");
		if (entries == null || MessageBox.Show(this, $"Удалить на FTP: {entries.Count} элемент(ов)?", "FTP удаление", MessageBoxButtons.YesNo, MessageBoxIcon.Exclamation) != DialogResult.Yes)
		{
			return;
		}
		FilePanel panel = _activePanel;
		QueueOperation("FTP удаление", $"Элементов: {entries.Count}", async delegate(IProgress<OperationProgress> progress, CancellationToken token)
		{
			int completed = 0;
			int total = Math.Max(1, entries.Count);
			foreach (FileSystemEntry entry in entries)
			{
				progress.Report(new OperationProgress(completed, total, "Удаление: " + entry.FullPath, 0L, 0L));
				await DeleteFtpEntryAsync(session, entry, token);
				completed++;
				progress.Report(new OperationProgress(completed, total, entry.Name, 0L, 0L));
			}
		}, delegate
		{
			RefreshFtpPanelAsync(panel);
		});
		await Task.CompletedTask;
	}

	private async Task CreateZipAsync()
	{
		if (_activePanel.IsFtpMode || PassivePanel.IsFtpMode || _activePanel.IsArchiveMode || PassivePanel.IsArchiveMode)
		{
			MessageBox.Show(this, "ZIP-операции пока работают только между локальными панелями.", "ZIP", MessageBoxButtons.OK, MessageBoxIcon.Asterisk);
			return;
		}
		IReadOnlyList<FileSystemEntry> entries = GetSelectedEntries("ZIP");
		if (entries != null)
		{
			string zipPath = CreateUniqueZipPath(entries, PassivePanel.CurrentPath);
			FilePanel targetPanel = PassivePanel;
			QueueOperation("Упаковка ZIP", zipPath, (IProgress<OperationProgress> progress, CancellationToken token) => FileOperations.CreateZipAsync(entries, zipPath, progress, token), delegate
			{
				RefreshPanels();
				targetPanel.SelectPath(zipPath);
			});
			await Task.CompletedTask;
		}
	}

	private async Task ExtractZipAsync()
	{
		if (_activePanel.IsArchiveMode)
		{
			await ExtractArchiveSelectionAsync();
			return;
		}
		if (_activePanel.IsFtpMode || PassivePanel.IsFtpMode || PassivePanel.IsArchiveMode)
		{
			MessageBox.Show(this, "ZIP-операции пока работают только между локальными панелями.", "Распаковка ZIP", MessageBoxButtons.OK, MessageBoxIcon.Asterisk);
			return;
		}
		List<FileSystemEntry> list = _activePanel.MarkedOrFocusedEntries.Where((FileSystemEntry entry) => !entry.IsDirectory && FileOperations.IsArchiveFile(entry.FullPath)).ToList();
		if (list.Count == 0)
		{
			MessageBox.Show(this, "Выберите один или несколько архивов ZIP, 7z или RAR.", "Распаковка архива", MessageBoxButtons.OK, MessageBoxIcon.Asterisk);
			return;
		}
		string text = ((list.Count == 1) ? ("Распаковать архив в целевую панель?\n\n" + PassivePanel.CurrentPath) : $"Распаковать {list.Count} архива в отдельные папки целевой панели?\n\n{PassivePanel.CurrentPath}");
		if (MessageBox.Show(this, text, "Распаковка архива", MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes)
		{
			List<string> paths = list.Select((FileSystemEntry entry) => entry.FullPath).ToList();
			string targetDirectory = PassivePanel.CurrentPath;
			QueueOperation("Распаковка архива", $"{paths.Count} архив(ов) -> {targetDirectory}", (IProgress<OperationProgress> progress, CancellationToken token) => FileOperations.ExtractZipAsync(paths, targetDirectory, progress, token), RefreshPanels);
		}
	}

	private void ShowSearch()
	{
		if (_activePanel.IsFtpMode)
		{
			MessageBox.Show(this, "Поиск сейчас работает по локальным папкам. Для FTP используйте навигацию панели.", "Поиск", MessageBoxButtons.OK, MessageBoxIcon.Asterisk);
			return;
		}
		using SearchForm searchForm = new SearchForm(_activePanel.CurrentPath);
		searchForm.OpenRequested += delegate(string path)
		{
			string text = (Directory.Exists(path) ? Path.GetDirectoryName(path.TrimEnd(Path.DirectorySeparatorChar)) : Path.GetDirectoryName(path));
			if (string.IsNullOrWhiteSpace(text))
			{
				text = path;
			}
			_activePanel.LoadPath(text);
			_activePanel.SelectPath(path);
			_activePanel.FocusList();
		};
		searchForm.FeedResultsRequested += delegate(IReadOnlyList<FileSystemEntry> entries, string caption)
		{
			_activePanel.LoadSearchResults(entries, caption);
			_activePanel.FocusList();
			UpdateStatus();
		};
		searchForm.ShowDialog(this);
	}

	private void ShowHashes()
	{
		if (_activePanel.IsFtpMode || _activePanel.IsArchiveMode)
		{
			MessageBox.Show(this, "Контрольные суммы вычисляются для локальных файлов. Сначала скачайте или распакуйте выбранное.", "Контрольные суммы", MessageBoxButtons.OK, MessageBoxIcon.Asterisk);
			return;
		}
		List<string> list = (from entry in _activePanel.MarkedOrFocusedEntries
			where !entry.IsDirectory && !entry.IsParent && File.Exists(entry.FullPath)
			select entry.FullPath).ToList();
		if (list.Count == 0)
		{
			MessageBox.Show(this, "Выберите один или несколько файлов.", "Контрольные суммы", MessageBoxButtons.OK, MessageBoxIcon.Asterisk);
			return;
		}
		using HashesForm hashesForm = new HashesForm(list);
		hashesForm.ShowDialog(this);
	}

	private void ShowDuplicateFinder()
	{
		if (_activePanel.IsFtpMode || _activePanel.IsArchiveMode)
		{
			MessageBox.Show(this, "Поиск одинаковых файлов работает в локальных каталогах.", "Поиск дубликатов", MessageBoxButtons.OK, MessageBoxIcon.Asterisk);
			return;
		}
		using DuplicateFinderForm duplicateFinderForm = new DuplicateFinderForm(_activePanel.SettingsPath);
		duplicateFinderForm.OpenRequested += delegate(string path)
		{
			string directoryName = Path.GetDirectoryName(path);
			if (directoryName != null)
			{
				_activePanel.LoadPath(directoryName);
				_activePanel.SelectPath(path);
				_activePanel.FocusList();
			}
		};
		duplicateFinderForm.FeedResultsRequested += delegate(IReadOnlyList<FileSystemEntry> entries, string caption)
		{
			_activePanel.LoadSearchResults(entries, caption);
			_activePanel.FocusList();
			UpdateStatus();
		};
		duplicateFinderForm.ShowDialog(this);
	}

	private void ShowProperties()
	{
		if (_activePanel.IsFtpMode || _activePanel.IsArchiveMode)
		{
			MessageBox.Show(this, "Свойства с изменением дат и атрибутов доступны для локальных файлов и папок.", "Свойства", MessageBoxButtons.OK, MessageBoxIcon.Asterisk);
			return;
		}
		FileSystemEntry focusedEntry = _activePanel.FocusedEntry;
		if (focusedEntry == null || focusedEntry.IsParent)
		{
			return;
		}
		try
		{
			using FilePropertiesForm filePropertiesForm = new FilePropertiesForm(focusedEntry.FullPath);
			if (filePropertiesForm.ShowDialog(this) == DialogResult.OK)
			{
				_activePanel.RefreshList();
				_activePanel.SelectPath(focusedEntry.FullPath);
			}
		}
		catch (Exception ex)
		{
			MessageBox.Show(this, ex.Message, "Свойства", MessageBoxButtons.OK, MessageBoxIcon.Hand);
		}
	}

	private async void ShowFtpClient()
	{
		FilePanel activePanel = _activePanel;
		using FtpConnectionManagerForm connectionManager = new FtpConnectionManagerForm(_settings.FtpConnections, _settings.FtpConnectionGroups, activePanel.SettingsPath);
		DialogResult num = connectionManager.ShowDialog(this);
		if (connectionManager.ProfilesChanged)
		{
			_settings.FtpConnections = connectionManager.Profiles.Select((FtpConnectionProfile profile) => profile.Clone()).ToList();
			_settings.FtpConnectionGroups = connectionManager.Groups.ToList();
			AppSettingsStore.Save(_settings);
		}
		if (num == DialogResult.OK && connectionManager.SelectedProfile != null)
		{
			await ConnectFtpPanelAsync(activePanel, connectionManager.SelectedProfile);
		}
	}

	private async Task ConnectFtpPanelAsync(FilePanel panel, FtpConnectionProfile profile)
	{
		await RunOperationAsync("FTP подключение", async delegate(OperationContext context)
		{
			DisconnectFtpPanel(panel);
			IRemoteFileSession remoteFileSession2;
			if (profile.Protocol != RemoteConnectionProtocol.Sftp)
			{
				IRemoteFileSession remoteFileSession = new FtpClientSession();
				remoteFileSession2 = remoteFileSession;
			}
			else
			{
				IRemoteFileSession remoteFileSession = new SftpClientSession();
				remoteFileSession2 = remoteFileSession;
			}
			IRemoteFileSession session = remoteFileSession2;
			try
			{
				await session.ConnectAsync(CreateFtpOptions(profile), context.CancellationToken);
				if (!string.IsNullOrWhiteSpace(profile.RemoteDirectory) && profile.RemoteDirectory.Trim() != "/")
				{
					await session.ChangeDirectoryAsync(profile.RemoteDirectory.Trim(), context.CancellationToken);
				}
				IReadOnlyList<FtpRemoteEntry> remoteEntries = await session.ListAsync(context.CancellationToken);
				_ftpSessions[panel] = session;
				_ftpProfiles[panel] = profile.Clone();
				panel.LoadFtpEntries(profile.Name, session.CurrentDirectory, remoteEntries);
			}
			catch
			{
				session.Dispose();
				throw;
			}
		});
		SetActivePanel(panel);
		panel.FocusList();
	}

	private async Task RefreshFtpPanelAsync(FilePanel panel)
	{
		if (!TryGetFtpSession(panel, out IRemoteFileSession session, out FtpConnectionProfile profile))
		{
			return;
		}
		try
		{
			string focusedPath = panel.FocusedEntry?.FullPath;
			IReadOnlyList<FtpRemoteEntry> remoteEntries = await session.ListAsync(CancellationToken.None);
			panel.LoadFtpEntries(profile.Name, session.CurrentDirectory, remoteEntries, focusedPath);
		}
		catch (Exception ex)
		{
			MessageBox.Show(this, ex.Message, "FTP обновление", MessageBoxButtons.OK, MessageBoxIcon.Hand);
		}
	}

	private async Task ChangeFtpDirectoryAsync(FilePanel panel, string path)
	{
		if (TryGetFtpSession(panel, out IRemoteFileSession session, out FtpConnectionProfile profile))
		{
			await RunOperationAsync("FTP переход", async delegate(OperationContext context)
			{
				string previousPath = session.CurrentDirectory;
				await session.ChangeDirectoryAsync(path, context.CancellationToken);
				IReadOnlyList<FtpRemoteEntry> remoteEntries = await session.ListAsync(context.CancellationToken);
				string selectPathAfterLoad = (IsFtpParentNavigation(previousPath, session.CurrentDirectory) ? previousPath : null);
				panel.LoadFtpEntries(profile.Name, session.CurrentDirectory, remoteEntries, selectPathAfterLoad);
			});
			panel.FocusList();
			UpdateStatus();
		}
	}

	private async Task OpenFtpEntryAsync(FilePanel panel, FileSystemEntry entry)
	{
		if (entry.IsDirectory)
		{
			await ChangeFtpDirectoryAsync(panel, entry.FullPath);
		}
		else
		{
			MessageBox.Show(this, "FTP-файл можно скачать в соседнюю панель клавишей F5.", "FTP", MessageBoxButtons.OK, MessageBoxIcon.Asterisk);
		}
	}

	private static bool IsFtpParentNavigation(string previousPath, string currentPath)
	{
		string text = FtpClientSession.NormalizeRemotePath(previousPath);
		string b = FtpClientSession.NormalizeRemotePath(currentPath);
		if (!string.Equals(text, b, StringComparison.Ordinal))
		{
			return string.Equals(FtpClientSession.ParentRemotePath(text), b, StringComparison.Ordinal);
		}
		return false;
	}

	private void DisconnectFtpPanel(FilePanel panel)
	{
		if (_ftpSessions.Remove(panel, out IRemoteFileSession value))
		{
			value.Dispose();
		}
		_ftpProfiles.Remove(panel);
	}

	private void DisposeFtpSessions()
	{
		foreach (IRemoteFileSession value in _ftpSessions.Values)
		{
			value.Dispose();
		}
		_ftpSessions.Clear();
		_ftpProfiles.Clear();
	}

	private bool TryGetFtpSession(FilePanel panel, out IRemoteFileSession session, out FtpConnectionProfile profile)
	{
		if (_ftpSessions.TryGetValue(panel, out session) && _ftpProfiles.TryGetValue(panel, out profile))
		{
			return true;
		}
		session = null;
		profile = null;
		return false;
	}

	private static FtpConnectionOptions CreateFtpOptions(FtpConnectionProfile profile)
	{
		return new FtpConnectionOptions
		{
			Host = profile.Host.Trim(),
			Port = profile.Port,
			UserName = (profile.Anonymous ? "anonymous" : profile.UserName.Trim()),
			Password = (profile.Anonymous ? "guest@" : profile.Password),
			UseTls = (profile.Protocol == RemoteConnectionProtocol.FtpsExplicit),
			AcceptAnyCertificate = profile.AcceptAnyCertificate,
			ResumeTransfers = profile.ResumeTransfers,
			AutoReconnect = profile.AutoReconnect,
			SpeedLimitKbps = profile.SpeedLimitKbps
		};
	}

	private void ShowFtpServer()
	{
		using FtpServerForm ftpServerForm = new FtpServerForm(_activePanel.SettingsPath);
		ftpServerForm.ShowDialog(this);
	}

	private void ShowShellContextMenu(FilePanelShellContextMenuEventArgs args)
	{
		try
		{
			if (ShellContextMenu.Show(this, args.Paths, args.ScreenLocation))
			{
				BeginInvoke(RefreshPanels);
			}
		}
		catch (Exception ex)
		{
			MessageBox.Show(this, ex.Message, "Меню Windows", MessageBoxButtons.OK, MessageBoxIcon.Hand);
		}
	}

	private void RunCommandLine()
	{
		string text = _commandBox.Text.Trim();
		if (string.IsNullOrWhiteSpace(text))
		{
			return;
		}
		try
		{
			Process.Start(new ProcessStartInfo("cmd.exe", "/c " + text)
			{
				WorkingDirectory = (Directory.Exists(_activePanel.SettingsPath) ? _activePanel.SettingsPath : Environment.CurrentDirectory),
				UseShellExecute = true
			});
			_commandBox.Clear();
		}
		catch (Exception ex)
		{
			MessageBox.Show(this, ex.Message, "Командная строка", MessageBoxButtons.OK, MessageBoxIcon.Hand);
		}
	}

	private void InsertFocusedPathIntoCommandLine()
	{
		FileSystemEntry focusedEntry = _activePanel.FocusedEntry;
		string value = ((!string.IsNullOrWhiteSpace(focusedEntry?.FullPath)) ? focusedEntry.FullPath : _activePanel.CurrentPath);
		if (!string.IsNullOrWhiteSpace(value))
		{
			InsertTextIntoCommandLine(QuoteCommandArgument(value));
		}
	}

	private void InsertTextIntoCommandLine(string text)
	{
		int selectionStart = _commandBox.SelectionStart;
		int selectionLength = _commandBox.SelectionLength;
		string text2 = _commandBox.Text.Substring(0, selectionStart);
		string text3 = _commandBox.Text;
		int num = selectionStart + selectionLength;
		string text4 = text3.Substring(num, text3.Length - num);
		if (text2.Length > 0)
		{
			if (!char.IsWhiteSpace(text2[text2.Length - 1]) && !text.StartsWith(' '))
			{
				text = " " + text;
			}
		}
		if (text4.Length > 0 && !char.IsWhiteSpace(text4[0]) && !text.EndsWith(' '))
		{
			text += " ";
		}
		_commandBox.Text = text2 + text + text4;
		_commandBox.SelectionStart = text2.Length + text.Length;
		_commandBox.SelectionLength = 0;
		_commandBox.Focus();
	}

	private static string QuoteCommandArgument(string value)
	{
		return "\"" + value.Replace("\"", "\"\"") + "\"";
	}

	private IReadOnlyList<FileSystemEntry>? GetSelectedEntries(string title)
	{
		IReadOnlyList<FileSystemEntry> markedOrFocusedEntries = _activePanel.MarkedOrFocusedEntries;
		if (markedOrFocusedEntries.Count == 0)
		{
			MessageBox.Show(this, "Ничего не выделено.", title, MessageBoxButtons.OK, MessageBoxIcon.Asterisk);
			return null;
		}
		return markedOrFocusedEntries;
	}

	private FileSystemEntry? GetSingleCompareFile(FilePanel panel, string panelName)
	{
		List<FileSystemEntry> list = panel.MarkedOrFocusedEntries.ToList();
		if (list.Count != 1)
		{
			MessageBox.Show(this, "В " + panelName + " панели выберите ровно один файл.", "Сравнение файлов", MessageBoxButtons.OK, MessageBoxIcon.Asterisk);
			return null;
		}
		FileSystemEntry fileSystemEntry = list[0];
		if (fileSystemEntry.IsDirectory)
		{
			MessageBox.Show(this, "В " + panelName + " панели выбрана папка. Нужен файл.", "Сравнение файлов", MessageBoxButtons.OK, MessageBoxIcon.Asterisk);
			return null;
		}
		return fileSystemEntry;
	}

	private void ShowCompareResult(FileSystemEntry left, FileSystemEntry right, FileCompareResult result)
	{
		if (result.AreEqual)
		{
			MessageBox.Show(this, $"Файлы одинаковы.\n\n{left.FullPath}\n{right.FullPath}\n\nРазмер: {FormatBytes(result.LeftLength)}", "Сравнение файлов", MessageBoxButtons.OK, MessageBoxIcon.Asterisk);
			return;
		}
		long? firstDifferenceOffset = result.FirstDifferenceOffset;
		object obj;
		if (firstDifferenceOffset.HasValue)
		{
			long valueOrDefault = firstDifferenceOffset.GetValueOrDefault();
			obj = $"Первое отличие: байт {valueOrDefault:N0} (0x{valueOrDefault:X}).";
		}
		else
		{
			obj = $"Размеры отличаются: {FormatBytes(result.LeftLength)} и {FormatBytes(result.RightLength)}.";
		}
		string value = (string)obj;
		MessageBox.Show(this, $"Файлы отличаются.\n\n{left.FullPath}\n{right.FullPath}\n\n{value}", "Сравнение файлов", MessageBoxButtons.OK, MessageBoxIcon.Exclamation);
	}

	private void CopySelectionToClipboard(bool cut)
	{
		if (_activePanel.IsFtpMode || _activePanel.IsArchiveMode)
		{
			MessageBox.Show(this, _activePanel.IsArchiveMode ? "Буфер Windows работает с обычными локальными файлами. Из ZIP используйте F5 для распаковки." : "Буфер Windows работает с локальными файлами. Для FTP используйте F5/F6.", cut ? "Вырезать" : "Копировать", MessageBoxButtons.OK, MessageBoxIcon.Asterisk);
			return;
		}
		IReadOnlyList<FileSystemEntry> selectedEntries = GetSelectedEntries(cut ? "Вырезать" : "Копировать");
		if (selectedEntries != null)
		{
			string[] data = selectedEntries.Select((FileSystemEntry entry) => entry.FullPath).ToArray();
			DataObject dataObject = new DataObject();
			dataObject.SetData(DataFormats.FileDrop, data);
			dataObject.SetData("Preferred DropEffect", new MemoryStream(BitConverter.GetBytes((!cut) ? 1 : 2)));
			Clipboard.SetDataObject(dataObject, copy: true);
			UpdateStatus();
		}
	}

	private async Task PasteFromClipboardAsync()
	{
		if (_activePanel.IsFtpMode || _activePanel.IsArchiveMode)
		{
			MessageBox.Show(this, _activePanel.IsArchiveMode ? "Вставка внутрь ZIP пока не поддержана." : "Вставка из буфера в FTP пока не поддержана. Для закачки откройте FTP в соседней панели и нажмите F5 на локальных файлах.", "Вставка", MessageBoxButtons.OK, MessageBoxIcon.Asterisk);
			return;
		}
		if (!Clipboard.ContainsFileDropList())
		{
			MessageBox.Show(this, "В буфере обмена нет файлов.", "Вставка", MessageBoxButtons.OK, MessageBoxIcon.Asterisk);
			return;
		}
		List<FileSystemEntry> entries = (from entry in (from string path in Clipboard.GetFileDropList()
				where File.Exists(path) || Directory.Exists(path)
				select path).Select(CreateEntryFromPath)
			where entry != null
			select entry).Cast<FileSystemEntry>().ToList();
		if (entries.Count == 0)
		{
			MessageBox.Show(this, "Файлы из буфера обмена не найдены.", "Вставка", MessageBoxButtons.OK, MessageBoxIcon.Asterisk);
			return;
		}
		FileConflictPlan conflictPlan = await ResolveConflictsAsync(entries, _activePanel.CurrentPath, "Вставка");
		if (conflictPlan != null)
		{
			bool move = GetClipboardDropEffect() == 2;
			string targetDirectory = _activePanel.CurrentPath;
			QueueOperation(move ? "Вставка с перемещением" : "Вставка с копированием", $"{entries.Count} элемент(ов) -> {targetDirectory}", (IProgress<OperationProgress> progress, CancellationToken token) => (!move) ? FileOperations.CopyAsync(entries, targetDirectory, progress, token, conflictPlan) : FileOperations.MoveAsync(entries, targetDirectory, progress, token, conflictPlan), RefreshPanels);
			await Task.CompletedTask;
		}
	}

	private void ShowQuickLaunchEmptyMenu(Point screenLocation)
	{
		ContextMenuStrip menu = new ContextMenuStrip();
		menu.Closed += delegate
		{
			DisposeContextMenuLater(menu);
		};
		menu.Items.Add("Добавить файл...", null, delegate
		{
			AddQuickLaunchByDialog();
		});
		FileSystemEntry focused = _activePanel.FocusedEntry;
		if (focused != null && !focused.IsParent)
		{
			menu.Items.Add("Добавить текущий элемент", null, delegate
			{
				AddQuickLaunchPaths(new string[1] { focused.FullPath });
			});
		}
		if (_quickLaunchEntries.Count > 0)
		{
			menu.Items.Add(new ToolStripSeparator());
			menu.Items.Add("Очистить быстрый запуск", null, delegate
			{
				ClearQuickLaunch();
			});
		}
		menu.Show(screenLocation);
	}

	private void ShowQuickLaunchItemMenu(QuickLaunchEntry entry, Point screenLocation)
	{
		ContextMenuStrip menu = new ContextMenuStrip();
		menu.Closed += delegate
		{
			DisposeContextMenuLater(menu);
		};
		menu.Items.Add("Запустить", null, delegate
		{
			LaunchQuickEntry(entry);
		});
		menu.Items.Add("Открыть папку", null, delegate
		{
			OpenQuickEntryFolder(entry);
		});
		menu.Items.Add(new ToolStripSeparator());
		menu.Items.Add("Убрать с панели", null, delegate
		{
			RemoveQuickLaunchEntry(entry);
		});
		menu.Show(screenLocation);
	}

	private void AddQuickLaunchByDialog()
	{
		using OpenFileDialog openFileDialog = new OpenFileDialog
		{
			Title = "Добавить в быстрый запуск",
			Filter = "Все файлы (*.*)|*.*",
			Multiselect = true,
			InitialDirectory = _activePanel.CurrentPath
		};
		if (openFileDialog.ShowDialog(this) == DialogResult.OK)
		{
			AddQuickLaunchPaths(openFileDialog.FileNames);
		}
	}

	private void AddQuickLaunchPaths(IEnumerable<string> paths)
	{
		bool flag = false;
		foreach (string path in paths)
		{
			if (!string.IsNullOrWhiteSpace(path) && (File.Exists(path) || Directory.Exists(path)))
			{
				string fullPath = Path.GetFullPath(path);
				if (!_quickLaunchEntries.Any((QuickLaunchEntry entry) => string.Equals(entry.Path, fullPath, StringComparison.OrdinalIgnoreCase)))
				{
					_quickLaunchEntries.Add(new QuickLaunchEntry
					{
						Path = fullPath
					});
					flag = true;
				}
			}
		}
		if (flag)
		{
			SaveAndRefreshQuickLaunch();
		}
	}

	private void RemoveQuickLaunchEntry(QuickLaunchEntry entry)
	{
		_quickLaunchEntries.RemoveAll((QuickLaunchEntry item) => string.Equals(item.Path, entry.Path, StringComparison.OrdinalIgnoreCase));
		SaveAndRefreshQuickLaunch();
	}

	private void ClearQuickLaunch()
	{
		if (MessageBox.Show(this, "Очистить пользовательские значки быстрого запуска?", "Быстрый запуск", MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes)
		{
			_quickLaunchEntries.Clear();
			SaveAndRefreshQuickLaunch();
		}
	}

	private void SaveAndRefreshQuickLaunch()
	{
		QuickLaunchStore.Save(_quickLaunchEntries);
		RebuildQuickLaunchBar();
	}

	private void LaunchQuickEntry(QuickLaunchEntry entry)
	{
		try
		{
			Process.Start(new ProcessStartInfo(entry.Path)
			{
				UseShellExecute = true
			});
		}
		catch (Exception ex)
		{
			MessageBox.Show(this, ex.Message, "Быстрый запуск", MessageBoxButtons.OK, MessageBoxIcon.Hand);
		}
	}

	private void OpenQuickEntryFolder(QuickLaunchEntry entry)
	{
		try
		{
			string text = (Directory.Exists(entry.Path) ? entry.Path : Path.GetDirectoryName(entry.Path));
			if (!string.IsNullOrWhiteSpace(text) && Directory.Exists(text))
			{
				Process.Start(new ProcessStartInfo(text)
				{
					UseShellExecute = true
				});
			}
		}
		catch (Exception ex)
		{
			MessageBox.Show(this, ex.Message, "Быстрый запуск", MessageBoxButtons.OK, MessageBoxIcon.Hand);
		}
	}

	private bool ConfirmConflicts(IReadOnlyList<FileSystemEntry> entries, string targetDirectory, string title)
	{
		if (!FileOperations.HasTopLevelConflicts(entries, targetDirectory))
		{
			return true;
		}
		return MessageBox.Show(this, "В целевой панели уже есть элементы с такими именами. Заменить существующие файлы?", title, MessageBoxButtons.YesNo, MessageBoxIcon.Exclamation) == DialogResult.Yes;
	}

	private async Task<FileConflictPlan?> ResolveConflictsAsync(IReadOnlyList<FileSystemEntry> entries, string targetDirectory, string title)
	{
		if (!FileOperations.HasTopLevelConflicts(entries, targetDirectory))
		{
			return new FileConflictPlan(Array.Empty<(string, FileConflictAction)>());
		}
		CancellationTokenSource cancellation = new CancellationTokenSource();
		try
		{
			using ProgressForm progressForm = new ProgressForm("Проверка совпадений");
			progressForm.CancelRequested += delegate
			{
				cancellation.Cancel();
			};
			Progress<OperationProgress> progress = new Progress<OperationProgress>(progressForm.SetProgress);
			progressForm.ShowCentered(this);
			IReadOnlyList<FileConflict> readOnlyList;
			try
			{
				readOnlyList = await FileOperations.FindConflictsAsync(entries, targetDirectory, progress, cancellation.Token);
			}
			catch (OperationCanceledException)
			{
				return null;
			}
			catch (Exception ex2)
			{
				MessageBox.Show(this, ex2.Message, title, MessageBoxButtons.OK, MessageBoxIcon.Hand);
				return null;
			}
			finally
			{
				progressForm.Close();
			}
			return (readOnlyList.Count == 0) ? new FileConflictPlan(Array.Empty<(string, FileConflictAction)>()) : ConflictResolutionForm.Resolve(this, title, readOnlyList);
		}
		finally
		{
			if (cancellation != null)
			{
				((IDisposable)cancellation).Dispose();
			}
		}
	}

	private bool ValidateDropTarget(IReadOnlyList<FileSystemEntry> entries, string targetDirectory, string title)
	{
		foreach (FileSystemEntry item in entries.Where((FileSystemEntry entry) => entry.IsDirectory))
		{
			if (IsSameOrChildPath(targetDirectory, item.FullPath))
			{
				MessageBox.Show(this, "Нельзя копировать или перемещать папку внутрь самой себя.", title, MessageBoxButtons.OK, MessageBoxIcon.Exclamation);
				return false;
			}
		}
		return true;
	}

	private static FileSystemEntry? CreateEntryFromPath(string path)
	{
		try
		{
			if (Directory.Exists(path))
			{
				DirectoryInfo directoryInfo = new DirectoryInfo(path);
				return new FileSystemEntry(directoryInfo.Name, directoryInfo.FullName, isDirectory: true, isParent: false, null, directoryInfo.LastWriteTime, directoryInfo.Attributes);
			}
			if (File.Exists(path))
			{
				FileInfo fileInfo = new FileInfo(path);
				return new FileSystemEntry(fileInfo.Name, fileInfo.FullName, isDirectory: false, isParent: false, fileInfo.Length, fileInfo.LastWriteTime, fileInfo.Attributes);
			}
		}
		catch
		{
			return null;
		}
		return null;
	}

	private static int GetClipboardDropEffect()
	{
		try
		{
			if (Clipboard.GetDataObject()?.GetData("Preferred DropEffect") is MemoryStream memoryStream)
			{
				byte[] array = memoryStream.ToArray();
				return (array.Length < 4) ? 1 : BitConverter.ToInt32(array, 0);
			}
		}
		catch
		{
			return 1;
		}
		return 1;
	}

	private static bool IsSamePath(string first, string second)
	{
		try
		{
			return string.Equals(NormalizePathForCompare(first), NormalizePathForCompare(second), StringComparison.OrdinalIgnoreCase);
		}
		catch
		{
			return false;
		}
	}

	private static bool IsSameOrChildPath(string candidatePath, string rootPath)
	{
		try
		{
			string text = EnsureTrailingSeparator(NormalizePathForCompare(candidatePath));
			string value = EnsureTrailingSeparator(NormalizePathForCompare(rootPath));
			return text.StartsWith(value, StringComparison.OrdinalIgnoreCase);
		}
		catch
		{
			return false;
		}
	}

	private static string NormalizePathForCompare(string path)
	{
		return Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
	}

	private static string EnsureTrailingSeparator(string path)
	{
		if (!path.EndsWith(Path.DirectorySeparatorChar))
		{
			return path + Path.DirectorySeparatorChar;
		}
		return path;
	}

	private static string FormatCommandPath(string path)
	{
		if (string.IsNullOrWhiteSpace(path))
		{
			return ">";
		}
		if (path.StartsWith("ftp:", StringComparison.OrdinalIgnoreCase))
		{
			string text = path.Replace('\\', '/');
			if (!text.EndsWith(":/", StringComparison.Ordinal))
			{
				return text.TrimEnd('/') + ">";
			}
			return text + ">";
		}
		string pathRoot = Path.GetPathRoot(path);
		if (!string.IsNullOrWhiteSpace(pathRoot) && string.Equals(path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar), pathRoot.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar), StringComparison.OrdinalIgnoreCase))
		{
			return pathRoot + ">";
		}
		return path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + ">";
	}

	private static string CreateUniqueZipPath(IReadOnlyList<FileSystemEntry> entries, string targetDirectory)
	{
		string text = ((entries.Count != 1) ? "archive" : (entries[0].IsDirectory ? entries[0].Name : Path.GetFileNameWithoutExtension(entries[0].Name)));
		if (string.IsNullOrWhiteSpace(text))
		{
			text = "archive";
		}
		char[] invalidFileNameChars = Path.GetInvalidFileNameChars();
		foreach (char oldChar in invalidFileNameChars)
		{
			text = text.Replace(oldChar, '_');
		}
		string text2 = Path.Combine(targetDirectory, text + ".zip");
		int num = 2;
		while (File.Exists(text2) || Directory.Exists(text2))
		{
			text2 = Path.Combine(targetDirectory, $"{text} ({num}).zip");
			num++;
		}
		return text2;
	}

	private static string FormatBytes(long value)
	{
		string[] array = new string[5] { "Б", "КБ", "МБ", "ГБ", "ТБ" };
		double num = value;
		int num2 = 0;
		while (num >= 1024.0 && num2 < array.Length - 1)
		{
			num /= 1024.0;
			num2++;
		}
		if (num2 == 0)
		{
			return $"{value:N0} {array[num2]}";
		}
		return $"{num:N1} {array[num2]}";
	}

	private async Task RunOperationAsync(string title, Func<OperationContext, Task> operation)
	{
		CancellationTokenSource cancellation = new CancellationTokenSource();
		try
		{
			using ProgressForm progressForm = new ProgressForm(title);
			progressForm.CancelRequested += delegate
			{
				cancellation.Cancel();
			};
			Progress<OperationProgress> progress = new Progress<OperationProgress>(progressForm.SetProgress);
			progressForm.ShowCentered(this);
			try
			{
				await operation(new OperationContext(progress, cancellation.Token));
			}
			catch (OperationCanceledException)
			{
				MessageBox.Show(this, "Операция отменена.", title, MessageBoxButtons.OK, MessageBoxIcon.Asterisk);
			}
			catch (Exception ex2)
			{
				MessageBox.Show(this, ex2.Message, title, MessageBoxButtons.OK, MessageBoxIcon.Hand);
			}
			finally
			{
				progressForm.Close();
			}
		}
		finally
		{
			if (cancellation != null)
			{
				((IDisposable)cancellation).Dispose();
			}
		}
	}

	private void QueueOperation(string title, string details, Func<IProgress<OperationProgress>, CancellationToken, Task> operation, Action? completed = null)
	{
		Action completed2 = ((completed == null) ? null : ((Action)delegate
		{
			RunOnUiThread(completed);
		}));
		QueuedOperation item = _operationQueue.Enqueue(title, details, async delegate(IProgress<OperationProgress> progress, CancellationToken token)
		{
			using (PrivilegedFileOperations.BeginOperation(token))
			{
				try
				{
					await operation(progress, token);
				}
				finally
				{
					RunOnUiThread(delegate
					{
						_leftPanel.RequestLocalRefresh();
						_rightPanel.RequestLocalRefresh();
					});
				}
			}
		}, completed2);
		if (_operationProgressForm == null || _operationProgressForm.IsDisposed)
		{
			_operationProgressForm = new OperationProgressForm(_operationQueue);
			_operationProgressForm.FormClosed += delegate
			{
				_operationProgressForm = null;
			};
		}
		_operationProgressForm.ShowFor(this, item);
	}

	private void ShowOperationQueue()
	{
		if (_operationQueueForm == null || _operationQueueForm.IsDisposed)
		{
			_operationQueueForm = new OperationQueueForm(_operationQueue);
			_operationQueueForm.FormClosed += delegate
			{
				_operationQueueForm = null;
			};
		}
		_operationQueueForm.ShowCentered(this);
	}

	private void RunOnUiThread(Action action)
	{
		if (!base.IsDisposed && !base.Disposing)
		{
			if (base.InvokeRequired)
			{
				BeginInvoke(action);
			}
			else
			{
				action();
			}
		}
	}

	private void ShowAbout()
	{
		MessageBox.Show(this, "AZERTY Commander 0.1.0.161\nPrivalov Oleg\nСборка: 2026-12-13 23:36:21 +03:00\n\nTab переключить панель\nF3 просмотр файла\nF5 копирование\nF6 перемещение\nF7 новая папка\nF8/Del удалить в корзину\nShift+Del удалить безвозвратно\nIns выделить и вниз\nNum+ добавить выделение по маске\nNum- убрать выделение по маске\nNum* выделить всё\nF2 или спокойный второй клик переименовать\nCtrl+M групповое переименование с предпросмотром\nПравый клик открывает меню Windows\nCtrl+C/Ctrl+Insert копировать\nCtrl+X вырезать\nCtrl+V/Shift+Insert вставить\nCtrl+D избранные каталоги\nCtrl+F поиск, найденное можно вывести в панель\nCtrl+Shift+Enter в командной строке вставляет полный путь\nСравнение файлов: левый против правого побайтово\nСравнение каталогов: различия и синхронизация в обе стороны\nОчередь операций: скорость, время, пауза и отмена\nDrag && Drop: обычный бросок копирует, Shift перемещает\nZIP: Enter открыть как папку, F5 распаковать выбранное\nFTP: подключение в активную панель, F5/F6 обмен с локальной панелью, keep-alive от простоя\nFTP сервер: обычный FTP без TLS", "О программе", MessageBoxButtons.OK, MessageBoxIcon.Asterisk);
	}

	private static ToolStripMenuItem CreateMenuItem(string text, EventHandler click)
	{
		string[] array = text.Split('\t', 2);
		ToolStripMenuItem toolStripMenuItem = new ToolStripMenuItem(array[0]);
		if (array.Length == 2)
		{
			toolStripMenuItem.ShortcutKeyDisplayString = array[1];
		}
		toolStripMenuItem.Click += click;
		return toolStripMenuItem;
	}

	private static ToolStripButton CreateQuickButton(string tooltip, Image image, EventHandler click)
	{
		ToolStripButton toolStripButton = new ToolStripButton();
		toolStripButton.DisplayStyle = ToolStripItemDisplayStyle.Image;
		toolStripButton.Image = image;
		toolStripButton.ToolTipText = tooltip;
		toolStripButton.AutoToolTip = true;
		toolStripButton.Margin = new Padding(2, 0, 2, 0);
		toolStripButton.Click += click;
		return toolStripButton;
	}

	private ToolStripButton CreateUserQuickButton(QuickLaunchEntry entry)
	{
		string text = Path.GetFileName(entry.Path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
		if (string.IsNullOrWhiteSpace(text))
		{
			text = entry.Path;
		}
		ToolStripButton button = new ToolStripButton
		{
			DisplayStyle = ToolStripItemDisplayStyle.Image,
			Image = ShellIconProvider.GetSmallIcon(entry.Path, Directory.Exists(entry.Path), isParent: false),
			ToolTipText = text + "\n" + entry.Path,
			AutoToolTip = true,
			Margin = new Padding(2, 0, 2, 0),
			Tag = entry
		};
		button.Click += delegate
		{
			LaunchQuickEntry(entry);
		};
		button.MouseUp += delegate(object? _, MouseEventArgs args)
		{
			if (args.Button == MouseButtons.Right)
			{
				ShowQuickLaunchItemMenu(entry, _quickLaunchToolbar.PointToScreen(new Point(button.Bounds.Left + args.X, button.Bounds.Top + args.Y)));
			}
		};
		return button;
	}

	private static Button CreateBottomButton(string text, EventHandler click)
	{
		Button button = new Button();
		button.Text = text;
		button.Dock = DockStyle.Fill;
		button.Margin = new Padding(0);
		button.FlatStyle = FlatStyle.System;
		button.MinimumSize = new Size(0, 34);
		button.Click += click;
		return button;
	}

	private static Rectangle EnsureVisible(Rectangle bounds)
	{
		Screen[] allScreens = Screen.AllScreens;
		for (int i = 0; i < allScreens.Length; i++)
		{
			if (allScreens[i].WorkingArea.IntersectsWith(bounds))
			{
				return bounds;
			}
		}
		Rectangle rectangle = Screen.PrimaryScreen?.WorkingArea ?? new Rectangle(0, 0, 1600, 900);
		int num = Math.Min(Math.Max(bounds.Width, 980), rectangle.Width);
		int num2 = Math.Min(Math.Max(bounds.Height, 640), rectangle.Height);
		return new Rectangle(rectangle.Left + 20, rectangle.Top + 20, num - 40, num2 - 40);
	}

	private static Size CalculateDefaultWindowSize()
	{
		Rectangle rectangle = Screen.PrimaryScreen?.WorkingArea ?? new Rectangle(0, 0, 1600, 900);
		int val = Math.Min(rectangle.Width - 20, Math.Min(1800, Math.Max(1360, rectangle.Width * 90 / 100)));
		int val2 = Math.Min(rectangle.Height - 20, Math.Min(1050, Math.Max(820, rectangle.Height * 88 / 100)));
		return new Size(Math.Max(980, val), Math.Max(640, val2));
	}
}
