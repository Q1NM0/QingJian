using System;
using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace QingJian
{
    // Only ITransferSource.RecycleItem is called. No permanent-delete fallback.
    internal static class Recycle
    {
        [ComImport, Guid("43826d1e-e718-42ee-bc55-a1e261c37bfe"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IShellItem
        {
            void BindToHandler(IntPtr context, ref Guid handler, ref Guid iid, out ITransferSource source);
            void GetParent(out IShellItem parent);
            void GetDisplayName(uint type, [MarshalAs(UnmanagedType.LPWStr)] out string name);
        }
        [ComImport, Guid("00adb003-bde9-45c6-8e29-d09f9353e108"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface ITransferSource
        {
            void Advise(); void Unadvise(); void SetProperties(); void OpenItem(); void MoveItem();
            [PreserveSig] int RecycleItem(IShellItem source, IShellItem destination, uint flags, out IShellItem recycled);
        }
        [DllImport("shell32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, PreserveSig = false)]
        static extern void SHCreateItemFromParsingName(string path, IntPtr context, ref Guid iid, out IShellItem item);
        [DllImport("shell32.dll", ExactSpelling = true, PreserveSig = false)]
        static extern void SHGetKnownFolderItem(ref Guid folder, uint flags, IntPtr token, ref Guid iid, out IShellItem item);

        [StructLayout(LayoutKind.Sequential)]
        struct FileInfoNative
        {
            public uint Attributes;
            public System.Runtime.InteropServices.ComTypes.FILETIME Created, Accessed, Written;
            public uint Volume, SizeHi, SizeLo, LinkCount, IndexHi, IndexLo;
        }
        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool GetFileInformationByHandle(SafeFileHandle handle, out FileInfoNative info);
        static void Release(object rcw) { if (rcw != null) Marshal.ReleaseComObject(rcw); }

        public static void Move(Finding item, int days, bool isolate=false)
        {
            bool recommended;
            if (item == null || SafeStore.IsProtected(item.Path) || !item.Selected || item.Category != Category.Junk || item.InspectOnly || days < 7 ||
                !Eligible(item, days, out recommended) || (item.Recommended && !recommended))
                throw new IOException("文件已变化、受保护或不在检查范围内");
            if(isolate)
            {
                SafeStore.Put(item.Path,item.Bytes.Value,item.ModifiedLocal.Value.ToUniversalTime(),item.Reason);
                return;
            }
            // Prevent writes during the final check. Keep delete sharing so the shell can rename it.
            using (FileStream file = File.Open(item.Path, FileMode.Open, FileAccess.Read, FileShare.Delete))
            {
                FileInfoNative info;
                if (!GetFileInformationByHandle(file.SafeFileHandle, out info) || info.LinkCount != 1 ||
                    (info.Attributes & (uint)(FileAttributes.System | FileAttributes.ReadOnly | FileAttributes.ReparsePoint | FileAttributes.Offline | FileAttributes.Directory)) != 0 ||
                    file.Length != item.Bytes || !Eligible(item, days, out recommended))
                    throw new IOException("文件已变化、正在使用或存在链接");
                Send(item.Path);
            }
        }

        internal static bool Eligible(Finding item, int days, out bool recommended)
        {
            if (item.DriveJunk) return DriveJunkScanner.CanRecycle(item, days, out recommended);
            return FileScanner.CanRecycle(item, days, out recommended) ||
                AppCacheScanner.CanRecycle(item, days, out recommended);
        }

        static void Send(string path)
        {
            Guid iid = typeof(IShellItem).GUID;
            Guid folder = new Guid("B7534046-3ECB-4C18-BE4E-64CD4CB7D6AC");
            Guid transfer = new Guid("d5e346a1-f753-4932-b403-4574800e2498");
            Guid sourceIID = typeof(ITransferSource).GUID;
            IShellItem input = null, parent = null, bin = null, output = null;
            ITransferSource engine = null;
            try
            {
                SHCreateItemFromParsingName(path, IntPtr.Zero, ref iid, out input);
                string resolved;
                input.GetDisplayName(0x80058000, out resolved); // SIGDN_FILESYSPATH
                if (!String.Equals(resolved, path, StringComparison.OrdinalIgnoreCase))
                    throw new IOException("系统解析的路径已变化");
                input.GetParent(out parent);
                parent.BindToHandler(IntPtr.Zero, ref transfer, ref sourceIID, out engine);
                SHGetKnownFolderItem(ref folder, 0, IntPtr.Zero, ref iid, out bin);
                int hr = engine.RecycleItem(input, bin, 0x80, out output);
                if (hr < 0) Marshal.ThrowExceptionForHR(hr);
                if (output == null || File.Exists(path)) throw new IOException("系统未确认回收，请检查回收站");
            }
            finally
            {
                Release(output); Release(bin); Release(engine); Release(parent); Release(input);
            }
        }
    }
}
