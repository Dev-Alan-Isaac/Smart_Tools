using Smart_Tools.WPF.Models;
using System.Diagnostics;
using System.Management;

namespace Smart_Tools.WPF.Controllers
{
    /// <summary>Reads Windows scheduled tasks through WMI and changes them with schtasks.exe (which asks Windows for the rights it needs).</summary>
    public static class ScheduledTasksManager
    {
        private const string TaskNamespace = @"root\Microsoft\Windows\TaskScheduler";

        public static Task<List<ScheduledTaskInfo>> ReadAsync(CancellationToken token) => Task.Run(() => Read(token), token);

        public static List<ScheduledTaskInfo> Read(CancellationToken token)
        {
            var list = new List<ScheduledTaskInfo>();
            using var searcher = new ManagementObjectSearcher(TaskNamespace, "SELECT * FROM MSFT_ScheduledTask");
            foreach (ManagementObject mo in searcher.Get())
            {
                using (mo)
                {
                    token.ThrowIfCancellationRequested();
                    string command = "";
                    if (Get(mo, "Actions") is ManagementBaseObject[] actions && actions.Length > 0)
                    {
                        string exe = Get(actions[0], "Execute") as string ?? "";
                        string args = Get(actions[0], "Arguments") as string ?? "";
                        command = $"{exe} {args}".Trim();
                        if (actions.Length > 1) command += $"  (+{actions.Length - 1})";
                    }
                    list.Add(new ScheduledTaskInfo
                    {
                        Name = Get(mo, "TaskName") as string ?? "",
                        Path = ScheduledTaskRules.NormalizePath(Get(mo, "TaskPath") as string),
                        Author = (Get(mo, "Author") as string ?? "").Trim(),
                        Description = (Get(mo, "Description") as string ?? "").Trim(),
                        Command = command,
                        StateCode = Convert.ToInt32(Get(mo, "State") ?? 0),
                    });
                }
            }
            return list.OrderBy(t => t.Path, StringComparer.OrdinalIgnoreCase).ThenBy(t => t.Name, StringComparer.OrdinalIgnoreCase).ToList();
        }

        /// <summary>A property that some tasks simply do not have (WMI throws "not found" for those).</summary>
        private static object? Get(ManagementBaseObject mo, string name)
        {
            try { return mo[name]; }
            catch (ManagementException) { return null; }
        }

        /// <summary>Runs one schtasks command. Message is what schtasks said when it failed.</summary>
        public static async Task<(bool Ok, string Message)> ChangeAsync(TaskOp op, ScheduledTaskInfo task, CancellationToken token)
        {
            var args = ScheduledTaskRules.Arguments(op, task.FullName);
            if (args == null) return (false, "invalid task name");

            var psi = new ProcessStartInfo("schtasks.exe") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true, RedirectStandardInput = true };
            foreach (var a in args) psi.ArgumentList.Add(a);
            using var process = Process.Start(psi);
            if (process == null) return (false, "could not start schtasks");
            process.StandardInput.Close();
            var output = process.StandardOutput.ReadToEndAsync(token);
            var error = process.StandardError.ReadToEndAsync(token);
            await process.WaitForExitAsync(token);
            string text = (await error).Trim();
            if (text.Length == 0) text = (await output).Trim();
            return (process.ExitCode == 0, text);
        }
    }
}
