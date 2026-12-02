using System;
using System.Drawing;
using System.Globalization;
using System.Windows.Forms;
using TiaV17Archive.Core;

namespace TiaV17Archive.Tray
{
    /// <summary>
    /// 归档进行中前台窗口：显示百分比进度、剩余时间与依据，
    /// 并说明 TIA 显示"无响应"属正常，避免现场误判。
    /// </summary>
    internal sealed class ArchiveProgressForm : Form
    {
        private readonly ArchiveProgressRequest _request;
        private readonly DateTime _startedAt = DateTime.Now;

        private readonly ProgressBar _bar;
        private readonly Label _percentLabel;
        private readonly Label _remainingLabel;
        private readonly Label _detailLabel;
        private readonly Label _statusLabel;
        private readonly System.Windows.Forms.Timer _tickTimer;

        private bool _completed;

        public ArchiveProgressForm(ArchiveProgressRequest request)
        {
            _request = request;

            Text = "正在归档，请稍候";
            FormBorderStyle = FormBorderStyle.FixedDialog;
            StartPosition = FormStartPosition.CenterScreen;
            MaximizeBox = false;
            MinimizeBox = false;
            ControlBox = false;
            TopMost = true;
            ShowInTaskbar = true;
            ClientSize = new Size(600, 300);
            Font = new Font("Microsoft YaHei UI", 9F);
            BackColor = Color.White;

            var title = new Label
            {
                Text = "正在归档工程，请勿关闭 TIA Portal",
                Font = new Font("Microsoft YaHei UI", 14F, FontStyle.Bold),
                ForeColor = Color.FromArgb(0, 90, 158),
                Location = new Point(20, 16),
                AutoSize = true
            };

            var nameLabel = new Label
            {
                Text = "工程：" + request.ProjectName,
                Location = new Point(20, 54),
                Size = new Size(560, 22),
                AutoEllipsis = true
            };

            var pathLabel = new Label
            {
                Text = "路径：" + request.ProjectPath,
                Location = new Point(20, 76),
                Size = new Size(560, 22),
                AutoEllipsis = true,
                ForeColor = Color.DimGray
            };

            _bar = new ProgressBar
            {
                Location = new Point(20, 110),
                Size = new Size(560, 28),
                Minimum = 0,
                Maximum = 100,
                Style = ProgressBarStyle.Continuous,
                Value = 0
            };

            _percentLabel = new Label
            {
                Text = "0%",
                Font = new Font("Consolas", 26F, FontStyle.Bold),
                ForeColor = Color.FromArgb(0, 90, 158),
                Location = new Point(20, 146),
                Size = new Size(160, 52),
                TextAlign = ContentAlignment.MiddleLeft
            };

            _remainingLabel = new Label
            {
                Text = "预估剩余 --",
                Font = new Font("Microsoft YaHei UI", 12F, FontStyle.Bold),
                Location = new Point(185, 155),
                Size = new Size(395, 30),
                TextAlign = ContentAlignment.MiddleLeft
            };

            _detailLabel = new Label
            {
                Text = string.Format("预估总耗时 {0:F0} 秒（依据 {1} 次历史归档）",
                    request.EstimatedSeconds, request.SampleCount),
                Location = new Point(185, 183),
                Size = new Size(395, 22),
                ForeColor = Color.DimGray
            };

            _statusLabel = new Label
            {
                Text = "提示：归档期间 TIA Portal 界面可能显示『无响应』，\r\n这是正在写入归档文件的正常现象，不是程序卡死。请等待本窗口自动关闭。",
                Location = new Point(20, 212),
                Size = new Size(560, 56),
                ForeColor = Color.DarkRed
            };

            Controls.Add(title);
            Controls.Add(nameLabel);
            Controls.Add(pathLabel);
            Controls.Add(_bar);
            Controls.Add(_percentLabel);
            Controls.Add(_remainingLabel);
            Controls.Add(_detailLabel);
            Controls.Add(_statusLabel);

            _tickTimer = new System.Windows.Forms.Timer { Interval = 300 };
            _tickTimer.Tick += (s, e) => RefreshProgress();
            _tickTimer.Start();

            Shown += (s, e) => RefreshProgress();
        }

        private void RefreshProgress()
        {
            if (IsDisposed || _completed)
            {
                return;
            }

            ArchiveProgressSnapshot snapshot = null;
            try
            {
                if (_request.GetSnapshot != null)
                {
                    snapshot = _request.GetSnapshot();
                }
            }
            catch
            {
                // 进度读取失败不影响归档本身。
            }

            if (snapshot == null)
            {
                return;
            }

            int percent = (int)Math.Round(snapshot.Percent * 100, MidpointRounding.AwayFromZero);
            if (percent < 0) percent = 0;
            if (percent > 99) percent = 99;

            _bar.Value = percent;
            _percentLabel.Text = percent + "%";

            string remaining;
            if (snapshot.OverEstimate)
            {
                remaining = "已超出预估，仍在归档…";
            }
            else if (snapshot.Remaining.HasValue)
            {
                remaining = "剩余约 " + FormatDuration(snapshot.Remaining.Value);
            }
            else
            {
                remaining = "剩余时间估算中…";
            }

            _remainingLabel.Text = remaining;

            string detail = string.Format("已用 {0}  ·  {1}", FormatDuration(snapshot.Elapsed), snapshot.Basis);
            if (snapshot.WrittenBytes > 0 && snapshot.ExpectedBytes > 0)
            {
                detail += string.Format("  ·  已写入 {0:F0} / 预计 {1:F0} MB",
                    snapshot.WrittenBytes / 1048576.0,
                    snapshot.ExpectedBytes / 1048576.0);
            }

            _detailLabel.Text = detail;
        }

        /// <summary>归档调用返回后调用：显示 100% 或失败，并自动关闭窗口。</summary>
        public void MarkCompleted(bool succeeded)
        {
            _completed = true;

            try { _tickTimer.Stop(); } catch { }

            if (IsDisposed)
            {
                return;
            }

            if (succeeded)
            {
                _bar.Value = 100;
                _percentLabel.Text = "100%";
                _percentLabel.ForeColor = Color.SeaGreen;
                _remainingLabel.Text = "归档完成";
                _remainingLabel.ForeColor = Color.SeaGreen;
                _statusLabel.Text = string.Format("归档已成功完成，用时 {0}。窗口将自动关闭。",
                    FormatDuration(DateTime.Now - _startedAt));
                _statusLabel.ForeColor = Color.SeaGreen;
            }
            else
            {
                _percentLabel.ForeColor = Color.DarkRed;
                _remainingLabel.Text = "归档失败";
                _remainingLabel.ForeColor = Color.DarkRed;
                _statusLabel.Text = "归档调用未成功，请查看日志了解原因。窗口将自动关闭。";
            }

            var closeTimer = new System.Windows.Forms.Timer { Interval = succeeded ? 1200 : 2500 };
            closeTimer.Tick += (s, e) =>
            {
                closeTimer.Stop();
                closeTimer.Dispose();
                Close();
            };
            closeTimer.Start();
        }

        private static string FormatDuration(TimeSpan span)
        {
            if (span.TotalSeconds < 0)
            {
                span = TimeSpan.Zero;
            }

            if (span.TotalHours >= 1)
            {
                return string.Format(CultureInfo.InvariantCulture, "{0:F0} 小时 {1:F0} 分", Math.Floor(span.TotalHours), span.Minutes);
            }

            if (span.TotalMinutes >= 1)
            {
                return string.Format(CultureInfo.InvariantCulture, "{0:F0} 分 {1:F0} 秒", Math.Floor(span.TotalMinutes), span.Seconds);
            }

            return string.Format(CultureInfo.InvariantCulture, "{0:F0} 秒", span.TotalSeconds);
        }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            try
            {
                _tickTimer.Stop();
                _tickTimer.Dispose();
            }
            catch
            {
            }

            base.OnFormClosed(e);
        }
    }
}
