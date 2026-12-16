using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading;
using D = QingJian.DriverSearch;

namespace QingJian
{
    // Only managed stand-ins are used. Never activate a Windows Update session.
    internal static class DriverSearchTests
    {
        static int checks;
        static void Check(bool ok, string note)
        {
            if (!ok) throw new Exception("DriverSearchTests: " + note);
            checks++;
        }

        static void Throws<T>(Action action, string label) where T : Exception
        {
            try { action(); }
            catch (T) { checks++; return; }
            throw new Exception("Expected failure: " + label);
        }

        sealed class Update : D.IUpdate, D.IDriver, D.IDriver3, D.IBehavior, D.IIdentity
        {
            public int Type { get; set; }
            public bool IsHidden { get; set; }
            public bool IsInstalled { get; set; }
            public bool IsBeta { get; set; }
            public bool CanRequireSource { get; set; }
            public bool CanRequestUserInput { get; set; }
            public string Title { get; set; }
            public int DeploymentAction { get; set; }
            public bool EulaAccepted { get; set; }
            public string EulaText { get; set; }
            public D.IIdentity Identity { get { return this; } }
            public D.IBehavior InstallationBehavior { get { return this; } }
            public bool BrowseOnly { get; set; }
            public int RevisionNumber { get; set; }
            public string UpdateID { get; set; }
            public decimal MaxDownloadSize { get; set; }
            public string DriverClass { get { return "Display"; } }
            public string DriverHardwareID { get { return @"EXAMPLE\FAKE_DEVICE"; } }
            public string DriverManufacturer { get { return "Sample manufacturer"; } }
            public string DriverModel { get { return "Sample model"; } }
            public string DriverProvider { get { return "Sample vendor"; } }
            public DateTime DriverVerDate { get { return new DateTime(2025, 2, 3); } }
            public Update()
            {
                Type = 2;
                DeploymentAction = 1;
                Title = "Example - Display - 1.2.3.4";
                EulaAccepted = true;
                RevisionNumber = 42;
                UpdateID = Guid.NewGuid().ToString("D");
                MaxDownloadSize = 5000000000m;
            }
        }

        sealed class Fake : D.ISession, D.ISearcher, D.IJob, D.IResult, D.IUpdates, D.IWarnings, D.IWarning
        {
            public List<Update> Items = new List<Update>();
            public string ClientApplicationID { get; set; }
            public D.ISearcher CreateUpdateSearcher() { return this; }
            public bool CanAutomaticallyUpgradeService { get; set; }
            public bool IncludePotentiallySupersededUpdates { get; set; }
            public int ServerSelection { get; set; }
            public bool Online { get; set; }
            public int Begins, Ends, Warn, BeginError;
            public bool RejectOptional, Aborted, Pending, NoJob, MissingList;
            public CancellationTokenSource Interrupt;
            public ManualResetEventSlim Cleaned = new ManualResetEventSlim();
            public bool IsCompleted { get { return !Pending; } }
            public void RequestAbort() { Aborted = true; }
            public void CleanUp() { Cleaned.Set(); }
            public int ResultCode { get; set; }
            public D.IUpdates Updates { get { return MissingList ? null : this; } }
            public D.IWarnings Warnings { get { return this; } }
            int D.IUpdates.Count { get { return Items.Count; } }
            int D.IWarnings.Count { get { return Warn == 0 ? 0 : 1; } }
            D.IUpdate D.IUpdates.this[int index] { get { return Items[index]; } }
            D.IWarning D.IWarnings.this[int index] { get { return this; } }
            int D.IWarning.HResult { get { return Warn; } }
            public Fake()
            {
                ResultCode = 2;
                ServerSelection = 2;
                CanAutomaticallyUpgradeService = IncludePotentiallySupersededUpdates = true;
            }
            public D.IJob BeginSearch(string criteria, object callback, object state)
            {
                Begins++;
                Check(ServerSelection == 0 && !CanAutomaticallyUpgradeService &&
                    !IncludePotentiallySupersededUpdates && Online, "session-only query settings");
                Check(criteria == (Begins == 1 ? D.Criteria : D.Standard), "query syntax");
                Check(callback is IDriverSearchCompleted, "callback");
                if (RejectOptional && Begins == 1) throw new COMException("synthetic", unchecked((int)0x80240032));
                if (BeginError != 0) throw new COMException("synthetic", BeginError);
                if (NoJob) return null;
                if (Interrupt != null) Interrupt.Cancel();
                return this;
            }
            public D.IResult EndSearch(D.IJob job)
            {
                Check(Object.ReferenceEquals(job, this) && IsCompleted && Ends == 0, "end once after completion");
                Ends++;
                return this;
            }
            public DriverSearchResult Run()
            {
                return D.Run(delegate { return this; }, Interrupt == null ? CancellationToken.None : Interrupt.Token,
                    Pending ? 50 : 5000);
            }
        }

        static void ValidateCallback()
        {
            var callback = new DriverSearchCompleted();
            IntPtr original = Marshal.GetIUnknownForObject(callback);
            IntPtr face = IntPtr.Zero;
            try
            {
                Guid iid = new Guid("88aee058-d4b0-4725-a2f1-814a67ae964c");
                Check(Marshal.QueryInterface(original, ref iid, out face) == 0 && face != IntPtr.Zero,
                    "real COM callback interface");
            }
            finally
            {
                if (face != IntPtr.Zero) Marshal.Release(face);
                Marshal.Release(original);
            }
        }

        public static void Main()
        {
            ValidateCallback();
            string[] conditions = D.Criteria.Split(new[] { " OR " }, StringSplitOptions.None);
            Check(conditions.Length == 2 && conditions[1].Contains("OptionalInstallation"), "optional drivers included");
            foreach (string part in conditions)
                Check(part.Contains("Type='Driver'") && part.Contains("IsInstalled=0") &&
                    part.Contains("IsHidden=0"), "each clause filters drivers");
            var good = new Fake();
            var standard = new Update();
            good.Items.AddRange(new[] { standard, standard, new Update { Type = 1 },
                new Update { IsHidden = true }, new Update { IsInstalled = true }, new Update { IsBeta = true },
                new Update { DeploymentAction = 2 }, new Update { DeploymentAction = 3 },
                new Update { DeploymentAction = 4 }, new Update { BrowseOnly = true },
                new Update { CanRequireSource = true }, new Update { CanRequestUserInput = true },
                new Update { EulaAccepted = false, EulaText = "  example\r\n" },
                new Update { EulaAccepted = false, EulaText = "" } });
            var result = good.Run();
            Check(good.Cleaned.IsSet && good.Ends == 1 && !good.Aborted, "successful cleanup");
            Check(result.Complete && result.Warnings.Count == 0 && result.Offers.Count == 7, "filter and deduplicate");
            var first = result.Offers[0];
            Check(first.Id == standard.UpdateID && first.Revision == 42 && first.Native == standard, "identity");
            Check(first.Provider == standard.DriverProvider && first.HardwareId == standard.DriverHardwareID &&
                first.Date == standard.DriverVerDate && first.Bytes == 5000000000L && first.Version == "",
                "driver metadata");
            Check(first.Optional == false && result.Offers[1].Optional == true && result.Offers[2].Optional == true,
                "optional action or BrowseOnly");
            Check(result.Offers[3].Interactive && result.Offers[4].Interactive && result.Offers[6].Interactive,
                "source, prompt and missing terms");
            Check(!result.Offers[5].EulaAccepted && result.Offers[5].EulaText == "  example\r\n", "unmodified terms");
            result.Dispose();
            result.Dispose();
            Check(first.Native == null && first.Title == standard.Title, "native reference cleared");
            using (var empty = new Fake().Run()) Check(empty.Complete && empty.Offers.Count == 0, "complete zero");
            using (var partial = new Fake { ResultCode = 3 }.Run())
                Check(!partial.Complete && partial.Warnings.Count > 0, "partial zero");
            using (var offline = new Fake { Warn = unchecked((int)0x8024001F) }.Run())
                Check(!offline.Complete && offline.Warnings[0].Contains("离线"), "offline warning");
            var old = new Fake { RejectOptional = true };
            using (var fallback = old.Run())
                Check(!fallback.Complete && old.Begins == 2 && fallback.Warnings.Count > 0, "legacy query");
            var malformed = new Fake();
            malformed.Items.AddRange(new[] { new Update { UpdateID = "invalid" }, new Update { RevisionNumber = 0 },
                new Update { MaxDownloadSize = -1 }, new Update() });
            using (var filtered = malformed.Run())
                Check(!filtered.Complete && filtered.Offers.Count == 1, "bad records");
            Throws<InvalidOperationException>(delegate { new Fake { ResultCode = 4 }.Run(); }, "failed");
            Throws<InvalidOperationException>(delegate { D.Run(delegate { return null; }, CancellationToken.None, 100); },
                "missing session");
            Throws<InvalidOperationException>(delegate { new Fake { NoJob = true }.Run(); }, "missing job");
            Throws<InvalidOperationException>(delegate { new Fake { MissingList = true }.Run(); }, "missing results");
            Throws<OperationCanceledException>(delegate { new Fake { ResultCode = 5 }.Run(); }, "aborted");
            Throws<InvalidOperationException>(delegate { new Fake { BeginError = unchecked((int)0x8024001F) }.Run(); },
                "unavailable network");
            Throws<TimeoutException>(delegate { new Fake { BeginError = unchecked((int)0x80240021) }.Run(); },
                "Windows Update timeout");
            Throws<OperationCanceledException>(delegate
            {
                D.Run(delegate { throw new Exception("should not activate"); }, new CancellationToken(true), 5000);
            }, "pre-cancelled");
            var stopped = new Fake { Pending = true, Interrupt = new CancellationTokenSource() };
            Throws<OperationCanceledException>(delegate { stopped.Run(); }, "cancel during wait");
            Check(stopped.Cleaned.Wait(2000) && stopped.Aborted && stopped.Ends == 0, "aborted cleanup");
            var timeout = new Fake { Pending = true };
            Throws<TimeoutException>(delegate { timeout.Run(); }, "search limit");
            Check(timeout.Cleaned.Wait(2000) && timeout.Aborted, "timeout cleanup");
            Console.WriteLine("DriverSearchTests passed. {0} checks. Synthetic data, no WUA activation.", checks);
        }
    }
}
