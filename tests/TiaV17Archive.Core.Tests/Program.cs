using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using TiaV17Archive.Core;

namespace TiaV17Archive.Core.Tests
{
    /// <summary>
    /// 不依赖 TIA/Openness 的 P0 快速验证。用控制台退出码表示结果，
    /// 便于在没有测试框架的现场机器上直接运行。
    /// </summary>
    internal static class Program
    {
        private static int _failed;

        private static int Main()
        {
            Run("保留策略：同一目录内每个工程至少保留最新一份", RetentionKeepsNewestPerProject);
            Run("保留策略：最近一次成功归档受保护", RetentionProtectsLastSuccess);
            Run("保留策略：同名工程的 V17/V19 包分开保留", RetentionSeparatesTiaVersions);
            Run("目录规则：展开 {ProjectName} 并包含实际子目录", TargetResolverExpandsPlaceholder);
            Run("配置导入导出：导出文件可重新读取并通过结构校验", TargetsConfigImportRoundTrip);
            Run("未完成队列：持久化、重试时间与成功后移除", PendingStorePersistsAndBacksOff);
            Run("磁盘空间：本地盘可读取；UNC 识别正确", DiskSpaceHelperReadsLocalDrive);
            Run("归档中断标记：写入、读取、清理", InterruptionMarkerRoundTrip);
            Run("状态存储：提供受保护路径与已知目录", StateStoreProvidesCleanupHints);

            Console.WriteLine();
            Console.WriteLine(_failed == 0 ? "ALL TESTS PASSED" : _failed + " TEST(S) FAILED");
            return _failed == 0 ? 0 : 1;
        }

        private static void Run(string name, Action test)
        {
            try
            {
                test();
                Console.WriteLine("[PASS] " + name);
            }
            catch (Exception ex)
            {
                _failed++;
                Console.WriteLine("[FAIL] " + name + "：" + ex.Message);
            }
        }

        private static void RetentionKeepsNewestPerProject()
        {
            using (var temp = new TempDirectory())
            {
                DateTime now = DateTime.Now;
                FileInfo rfOld = NewArchive(temp.Path, "RF-PLC19_20260101_100000_000_100.zap19", now.AddDays(-40));
                NewArchive(temp.Path, "RF-PLC19_20260102_100000_000_101.zap19", now.AddDays(-39));
                NewArchive(temp.Path, "RF-PLC19_20260103_100000_000_102.zap19", now.AddDays(-1));
                FileInfo feOld = NewArchive(temp.Path, "FE-FE005_20260101_100000_000_200.zap19", now.AddDays(-40));
                NewArchive(temp.Path, "FE-FE005_20260102_100000_000_201.zap19", now.AddDays(-39));

                List<FileInfo> expired = ArchiveRetention.SelectExpired(
                    temp.GetFiles(), 30, new HashSet<string>(StringComparer.OrdinalIgnoreCase), now);

                AssertEqual(3, expired.Count, "过期数量");
                AssertTrue(expired.Any(file => file.Name == rfOld.Name), "应删除 RF 的旧包");
                AssertTrue(expired.Any(file => file.Name == feOld.Name), "应删除 FE 的旧包");
                AssertTrue(!expired.Any(file => file.Name.Contains("20260103_100000_000_102")), "不应删除 RF 最新包");
                AssertTrue(!expired.Any(file => file.Name.Contains("20260102_100000_000_201")), "不应删除 FE 最新包");
                AssertEqual("RF-PLC19", ArchiveRetention.GetProjectKey("RF-PLC19_20260101_100000_000_100_2"),
                    "冲突后缀应归入同一工程");
            }
        }

        private static void RetentionProtectsLastSuccess()
        {
            using (var temp = new TempDirectory())
            {
                DateTime now = DateTime.Now;
                FileInfo protectedFile = NewArchive(temp.Path, "RF-PLC19_20260101_100000_000_100.zap19", now.AddDays(-40));
                NewArchive(temp.Path, "RF-PLC19_20260102_100000_000_101.zap19", now.AddDays(-1));

                var protectedPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
                {
                    protectedFile.FullName
                };

                List<FileInfo> expired = ArchiveRetention.SelectExpired(
                    temp.GetFiles(), 30, protectedPaths, now);
                AssertTrue(!expired.Any(file => file.FullName == protectedFile.FullName),
                    "最近一次成功归档不能被清理");
            }
        }

        private static void RetentionSeparatesTiaVersions()
        {
            using (var temp = new TempDirectory())
            {
                DateTime now = DateTime.Now;
                NewArchive(temp.Path, "RF-PLC19_20260101_100000_000_100.zap17", now.AddDays(-40));
                NewArchive(temp.Path, "RF-PLC19_20260102_100000_000_101.zap19", now.AddDays(-1));

                List<FileInfo> expired = ArchiveRetention.SelectExpired(
                    temp.GetFiles(), 30, new HashSet<string>(StringComparer.OrdinalIgnoreCase), now);

                AssertEqual(0, expired.Count, "不同 TIA 版本的最后一份都应保留");
            }
        }

        private static void TargetResolverExpandsPlaceholder()
        {
            using (var temp = new TempDirectory())
            {
                string root = Path.Combine(temp.Path, "backup");
                string lineA = Path.Combine(root, "LineA");
                string lineB = Path.Combine(root, "LineB");
                Directory.CreateDirectory(Path.Combine(lineA, "Proj1"));
                Directory.CreateDirectory(Path.Combine(lineA, "Proj2"));
                Directory.CreateDirectory(Path.Combine(lineB, "Proj3"));

                string json = "{"
                    + "\"version\":1,"
                    + "\"default\":\"" + JsonPath(root) + "\","
                    + "\"rules\":["
                    + "{\"name\":\"byProject\",\"matchType\":\"always\",\"matchValue\":\"\",\"target\":\""
                    + JsonPath(root) + "\\\\{ProjectName}\",\"enabled\":true},"
                    + "{\"name\":\"lineB\",\"matchType\":\"pathContains\",\"matchValue\":\"LineB\",\"target\":\""
                    + JsonPath(lineB) + "\",\"enabled\":true}"
                    + "]}";

                string configPath = Path.Combine(temp.Path, "archive-targets.json");
                File.WriteAllText(configPath, json, new UTF8Encoding(false));

                var resolver = new ArchiveTargetResolver(configPath, root, null);
                List<string> directories = resolver.AllTargetDirectories();

                foreach (string expected in new[]
                {
                    root,
                    lineA,
                    Path.Combine(lineA, "Proj1"),
                    Path.Combine(lineA, "Proj2"),
                    lineB,
                    Path.Combine(lineB, "Proj3")
                })
                {
                    AssertTrue(directories.Contains(expected, StringComparer.OrdinalIgnoreCase),
                        "缺少目录：" + expected);
                }

                AssertTrue(!directories.Contains("{ProjectName}"),
                    "不能返回字面量 {ProjectName}");
            }
        }

        private static void TargetsConfigImportRoundTrip()
        {
            using (var temp = new TempDirectory())
            {
                string backup = Path.Combine(temp.Path, "backup");
                string exportPath = Path.Combine(temp.Path, "archive-targets.json");

                var original = new ArchiveTargetsConfig { Default = backup };
                original.Rules.Add(new ArchiveTargetRule
                {
                    Name = "新规则",
                    MatchType = ArchiveTargetsConfig.MatchTypePathContains,
                    MatchValue = "FE",
                    Target = Path.Combine(backup, "机舱"),
                    Enabled = true
                });
                original.Rules.Add(new ArchiveTargetRule
                {
                    Name = "按工程名分目录",
                    MatchType = ArchiveTargetsConfig.MatchTypeAlways,
                    MatchValue = string.Empty,
                    Target = Path.Combine(backup, "{ProjectName}"),
                    Enabled = true
                });
                original.Save(exportPath);

                string error;
                ArchiveTargetsConfig loaded = ArchiveTargetsConfig.Load(exportPath, out error);
                AssertTrue(loaded != null, "应能读取导出的配置：" + error);
                AssertEqual(original.Default, loaded.Default, "默认目录");
                AssertEqual(2, loaded.Rules.Count, "规则数量");
                AssertEqual("FE", loaded.Rules[0].MatchValue, "规则关键字");
                AssertEqual(ArchiveTargetsConfig.MatchTypeAlways, loaded.Rules[1].MatchType, "匹配方式");
                AssertEqual(0, loaded.ValidateSyntax().Count, "导出配置应通过结构校验");

                string legacyPath = Path.Combine(temp.Path, "legacy.json");
                string legacyJson = "{\"version\":1,\"default\":\"" + JsonPath(backup)
                                    + "\",\"autoFolderByProjectName\":true}";
                File.WriteAllText(legacyPath, legacyJson, new UTF8Encoding(false));
                ArchiveTargetsConfig legacy = ArchiveTargetsConfig.Load(legacyPath, out error);
                AssertTrue(legacy != null, "应能读取旧版配置：" + error);
                AssertTrue(legacy.Rules.Any(rule => rule.MatchType == ArchiveTargetsConfig.MatchTypeAlways),
                    "旧版自动分目录配置导入时应转换为 always 规则");

                string missingPath = Path.Combine(temp.Path, "missing.json");
                ArchiveTargetsConfig missing = ArchiveTargetsConfig.Load(missingPath, out error);
                AssertTrue(missing == null && !string.IsNullOrEmpty(error), "不存在的文件应返回错误");

                string invalidPath = Path.Combine(temp.Path, "invalid.json");
                File.WriteAllText(invalidPath, "{ not json", new UTF8Encoding(false));
                ArchiveTargetsConfig invalid = ArchiveTargetsConfig.Load(invalidPath, out error);
                AssertTrue(invalid == null && !string.IsNullOrEmpty(error), "损坏的 JSON 应返回错误");
            }
        }

        private static void PendingStorePersistsAndBacksOff()
        {
            using (var temp = new TempDirectory())
            {
                string filePath = Path.Combine(temp.Path, "pending-backups.json");
                var store = new PendingBackupStore(filePath, null);
                var info = new PendingProjectInfo
                {
                    ProjectName = "RF-PLC19",
                    ProjectPath = @"D:\proj\RF-PLC19.ap19",
                    PortalMajorVersion = 19,
                    Reason = "未保存",
                    Attempted = false
                };

                DateTime utcNow = DateTime.UtcNow;
                store.RecordFailure(info, "测试", 60, false, utcNow);

                List<PendingBackupItem> snapshot = store.Snapshot();
                AssertEqual(1, snapshot.Count, "入队数量");
                AssertTrue(!snapshot[0].NextRetryUtc.HasValue,
                    "初次未保存入队不应设置重试时间");

                store.MarkAttempt(new[] { info.ProjectPath }, 60, utcNow);
                snapshot = store.Snapshot();
                AssertTrue(snapshot[0].NextRetryUtc.HasValue, "补备尝试后应设置重试时间");

                var reloaded = new PendingBackupStore(filePath, null);
                AssertEqual(1, reloaded.Snapshot().Count, "重启后应恢复队列");

                reloaded.RecordSuccess(info.ProjectPath);
                AssertEqual(0, reloaded.Snapshot().Count, "成功后应移除");

                var reloadedAgain = new PendingBackupStore(filePath, null);
                AssertEqual(0, reloadedAgain.Snapshot().Count, "移除结果应持久化");
            }
        }

        private static void DiskSpaceHelperReadsLocalDrive()
        {
            string systemDirectory = Environment.GetFolderPath(Environment.SpecialFolder.System);
            long? freeBytes = DiskSpaceHelper.GetAvailableBytes(systemDirectory);

            AssertTrue(freeBytes.HasValue && freeBytes.Value > 0, "本地盘可用空间应大于 0");
            AssertTrue(DiskSpaceHelper.IsUncPath(@"\\server\share\dir"), "UNC 路径识别");
            AssertTrue(!DiskSpaceHelper.IsUncPath(@"C:\Backup"), "本地路径不应识别为 UNC");
        }

        private static void InterruptionMarkerRoundTrip()
        {
            using (var temp = new TempDirectory())
            {
                string filePath = Path.Combine(temp.Path, "archive-inprogress.json");
                var marker = new ArchiveInterruptionMarker(filePath, null);
                DateTime utcNow = DateTime.UtcNow;

                marker.Begin(@"D:\backup\pkg.zap17", "FE-FE005", utcNow);

                ArchiveInterruptionData data;
                AssertTrue(marker.TryRead(out data), "应能读取中断标记");
                AssertEqual(@"D:\backup\pkg.zap17", data.ArchiveFilePath, "归档路径");

                marker.End();
                AssertTrue(!marker.TryRead(out data), "正常结束后应清理标记");
            }
        }

        private static void StateStoreProvidesCleanupHints()
        {
            using (var temp = new TempDirectory())
            {
                string filePath = Path.Combine(temp.Path, "archive-state.json");
                var state = new ArchiveStateStore(filePath);
                DateTime utcNow = DateTime.UtcNow;
                string archivePath = @"D:\backup\LineA\FE_20260101_100000_000_1.zap17";

                state.RecordSuccess(@"D:\proj\FE.ap17", "FE", utcNow, utcNow, "user", archivePath);

                AssertTrue(state.GetLastArchivePaths().Contains(archivePath), "应保护最近成功包");
                AssertTrue(state.GetKnownArchiveDirectories().Contains(@"D:\backup\LineA"),
                    "应返回已知归档目录");
            }
        }

        private static FileInfo NewArchive(string directory, string name, DateTime lastWriteTime)
        {
            string path = Path.Combine(directory, name);
            File.WriteAllText(path, "x");
            var file = new FileInfo(path);
            file.LastWriteTime = lastWriteTime;
            return file;
        }

        private static string JsonPath(string path)
        {
            return path.Replace("\\", "\\\\");
        }

        private static void AssertTrue(bool condition, string message)
        {
            if (!condition)
            {
                throw new InvalidOperationException(message);
            }
        }

        private static void AssertEqual<T>(T expected, T actual, string message)
        {
            if (!EqualityComparer<T>.Default.Equals(expected, actual))
            {
                throw new InvalidOperationException(
                    message + "：期望 " + expected + "，实际 " + actual);
            }
        }

        private sealed class TempDirectory : IDisposable
        {
            public TempDirectory()
            {
                Path = System.IO.Path.Combine(
                    System.IO.Path.GetTempPath(),
                    "tia-core-tests-" + Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(Path);
            }

            public string Path { get; private set; }

            public IEnumerable<FileInfo> GetFiles()
            {
                return Directory.GetFiles(Path)
                    .Select(path => new FileInfo(path))
                    .ToList();
            }

            public void Dispose()
            {
                try { Directory.Delete(Path, true); } catch { }
            }
        }
    }
}
