using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;

namespace QingJian
{
    // All offers, devices, and installation responses are synthetic. No WMI, WUA,
    // file, process, or network operations are needed to exercise these policies.
    internal static class DriverPolicyTests
    {
        static int checks;
        static readonly DateTime Old = new DateTime(2024, 8, 17), Newer = new DateTime(2025, 2, 13);

        static void Check(bool ok, string test)
        {
            if (!ok) throw new Exception("DriverPolicyTests failed: " + test);
            checks++;
        }

        static void Rejected(Action action, string test)
        {
            try { action(); }
            catch (InvalidOperationException) { checks++; return; }
            throw new Exception("DriverPolicyTests unexpectedly accepted: " + test);
        }

        static string Hardware(int n) { return @"TEST\AUDIO_DEVICE_" + n.ToString(CultureInfo.InvariantCulture); }
        static DeviceDriver Device(int n = 1)
        {
            return new DeviceDriver {
                InstanceId = Hardware(n) + @"\PORT_A", Name = "模拟音频设备 " + n,
                HardwareIds = new[] { Hardware(n) }, CompatibleIds = new[] { @"TEST\AUDIO" },
                ClassName = "Media", Vendor = "Example", Inf = "mock.inf",
                Version = "1.9.0.0", Date = Old, ProblemCode = 0, Signed = true
            };
        }

        static DriverOffer Offer(int n = 1)
        {
            return new DriverOffer {
                Native = new object(), Id = "0123abcd-1234-4321-8000-" + n.ToString("D12", CultureInfo.InvariantCulture),
                Revision = 7, HardwareId = Hardware(n), Title = "Example " + n + " - Media - 1.10.0.0",
                Manufacturer = "Example", Provider = "Example", Model = "Audio", ClassName = "Media",
                Version = "", Date = Newer, EulaAccepted = true, EulaText = "", Optional = false
            };
        }

        static DriverChoice Evaluate(DriverOffer o, params DeviceDriver[] devices)
        {
            return DriverPolicy.Evaluate(o, devices);
        }

        static DriverChoice Choice(int n = 1) { return Evaluate(Offer(n), Device(n)); }

        static void Comparison()
        {
            var o = Offer();
            var d = Device();
            string canonical = o.Id + ".7";
            o.Id = "{" + o.Id.ToUpperInvariant() + "}";
            Check(DriverPolicy.Key(o) == canonical, "canonical ID and revision");
            foreach (string id in new[] { "", "bad", Guid.Empty.ToString() })
            {
                var bad = Offer(); bad.Id = id;
                Check(DriverPolicy.Key(bad) == "" && !Evaluate(bad, d).CanInstall, "invalid ID");
            }
            var invalid = Offer(); invalid.Revision = 0;
            Check(!Evaluate(invalid, d).CanInstall, "missing revision");
            invalid = Offer(); invalid.Title = " ";
            Check(!Evaluate(invalid, d).CanInstall, "blank update title");
            Check(DriverPolicy.Number(o) == "1.10.0.0" && Evaluate(o, d).CanInstall, "numeric 1.10 > 1.9");
            o.Version = "  1.8.0.0  ";
            Check(DriverPolicy.Number(o) == "1.8.0.0" && !Evaluate(o, d).CanInstall, "explicit version beats title");
            o.Version = d.Version;
            Check(!Evaluate(o, d).CanInstall, "same version even with later date");
            o.Version = "2.0.0.0"; o.Date = Old.AddDays(-1);
            Check(!Evaluate(o, d).CanInstall, "reject older date even with higher version");
            o.Date = Old;
            Check(Evaluate(o, d).CanInstall, "higher version with same date");
            o.Version = "";
            foreach (string title in new[] { "App 1.10.0.0", "Example - 1.10.0", "Example - 1.10.0.0 beta",
                "Example - 2025-03-19", "Example - 1.2345678.9.0" })
            {
                o.Title = title;
                Check(DriverPolicy.Number(o) == "", "do not infer ambiguous title version");
            }
            o.Title = "音频设备"; o.Date = Old.AddHours(21);
            Check(!Evaluate(o, d).CanInstall, "same calendar day is insufficient without version");
            o.Date = Newer;
            Check(Evaluate(o, d).CanInstall && Evaluate(o, d).Target == "", "strictly later date fallback");
            var unusual=Device(); unusual.Version="custom";
            var dated=Evaluate(Offer(),unusual);
            Check(dated.CanInstall && dated.Info.Contains("日期较新"),"do not claim numeric comparison on date fallback");
            var extension=Offer(); extension.ClassName="Extension";
            Check(!Evaluate(extension,d).CanInstall,"different driver classes cannot compare directly");
            o.Date = null;
            Check(!Evaluate(o, d).CanInstall, "unknown version and date");
            d.Version = "";
            Check(!Evaluate(Offer(), d).CanInstall, "missing current version with ordinary device status");
            d.ProblemCode = 28; d.Date = null;
            Check(Evaluate(Offer(), d).CanInstall && DriverPolicy.Label(d).Contains("28"), "driver missing");
            Check(DriverPolicy.Val(" ") == "未知" && DriverPolicy.Date(null) == "未知", "display unknowns");
        }

        static void Matching()
        {
            var o = Offer(); o.HardwareId = " " + Hardware(1).ToLowerInvariant() + " ";
            var d = Device();
            Check(Evaluate(o, d).CanInstall, "case-insensitive exact ID");
            Check(!Evaluate(o, Device(2)).CanInstall && !Evaluate(o).CanInstall, "missing target");
            var other = Device(2); other.CompatibleIds = new[] { Hardware(1) };
            Check(!Evaluate(o, other).CanInstall, "compatible-only ID");
            var mixed = Evaluate(o, d, other);
            Check(mixed.Matches.Count == 2 && !mixed.CanInstall, "exact plus compatible ambiguity");
            d.CompatibleIds = d.HardwareIds;
            Check(Evaluate(o, d).Matches.Count == 1 && Evaluate(o, d).CanInstall, "same input counted once");
            var twin = Device(); twin.InstanceId = Hardware(1) + @"\PORT_B";
            var pair = Evaluate(o, d, twin);
            Check(pair.CanInstall && pair.Matches.Count == 2, "two distinct devices with exact hardware match");
            twin.Version = "2.0.0.0";
            Check(!Evaluate(o, d, twin).CanInstall, "avoid a downgrade on either matched device");
            foreach (int? code in new int?[] { 22, 14, null })
            {
                d = Device(); d.ProblemCode = code;
                Check(!Evaluate(o, d).CanInstall && !String.IsNullOrWhiteSpace(DriverPolicy.Label(d)),
                    "disabled, reboot pending or unknown device state");
            }
            d = Device(); d.InstanceId = " ";
            Check(!Evaluate(o, d).CanInstall, "missing device instance ID");
            foreach (string marker in new[] { "UEFI", "BiOS", "Firmware", "固件", "韌體", "MicroCode", "System F/W" })
            {
                var fw = Offer(); fw.Title = "Example " + marker + " - 1.10.0.0";
                Check(!Evaluate(fw, Device()).CanInstall, "firmware title");
            }
            foreach (Action<DeviceDriver> change in new Action<DeviceDriver>[] {
                x => x.Name = "系统固件", x => x.ClassName = "Firmware", x => x.InstanceId = @"UEFI\RESOURCE" })
            {
                d = Device(); change(d);
                Check(!Evaluate(Offer(), d).CanInstall, "firmware device metadata");
            }
            o = Offer(); o.Interactive = true;
            Check(!Evaluate(o, Device()).CanInstall, "interactive offer");
            o = Offer(); o.EulaAccepted = false;
            Check(!Evaluate(o, Device()).CanInstall, "unreadable pending license");
            o.EulaText = "Mock terms"; o.Optional = true;
            var optional = Evaluate(o, Device());
            Check(optional.CanInstall && optional.Info.Contains("可选"), "reviewable optional offer");
        }

        static void Conflicts()
        {
            Check(DriverPolicy.Conflict(new DriverChoice[0]) != "", "empty selection");
            Check(DriverPolicy.Conflict(new[] { Choice(), Choice(2) }) == "", "different device and update");
            var a = Choice(); var b = Choice(2); b.Offer.Id = a.Offer.Id.ToUpperInvariant();
            Check(DriverPolicy.Conflict(new[] { a, b }) != "", "duplicate update identity");
            var second = Offer(2); second.HardwareId = Hardware(1); second.Version = "2.0.0.0";
            var same = Device(); same.InstanceId = same.InstanceId.ToLowerInvariant();
            b = Evaluate(second, same);
            Check(a.CanInstall && b.CanInstall && DriverPolicy.Conflict(new[] { a, b }) != "",
                "different packages target same device");
            var incompatible = Evaluate(Offer(2), Device());
            Check(DriverPolicy.Conflict(new[] { a, incompatible }) != "", "blocked selection");
        }

        static void Revalidation()
        {
            var approved = new[] { Choice() };
            var snapshot = new InventoryResult { Devices = { Device() } };
            Rejected(() => DriverPolicy.Verify(approved, snapshot, new[] { Offer() }, false), "incomplete search");
            var partial = new InventoryResult { Devices = { Device() }, Warnings = { "WMI partial" } };
            Rejected(() => DriverPolicy.Verify(approved, partial, new[] { Offer() }, true), "incomplete local inventory");
            Rejected(() => DriverPolicy.Verify(approved, snapshot, new DriverOffer[0], true), "disappeared offer");
            Rejected(() => DriverPolicy.Verify(approved, snapshot, new[] { Offer(), Offer() }, true), "duplicate current offer");
            Rejected(() => DriverPolicy.Verify(approved, new InventoryResult(), new[] { Offer() }, true), "removed device");
            foreach (Action<DriverOffer> mutate in new Action<DriverOffer>[] {
                x => x.Revision++, x => x.Id = Offer(2).Id, x => x.Title = "Other - 1.10.0.0",
                x => x.Version = "3.0.0.0", x => x.Provider = "Changed", x => x.Manufacturer = "Changed",
                x => x.Model = "Changed", x => x.ClassName = "Audio", x => x.HardwareId = Hardware(2),
                x => x.Date = Newer.AddDays(1), x => x.Optional = true, x => x.Interactive = true,
                x => { x.EulaAccepted = false; x.EulaText = "New terms"; } })
            {
                var changed = Offer(); mutate(changed);
                Rejected(() => DriverPolicy.Verify(approved, snapshot, new[] { changed }, true), "offer changed");
            }
            foreach (Action<DeviceDriver> mutate in new Action<DeviceDriver>[] {
                x => x.InstanceId += "_NEW", x => x.Version = "1.9.0.1", x => x.Date = Old.AddDays(1),
                x => x.Vendor = "Changed", x => x.ProblemCode = 43, x => x.Inf = "changed.inf" })
            {
                var changed = Device(); mutate(changed);
                var now = new InventoryResult { Devices = { changed } };
                Rejected(() => DriverPolicy.Verify(approved, now, new[] { Offer() }, true), "device changed");
            }
            var expanded = Device(); expanded.InstanceId += "_ANOTHER";
            var larger = new InventoryResult { Devices = { Device(), expanded } };
            Rejected(() => DriverPolicy.Verify(approved, larger, new[] { Offer() }, true), "additional matched device");
            var pending = Offer(); pending.EulaAccepted = false; pending.EulaText = "Terms A";
            var reviewed = new[] { Evaluate(pending, Device()) };
            var replacement = Offer(); replacement.EulaAccepted = false; replacement.EulaText = "Terms A ";
            Rejected(() => DriverPolicy.Verify(reviewed, snapshot, new[] { replacement }, true), "exact terms changed");
            var fresh = new[] { Offer(2), Offer(3), Offer(1) };
            var devices = new InventoryResult { Devices = { Device(2), Device(), Device(3) } };
            var ok = DriverPolicy.Verify(new[] { approved[0], Choice(2) }, devices, fresh, true);
            Check(ok.Count == 2 && ok[0].Offer.Native == fresh[2].Native && ok[1].Offer.Native == fresh[0].Native &&
                ok[0].Offer.Native != approved[0].Offer.Native, "newly verified objects only, keep approved order");
        }

        sealed class MockInstall
        {
            internal readonly List<object> Calls = new List<object>();
            internal readonly List<bool> Consent = new List<bool>();
            internal readonly List<string> Progress = new List<string>();
            internal Func<int, DriverInstallResult> Respond = delegate { return Result(true); };
            DriverInstallResult Simulate(object item, bool license, Action<string> progress)
            {
                Calls.Add(item); Consent.Add(license); progress("模拟");
                return Respond(Calls.Count);
            }
            internal DriverBatch Run(DriverChoice[] tasks, bool consent = false,
                CancellationToken token = default(CancellationToken))
            {
                return DriverBatch.Run(tasks, consent, token, Progress.Add, Simulate);
            }
        }

        static DriverInstallResult Result(bool ok, bool reboot = false)
        {
            return new DriverInstallResult { Success = ok, RebootRequired = reboot, Message = "模拟结果" };
        }

        static void Batch()
        {
            var test = new MockInstall();
            var pending = Offer(2); pending.EulaAccepted = false; pending.EulaText = "Terms";
            var tasks = new[] { Choice(), Evaluate(pending, Device(2)), Choice(3) };
            Rejected(() => test.Run(tasks), "pending terms block whole batch");
            Rejected(() => test.Run(new[] { tasks[0], tasks[0] }, true), "conflicting batch");
            Check(test.Calls.Count == 0, "no action before validating entire batch");
            var batch = test.Run(tasks, true);
            Check(batch.Done == 3 && batch.Attempted == 3 && !batch.Failed && !batch.Stopped && !batch.NeedsRestart &&
                test.Calls.SequenceEqual(tasks.Select(t => t.Offer.Native)), "batch order and completion");
            Check(test.Consent.SequenceEqual(new[] { false, true, false }), "license consent scoped to pending offer");
            Check(test.Progress.Count == 3 && test.Progress[2].Contains("3/3"), "progress numbering");
            test = new MockInstall();
            batch = test.Run(tasks, true, new CancellationToken(true));
            Check(batch.Stopped && batch.Attempted == 0 && batch.Done == 0 && test.Calls.Count == 0, "cancelled before first action");
            test.Respond = delegate {return new DriverInstallResult{Stopped=true,Message="cancelled after download"};};
            batch = test.Run(tasks,true);
            Check(batch.Stopped && !batch.Failed && batch.Done==0 && test.Calls.Count==1,"cancelled after download");
            test = new MockInstall();
            using (var cancellation = new CancellationTokenSource())
            {
                test.Respond = delegate { cancellation.Cancel(); return Result(true); };
                batch = test.Run(tasks, true, cancellation.Token);
                Check(batch.Stopped && batch.Done == 1 && test.Calls.Count == 1 && !batch.Failed,
                    "cancellation during first item stops next item");
            }
            foreach (bool success in new[] { false, true })
            {
                test = new MockInstall { Respond = n => Result(success, true) };
                batch = test.Run(tasks, true);
                Check(batch.NeedsRestart && test.Calls.Count == 1 && batch.Failed == !success &&
                    batch.Done == (success ? 1 : 0), "stop after reboot request with or without success");
            }
            test = new MockInstall { Respond = n => Result(n == 1) };
            batch = test.Run(tasks, true);
            Check(batch.Failed && batch.Done == 1 && batch.Attempted == 2 && test.Calls.Count == 2 && !batch.NeedsRestart,
                "first failure ends batch");
            test = new MockInstall { Respond = delegate { throw new InvalidOperationException("mock error"); } };
            batch = test.Run(tasks, true);
            Check(batch.Failed && batch.Done == 0 && test.Calls.Count == 1 &&
                batch.Messages.Any(m => m.Contains("mock error")), "installer exception logged without retry");
            test = new MockInstall();
            tasks[0].Offer.Native = null;
            batch = test.Run(tasks, true);
            Check(batch.Failed && batch.Done == 0 && batch.Attempted == 0 && test.Calls.Count == 0, "missing update object");
        }

        public static void Main()
        {
            Comparison();
            Matching();
            Conflicts();
            Revalidation();
            Batch();
            Console.WriteLine("DriverPolicy passed {0} synthetic checks without system queries or installation.", checks);
        }
    }
}
