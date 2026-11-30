using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using IDataObject = System.Runtime.InteropServices.ComTypes.IDataObject;

namespace Unity.Desktop;

[ComVisible(true), Guid("00000121-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
public interface IPhotoDropSource
{
    [PreserveSig] int QueryContinueDrag([MarshalAs(UnmanagedType.Bool)] bool escape, uint keys);
    [PreserveSig] int GiveFeedback(uint effect);
}

[ComVisible(true), Guid("3D8B0590-F691-11D2-8EA9-006097DF5BD4"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
public interface IPhotoAsyncDrop
{
    void SetAsyncMode([MarshalAs(UnmanagedType.Bool)] bool value);
    void GetAsyncMode([MarshalAs(UnmanagedType.Bool)] out bool value);
    void StartOperation(IntPtr context);
    void InOperation([MarshalAs(UnmanagedType.Bool)] out bool value);
    void EndOperation(int result, IntPtr context, uint effects);
}

/// <summary>Offers one Unicode virtual file. Only a completed drop can request its contents.</summary>
[ComVisible(true), ClassInterface(ClassInterfaceType.None)]
public sealed class PhotoDragData : IDataObject, IPhotoDropSource, IPhotoAsyncDrop
{
    private const int BadFormat = unchecked((int)0x80040064), Pending = unchecked((int)0x8000000A);
    private const int NotImplemented = unchecked((int)0x80004001), NoAdvice = unchecked((int)0x80040003);
    private const int Drop = 0x00040100, Cancel = 0x00040101, DefaultCursor = 0x00040102;
    private static readonly FORMATETC descriptor = Format("FileGroupDescriptorW", TYMED.TYMED_HGLOBAL);
    private static readonly FORMATETC contents = Format("FileContents", TYMED.TYMED_ISTREAM, 0);
    private static readonly FORMATETC dragLoop = Format("InShellDragLoop", TYMED.TYMED_HGLOBAL);
    private readonly string name;
    private readonly Lazy<Task<ArraySegment<byte>>> download;
    private readonly Action<Exception> reportFailure;
    private int dragState, inOperation, failureReported;
    private bool asyncMode = true;

    internal PhotoDragData(string name, Func<Task<ArraySegment<byte>>> download, Action<Exception> reportFailure)
    {
        this.name = name;
        this.download = new(() => Task.Run(download));
        this.reportFailure = reportFailure;
    }

    internal void Drag()
    {
        Marshal.ThrowExceptionForHR(OleInitialize(IntPtr.Zero));
        try
        {
            if (GetAsyncKeyState(1) < 0) Marshal.ThrowExceptionForHR(DoDragDrop(this, this, 1, out _));
        }
        finally { OleUninitialize(); }
    }

    public int QueryContinueDrag(bool escape, uint keys)
    {
        if (escape || (keys & 2) != 0 || Volatile.Read(ref dragState) == 2)
        {
            Volatile.Write(ref dragState, 2);
            return Cancel;
        }
        if ((keys & 1) != 0) return 0;
        Volatile.Write(ref dragState, 1);
        return Drop;
    }

    public int GiveFeedback(uint effect) => DefaultCursor;
    public void SetAsyncMode(bool value) => asyncMode = value;
    public void GetAsyncMode(out bool value) => value = asyncMode;
    public void StartOperation(IntPtr context) => Volatile.Write(ref inOperation, 1);
    public void InOperation(out bool value) => value = Volatile.Read(ref inOperation) != 0;
    public void EndOperation(int result, IntPtr context, uint effects) => Volatile.Write(ref inOperation, 0);

    public int QueryGetData(ref FORMATETC format)
    {
        if (format.dwAspect != DVASPECT.DVASPECT_CONTENT) return BadFormat;
        if (format.cfFormat == contents.cfFormat && format.lindex is -1 or 0 && (format.tymed & contents.tymed) != 0) return 0;
        if ((format.cfFormat == descriptor.cfFormat || format.cfFormat == dragLoop.cfFormat) && (format.tymed & TYMED.TYMED_HGLOBAL) != 0) return 0;
        return BadFormat;
    }

    public void GetData(ref FORMATETC format, out STGMEDIUM medium)
    {
        Marshal.ThrowExceptionForHR(QueryGetData(ref format));
        var isDropped = Volatile.Read(ref dragState) == 1;
        if (format.cfFormat == descriptor.cfFormat)
        {
            var info = new FileGroup { Count = 1, File = new() { Flags = 0x80004004, Attributes = 0x80, Name = name } };
            medium = GlobalMedium(Marshal.SizeOf<FileGroup>(), address => Marshal.StructureToPtr(info, address, false));
        }
        else if (format.cfFormat == dragLoop.cfFormat)
        {
            medium = GlobalMedium(sizeof(int), address => Marshal.WriteInt32(address, isDropped ? 0 : 1));
        }
        else
        {
            if (!isDropped) throw new COMException("The drag is still in progress", Pending);
            try
            {
                var file = download.Value.GetAwaiter().GetResult();
                // The transfer receiver supplies an array whose first byte is the start of the file.
                var stream = SHCreateMemStream(file.Array!, (uint)file.Count);
                if (stream == IntPtr.Zero) throw new IOException("Windows could not create the dropped file stream");
                medium = new STGMEDIUM { tymed = TYMED.TYMED_ISTREAM, unionmember = stream };
            }
            catch (Exception error)
            {
                if (Interlocked.Exchange(ref failureReported, 1) == 0) reportFailure(error);
                throw new COMException("Unity could not download the original photo", unchecked((int)0x80004005));
            }
        }
    }

    public IEnumFORMATETC EnumFormatEtc(DATADIR direction)
    {
        if (direction != DATADIR.DATADIR_GET) throw new COMException(null, NotImplemented);
        Marshal.ThrowExceptionForHR(SHCreateStdEnumFmtEtc(3, [descriptor, contents, dragLoop], out var formats));
        return formats;
    }

    public void GetDataHere(ref FORMATETC format, ref STGMEDIUM medium) => throw new COMException(null, NotImplemented);
    public int GetCanonicalFormatEtc(ref FORMATETC input, out FORMATETC output) { output = default; return NotImplemented; }
    public void SetData(ref FORMATETC format, ref STGMEDIUM medium, bool release) { if (release) ReleaseStgMedium(ref medium); }
    public int DAdvise(ref FORMATETC format, ADVF flags, IAdviseSink sink, out int connection) { connection = 0; return NoAdvice; }
    public void DUnadvise(int connection) => throw new COMException(null, NoAdvice);
    public int EnumDAdvise(out IEnumSTATDATA? data) { data = null; return NoAdvice; }

    private static FORMATETC Format(string name, TYMED kind, int index = -1) => new()
    {
        cfFormat = unchecked((short)RegisterClipboardFormat(name)), dwAspect = DVASPECT.DVASPECT_CONTENT, lindex = index, tymed = kind
    };

    private static STGMEDIUM GlobalMedium(int size, Action<IntPtr> write)
    {
        var handle = GlobalAlloc(0x42, (nuint)size);
        if (handle == IntPtr.Zero) throw new OutOfMemoryException();
        try
        {
            var address = GlobalLock(handle);
            if (address == IntPtr.Zero) throw new IOException("Windows could not allocate drag data");
            try { write(address); }
            finally { GlobalUnlock(handle); }
            return new STGMEDIUM { tymed = TYMED.TYMED_HGLOBAL, unionmember = handle };
        }
        catch { GlobalFree(handle); throw; }
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct FileDescriptor
    {
        public uint Flags;
        public Guid ClassId;
        public int Width, Height, X, Y;
        public uint Attributes;
        public FILETIME Created, Accessed, Written;
        public uint SizeHigh, SizeLow;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string Name;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct FileGroup { public uint Count; public FileDescriptor File; }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern uint RegisterClipboardFormat(string name);
    [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int key);
    [DllImport("ole32.dll")] private static extern int OleInitialize(IntPtr reserved);
    [DllImport("ole32.dll")] private static extern void OleUninitialize();
    [DllImport("ole32.dll")] private static extern int DoDragDrop(IDataObject data, IPhotoDropSource source, uint allowed, out uint actual);
    [DllImport("ole32.dll")] internal static extern void ReleaseStgMedium(ref STGMEDIUM medium);
    [DllImport("shell32.dll")] private static extern int SHCreateStdEnumFmtEtc(uint count, [In] FORMATETC[] formats, out IEnumFORMATETC enumerator);
    [DllImport("shlwapi.dll")] private static extern IntPtr SHCreateMemStream([In] byte[] bytes, uint count);
    [DllImport("kernel32.dll")] private static extern IntPtr GlobalAlloc(uint flags, nuint count);
    [DllImport("kernel32.dll")] internal static extern IntPtr GlobalLock(IntPtr memory);
    [DllImport("kernel32.dll")] internal static extern bool GlobalUnlock(IntPtr memory);
    [DllImport("kernel32.dll")] private static extern IntPtr GlobalFree(IntPtr memory);
}
