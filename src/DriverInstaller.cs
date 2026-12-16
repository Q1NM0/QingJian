using System;
using System.Runtime.InteropServices;
using System.Threading;

namespace QingJian
{
    internal sealed class DriverInstallResult
    {
        public bool Success, RebootRequired, Stopped;
        public string Message;
    }

    internal static class DriverInstaller
    {
        const string Session = "Microsoft.Update.Session";
        const string Collection = "Microsoft.Update.UpdateColl";
        const int Succeeded = 2, Restart = 0x00240005;

        // The caller owns the freshly verified IUpdate and the confirmation dialog.
        // This adapter never searches for, substitutes or force-installs another update.
        public static DriverInstallResult Install(object native, bool acceptLicense, Action<string> progress, CancellationToken token)
        {
            try
            {
                if (native == null || !Marshal.IsComObject(native) ||
                    !(native is DriverSearch.IUpdate) || !(native is DriverSearch.IDriver))
                    return Stop("请重新检查，获取有效的 Windows 更新驱动。");
            }
            catch (Exception ex) { return Stop("驱动更新对象已失效，请重新检查" + Error(ex.HResult)); }
            return Run(native, acceptLicense, progress,
                delegate(string id) { return Activator.CreateInstance(Type.GetTypeFromProgID(id, true)); }, token);
        }

        // An injected factory lets the tests exercise every stage without activating WUA.
        internal static DriverInstallResult Run(object native, bool acceptLicense, Action<string> progress,
            Func<string, object> create, CancellationToken token=default(CancellationToken))
        {
            dynamic update = native, session = null, updates = null, installer = null, downloader = null;
            string stage = "核实驱动";
            bool installing = false;
            try
            {
                if (token.IsCancellationRequested) return Cancelled();
                DriverInstallResult blocked = CheckUpdate(native);
                if (blocked != null) return blocked;
                string license = null;
                if (!(bool)update.EulaAccepted)
                {
                    if (!acceptLicense) return Stop("尚未确认许可条款，已停止。");
                    license = (string)update.EulaText;
                    if (String.IsNullOrWhiteSpace(license)) return Stop("未能读取完整的许可条款，已停止。");
                }

                stage = "准备 Windows 更新";
                session = create(Session);
                session.ClientApplicationID = "QingJian";
                installer = session.CreateUpdateInstaller();
                blocked = CheckInstaller((object)installer);
                if (blocked != null) return blocked;
                installer.IsForced = false;
                installer.AllowSourcePrompts = false;
                installer.ForceQuiet = true;
                updates = create(Collection);
                if ((int)updates.Count != 0 || (int)updates.Add(update) != 0 || (int)updates.Count != 1)
                    return Stop("无法确认唯一的驱动更新，已停止。");

                if (!(bool)update.EulaAccepted)
                {
                    stage = "确认许可条款";
                    if (license == null || !String.Equals(license, (string)update.EulaText, StringComparison.Ordinal))
                        return Stop("许可条款已变化，请重新检查并阅读。");
                    if (token.IsCancellationRequested) return Cancelled();
                    update.AcceptEula();
                    if (!(bool)update.EulaAccepted) return Stop("Windows 更新未确认许可条款，已停止。");
                }

                stage = "下载驱动";
                if (!(bool)update.IsDownloaded)
                {
                    downloader = session.CreateUpdateDownloader();
                    downloader.IsForced = false;
                    downloader.Updates = updates;
                    if (progress != null) progress("正在通过 Windows 更新下载驱动");
                    if (token.IsCancellationRequested) return Cancelled();
                    DriverInstallResult downloaded = ReadResult((object)downloader.Download(), false);
                    if (!downloaded.Success || downloaded.RebootRequired) return downloaded;
                }

                stage = "安装前复核";
                if (token.IsCancellationRequested) return Cancelled();
                if (!(bool)update.IsDownloaded) return Stop("Windows 更新尚未完整下载驱动，未开始安装。");
                blocked = CheckUpdate(native);
                if (blocked != null) return blocked;
                if (!(bool)update.EulaAccepted || (int)updates.Count != 1)
                    return Stop("更新或许可状态已变化，请重新检查。");
                installer.Updates = updates;
                if (progress != null) progress("正在准备安装驱动");
                blocked = CheckInstaller((object)installer);
                if (blocked != null) return blocked;
                stage = "安装驱动";
                if (progress != null) progress("正在安装驱动，请勿关机");
                if (token.IsCancellationRequested) return Cancelled();
                installing = true;
                DriverInstallResult installed = ReadResult((object)installer.Install(), true);
                if (!installed.Success) CheckRestartAfterFailure(installed, (object)installer);
                return installed;
            }
            catch (Exception ex)
            {
                DriverInstallResult failed = Stop(stage + "未完成" + Error(ex.HResult));
                if (installing) CheckRestartAfterFailure(failed, (object)installer);
                return failed;
            }
            finally
            {
                Release((object)downloader);
                Release((object)installer);
                Release((object)updates);
                Release((object)session);
            }
        }

        static DriverInstallResult CheckUpdate(object native)
        {
            dynamic update = native, behavior = null;
            if (native == null || (int)update.Type != 2) return Stop("本次只能安装驱动更新。");
            if ((bool)update.IsInstalled) return Stop("此驱动已安装，请重新检查。");
            if ((bool)update.IsHidden || (bool)update.IsBeta) return Stop("已跳过隐藏或测试版驱动。");
            int action = (int)update.DeploymentAction;
            if (action != 1 && action != 4) return Stop("该更新不适用于安装。");
            try
            {
                behavior = update.InstallationBehavior;
                if ((bool)behavior.CanRequestUserInput || (bool)update.CanRequireSource)
                    return Stop("此驱动可能需要交互或安装介质，请在 Windows 更新中手动处理。");
                return null;
            }
            finally { Release((object)behavior); }
        }

        static DriverInstallResult CheckInstaller(object source)
        {
            dynamic installer = source;
            if ((bool)installer.RebootRequiredBeforeInstallation)
                return Stop("Windows 更新要求先重启，未开始安装。", true);
            if ((bool)installer.IsBusy) return Stop("Windows 更新正在执行其他安装，请稍后重试。");
            return null;
        }

        static void CheckRestartAfterFailure(DriverInstallResult result, object source)
        {
            if (result.RebootRequired || source == null) return;
            try
            {
                if ((bool)((dynamic)source).RebootRequiredBeforeInstallation)
                {
                    result.RebootRequired = true;
                    result.Message += " 请手动重启后重新检查。";
                }
            }
            catch (Exception) { } // Preserve the original error even if WUA became unavailable.
        }

        // Check both levels. OperationResultCode 3 is a partial result, not a clean success.
        static DriverInstallResult ReadResult(object result, bool installing)
        {
            dynamic overall = result, item = null;
            bool restart = false;
            string phase = installing ? "安装" : "下载";
            int? overallHr = null;
            try
            {
                if (installing) restart = (bool)overall.RebootRequired;
                overallHr = unchecked((int)overall.HResult);
                restart |= overallHr == Restart;
                int overallCode = (int)overall.ResultCode;
                item = overall.GetUpdateResult(0);
                if (installing) restart |= (bool)item.RebootRequired;
                int hr = unchecked((int)item.HResult);
                restart |= hr == Restart;
                int code = (int)item.ResultCode;
                bool itemOk = Successful(code, hr, installing);
                bool allOk = Successful(overallCode, overallHr.Value, installing);
                if (!itemOk || !allOk)
                {
                    string message = phase + Status(itemOk ? overallCode : code) + Error(itemOk ? overallHr.Value : hr);
                    if (!itemOk && !allOk && overallHr.Value != hr)
                        message += " 整体结果为 " + Hex(overallHr.Value) + "。";
                    return Stop(message, restart);
                }
                if (!installing && restart) return Stop("下载后系统要求重启，未开始安装。", true);
                return new DriverInstallResult {
                    Success = true, RebootRequired = restart,
                    Message = !installing ? "下载完成。" : restart ? "驱动已安装，请手动重启以完成更新。" : "驱动已安装。"
                };
            }
            catch (Exception ex)
            {
                string message = "无法核实驱动" + phase + "结果" + Error(ex.HResult);
                if (overallHr.HasValue && overallHr.Value != 0)
                    message += " 整体结果为 " + Hex(overallHr.Value) + "。";
                return Stop(message, restart);
            }
            finally
            {
                Release((object)item);
                Release(result);
            }
        }

        static bool Successful(int code, int hr, bool installing)
        {
            // WU_S_REBOOT_REQUIRED, WU_S_ALREADY_INSTALLED and WU_S_ALREADY_DOWNLOADED.
            return code == Succeeded && (hr == 0 || hr == Restart ||
                hr == (installing ? 0x00240006 : 0x00240008));
        }

        static string Status(int code)
        {
            switch (code)
            {
                case 0: return "未开始";
                case 1: return "仍在进行，结果待确认";
                case 3: return "出现部分错误，结果待确认";
                case 4: return "失败";
                case 5: return "已取消";
                default: return "结果待确认";
            }
        }

        static string Hex(int hr) { return "0x" + unchecked((uint)hr).ToString("X8"); }

        static string Error(int hr)
        {
            string hint = "";
            switch (unchecked((uint)hr))
            {
                case 0x80070005: hint = "权限不足。"; break;
                case 0x80240009: hint = "其他更新正在运行，请稍后重试。"; break;
                case 0x80240016: hint = "请确认其他安装已结束，并检查是否需要重启。"; break;
                case 0x80240017: hint = "驱动已不适用，请重新检查。"; break;
                case 0x8024001F: hint = "请检查网络连接。"; break;
                case 0x80240021: hint = "操作超时，请稍后重新检查。"; break;
                case 0x80240023:
                case 0x80240033: hint = "请重新检查许可条款。"; break;
                case 0x80240025:
                case 0x8024002E:
                case 0x8024002F: hint = "系统策略限制了 Windows 更新。"; break;
            }
            return "（" + Hex(hr) + "）。" + hint;
        }

        static DriverInstallResult Cancelled()
        {
            return new DriverInstallResult { Stopped = true, Message = "已按要求停止，未开始安装此项。" };
        }

        static DriverInstallResult Stop(string reason, bool restart = false)
        {
            return new DriverInstallResult { Success = false, RebootRequired = restart,
                Message = reason + (restart ? " 请手动重启后重新检查。" : "") };
        }

        static void Release(object owned)
        {
            if (owned == null || !Marshal.IsComObject(owned)) return;
            try { Marshal.ReleaseComObject(owned); }
            catch (InvalidComObjectException) { }
        }
    }
}
