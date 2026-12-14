using System;
using System.Collections.Concurrent;
using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;

namespace AzertyCommander;

internal static class ShellIconProvider
{
	[StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
	private struct ShFileInfo
	{
		public nint IconHandle;

		public int IconIndex;

		public uint Attributes;

		[MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
		public string DisplayName;

		[MarshalAs(UnmanagedType.ByValTStr, SizeConst = 80)]
		public string TypeName;
	}

	private const uint ShgfiIcon = 256u;

	private const uint ShgfiSmallIcon = 1u;

	private const uint ShgfiUseFileAttributes = 16u;

	private const uint FileAttributeDirectory = 16u;

	private const uint FileAttributeNormal = 128u;

	private static readonly ConcurrentDictionary<string, Image> Cache = new ConcurrentDictionary<string, Image>(StringComparer.OrdinalIgnoreCase);

	public static Image GetSmallIcon(string path, bool isDirectory, bool isParent)
	{
		string extension = Path.GetExtension(path);
		bool useActualFileIcon = !isDirectory && !isParent && HasIndividualIcon(path) && File.Exists(path);
		string text = ((isParent || isDirectory) ? "folder" : (useActualFileIcon ? ("file:" + path) : extension));
		if (string.IsNullOrWhiteSpace(text))
		{
			text = "file";
		}
		return Cache.GetOrAdd(text, (string _) => LoadSmallIcon(path, isDirectory || isParent, useActualFileIcon));
	}

	public static bool HasIndividualIcon(string path)
	{
		string extension = Path.GetExtension(path);
		if (!extension.Equals(".exe", StringComparison.OrdinalIgnoreCase) && !extension.Equals(".ico", StringComparison.OrdinalIgnoreCase))
		{
			return extension.Equals(".lnk", StringComparison.OrdinalIgnoreCase);
		}
		return true;
	}

	public static Image GetTypeIcon(string path, bool isDirectory)
	{
		string text = (isDirectory ? "folder" : Path.GetExtension(path));
		if (string.IsNullOrEmpty(text))
		{
			text = "file";
		}
		return Cache.GetOrAdd(text, (string _) => LoadSmallIcon(path, isDirectory, useActualFileIcon: false));
	}

	public static Image ReadIndividualIcon(string path)
	{
		try
		{
			return LoadSmallIcon(path, isDirectory: false, useActualFileIcon: true);
		}
		catch (Exception ex) when (((ex is ExternalException || ex is ArgumentException) ? 1 : 0) != 0)
		{
			return SystemIcons.Application.ToBitmap();
		}
	}

	private static Image LoadSmallIcon(string path, bool isDirectory, bool useActualFileIcon)
	{
		uint dwFileAttributes = (isDirectory ? 16u : 128u);
		string text = (isDirectory ? Environment.GetFolderPath(Environment.SpecialFolder.Windows) : Path.GetExtension(path));
		if (string.IsNullOrWhiteSpace(text))
		{
			text = "file";
		}
		uint num = 257u;
		if (!useActualFileIcon)
		{
			num |= 0x10;
		}
		ShFileInfo psfi = default(ShFileInfo);
		if (SHGetFileInfo(useActualFileIcon ? path : text, dwFileAttributes, ref psfi, (uint)Marshal.SizeOf<ShFileInfo>(), num) == IntPtr.Zero || psfi.IconHandle == IntPtr.Zero)
		{
			return (isDirectory ? SystemIcons.WinLogo : SystemIcons.Application).ToBitmap();
		}
		try
		{
			using Icon icon = Icon.FromHandle(psfi.IconHandle);
			return icon.ToBitmap();
		}
		finally
		{
			DestroyIcon(psfi.IconHandle);
		}
	}

	[DllImport("Shell32.dll", CharSet = CharSet.Unicode)]
	private static extern nint SHGetFileInfo(string pszPath, uint dwFileAttributes, ref ShFileInfo psfi, uint cbFileInfo, uint uFlags);

	[DllImport("User32.dll", SetLastError = true)]
	private static extern bool DestroyIcon(nint hIcon);
}
