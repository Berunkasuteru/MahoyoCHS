using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Web.Script.Serialization;
using Microsoft.Win32;

internal sealed class Manifest
{
    public string app_id { get; set; }
    public GameBuild[] builds { get; set; }
    public Dictionary<string, Artifact> artifacts { get; set; }
}

internal sealed class GameBuild
{
    public string build_id { get; set; }
    public string version { get; set; }
    public Dictionary<string, int> entry_counts { get; set; }
    public Dictionary<string, string> original_sha256 { get; set; }
    public Dictionary<string, Dictionary<string, string>> installed_sha256 { get; set; }
}

internal sealed class Artifact
{
    public int bytes { get; set; }
    public string sha256 { get; set; }
}

internal sealed class Bundle : IDisposable
{
    private readonly ZipArchive archive;
    internal readonly Manifest Manifest;

    internal Bundle()
    {
        archive = new ZipArchive(typeof(Bundle).Assembly.GetManifestResourceStream("MahoyoCHS.Payload"));
        try
        {
            Manifest = new JavaScriptSerializer().Deserialize<Manifest>(ReadText("payload/manifest.json"));
            Installer.Require(Manifest.app_id == SteamLibrary.AppId && Manifest.builds != null && Manifest.builds.Length != 0,
                "补丁清单中的游戏版本不受支持。");
        }
        catch
        {
            archive.Dispose();
            throw;
        }
    }

    private ZipArchiveEntry Entry(string name)
    {
        ZipArchiveEntry entry = archive.GetEntry(name);
        if (entry == null) throw new InvalidDataException("安装程序缺少资源：" + name);
        return entry;
    }

    private string ReadText(string name)
    {
        using (var reader = new StreamReader(Entry(name).Open(), Encoding.UTF8))
            return reader.ReadToEnd();
    }

    internal byte[] ReadArtifact(string name)
    {
        Artifact expected = Manifest.artifacts[name];
        ZipArchiveEntry entry = Entry("payload/" + name);
        Installer.Require(entry.Length == expected.bytes, "补丁资源大小与清单不符，文件为：" + name);
        using (var reader = new BinaryReader(entry.Open()))
        {
            byte[] bytes = reader.ReadBytes(expected.bytes);
            Installer.Require(bytes.Length == expected.bytes && Installer.HashBytes(bytes) == expected.sha256,
                "补丁资源SHA-256与清单不符，文件为：" + name);
            return bytes;
        }
    }

    public void Dispose()
    {
        archive.Dispose();
    }
}

internal static class SteamLibrary
{
    internal const string AppId = "2052410";
    private const string AppManifest = "appmanifest_" + AppId + ".acf";
    private static readonly string[] RegistryPaths = {
        @"HKEY_CURRENT_USER\SOFTWARE\Valve\Steam",
        @"HKEY_LOCAL_MACHINE\SOFTWARE\WOW6432Node\Valve\Steam",
        @"HKEY_LOCAL_MACHINE\SOFTWARE\Valve\Steam",
    };

    internal static string Find()
    {
        var libraries = new List<string>();
        foreach (string key in RegistryPaths)
        {
            string root = Registry.GetValue(key, key == RegistryPaths[0] ? "SteamPath" : "InstallPath", null) as string;
            if (String.IsNullOrWhiteSpace(root)) continue;
            libraries.Add(root);
            string list = Path.Combine(root, "steamapps", "libraryfolders.vdf");
            if (!File.Exists(list)) continue;
            try
            {
                var folders = (Dictionary<string, object>)ReadVdf(list)["libraryfolders"];
                foreach (var folder in folders)
                {
                    int number;
                    if (!Int32.TryParse(folder.Key, out number)) continue;
                    var properties = folder.Value as Dictionary<string, object>;
                    object path;
                    if (properties == null) path = folder.Value;
                    else properties.TryGetValue("path", out path);
                    var library = path as string;
                    if (!String.IsNullOrEmpty(library) && Path.IsPathRooted(library)) libraries.Add(library);
                }
            }
            catch (Exception error)
            {
                if (!IsDiscoveryFailure(error)) throw;
            }
        }
        foreach (string library in libraries.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            string steamapps = Path.Combine(library, "steamapps");
            string manifest = Path.Combine(steamapps, AppManifest);
            if (!File.Exists(manifest)) continue;
            try
            {
                var app = ReadApp(manifest);
                string folder = app["installdir"] as string;
                if ((string)app["appid"] != AppId || String.IsNullOrEmpty(folder) ||
                    folder != Path.GetFileName(folder) || folder == "." || folder == "..") continue;
                string game = Path.Combine(steamapps, "common", folder);
                if (Directory.Exists(game)) return game;
            }
            catch (Exception error)
            {
                if (!IsDiscoveryFailure(error)) throw;
            }
        }
        return null;
    }

    private static bool IsDiscoveryFailure(Exception error)
    {
        return error is IOException || error is UnauthorizedAccessException || error is InvalidDataException ||
               error is InvalidCastException || error is KeyNotFoundException;
    }

    // Steam metadata is not required: the archives themselves identify the game version.
    internal static DirectoryInfo Verify(string game)
    {
        Installer.Require(!String.IsNullOrWhiteSpace(game), "请先选择游戏目录。");
        var path = new DirectoryInfo(Path.GetFullPath(game.Trim().Trim('"')));
        Installer.Require(path.Exists && path.Parent != null, "请选择《魔法使之夜》的游戏目录（不能是磁盘根目录）。");
        foreach (string name in Installer.Archives)
            Installer.Require(File.Exists(Path.Combine(path.FullName, name)),
                "所选目录中没有" + name + "，请选择WoH.exe所在的游戏目录。");
        return path;
    }

    private static Dictionary<string, object> ReadApp(string path)
    {
        object state;
        var app = ReadVdf(path).TryGetValue("AppState", out state) ? state as Dictionary<string, object> : null;
        Installer.Require(app != null, "Steam应用清单格式无法识别，请确认游戏已完整安装。");
        return app;
    }

    private static Dictionary<string, object> ReadVdf(string path)
    {
        string[] tokens = Regex.Matches(File.ReadAllText(path), "//[^\\r\\n]*|\"(?:\\\\.|[^\"\\\\])*\"|[{}]|[^{}\\s\"]+")
            .Cast<Match>().Select(match => match.Value).Where(token => !token.StartsWith("//", StringComparison.Ordinal))
            .ToArray();
        int position = 0;
        return ReadSection(tokens, ref position, false);
    }

    private static string Unquote(string token)
    {
        return token[0] == '"' ? Regex.Replace(token.Substring(1, token.Length - 2), "\\\\([\\\\\"])", "$1") : token;
    }

    private static Dictionary<string, object> ReadSection(string[] tokens, ref int position, bool nested)
    {
        var values = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);
        while (position < tokens.Length)
        {
            string key = tokens[position++];
            if (key == "}" && nested) return values;
            Installer.Require(key != "{" && key != "}" && position < tokens.Length,
                "Steam应用清单中的键值项不完整。");
            string value = tokens[position++];
            Installer.Require(value != "}", "Steam应用清单中的键缺少对应值。");
            values[Unquote(key)] = value == "{" ? (object)ReadSection(tokens, ref position, true) : Unquote(value);
        }
        Installer.Require(!nested, "Steam应用清单缺少右花括号。");
        return values;
    }
}

internal enum StatusTone
{
    Neutral,
    Info,
    Success,
    Error
}

internal sealed class InstallStatus
{
    internal readonly string Summary;
    internal readonly StatusTone Tone;
    internal readonly bool? JapaneseVisuals;
    internal readonly string Detail;

    internal InstallStatus(string summary, StatusTone tone, bool? japaneseVisuals, string detail = null)
    {
        Summary = summary;
        Tone = tone;
        JapaneseVisuals = japaneseVisuals;
        Detail = detail;
    }
}

internal static class Installer
{
    internal static readonly string[] Archives = { "data00100.hfa", "data00200.hfa" };
    private const string Ctd = "script_text_zc.ctd";
    private const string SteamRepair = "如需恢复原版，请在Steam中验证游戏文件的完整性；非Steam目录请换回原版文件。";
    private const int MaxDirectoryPathLength = 247;
    private const int MaxFilePathLength = 259;
    private enum BackupState { Incomplete, Verified, Invalid }

    // Entry counts survive this patch, so they identify the game version even when another patch release is installed.
    private static GameBuild DetectBuild(DirectoryInfo game, Manifest manifest)
    {
        var counts = Archives.ToDictionary(name => name, name => ReadEntryCount(Path.Combine(game.FullName, name)));
        GameBuild build = manifest.builds.FirstOrDefault(item => Archives.All(name => item.entry_counts[name] == counts[name]));
        Require(build != null, "游戏封包不属于受支持的版本（" +
            String.Join("、", manifest.builds.Select(item => item.version + " / Build " + item.build_id)) + "）。" + SteamRepair);
        return build;
    }

    private static int ReadEntryCount(string path)
    {
        using (var reader = new BinaryReader(File.OpenRead(path)))
        {
            byte[] header = reader.ReadBytes(16);
            return header.Length == 16 && Encoding.ASCII.GetString(header, 0, 12) == "HUNEXGGEFA10"
                ? BitConverter.ToInt32(header, 12) : -1;
        }
    }

    // Releases up to v1.2 keep Build 13060638 backups directly in the game's backup folder.
    private static string BackupDirectory(DirectoryInfo game, GameBuild build)
    {
        string root = Path.Combine(game.Parent.FullName, ".mahoyochs-backups", game.Name);
        return build.build_id == "13060638" ? root : Path.Combine(root, build.build_id);
    }

    private static string CheckDerivedPaths(DirectoryInfo game, string backup, LegacyMigration migration, bool includeBackupTemp)
    {
        string sampleGuid = new string('0', 32);
        string stage = Path.Combine(game.Parent.FullName, ".mahoyochs-" + sampleGuid);

        var checks = new List<Tuple<string, int, string>>();
        checks.Add(Tuple.Create(backup, MaxDirectoryPathLength, "原版备份目录"));
        checks.Add(Tuple.Create(stage, MaxDirectoryPathLength, "临时暂存目录"));
        foreach (string name in Archives)
        {
            string backupFile = Path.Combine(backup, name);
            checks.Add(Tuple.Create(backupFile, MaxFilePathLength, "原版备份文件"));
            if (includeBackupTemp)
                checks.Add(Tuple.Create(backupFile + "." + sampleGuid + ".tmp", MaxFilePathLength, "原版备份临时文件"));
            checks.Add(Tuple.Create(Path.Combine(stage, name + ".rollback"), MaxFilePathLength, "暂存回滚文件"));
        }
        if (migration != null)
        {
            foreach (string target in migration.SampleBackupPaths(backup))
            {
                bool isDir = target.EndsWith(sampleGuid, StringComparison.Ordinal);
                checks.Add(Tuple.Create(target, isDir ? MaxDirectoryPathLength : MaxFilePathLength,
                    isDir ? "旧补丁迁移目录" : "旧补丁迁移备份文件"));
            }
        }

        Tuple<string, int, string> worst = null;
        int worstOver = 0;
        foreach (var item in checks)
        {
            int over = item.Item1.Length - item.Item2;
            if (over > worstOver)
            {
                worstOver = over;
                worst = item;
            }
        }
        if (worst == null) return null;
        return "游戏目录路径过长，安装时生成的" + worst.Item3 + "路径长度将达到 " + worst.Item1.Length +
               " 字符，超出 Windows " + (worst.Item2 + 1) + " 字符上限（超出 " + worstOver + " 字符）。" +
               Environment.NewLine + "超长路径示例：" + worst.Item1 +
               Environment.NewLine + "请将游戏移至较短的路径后再安装。";
    }

    internal static InstallStatus InspectStatus(string path)
    {
        if (String.IsNullOrWhiteSpace(path))
            return new InstallStatus("请先选择游戏目录。", StatusTone.Neutral, null);
        DirectoryInfo game;
        try { game = SteamLibrary.Verify(path); }
        catch (PathTooLongException error)
        {
            return new InstallStatus("游戏目录路径过长（详见下方说明）", StatusTone.Error, null, error.Message);
        }
        catch (Exception error)
        {
            return new InstallStatus(error.Message, StatusTone.Error, null);
        }

        bool legacyPresent = false;
        bool legacyNeedsVerify = false;
        LegacyMigration migration = null;
        try
        {
            migration = LegacyMigration.Inspect(game.FullName);
            legacyPresent = migration != null;
        }
        catch (InvalidDataException) { legacyPresent = true; legacyNeedsVerify = true; }

        using (var bundle = new Bundle())
        {
            GameBuild build;
            try { build = DetectBuild(game, bundle.Manifest); }
            catch (InvalidDataException error)
            {
                return new InstallStatus("游戏版本不受支持（详见下方说明）", StatusTone.Error, null, error.Message);
            }
            VisualState visualState = VisualRedirects.Inspect(game.FullName, build.build_id);
            Dictionary<string, string> original = build.original_sha256;
            Dictionary<string, Dictionary<string, string>> installed = build.installed_sha256;
            var current = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (string name in Archives)
                current[name] = HashFile(Path.Combine(game.FullName, name));
            bool clean = Archives.All(name => current[name] == original[name]);
            bool isRedraw = Archives.All(name => current[name] == installed["redraw"][name]);
            bool isOrigWidth = Archives.All(name => current[name] == installed["original"][name]);
            bool isInstalled = isRedraw || isOrigWidth;
            string backup = BackupDirectory(game, build);
            BackupState backups = InspectBackups(backup, original);
            bool hasBackup = backups == BackupState.Verified;
            if (isInstalled && !hasBackup)
                return new InstallStatus("已安装本版，原版备份缺失或校验失败", StatusTone.Error, null,
                    "无法安全重装或卸载。" + SteamRepair);
            if (backups == BackupState.Invalid)
                return new InstallStatus("原版备份校验失败，无法继续", StatusTone.Error, null, backup);
            string pathError = CheckDerivedPaths(game, backup, migration, clean && !hasBackup);
            if (pathError != null)
                return new InstallStatus("游戏目录路径过长，无法创建备份或暂存文件（详见下方说明）", StatusTone.Error, null, pathError);

            if (isInstalled && !legacyPresent)
            {
                string visualNote = visualState == VisualState.Japanese ? "日文OP/Logo已开启"
                                  : (visualState == VisualState.Original ? "简体中文OP/Logo"
                                  : (visualState == VisualState.Partial ? "OP/Logo部分开启" : "OP/Logo状态自定义"));
                bool? synced = visualState == VisualState.Japanese ? (bool?)true
                             : (visualState == VisualState.Original ? (bool?)false : null);
                return new InstallStatus("已安装本版（" + visualNote + "）", StatusTone.Success, synced);
            }
            if (legacyNeedsVerify)
                return new InstallStatus("检测到旧版澄空移植，请先在Steam验证完整性", StatusTone.Error, null);
            if (legacyPresent && (clean || isInstalled || hasBackup))
                return new InstallStatus("检测到旧版澄空移植，点「安装」可自动迁移", StatusTone.Info, null);
            if (clean)
                return new InstallStatus("未安装（" + build.version + " 原版就绪）", StatusTone.Neutral, null);
            if (hasBackup)
                return new InstallStatus("检测到其他版本补丁（已有原版备份，点「安装」可直接升级）", StatusTone.Info,
                    visualState == VisualState.Japanese ? (bool?)true : (visualState == VisualState.Original ? (bool?)false : null));
            return new InstallStatus("游戏封包与原版不符（无可用备份，请先在Steam验证完整性）", StatusTone.Error, null);
        }
    }

    internal static void Run(string path, bool install, bool redraw, bool japaneseVisuals, Action<string> log, Func<string, bool> confirmLegacy)
    {
        using (var mutex = new Mutex(false, @"Local\MahoyoCHS-2052410"))
        {
            bool held;
            try { held = mutex.WaitOne(0); }
            catch (AbandonedMutexException) { held = true; }
            Require(held, "已有一个MahoyoCHS安装或卸载操作正在进行。");
            try { Apply(SteamLibrary.Verify(path), install, redraw, japaneseVisuals, log, confirmLegacy); }
            finally { mutex.ReleaseMutex(); }
        }
    }

    private static void Apply(DirectoryInfo game, bool install, bool redraw, bool japaneseVisuals, Action<string> log, Func<string, bool> confirmLegacy)
    {
        VerifyGameClosed();
        LegacyMigration migration = install ? LegacyMigration.Inspect(game.FullName) : null;
        using (var bundle = new Bundle())
        {
            GameBuild build = DetectBuild(game, bundle.Manifest);
            VisualRedirects visuals = VisualRedirects.Prepare(game.FullName, build.build_id, install && japaneseVisuals);
            Dictionary<string, string> original = build.original_sha256;
            Dictionary<string, Dictionary<string, string>> installed = build.installed_sha256;
            var before = Archives.ToDictionary(name => name, name => HashFile(Path.Combine(game.FullName, name)));
            bool clean = Archives.All(name => before[name] == original[name]);
            if (!install && clean)
            {
                if (visuals.HasChanges)
                {
                    visuals.Apply(log);
                    log("卸载成功。已还原日文原版OP与标题Logo改动。");
                }
                else
                {
                    log("两个封包已经是原版。");
                }
                return;
            }

            string backup = BackupDirectory(game, build);
            Dictionary<string, string> after = install ? installed[redraw ? "redraw" : "original"] : original;
            bool rebuildFromBackup = false;
            if (install)
            {
                bool alreadyInstalled = Archives.All(name => before[name] == after[name]);
                BackupState backups = InspectBackups(backup, original);
                Require(backups != BackupState.Invalid, "原版备份校验失败，无法继续。" + backup);
                bool hasBackup = backups == BackupState.Verified;
                Require(!alreadyInstalled || hasBackup, "已安装本版，原版备份缺失或校验失败。" + SteamRepair);
                rebuildFromBackup = !clean && !alreadyInstalled && hasBackup;
                Require(clean || alreadyInstalled || rebuildFromBackup,
                    "游戏封包与原版不符。如果装过其他补丁，请用其原安装器卸载。" + SteamRepair);
                bool needsBackup = clean && !hasBackup;
                string pathError = CheckDerivedPaths(game, backup, migration, needsBackup);
                if (pathError != null) throw new PathTooLongException(pathError);
                if (migration != null)
                {
                    Require(confirmLegacy != null, "检测到可迁移的旧版澄空Steam移植。请在图形界面确认，或使用--migrate-legacy。");
                    Require(confirmLegacy(migration.Preview()), "已取消迁移。");
                }
                if (hasBackup) VerifyBackups(backup, original);
                if (alreadyInstalled && migration == null)
                {
                    if (visuals.HasChanges)
                    {
                        visuals.Apply(log);
                        log(japaneseVisuals ? "本版补丁已安装，已切换为日文原版OP与标题Logo。"
                                            : "本版补丁已安装，已恢复简体中文OP与标题Logo。");
                    }
                    else
                    {
                        log("本版补丁已安装。");
                    }
                    return;
                }
                if (needsBackup)
                {
                    log("正在校验并备份原版封包。");
                    SaveBackups(game.FullName, backup, original);
                    log("原版封包已备份到：" + backup);
                }
                else if (rebuildFromBackup)
                {
                    log("检测到已通过校验的原版封包备份，将基于原版备份直接更新。");
                }
            }
            else
            {
                string pathError = CheckDerivedPaths(game, backup, null, false);
                if (pathError != null) throw new PathTooLongException(pathError);
                bool recognized = Archives.All(name =>
                    before[name] == original[name] ||
                    before[name] == installed["original"][name] ||
                    before[name] == installed["redraw"][name]);
                VerifyBackups(backup, original);
                log(recognized ? "正在准备还原原版封包。"
                               : "当前封包与本版清单不同，但已找到通过校验的原版备份，将直接还原为Steam原版。");
            }

            string stage = Path.Combine(game.Parent.FullName, ".mahoyochs-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(stage);
            bool keepStage = false;
            bool archivesCommitted = false;
            try
            {
                foreach (string name in Archives.Where(name => before[name] != after[name]))
                {
                    string target = Path.Combine(stage, name);
                    if (install)
                    {
                        log("正在重建" + name);
                        string source = rebuildFromBackup ? Path.Combine(backup, name) : Path.Combine(game.FullName, name);
                        StageArchive(source, target, bundle, name, redraw, original[name]);
                    }
                    else CopyArchive(Path.Combine(backup, name), target);
                    Require(HashFile(target) == after[name], "新封包的SHA-256与清单不符，文件为：" + name);
                }
                if (migration != null)
                {
                    VerifyGameClosed();
                    migration.Move(backup, log);
                }
                ReplaceArchives(game.FullName, stage, before, after, ref keepStage, log);
                archivesCommitted = true;
                if (visuals.HasChanges)
                {
                    try
                    {
                        VerifyGameClosed();
                        visuals.Apply(log);
                    }
                    catch (Exception visualError)
                    {
                        throw new IOException((install ? "主封包已安装，只有OP/标题Logo没有切换成功，可再次点击「安装」重试。"
                                                       : "主封包已还原，只有OP/标题Logo没有还原成功，可再次点击「卸载」重试。") +
                                              visualError.Message, visualError);
                    }
                }
            }
            catch (Exception error)
            {
                // Once the archives are replaced and verified, moved legacy files must stay in the backup.
                if (migration != null && !archivesCommitted)
                {
                    try { migration.Rollback(log); }
                    catch (IOException recovery) { throw new IOException(error.Message + " " + recovery.Message, error); }
                }
                throw;
            }
            finally
            {
                if (!keepStage) CleanStage(stage, log);
            }
            log(install ? "安装成功。请启动游戏，并选择简体中文。"
                        : "卸载成功。原版封包均已还原并通过校验。");
        }
    }

    private static void VerifyGameClosed()
    {
        foreach (string name in new[] { "WoH", "WoH.steam" })
        {
            Process[] processes = Process.GetProcessesByName(name);
            foreach (Process process in processes) process.Dispose();
            Require(processes.Length == 0, "请先关闭游戏。");
        }
    }

    private static BackupState InspectBackups(string directory, Dictionary<string, string> original)
    {
        try
        {
            if (!Directory.Exists(directory))
                return File.Exists(directory) ? BackupState.Invalid : BackupState.Incomplete;
            if ((File.GetAttributes(directory) & FileAttributes.ReparsePoint) != 0)
                return BackupState.Invalid;
            // A clean install may fill missing files, but must never replace a bad backup.
            bool complete = true;
            foreach (string name in Archives)
            {
                string path = Path.Combine(directory, name);
                if (Directory.Exists(path)) return BackupState.Invalid;
                if (!File.Exists(path))
                {
                    complete = false;
                    continue;
                }
                if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0 || HashFile(path) != original[name])
                    return BackupState.Invalid;
            }
            return complete ? BackupState.Verified : BackupState.Incomplete;
        }
        catch (IOException) { return BackupState.Invalid; }
        catch (UnauthorizedAccessException) { return BackupState.Invalid; }
    }

    private static void VerifyBackups(string directory, Dictionary<string, string> original)
    {
        foreach (string name in Archives)
        {
            string path = Path.Combine(directory, name);
            Require(File.Exists(path), "找不到原版封包备份：" + path + "。" + SteamRepair);
            Require(HashFile(path) == original[name], "原版备份SHA-256校验失败，文件为：" + path + "。" + SteamRepair);
        }
    }

    private static void SaveBackups(string game, string directory, Dictionary<string, string> original)
    {
        foreach (string name in Archives)
        {
            string path = Path.Combine(directory, name);
            if (File.Exists(path))
                Require(HashFile(path) == original[name], "已有的原版备份SHA-256校验失败，文件为：" + path);
        }
        Directory.CreateDirectory(directory);
        foreach (string name in Archives)
        {
            string path = Path.Combine(directory, name);
            if (File.Exists(path)) continue;
            string temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                CopyArchive(Path.Combine(game, name), temporary);
                Require(HashFile(temporary) == original[name], "新建的原版备份校验失败，文件为：" + name);
                File.Move(temporary, path);
            }
            finally { File.Delete(temporary); }
        }
    }

    private static void CopyArchive(string source, string destination)
    {
        using (var input = File.OpenRead(source))
        using (var output = new FileStream(destination, FileMode.CreateNew, FileAccess.Write, FileShare.None))
        {
            input.CopyTo(output);
            output.Flush(true);
        }
    }

    private static void ReplaceArchives(string game, string stage, Dictionary<string, string> before,
        Dictionary<string, string> after, ref bool keepStage, Action<string> log)
    {
        VerifyGameClosed();
        foreach (string name in Archives)
            Require(HashFile(Path.Combine(game, name)) == before[name], "替换前封包发生了变化，文件为：" + name);
        string[] pending = Archives.Where(name => before[name] != after[name]).ToArray();
        try
        {
            foreach (string name in pending)
            {
                File.Replace(Path.Combine(stage, name), Path.Combine(game, name), Path.Combine(stage, name + ".rollback"));
                log("已替换" + name);
            }
            foreach (string name in pending)
                Require(HashFile(Path.Combine(game, name)) == after[name], "替换后SHA-256校验失败，文件为：" + name);
        }
        catch (Exception failure)
        {
            var problems = new List<string>();
            foreach (string name in pending.Reverse())
            {
                string rollback = Path.Combine(stage, name + ".rollback");
                string target = Path.Combine(game, name);
                try
                {
                    if (File.Exists(rollback))
                    {
                        if (File.Exists(target)) File.Replace(rollback, target, null);
                        else File.Move(rollback, target);
                    }
                    Require(HashFile(target) == before[name], "还原后SHA-256校验失败，文件为：" + name);
                }
                catch (Exception error) { problems.Add(name + "：" + error.Message); }
            }
            keepStage = problems.Count != 0;
            string recovery = keepStage ? "恢复文件位于：" + stage + "。" + String.Join("；", problems)
                                       : "已还原替换前的封包，并通过校验。";
            throw new IOException("封包替换失败。" + failure.Message + recovery, failure);
        }
    }

    private static void CleanStage(string stage, Action<string> log)
    {
        try
        {
            foreach (string name in Archives)
            {
                File.Delete(Path.Combine(stage, name));
                File.Delete(Path.Combine(stage, name + ".rollback"));
            }
            Directory.Delete(stage);
        }
        catch (IOException error) { log("暂存文件仍在：" + stage + "。" + error.Message); }
        catch (UnauthorizedAccessException error) { log("暂存文件仍在：" + stage + "。" + error.Message); }
    }

    private static void StageArchive(string original, string target, Bundle bundle, string archiveName, bool redraw, string expected)
    {
        byte[] data = File.ReadAllBytes(original);
        Require(HashBytes(data) == expected, "原版封包在校验后发生了变化，文件为：" + archiveName);
        Require(data.Length >= 16 && Encoding.ASCII.GetString(data, 0, 12) == "HUNEXGGEFA10", "HFA文件头无效。");
        uint count = BitConverter.ToUInt32(data, 12);
        long indexSize = 16L + 128L * count;
        Require(indexSize <= data.Length, "HFA索引超出封包范围。");
        var index = new byte[(int)indexSize];
        Buffer.BlockCopy(data, 0, index, 0, index.Length);
        var replacements = new HashSet<string>(StringComparer.Ordinal);
        if (archiveName == Archives[1]) replacements.Add(Ctd);
        else
        {
            for (int i = 0; i < 35; ++i)
                replacements.Add("FONT_zc_" + i.ToString("000", CultureInfo.InvariantCulture) + ".mzp");
            for (int i = 0; i < 13; ++i)
                replacements.Add("FONT_zc_font3_" + i.ToString("00", CultureInfo.InvariantCulture) + ".mzp");
            if (redraw)
            {
                replacements.Add("FONT_zc_H00.mzp");
                replacements.Add("FONT_zc_H01.mzp");
            }
        }
        using (var file = new FileStream(target, FileMode.CreateNew, FileAccess.Write, FileShare.None))
        {
            file.Position = index.Length;
            long end = indexSize;
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < count; ++i)
            {
                int record = 16 + 128 * i;
                string name = Encoding.ASCII.GetString(data, record, 96).Split('\0')[0];
                long start = indexSize + BitConverter.ToUInt32(data, record + 96);
                uint size = BitConverter.ToUInt32(data, record + 100);
                Require(name.Length != 0 && names.Add(name) && start == end && start + size <= data.Length,
                    "HFA条目无效，条目名为：" + name);
                end = start + size;
                long offset = file.Position - index.Length;
                if (replacements.Remove(name))
                {
                    if (name == Ctd)
                    {
                        byte[] payload = bundle.ReadArtifact(Ctd);
                        file.Write(payload, 0, payload.Length);
                    }
                    else WriteFont(file, data, (int)start, size, bundle.ReadArtifact(Path.ChangeExtension(name, ".mzx")));
                }
                else file.Write(data, (int)start, (int)size);
                Buffer.BlockCopy(BitConverter.GetBytes(checked((uint)offset)), 0, index, record + 96, 4);
                Buffer.BlockCopy(BitConverter.GetBytes(checked((uint)(file.Position - index.Length - offset))), 0, index, record + 100, 4);
            }
            Require(replacements.Count == 0 && end == data.Length, "HFA条目缺失，或有未编入索引的数据。");
            file.Position = 0;
            file.Write(index, 0, index.Length);
            file.Flush(true);
        }
    }

    private static void WriteFont(Stream file, byte[] source, int offset, uint length, byte[] pixels)
    {
        const int headerSize = 0x430;
        Require(length >= headerSize && Encoding.ASCII.GetString(source, offset, 6) == "mrgd00", "字库MZP文件头无效。");
        var header = new byte[headerSize];
        Buffer.BlockCopy(source, offset, header, 0, header.Length);
        Buffer.BlockCopy(BitConverter.GetBytes(checked((ushort)((0x418 + pixels.Length + 0x7ff) >> 11))), 0, header, 20, 2);
        Buffer.BlockCopy(BitConverter.GetBytes((ushort)(pixels.Length & 0xffff)), 0, header, 22, 2);
        file.Write(header, 0, header.Length);
        file.Write(pixels, 0, pixels.Length);
        int padding = 8 - (headerSize + pixels.Length) % 8;
        for (int i = 0; i < padding; ++i) file.WriteByte(255);
    }

    internal static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidDataException(message);
    }

    internal static string HashBytes(byte[] bytes)
    {
        using (var sha = SHA256.Create()) return Hex(sha.ComputeHash(bytes));
    }

    internal static string HashFile(string path)
    {
        using (var stream = File.OpenRead(path))
        using (var sha = SHA256.Create()) return Hex(sha.ComputeHash(stream));
    }

    private static string Hex(byte[] bytes)
    {
        return BitConverter.ToString(bytes).Replace("-", "").ToLowerInvariant();
    }
}

internal enum VisualState
{
    Original,
    Japanese,
    Partial,
    Modified
}

internal sealed class VisualRedirects
{
    private sealed class EntryPatch
    {
        internal readonly string Name;
        internal readonly int RecordOffset;
        internal readonly uint OriginalOffset;
        internal readonly uint OriginalSize;
        internal readonly uint JapaneseOffset;
        internal readonly uint JapaneseSize;

        internal EntryPatch(string name, int recordOffset, uint originalOffset, uint originalSize, uint japaneseOffset, uint japaneseSize)
        {
            Name = name;
            RecordOffset = recordOffset;
            OriginalOffset = originalOffset;
            OriginalSize = originalSize;
            JapaneseOffset = japaneseOffset;
            JapaneseSize = japaneseSize;
        }
    }

    private sealed class ArchiveSpec
    {
        internal readonly string FileName;
        internal readonly string JapaneseLabel;
        internal readonly string OriginalLabel;
        internal readonly int HeaderLength;
        internal readonly string OriginalHeaderSha256;
        internal readonly string RedirectedHeaderSha256;
        internal readonly EntryPatch[] Patches;

        internal ArchiveSpec(string fileName, string japaneseLabel, string originalLabel, int headerLength,
            string originalHeaderSha256, string redirectedHeaderSha256, EntryPatch[] patches)
        {
            FileName = fileName;
            JapaneseLabel = japaneseLabel;
            OriginalLabel = originalLabel;
            HeaderLength = headerLength;
            OriginalHeaderSha256 = originalHeaderSha256;
            RedirectedHeaderSha256 = redirectedHeaderSha256;
            Patches = patches;
        }
    }

    private sealed class PendingChange
    {
        internal readonly ArchiveSpec Spec;
        internal readonly string Path;
        internal readonly byte[] BeforeHeader;
        internal readonly byte[] AfterHeader;
        internal readonly string BeforeSha256;
        internal readonly string AfterSha256;

        internal PendingChange(ArchiveSpec spec, string path, byte[] beforeHeader, byte[] afterHeader,
            string beforeSha256, string afterSha256)
        {
            Spec = spec;
            Path = path;
            BeforeHeader = beforeHeader;
            AfterHeader = afterHeader;
            BeforeSha256 = beforeSha256;
            AfterSha256 = afterSha256;
        }
    }

    // Verified against App ID 2052410, keyed by Steam Build ID.
    private static readonly Dictionary<string, ArchiveSpec[]> Specs = new Dictionary<string, ArchiveSpec[]>
    {
        { "13060638", new[]
        {
            new ArchiveSpec(
                "data00000.hfa",
                "日文原版标题Logo",
                "简体中文标题Logo",
                140048,
                "e325724707d050536fbf1850eaea040ec16626f42e718e0e2afe72b442ced02c",
                "48f3d1287b0c372aff73b8cbae99e49a575d2a1e9df61f12c03739043c103c7e",
                new[]
                {
                    new EntryPatch("title_titlelogo_zc.cbg", 9616, 22954059u, 328244u, 22555442u, 398617u),
                    new EntryPatch("title_titlelogo_b_zc.cbg", 10128, 24283763u, 285437u, 23882967u, 400796u),
                }),
            new ArchiveSpec(
                "data02900.hfa",
                "日文原版OP",
                "简体中文OP",
                528,
                "52ea234c29b4315cf6f389e16f95a9a31681900ae5a1d17d2e8160c448ca8ac8",
                "8b7b687a9d2c4207f27025581573dca624d04b8e7cc9553995113f50c352ccf3",
                new[]
                {
                    new EntryPatch("opening_zc.mp4", 272, 783887546u, 391673487u, 391775502u, 392112044u),
                }),
        } },
        { "27223256", new[]
        {
            new ArchiveSpec(
                "data00000.hfa",
                "日文原版标题Logo",
                "简体中文标题Logo",
                147088,
                "1a4ab3cc4e50936e45dad1ca85417ebad9352010d60c21086bb3a5c549bb89c4",
                "c8e86413eb39781a1fbf5fb98173545a4a72f0d1bb392d0083e18ca9c276ca5b",
                new[]
                {
                    new EntryPatch("title_titlelogo_zc.cbg", 10768, 26087140u, 328244u, 25397949u, 398617u),
                    new EntryPatch("title_titlelogo_b_zc.cbg", 11408, 27684449u, 285437u, 27016048u, 400796u),
                }),
            new ArchiveSpec(
                "data02900.hfa",
                "日文原版OP",
                "简体中文OP",
                656,
                "7073f6e4efc944fc8072501f0257c11fc9885b71c8bd88f10ce8d61ec2f3fff0",
                "86476e3acfc843d22c1626ccda7912d5cee8aeba7176ef7969a21b1b57e7e3af",
                new[]
                {
                    new EntryPatch("opening_zc.mp4", 400, 1029176103u, 391673487u, 391775502u, 392112044u),
                }),
        } },
    };

    private readonly List<PendingChange> changes;
    private readonly bool redirectToJapanese;

    private VisualRedirects(List<PendingChange> changes, bool redirectToJapanese)
    {
        this.changes = changes;
        this.redirectToJapanese = redirectToJapanese;
    }

    internal bool HasChanges { get { return changes.Count != 0; } }

    internal static VisualState Inspect(string game, string buildId)
    {
        int japanese = 0;
        int original = 0;
        ArchiveSpec[] specs = Specs[buildId];
        foreach (ArchiveSpec spec in specs)
        {
            string file = Path.Combine(game, spec.FileName);
            if (!File.Exists(file)) return VisualState.Modified;
            try
            {
                byte[] header = ReadHeader(file, spec.HeaderLength);
                string sha = header == null ? null : Installer.HashBytes(header);
                if (sha == spec.RedirectedHeaderSha256) japanese++;
                else if (sha == spec.OriginalHeaderSha256) original++;
                else return VisualState.Modified;
            }
            catch (IOException) { return VisualState.Modified; }
            catch (UnauthorizedAccessException) { return VisualState.Modified; }
        }
        if (japanese == specs.Length) return VisualState.Japanese;
        if (original == specs.Length) return VisualState.Original;
        return VisualState.Partial;
    }

    internal static VisualRedirects Prepare(string game, string buildId, bool redirectToJapanese)
    {
        var pending = new List<PendingChange>();
        foreach (ArchiveSpec spec in Specs[buildId])
        {
            string file = Path.Combine(game, spec.FileName);
            if (!File.Exists(file))
            {
                if (!redirectToJapanese) continue;
                throw new InvalidDataException("找不到游戏封包" + spec.FileName + "，无法切换" + spec.JapaneseLabel + "。");
            }
            byte[] header = ReadHeader(file, spec.HeaderLength);
            string currentSha = header == null ? null : Installer.HashBytes(header);
            bool isOriginal = currentSha == spec.OriginalHeaderSha256;
            bool isRedirected = currentSha == spec.RedirectedHeaderSha256;
            if (redirectToJapanese)
            {
                if (isRedirected) continue;
                Installer.Require(isOriginal, spec.FileName + "索引头与原版不符（可能被其他Mod改过），无法切换" + spec.JapaneseLabel + "。本次未修改任何文件；可取消勾选该选项后重试，或在Steam中验证游戏文件的完整性。");
                Installer.Require((File.GetAttributes(file) & FileAttributes.ReparsePoint) == 0, "暂不处理链接文件：" + spec.FileName);
                byte[] next = BuildHeader(header, spec, true);
                Installer.Require(Installer.HashBytes(next) == spec.RedirectedHeaderSha256, spec.FileName + "索引头构建校验失败。");
                EnsureWritable(file, spec.FileName);
                pending.Add(new PendingChange(spec, file, header, next, spec.OriginalHeaderSha256, spec.RedirectedHeaderSha256));
            }
            else
            {
                if (!isRedirected) continue;
                Installer.Require((File.GetAttributes(file) & FileAttributes.ReparsePoint) == 0, "暂不处理链接文件：" + spec.FileName);
                byte[] next = BuildHeader(header, spec, false);
                Installer.Require(Installer.HashBytes(next) == spec.OriginalHeaderSha256, spec.FileName + "原版索引头构建校验失败。");
                EnsureWritable(file, spec.FileName);
                pending.Add(new PendingChange(spec, file, header, next, spec.RedirectedHeaderSha256, spec.OriginalHeaderSha256));
            }
        }
        return new VisualRedirects(pending, redirectToJapanese);
    }

    internal void Apply(Action<string> log)
    {
        var applied = new List<PendingChange>();
        try
        {
            foreach (PendingChange change in changes)
            {
                WriteHeader(change.Path, change.BeforeSha256, change.AfterHeader, change.AfterSha256);
                applied.Add(change);
                log((redirectToJapanese ? "已切换为" + change.Spec.JapaneseLabel
                                        : "已恢复原版：" + change.Spec.OriginalLabel) +
                    "（" + change.Spec.FileName + "）");
            }
        }
        catch (Exception failure)
        {
            var problems = new List<string>();
            for (int i = applied.Count - 1; i >= 0; --i)
            {
                PendingChange change = applied[i];
                try { WriteHeader(change.Path, change.AfterSha256, change.BeforeHeader, change.BeforeSha256); }
                catch (Exception error) { problems.Add(change.Spec.FileName + " " + error.Message); }
            }
            string note = problems.Count == 0 ? "已还原索引头改动。" : "部分索引头未能还原：" + String.Join("；", problems);
            throw new IOException("切换OP/标题Logo失败。" + failure.Message + note, failure);
        }
    }

    // Fail before any write if a header cannot be modified (read-only, locked by another program).
    private static void EnsureWritable(string path, string name)
    {
        try { using (new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None)) { } }
        catch (UnauthorizedAccessException error) { throw new IOException("无法写入" + name + "，请确认文件未被设为只读。", error); }
        catch (IOException error) { throw new IOException("无法写入" + name + "，请确认文件未被其他程序占用。", error); }
    }

    private static byte[] ReadHeader(string path, int length)
    {
        using (var stream = File.OpenRead(path))
        {
            if (stream.Length < length) return null;
            var buffer = new byte[length];
            int total = 0;
            while (total < length)
            {
                int read = stream.Read(buffer, total, length - total);
                if (read == 0) return null;
                total += read;
            }
            return buffer;
        }
    }

    private static byte[] BuildHeader(byte[] source, ArchiveSpec spec, bool toJapanese)
    {
        var buffer = new byte[source.Length];
        Buffer.BlockCopy(source, 0, buffer, 0, source.Length);
        foreach (EntryPatch patch in spec.Patches)
        {
            string actual = Encoding.ASCII.GetString(buffer, patch.RecordOffset, 96).Split('\0')[0];
            Installer.Require(actual == patch.Name, spec.FileName + "索引项不匹配：" + patch.Name);
            uint offset = toJapanese ? patch.JapaneseOffset : patch.OriginalOffset;
            uint size = toJapanese ? patch.JapaneseSize : patch.OriginalSize;
            Buffer.BlockCopy(BitConverter.GetBytes(offset), 0, buffer, patch.RecordOffset + 96, 4);
            Buffer.BlockCopy(BitConverter.GetBytes(size), 0, buffer, patch.RecordOffset + 100, 4);
        }
        return buffer;
    }

    private static void WriteHeader(string path, string expectedBeforeSha, byte[] newHeader, string expectedAfterSha)
    {
        using (var stream = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            Installer.Require(stream.Length >= newHeader.Length, "封包长度异常：" + Path.GetFileName(path));
            var current = new byte[newHeader.Length];
            int total = 0;
            while (total < current.Length)
            {
                int read = stream.Read(current, total, current.Length - total);
                Installer.Require(read > 0, "读取封包头失败：" + Path.GetFileName(path));
                total += read;
            }
            Installer.Require(Installer.HashBytes(current) == expectedBeforeSha, "写入前封包头发生变化：" + Path.GetFileName(path));
            byte[] before = (byte[])current.Clone();
            try
            {
                stream.Position = 0;
                stream.Write(newHeader, 0, newHeader.Length);
                stream.Flush(true);
                stream.Position = 0;
                total = 0;
                while (total < current.Length)
                {
                    int read = stream.Read(current, total, current.Length - total);
                    Installer.Require(read > 0, "回读封包头失败：" + Path.GetFileName(path));
                    total += read;
                }
                Installer.Require(Installer.HashBytes(current) == expectedAfterSha, "写入后封包头校验失败：" + Path.GetFileName(path));
            }
            catch
            {
                // A half-written header must not stay behind; put back the bytes verified above.
                try
                {
                    stream.Position = 0;
                    stream.Write(before, 0, before.Length);
                    stream.Flush(true);
                }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
                throw;
            }
        }
    }
}
