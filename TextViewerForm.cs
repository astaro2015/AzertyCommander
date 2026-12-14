using System;
using System.Drawing;
using System.IO;
using System.Media;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace AzertyCommander;

internal sealed class TextViewerForm : Form
{
	private const int PreviewLimit = 1048576;

	private const int HexLimit = 4096;

	private readonly RichTextBox _text = new RichTextBox
	{
		Dock = DockStyle.Fill,
		ReadOnly = true,
		WordWrap = false,
		DetectUrls = false,
		Font = new Font("Consolas", 11f)
	};

	private readonly ToolStripTextBox _query = new ToolStripTextBox
	{
		AutoSize = false,
		Width = 200
	};

	private readonly ToolStripStatusLabel _status = new ToolStripStatusLabel();

	private readonly ToolStripComboBox _encoding = new ToolStripComboBox
	{
		DropDownStyle = ComboBoxStyle.DropDownList
	};

	private byte[] _bytes = Array.Empty<byte>();

	private long _fileSize;

	public TextViewerForm(string path)
	{
		TextViewerForm textViewerForm = this;
		Text = "Просмотр — " + Path.GetFileName(path);
		base.StartPosition = FormStartPosition.CenterParent;
		base.Size = new Size(960, 700);
		base.KeyPreview = true;
		ToolStrip toolbar = new ToolStrip
		{
			GripStyle = ToolStripGripStyle.Hidden,
			Enabled = false
		};
		_encoding.Items.AddRange(new object[8] { "Авто", "UTF-8", "Windows-1251", "CP866", "KOI8-R", "UTF-16 LE", "UTF-16 BE", "Hex" });
		_encoding.SelectedIndex = 0;
		_encoding.SelectedIndexChanged += delegate
		{
			textViewerForm.RenderPreview();
		};
		ToolStripButton wrap = new ToolStripButton("Перенос строк")
		{
			CheckOnClick = true
		};
		wrap.CheckedChanged += delegate
		{
			textViewerForm._text.WordWrap = wrap.Checked;
		};
		ToolStripButton toolStripButton = new ToolStripButton("Найти далее");
		toolStripButton.Click += delegate
		{
			textViewerForm.FindNext();
		};
		_query.KeyDown += delegate(object? _, KeyEventArgs e)
		{
			if (e.KeyCode == Keys.Return)
			{
				e.SuppressKeyPress = true;
				textViewerForm.FindNext();
			}
		};
		toolbar.Items.AddRange(new ToolStripItem[6]
		{
			_encoding,
			wrap,
			new ToolStripSeparator(),
			new ToolStripLabel("Поиск"),
			_query,
			toolStripButton
		});
		StatusStrip value = new StatusStrip
		{
			Items = { (ToolStripItem)_status }
		};
		base.Controls.Add(_text);
		base.Controls.Add(toolbar);
		base.Controls.Add(value);
		base.Shown += async delegate
		{
			textViewerForm._status.Text = "Чтение файла…";
			try
			{
				(byte[], long) tuple = await Task.Run(() => ReadPreview(path));
				if (!textViewerForm.IsDisposed)
				{
					(byte[], long) tuple2 = tuple;
					textViewerForm._bytes = tuple2.Item1;
					textViewerForm._fileSize = tuple2.Item2;
					textViewerForm.RenderPreview();
					toolbar.Enabled = true;
				}
			}
			catch (Exception ex) when (((ex is IOException || ex is UnauthorizedAccessException) ? 1 : 0) != 0)
			{
				if (!textViewerForm.IsDisposed)
				{
					textViewerForm._status.Text = "Не удалось прочитать файл. " + ex.Message;
				}
			}
		};
	}

	protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
	{
		switch (keyData)
		{
		case Keys.Escape:
			Close();
			return true;
		case Keys.F | Keys.Control:
			_query.Focus();
			_query.SelectAll();
			return true;
		case Keys.F3:
			FindNext();
			return true;
		default:
			return base.ProcessCmdKey(ref msg, keyData);
		}
	}

	private static (byte[], long) ReadPreview(string path)
	{
		using FileStream fileStream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
		long length = fileStream.Length;
		byte[] array = new byte[(int)Math.Min(length, 1048576L)];
		int num = fileStream.ReadAtLeast(array, array.Length, throwOnEndOfStream: false);
		return ((num == array.Length) ? array : array[..num], length);
	}

	private void RenderPreview()
	{
		Encoding encoding = DetectBom(_bytes);
		Encoding encoding2 = _encoding.SelectedIndex switch
		{
			0 => encoding ?? DetectTextEncoding(),
			1 => Encoding.UTF8,
			2 => Encoding.GetEncoding(1251),
			3 => Encoding.GetEncoding(866),
			4 => Encoding.GetEncoding(20866),
			5 => Encoding.Unicode,
			6 => Encoding.BigEndianUnicode,
			_ => null,
		};
		if (encoding2 == null)
		{
			int num = Math.Min(_bytes.Length, 4096);
			StringBuilder stringBuilder = new StringBuilder();
			for (int i = 0; i < num; i += 16)
			{
				stringBuilder.Append(i.ToString("X8")).Append("  ");
				for (int j = i; j < Math.Min(i + 16, num); j++)
				{
					stringBuilder.Append(_bytes[j].ToString("X2")).Append(' ');
				}
				stringBuilder.AppendLine();
			}
			_text.Text = stringBuilder.ToString();
			UpdateStatus("Hex", num);
		}
		else
		{
			int num2 = ((encoding?.CodePage == encoding2.CodePage) ? encoding.GetPreamble().Length : 0);
			char[] array = new char[encoding2.GetMaxCharCount(_bytes.Length - num2)];
			int chars = encoding2.GetDecoder().GetChars(_bytes.AsSpan(num2), array, _bytes.Length >= _fileSize);
			_text.Text = new string(array, 0, chars);
			UpdateStatus(encoding2.EncodingName, _bytes.Length);
		}
	}

	private Encoding? DetectTextEncoding()
	{
		if (_bytes.AsSpan(0, Math.Min(_bytes.Length, 4096)).Contains<byte>(0))
		{
			return null;
		}
		UTF8Encoding uTF8Encoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);
		try
		{
			uTF8Encoding.GetDecoder().GetCharCount(_bytes, 0, _bytes.Length, _bytes.Length >= _fileSize);
			return uTF8Encoding;
		}
		catch (DecoderFallbackException)
		{
			return Encoding.GetEncoding(1251);
		}
	}

	private static Encoding? DetectBom(ReadOnlySpan<byte> bytes)
	{
		if (bytes.StartsWith(Encoding.UTF32.GetPreamble()))
		{
			return Encoding.UTF32;
		}
		UTF32Encoding uTF32Encoding = new UTF32Encoding(bigEndian: true, byteOrderMark: true);
		if (bytes.StartsWith(uTF32Encoding.GetPreamble()))
		{
			return uTF32Encoding;
		}
		if (bytes.StartsWith(Encoding.UTF8.GetPreamble()))
		{
			return Encoding.UTF8;
		}
		if (bytes.StartsWith(Encoding.Unicode.GetPreamble()))
		{
			return Encoding.Unicode;
		}
		if (bytes.StartsWith(Encoding.BigEndianUnicode.GetPreamble()))
		{
			return Encoding.BigEndianUnicode;
		}
		return null;
	}

	private void FindNext()
	{
		if (!string.IsNullOrEmpty(_query.Text))
		{
			int num = _text.SelectionStart + _text.SelectionLength;
			int num2 = _text.Find(_query.Text, num, RichTextBoxFinds.None);
			if (num2 < 0 && num > 0)
			{
				num2 = _text.Find(_query.Text, 0, RichTextBoxFinds.None);
			}
			if (num2 < 0)
			{
				SystemSounds.Beep.Play();
				return;
			}
			_text.Focus();
			_text.ScrollToCaret();
		}
	}

	private void UpdateStatus(string mode, int shown)
	{
		_status.Text = ((shown < _fileSize) ? $"{mode}   Показаны первые {shown:N0} из {_fileSize:N0} байт" : $"{mode}   {_fileSize:N0} байт");
	}
}
