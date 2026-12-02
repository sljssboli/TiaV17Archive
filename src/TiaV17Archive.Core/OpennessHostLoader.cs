using System;
using System.IO;
using System.Reflection;

namespace TiaV17Archive.Core
{
    /// <summary>在独立 AppDomain 中创建指定版本的 Openness 宿主。</summary>
    public static class OpennessHostLoader
    {
        private const string HostAssemblyName = "TiaV17Archive.Host";
        private const string HostTypeName = "TiaV17Archive.Host.OpennessHost";

        public static IOpennessHost Create(OpennessVersion version)
        {
            if (version == null)
            {
                throw new ArgumentNullException("version");
            }

            var setup = new AppDomainSetup
            {
                ApplicationBase = Path.GetDirectoryName(typeof(OpennessHostLoader).Assembly.Location),
                ApplicationName = HostAssemblyName + "_V" + version.Major
            };

            AppDomain domain = AppDomain.CreateDomain(
                HostAssemblyName + "_V" + version.Major + "_" + Guid.NewGuid().ToString("N"),
                null,
                setup);

            try
            {
                var host = (IOpennessHost)domain.CreateInstanceAndUnwrap(
                    HostAssemblyName,
                    HostTypeName,
                    false,
                    BindingFlags.Default,
                    null,
                    null,
                    null,
                    null);

                // 必须在访问任何西门子类型之前设置解析目录。
                host.Initialize(version.Directory);
                return new HostLease(domain, host);
            }
            catch
            {
                TryUnload(domain);
                throw;
            }
        }

        private static void TryUnload(AppDomain domain)
        {
            try
            {
                AppDomain.Unload(domain);
            }
            catch
            {
            }
        }

        /// <summary>把宿主和它的 AppDomain 绑在一起，Dispose 时一起卸载。</summary>
        private sealed class HostLease : IOpennessHost
        {
            private readonly AppDomain _domain;
            private readonly IOpennessHost _host;
            private bool _disposed;

            public HostLease(AppDomain domain, IOpennessHost host)
            {
                _domain = domain;
                _host = host;
            }

            public void Initialize(string siemensDirectory)
            {
                _host.Initialize(siemensDirectory);
            }

            public TiaProcessInfo[] GetProcesses()
            {
                return _host.GetProcesses();
            }

            public string Attach(int processId)
            {
                return _host.Attach(processId);
            }

            public ProjectSnapshot ReadProject()
            {
                return _host.ReadProject();
            }

            public bool? ReadModified()
            {
                return _host.ReadModified();
            }

            public ArchiveCallInfo Archive(string targetDirectory, string targetName, string archiveMode)
            {
                return _host.Archive(targetDirectory, targetName, archiveMode);
            }

            public void Detach()
            {
                _host.Detach();
            }

            public void Dispose()
            {
                if (_disposed)
                {
                    return;
                }
                _disposed = true;

                try { _host.Detach(); } catch { }
                try { _host.Dispose(); } catch { }
                TryUnload(_domain);
            }
        }
    }
}
