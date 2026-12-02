using System;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace TiaV17Archive.Tray
{
    /// <summary>点击后立即出现的"正在连接"提示，避免点击后长时间无反馈。</summary>
    internal sealed class PreparingForm : Form
    {
        [DllImport("user32.dll")]
        private static extern bool SetForegroundWindow(IntPtr hWnd);

        public PreparingForm(string text)
        {
            Text = "TIA 自动归档";
            FormBorderStyle = FormBorderStyle.FixedDialog;
            StartPosition = FormStartPosition.CenterScreen;
            MaximizeBox = false;
            MinimizeBox = false;
            ControlBox = false;
            ShowInTaskbar = false;
            TopMost = true;
            ClientSize = new Size(420, 130);
            Font = new Font("Microsoft YaHei UI", 9F);
            BackColor = Color.White;

            var title = new Label
            {
                Text = text,
                Font = new Font("Microsoft YaHei UI", 12F, FontStyle.Bold),
                ForeColor = Color.FromArgb(0, 90, 158),
                Location = new Point(18, 18),
                Size = new Size(384, 30)
            };

            var bar = new ProgressBar
            {
                Style = ProgressBarStyle.Marquee,
                MarqueeAnimationSpeed = 30,
                Location = new Point(18, 60),
                Size = new Size(384, 20)
            };

            var hint = new Label
            {
                Text = "正在连接 TIA Portal，请稍候…",
                Location = new Point(18, 88),
                Size = new Size(384, 22),
                ForeColor = Color.DimGray
            };

            Controls.Add(title);
            Controls.Add(bar);
            Controls.Add(hint);
        }

        public void BringToForeground()
        {
            try
            {
                Show();
                Activate();
                SetForegroundWindow(Handle);
            }
            catch
            {
            }
        }
    }
}
