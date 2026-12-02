using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;

namespace TiaV17Archive.Core
{
    /// <summary>一个已安装的 Openness 版本。</summary>
    public sealed class OpennessVersion
    {
        public int Major { get; set; }
        public Version AssemblyVersion { get; set; }
        public string Directory { get; set; }
        public string EngineeringDllPath { get; set; }

        public override string ToString()
        {
            return "V" + Major + " (" + AssemblyVersion + ")";
        }
    }

    /// <summary>
    /// 发现本机已安装的 Openness 版本。每个主版本取一份 Siemens.Engineering.dll，
    /// 优先使用与主版本号匹配的 Portal 安装目录。
    /// </summary>
    public static class OpennessVersionCatalog
    {
        private static readonly string[] DefaultRoots =
        {
            @"C:\Program Files\Siemens\Automation",
            @"C:\Program Files\Siemens",
            @"C:\Program Files (x86)\Siemens\Automation",
            @"C:\Program Files (x86)\Siemens"
        };

        private static readonly object CacheGate = new object();
        private static List<OpennessVersion> _cache;

        /// <summary>发现本机已安装的 Openness 版本（结果缓存，避免每轮重复扫描磁盘）。</summary>
        public static List<OpennessVersion> Discover(IEnumerable<string> additionalRoots = null)
        {
            return Discover(false, additionalRoots);
        }

        public static List<OpennessVersion> Discover(bool refresh, IEnumerable<string> additionalRoots = null)
        {
            lock (CacheGate)
            {
                if (_cache != null && !refresh)
                {
                    return new List<OpennessVersion>(_cache);
                }

                _cache = DiscoverCore(additionalRoots);
                return new List<OpennessVersion>(_cache);
            }
        }

        private static List<OpennessVersion> DiscoverCore(IEnumerable<string> additionalRoots)
        {
            var roots = new List<string>(DefaultRoots);
            if (additionalRoots != null)
            {
                roots.AddRange(additionalRoots.Where(r => !string.IsNullOrWhiteSpace(r)));
            }

            var byMajor = new Dictionary<int, OpennessVersion>();

            foreach (string root in roots.Distinct(StringComparer.OrdinalIgnoreCase))
            {
                if (!Directory.Exists(root))
                {
                    continue;
                }

                IEnumerable<string> candidates;
                try
                {
                    candidates = Directory.GetFiles(root, "Siemens.Engineering.dll", SearchOption.AllDirectories);
                }
                catch
                {
                    continue;
                }

                foreach (string candidate in candidates)
                {
                    OpennessVersion version = TryRead(candidate);
                    if (version == null)
                    {
                        continue;
                    }

                    OpennessVersion existing;
                    if (!byMajor.TryGetValue(version.Major, out existing))
                    {
                        byMajor[version.Major] = version;
                        continue;
                    }

                    // 优先选择路径中含 "Portal V{主版本}" 的那份；同等条件取更高程序集版本。
                    bool candidatePreferred = PreferCandidate(version, existing);
                    if (candidatePreferred)
                    {
                        byMajor[version.Major] = version;
                    }
                }
            }

            return byMajor.Values.OrderBy(v => v.Major).ToList();
        }

        private static bool PreferCandidate(OpennessVersion candidate, OpennessVersion existing)
        {
            bool candidateMatchedDir = IsPortalFolderForMajor(candidate, candidate.Major);
            bool existingMatchedDir = IsPortalFolderForMajor(existing, existing.Major);

            if (candidateMatchedDir != existingMatchedDir)
            {
                return candidateMatchedDir;
            }

            return candidate.AssemblyVersion > existing.AssemblyVersion;
        }

        private static bool IsPortalFolderForMajor(OpennessVersion version, int major)
        {
            string directory = version.Directory ?? string.Empty;
            return directory.IndexOf("Portal V" + major, StringComparison.OrdinalIgnoreCase) >= 0;
        }

        private static OpennessVersion TryRead(string dllPath)
        {
            try
            {
                AssemblyName name = AssemblyName.GetAssemblyName(dllPath);
                if (name.Version == null)
                {
                    return null;
                }

                if (!string.Equals(name.Name, "Siemens.Engineering", StringComparison.OrdinalIgnoreCase))
                {
                    return null;
                }

                return new OpennessVersion
                {
                    Major = name.Version.Major,
                    AssemblyVersion = name.Version,
                    Directory = Path.GetDirectoryName(dllPath),
                    EngineeringDllPath = dllPath
                };
            }
            catch
            {
                return null;
            }
        }
    }
}
