using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace ZGF.Desktop.FilePicking;

[SupportedOSPlatform("windows")]
internal sealed class WindowsFilePicker : IFilePicker
{
    // The window the dialog belongs to, or zero for none. An owned dialog stays above it, opens
    // centred on it, and disables it until the dialog closes.
    private readonly IntPtr _owner;

    public WindowsFilePicker(IntPtr owner)
    {
        if (owner != IntPtr.Zero && Thread.CurrentThread.GetApartmentState() != ApartmentState.STA)
            throw new InvalidOperationException(
                "A file dialog owned by a window needs the UI thread to be a single-threaded apartment: mark the app's Main [STAThread].");
        _owner = owner;
    }

    private const uint FOS_OVERWRITEPROMPT = 0x00000002;
    private const uint FOS_PICKFOLDERS = 0x00000020;
    private const uint FOS_FORCEFILESYSTEM = 0x00000040;
    private const uint FOS_ALLOWMULTISELECT = 0x00000200;
    private const uint SIGDN_FILESYSPATH = 0x80058000;
    private const int ERROR_CANCELLED_HRESULT = unchecked((int)0x800704C7);
    private const uint CLSCTX_INPROC_SERVER = 0x1;

    // CLSID_FileOpenDialog
    private static readonly Guid ClsidFileOpenDialog = new("DC1C5A9C-E88A-4dde-A5A1-60F82A20AEF7");
    // IID_IFileOpenDialog
    private static readonly Guid IidFileOpenDialog = new("d57c7288-d4ad-4768-be02-9d969532d960");
    // CLSID_FileSaveDialog
    private static readonly Guid ClsidFileSaveDialog = new("C0B4E2F3-BA21-4773-8DBA-335EC946EB8B");
    // IID_IFileSaveDialog. It derives from IFileDialog, so every vtable slot used below is at the
    // same index as on the open dialog — only the slots past IFileDialog differ, and none are used.
    private static readonly Guid IidFileSaveDialog = new("84bccd23-5fde-4cdb-aea4-af64b83d78ab");
    // IID_IShellItem2. Requesting the base IID_IShellItem from SHCreateItemFromParsingName
    // returns E_NOINTERFACE on some systems; IShellItem2 derives from IShellItem, so the pointer
    // is vtable-compatible with SetFolder (which only needs an IShellItem).
    private static readonly Guid IidShellItem2 = new("7e9fb0d3-919f-4307-ab2e-9b1860310c93");

    // Runs on the calling (UI) thread: IFileDialog::Show is modal and pumps its own message loop.
    // The thread must be an STA, as the constructor checks for an owned dialog: from an MTA, COM
    // shows the dialog on a thread of its own, which waits on the owner window while the UI thread
    // waits on the dialog.
    public void PickFolder(string title, string? initialDirectory, Action<string> onPicked)
    {
        var paths = ShowFileDialog(_owner, title, DialogKind.OpenFolder, initialDirectory);
        if (paths.Count > 0)
            onPicked(paths[0]);
    }

    public void PickFile(string title, string? initialDirectory, IReadOnlyList<FileFilter>? filters, Action<string> onPicked)
    {
        var paths = ShowFileDialog(_owner, title, DialogKind.OpenFile, initialDirectory, null, filters);
        if (paths.Count > 0)
            onPicked(paths[0]);
    }

    public void PickFiles(string title, string? initialDirectory, IReadOnlyList<FileFilter>? filters, Action<IReadOnlyList<string>> onPicked)
    {
        var paths = ShowFileDialog(_owner, title, DialogKind.OpenFiles, initialDirectory, null, filters);
        if (paths.Count > 0)
            onPicked(paths);
    }

    public void PickSaveFile(
        string title,
        string? initialDirectory,
        string? suggestedFileName,
        IReadOnlyList<FileFilter>? filters,
        Action<string> onPicked,
        Action onCancelled)
    {
        var paths = ShowFileDialog(_owner, title, DialogKind.SaveFile, initialDirectory, suggestedFileName, filters);

        // SetDefaultExtension has already done this; running it anyway keeps the three platforms
        // producing the same path from the same keystrokes.
        var path = SaveFileNaming.ApplyDefaultExtension(paths.Count > 0 ? paths[0] : "", suggestedFileName);

        if (!string.IsNullOrEmpty(path))
            onPicked(path);
        else
            onCancelled();
    }

    private enum DialogKind
    {
        OpenFile,
        OpenFiles,
        OpenFolder,
        SaveFile,
    }

    // Calls IFileDialog/IShellItem methods directly through the COM vtable. This avoids
    // the [ComImport] RCW pattern, which depends on runtime IL generation and is disabled
    // when PublishAot is set. Returns the chosen paths, none when the user cancelled; only
    // OpenFiles can return more than one.
    private static unsafe IReadOnlyList<string> ShowFileDialog(
        IntPtr owner,
        string title,
        DialogKind kind,
        string? initialDirectory = null,
        string? suggestedFileName = null,
        IReadOnlyList<FileFilter>? filters = null)
    {
        var pickFolder = kind == DialogKind.OpenFolder;
        var saving = kind == DialogKind.SaveFile;
        var multiple = kind == DialogKind.OpenFiles;
        IntPtr pDialog;

        // IFileSaveDialog and IFileOpenDialog both derive from IFileDialog, so once created they
        // are driven through the identical vtable slots below.
        if (saving)
            CoCreateInstance(in ClsidFileSaveDialog, IntPtr.Zero, CLSCTX_INPROC_SERVER, in IidFileSaveDialog, out pDialog);
        else
            CoCreateInstance(in ClsidFileOpenDialog, IntPtr.Zero, CLSCTX_INPROC_SERVER, in IidFileOpenDialog, out pDialog);

        // SetFileTypes copies the strings, but they are kept alive until the dialog is released
        // rather than trusting that detail of the implementation.
        var nativeFilterStrings = new List<IntPtr>();
        var pFilterSpecs = IntPtr.Zero;
        try
        {
            var vtbl = *(IntPtr**)pDialog;

            // IFileDialog vtable (after IUnknown 0..2):
            //   3 Show, 4 SetFileTypes, 9 SetOptions, 10 GetOptions, 12 SetFolder,
            //   15 SetFileName, 17 SetTitle, 20 GetResult, 22 SetDefaultExtension
            // IFileOpenDialog then adds 27 GetResults (after IFileDialog's last, 26 SetFilter); it is
            // read only from a dialog created as one.
            var show         = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr, int>)vtbl[3];
            var setFileTypes = (delegate* unmanaged[Stdcall]<IntPtr, uint, IntPtr, int>)vtbl[4];
            var setOptions   = (delegate* unmanaged[Stdcall]<IntPtr, uint, int>)vtbl[9];
            var getOptions   = (delegate* unmanaged[Stdcall]<IntPtr, uint*, int>)vtbl[10];
            var setFolder    = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr, int>)vtbl[12];
            var setFileName  = (delegate* unmanaged[Stdcall]<IntPtr, char*, int>)vtbl[15];
            var setTitle     = (delegate* unmanaged[Stdcall]<IntPtr, char*, int>)vtbl[17];
            var getResult    = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, int>)vtbl[20];
            var setDefaultExt = (delegate* unmanaged[Stdcall]<IntPtr, char*, int>)vtbl[22];

            var extraOptions = FOS_FORCEFILESYSTEM
                | (pickFolder ? FOS_PICKFOLDERS : 0)
                | (saving ? FOS_OVERWRITEPROMPT : 0)
                | (multiple ? FOS_ALLOWMULTISELECT : 0);
            uint options;
            Marshal.ThrowExceptionForHR(getOptions(pDialog, &options));
            Marshal.ThrowExceptionForHR(setOptions(pDialog, options | extraOptions));

            if (saving && !string.IsNullOrEmpty(suggestedFileName))
            {
                fixed (char* pName = suggestedFileName)
                {
                    Marshal.ThrowExceptionForHR(setFileName(pDialog, pName));
                }

                // Without this the dialog saves exactly what was typed, so a user who deletes the
                // extension gets an extensionless file.
                var extension = Path.GetExtension(suggestedFileName).TrimStart('.');
                if (extension.Length > 0)
                {
                    fixed (char* pExt = extension)
                    {
                        setDefaultExt(pDialog, pExt);
                    }
                }
            }

            if (!pickFolder && filters is { Count: > 0 })
            {
                // COMDLG_FILTERSPEC is a pair of LPCWSTRs (name, "*.a;*.b"); build the array by
                // hand for the same AOT reason the vtable calls are manual.
                pFilterSpecs = Marshal.AllocCoTaskMem(filters.Count * 2 * IntPtr.Size);
                for (var i = 0; i < filters.Count; i++)
                {
                    var pName = Marshal.StringToCoTaskMemUni(filters[i].Name);
                    var pSpec = Marshal.StringToCoTaskMemUni(string.Join(';', filters[i].Patterns));
                    nativeFilterStrings.Add(pName);
                    nativeFilterStrings.Add(pSpec);
                    Marshal.WriteIntPtr(pFilterSpecs, i * 2 * IntPtr.Size, pName);
                    Marshal.WriteIntPtr(pFilterSpecs, (i * 2 + 1) * IntPtr.Size, pSpec);
                }
                // Must happen before Show; the groups appear in the dialog's filter dropdown.
                Marshal.ThrowExceptionForHR(setFileTypes(pDialog, (uint)filters.Count, pFilterSpecs));
            }

            // Best-effort: an unopenable path just leaves the dialog at its default location.
            if (!string.IsNullOrEmpty(initialDirectory)
                && SHCreateItemFromParsingName(initialDirectory, IntPtr.Zero, in IidShellItem2, out var pFolder) == 0
                && pFolder != IntPtr.Zero)
            {
                try { setFolder(pDialog, pFolder); }
                finally { Release(pFolder); }
            }

            fixed (char* pTitle = title)
            {
                Marshal.ThrowExceptionForHR(setTitle(pDialog, pTitle));
            }

            var hr = show(pDialog, owner);
            if (hr == ERROR_CANCELLED_HRESULT) return [];
            Marshal.ThrowExceptionForHR(hr);

            if (multiple)
                return ReadResults(pDialog, vtbl);

            IntPtr pItem;
            Marshal.ThrowExceptionForHR(getResult(pDialog, &pItem));
            try
            {
                var path = ReadPath(pItem);
                return string.IsNullOrEmpty(path) ? [] : [path];
            }
            finally
            {
                Release(pItem);
            }
        }
        finally
        {
            Release(pDialog);
            foreach (var p in nativeFilterStrings) Marshal.FreeCoTaskMem(p);
            if (pFilterSpecs != IntPtr.Zero) Marshal.FreeCoTaskMem(pFilterSpecs);
        }
    }

    // Every item an IFileOpenDialog with FOS_ALLOWMULTISELECT was closed on, through
    // IFileOpenDialog::GetResults; each item and the array are released as soon as read.
    private static unsafe IReadOnlyList<string> ReadResults(IntPtr pDialog, IntPtr* dialogVtbl)
    {
        var getResults = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, int>)dialogVtbl[27];

        IntPtr pArray;
        Marshal.ThrowExceptionForHR(getResults(pDialog, &pArray));
        try
        {
            var arrayVtbl = *(IntPtr**)pArray;
            // IShellItemArray vtable (after IUnknown 0..2):
            //   3 BindToHandler, 4 GetPropertyStore, 5 GetPropertyDescriptionList,
            //   6 GetAttributes, 7 GetCount, 8 GetItemAt, 9 EnumItems
            var getCount  = (delegate* unmanaged[Stdcall]<IntPtr, uint*, int>)arrayVtbl[7];
            var getItemAt = (delegate* unmanaged[Stdcall]<IntPtr, uint, IntPtr*, int>)arrayVtbl[8];

            uint count;
            Marshal.ThrowExceptionForHR(getCount(pArray, &count));
            var paths = new List<string>((int)count);
            for (uint i = 0; i < count; i++)
            {
                IntPtr pItem;
                Marshal.ThrowExceptionForHR(getItemAt(pArray, i, &pItem));
                try
                {
                    var path = ReadPath(pItem);
                    if (!string.IsNullOrEmpty(path))
                        paths.Add(path);
                }
                finally
                {
                    Release(pItem);
                }
            }
            return paths;
        }
        finally
        {
            Release(pArray);
        }
    }

    // The file-system path of an IShellItem, which the caller still owns.
    private static unsafe string? ReadPath(IntPtr pItem)
    {
        var itemVtbl = *(IntPtr**)pItem;
        // IShellItem vtable (after IUnknown 0..2): 3 BindToHandler, 4 GetParent, 5 GetDisplayName
        var getDisplayName = (delegate* unmanaged[Stdcall]<IntPtr, uint, IntPtr*, int>)itemVtbl[5];

        IntPtr pPath;
        Marshal.ThrowExceptionForHR(getDisplayName(pItem, SIGDN_FILESYSPATH, &pPath));
        try
        {
            return Marshal.PtrToStringUni(pPath);
        }
        finally
        {
            Marshal.FreeCoTaskMem(pPath);
        }
    }

    private static unsafe void Release(IntPtr p)
    {
        if (p == IntPtr.Zero) return;
        var vtbl = *(IntPtr**)p;
        var release = (delegate* unmanaged[Stdcall]<IntPtr, uint>)vtbl[2];
        release(p);
    }

    [DllImport("ole32.dll", PreserveSig = false)]
    private static extern void CoCreateInstance(
        in Guid rclsid,
        IntPtr pUnkOuter,
        uint dwClsContext,
        in Guid riid,
        out IntPtr ppv);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, PreserveSig = true)]
    private static extern int SHCreateItemFromParsingName(
        string pszPath,
        IntPtr pbc,
        in Guid riid,
        out IntPtr ppv);
}
