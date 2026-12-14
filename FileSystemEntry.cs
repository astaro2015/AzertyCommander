using System;
using System.Globalization;
using System.IO;

namespace AzertyCommander;

internal sealed class FileSystemEntry
{
	private readonly string? _displayName;

	public string Name { get; }

	public string FullPath { get; }

	public bool IsDirectory { get; }

	public bool IsParent { get; }

	public bool IsRemote { get; }

	public long? Size { get; private set; }

	public DateTime Modified { get; }

	public FileAttributes Attributes { get; }

	public bool IsArchiveEntry { get; }

	public string ArchivePath { get; }

	public string ArchiveEntryPath { get; }

	public string DisplayName
	{
		get
		{
			object obj;
			if (!IsParent)
			{
				obj = _displayName;
				if (obj == null)
				{
					return Name;
				}
			}
			else
			{
				obj = "[..]";
			}
			return (string)obj;
		}
	}

	public string TypeText
	{
		get
		{
			if (!IsParent)
			{
				if (!IsDirectory)
				{
					return GetExtensionText();
				}
				return "<Папка>";
			}
			return string.Empty;
		}
	}

	public string SizeText
	{
		get
		{
			if (!IsParent && Size.HasValue)
			{
				return Size.Value.ToString("N0", CultureInfo.CurrentCulture);
			}
			return string.Empty;
		}
	}

	public string DateText
	{
		get
		{
			if (!IsParent)
			{
				return Modified.ToString("dd.MM.yyyy HH:mm", CultureInfo.CurrentCulture);
			}
			return string.Empty;
		}
	}

	public string AttributesText
	{
		get
		{
			if (!IsParent)
			{
				return BuildAttributesText();
			}
			return string.Empty;
		}
	}

	public FileSystemEntry(string name, string fullPath, bool isDirectory, bool isParent, long? size, DateTime modified, FileAttributes attributes, bool isRemote = false, bool isArchiveEntry = false, string archivePath = "", string archiveEntryPath = "", string? displayName = null)
	{
		Name = name;
		FullPath = fullPath;
		IsDirectory = isDirectory;
		IsParent = isParent;
		Size = size;
		Modified = modified;
		Attributes = attributes;
		IsRemote = isRemote;
		IsArchiveEntry = isArchiveEntry;
		ArchivePath = archivePath;
		ArchiveEntryPath = archiveEntryPath;
		_displayName = displayName;
	}

	public void SetSize(long size)
	{
		Size = Math.Max(0L, size);
	}

	private string GetExtensionText()
	{
		string extension = Path.GetExtension(Name);
		if (!string.IsNullOrWhiteSpace(extension))
		{
			return extension.TrimStart('.').ToLowerInvariant();
		}
		return string.Empty;
	}

	private string BuildAttributesText()
	{
		Span<char> span = stackalloc char[4] { '-', '-', '-', '-' };
		if ((Attributes & FileAttributes.Archive) != FileAttributes.None)
		{
			span[0] = 'a';
		}
		if ((Attributes & FileAttributes.ReadOnly) != FileAttributes.None)
		{
			span[1] = 'r';
		}
		if ((Attributes & FileAttributes.Hidden) != FileAttributes.None)
		{
			span[2] = 'h';
		}
		if ((Attributes & FileAttributes.System) != FileAttributes.None)
		{
			span[3] = 's';
		}
		return new string(span);
	}
}
