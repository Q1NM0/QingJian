using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;

namespace QingJian
{
    // Only inspect drive mappings and volume metadata. Never enumerate a root's files.
    internal static class DiskCatalog
    {
        const uint Fixed = 3, FailCriticalErrors = 0x0001;

        public static string[] ReadyRoots()
        {
            return SelectRoots(GetLogicalDrives(), WindowsRoot(), Read);
        }

        public static bool IsReady(string root)
        {
            return Read(Normalize(root)) != null;
        }

        public static string Description(string root)
        {
            root = Normalize(root);
            Volume info = Read(root);
            if (info == null) return "不可用";
            return (root == WindowsRoot() ? "系统盘   " : "") +
                "可用 " + Format.Size(info.Available) + " / 共 " + Format.Size(info.Total);
        }

        internal sealed class Volume
        {
            internal readonly string Device, Id;
            internal readonly long Available, Total;

            internal Volume(string device, string id, long available, long total)
            {
                Device = device;
                Id = id;
                Available = available;
                Total = total;
            }
        }

        internal static string[] SelectRoots(uint mask, string system, Func<string, Volume> read)
        {
            // Prefer the Windows drive letter if the same volume has several letters.
            var candidates = new List<string>();
            for (int bit = 0; bit < 26; bit++)
            {
                if ((mask & (1u << bit)) == 0) continue;
                string root = (char)('A' + bit) + @":\";
                if (root == system) candidates.Insert(0, root);
                else candidates.Add(root);
            }

            var roots = new List<string>();
            var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var devices = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (string root in candidates)
            {
                Volume info = read(root);
                if (info == null || ids.Contains(info.Id) || devices.Contains(info.Device)) continue;
                ids.Add(info.Id);
                devices.Add(info.Device);
                roots.Add(root);
            }
            return roots.ToArray();
        }

        static string Normalize(string root)
        {
            if (root == null || root.Length != 3 || root[1] != ':' || root[2] != '\\') return null;
            char c = root[0];
            if (c >= 'a' && c <= 'z') c = (char)(c - 'a' + 'A');
            return c >= 'A' && c <= 'Z' ? c + @":\" : null;
        }

        static string WindowsRoot()
        {
            var path = new StringBuilder(260);
            uint length = GetSystemWindowsDirectoryW(path, path.Capacity);
            if (length < 2 || length >= path.Capacity) return null;
            return Normalize(path.ToString(0, 2) + @"\");
        }

        // QueryDosDevice returns the active mapping first, then older mappings.
        // Inspect the name before any media operation, including GetDriveType.
        static string Mapping(string root)
        {
            var buf = new char[1024];
            uint count = QueryDosDeviceW(root.Substring(0, 2), buf, buf.Length);
            if (count == 0 || count > buf.Length) return null;
            int end = Array.IndexOf(buf, '\0', 0, (int)count);
            return end > 0 ? new string(buf, 0, end) : null;
        }

        internal static bool DirectVolume(string target)
        {
            // Reject SUBST, UNC, redirected devices, optical and floppy devices,
            // shadow copies, and paths to folders under a local volume.
            const string prefix = @"\Device\HarddiskVolume";
            if (target == null || !target.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) ||
                target.Length == prefix.Length) return false;
            for (int i = prefix.Length; i < target.Length; i++)
                if (target[i] < '0' || target[i] > '9') return false;
            return true;
        }

        static Volume Read(string root)
        {
            if (root == null) return null;
            string device = Mapping(root);
            if (!DirectVolume(device)) return null;
            uint previous, ignored;
            if (!SetThreadErrorMode(GetThreadErrorMode() | FailCriticalErrors, out previous)) return null;
            try
            {
                if (GetDriveTypeW(root) != Fixed) return null;
                var name = new StringBuilder(64);
                if (!GetVolumeNameForVolumeMountPointW(root, name, name.Capacity)) return null;
                string volume = name.ToString();
                long available, total;
                // Query the volume itself, not a letter that might have been remapped.
                if (!GetDiskFreeSpaceExW(volume, out available, out total, IntPtr.Zero) ||
                    total <= 0 || available < 0 || available > total ||
                    !device.Equals(Mapping(root), StringComparison.OrdinalIgnoreCase)) return null;
                return new Volume(device, volume, available, total);
            }
            finally { SetThreadErrorMode(previous, out ignored); }
        }

        [DllImport("kernel32.dll", ExactSpelling = true)]
        static extern uint GetLogicalDrives();
        [DllImport("kernel32.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
        static extern uint GetSystemWindowsDirectoryW(StringBuilder path, int capacity);
        [DllImport("kernel32.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
        static extern uint QueryDosDeviceW(string device, [Out] char[] targets, int capacity);
        [DllImport("kernel32.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
        static extern uint GetDriveTypeW(string root);
        [DllImport("kernel32.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
        static extern bool GetVolumeNameForVolumeMountPointW(string root, StringBuilder name, int capacity);
        [DllImport("kernel32.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
        static extern bool GetDiskFreeSpaceExW(string path, out long available, out long total, IntPtr unused);
        [DllImport("kernel32.dll", ExactSpelling = true)]
        static extern uint GetThreadErrorMode();
        [DllImport("kernel32.dll", ExactSpelling = true)]
        static extern bool SetThreadErrorMode(uint mode, out uint previous);
    }
}
