using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading;

namespace QingJian
{
    // All objects, status changes, and failures are simulated in memory. This suite
    // never creates WUA objects and never invokes the production COM factory.
    internal static class DriverInstallerTests
    {
        static int checks;
        static void Check(bool condition, string description)
        {
            if (!condition) throw new Exception("DriverInstallerTests failed: " + description);
            checks++;
        }

        internal sealed class Update
        {
            public int Type = 2, DeploymentAction = 1;
            public bool IsInstalled = false, IsHidden = false, IsBeta = false, IsDownloaded = false;
            public bool CanRequireSource = false, CanRequestUserInput = false;
            public Update InstallationBehavior { get { return this; } }
            public bool EulaAccepted = true, ConsentFails = false;
            public string EulaText = "Mock license terms";
            public int Acceptances;
            public void AcceptEula()
            {
                Acceptances++;
                EulaAccepted = !ConsentFails;
            }
        }

        internal sealed class Single
        {
            public object Item;
            public int Count = 0;
            public Action OnAdd = delegate { };
            public int Add(object update)
            {
                Item = update;
                OnAdd();
                return Count++;
            }
        }

        internal class State
        {
            public int ResultCode = 2;
            public object HResult = 0;
            public bool RebootRequired = false;
        }

        internal sealed class Outcome : State
        {
            public State Detail = new State();
            public int Index = -1;
            public bool Missing = false;
            public State GetUpdateResult(int index)
            {
                Index = index;
                if (Missing) throw new COMException("no result", unchecked((int)0x80240007));
                return Detail;
            }
        }

        internal sealed class Job
        {
            public bool IsBusy = false, RebootRequiredBeforeInstallation = false;
            public bool IsForced = true, AllowSourcePrompts = true, ForceQuiet = false;
            public Single Updates { get; set; }
            public int Downloads, Installs;
            public Action OnRun = delegate { };
            public Outcome Result = new Outcome();
            public Outcome Download() { Downloads++; OnRun(); return Result; }
            public Outcome Install() { Installs++; OnRun(); return Result; }
        }

        internal sealed class Fixture
        {
            public Update Candidate = new Update();
            public Single Selection = new Single();
            public Job Download = new Job(), Installation = new Job();
            public string ClientApplicationID { get; set; }
            public int Created, Downloaders;
            public List<string> Notifications = new List<string>();
            public Fixture()
            {
                Download.OnRun = delegate { Candidate.IsDownloaded = true; };
            }
            public Job CreateUpdateInstaller() { return Installation; }
            public Job CreateUpdateDownloader() { Downloaders++; return Download; }
            object Create(string id)
            {
                Created++;
                switch (id)
                {
                    case "Microsoft.Update.Session": return this;
                    case "Microsoft.Update.UpdateColl": return Selection;
                    default: throw new Exception("unexpected factory request");
                }
            }
            public DriverInstallResult Run(bool consent = false, CancellationToken token = default(CancellationToken))
            {
                return DriverInstaller.Run(Candidate, consent, Notifications.Add, Create, token);
            }
            public void Blocked(string test, bool consent = false, bool reboot = false)
            {
                DriverInstallResult result = Run(consent);
                Check(!result.Success && result.RebootRequired == reboot && !String.IsNullOrEmpty(result.Message)
                    && Candidate.Acceptances == 0 && Download.Downloads == 0 && Installation.Installs == 0, test);
            }
        }

        static void Preflight()
        {
            var f = new Fixture();
            var cancelled=f.Run(true,new CancellationToken(true));
            Check(cancelled.Stopped && !cancelled.Success && f.Created==0,"cancel before starting");
            using (var cancel = new CancellationTokenSource())
            {
                f.Candidate.EulaAccepted=false;
                f.Selection.OnAdd=cancel.Cancel;
                cancelled=f.Run(true,cancel.Token);
                Check(cancelled.Stopped && f.Candidate.Acceptances==0 && f.Download.Downloads==0 && f.Installation.Installs==0,
                    "cancel before license");
            }
            f = new Fixture();
            using (var cancel = new CancellationTokenSource())
            {
                f.Download.OnRun+=cancel.Cancel;
                cancelled=f.Run(true,cancel.Token);
                Check(cancelled.Stopped && !cancelled.Success && f.Candidate.IsDownloaded && f.Installation.Installs==0,
                    "cancel during download must not begin installation");
            }
            f = new Fixture();
            f.Candidate.Type = 1;
            f.Blocked("not a driver");
            Check(f.Created == 0, "reject before creating a session");
            f = new Fixture(); f.Candidate.IsHidden = true; f.Blocked("hidden");
            f = new Fixture(); f.Candidate.IsInstalled = true; f.Blocked("installed");
            f = new Fixture(); f.Candidate.IsBeta = true; f.Blocked("beta");
            f = new Fixture(); f.Candidate.CanRequireSource = true; f.Blocked("source prompt");
            f = new Fixture(); f.Candidate.CanRequestUserInput = true; f.Blocked("interaction");
            foreach (int action in new[] { 0, 2, 3, 5, -1 })
            {
                f = new Fixture(); f.Candidate.DeploymentAction = action; f.Blocked("unsupported action");
            }
            f = new Fixture(); f.Candidate.EulaAccepted = false;
            f.Blocked("consent declined");
            Check(f.Created == 0, "no session before consent");
            f.Candidate.EulaText = "   "; f.Blocked("missing terms", true);
            f.Candidate.EulaText = "A";
            f.Selection.OnAdd = delegate { f.Candidate.EulaText = "B"; };
            f.Blocked("terms changed after confirmation", true);
            f = new Fixture(); f.Candidate.EulaAccepted = false; f.Installation.IsBusy = true;
            f.Blocked("installer busy before consent", true);
            f.Installation.IsBusy = false; f.Installation.RebootRequiredBeforeInstallation = true;
            f.Blocked("pending restart before consent", true, true);
            f = new Fixture(); f.Selection.Count = 1; f.Blocked("nonempty selection");
            f = new Fixture(); f.Candidate.EulaAccepted = false; f.Candidate.ConsentFails = true;
            Check(!f.Run(true).Success && f.Candidate.Acceptances == 1 && f.Download.Downloads == 0
                && f.Installation.Installs == 0, "terms were not accepted");
        }

        static void SingleUpdate()
        {
            var f = new Fixture();
            f.Candidate.EulaAccepted = false;
            DriverInstallResult r = f.Run(true);
            Check(r.Success && !r.RebootRequired && f.Candidate.Acceptances == 1, "confirmed license");
            Check(f.Selection.Count == 1 && f.Selection.Item == f.Candidate &&
                f.Installation.Updates == f.Selection && f.Download.Updates == f.Selection, "exactly one original object");
            Check(!f.Download.IsForced && !f.Installation.IsForced &&
                !f.Installation.AllowSourcePrompts && f.Installation.ForceQuiet, "no forced updates or prompts");
            Check(f.Created == 2 && f.Download.Downloads == 1 && f.Installation.Installs == 1 &&
                f.Download.Installs == 0 && f.Installation.Downloads == 0, "no extra actions");
            Check(f.Download.Result.Index == 0 && f.Installation.Result.Index == 0, "per-item results checked");
            Check(f.Notifications.Count >= 2 && f.Notifications[0].Contains("下载") &&
                f.Notifications[f.Notifications.Count - 1].Contains("安装"), "progress");
            f = new Fixture(); f.Candidate.DeploymentAction = 4; f.Candidate.IsDownloaded = true;
            Check(f.Run().Success && f.Downloaders == 0 && f.Candidate.Acceptances == 0 &&
                f.Installation.Installs == 1, "cached optional update, existing consent");
            f = new Fixture(); f.Download.Result.Detail.HResult = 0x00240008;
            f.Installation.Result.Detail.HResult = 0x00240006;
            Check(f.Run(true).Success && f.Candidate.Acceptances == 0, "valid cached and installed status");
        }

        static void DownloadFailures()
        {
            var f = new Fixture();
            f.Download.OnRun = delegate { };
            Check(!f.Run().Success && f.Installation.Installs == 0, "cache not populated");
            f = new Fixture(); f.Download.Result.Detail.HResult = 0x80240034u;
            f.Download.Result.Detail.ResultCode = 4; f.Download.Result.HResult = 0x80240022u;
            f.Download.Result.ResultCode = 4;
            DriverInstallResult r = f.Run();
            Check(!r.Success && f.Installation.Installs == 0 && r.Message.Contains("0x80240034") &&
                r.Message.Contains("0x80240022"), "separate download and overall HRESULT");
            f = new Fixture(); f.Download.Result.ResultCode = 3;
            Check(!f.Run().Success && f.Installation.Installs == 0, "partial overall download");
            f = new Fixture(); f.Download.Result.Missing = true;
            Check(!f.Run().Success && f.Installation.Installs == 0, "missing item result");
            f = new Fixture(); f.Download.OnRun = delegate { throw new COMException("offline", unchecked((int)0x8024001F)); };
            r = f.Run();
            Check(!r.Success && r.Message.Contains("0x8024001F") && f.Installation.Installs == 0, "download error");
            f = new Fixture(); f.Download.Result.Detail.HResult = 0x00240005;
            r = f.Run();
            Check(!r.Success && r.RebootRequired && f.Installation.Installs == 0, "reboot after download");
            foreach (Action<Fixture> change in new Action<Fixture>[] {
                x => x.Candidate.IsHidden = true, x => x.Candidate.EulaAccepted = false,
                x => x.Candidate.IsInstalled = true, x => x.Candidate.CanRequestUserInput = true,
                x => x.Installation.IsBusy = true, x => x.Selection.Count++ })
            {
                f = new Fixture();
                f.Download.OnRun = delegate { f.Candidate.IsDownloaded = true; change(f); };
                Check(!f.Run().Success && f.Installation.Installs == 0, "post-download revalidation");
            }
            f = new Fixture();
            f.Download.OnRun = delegate { f.Candidate.IsDownloaded = true; f.Installation.RebootRequiredBeforeInstallation = true; };
            r = f.Run();
            Check(!r.Success && r.RebootRequired && f.Installation.Installs == 0, "reboot before install");
        }

        static void InstallOutcomes()
        {
            foreach (int code in new[] { 0, 1, 3, 4, 5, 99 })
            {
                var f = new Fixture(); f.Installation.Result.Detail.ResultCode = code;
                Check(!f.Run().Success && f.Installation.Installs == 1, "only a complete operation succeeds");
            }
            foreach (uint hr in new uint[] { 0x00240003, 0x00242015, 0x80240017, 0x80070005 })
            {
                var f = new Fixture(); f.Installation.Result.Detail.HResult = hr;
                DriverInstallResult r = f.Run();
                Check(!r.Success && r.Message.Contains("0x" + hr.ToString("X8")), "installation status and HRESULT");
            }
            foreach (Action<Outcome> change in new Action<Outcome>[] {
                x => x.RebootRequired = true, x => x.Detail.RebootRequired = true,
                x => x.Detail.HResult = 0x00240005, x => x.HResult = 0x00240005 })
            {
                var f = new Fixture(); change(f.Installation.Result);
                DriverInstallResult r = f.Run();
                Check(r.Success && r.RebootRequired && r.Message.Contains("手动重启"), "restart reported to caller");
            }
            var fail = new Fixture();
            fail.Installation.Result.Detail.RebootRequired = true;
            fail.Installation.Result.Detail.ResultCode = 4;
            DriverInstallResult failed = fail.Run();
            Check(!failed.Success && failed.RebootRequired, "restart with failed item");
            fail = new Fixture(); fail.Installation.Result.RebootRequired = true; fail.Installation.Result.Missing = true;
            failed = fail.Run();
            Check(!failed.Success && failed.RebootRequired, "restart preserved on missing result");
            fail = new Fixture();
            fail.Installation.OnRun = delegate {
                fail.Installation.RebootRequiredBeforeInstallation = true;
                throw new COMException("changed", unchecked((int)0x80240016));
            };
            failed = fail.Run();
            Check(!failed.Success && failed.RebootRequired && failed.Message.Contains("0x80240016") &&
                fail.Installation.Installs == 1, "installation race, no retry");
        }

        public static void Main()
        {
            Preflight();
            SingleUpdate();
            DownloadFailures();
            InstallOutcomes();
            Console.WriteLine("DriverInstaller: {0} checks passed on in-memory test doubles only.", checks);
        }
    }
}
