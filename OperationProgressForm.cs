namespace AzertyCommander;

internal sealed class OperationProgressForm : Form
{
    private readonly OperationQueueManager _manager;
    private readonly Label _messageLabel = new();
    private readonly Label _progressLabel = new();
    private readonly ProgressBar _progressBar = new();
    private readonly Button _pauseButton = new();
    private readonly Button _cancelButton = new();
    private readonly System.Windows.Forms.Timer _hideTimer = new() { Interval = 1200 };
    private QueuedOperation? _displayed;
    private bool _allowClose;

    public OperationProgressForm(OperationQueueManager manager)
    {
        _manager = manager;
        Text = "Выполнение операции";
        AutoScaleMode = AutoScaleMode.Dpi;
        StartPosition = FormStartPosition.Manual;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MinimizeBox = false;
        MaximizeBox = false;
        ShowInTaskbar = false;
        ClientSize = new Size(570, 165);
        Font = new Font("Segoe UI", 9F, FontStyle.Regular, GraphicsUnit.Point);

        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 4, Padding = new Padding(12) };
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 32));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 28));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 28));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

        _messageLabel.Dock = DockStyle.Fill;
        _messageLabel.TextAlign = ContentAlignment.MiddleLeft;
        _messageLabel.AutoEllipsis = true;
        layout.Controls.Add(_messageLabel, 0, 0);

        _progressBar.Dock = DockStyle.Fill;
        _progressBar.Margin = new Padding(0, 2, 0, 2);
        _progressBar.Maximum = 1000;
        layout.Controls.Add(_progressBar, 0, 1);

        _progressLabel.Dock = DockStyle.Fill;
        _progressLabel.TextAlign = ContentAlignment.MiddleLeft;
        _progressLabel.AutoEllipsis = true;
        layout.Controls.Add(_progressLabel, 0, 2);

        var buttons = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.RightToLeft, WrapContents = false };
        var hideButton = new Button { Text = "Скрыть", Width = 100, Height = 28 };
        hideButton.Click += (_, _) => Hide();
        _cancelButton.Text = "Отменить";
        _cancelButton.Width = 100;
        _cancelButton.Height = 28;
        _cancelButton.Click += (_, _) =>
        {
            if (_displayed is { } item) _manager.Cancel(item);
        };
        _pauseButton.Text = "Пауза";
        _pauseButton.Width = 100;
        _pauseButton.Height = 28;
        _pauseButton.Click += (_, _) =>
        {
            if (_displayed is not { } item) return;
            if (item.Status == QueuedOperationStatus.Running) _manager.Pause(item);
            else if (item.Status == QueuedOperationStatus.Paused) _manager.Resume(item);
        };
        buttons.Controls.Add(hideButton);
        buttons.Controls.Add(_cancelButton);
        buttons.Controls.Add(_pauseButton);
        layout.Controls.Add(buttons, 0, 3);
        Controls.Add(layout);

        _manager.Changed += ManagerChanged;
        _hideTimer.Tick += (_, _) =>
        {
            _hideTimer.Stop();
            if (!_manager.HasActiveOperations && _displayed?.Status != QueuedOperationStatus.Failed) Hide();
        };
    }

    public void ShowFor(Form owner, QueuedOperation item)
    {
        _hideTimer.Stop();
        _displayed = item;
        RefreshProgress();
        if (!Visible) Show(owner);

        var bounds = owner.WindowState == FormWindowState.Minimized ? owner.RestoreBounds : owner.Bounds;
        var area = Screen.FromControl(owner).WorkingArea;
        Location = new Point(
            Math.Clamp(bounds.Left + (bounds.Width - Width) / 2, area.Left, Math.Max(area.Left, area.Right - Width)),
            Math.Clamp(bounds.Top + (bounds.Height - Height) / 2, area.Top, Math.Max(area.Top, area.Bottom - Height)));
        BringToFront();
    }

    public void ClosePermanently()
    {
        _allowClose = true;
        Close();
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (!_allowClose && e.CloseReason == CloseReason.UserClosing)
        {
            e.Cancel = true;
            Hide();
            return;
        }

        _manager.Changed -= ManagerChanged;
        _hideTimer.Dispose();
        base.OnFormClosing(e);
    }

    private void ManagerChanged(object? sender, EventArgs e)
    {
        if (IsDisposed || Disposing) return;
        if (InvokeRequired) BeginInvoke(RefreshProgress);
        else RefreshProgress();
    }

    private void RefreshProgress()
    {
        if (IsDisposed || Disposing) return;
        var items = _manager.Items;
        var active = items.FirstOrDefault(item => item.Status == QueuedOperationStatus.Running)
            ?? items.FirstOrDefault(item => item.Status == QueuedOperationStatus.Paused)
            ?? items.FirstOrDefault(item => item.Status == QueuedOperationStatus.Queued);
        _displayed = active ?? _displayed;
        if (_displayed is not { } item) return;

        Text = item.Title;
        _messageLabel.Text = item.Status == QueuedOperationStatus.Failed ? item.Error : item.CurrentMessage;
        _progressLabel.Text = item.Status == QueuedOperationStatus.Failed ? "Ошибка: " + item.Error :
            item.Status == QueuedOperationStatus.Completed ? "100%  Готово" :
            item.ProgressText.Length > 0 ? item.ProgressText : item.StatusText;
        var progress = item.Progress;
        var total = progress is null ? 0 : progress.BytesTotal > 0 ? progress.BytesTotal : progress.Total;
        var done = progress is null ? 0 : progress.BytesTotal > 0 ? progress.BytesDone : progress.Current;
        if (item.Status == QueuedOperationStatus.Completed)
        {
            _progressBar.Style = ProgressBarStyle.Blocks;
            _progressBar.Value = _progressBar.Maximum;
        }
        else if (total <= 0 && item.Status == QueuedOperationStatus.Running)
        {
            _progressBar.Style = ProgressBarStyle.Marquee;
        }
        else
        {
            _progressBar.Style = ProgressBarStyle.Blocks;
            _progressBar.Value = total > 0 ? (int)Math.Clamp((double)done / total * _progressBar.Maximum, 0, _progressBar.Maximum) : 0;
        }

        _pauseButton.Enabled = item.Status is QueuedOperationStatus.Running or QueuedOperationStatus.Paused;
        _pauseButton.Text = item.Status == QueuedOperationStatus.Paused ? "Продолжить" : "Пауза";
        _cancelButton.Enabled = item.Status is QueuedOperationStatus.Queued or QueuedOperationStatus.Running or QueuedOperationStatus.Paused;
        _hideTimer.Stop();
        if (active is null && item.Status != QueuedOperationStatus.Failed) _hideTimer.Start();
    }
}
