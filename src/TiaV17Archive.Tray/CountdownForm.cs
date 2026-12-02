using System;
using System.Drawing;
using System.Windows.Forms;
using TiaV17Archive.Core;

namespace TiaV17Archive.Tray
{
    /// <summary>前台倒计时确认窗口（需求文档 §3.2 / §6）。由界面线程创建与更新。</summary>
    internal sealed class CountdownForm : Form
    {
        public volatile bool CancelRequested;
        public volatile bool ImmediateRequested;

        private readonly Label _remainingLabel;
        private readonly Label _hintLabel;
        private readonly Button _cancelButton;
        private readonly Button _immediateButton;

        public CountdownForm(CountdownRequest request)
        {
            Text = "TIA Portal 工程自动归档确认";
            FormBorderStyle = FormBorderStyle.FixedDialog;
            StartPosition = FormStartPosition.CenterScreen;
            MaximizeBox = false;
            MinimizeBox = false;
            TopMost = true;
            ShowInTaskbar = true;
            ClientSize = new Size(660, 280);
            Font = new Font("Microsoft YaHei UI", 9F);
            KeyPreview = true;

            var titleLabel = new Label
            {
                Text = "工程已保存，即将自动归档",
                Font = new Font("Microsoft YaHei UI", 13F, FontStyle.Bold),
                Location = new Point(20, 15),
                AutoSize = true
            };

            var nameLabel = new Label
            {
                Text = "工程名称：" + request.ProjectName,
                Location = new Point(20, 60),
                Size = new Size(620, 24),
                AutoEllipsis = true
            };

            var pathLabel = new Label
            {
                Text = "工程路径：" + request.ProjectPath,
                Location = new Point(20, 90),
                Size = new Size(620, 24),
                AutoEllipsis = true
            };

            _remainingLabel = new Label
            {
                Text = request.Seconds.ToString(),
                Font = new Font("Consolas", 36F, FontStyle.Bold),
                ForeColor = Color.DarkRed,
                Location = new Point(20, 125),
                Size = new Size(120, 60),
                TextAlign = ContentAlignment.MiddleCenter
            };

            _hintLabel = new Label
            {
                Text = "秒后开始归档。倒计时期间如工程被修改，将自动中止。",
                Location = new Point(150, 140),
                Size = new Size(490, 40)
            };

            _cancelButton = new Button
            {
                Text = "取消归档 (C)",
                Location = new Point(330, 200),
                Size = new Size(150, 42),
                Font = new Font("Microsoft YaHei UI", 10F, FontStyle.Bold)
            };
            _cancelButton.Click += (s, e) => CancelRequested = true;

            Controls.Add(titleLabel);
            Controls.Add(nameLabel);
            Controls.Add(pathLabel);
            Controls.Add(_remainingLabel);
            Controls.Add(_hintLabel);
            Controls.Add(_cancelButton);

            if (request.AllowImmediate)
            {
                _immediateButton = new Button
                {
                    Text = "立即归档 (N)",
                    Location = new Point(160, 200),
                    Size = new Size(150, 42)
                };
                _immediateButton.Click += (s, e) => ImmediateRequested = true;
                Controls.Add(_immediateButton);
            }

            KeyDown += (s, e) =>
            {
                if (e.KeyCode == Keys.C) CancelRequested = true;
                if (e.KeyCode == Keys.N && request.AllowImmediate) ImmediateRequested = true;
            };

            // 直接关闭窗口也视为取消，避免倒计时在无窗口状态下继续。
            FormClosing += (s, e) => CancelRequested = true;
        }

        public void SetRemaining(int seconds)
        {
            if (IsDisposed) return;
            _remainingLabel.Text = seconds.ToString();
        }

        public void ShowAbort(string reason)
        {
            if (IsDisposed) return;
            _remainingLabel.ForeColor = Color.Black;
            _remainingLabel.Text = "--";
            _hintLabel.Text = reason;
            _hintLabel.ForeColor = Color.DarkRed;
            _cancelButton.Enabled = false;
            if (_immediateButton != null) _immediateButton.Enabled = false;
        }
    }
}
