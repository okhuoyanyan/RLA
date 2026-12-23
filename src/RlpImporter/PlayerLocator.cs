#if NET
#nullable disable
#endif
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32;

namespace Rla.RlpImporter
{
    // RLPlayer 是便携程序，常常没有安装表项。优先读正在运行的进程与 Windows 曾启动的路径。
    internal static class PlayerLocator
    {
        private const string Player = "RLPlayer.exe";

        internal static Task<List<string>> FindAsync(CancellationToken ct)
        {
            return Task.Run(() =>
            {
                var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var process in Process.GetProcessesByName("RLPlayer"))
                {
                    using (process)
                    {
                        try { paths.Add(process.MainModule.FileName); }
                        catch (System.ComponentModel.Win32Exception) { }
                        catch (InvalidOperationException) { }
                    }
                }
                foreach (var root in new[] { Registry.CurrentUser, Registry.LocalMachine })
                {
                    ReadKey(root, @"Software\Microsoft\Windows\CurrentVersion\App Paths\RLPlayer.exe",
                        key => paths.Add((key.GetValue(null) as string ?? "").Trim('"')));
                }
                ReadKey(Registry.CurrentUser, @"Software\Microsoft\Windows NT\CurrentVersion\AppCompatFlags\Compatibility Assistant\Store",
                    key => paths.UnionWith(key.GetValueNames().Where(x => x.EndsWith(@"\" + Player,StringComparison.OrdinalIgnoreCase))));

                var dirs = new List<string> { AppDomain.CurrentDomain.BaseDirectory };
                foreach (var folder in new[] { Environment.SpecialFolder.DesktopDirectory, Environment.SpecialFolder.MyDocuments,
                    Environment.SpecialFolder.ProgramFiles, Environment.SpecialFolder.ProgramFilesX86, Environment.SpecialFolder.LocalApplicationData })
                    dirs.Add(Environment.GetFolderPath(folder));
                dirs.Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"Programs"));
                dirs.Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),"Downloads"));
                ReadKey(Registry.CurrentUser, @"Software\Microsoft\Windows\CurrentVersion\Explorer\User Shell Folders",
                    key => dirs.Add(key.GetValue("{374DE290-123F-4565-9164-39C4925E467B}") as string));
                foreach (var drive in DriveInfo.GetDrives().Where(d => d.DriveType == DriveType.Fixed))
                {
                    dirs.Add(drive.Name);
                    foreach (string child in new[] { "Apps", "Program Files", "Tools", "软件", "音乐", "播放器" })
                        dirs.Add(Path.Combine(drive.Name,child));
                }
                foreach (var dir in dirs.Where(d=>!string.IsNullOrWhiteSpace(d)).Distinct(StringComparer.OrdinalIgnoreCase))
                    Gather(dir, paths, ct, 0);
                return Candidates(paths,ct);
            }, ct);
        }

        private static void ReadKey(RegistryKey root, string path, Action<RegistryKey> read)
        {
            try { using (var key = root.OpenSubKey(path)) if (key != null) read(key); }
            catch (Exception ex) when (ex is System.Security.SecurityException || ex is IOException || ex is UnauthorizedAccessException) { }
        }

        private static bool LocalPath(string path)
        {
            if (string.IsNullOrWhiteSpace(path) || path.Length < 3 || !char.IsLetter(path[0]) ||
                path[1] != ':' || path[2] != '\\') return false;
            var type = new DriveInfo(path.Substring(0,3)).DriveType;
            return type == DriveType.Fixed || type == DriveType.Removable;
        }

        private static void Gather(string dir, HashSet<string> paths, CancellationToken ct, int depth)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                if (paths.Count >= 256 || !LocalPath(dir) || !Directory.Exists(dir) ||
                    (File.GetAttributes(dir) & FileAttributes.ReparsePoint) != 0) return;
                string exe = Path.Combine(dir,Player);
                if (File.Exists(exe)) paths.Add(exe);
                if (depth >= 3) return;
                // 只看常见目录及名称匹配的子目录，避免递归遍历磁盘。
                foreach (var child in Directory.EnumerateDirectories(dir).Take(512))
                {
                    string name = Path.GetFileName(child);
                    if (name.IndexOf("RLPlayer",StringComparison.OrdinalIgnoreCase) >= 0 ||
                        name.StartsWith("RLP",StringComparison.OrdinalIgnoreCase) ||
                        name.StartsWith("RTA-hqplayer",StringComparison.OrdinalIgnoreCase))
                        Gather(child, paths, ct, depth+1);
                }
                if (depth == 1) Gather(Path.Combine(dir,"dist"),paths,ct,depth+1);
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException || ex is IOException || ex is ArgumentException) { }
        }

        internal static List<string> Candidates(IEnumerable<string> paths, CancellationToken ct)
        {
            var found = new Dictionary<string, Version>(StringComparer.OrdinalIgnoreCase);
            foreach (var path in paths)
            {
                ct.ThrowIfCancellationRequested();
                Version version;
                if (Identify(path,out version)) found[Path.GetFullPath(path)] = version;
            }
            return found.Where(x => x.Value >= new Version(3,6,24)).OrderByDescending(x => x.Value)
                .ThenBy(x => x.Key,StringComparer.OrdinalIgnoreCase)
                .Select(x => x.Key).ToList();
        }

        private static bool Identify(string path, out Version version)
        {
            version = null;
            try
            {
                if (!LocalPath(path) || !Player.Equals(Path.GetFileName(path),StringComparison.OrdinalIgnoreCase)
                    || !File.Exists(path) || (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0) return false;
                string service = Path.Combine(Path.GetDirectoryName(path),"rtaweb.exe");
                if (!File.Exists(service) || (File.GetAttributes(service) & FileAttributes.ReparsePoint) != 0) return false;
                var info = FileVersionInfo.GetVersionInfo(path);
                if (!string.Equals(info.ProductName,"RLPlayer",StringComparison.OrdinalIgnoreCase)) return false;
                version = new Version(info.ProductMajorPart, info.ProductMinorPart, info.ProductBuildPart, info.ProductPrivatePart);
                return true;
            }
            catch (Exception ex) when (ex is ArgumentException || ex is IOException || ex is UnauthorizedAccessException ||
                ex is System.ComponentModel.Win32Exception || ex is NotSupportedException) { return false; }
        }

        // 只有用户在界面确认了安装路径才启动。EQ 数据不携带程序路径、命令或参数。
        internal static void Start(string path)
        {
            if (!Identify(path,out Version version))
                throw new InvalidOperationException("请选择本机完整解压的 RLPlayer.exe，并确认同目录有 rtaweb.exe。");
            if (version < new Version(3,6,24))
                throw new InvalidOperationException("此版本不支持只保存 EQ。请先升级到 RLPlayer 3.6.24 或更新版本。");
            string full = Path.GetFullPath(path);
            var info = new ProcessStartInfo(full) { UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(full) };
            using (var process = Process.Start(info))
                if (process == null) throw new InvalidOperationException("播放器未能启动，请手动打开后重新检测。");
        }
    }
}
