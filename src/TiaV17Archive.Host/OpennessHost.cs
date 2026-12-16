using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using TiaV17Archive.Core;

namespace TiaV17Archive.Host
{
    /// <summary>
    /// 在独立 AppDomain 中运行的 Openness 宿主。
    /// 全部通过反射调用 Siemens.Engineering，因此同一份程序集可服务 V14–V19 等任意版本，
    /// 不存在强名称版本绑定问题。
    /// </summary>
    public sealed class OpennessHost : MarshalByRefObject, IOpennessHost
    {
        private string _siemensDirectory;

        private Assembly _engineering;
        private Type _tiaPortalType;
        private Type _archivationModeType;

        private object _portal;
        private object _project;
        private string _expectedProjectPath;

        public override object InitializeLifetimeService()
        {
            return null;
        }

        public void Initialize(string siemensDirectory)
        {
            _siemensDirectory = siemensDirectory;

            AppDomain.CurrentDomain.AssemblyResolve -= ResolveAssembly;
            AppDomain.CurrentDomain.AssemblyResolve += ResolveAssembly;

            string dll = Path.Combine(siemensDirectory, "Siemens.Engineering.dll");
            if (!File.Exists(dll))
            {
                throw new FileNotFoundException("找不到 Siemens.Engineering.dll", dll);
            }

            _engineering = Assembly.LoadFrom(dll);
            _tiaPortalType = _engineering.GetType("Siemens.Engineering.TiaPortal", true);
            _archivationModeType = FindArchivationModeType(_engineering);
        }

        private Assembly ResolveAssembly(object sender, ResolveEventArgs args)
        {
            if (string.IsNullOrEmpty(_siemensDirectory))
            {
                return null;
            }

            try
            {
                string simpleName = new AssemblyName(args.Name).Name;
                string candidate = Path.Combine(_siemensDirectory, simpleName + ".dll");
                if (File.Exists(candidate))
                {
                    return Assembly.LoadFrom(candidate);
                }
            }
            catch
            {
            }

            return null;
        }

        private static Type FindArchivationModeType(Assembly engineering)
        {
            Type direct = engineering.GetType("Siemens.Engineering.ProjectArchivationMode", false);
            if (direct != null)
            {
                return direct;
            }

            // 兼容旧版本：直接从 Archive 方法参数上取枚举类型。
            Type projectType = engineering.GetType("Siemens.Engineering.Project", false);
            if (projectType == null)
            {
                return null;
            }

            foreach (MethodInfo method in projectType.GetMethods())
            {
                if (!string.Equals(method.Name, "Archive", StringComparison.Ordinal))
                {
                    continue;
                }

                ParameterInfo[] parameters = method.GetParameters();
                if (parameters.Length == 3 && parameters[2].ParameterType.IsEnum)
                {
                    return parameters[2].ParameterType;
                }
            }

            return null;
        }

        public TiaProcessInfo[] GetProcesses()
        {
            EnsureInitialized();

            int major = _engineering.GetName().Version.Major;
            var result = new List<TiaProcessInfo>();

            IList processes = (IList)_tiaPortalType.GetMethod("GetProcesses", Type.EmptyTypes).Invoke(null, null);

            foreach (object process in processes)
            {
                var info = new TiaProcessInfo
                {
                    Id = Convert.ToInt32(GetProperty(process, "Id")),
                    PortalMajorVersion = major,
                    HasUserInterface = string.Equals(
                        Convert.ToString(GetProperty(process, "Mode")), "WithUserInterface", StringComparison.Ordinal),
                    ProjectFilePath = SafePath(GetProperty(process, "ProjectPath") as FileInfo),
                    ExecutablePath = SafePath(GetProperty(process, "Path") as FileInfo)
                };

                result.Add(info);
            }

            return result.ToArray();
        }

        public string Attach(int processId)
        {
            EnsureInitialized();

            try
            {
                IList processes = (IList)_tiaPortalType.GetMethod("GetProcesses", Type.EmptyTypes).Invoke(null, null);
                object target = null;

                foreach (object process in processes)
                {
                    if (Convert.ToInt32(GetProperty(process, "Id")) == processId)
                    {
                        target = process;
                        break;
                    }
                }

                if (target == null)
                {
                    return "OTHER|找不到 PID " + processId;
                }

                _expectedProjectPath = SafePath(GetProperty(target, "ProjectPath") as FileInfo);
                _portal = Invoke(target, "Attach");
                return null;
            }
            catch (Exception ex)
            {
                Exception inner = Unwrap(ex);
                string typeName = inner.GetType().Name;

                if (typeName.IndexOf("SecurityException", StringComparison.Ordinal) >= 0)
                {
                    return "DENIED|" + inner.Message;
                }

                if (typeName.IndexOf("UserAbort", StringComparison.Ordinal) >= 0)
                {
                    return "ABORT|" + inner.Message;
                }

                return "OTHER|" + typeName + ": " + inner.Message;
            }
        }

        public ProjectSnapshot ReadProject()
        {
            EnsureInitialized();

            if (_portal == null)
            {
                return new ProjectSnapshot { Error = "尚未 Attach" };
            }

            try
            {
                object projects = GetProperty(_portal, "Projects");
                int count = Convert.ToInt32(GetProperty(projects, "Count"));

                if (count == 0)
                {
                    return new ProjectSnapshot { NoOpenProject = true, Error = "实例未打开任何工程" };
                }

                object project = LocateProject(projects, count);
                if (project == null)
                {
                    return new ProjectSnapshot { Error = "无法唯一确定目标工程（打开 " + count + " 个工程且路径不唯一）" };
                }

                _project = project;

                bool? modified = null;
                string modifiedError = null;
                try
                {
                    modified = Convert.ToBoolean(GetProperty(project, "IsModified"));
                }
                catch (Exception ex)
                {
                    modifiedError = Unwrap(ex).Message;
                }

                return new ProjectSnapshot
                {
                    Name = Convert.ToString(GetProperty(project, "Name")),
                    FilePath = SafePath(GetProperty(project, "Path") as FileInfo),
                    Version = Convert.ToString(GetProperty(project, "Version")),
                    IsModified = modified,
                    LastModifiedUtc = ReadDateTime(project, "LastModified"),
                    LastModifiedBy = ReadString(project, "LastModifiedBy"),
                    Error = modifiedError
                };
            }
            catch (Exception ex)
            {
                Exception inner = Unwrap(ex);
                return new ProjectSnapshot { Error = inner.GetType().Name + ": " + inner.Message };
            }
        }

        private object LocateProject(object projects, int count)
        {
            object first = GetIndexer(projects, 0);

            if (count == 1)
            {
                return first;
            }

            if (string.IsNullOrEmpty(_expectedProjectPath))
            {
                return null;
            }

            string wanted = NormalizePath(_expectedProjectPath);
            object match = null;

            for (int i = 0; i < count; i++)
            {
                object candidate = GetIndexer(projects, i);
                string path = SafePath(GetProperty(candidate, "Path") as FileInfo);

                if (path != null && string.Equals(NormalizePath(path), wanted, StringComparison.OrdinalIgnoreCase))
                {
                    if (match != null)
                    {
                        return null; // 多个同名路径，无法唯一确定。
                    }

                    match = candidate;
                }
            }

            return match;
        }

        public bool? ReadModified()
        {
            if (_project == null)
            {
                return null;
            }

            try
            {
                return Convert.ToBoolean(GetProperty(_project, "IsModified"));
            }
            catch
            {
                return null;
            }
        }

        public ArchiveCallInfo Archive(string targetDirectory, string targetName, string archiveMode)
        {
            EnsureInitialized();

            var info = new ArchiveCallInfo();
            DateTime startedAt = DateTime.Now;

            if (_project == null)
            {
                info.Status = ArchiveCallStatus.Failed;
                info.ErrorType = "NoProject";
                info.ErrorMessage = "尚未取得工程对象";
                return info;
            }

            try
            {
                object mode = Enum.Parse(_archivationModeType, string.IsNullOrEmpty(archiveMode) ? "Compressed" : archiveMode, true);

                MethodInfo archive = _project.GetType().GetMethod("Archive", new[]
                {
                    typeof(DirectoryInfo), typeof(string), _archivationModeType
                });

                if (archive == null)
                {
                    throw new MissingMethodException("当前版本的 Project 不支持 Archive(DirectoryInfo, string, mode)");
                }

                // 实测 V17：targetName 不自动补扩展名，必须显式带扩展名。
                archive.Invoke(_project, new object[] { new DirectoryInfo(targetDirectory), targetName, mode });
                info.Status = ArchiveCallStatus.Succeeded;
            }
            catch (Exception ex)
            {
                Exception inner = Unwrap(ex);
                info.Status = ArchiveCallStatus.Failed;
                info.ErrorType = inner.GetType().Name;
                info.ErrorMessage = inner.Message;
            }
            finally
            {
                info.DurationSeconds = (DateTime.Now - startedAt).TotalSeconds;
            }

            return info;
        }

        public void Detach()
        {
            _project = null;
            _expectedProjectPath = null;

            if (_portal == null)
            {
                return;
            }

            try
            {
                // 只释放连接，不关闭工程、不关闭 TIA。
                _portal.GetType().GetMethod("Dispose", Type.EmptyTypes).Invoke(_portal, null);
            }
            catch
            {
            }

            _portal = null;
        }

        public void Dispose()
        {
            Detach();

            try { AppDomain.CurrentDomain.AssemblyResolve -= ResolveAssembly; } catch { }

            _engineering = null;
            _tiaPortalType = null;
            _archivationModeType = null;
        }

        private void EnsureInitialized()
        {
            if (_tiaPortalType == null)
            {
                throw new InvalidOperationException("宿主未初始化，缺少 Openness 目录。");
            }
        }

        private static object GetProperty(object instance, string name)
        {
            if (instance == null)
            {
                return null;
            }

            PropertyInfo property = instance.GetType().GetProperty(name);
            if (property == null)
            {
                throw new MissingMemberException(instance.GetType().FullName, name);
            }

            return property.GetValue(instance, null);
        }

        private static object GetIndexer(object collection, int index)
        {
            PropertyInfo item = collection.GetType().GetProperty("Item", new[] { typeof(int) });
            if (item == null)
            {
                throw new MissingMemberException(collection.GetType().FullName, "Item[int]");
            }

            return item.GetValue(collection, new object[] { index });
        }

        private static object Invoke(object instance, string methodName)
        {
            MethodInfo method = instance.GetType().GetMethod(methodName, Type.EmptyTypes);
            if (method == null)
            {
                throw new MissingMethodException(instance.GetType().FullName, methodName);
            }

            return method.Invoke(instance, null);
        }

        private static Exception Unwrap(Exception ex)
        {
            var invocation = ex as TargetInvocationException;
            return invocation != null && invocation.InnerException != null ? invocation.InnerException : ex;
        }

        private static string SafePath(FileInfo file)
        {
            try
            {
                return file == null ? null : file.FullName;
            }
            catch
            {
                return null;
            }
        }

        /// <summary>LastModified 在不同版本上可能是本地时间，统一按 UTC 处理。</summary>
        private static DateTime? ReadDateTime(object instance, string propertyName)
        {
            try
            {
                object value = GetProperty(instance, propertyName);
                if (value == null)
                {
                    return null;
                }

                var dateTime = (DateTime)value;
                return dateTime.Kind == DateTimeKind.Unspecified
                    ? DateTime.SpecifyKind(dateTime, DateTimeKind.Local).ToUniversalTime()
                    : dateTime.ToUniversalTime();
            }
            catch
            {
                return null;
            }
        }

        private static string ReadString(object instance, string propertyName)
        {
            try
            {
                return Convert.ToString(GetProperty(instance, propertyName));
            }
            catch
            {
                return null;
            }
        }

        private static string NormalizePath(string path)
        {
            try
            {
                return Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar);
            }
            catch
            {
                return path;
            }
        }
    }
}
