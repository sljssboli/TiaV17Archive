using System;
using System.Collections.Generic;
using System.Drawing;
using System.Windows.Forms;
using TiaV17Archive.Core;

namespace TiaV17Archive.Tray
{
    /// <summary>
    /// 免注销刷新权限：选择要启动的 TIA 版本，随后由 runas 新登录会话启动 TIA 与托盘。
    /// </summary>
    internal sealed class FreshSessionForm : Form
    {
        private readonly ComboBox _versions;

        public FreshSessionLauncher.PortalInstall Selected { get; private set; }

        public FreshSessionForm(List<FreshSessionLauncher.PortalInstall> portals)
        {
            Text = "免注销刷新权限";
            StartPosition = FormStartPosition.CenterScreen;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            MinimizeBox = false;
            ShowInTaskbar = true;
            ClientSize = new Size(560, 300);
            Font = new Font("Microsoft YaHei UI", 9F);

            var title = new Label
            {
                Text = "在当前会话中刷新 Windows 组令牌",
                Font = new Font("Microsoft YaHei UI", 11F, FontStyle.Bold),
                Location = new Point(16, 14),
                AutoSize = true
            };

            var info = new Label
            {
                Text = "Windows 的组成员只在登录时写入登录令牌，重启 TIA / 托盘不会刷新。\r\n"
                       + "本操作会用当前账户新建一个登录会话（需要在随后弹出的黑窗口中输入一次\r\n"
                       + "Windows 密码），并由新会话启动 TIA 与托盘，新令牌才会包含 Openness 组。\r\n\r\n"
                       + "注意：请先保存并关闭所有 TIA Portal 窗口。本工具不会替你关闭 TIA。",
                Location = new Point(16, 46),
                Size = new Size(528, 100),
                ForeColor = Color.FromArgb(0, 90, 158)
            };

            var versionLabel = new Label
            {
                Text = "要启动的 TIA 版本：",
                Location = new Point(16, 158),
                AutoSize = true
            };

            _versions = new ComboBox
            {
                DropDownStyle = ComboBoxStyle.DropDownList,
                Location = new Point(150, 154),
                Size = new Size(260, 25)
            };
            _versions.Items.AddRange(portals.ToArray());
            if (_versions.Items.Count > 0)
            {
                _versions.SelectedIndex = _versions.Items.Count - 1;
            }

            var hint = new Label
            {
                Text = "继续后会打开 cmd 窗口并停留在密码提示；输入密码并回车即可。\r\n"
                       + "当前托盘会自动退出，由新会话中的托盘接管。",
                Location = new Point(16, 196),
                Size = new Size(528, 44),
                ForeColor = Color.DimGray
            };

            var ok = new Button { Text = "继续", Location = new Point(356, 256), Size = new Size(90, 30), DialogResult = DialogResult.OK };
            var cancel = new Button { Text = "取消", Location = new Point(456, 256), Size = new Size(90, 30), DialogResult = DialogResult.Cancel };

            Controls.Add(title);
            Controls.Add(info);
            Controls.Add(versionLabel);
            Controls.Add(_versions);
            Controls.Add(hint);
            Controls.Add(ok);
            Controls.Add(cancel);

            AcceptButton = ok;
            CancelButton = cancel;

            ok.Click += (s, e) =>
            {
                if (_versions.SelectedItem == null)
                {
                    DialogResult = DialogResult.None;
                    return;
                }

                Selected = (FreshSessionLauncher.PortalInstall)_versions.SelectedItem;
            };
        }
    }
}
