using System.Runtime.InteropServices;

namespace Spotright.Native;

/// <summary>The few shell COM interfaces Spotright talks to: items, their names and their images.</summary>
internal static class Shell
{
    public static readonly Guid IID_IShellItem = new("43826d1e-e718-42ee-bc55-a1e261c37bfe");
    public static readonly Guid IID_IShellItem2 = new("7e9fb0d3-919f-4307-ab2e-9b1860310c93");
    public static readonly Guid IID_IShellItemImageFactory = new("bcc18b79-ba16-442f-80c4-8a59c30c463b");
    public static readonly Guid BHID_EnumItems = new("94f60519-2850-4924-aa5a-d15e84868039");
    public static readonly Guid IID_IEnumShellItems = new("70629033-e363-4a28-a567-0db78006e6d7");

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, PreserveSig = false)]
    public static extern void SHCreateItemFromParsingName(
        string path, IntPtr bindingContext, [In] ref Guid riid, [MarshalAs(UnmanagedType.Interface)] out object item);

    public enum SIGDN : uint
    {
        NORMALDISPLAY = 0,
        PARENTRELATIVEPARSING = 0x80018001,
        DESKTOPABSOLUTEPARSING = 0x80028000,
        FILESYSPATH = 0x80058000,
    }

    [ComImport, Guid("43826d1e-e718-42ee-bc55-a1e261c37bfe"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IShellItem
    {
        void BindToHandler(IntPtr bindingContext, [In] ref Guid bhid, [In] ref Guid riid, [MarshalAs(UnmanagedType.Interface)] out object handler);
        void GetParent(out IShellItem parent);
        [PreserveSig] int GetDisplayName(SIGDN sigdn, out IntPtr name);
        void GetAttributes(uint mask, out uint attributes);
        void Compare(IShellItem other, uint hint, out int order);
    }

    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    public struct PROPERTYKEY(Guid fmtid, uint pid)
    {
        public Guid fmtid = fmtid;
        public uint pid = pid;
    }

    /// <summary>System.Link.TargetParsingPath: what a Start menu shortcut points at.</summary>
    public static readonly PROPERTYKEY PKEY_Link_TargetParsingPath = new(new Guid("B9B4B3FC-2B51-4A42-B5D8-324146AFCF25"), 2);
    /// <summary>System.AppUserModel.ID.</summary>
    public static readonly PROPERTYKEY PKEY_AppUserModel_ID = new(new Guid("9F4C2855-9F79-4B39-A8D0-E1D42DE1D5F3"), 5);
    /// <summary>System.AppUserModel.PackageFullName, present only on packaged apps.</summary>
    public static readonly PROPERTYKEY PKEY_AppUserModel_PackageFullName = new(new Guid("9F4C2855-9F79-4B39-A8D0-E1D42DE1D5F3"), 21);

    [ComImport, Guid("7e9fb0d3-919f-4307-ab2e-9b1860310c93"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IShellItem2
    {
        // IShellItem
        void BindToHandler(IntPtr bindingContext, [In] ref Guid bhid, [In] ref Guid riid, [MarshalAs(UnmanagedType.Interface)] out object handler);
        void GetParent(out IShellItem parent);
        [PreserveSig] int GetDisplayName(SIGDN sigdn, out IntPtr name);
        void GetAttributes(uint mask, out uint attributes);
        void Compare(IShellItem other, uint hint, out int order);
        // IShellItem2
        void GetPropertyStore(int flags, [In] ref Guid riid, out IntPtr store);
        void GetPropertyStoreWithCreateObject(int flags, IntPtr createObject, [In] ref Guid riid, out IntPtr store);
        void GetPropertyStoreForKeys(IntPtr keys, uint count, int flags, [In] ref Guid riid, out IntPtr store);
        void GetPropertyDescriptionList([In] ref PROPERTYKEY key, [In] ref Guid riid, out IntPtr list);
        void Update(IntPtr bindingContext);
        void GetProperty([In] ref PROPERTYKEY key, IntPtr value);
        void GetCLSID([In] ref PROPERTYKEY key, out Guid clsid);
        void GetFileTime([In] ref PROPERTYKEY key, out long fileTime);
        void GetInt32([In] ref PROPERTYKEY key, out int value);
        [PreserveSig] int GetString([In] ref PROPERTYKEY key, out IntPtr value);
    }

    [ComImport, Guid("70629033-e363-4a28-a567-0db78006e6d7"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IEnumShellItems
    {
        [PreserveSig] int Next(uint count, [MarshalAs(UnmanagedType.Interface)] out IShellItem item, out uint fetched);
        void Skip(uint count);
        void Reset();
        void Clone(out IEnumShellItems copy);
    }

    [Flags]
    public enum SIIGBF : uint
    {
        ResizeToFit = 0x0,
        BiggerSizeOk = 0x1,
        MemoryOnly = 0x2,
        IconOnly = 0x4,
        ThumbnailOnly = 0x8,
        InCacheOnly = 0x10,
        CropToSquare = 0x20,
        ScaleUp = 0x100,
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct SIZE(int cx, int cy)
    {
        public int cx = cx;
        public int cy = cy;
    }

    [ComImport, Guid("bcc18b79-ba16-442f-80c4-8a59c30c463b"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IShellItemImageFactory
    {
        [PreserveSig] int GetImage(SIZE size, SIIGBF flags, out IntPtr bitmap);
    }

    public static string? DisplayName(IShellItem item, SIGDN sigdn)
    {
        if (item.GetDisplayName(sigdn, out var pointer) != 0 || pointer == IntPtr.Zero) return null;
        try { return Marshal.PtrToStringUni(pointer); }
        finally { Win32.CoTaskMemFree(pointer); }
    }

    public static string? StringProperty(IShellItem2 item, PROPERTYKEY key)
    {
        if (item.GetString(ref key, out var pointer) != 0 || pointer == IntPtr.Zero) return null;
        try { return Marshal.PtrToStringUni(pointer); }
        finally { Win32.CoTaskMemFree(pointer); }
    }
}
