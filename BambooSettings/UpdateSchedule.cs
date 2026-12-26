using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Security;
using System.Text;

namespace BambooIME
{
    public sealed class UpdateScheduleResult
    {
        public bool Ok { get; set; }
        public bool Isolated { get; set; }
        public string Message { get; set; }
    }

    /// <summary>
    /// One Windows Task Scheduler entry per user for the daily check, independent of whether settings stays open.
    /// The task launches /auto-check-update with least privilege; it intentionally carries no download authority.
    /// </summary>
    public static class UpdateSchedule
    {
        public const string TaskName = "BambooIME Update Check";
        public const string TaskTimeText = "10:00";

        private sealed class ProcessResult
        {
            public int ExitCode;
            public string Output;
        }

        private static string CleanOutput(string text)
        {
            string value = (text ?? "").Replace("\r", "").Replace("\n", " ").Trim();
            while (value.IndexOf("  ", StringComparison.Ordinal) >= 0) value = value.Replace("  ", " ");
            if (value.Length > 300) value = value.Substring(0, 300) + "…";
            return value;
        }

        public static UpdateScheduleResult Apply(bool enabled)
        {
            if (DataStore.HasRootOverride)
            {
                return new UpdateScheduleResult
                {
                    Ok = true,
                    Isolated = true,
                    Message = enabled
                        ? "隔离模式下未创建系统计划任务（开关状态仍会保存）。"
                        : "隔离模式下未改动系统计划任务（开关状态仍会保存）。"
                };
            }
            if (enabled) return CreateTask();
            return DeleteTask();
        }

        public static string BuildTaskXml(string exePath, string installDir, DateTime now)
        {
            DateTime next = now.Date.AddHours(10);
            if (next <= now) next = next.AddDays(1);
            string boundary = next.ToString("yyyy-MM-dd'T'HH:mm:ss", CultureInfo.InvariantCulture);
            string user = "";
            try { user = System.Security.Principal.WindowsIdentity.GetCurrent().Name; } catch { }
            if (string.IsNullOrEmpty(user))
                user = Environment.UserDomainName + "\\" + Environment.UserName;

            StringBuilder xml = new StringBuilder();
            xml.Append("<?xml version=\"1.0\" encoding=\"UTF-16\"?>\r\n");
            xml.Append("<Task version=\"1.2\" xmlns=\"http://schemas.microsoft.com/windows/2004/02/mit/task\">\r\n");
            xml.Append("  <RegistrationInfo>\r\n");
            xml.Append("    <Description>BambooIME 每天检查更新；仅提示，不自动下载或安装。</Description>\r\n");
            xml.Append("    <URI>\\").Append(SecurityElement.Escape(TaskName)).Append("</URI>\r\n");
            xml.Append("  </RegistrationInfo>\r\n");
            xml.Append("  <Triggers>\r\n");
            xml.Append("    <CalendarTrigger>\r\n");
            xml.Append("      <StartBoundary>").Append(boundary).Append("</StartBoundary>\r\n");
            xml.Append("      <Enabled>true</Enabled>\r\n");
            xml.Append("      <ScheduleByDay><DaysInterval>1</DaysInterval></ScheduleByDay>\r\n");
            xml.Append("    </CalendarTrigger>\r\n");
            xml.Append("  </Triggers>\r\n");
            xml.Append("  <Principals>\r\n");
            xml.Append("    <Principal id=\"Author\">\r\n");
            xml.Append("      <UserId>").Append(SecurityElement.Escape(user)).Append("</UserId>\r\n");
            xml.Append("      <LogonType>InteractiveToken</LogonType>\r\n");
            xml.Append("      <RunLevel>LeastPrivilege</RunLevel>\r\n");
            xml.Append("    </Principal>\r\n");
            xml.Append("  </Principals>\r\n");
            xml.Append("  <Settings>\r\n");
            xml.Append("    <MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy>\r\n");
            xml.Append("    <DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>\r\n");
            xml.Append("    <StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>\r\n");
            xml.Append("    <AllowHardTerminate>true</AllowHardTerminate>\r\n");
            // A daily trigger missed while the computer was off runs at the next opportunity / logon.
            xml.Append("    <StartWhenAvailable>true</StartWhenAvailable>\r\n");
            xml.Append("    <RunOnlyIfNetworkAvailable>false</RunOnlyIfNetworkAvailable>\r\n");
            xml.Append("    <IdleSettings><StopOnIdleEnd>false</StopOnIdleEnd><RestartOnIdle>false</RestartOnIdle></IdleSettings>\r\n");
            xml.Append("    <AllowStartOnDemand>true</AllowStartOnDemand>\r\n");
            xml.Append("    <Enabled>true</Enabled>\r\n");
            xml.Append("    <Hidden>false</Hidden>\r\n");
            xml.Append("    <RunOnlyIfIdle>false</RunOnlyIfIdle>\r\n");
            xml.Append("    <WakeToRun>false</WakeToRun>\r\n");
            xml.Append("    <ExecutionTimeLimit>PT15M</ExecutionTimeLimit>\r\n");
            xml.Append("    <Priority>7</Priority>\r\n");
            xml.Append("  </Settings>\r\n");
            xml.Append("  <Actions Context=\"Author\">\r\n");
            xml.Append("    <Exec>\r\n");
            xml.Append("      <Command>").Append(SecurityElement.Escape(exePath)).Append("</Command>\r\n");
            xml.Append("      <Arguments>/auto-check-update</Arguments>\r\n");
            xml.Append("      <WorkingDirectory>").Append(SecurityElement.Escape(installDir)).Append("</WorkingDirectory>\r\n");
            xml.Append("    </Exec>\r\n");
            xml.Append("  </Actions>\r\n");
            xml.Append("</Task>\r\n");
            return xml.ToString();
        }

        private static UpdateScheduleResult CreateTask()
        {
            string xmlPath = Path.Combine(Path.GetTempPath(), "BambooIME-update-task-" + Guid.NewGuid().ToString("N") + ".xml");
            try
            {
                string exePath = Path.Combine(DataStore.InstallDir, "BambooSettings.exe");
                File.WriteAllText(xmlPath, BuildTaskXml(exePath, DataStore.InstallDir, DateTime.Now), Encoding.Unicode);
                ProcessResult result = Run("/Create /F /TN " + DictManager.QuoteArg(TaskName) + " /XML " + DictManager.QuoteArg(xmlPath), 60000);
                if (result.ExitCode == 0)
                {
                    return new UpdateScheduleResult
                    {
                        Ok = true,
                        Message = "已开启每天自动检查更新（每天 " + TaskTimeText + " 左右，开机/登录后补查）。"
                    };
                }
                return new UpdateScheduleResult
                {
                    Ok = false,
                    Message = "无法创建每日更新检查任务：" + CleanOutput(result.Output)
                };
            }
            catch (Exception ex)
            {
                return new UpdateScheduleResult { Ok = false, Message = "无法创建每日更新检查任务：" + ex.Message };
            }
            finally
            {
                try { if (File.Exists(xmlPath)) File.Delete(xmlPath); } catch { }
            }
        }

        private static UpdateScheduleResult DeleteTask()
        {
            try
            {
                ProcessResult query = Run("/Query /TN " + DictManager.QuoteArg(TaskName), 15000);
                if (query.ExitCode != 0)
                    return new UpdateScheduleResult { Ok = true, Message = "已关闭每日自动检查更新（未找到计划任务）。" };
                ProcessResult delete = Run("/Delete /F /TN " + DictManager.QuoteArg(TaskName), 15000);
                if (delete.ExitCode == 0)
                    return new UpdateScheduleResult { Ok = true, Message = "已关闭每日自动检查更新，计划任务已删除。" };
                return new UpdateScheduleResult
                {
                    Ok = false,
                    Message = "无法删除每日更新检查任务：" + CleanOutput(delete.Output)
                };
            }
            catch (Exception ex)
            {
                return new UpdateScheduleResult { Ok = false, Message = "无法删除每日更新检查任务：" + ex.Message };
            }
        }

        private static ProcessResult Run(string arguments, int timeoutMs)
        {
            ProcessStartInfo start = new ProcessStartInfo("schtasks.exe", arguments);
            start.UseShellExecute = false;
            start.CreateNoWindow = true;
            start.RedirectStandardOutput = true;
            start.RedirectStandardError = true;
            start.StandardOutputEncoding = Encoding.Default;
            start.StandardErrorEncoding = Encoding.Default;
            using (Process process = Process.Start(start))
            {
                string output = process.StandardOutput.ReadToEnd();
                string error = process.StandardError.ReadToEnd();
                if (!process.WaitForExit(Math.Max(1000, timeoutMs)))
                {
                    try { process.Kill(); } catch { }
                    return new ProcessResult { ExitCode = -1, Output = "操作超时。" };
                }
                return new ProcessResult { ExitCode = process.ExitCode, Output = CleanOutput(output + " " + error) };
            }
        }
    }
}
