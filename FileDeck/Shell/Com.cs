using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;

namespace FileDeck.Shell;

// The parts of the Windows shell FileDeck uses. Every method up to the last one used is listed, in the interface's order.

[ComImport, Guid("43826d1e-e718-42ee-bc55-a1e261c37bfe"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IShellItem
{
    [return: MarshalAs(UnmanagedType.Interface)] object BindToHandler(IntPtr bind, in Guid handler, in Guid iid);
    IShellItem GetParent();
    [return: MarshalAs(UnmanagedType.LPWStr)] string GetDisplayName(uint kind);
    [PreserveSig] int GetAttributes(uint mask, out uint attributes);
}

[StructLayout(LayoutKind.Sequential)]
internal readonly struct PropertyKey(Guid set, uint id) { public readonly Guid Set = set; public readonly uint Id = id; }

[ComImport, Guid("7e9fb0d3-919f-4307-ab2e-9b1860310c93"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IShellItem2
{
    void BindToHandler(); void GetParent(); void GetDisplayName(); void GetAttributes(); void Compare();
    void GetPropertyStore(); void GetPropertyStoreWithCreateObject(); void GetPropertyStoreForKeys(); void GetPropertyDescriptionList(); void Update(); void GetProperty(); void GetCLSID();
    [PreserveSig] int GetFileTime(in PropertyKey key, out System.Runtime.InteropServices.ComTypes.FILETIME time);
    void GetInt32(); void GetString(); void GetUInt32();
    [PreserveSig] int GetUInt64(in PropertyKey key, out ulong number);
}

[ComImport, Guid("70629033-e363-4a28-a567-0db78006e6d7"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IEnumShellItems
{
    [PreserveSig] int Next(uint count, out IShellItem item, out uint got);
}

[ComImport, Guid("bcc18b79-ba16-442f-80c4-8a59c30c463b"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IShellItemImageFactory
{
    [PreserveSig] int GetImage(long size, int flags, out IntPtr bitmap);
}

[ComImport, Guid("b63ea76d-1f85-456f-a19c-48159efa858b"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IShellItemArray
{
    [return: MarshalAs(UnmanagedType.Interface)] object BindToHandler(IntPtr bind, in Guid handler, in Guid iid);
}

[ComImport, Guid("947aab5f-0a5c-4c13-b4d6-4bf7836fc9f8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IFileOperation
{
    uint Advise(IFileOperationProgressSink sink);
    void Unadvise(uint cookie);
    void SetOperationFlags(uint flags);
    void SetProgressMessage([MarshalAs(UnmanagedType.LPWStr)] string message);
    void SetProgressDialog(IntPtr dialog);
    void SetProperties(IntPtr properties);
    void SetOwnerWindow(IntPtr owner);
    void ApplyPropertiesToItem(IShellItem item);
    void ApplyPropertiesToItems(IntPtr items);
    void RenameItem(IShellItem item, [MarshalAs(UnmanagedType.LPWStr)] string name, IFileOperationProgressSink? sink);
    void RenameItems(IntPtr items, [MarshalAs(UnmanagedType.LPWStr)] string name);
    void MoveItem(IShellItem item, IShellItem folder, [MarshalAs(UnmanagedType.LPWStr)] string? name, IFileOperationProgressSink? sink);
    void MoveItems(IntPtr items, IShellItem folder);
    void CopyItem(IShellItem item, IShellItem folder, [MarshalAs(UnmanagedType.LPWStr)] string? name, IFileOperationProgressSink? sink);
    void CopyItems(IntPtr items, IShellItem folder);
    void DeleteItem(IShellItem item, IFileOperationProgressSink? sink);
    void DeleteItems(IntPtr items);
    void NewItem(IShellItem folder, uint attributes, [MarshalAs(UnmanagedType.LPWStr)] string name, [MarshalAs(UnmanagedType.LPWStr)] string? template, IFileOperationProgressSink? sink);
    [PreserveSig] int PerformOperations();
    [return: MarshalAs(UnmanagedType.Bool)] bool GetAnyOperationsAborted();
}

[ComImport, Guid("3ad05575-8857-4850-9277-11b85bdb8e09")]
internal class FileOperation;

[ComImport, Guid("04b0f1a7-9490-44bc-96e1-4296a31252e2"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IFileOperationProgressSink
{
    void StartOperations();
    void FinishOperations(int result);
    void PreRenameItem(uint flags, IShellItem item, [MarshalAs(UnmanagedType.LPWStr)] string? name);
    void PostRenameItem(uint flags, IShellItem item, [MarshalAs(UnmanagedType.LPWStr)] string? name, int result, IShellItem? created);
    void PreMoveItem(uint flags, IShellItem item, IShellItem folder, [MarshalAs(UnmanagedType.LPWStr)] string? name);
    void PostMoveItem(uint flags, IShellItem item, IShellItem folder, [MarshalAs(UnmanagedType.LPWStr)] string? name, int result, IShellItem? created);
    void PreCopyItem(uint flags, IShellItem item, IShellItem folder, [MarshalAs(UnmanagedType.LPWStr)] string? name);
    void PostCopyItem(uint flags, IShellItem item, IShellItem folder, [MarshalAs(UnmanagedType.LPWStr)] string? name, int result, IShellItem? created);
    void PreDeleteItem(uint flags, IShellItem item);
    void PostDeleteItem(uint flags, IShellItem item, int result, IShellItem? created);
    void PreNewItem(uint flags, IShellItem folder, [MarshalAs(UnmanagedType.LPWStr)] string? name);
    void PostNewItem(uint flags, IShellItem folder, [MarshalAs(UnmanagedType.LPWStr)] string? name, [MarshalAs(UnmanagedType.LPWStr)] string? template, uint attributes, int result, IShellItem? created);
    void UpdateProgress(uint total, uint done);
    void ResetTimer();
    void PauseTimer();
    void ResumeTimer();
}

[ComImport, Guid("000214e6-0000-0000-c000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IShellFolder
{
    void ParseDisplayName(IntPtr owner, IntPtr bind, [MarshalAs(UnmanagedType.LPWStr)] string name, IntPtr eaten, out IntPtr list, IntPtr attributes);
    void EnumObjects(IntPtr owner, uint flags, out IntPtr list);
    [return: MarshalAs(UnmanagedType.Interface)] object BindToObject(IntPtr list, IntPtr bind, in Guid iid);
    [return: MarshalAs(UnmanagedType.Interface)] object BindToStorage(IntPtr list, IntPtr bind, in Guid iid);
    [PreserveSig] int CompareIDs(IntPtr param, IntPtr one, IntPtr two);
    [return: MarshalAs(UnmanagedType.Interface)] object CreateViewObject(IntPtr owner, in Guid iid);
}

[ComImport, Guid("000214e4-0000-0000-c000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IContextMenu
{
    [PreserveSig] int QueryContextMenu(IntPtr menu, uint at, uint first, uint last, uint flags);
    [PreserveSig] int InvokeCommand(ref InvokeInfo info);
    [PreserveSig] int GetCommandString(nuint id, uint kind, IntPtr reserved, IntPtr name, uint max);
}

[ComImport, Guid("000214f4-0000-0000-c000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IContextMenu2 : IContextMenu
{
    [PreserveSig] new int QueryContextMenu(IntPtr menu, uint at, uint first, uint last, uint flags);
    [PreserveSig] new int InvokeCommand(ref InvokeInfo info);
    [PreserveSig] new int GetCommandString(nuint id, uint kind, IntPtr reserved, IntPtr name, uint max);
    [PreserveSig] int HandleMenuMsg(int message, IntPtr w, IntPtr l);
}

[ComImport, Guid("bcfce0a0-ec17-11d0-8d10-00a0c90f2719"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IContextMenu3 : IContextMenu2
{
    [PreserveSig] new int QueryContextMenu(IntPtr menu, uint at, uint first, uint last, uint flags);
    [PreserveSig] new int InvokeCommand(ref InvokeInfo info);
    [PreserveSig] new int GetCommandString(nuint id, uint kind, IntPtr reserved, IntPtr name, uint max);
    [PreserveSig] new int HandleMenuMsg(int message, IntPtr w, IntPtr l);
    [PreserveSig] int HandleMenuMsg2(int message, IntPtr w, IntPtr l, out IntPtr result);
}

[StructLayout(LayoutKind.Sequential)]
internal struct InvokeInfo
{
    public int Size;
    public uint Mask;
    public IntPtr Window;
    public IntPtr Verb;
    public IntPtr Parameters;
    public IntPtr Folder;
    public int Show;
    public uint HotKey;
    public IntPtr Icon;
    public IntPtr Title;
    public IntPtr VerbW;
    public IntPtr ParametersW;
    public IntPtr FolderW;
    public IntPtr TitleW;
    public int X, Y;
}

internal static class Com
{
    public static readonly Guid EnumItems = new("94f60519-2850-4924-aa5a-d15e84868039");
    public static readonly PropertyKey Size = new(new("b725f130-47ef-101a-a5f1-02608c9eebac"), 12), Modified = new(new("b725f130-47ef-101a-a5f1-02608c9eebac"), 14);
    private static readonly Guid UiObject = new("3981e225-f559-11d3-8e3a-00c04f6837d5"), FolderObject = new("3981e224-f559-11d3-8e3a-00c04f6837d5");

    /// <summary>Windows' menu of these files, or, without any, of the empty space of a folder.</summary>
    public static IContextMenu MenuOf(IntPtr owner, IReadOnlyList<string> files, string folder)
    {
        if (files.Count == 0)
            return (IContextMenu)((IShellFolder)Item<IShellItem>(folder).BindToHandler(IntPtr.Zero, FolderObject, typeof(IShellFolder).GUID)).CreateViewObject(owner, typeof(IContextMenu).GUID);
        var lists = new List<IntPtr>();
        try
        {
            foreach (var f in files) { SHParseDisplayName(f, IntPtr.Zero, out var list, 0, out _); lists.Add(list); }
            return (IContextMenu)SHCreateShellItemArrayFromIDLists((uint)lists.Count, [.. lists]).BindToHandler(IntPtr.Zero, UiObject, typeof(IContextMenu).GUID);
        }
        finally { foreach (var l in lists) Marshal.FreeCoTaskMem(l); }
    }

    /// <summary>Does what a line stands for; <paramref name="line"/> counts from the first one.</summary>
    public static void Run(IContextMenu menu, uint line, IntPtr owner, string folder, int x, int y)
    {
        var (wide, narrow) = (Marshal.StringToHGlobalUni(folder), Marshal.StringToHGlobalAnsi(folder));
        try
        {
            var info = new InvokeInfo { Size = Marshal.SizeOf<InvokeInfo>(), Mask = 0x4000 | 0x20000000, Window = owner, Verb = (IntPtr)line, VerbW = (IntPtr)line, Folder = narrow, FolderW = wide, Show = 1, X = x, Y = y };
            menu.InvokeCommand(ref info);
        }
        finally { Marshal.FreeHGlobal(wide); Marshal.FreeHGlobal(narrow); }
    }

    /// <summary>The name a menu line goes by in every language ("copy"); empty when it has none. The room is plain memory:
    /// an array would reach the other side as something else, and it would write over whatever lies there.</summary>
    public static string VerbOf(IContextMenu menu, uint line)
    {
        const int room = 2048;
        var name = Marshal.AllocHGlobal(room);
        try
        {
            for (var i = 0; i < room; i += 8) Marshal.WriteInt64(name, i, 0);
            return menu.GetCommandString(line, 4, IntPtr.Zero, name, room / 2 - 8) >= 0 ? (Marshal.PtrToStringUni(name) ?? "").ToLowerInvariant() : "";
        }
        catch { return ""; }
        finally { Marshal.FreeHGlobal(name); }
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, PreserveSig = false)]
    [return: MarshalAs(UnmanagedType.Interface)]
    private static extern object SHCreateItemFromParsingName(string path, IBindCtx? bind, in Guid iid);

    public static T Item<T>(string path) where T : class => (T)SHCreateItemFromParsingName(path, null, typeof(T).GUID);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, PreserveSig = false)]
    public static extern void SHParseDisplayName(string name, IntPtr bind, out IntPtr list, uint ask, out uint attributes);

    [DllImport("shell32.dll", PreserveSig = false)]
    public static extern IShellItemArray SHCreateShellItemArrayFromIDLists(uint count, IntPtr[] lists);

    /// <summary>Its path on a disk; null for things that have none.</summary>
    public static string? PathOf(IShellItem? item)
    {
        try { return item?.GetDisplayName(0x80058000); }
        catch { return null; }
    }

    /// <summary>Runs something on a thread of its own, as the shell wants it, so that the window stays alive meanwhile.</summary>
    public static Task<T> Apart<T>(Func<T> work)
    {
        var done = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        var t = new Thread(() =>
        {
            try { done.SetResult(work()); }
            catch (Exception e) { done.SetException(e); }
        }) { IsBackground = true, Name = "shell" };
        t.SetApartmentState(ApartmentState.STA);
        t.Start();
        return done.Task;
    }
}
