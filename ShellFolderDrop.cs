using System.Runtime.InteropServices;
using ComDataObject = System.Runtime.InteropServices.ComTypes.IDataObject;

namespace AzertyCommander;

internal static class ShellFolderDrop
{
    private static readonly Guid ShellFolderUiObject = new("3981E225-F559-11D3-8E3A-00C04F6837D5");
    private const uint ControlKey = 8;
    private const uint Copy = 1;

    public static bool CanCopy(DragEventArgs args) =>
        (args.AllowedEffect & DragDropEffects.Copy) != 0 &&
        args.Data is ComDataObject &&
        (args.Data.GetDataPresent("FileGroupDescriptorW", autoConvert: false) ||
         args.Data.GetDataPresent("FileGroupDescriptor", autoConvert: false));

    public static bool CopyInto(DragEventArgs args, string directory)
    {
        if (args.Data is not ComDataObject source) return false;

        var itemId = typeof(IShellItem).GUID;
        var result = SHCreateItemFromParsingName(directory, IntPtr.Zero, in itemId, out var item);
        if (result < 0 || item is null) return false;

        try
        {
            var targetId = typeof(IDropTarget).GUID;
            result = item.BindToHandler(IntPtr.Zero, in ShellFolderUiObject, in targetId, out var target);
            if (result < 0 || target is null) return false;

            try
            {
                var point = new DropPoint { X = args.X, Y = args.Y };
                var effect = Copy;
                result = target.DragEnter(source, ControlKey, point, ref effect);
                if (result < 0) return false;
                if ((effect & Copy) == 0)
                {
                    target.DragLeave();
                    return false;
                }

                // Keep the original COM payload: the folder target requests each indexed
                // FileContents stream from Explorer and handles extraction and conflicts.
                effect = Copy;
                result = target.Drop(source, ControlKey, point, ref effect);
                return result >= 0 && (effect & Copy) != 0;
            }
            finally
            {
                Marshal.ReleaseComObject(target);
            }
        }
        finally
        {
            Marshal.ReleaseComObject(item);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DropPoint
    {
        public int X;
        public int Y;
    }

    [ComImport, Guid("43826D1E-E718-42EE-BC55-A1E261C37BFE"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellItem
    {
        [PreserveSig]
        int BindToHandler(IntPtr bindContext, in Guid handler, in Guid interfaceId,
            [MarshalAs(UnmanagedType.Interface)] out IDropTarget? target);
    }

    [ComImport, Guid("00000122-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IDropTarget
    {
        [PreserveSig]
        int DragEnter([MarshalAs(UnmanagedType.Interface)] ComDataObject source, uint keyState, DropPoint point, ref uint effect);
        [PreserveSig]
        int DragOver(uint keyState, DropPoint point, ref uint effect);
        [PreserveSig]
        int DragLeave();
        [PreserveSig]
        int Drop([MarshalAs(UnmanagedType.Interface)] ComDataObject source, uint keyState, DropPoint point, ref uint effect);
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int SHCreateItemFromParsingName(string path, IntPtr bindContext, in Guid interfaceId,
        [MarshalAs(UnmanagedType.Interface)] out IShellItem? item);
}
