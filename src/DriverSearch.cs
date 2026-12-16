using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Threading;

namespace QingJian
{
    internal sealed class DriverOffer
    {
        public string Id { get; internal set; }
        public int Revision { get; internal set; }
        public string Title { get; internal set; }
        public string Provider { get; internal set; }
        public string Manufacturer { get; internal set; }
        public string Model { get; internal set; }
        public string ClassName { get; internal set; }
        public string HardwareId { get; internal set; }
        public string EulaText { get; internal set; }
        public string Version { get; internal set; }
        public DateTime? Date { get; internal set; }
        public long Bytes { get; internal set; }
        public bool EulaAccepted { get; internal set; }
        public bool Interactive { get; internal set; }
        public bool? Optional { get; internal set; }
        public object Native { get; internal set; }
    }

    internal sealed class DriverSearchResult : IDisposable
    {
        public List<DriverOffer> Offers = new List<DriverOffer>();
        public List<string> Warnings = new List<string>();
        public bool Complete;

        public void Dispose()
        {
            foreach (DriverOffer offer in Offers)
            {
                object native = offer.Native;
                offer.Native = null;
                DriverSearch.Release(native);
            }
        }
    }

    // The callback never touches the job, blocks or calls CleanUp. WUA owns the
    // callback until completion. The worker checks ISearchJob.IsCompleted.
    [ComVisible(true), Guid("88AEE058-D4B0-4725-A2F1-814A67AE964C"),
        InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IDriverSearchCompleted
    {
        [PreserveSig] int Invoke(IntPtr job, IntPtr args);
    }
    [ComVisible(true), ClassInterface(ClassInterfaceType.None),
        ComDefaultInterface(typeof(IDriverSearchCompleted))]
    public sealed class DriverSearchCompleted : IDriverSearchCompleted
    {
        public int Invoke(IntPtr job, IntPtr args) { return 0; }
    }

    internal static class DriverSearch
    {
        // WUA implicitly adds DeploymentAction='Installation' to groups without one.
        // Repeat the driver-only criteria on both sides of the top-level OR.
        const string Filter = "Type='Driver' AND IsInstalled=0 AND IsHidden=0";
        internal const string Standard = Filter + " AND DeploymentAction='Installation'";
        internal const string Criteria = "(" + Standard + ") OR (" + Filter +
            " AND DeploymentAction='OptionalInstallation')";
        const int InvalidCriteria = unchecked((int)0x80240032);
        const int TimeoutMs = 180000;

        // Use a separate session per explicit search. No service registration,
        // system-wide preference changes, EULA acceptance or package retrieval.
        public static DriverSearchResult Search(CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            return Run(delegate
            {
                Type type = Type.GetTypeFromProgID("Microsoft.Update.Session", true);
                return (ISession)Activator.CreateInstance(type);
            }, token, TimeoutMs);
        }

        internal static DriverSearchResult Run(Func<ISession> create, CancellationToken token, int timeoutMs)
        {
            ISession session = null;
            ISearcher searcher = null;
            IJob job = null;
            IResult response = null;
            var output = new DriverSearchResult();
            Stopwatch elapsed = Stopwatch.StartNew();
            bool returning = false;
            try
            {
                Check(token, elapsed, timeoutMs);
                session = create();
                if (session == null) throw new InvalidOperationException("无法创建 Windows 更新会话。");
                session.ClientApplicationID = "QingJian.DriverSearch";
                searcher = session.CreateUpdateSearcher();
                if (searcher == null) throw new InvalidOperationException("无法启动 Windows 更新查询。");
                searcher.ServerSelection = 0; // ssDefault, including managed sources.
                searcher.CanAutomaticallyUpgradeService = false;
                searcher.IncludePotentiallySupersededUpdates = false;
                searcher.Online = true;
                if (!searcher.Online || searcher.ServerSelection != 0 || searcher.CanAutomaticallyUpgradeService)
                    throw new InvalidOperationException("无法使用系统默认更新源进行只读在线检查。");
                for (int attempt = 0; attempt < 2; attempt++)
                {
                    Check(token, elapsed, timeoutMs);
                    try
                    {
                        job = searcher.BeginSearch(attempt == 0 ? Criteria : Standard, new DriverSearchCompleted(), 0);
                        if (job == null) throw new InvalidOperationException("Windows 更新未返回检查任务。");
                        while (!job.IsCompleted)
                        {
                            Check(token, elapsed, timeoutMs);
                            token.WaitHandle.WaitOne(Math.Min(150, Math.Max(1, timeoutMs - (int)elapsed.ElapsedMilliseconds)));
                        }
                        Check(token, elapsed, timeoutMs);
                        IJob finished = job;
                        job = null;
                        try { response = searcher.EndSearch(finished); }
                        finally { Clean(finished); }
                        break;
                    }
                    catch (COMException ex)
                    {
                        if (ex.ErrorCode != InvalidCriteria || attempt != 0 || job != null) throw;
                        output.Warnings.Add("当前更新服务不支持可选驱动查询，仅完成常规驱动检查。");
                    }
                }
                Check(token, elapsed, timeoutMs);
                if (response == null) throw new InvalidOperationException("Windows 更新未返回驱动检查结果。");
                Parse(response, output, token, elapsed, timeoutMs);
                Check(token, elapsed, timeoutMs);
                returning = true;
                return output;
            }
            catch (COMException ex)
            {
                token.ThrowIfCancellationRequested();
                uint code = unchecked((uint)ex.ErrorCode);
                if (code == 0x8024000B || code == 0x800704C7)
                    throw new OperationCanceledException("Windows 更新已取消驱动检查。", ex, token);
                if (code == 0x80240021 || code == 0x80072EE2 || code == 0x8024401C)
                    throw new TimeoutException(ErrorText(ex.ErrorCode), ex);
                throw new InvalidOperationException(ErrorText(ex.ErrorCode), ex);
            }
            catch (UnauthorizedAccessException ex)
            {
                throw new InvalidOperationException("当前账户无权检查 Windows 驱动更新。", ex);
            }
            catch (InvalidCastException ex)
            {
                throw new InvalidOperationException("无法读取当前 Windows 更新服务的驱动接口。", ex);
            }
            finally
            {
                if (!returning) output.Dispose();
                Release(response);
                if (job != null)
                {
                    // RequestAbort is cooperative. CleanUp can block until WUA completes,
                    // so transfer the pending job and its owners to another MTA worker.
                    ThreadPool.QueueUserWorkItem(delegate
                    {
                        try { job.RequestAbort(); } catch (Exception) { }
                        Clean(job);
                        Release(searcher);
                        Release(session);
                    });
                }
                else
                {
                    Release(searcher);
                    Release(session);
                }
            }
        }

        static void Check(CancellationToken token, Stopwatch elapsed, int timeoutMs)
        {
            token.ThrowIfCancellationRequested();
            if (elapsed.ElapsedMilliseconds >= timeoutMs)
                throw new TimeoutException("驱动检查超时，未能确认可用更新。请稍后重试。");
        }

        static void Clean(IJob job)
        {
            try { job.CleanUp(); } catch (Exception) { }
            Release(job);
        }

        internal static void Release(object value)
        {
            if (value == null || !Marshal.IsComObject(value)) return;
            try { Marshal.ReleaseComObject(value); } catch (InvalidComObjectException) { }
        }

        static void Parse(IResult response, DriverSearchResult result, CancellationToken token,
            Stopwatch elapsed, int timeoutMs)
        {
            int status = response.ResultCode;
            if (status == 5) throw new OperationCanceledException("Windows 更新已中止驱动检查。", token);
            if (status != 2 && status != 3) throw new InvalidOperationException("Windows 更新未完成驱动检查。");
            if (status == 3) result.Warnings.Add("Windows 更新只返回了部分结果，可能遗漏驱动。");
            IWarnings warnings = null;
            IUpdates updates = null;
            try
            {
                warnings = response.Warnings;
                if (warnings == null) throw new InvalidOperationException("无法核实 Windows 更新的警告信息。");
                int count = warnings.Count;
                for (int i = 0; i < count; i++)
                {
                    Check(token, elapsed, timeoutMs);
                    IWarning warning = warnings[i];
                    try { result.Warnings.Add(warning == null ? "系统更新返回一项无法读取的警告。" : ErrorText(warning.HResult)); }
                    finally { Release(warning); }
                }
                var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                updates = response.Updates;
                if (updates == null) throw new InvalidOperationException("Windows 更新未返回有效的候选列表。");
                count = updates.Count;
                for (int i = 0; i < count; i++)
                {
                    Check(token, elapsed, timeoutMs);
                    IUpdate update = null;
                    try
                    {
                        update = updates[i];
                        DriverOffer offer = Read(update);
                        if (offer == null) continue;
                        string unique = offer.Id + "/" + offer.Revision.ToString(CultureInfo.InvariantCulture);
                        if (!ids.Add(unique)) continue;
                        result.Offers.Add(offer);
                        update = null; // ownership passes to DriverSearchResult.Dispose
                    }
                    catch (Exception ex)
                    {
                        if (ex is OperationCanceledException || !(ex is COMException || ex is InvalidCastException ||
                            ex is OverflowException || ex is InvalidOperationException || ex is ArgumentException)) throw;
                        result.Warnings.Add("第 " + (i + 1) + " 项驱动信息不完整，已跳过。");
                    }
                    finally { Release(update); }
                }
                result.Complete = status == 2 && result.Warnings.Count == 0;
            }
            finally { Release(updates); Release(warnings); }
        }

        static string Text(string value) { return (value ?? "").Trim(); }

        static DriverOffer Read(IUpdate item)
        {
            if (item == null) throw new InvalidOperationException();
            if (item.Type != 2 || item.IsHidden || item.IsInstalled || item.IsBeta) return null;
            int action = item.DeploymentAction;
            if (action != 1 && action != 4) return null;
            var driver = (IDriver)item;
            IIdentity identity = null;
            IBehavior behavior = null;
            try
            {
                identity = item.Identity;
                Guid guid;
                if (identity == null || !Guid.TryParse(identity.UpdateID, out guid) || guid == Guid.Empty ||
                    identity.RevisionNumber <= 0 || String.IsNullOrWhiteSpace(item.Title))
                    throw new InvalidOperationException();
                bool? optional = action == 4 ? (bool?)true : null;
                var newer = driver as IDriver3;
                if (newer != null && action != 4) optional = newer.BrowseOnly;
                behavior = item.InstallationBehavior;
                bool accepted = item.EulaAccepted;
                string terms = accepted ? "" : item.EulaText ?? "";
                DateTime date = driver.DriverVerDate;
                long size = Decimal.ToInt64(item.MaxDownloadSize);
                if (size < 0) throw new InvalidOperationException();
                return new DriverOffer
                {
                    Id = guid.ToString("D"), Revision = identity.RevisionNumber,
                    Title = Text(item.Title), Version = "", Provider = Text(driver.DriverProvider),
                    Manufacturer = Text(driver.DriverManufacturer), Model = Text(driver.DriverModel),
                    ClassName = Text(driver.DriverClass), HardwareId = Text(driver.DriverHardwareID),
                    Date = date.Year < 1900 ? (DateTime?)null : date.Date, Bytes = size,
                    Optional = optional, EulaAccepted = accepted, EulaText = terms,
                    Interactive = behavior == null || behavior.CanRequestUserInput || item.CanRequireSource ||
                        (!accepted && String.IsNullOrWhiteSpace(terms)),
                    Native = item
                };
            }
            finally { Release(behavior); Release(identity); }
        }

        internal static string ErrorText(int error)
        {
            string detail;
            switch (unchecked((uint)error))
            {
                case 0x8024001F: case 0x80072EE7: case 0x80072EFD: case 0x8024402C:
                    detail = "网络离线或无法连接系统更新源，请检查网络和代理"; break;
                case 0x80240021: case 0x80072EE2: case 0x8024401C:
                    detail = "连接 Windows 更新超时，请稍后重试"; break;
                case 0x80240025: case 0x8024002E: case 0x8024002F: case 0x80070005:
                    detail = "系统策略或权限限制了 Windows 更新访问"; break;
                case 0x80240001: case 0x8024001E: case 0x80070422: case 0x80040154:
                    detail = "Windows 更新服务不可用"; break;
                default: detail = "Windows 更新未能完整检查驱动"; break;
            }
            return detail + "（0x" + error.ToString("X8", CultureInfo.InvariantCulture) + "）。";
        }

        // Dispatch-only projections of the Windows wuapi.dll type library. Separate
        // driver interfaces ensure QueryInterface resolves the driver-specific DISPIDs.
        [ComImport, Guid("816858A4-260D-4260-933A-2585F1ABC76B"), InterfaceType(ComInterfaceType.InterfaceIsIDispatch)]
        internal interface ISession
        {
            [DispId(0x60020001)] string ClientApplicationID { set; }
            [DispId(0x60020004)] ISearcher CreateUpdateSearcher();
        }
        [ComImport, Guid("8F45ABF1-F9AE-4B95-A933-F0F66E5056EA"), InterfaceType(ComInterfaceType.InterfaceIsIDispatch)]
        internal interface ISearcher
        {
            [DispId(0x60020001)] bool CanAutomaticallyUpgradeService { get; set; }
            [DispId(0x60020004)] bool IncludePotentiallySupersededUpdates { set; }
            [DispId(0x60020007)] int ServerSelection { get; set; }
            [DispId(0x6002000D)] bool Online { get; set; }
            [DispId(0x60020008)] IJob BeginSearch(string criteria, [MarshalAs(UnmanagedType.IUnknown)] object callback, object state);
            [DispId(0x60020009)] IResult EndSearch(IJob job);
        }
        [ComImport, Guid("7366EA16-7A1A-4EA2-B042-973D3E9CD99B"), InterfaceType(ComInterfaceType.InterfaceIsIDispatch)]
        internal interface IJob
        {
            [DispId(0x60020002)] bool IsCompleted { get; }
            [DispId(0x60020003)] void CleanUp();
            [DispId(0x60020004)] void RequestAbort();
        }
        [ComImport, Guid("D40CFF62-E08C-4498-941A-01E25F0FD33C"), InterfaceType(ComInterfaceType.InterfaceIsIDispatch)]
        internal interface IResult
        {
            [DispId(0x60020001)] int ResultCode { get; }
            [DispId(0x60020003)] IUpdates Updates { get; }
            [DispId(0x60020004)] IWarnings Warnings { get; }
        }
        [ComImport, Guid("503626A3-8E14-4729-9355-0FE664BD2321"), InterfaceType(ComInterfaceType.InterfaceIsIDispatch)]
        internal interface IWarnings
        {
            [DispId(0x60020001)] int Count { get; }
            [DispId(0)] IWarning this[int index] { get; }
        }
        [ComImport, Guid("A376DD5E-09D4-427F-AF7C-FED5B6E1C1D6"), InterfaceType(ComInterfaceType.InterfaceIsIDispatch)]
        internal interface IWarning { [DispId(0x60020001)] int HResult { get; } }
        [ComImport, Guid("07F7438C-7709-4CA5-B518-91279288134E"), InterfaceType(ComInterfaceType.InterfaceIsIDispatch)]
        internal interface IUpdates
        {
            [DispId(0x60020001)] int Count { get; }
            [DispId(0)] IUpdate this[int index] { get; }
        }
        [ComImport, Guid("6A92B07A-D821-4682-B423-5C805022CC4D"), InterfaceType(ComInterfaceType.InterfaceIsIDispatch)]
        internal interface IUpdate
        {
            [DispId(0)] string Title { get; }
            [DispId(0x60020003)] bool CanRequireSource { get; }
            [DispId(0x60020009)] bool EulaAccepted { get; }
            [DispId(0x6002000A)] string EulaText { get; }
            [DispId(0x6002000C)] IIdentity Identity { get; }
            [DispId(0x6002000E)] IBehavior InstallationBehavior { get; }
            [DispId(0x6002000F)] bool IsBeta { get; }
            [DispId(0x60020011)] bool IsHidden { get; }
            [DispId(0x60020012)] bool IsInstalled { get; }
            [DispId(0x60020017)] decimal MaxDownloadSize { get; }
            [DispId(0x60020023)] int Type { get; }
            [DispId(0x60020029)] int DeploymentAction { get; }
        }
        [ComImport, Guid("B383CD1A-5CE9-4504-9F63-764B1236F191"), InterfaceType(ComInterfaceType.InterfaceIsIDispatch)]
        internal interface IDriver
        {
            [DispId(0x60030001)] string DriverClass { get; }
            [DispId(0x60030002)] string DriverHardwareID { get; }
            [DispId(0x60030003)] string DriverManufacturer { get; }
            [DispId(0x60030004)] string DriverModel { get; }
            [DispId(0x60030005)] string DriverProvider { get; }
            [DispId(0x60030006)] DateTime DriverVerDate { get; }
        }
        [ComImport, Guid("49EBD502-4A96-41BD-9E3E-4C5057F4250C"), InterfaceType(ComInterfaceType.InterfaceIsIDispatch)]
        internal interface IDriver3 { [DispId(0x60050001)] bool BrowseOnly { get; } }
        [ComImport, Guid("46297823-9940-4C09-AED9-CD3EA6D05968"), InterfaceType(ComInterfaceType.InterfaceIsIDispatch)]
        internal interface IIdentity
        {
            [DispId(0x60020002)] int RevisionNumber { get; }
            [DispId(0x60020003)] string UpdateID { get; }
        }
        [ComImport, Guid("D9A59339-E245-4DBD-9686-4D5763E39624"), InterfaceType(ComInterfaceType.InterfaceIsIDispatch)]
        internal interface IBehavior { [DispId(0x60020001)] bool CanRequestUserInput { get; } }
    }
}
