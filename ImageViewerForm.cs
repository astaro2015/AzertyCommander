using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace AzertyCommander;

internal sealed class ImageViewerForm : Form
{
	private static readonly HashSet<string> Extensions = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { ".jpg", ".jpeg", ".jfif", ".png", ".bmp", ".gif", ".tif", ".tiff", ".ico" };

	private readonly Panel _viewport = new Panel
	{
		Dock = DockStyle.Fill,
		AutoScroll = true,
		BackColor = Color.FromArgb(32, 32, 32)
	};

	private readonly PictureBox _picture = new PictureBox
	{
		Dock = DockStyle.Fill,
		SizeMode = PictureBoxSizeMode.Zoom
	};

	private readonly ToolStripStatusLabel _status = new ToolStripStatusLabel();

	private readonly ToolStripButton _actual = new ToolStripButton("100%")
	{
		CheckOnClick = true
	};

	private Image? _image;

	private Stream? _stream;

	public static bool Supports(string path)
	{
		return Extensions.Contains(Path.GetExtension(path));
	}

	public ImageViewerForm(string path)
	{
		ImageViewerForm imageViewerForm = this;
		Text = "Изображение — " + Path.GetFileName(path);
		base.StartPosition = FormStartPosition.CenterParent;
		base.Size = new Size(960, 700);
		ToolStrip toolbar = new ToolStrip
		{
			GripStyle = ToolStripGripStyle.Hidden,
			Enabled = false
		};
		ToolStripButton fit = new ToolStripButton("Вписать")
		{
			Checked = true
		};
		fit.Click += delegate
		{
			imageViewerForm._actual.Checked = false;
		};
		_actual.CheckedChanged += delegate
		{
			fit.Checked = !imageViewerForm._actual.Checked;
			imageViewerForm._viewport.AutoScrollPosition = Point.Empty;
			imageViewerForm._picture.Dock = ((!imageViewerForm._actual.Checked) ? DockStyle.Fill : DockStyle.None);
			imageViewerForm._picture.Location = Point.Empty;
			imageViewerForm._picture.SizeMode = (imageViewerForm._actual.Checked ? PictureBoxSizeMode.AutoSize : PictureBoxSizeMode.Zoom);
		};
		toolbar.Items.AddRange(new ToolStripItem[2] { fit, _actual });
		StatusStrip value = new StatusStrip
		{
			Items = { (ToolStripItem)_status }
		};
		_viewport.Controls.Add(_picture);
		base.Controls.Add(_viewport);
		base.Controls.Add(toolbar);
		base.Controls.Add(value);
		base.Shown += async delegate
		{
			imageViewerForm._status.Text = "Чтение изображения…";
			try
			{
				var (image, stream) = await Task.Run(() => OpenImage(path));
				if (imageViewerForm.IsDisposed)
				{
					image.Dispose();
					stream.Dispose();
				}
				else
				{
					imageViewerForm._image = image;
					imageViewerForm._stream = stream;
					imageViewerForm._picture.Image = image;
					imageViewerForm._status.Text = $"{image.Width:N0} × {image.Height:N0}   {stream.Length:N0} байт";
					toolbar.Enabled = true;
				}
			}
			catch (Exception ex) when (((ex is IOException || ex is UnauthorizedAccessException || ex is ArgumentException || ex is ExternalException || ex is OutOfMemoryException) ? 1 : 0) != 0)
			{
				if (!imageViewerForm.IsDisposed)
				{
					imageViewerForm._status.Text = "Не удалось открыть изображение. " + ex.Message;
				}
			}
		};
	}

	private static (Image, Stream) OpenImage(string path)
	{
		FileStream fileStream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
		try
		{
			return (Image.FromStream(fileStream, useEmbeddedColorManagement: true), fileStream);
		}
		catch
		{
			fileStream.Dispose();
			throw;
		}
	}

	protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
	{
		if (keyData == Keys.Escape)
		{
			Close();
			return true;
		}
		return base.ProcessCmdKey(ref msg, keyData);
	}

	protected override void Dispose(bool disposing)
	{
		if (disposing)
		{
			_picture.Image = null;
			_image?.Dispose();
			_stream?.Dispose();
		}
		base.Dispose(disposing);
	}
}
