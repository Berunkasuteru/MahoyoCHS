using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

internal sealed class LegacyMigration
{
    // Verified against the supported Steam depots and the upstream release archives.
    private static readonly string[] SteamExecutableHashes = {
        "7a718cfca3fccafd9d7984e41206473a6152098d6e0f7374c52abf1581b6ad9a",
        "59ba31018c67aa022e78b6e42ab131440bed65f46e1eee645fe159d9b3694482",
    };
    private const string FontLauncher = "双击此文件启动，否则修正不会生效.bat";
    private const string FontLauncherHash = "0cbc4be9e52bc44836bf2b1a3e9c5aef8ed4cf4b64d99056af7e5a7ace1512c0";
    private static readonly Regex FontPage = new Regex(@"^font_replace-[0-9]{1,2}\.bin$", RegexOptions.IgnoreCase);
    private readonly string game;
    private readonly Dictionary<string, string> files;
    private readonly List<string> moved = new List<string>();
    private string destination;

    private LegacyMigration(string game, Dictionary<string, string> files)
    {
        this.game = game;
        this.files = files;
    }

    internal static LegacyMigration Inspect(string game)
    {
        var names = new List<string>();
        foreach (string name in new[] { "woh_data.dll", "WoH.steam.exe" })
            if (File.Exists(Path.Combine(game, name))) names.Add(name);

        string fonts = Path.Combine(game, "fonts");
        if (Directory.Exists(fonts))
        {
            RejectLink(fonts);
            foreach (string path in Directory.EnumerateFiles(fonts))
            {
                var file = new FileInfo(path);
                if (file.Name.Equals("remapped.txt", StringComparison.OrdinalIgnoreCase) ||
                    (FontPage.IsMatch(file.Name) && file.Length == 1048576))
                    names.Add(Path.Combine("fonts", file.Name));
            }
        }

        var launcher = new FileInfo(Path.Combine(game, "WoH.exe"));
        bool oldLauncherSize = launcher.Exists && (launcher.Length == 60928 || launcher.Length == 62976);
        if (names.Count == 0 && !oldLauncherSize) return null;
        VerifySteamExecutable(game);

        string appId = Path.Combine(game, "steam_appid.txt");
        var sidecar = new FileInfo(appId);
        if (sidecar.Exists && sidecar.Length <= 32)
        {
            RejectLink(appId);
            if (File.ReadAllText(appId).Trim() == SteamLibrary.AppId) names.Add("steam_appid.txt");
        }
        string script = Path.Combine(game, FontLauncher);
        if (File.Exists(script))
        {
            RejectLink(script);
            if (Installer.HashFile(script) == FontLauncherHash) names.Add(FontLauncher);
        }
        var files = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (string name in names.OrderBy(name => name, StringComparer.OrdinalIgnoreCase))
        {
            string path = Path.Combine(game, name);
            RejectLink(path);
            files.Add(name, Installer.HashFile(path));
        }
        return new LegacyMigration(game, files);
    }

    private static void VerifySteamExecutable(string game)
    {
        string path = Path.Combine(game, "WoH.exe");
        Installer.Require(File.Exists(path) && SteamExecutableHashes.Contains(Installer.HashFile(path)),
            "检测到旧版澄空移植，当前WoH.exe需要恢复成Steam原版。请在Steam的「属性 → 已安装文件」中验证游戏文件完整性，完成后回来点「安装」。剩余旧文件会由安装器备份。");
    }

    private static void RejectLink(string path)
    {
        Installer.Require((File.GetAttributes(path) & FileAttributes.ReparsePoint) == 0,
            "旧补丁迁移暂不处理链接路径：" + path);
    }

    internal IEnumerable<string> SampleBackupPaths(string backup)
    {
        string sample = Path.Combine(backup, "WoH_CHS-" + new string('0', 32));
        yield return sample;
        foreach (string name in files.Keys)
            yield return Path.Combine(sample, name);
    }

    internal string Preview()
    {
        var root = files.Keys.Where(name => Path.GetDirectoryName(name).Length == 0).ToList();
        int fonts = files.Count - root.Count;
        if (fonts > 0) root.Add("fonts中的" + fonts + "个旧字库文件");
        return "检测到旧版澄空Steam移植。继续后，以下文件会移到游戏目录旁的.mahoyochs-backups目录，然后安装MahoyoCHS。\n\n" +
               String.Join("\n", root) + "\n\n请确认这些是要迁移的旧补丁文件。";
    }

    internal void Move(string backup, Action<string> log)
    {
        VerifySteamExecutable(game);
        RejectLink(Path.GetDirectoryName(backup));
        RejectLink(backup);
        if (Directory.Exists(Path.Combine(game, "fonts"))) RejectLink(Path.Combine(game, "fonts"));
        foreach (var file in files)
        {
            string source = Path.Combine(game, file.Key);
            RejectLink(source);
            Installer.Require(Installer.HashFile(source) == file.Value, "旧文件发生了变化，请重新确认迁移。" + file.Key);
        }
        destination = Path.Combine(backup, "WoH_CHS-" + Guid.NewGuid().ToString("N"));
        foreach (var file in files)
        {
            string target = Path.Combine(destination, file.Key);
            Directory.CreateDirectory(Path.GetDirectoryName(target));
            File.Move(Path.Combine(game, file.Key), target);
            moved.Add(file.Key);
            Installer.Require(Installer.HashFile(target) == file.Value, "旧补丁备份校验失败，文件为：" + file.Key);
        }
        TryRemoveEmptyFontsDirectory();
        log("旧版移植文件已备份到：" + destination);
    }

    private void TryRemoveEmptyFontsDirectory()
    {
        string fonts = Path.Combine(game, "fonts");
        if (!Directory.Exists(fonts)) return;
        try
        {
            if ((File.GetAttributes(fonts) & FileAttributes.ReparsePoint) == 0 &&
                !Directory.EnumerateFileSystemEntries(fonts).Any())
                Directory.Delete(fonts);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    internal void Rollback(Action<string> log)
    {
        if (destination == null) return;
        if (moved.Count == 0)
        {
            TryRemoveEmptyTree(destination);
            return;
        }
        var problems = new List<string>();
        foreach (string name in Enumerable.Reverse(moved))
        {
            try
            {
                string restored = Path.Combine(game, name);
                Directory.CreateDirectory(Path.GetDirectoryName(restored));
                File.Move(Path.Combine(destination, name), restored);
                Installer.Require(Installer.HashFile(restored) == files[name], "旧文件还原校验失败。");
            }
            catch (Exception error) { problems.Add(name + "：" + error.Message); }
        }
        if (problems.Count != 0)
            throw new IOException("部分旧文件无法还原。备份位于：" + destination + "。" + String.Join("；", problems));
        TryRemoveEmptyTree(destination);
        log("已还原本次移动的旧补丁文件。");
    }

    // Only empty directories are removed; anything that could not be restored stays in place.
    private static void TryRemoveEmptyTree(string root)
    {
        try
        {
            if (!Directory.Exists(root)) return;
            foreach (string directory in Directory.EnumerateDirectories(root, "*", SearchOption.AllDirectories)
                .OrderByDescending(path => path.Length).ToList())
                if (!Directory.EnumerateFileSystemEntries(directory).Any()) Directory.Delete(directory);
            if (!Directory.EnumerateFileSystemEntries(root).Any()) Directory.Delete(root);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}
