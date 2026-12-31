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
        return FindIn(RegistryPaths.Select(key =>
            Registry.GetValue(key, key == RegistryPaths[0] ? "SteamPath" : "InstallPath", null) as string));
    }

    internal static string FindIn(IEnumerable<string> roots)
    {
        var libraries = new List<string>();
        foreach (string root in roots)
        {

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
                if (Directory.Exists(game) && File.Exists(Path.Combine(game,"WoH.exe"))) return game;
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

internal static partial class Installer
{
    internal static readonly string[] Archives = { "data00100.hfa", "data00200.hfa", "data02000.hfa", "data02002.hfa" };
    private const string Ctd = "script_text_zc.ctd";
    private const string SteamRepair = "如需恢复原版，请在Steam中验证游戏文件的完整性；非Steam目录请换回原版文件。";
    private const int MaxDirectoryPathLength = 247;
    private const int MaxFilePathLength = 259;
    private static int ReadEntryCount(string path)
    {
        using (var reader = new BinaryReader(File.OpenRead(path)))
        {
            byte[] header = reader.ReadBytes(16);
            return header.Length == 16 && Encoding.ASCII.GetString(header, 0, 12) == "HUNEXGGEFA10"
                ? BitConverter.ToInt32(header, 12) : -1;
        }
    }

    internal static void Run(string path, bool install, bool redraw, bool japaneseVisuals, Action<string> log, Func<string, bool> confirmLegacy, bool restore=false, bool isolate=false)
    {
        using (var mutex = new Mutex(false, @"Local\MahoyoCHS-2052410"))
        {
            bool held;
            try { held = mutex.WaitOne(0); }
            catch (AbandonedMutexException) { held = true; }
            Require(held, "已有一个MahoyoCHS安装或卸载操作正在进行。");
            try { Apply(Game(path), install, redraw, japaneseVisuals, log, confirmLegacy, restore, isolate); }
            finally { mutex.ReleaseMutex(); }
        }
    }

    private static void VerifyGameClosed()
    {
        foreach (string name in new[] { "WoH", "WoH.steam", "WoH.runtime" })
        {
            Process[] processes = Process.GetProcessesByName(name);
            foreach (Process process in processes) process.Dispose();
            Require(processes.Length == 0, "请先关闭游戏。");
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

    private static void StageArchive(string original, string target, Bundle bundle, string archiveName, bool redraw, string expected)
    {
        if (archiveName == Archives[2] || archiveName == Archives[3])
        {
            Artwork.Stage(original, target, bundle.ReadArtifact(archiveName + ".delta"), expected);
            return;
        }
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
            replacements.Add("Font020000.ccit");
            replacements.Add("FONT_zc_H01.mzp");
            if (redraw) replacements.Add("FONT_zc_H00.mzp");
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
                    if (name == Ctd || name == "Font020000.ccit")
                    {
                        byte[] payload = bundle.ReadArtifact(name);
                        file.Write(payload, 0, payload.Length);
                    }
                    else WriteFont(file, data, (int)start, size, bundle.ReadArtifact(!redraw && name == "FONT_zc_H01.mzp" ? "FONT_zc_H01_original.mzx" : Path.ChangeExtension(name, ".mzx")));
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
        using (var sha = new SHA256CryptoServiceProvider())
        {
            // 美术包超过 1 GiB。大块交给同一系统哈希实现，避免框架默认的小块往返。
            byte[] buffer = new byte[1024 * 1024];
            int n;
            while ((n = stream.Read(buffer, 0, buffer.Length)) != 0)
                sha.TransformBlock(buffer, 0, n, null, 0);
            sha.TransformFinalBlock(buffer, 0, 0);
            return Hex(sha.Hash);
        }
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


    private VisualRedirects(List<PendingChange> changes, bool redirectToJapanese)
    {
        this.changes = changes;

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
                Installer.Require(isOriginal, spec.FileName + "索引头与原版不符（可能被其他Mod改过），无法切换" + spec.JapaneseLabel + "。可取消勾选后重试，或在 Steam 验证游戏完整性。");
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

    internal IEnumerable<string> Names()
    {
        return changes.Select(x => x.Spec.FileName);
    }

    internal void Stage(string name, string target)
    {
        var change=changes.Single(x=>x.Spec.FileName==name);
        using (var input=File.OpenRead(change.Path))
        using (var output=new FileStream(target,FileMode.CreateNew,FileAccess.Write,FileShare.None))
        { input.CopyTo(output); output.Flush(true); }
        WriteHeader(target,change.BeforeSha256,change.AfterHeader,change.AfterSha256);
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


// 美术封包各约 1.6 GiB。只读原包，按顺序写入安装器的暂存目录，沿用四包统一校验与回滚。
internal static class Artwork
{
    internal static void Stage(string source, string target, byte[] patch, string expected)
    {
        using (var input = File.OpenRead(source))
        using (var reader = new BinaryReader(new MemoryStream(patch, false)))
        using (var output = new FileStream(target, FileMode.CreateNew, FileAccess.Write, FileShare.None))
        {
            Installer.Require(Installer.HashFile(source) == expected, "美术原包在校验后发生了变化。");
            Installer.Require(Encoding.ASCII.GetString(reader.ReadBytes(4)) == "ART1", "美术差分版本有误。");
            uint count = reader.ReadUInt32();
            byte[] buffer = new byte[1024 * 1024];
            for (uint i = 0; i < count; ++i)
            {
                long offset = reader.ReadUInt32();
                long skip = reader.ReadUInt32();
                int length = reader.ReadInt32();
                long pos = reader.BaseStream.Position;
                Installer.Require(offset >= input.Position && offset + skip <= input.Length
                    && length > 0 && pos + length <= patch.Length, "美术差分偏移或长度有误。");
                while (input.Position < offset)
                {
                    int n = input.Read(buffer, 0, (int)Math.Min(buffer.Length, offset - input.Position));
                    Installer.Require(n > 0, "美术原包意外截断。");
                    output.Write(buffer, 0, n);
                }
                input.Position += skip;
                output.Write(patch, (int)pos, length);
                reader.BaseStream.Position += length;
            }
            Installer.Require(reader.BaseStream.Position == patch.Length, "美术差分有多余数据。");
            input.CopyTo(output);
            output.Flush(true);
        }
    }
}
