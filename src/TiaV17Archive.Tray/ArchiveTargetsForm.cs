using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Windows.Forms;
using TiaV17Archive.Core;

namespace TiaV17Archive.Tray
{
    /// <summary>
    /// 归档目录设置（需求文档 §9 扩展 + 追加需求）：
    /// 支持"按工程名自动建子目录"以及按线体/路径关键字自定义目录，保存后立即生效。
    /// </summary>
    internal sealed class ArchiveTargetsForm : Form
    {
        private sealed class MatchTypeOption
        {
            public string Value { get; set; }
            public string Text { get; set; }

            public override string ToString()
            {
                return Text;
            }
        }

        private static readonly MatchTypeOption[] MatchTypeOptions =
        {
            new MatchTypeOption { Value = ArchiveTargetsConfig.MatchTypePathContains, Text = "路径包含（pathContains）" },
            new MatchTypeOption { Value = ArchiveTargetsConfig.MatchTypeNameStartsWith, Text = "名称前缀（nameStartsWith）" },
            new MatchTypeOption { Value = ArchiveTargetsConfig.MatchTypeRegex, Text = "正则匹配（regex）" },
            new MatchTypeOption { Value = ArchiveTargetsConfig.MatchTypeAlways, Text = "总是匹配（always）" }
        };

        private readonly ArchiveTargetResolver _resolver;
        private readonly Logger _log;

        private readonly TextBox _defaultBox = new TextBox();
        private readonly CheckBox _autoFolder = new CheckBox();
        private readonly DataGridView _grid = new DataGridView();
        private readonly Label _hint = new Label();

        public ArchiveTargetsForm(ArchiveTargetResolver resolver, Logger log)
        {
            _resolver = resolver;
            _log = log;

            Text = "归档目录设置";
            StartPosition = FormStartPosition.CenterScreen;
            ClientSize = new Size(980, 600);
            MinimumSize = new Size(860, 520);
            Font = new Font("Microsoft YaHei UI", 9F);

            var defaultLabel = new Label
            {
                Text = "默认归档目录：",
                Location = new Point(12, 15),
                AutoSize = true
            };

            _defaultBox.Location = new Point(12, 40);
            _defaultBox.Size = new Size(820, 25);
            _defaultBox.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;

            var browseButton = new Button
            {
                Text = "浏览…",
                Location = new Point(845, 38),
                Size = new Size(120, 28),
                Anchor = AnchorStyles.Top | AnchorStyles.Right
            };
            browseButton.Click += (s, e) => BrowseInto(_defaultBox);

            var autoRuleButton = new Button
            {
                Text = "添加「按工程名分目录」规则",
                Location = new Point(12, 72),
                Size = new Size(220, 28)
            };
            autoRuleButton.Click += (s, e) => AddProjectFolderRule();

            var exampleHint = new Label
            {
                Text = "示例：① 名称前缀 nameStartsWith + RF → E:\\Backup\\后地板    ② 名称前缀 nameStartsWith + FE → E:\\Backup\\机舱    ③ 路径包含 pathContains + 奇瑞AGK → E:\\Backup\\AGK    ④ 总是匹配 always + 留空 → D:\\TIA_AutoBackup\\{ProjectName}",
                Location = new Point(244, 72),
                Size = new Size(720, 24),
                ForeColor = Color.DimGray,
                AutoEllipsis = true
            };

            var ruleLabel = new Label
            {
                Text = "自定义匹配规则（按顺序，首个命中生效；匹配对象为工程完整路径，优先级高于自动分目录）：",
                Location = new Point(12, 104),
                AutoSize = true
            };

            _grid.Location = new Point(12, 128);
            _grid.Size = new Size(953, 300);
            _grid.Anchor = AnchorStyles.Top | AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right;
            _grid.AllowUserToAddRows = false;
            _grid.AllowUserToDeleteRows = false;
            _grid.RowHeadersVisible = false;
            _grid.SelectionMode = DataGridViewSelectionMode.FullRowSelect;
            _grid.MultiSelect = false;
            _grid.AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill;
            _grid.EditMode = DataGridViewEditMode.EditOnEnter;

            _grid.Columns.Add(new DataGridViewCheckBoxColumn
            {
                Name = "colEnabled",
                HeaderText = "启用",
                FillWeight = 8,
                TrueValue = true,
                FalseValue = false
            });
            _grid.Columns.Add(new DataGridViewTextBoxColumn { Name = "colName", HeaderText = "规则名", FillWeight = 16 });
            _grid.Columns.Add(new DataGridViewComboBoxColumn
            {
                Name = "colMatchType",
                HeaderText = "匹配方式",
                FillWeight = 20,
                FlatStyle = FlatStyle.Flat,
                DataSource = MatchTypeOptions,
                DisplayMember = "Text",
                ValueMember = "Value"
            });
            _grid.Columns.Add(new DataGridViewTextBoxColumn { Name = "colMatchValue", HeaderText = "关键字 / 正则", FillWeight = 22 });
            _grid.Columns.Add(new DataGridViewTextBoxColumn { Name = "colTarget", HeaderText = "归档目录", FillWeight = 34 });
            _grid.Columns["colMatchType"].ToolTipText =
                "路径包含：工程完整路径中出现该关键字即命中；名称前缀：工程名（不含扩展名）以该关键字开头；正则匹配：按正则表达式匹配工程完整路径；总是匹配：命中所有工程（通常配合 {ProjectName}）。";

            int buttonTop = 440;
            var addButton = MakeButton("新增规则", 12, buttonTop, 100);
            addButton.Click += (s, e) => AddRow(new ArchiveTargetRule { Name = MakeUniqueRuleName("新规则") });

            var removeButton = MakeButton("删除", 120, buttonTop, 80);
            removeButton.Click += (s, e) => RemoveSelected();

            var upButton = MakeButton("上移", 208, buttonTop, 80);
            upButton.Click += (s, e) => MoveSelected(-1);

            var downButton = MakeButton("下移", 296, buttonTop, 80);
            downButton.Click += (s, e) => MoveSelected(1);

            var browseTargetButton = MakeButton("选择目录", 384, buttonTop, 100);
            browseTargetButton.Click += (s, e) => BrowseSelectedTarget();

            var testButton = MakeButton("测试匹配", 492, buttonTop, 100);
            testButton.Click += (s, e) => TestMatch();

            var importButton = MakeButton("导入配置…", 740, buttonTop, 105);
            importButton.Anchor = AnchorStyles.Top | AnchorStyles.Right;
            importButton.Click += (s, e) => ImportConfig();

            var exportButton = MakeButton("导出配置…", 855, buttonTop, 105);
            exportButton.Anchor = AnchorStyles.Top | AnchorStyles.Right;
            exportButton.Click += (s, e) => ExportConfig();

            _hint.Location = new Point(12, buttonTop + 38);
            _hint.Size = new Size(953, 40);
            _hint.ForeColor = Color.DimGray;
            _hint.Text = "提示：规则按列表顺序依次判断，先命中先生效。归档日志会记录命中的规则名，便于追溯。";

            var saveButton = new Button
            {
                Text = "保存",
                Location = new Point(745, 540),
                Size = new Size(105, 32),
                Anchor = AnchorStyles.Bottom | AnchorStyles.Right
            };
            saveButton.Click += (s, e) => SaveAndClose();

            var cancelButton = new Button
            {
                Text = "取消",
                Location = new Point(860, 540),
                Size = new Size(105, 32),
                Anchor = AnchorStyles.Bottom | AnchorStyles.Right
            };
            cancelButton.Click += (s, e) => Close();

            Controls.Add(defaultLabel);
            Controls.Add(_defaultBox);
            Controls.Add(browseButton);
            Controls.Add(autoRuleButton);
            Controls.Add(exampleHint);
            Controls.Add(ruleLabel);
            Controls.Add(_grid);
            Controls.Add(addButton);
            Controls.Add(removeButton);
            Controls.Add(upButton);
            Controls.Add(downButton);
            Controls.Add(browseTargetButton);
            Controls.Add(testButton);
            Controls.Add(importButton);
            Controls.Add(exportButton);
            Controls.Add(_hint);
            Controls.Add(saveButton);
            Controls.Add(cancelButton);

            LoadFromResolver();
        }

        private static Button MakeButton(string text, int left, int top, int width)
        {
            return new Button { Text = text, Location = new Point(left, top), Size = new Size(width, 30) };
        }

        private void LoadFromResolver()
        {
            PopulateConfig(_resolver.Config);
        }

        private void PopulateConfig(ArchiveTargetsConfig config)
        {
            if (config == null)
            {
                return;
            }

            _defaultBox.Text = config.Default ?? string.Empty;

            _grid.Rows.Clear();
            if (config.Rules != null)
            {
                foreach (ArchiveTargetRule rule in config.Rules)
                {
                    AddRow(rule);
                }
            }
        }

        private void AddRow(ArchiveTargetRule rule)
        {
            int index = _grid.Rows.Add(
                rule.Enabled,
                rule.Name,
                NormalizeMatchType(rule.MatchType),
                rule.MatchValue,
                rule.Target);

            _grid.CurrentCell = _grid.Rows[index].Cells["colName"];
        }

        private static string NormalizeMatchType(string matchType)
        {
            foreach (MatchTypeOption option in MatchTypeOptions)
            {
                if (string.Equals(option.Value, matchType, StringComparison.OrdinalIgnoreCase))
                {
                    return option.Value;
                }
            }

            return ArchiveTargetsConfig.MatchTypePathContains;
        }

        private string MakeUniqueRuleName(string baseName)
        {
            var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (DataGridViewRow row in _grid.Rows)
            {
                if (row.IsNewRow)
                {
                    continue;
                }

                string name = Convert.ToString(row.Cells["colName"].Value);
                if (!string.IsNullOrWhiteSpace(name))
                {
                    used.Add(name.Trim());
                }
            }

            if (!used.Contains(baseName))
            {
                return baseName;
            }

            for (int i = 2; ; i++)
            {
                string candidate = baseName + " " + i;
                if (!used.Contains(candidate))
                {
                    return candidate;
                }
            }
        }

        private void AddProjectFolderRule()
        {
            string baseDirectory = string.IsNullOrWhiteSpace(_defaultBox.Text)
                ? @"D:\TIA_AutoBackup"
                : _defaultBox.Text.Trim();

            AddRow(new ArchiveTargetRule
            {
                Name = MakeUniqueRuleName("按工程名分目录"),
                MatchType = ArchiveTargetsConfig.MatchTypeAlways,
                MatchValue = string.Empty,
                Target = System.IO.Path.Combine(baseDirectory, "{ProjectName}"),
                Enabled = true
            });
        }

        private void RemoveSelected()
        {
            if (_grid.CurrentRow == null)
            {
                return;
            }

            _grid.Rows.Remove(_grid.CurrentRow);
        }

        private void MoveSelected(int delta)
        {
            if (_grid.CurrentRow == null)
            {
                return;
            }

            int index = _grid.CurrentRow.Index;
            int target = index + delta;
            if (target < 0 || target >= _grid.Rows.Count)
            {
                return;
            }

            _grid.Rows.Insert(target, _grid.Rows[index].Clone());
            _grid.Rows.RemoveAt(index > target ? index + 1 : index);
            _grid.CurrentCell = _grid.Rows[target].Cells["colName"];
        }

        private void BrowseInto(TextBox box)
        {
            using (var dialog = new FolderBrowserDialog())
            {
                dialog.Description = "选择归档目录";
                string start = FindExistingDirectory(box.Text);
                if (start != null)
                {
                    dialog.SelectedPath = start;
                }

                if (dialog.ShowDialog(this) == DialogResult.OK)
                {
                    box.Text = dialog.SelectedPath;
                }
            }
        }

        private void BrowseSelectedTarget()
        {
            if (_grid.CurrentRow == null)
            {
                return;
            }

            using (var dialog = new FolderBrowserDialog())
            {
                dialog.Description = "选择该规则的归档目录";
                string current = Convert.ToString(_grid.CurrentRow.Cells["colTarget"].Value);
                string defaultDirectory = (_defaultBox.Text ?? string.Empty).Trim();

                // 优先当前规则目录（含上级），否则从"默认归档目录"开始，避免每次都从头浏览。
                string start = FindExistingDirectory(current) ?? FindExistingDirectory(defaultDirectory);
                if (start != null)
                {
                    dialog.SelectedPath = start;
                }

                if (dialog.ShowDialog(this) == DialogResult.OK)
                {
                    _grid.CurrentRow.Cells["colTarget"].Value = dialog.SelectedPath;
                }
            }
        }

        /// <summary>沿父目录向上找到第一个存在的目录；都不存在时返回 null。</summary>
        private static string FindExistingDirectory(string path)
        {
            string current = path;
            while (!string.IsNullOrWhiteSpace(current))
            {
                if (Directory.Exists(current))
                {
                    return current;
                }

                try
                {
                    current = Path.GetDirectoryName(current);
                }
                catch
                {
                    return null;
                }
            }

            return null;
        }

        private ArchiveTargetsConfig BuildConfigFromGrid()
        {
            var config = new ArchiveTargetsConfig
            {
                Version = 1,
                Default = (_defaultBox.Text ?? string.Empty).Trim(),
                AutoFolderByProjectName = false
            };

            foreach (DataGridViewRow row in _grid.Rows)
            {
                if (row.IsNewRow)
                {
                    continue;
                }

                config.Rules.Add(new ArchiveTargetRule
                {
                    Enabled = Convert.ToBoolean(row.Cells["colEnabled"].Value ?? false),
                    Name = Convert.ToString(row.Cells["colName"].Value),
                    MatchType = Convert.ToString(row.Cells["colMatchType"].Value),
                    MatchValue = Convert.ToString(row.Cells["colMatchValue"].Value),
                    Target = Convert.ToString(row.Cells["colTarget"].Value)
                });
            }

            return config;
        }

        private void TestMatch()
        {
            ArchiveTargetsConfig draft = BuildConfigFromGrid();

            try
            {
                List<string> warnings;
                List<OpenProjectInfo> projects = TiaInstanceProbe.GetOpenProjects(out warnings);

                if (projects.Count == 0)
                {
                    string message = "当前没有打开工程的 TIA 实例。";
                    if (warnings.Count > 0)
                    {
                        message += Environment.NewLine + string.Join(Environment.NewLine, warnings.ToArray());
                    }

                    MessageBox.Show(this, message, "测试匹配", MessageBoxButtons.OK, MessageBoxIcon.Information);
                    return;
                }

                var lines = new List<string>();
                foreach (OpenProjectInfo project in projects)
                {
                    // 预览用工程文件名（去扩展名）代表工程名。
                    string projectName = Path.GetFileNameWithoutExtension(project.ProjectFilePath);
                    TargetResolution resolution = ArchiveTargetResolver.Resolve(
                        draft, project.ProjectFilePath, projectName, draft.Default, null);

                    lines.Add(string.Format("TIA V{0}  PID {1}", project.PortalMajorVersion, project.ProcessId));
                    lines.Add("  工程路径：" + project.ProjectFilePath);
                    lines.Add("  命中结果：" + (resolution.Matched ? "「" + resolution.RuleName + "」" : "未命中，使用默认目录"));
                    lines.Add("  归档目录：" + resolution.Target);
                    lines.Add(string.Empty);
                }

                MessageBox.Show(this, string.Join(Environment.NewLine, lines.ToArray()),
                    "测试匹配（未保存的草稿，工程名按文件名预览）",
                    MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, "测试匹配失败：" + ex.Message, "测试匹配",
                    MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }

        private void ImportConfig()
        {
            using (var dialog = new OpenFileDialog())
            {
                dialog.Title = "导入归档目录配置";
                dialog.Filter = "归档目录配置 (*.json)|*.json|所有文件 (*.*)|*.*";
                dialog.CheckFileExists = true;
                dialog.Multiselect = false;
                dialog.RestoreDirectory = true;

                if (dialog.ShowDialog(this) != DialogResult.OK)
                {
                    return;
                }

                string error;
                ArchiveTargetsConfig config = ArchiveTargetsConfig.Load(dialog.FileName, out error);
                if (config == null)
                {
                    _log.Warn("导入归档目录配置失败：" + error);
                    MessageBox.Show(this, "导入失败：" + (error ?? "无法读取配置文件"), "导入归档目录配置",
                        MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    return;
                }

                if (string.IsNullOrWhiteSpace(config.Default)
                    && (config.Rules == null || config.Rules.Count == 0))
                {
                    MessageBox.Show(this, "导入失败：文件不是有效的归档目录配置（缺少 default 和 rules）。",
                        "导入归档目录配置", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    return;
                }

                List<string> errors = config.ValidateSyntax();
                if (errors.Count > 0)
                {
                    MessageBox.Show(this,
                        "导入失败：配置未通过校验：" + Environment.NewLine
                        + string.Join(Environment.NewLine, errors.ToArray()),
                        "导入归档目录配置", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    return;
                }

                PopulateConfig(config);
                _hint.Text = "已导入配置：" + Path.GetFileName(dialog.FileName) + "（" + config.Rules.Count
                             + " 条规则，默认目录 " + config.Default + "）。点击「保存」后生效。";
                _log.Info("已导入归档目录配置到界面（尚未保存）：" + dialog.FileName + "，默认目录 " + config.Default
                          + "，规则 " + config.Rules.Count + " 条");
            }
        }

        private void ExportConfig()
        {
            ArchiveTargetsConfig config = BuildConfigFromGrid();

            List<string> errors = config.ValidateSyntax();
            if (errors.Count > 0)
            {
                MessageBox.Show(this,
                    "导出失败：配置未通过校验：" + Environment.NewLine
                    + string.Join(Environment.NewLine, errors.ToArray()),
                    "导出归档目录配置", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            using (var dialog = new SaveFileDialog())
            {
                dialog.Title = "导出归档目录配置";
                dialog.Filter = "归档目录配置 (*.json)|*.json|所有文件 (*.*)|*.*";
                dialog.DefaultExt = "json";
                dialog.AddExtension = true;
                dialog.FileName = "archive-targets.json";
                dialog.OverwritePrompt = true;
                dialog.RestoreDirectory = true;

                if (dialog.ShowDialog(this) != DialogResult.OK)
                {
                    return;
                }

                if (IsSamePath(dialog.FileName, _resolver.FilePath))
                {
                    MessageBox.Show(this,
                        "不能直接覆盖当前正在使用的配置文件。\r\n请导出到其他位置，或点击「保存」应用当前配置。",
                        "导出归档目录配置", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    return;
                }

                try
                {
                    config.Save(dialog.FileName);
                    _hint.Text = "已导出配置：" + dialog.FileName + "（" + config.Rules.Count + " 条规则）。";
                    _log.Info("已导出归档目录配置：" + dialog.FileName + "，默认目录 " + config.Default
                              + "，规则 " + config.Rules.Count + " 条");
                    MessageBox.Show(this, "已导出配置：" + dialog.FileName, "导出归档目录配置",
                        MessageBoxButtons.OK, MessageBoxIcon.Information);
                }
                catch (Exception ex)
                {
                    _log.Error("导出归档目录配置失败", ex);
                    MessageBox.Show(this, "导出失败：" + ex.Message, "导出归档目录配置",
                        MessageBoxButtons.OK, MessageBoxIcon.Error);
                }
            }
        }

        private static bool IsSamePath(string left, string right)
        {
            try
            {
                return string.Equals(
                    Path.GetFullPath(left).TrimEnd(Path.DirectorySeparatorChar),
                    Path.GetFullPath(right).TrimEnd(Path.DirectorySeparatorChar),
                    StringComparison.OrdinalIgnoreCase);
            }
            catch
            {
                return false;
            }
        }

        private void SaveAndClose()
        {
            ArchiveTargetsConfig config = BuildConfigFromGrid();

            try
            {
                List<string> errors = config.Validate();
                if (errors.Count > 0)
                {
                    MessageBox.Show(this, "配置未通过校验：" + Environment.NewLine + string.Join(Environment.NewLine, errors.ToArray()),
                        "保存失败", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    return;
                }

                _resolver.Replace(config);
                _log.Info("归档目录配置已更新：" + _resolver.FilePath + "，默认目录 " + config.Default
                          + "，规则 " + config.Rules.Count + " 条，按工程名分目录=" + config.IsAutoFolderEnabled);
                DialogResult = DialogResult.OK;
                Close();
            }
            catch (Exception ex)
            {
                _log.Error("保存归档目录配置失败", ex);
                MessageBox.Show(this, "保存失败：" + ex.Message, "保存失败",
                    MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }
    }
}
