using System;
using System.Threading;
using System.Windows.Forms;
using TiaV17Archive.Core;

namespace TiaV17Archive.Tray
{
    /// <summary>托盘常驻版入口（需求文档 §7）。</summary>
    internal static class Program
    {
        [STAThread]
        private static void Main()
        {
            // 系统级互斥量：防止重复启动归档程序（需求文档 §8）。
            bool createdNew;
            using (var mutex = new Mutex(true, @"TiaV17AutoArchiver", out createdNew))
            {
                if (!createdNew)
                {
                    MessageBox.Show("归档工具已经在运行，不能重复启动。", "TIA V17 自动归档",
                        MessageBoxButtons.OK, MessageBoxIcon.Information);
                    return;
                }

                try
                {
                    RunTray();
                }
                finally
                {
                    try { mutex.ReleaseMutex(); } catch { }
                }
            }
        }

        private static void RunTray()
        {
            AppSettings settings = AppSettings.Load();
            var errors = settings.Validate();
            if (errors.Count > 0)
            {
                MessageBox.Show("配置错误：" + Environment.NewLine + string.Join(Environment.NewLine, errors.ToArray()),
                    "TIA V17 自动归档", MessageBoxButtons.OK, MessageBoxIcon.Error);
                return;
            }

            var log = new Logger(settings.BackupRoot);
            var alerts = new AlertSink(log);
            log.WriteFailed += message => alerts.Raise("LogWriteFailed", "日志写入失败：" + message);

            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);

            using (var context = new TrayApplicationContext(settings, log, alerts))
            {
                Application.Run(context);
            }
        }
    }
}
