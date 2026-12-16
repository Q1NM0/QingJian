using System;
using System.Collections.Generic;
using System.Globalization;
using System.Management;
using System.Runtime.InteropServices;
using System.Security;
using System.Threading;

namespace QingJian
{
    internal sealed class InventoryResult
    {
        public List<DeviceDriver> Devices = new List<DeviceDriver>();
        public List<string> Warnings = new List<string>();
        public bool Complete { get { return Devices.Count != 0 && Warnings.Count == 0; } }
    }

    internal sealed class DeviceDriver
    {
        public string Name { get; internal set; }
        public string Vendor { get; internal set; }
        public string Version { get; internal set; }
        public string ClassName { get; internal set; }
        public string Inf { get; internal set; }
        public string InstanceId { get; internal set; }
        public string[] HardwareIds { get; internal set; }
        public string[] CompatibleIds { get; internal set; }
        public DateTime? Date { get; internal set; }
        public int? ProblemCode { get; internal set; }
        public bool? Signed { get; internal set; }

        public DeviceDriver()
        {
            Name = Vendor = Version = ClassName = Inf = InstanceId = "";
            HardwareIds = CompatibleIds = new string[0];
        }
    }

    internal static class DriverInventory
    {
        const string EntityQuery = "SELECT DeviceID,PNPDeviceID,Present,Name,Caption,Description," +
            "Manufacturer,PNPClass,HardwareID,CompatibleID,ConfigManagerErrorCode FROM Win32_PnPEntity";
        const string DriverQuery = "SELECT DeviceID,DeviceName,FriendlyName,Description,DriverProviderName," +
            "Manufacturer,DeviceClass,InfName,DriverVersion,DriverDate,HardWareID,CompatID,IsSigned " +
            "FROM Win32_PnPSignedDriver";

        public static InventoryResult Read(CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            var devices = new List<DeviceDriver>();
            var drivers = new List<DeviceDriver>();
            bool devicesOk = Query(EntityQuery, devices, ParseEntity, token);
            bool driversOk = Query(DriverQuery, drivers, ParseDriver, token);
            return Merge(devices, drivers, devicesOk, driversOk, token);
        }

        // 固定使用本机 WMI。查询不调用任何设备管理方法，也不保存设备标识。
        static bool Query(string query, List<DeviceDriver> output,
            Func<ManagementBaseObject, DeviceDriver> parse, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            var options = new EnumerationOptions { ReturnImmediately = true, Rewindable = false,
                BlockSize = 16, Timeout = TimeSpan.FromSeconds(15) };
            try
            {
                using (var searcher = new ManagementObjectSearcher(new ManagementScope(@"\\.\root\CIMV2"),
                    new ObjectQuery(query), options))
                using (var rows = searcher.Get())
                {
                    foreach (ManagementBaseObject row in rows)
                    {
                        using (row)
                        {
                            token.ThrowIfCancellationRequested();
                            DeviceDriver d = parse(row);
                            if (d != null) output.Add(d);
                        }
                    }
                }
                return true;
            }
            catch (Exception ex)
            {
                if (!(ex is ManagementException || ex is COMException || ex is UnauthorizedAccessException ||
                      ex is SecurityException || ex is InvalidOperationException || ex is TimeoutException))
                    throw;
                token.ThrowIfCancellationRequested();
                return false;
            }
        }

        static DeviceDriver ParseEntity(ManagementBaseObject row)
        {
            if (row["Present"] is bool && !(bool)row["Present"]) return null;
            int code;
            bool known = Int32.TryParse(Convert.ToString(row["ConfigManagerErrorCode"], CultureInfo.InvariantCulture),
                NumberStyles.None, CultureInfo.InvariantCulture, out code);
            return new DeviceDriver {
                InstanceId = First(row["DeviceID"], row["PNPDeviceID"]),
                Name = First(row["Name"], row["Caption"], row["Description"]),
                Vendor = First(row["Manufacturer"]), ClassName = First(row["PNPClass"]),
                HardwareIds = Ids(row["HardwareID"]), CompatibleIds = Ids(row["CompatibleID"]),
                ProblemCode = known ? (int?)code : null
            };
        }

        static DeviceDriver ParseDriver(ManagementBaseObject row)
        {
            return new DeviceDriver {
                InstanceId = First(row["DeviceID"]),
                Name = First(row["FriendlyName"], row["DeviceName"], row["Description"]),
                Vendor = First(row["DriverProviderName"], row["Manufacturer"]),
                ClassName = First(row["DeviceClass"]), Version = First(row["DriverVersion"]),
                Inf = First(row["InfName"]), Date = ParseDate(row["DriverDate"]),
                HardwareIds = Ids(row["HardWareID"]), CompatibleIds = Ids(row["CompatID"]),
                Signed = row["IsSigned"] as bool?
            };
        }

        static string First(params object[] values)
        {
            foreach (object value in values)
            {
                string text = value as string;
                if (!String.IsNullOrWhiteSpace(text)) return text.Trim();
            }
            return "";
        }

        // 驱动包日期按原有日历日显示，不能因本机时区转换而偏移一天。
        internal static DateTime? ParseDate(object data)
        {
            if (data is DateTime) return ((DateTime)data).Date;
            string value = data as string;
            DateTime parsed;
            if (value == null || value.Length < 8 || !DateTime.TryParseExact(value.Substring(0, 8),
                "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.None, out parsed)) return null;
            return parsed;
        }

        internal static string[] Ids(object data)
        {
            string[] values = data as string[];
            if (values == null) values = new[] { data as string };
            var ordered = new List<string>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (string raw in values)
            {
                if (String.IsNullOrWhiteSpace(raw)) continue;
                string value = raw.Trim();
                if (seen.Add(value)) ordered.Add(value);
            }
            return ordered.ToArray();
        }

        static bool Different(string a, string b)
        {
            return !String.IsNullOrWhiteSpace(a) && !String.IsNullOrWhiteSpace(b) &&
                   !String.Equals(a.Trim(), b.Trim(), StringComparison.OrdinalIgnoreCase);
        }

        // 对同一设备有多条驱动记录时，不根据版本高低猜测哪一条正在使用。
        static bool Conflict(DeviceDriver a, DeviceDriver b)
        {
            return Different(a.Version, b.Version) || Different(a.Inf, b.Inf) ||
                (a.Date.HasValue && b.Date.HasValue && a.Date != b.Date) ||
                (a.Signed.HasValue && b.Signed.HasValue && a.Signed != b.Signed);
        }

        static string[] Preferred(string[] primary, string[] secondary)
        {
            string[] ids = Ids(primary);
            return ids.Length > 0 ? ids : Ids(secondary);
        }

        static DeviceDriver Combine(DeviceDriver entity, DeviceDriver driver)
        {
            return new DeviceDriver {
                InstanceId = First(entity.InstanceId, driver.InstanceId), Name = First(entity.Name, driver.Name),
                Vendor = First(driver.Vendor, entity.Vendor), ClassName = First(entity.ClassName, driver.ClassName),
                HardwareIds = Preferred(entity.HardwareIds, driver.HardwareIds),
                CompatibleIds = Preferred(entity.CompatibleIds, driver.CompatibleIds),
                ProblemCode = entity.ProblemCode ?? driver.ProblemCode,
                Version = First(driver.Version, entity.Version), Inf = First(driver.Inf, entity.Inf),
                Date = driver.Date ?? entity.Date, Signed = driver.Signed ?? entity.Signed
            };
        }

        internal static InventoryResult Merge(List<DeviceDriver> entities, List<DeviceDriver> drivers,
            bool entitiesOk, bool driversOk, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            var result = new InventoryResult();
            var devices = new Dictionary<string, DeviceDriver>(StringComparer.OrdinalIgnoreCase);
            var packages = new Dictionary<string, DeviceDriver>(StringComparer.OrdinalIgnoreCase);
            var ambiguous = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            int missingId = 0;
            foreach (DeviceDriver entity in entities)
            {
                token.ThrowIfCancellationRequested();
                string id = First(entity.InstanceId);
                if (id.Length == 0) { missingId++; continue; }
                DeviceDriver prior;
                devices[id] = devices.TryGetValue(id, out prior) ? Combine(prior, entity) : entity;
            }
            bool fallback = !entitiesOk || devices.Count == 0;
            if (fallback)
                result.Warnings.Add("Windows 未返回完整的设备清单。仅有驱动记录的设备可能未连接，状态未知。");
            if (!driversOk || (drivers.Count == 0 && devices.Count != 0))
                result.Warnings.Add("未能取得完整的驱动记录。版本、日期或签名信息缺失时无法判断驱动是否安装。");
            foreach (DeviceDriver driver in drivers)
            {
                token.ThrowIfCancellationRequested();
                string id = First(driver.InstanceId);
                if (id.Length == 0) { missingId++; continue; }
                // 完整枚举时以设备表为准，避免把已移除设备的驱动记录当作在用设备。
                if (!devices.ContainsKey(id))
                {
                    if (!fallback) continue;
                    devices.Add(id, new DeviceDriver { InstanceId = id });
                }
                DeviceDriver prior;
                if (!packages.TryGetValue(id, out prior)) packages.Add(id, driver);
                else if (Conflict(prior, driver)) ambiguous.Add(id);
                else packages[id] = Combine(prior, driver);
            }
            if (missingId > 0) result.Warnings.Add("跳过 " + missingId + " 条缺少设备实例标识的记录。");
            if (ambiguous.Count > 0)
                result.Warnings.Add(ambiguous.Count + " 个设备存在不同的驱动记录，未采用有冲突的驱动信息。");
            foreach (var pair in devices)
            {
                token.ThrowIfCancellationRequested();
                DeviceDriver driver;
                if (ambiguous.Contains(pair.Key) || !packages.TryGetValue(pair.Key, out driver))
                    driver = new DeviceDriver();
                DeviceDriver item = Combine(pair.Value, driver);
                if (item.Name.Length == 0) item.Name = "未命名设备";
                result.Devices.Add(item);
            }
            result.Devices.Sort(delegate(DeviceDriver a, DeviceDriver b) {
                int byName = StringComparer.CurrentCultureIgnoreCase.Compare(a.Name, b.Name);
                return byName != 0 ? byName : StringComparer.OrdinalIgnoreCase.Compare(a.InstanceId, b.InstanceId);
            });
            token.ThrowIfCancellationRequested();
            return result;
        }
    }
}
