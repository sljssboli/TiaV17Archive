using System;
using System.Drawing;
using System.Windows.Forms;
using TiaV17Archive.Core;

namespace TiaV17Archive.Tray
{
    /// <summary>
    /// Openness 状态自检窗口：显示组件、安全组、白名单与运行中 TIA 的实际状态，
    /// 便于现场/远程定位 "Attach 失败（DENIED）" 与"每次弹授权窗"。
    /// </summary>
    internal sealed class OpennessStatusForm : Form
    {
        private readonly TextBox _text;

        public OpennessStatusForm()
        {
            Text = "Openness 状态自检";
            StartPosition = FormStartPosition.CenterScreen;
            ShowInTaskbar = true;
            MinimizeBox = false;
            ClientSize = new Size(780, 560);
            Font = new Font("Microsoft YaHei UI", 9F);

            _text = new TextBox
            {
                Multiline = true,
                ReadOnly = true,
                ScrollBars = ScrollBars.Both,
                WordWrap = false,
                Font = new Font("Consolas", 9F),
                BackColor = Color.White,
                Anchor = AnchorStyles.Top | AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right,
                Location = new Point(12, 12),
                Size = new Size(756, 500)
            };

            var copy = new Button { Text = "复制诊断信息", Location = new Point(12, 522), Size = new Size(110, 30) };
            copy.Click += (s, e) => CopyReport(copy);

            var refresh = new Button { Text = "重新检查", Location = new Point(566, 522), Size = new Size(90, 30) };
            refresh.Click += (s, e) => RefreshReport();

            var close = new Button
            {
                Text = "关闭",
                Location = new Point(666, 522),
                Size = new Size(90, 30),
                DialogResult = DialogResult.OK
            };

            Controls.Add(_text);
            Controls.Add(copy);
            Controls.Add(refresh);
            Controls.Add(close);
            AcceptButton = close;
            CancelButton = close;

            RefreshReport();
        }

        private void RefreshReport()
        {
            Cursor previous = Cursor;
            Cursor = Cursors.WaitCursor;
            try
            {
                OpennessSelfCheck check = OpennessSelfCheck.Run(Application.ExecutablePath);
                _text.Text = check.BuildReport();
            }
            catch (Exception ex)
            {
                _text.Text = "自检失败：" + ex.Message;
            }
            finally
            {
                Cursor = previous;
            }
        }

        private void CopyReport(Button button)
        {
            try
            {
                Clipboard.SetText(_text.Text);
                button.Text = "已复制";
                var timer = new Timer { Interval = 1500 };
                timer.Tick += (s, e) =>
                {
                    timer.Stop();
                    timer.Dispose();
                    if (!button.IsDisposed)
                    {
                        button.Text = "复制诊断信息";
                    }
                };
                timer.Start();
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, "复制失败：" + ex.Message, "Openness 状态自检",
                    MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }
    }
}
