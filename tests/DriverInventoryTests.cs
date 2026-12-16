using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;

namespace QingJian
{
    internal static class DriverInventoryTests
    {
        static void Verify(bool condition, string label)
        {
            if (!condition) throw new InvalidOperationException(label);
        }

        static DeviceDriver Find(InventoryResult result, string id)
        {
            return result.Devices.Find(delegate(DeviceDriver d) {
                return id.Equals(d.InstanceId, StringComparison.OrdinalIgnoreCase);
            });
        }

        static void Synthetic()
        {
            Verify(DriverInventory.ParseDate("20240229000000.000000+720") == new DateTime(2024, 2, 29),
                "calendar date");
            Verify(!DriverInventory.ParseDate(null).HasValue &&
                !DriverInventory.ParseDate("20250229000000.000000-060").HasValue &&
                !DriverInventory.ParseDate("**************.******+***").HasValue, "missing or bad date");
            string[] values = DriverInventory.Ids(new[] { null, "  ", "  Full ", "full", "Short" });
            Verify(values.Length == 2 && values[0] == "Full" && values[1] == "Short", "ordered IDs");
            Verify(DriverInventory.Ids(null).Length == 0 && DriverInventory.Ids(" X ")[0] == "X", "scalar ID");
            var devices = new List<DeviceDriver> {
                new DeviceDriver { InstanceId = "Example-1", Name = "示例设备", ProblemCode = 0,
                    ClassName = "Display", Vendor = "Manufacturer", HardwareIds = new[] { "same-model", "b" } },
                new DeviceDriver { InstanceId = "EXAMPLE-1 ", Name = "示例设备", ProblemCode = 0 },
                new DeviceDriver { InstanceId = "Example-2", Name = "示例设备", ProblemCode = 28,
                    HardwareIds = new[] { "same-model" } },
                new DeviceDriver { InstanceId = "Example-3", Name = "示例设备", ProblemCode = 22 },
                new DeviceDriver { InstanceId = "Example-4" }
            };
            var drivers = new List<DeviceDriver> {
                new DeviceDriver { InstanceId = "example-1", Name = "driver name",
                    Inf = "example.inf", Version = "2.0", Vendor = "Provider", Signed = true,
                    HardwareIds = new[] { "short" }, CompatibleIds = new[] { "generic" } },
                new DeviceDriver { InstanceId = "Example-1", Version = "2.0", Date = new DateTime(2024, 1, 2) },
                new DeviceDriver { InstanceId = "Example-3", Version = "0.99", Signed = false },
                new DeviceDriver { InstanceId = "Unattached", Version = "3.0" }
            };
            var result = DriverInventory.Merge(devices, drivers, true, true, CancellationToken.None);
            Verify(result.Warnings.Count == 0 && result.Devices.Count == 4 &&
                Find(result, "Unattached") == null, "deduplication and current device membership");
            DeviceDriver one = Find(result, "Example-1");
            Verify(one.Name == "示例设备" && one.Vendor == "Provider" && one.Version == "2.0" &&
                one.Inf == "example.inf" && one.Signed == true && one.Date == new DateTime(2024, 1, 2) &&
                one.HardwareIds.Length == 2 && one.HardwareIds[0] == "same-model" &&
                one.CompatibleIds[0] == "generic" && one.ProblemCode == 0, "combined record");
            DeviceDriver two = Find(result, "Example-2");
            Verify(two.ProblemCode == 28 && two.Signed == null && two.Version == "" && two.Inf == "",
                "same name or hardware model is not identity");
            DeviceDriver three = Find(result, "Example-3");
            Verify(three.ProblemCode == 22 && three.Signed == false, "disabled and explicit false");
            DeviceDriver four = Find(result, "Example-4");
            Verify(four.ProblemCode == null && four.HardwareIds.Length == 0 && four.Name.Length > 0,
                "unknown status");
            drivers.Add(new DeviceDriver { InstanceId = "EXAMPLE-1", Version = "9.0" });
            var conflict = DriverInventory.Merge(devices, drivers, true, true, CancellationToken.None);
            Verify(Find(conflict, "Example-1").Version == "" && conflict.Warnings.Count == 1,
                "no invented active version");
            devices.Add(new DeviceDriver { Name = "no identity" });
            var fallback = DriverInventory.Merge(devices, drivers, false, false, CancellationToken.None);
            Verify(fallback.Warnings.Count >= 3 && fallback.Devices.Count == 5 &&
                Find(fallback, "Unattached").ProblemCode == null, "partial WMI availability");
            try
            {
                DriverInventory.Read(new CancellationToken(true));
                throw new Exception("ignored cancellation");
            }
            catch (OperationCanceledException) { }
            Console.WriteLine("Driver inventory synthetic tests passed");
        }

        // 只有显式传入 --live 时读取本机清单，控制台仅打印数量。
        static void Live()
        {
            var clock = Stopwatch.StartNew();
            var inventory = DriverInventory.Read(CancellationToken.None);
            clock.Stop();
            var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            int versions = 0, signed = 0, dates = 0, hardware = 0, compatible = 0, status = 0, issues = 0;
            foreach (DeviceDriver device in inventory.Devices)
            {
                Verify(device.Name.Length > 0 && device.InstanceId.Length > 0 && ids.Add(device.InstanceId),
                    "invalid device identity or duplicate");
                if (device.Version.Length != 0) versions++;
                if (device.Signed.HasValue) signed++;
                if (device.Date.HasValue) dates++;
                if (device.HardwareIds.Length > 0) hardware++;
                if (device.CompatibleIds.Length > 0) compatible++;
                if (device.ProblemCode.HasValue) status++;
                if (device.ProblemCode.GetValueOrDefault() != 0) issues++;
            }
            Console.WriteLine("Devices={0}, versions={1}, known signature flags={2}, dates={3}, " +
                "hardware={4}, compatible={5}, known status={6}, nonzero={7}, warnings={8}, ms={9}",
                inventory.Devices.Count, versions, signed, dates, hardware, compatible, status,
                issues, inventory.Warnings.Count, clock.ElapsedMilliseconds);
            Verify(ids.Count > 0 && status > 0 && versions > 0, "local records could not be retrieved");
        }

        public static void Main(string[] args)
        {
            Synthetic();
            if (Array.IndexOf(args, "--live") >= 0) Live();
        }
    }
}
