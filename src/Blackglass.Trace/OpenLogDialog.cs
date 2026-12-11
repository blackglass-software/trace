using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace Blackglass.Trace;

/// <summary>
/// The standard Windows open dialog with one extra tick box, so a single Open command can
/// either open each file in its own tab or merge them into the current view.
/// </summary>
internal static class OpenLogDialog
{
    private const int MergeCheckBox = 1;
    private const uint SigdnFileSystemPath = 0x80058000;
    private const uint SigdnParsingName = 0x80028000;
    private const uint FileSystemOnly = 0x40;
    private const uint NoDownloadNeeded = 0x80000000;

    /// <summary>Returns the chosen files and whether to merge them, or null if cancelled.</summary>
    public static (string[] Files, bool Merge)? Show(Window owner, string mergeLabel, string? startFolder)
    {
        try
        {
            return ShowNative(owner, mergeLabel, startFolder);
        }
        catch (Exception ex) when (ex is COMException or InvalidCastException or NotSupportedException)
        {
            // The customised dialog is not available. Fall back to the plain one, without merging.
            var dialog = new Microsoft.Win32.OpenFileDialog { Title = "Open log files", Filter = "Log files|*.log;*.lo_;*.txt|All files|*.*", Multiselect = true, InitialDirectory = startFolder ?? string.Empty };
            return dialog.ShowDialog(owner) == true ? (dialog.FileNames, false) : null;
        }
    }

    private static (string[] Files, bool Merge)? ShowNative(Window owner, string mergeLabel, string? startFolder)
    {
        var dialog = (IFileOpenDialog)new FileOpenDialogClass();
        try
        {
            dialog.GetOptions(out uint options);
            // "No download needed" matters for a cloud-only file in a synced folder on another
            // computer. Without it Windows tries to fetch the file before handing over its path,
            // which fails across the network with "The request is not supported". All that is
            // wanted here is the path: reading the file makes the other computer fetch it.
            dialog.SetOptions(options | 0x200 /* multi-select */ | 0x1000 /* file must exist */ | FileSystemOnly | NoDownloadNeeded);
            dialog.SetTitle("Open log files");
            FilterSpec[] filters =
            [
                new() { Name = "Log files (*.log, *.lo_, *.txt)", Pattern = "*.log;*.lo_;*.txt" },
                new() { Name = "All files (*.*)", Pattern = "*.*" },
            ];
            dialog.SetFileTypes((uint)filters.Length, filters);

            // Start where the user is already working. Without this Windows falls back to wherever
            // the program happened to be started from, which can be the Windows system folder.
            Guid shellItem = typeof(IShellItem).GUID;
            if (startFolder is not null)
            {
                if (SHCreateItemFromParsingName(startFolder, IntPtr.Zero, ref shellItem, out IShellItem? folder) == 0 && folder is not null)
                {
                    dialog.SetFolder(folder);
                }
            }
            else
            {
                // Nothing to go by, as on first use: Documents, unless Windows remembers where
                // this dialog was last used.
                string documents = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
                if (documents.Length > 0 && SHCreateItemFromParsingName(documents, IntPtr.Zero, ref shellItem, out IShellItem? folder) == 0 && folder is not null)
                {
                    dialog.SetDefaultFolder(folder);
                }
            }

            var customise = (IFileDialogCustomize)dialog;
            customise.AddCheckButton(MergeCheckBox, mergeLabel, false);

            int result = dialog.Show(new WindowInteropHelper(owner).Handle);
            if (result != 0)
            {
                return null;
            }

            customise.GetCheckButtonState(MergeCheckBox, out bool merge);
            dialog.GetResults(out IShellItemArray items);
            items.GetCount(out uint count);
            var files = new List<string>();
            for (uint i = 0; i < count; i++)
            {
                items.GetItemAt(i, out IShellItem item);
                if (PathOf(item) is string path)
                {
                    files.Add(path);
                }
            }

            return files.Count > 0 ? ([.. files], merge) : null;
        }
        finally
        {
            Marshal.FinalReleaseComObject(dialog);
        }
    }

    /// <summary>The item's path, or null for something that is not a file on a disk or a share.</summary>
    private static string? PathOf(IShellItem item)
    {
        foreach (uint form in new[] { SigdnFileSystemPath, SigdnParsingName })
        {
            if (item.GetDisplayName(form, out IntPtr name) != 0 || name == IntPtr.Zero)
            {
                continue;
            }

            string? path = Marshal.PtrToStringUni(name);
            Marshal.FreeCoTaskMem(name);
            if (path is not null && System.IO.Path.IsPathFullyQualified(path))
            {
                return path;
            }
        }

        return null;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct FilterSpec
    {
        [MarshalAs(UnmanagedType.LPWStr)]
        public string Name;

        [MarshalAs(UnmanagedType.LPWStr)]
        public string Pattern;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int SHCreateItemFromParsingName(string path, IntPtr bindContext, ref Guid interfaceId, [MarshalAs(UnmanagedType.Interface)] out IShellItem? item);

    [ComImport]
    [Guid("DC1C5A9C-E88A-4dde-A5A1-60F82A20AEF7")]
    private class FileOpenDialogClass
    {
    }

    // The members are listed in the order Windows defines them. Those not used are placeholders.
    [ComImport]
    [Guid("d57c7288-d4ad-4768-be02-9d969532d960")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IFileOpenDialog
    {
        [PreserveSig]
        int Show(IntPtr owner);

        void SetFileTypes(uint count, [MarshalAs(UnmanagedType.LPArray)] FilterSpec[] filters);

        void SetFileTypeIndex(uint index);

        void GetFileTypeIndex(out uint index);

        void Advise(IntPtr events, out uint cookie);

        void Unadvise(uint cookie);

        void SetOptions(uint options);

        void GetOptions(out uint options);

        void SetDefaultFolder(IShellItem folder);

        void SetFolder(IShellItem folder);

        void GetFolder(out IShellItem folder);

        void GetCurrentSelection(out IShellItem item);

        void SetFileName([MarshalAs(UnmanagedType.LPWStr)] string name);

        void GetFileName([MarshalAs(UnmanagedType.LPWStr)] out string name);

        void SetTitle([MarshalAs(UnmanagedType.LPWStr)] string title);

        void SetOkButtonLabel([MarshalAs(UnmanagedType.LPWStr)] string text);

        void SetFileNameLabel([MarshalAs(UnmanagedType.LPWStr)] string label);

        void GetResult(out IShellItem item);

        void AddPlace(IShellItem item, int position);

        void SetDefaultExtension([MarshalAs(UnmanagedType.LPWStr)] string extension);

        void Close(int result);

        void SetClientGuid(ref Guid guid);

        void ClearClientData();

        void SetFilter(IntPtr filter);

        void GetResults(out IShellItemArray items);

        void GetSelectedItems(out IShellItemArray items);
    }

    [ComImport]
    [Guid("e6fdd21a-163f-4975-9c8c-a69f1ba37034")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IFileDialogCustomize
    {
        void EnableOpenDropDown(int id);

        void AddMenu(int id, [MarshalAs(UnmanagedType.LPWStr)] string label);

        void AddPushButton(int id, [MarshalAs(UnmanagedType.LPWStr)] string label);

        void AddComboBox(int id);

        void AddRadioButtonList(int id);

        void AddCheckButton(int id, [MarshalAs(UnmanagedType.LPWStr)] string label, [MarshalAs(UnmanagedType.Bool)] bool isChecked);

        void AddEditBox(int id, [MarshalAs(UnmanagedType.LPWStr)] string text);

        void AddSeparator(int id);

        void AddText(int id, [MarshalAs(UnmanagedType.LPWStr)] string text);

        void SetControlLabel(int id, [MarshalAs(UnmanagedType.LPWStr)] string label);

        void GetControlState(int id, out int state);

        void SetControlState(int id, int state);

        void GetEditBoxText(int id, out IntPtr text);

        void SetEditBoxText(int id, [MarshalAs(UnmanagedType.LPWStr)] string text);

        void GetCheckButtonState(int id, [MarshalAs(UnmanagedType.Bool)] out bool isChecked);
    }

    [ComImport]
    [Guid("b63ea76d-1f85-456f-a19c-48159efa858b")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellItemArray
    {
        void BindToHandler(IntPtr context, ref Guid handler, ref Guid id, out IntPtr result);

        void GetPropertyStore(int flags, ref Guid id, out IntPtr store);

        void GetPropertyDescriptionList(IntPtr key, ref Guid id, out IntPtr list);

        void GetAttributes(int flags, uint mask, out uint attributes);

        void GetCount(out uint count);

        void GetItemAt(uint index, out IShellItem item);
    }

    [ComImport]
    [Guid("43826d1e-e718-42ee-bc55-a1e261c37bfe")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellItem
    {
        void BindToHandler(IntPtr context, ref Guid handler, ref Guid id, out IntPtr result);

        void GetParent(out IShellItem parent);

        [PreserveSig]
        int GetDisplayName(uint form, out IntPtr name);
    }
}
