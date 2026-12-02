using System;
using System.Collections.Generic;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace TiaV17Archive.Tray
{
    internal sealed class PendingRow
    {
        public string ProjectName { get; set; }
        public string ProjectPath { get; set; }
        public string Reason { get; set; }
        public string State { get; set; }
    }

    /// <summary>
    /// 未完成备份提醒（前台窗口，不是托盘气泡）：
    /// 明确要求工程师在 TIA 中保存工程；保存后由主程序自动补做备份。
    /// </summary>
    internal sealed class PendingBackupForm : Form
    {
        private const int WsExNoActivate = 0x08000000;

        [DllImport("user32.dll")]
        private static extern bool SetForegroundWindow(IntPtr hWnd);

        [DllImport("user32.dll")]
        private static extern bool FlashWindowEx(ref FLASHWINFO pwfi);

        [StructLayout(LayoutKind.Sequential)]
        private struct FLASHWINFO
        {
            public uint cbSize;
            public IntPtr hwnd;
            public uint dwFlags;
            public uint uCount;
            public uint dwTimeout;
        }

        private readonly ListView _list = new ListView();
        private readonly Label _status = new Label();

        public event Action BackupRequested;

        public PendingBackupForm()
        {
            Text = "备份未完成，请保存工程后重试";
            FormBorderStyle = FormBorderStyle.FixedDialog;
            StartPosition = FormStartPosition.CenterScreen;
            MaximizeBox = false;
            MinimizeBox = false;
            ShowInTaskbar = true;
            TopMost = true;
            ClientSize = new Size(780, 380);
            Font = new Font("Microsoft YaHei UI", 9F);

            var title = new Label
            {
                Text = "以下工程本周期尚未成功备份",
                Font = new Font("Microsoft YaHei UI", 12F, FontStyle.Bold),
                ForeColor = Color.DarkRed,
                Location = new Point(16, 12),
                AutoSize = true
            };

            var instruction = new Label
            {
                Text = "请切换到 TIA Portal 保存工程。保存后本程序会自动执行备份，无需再次点击。\r\n也可以直接点击下方「立即备份」重试。",
                Location = new Point(16, 42),
                Size = new Size(748, 40),
                ForeColor = Color.FromArgb(0, 90, 158)
            };

            _list.Location = new Point(16, 88);
            _list.Size = new Size(748, 200);
            _list.View = View.Details;
            _list.FullRowSelect = true;
            _list.GridLines = true;
            _list.Columns.Add("工程", 170);
            _list.Columns.Add("当前状态", 90);
            _list.Columns.Add("原因", 210);
            _list.Columns.Add("路径", 260);

            _status.Location = new Point(16, 296);
            _status.Size = new Size(748, 36);
            _status.ForeColor = Color.DimGray;
            _status.Text = "后台正在检测工程是否已保存；检测到保存后将自动执行备份。";

            var backup = new Button
            {
                Text = "立即备份",
                Location = new Point(540, 338),
                Size = new Size(110, 32),
                Font = new Font("Microsoft YaHei UI", 9F, FontStyle.Bold)
            };
            backup.Click += (s, e) => RaiseBackup();

            var close = new Button { Text = "稍后提醒", Location = new Point(660, 338), Size = new Size(104, 32) };
            close.Click += (s, e) => Hide();

            Controls.Add(title);
            Controls.Add(instruction);
            Controls.Add(_list);
            Controls.Add(_status);
            Controls.Add(backup);
            Controls.Add(close);
        }

        /// <summary>强制前台：置顶 + 抢焦点 + 任务栏闪烁，避免被 TIA 挡住或只当气泡。</summary>
        public void BringToForeground()
        {
            try
            {
                Show();
                WindowState = FormWindowState.Normal;
                Activate();
                TopMost = true;
                BringToFront();
                SetForegroundWindow(Handle);

                var info = new FLASHWINFO
                {
                    cbSize = (uint)Marshal.SizeOf(typeof(FLASHWINFO)),
                    hwnd = Handle,
                    dwFlags = 0x00000003 | 0x0000000C, // FLASHW_ALL | FLASHW_TIMERNOFG
                    uCount = 5,
                    dwTimeout = 0
                };
                FlashWindowEx(ref info);
            }
            catch
            {
            }
        }

        private void RaiseBackup()
        {
            Action handler = BackupRequested;
            if (handler != null)
            {
                handler();
            }
        }

        public void SetRows(List<PendingRow> rows)
        {
            if (IsDisposed)
            {
                return;
            }

            _list.BeginUpdate();
            _list.Items.Clear();

            foreach (PendingRow row in rows)
            {
                var item = new ListViewItem(row.ProjectName ?? "(未知工程)");
                item.SubItems.Add(row.State ?? "未知");
                item.SubItems.Add(row.Reason ?? string.Empty);
                item.SubItems.Add(row.ProjectPath ?? string.Empty);
                _list.Items.Add(item);
            }

            _list.EndUpdate();
        }

        public void SetStatus(string text)
        {
            if (!IsDisposed)
            {
                _status.Text = text;
            }
        }

        protected override bool ShowWithoutActivation
        {
            get { return false; }
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            // 允许关闭窗口但保留后台检测，所以改为隐藏。
            if (e.CloseReason == CloseReason.UserClosing)
            {
                e.Cancel = true;
                Hide();
                return;
            }

            base.OnFormClosing(e);
        }

        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams parameters = base.CreateParams;
                // 去掉 WS_EX_NOACTIVATE，确保窗口可以获得焦点并显示在最前。
                parameters.ExStyle &= ~WsExNoActivate;
                return parameters;
            }
        }
    }
}
