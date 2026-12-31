using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Web.Script.Serialization;
using System.Text;

internal static partial class Installer
{
    private sealed class Plan
    {
        internal string Game, Root, Original, Launcher;
        internal GameBuild Build;
        internal bool Current, DataOnly;
        internal string[] Targets;
        internal string SteamExe { get { return Build.build_id=="13060638" ? Steam11 : Steam12; } }
        internal readonly Dictionary<string,string> Before = new Dictionary<string,string>();
        internal readonly Dictionary<string,string> Source = new Dictionary<string,string>();
        internal readonly Dictionary<string,string> Extra = new Dictionary<string,string>();
        internal readonly Dictionary<string,string> Unknown = new Dictionary<string,string>();
        internal readonly HashSet<string> Labels = new HashSet<string>();
        internal readonly HashSet<string> Partial = new HashSet<string>();
        internal readonly List<string> Notes = new List<string>();
        internal string Active { get { return FileAt(Root, "安装前.json"); } }
        internal string Pending { get { return FileAt(Root, "未完成.json"); } }
    }

    private static Plan Locate(string path, Manifest manifest)
    {
        DirectoryInfo game = Game(path);
        GameBuild old = manifest.builds.Single(b=>b.build_id=="13060638");
        GameBuild modern = manifest.builds.Single(b=>b.build_id=="27223256");
        string exe = HashFile(FileAt(game.FullName,Main));
        // 先按游戏版本区分备份目录。条目数只用于区分格式，写入前还须校验实际内容。
        var core = Archives.Take(2).ToArray();
        var counts = core.ToDictionary(n=>n, n=>File.Exists(FileAt(game.FullName,n)) ?
            ReadEntryCount(FileAt(game.FullName,n)) : -1);
        bool hasOld = core.Any(n=>counts[n]==old.entry_counts[n]);
        bool hasModern = core.Any(n=>counts[n]==modern.entry_counts[n]);
        Require(!(hasOld && hasModern), "字库与剧本分别来自 1.1 和 1.2，请先恢复同版文件。");
        bool dataOnly = exe!=Steam11 && exe!=Steam12 && !Launchers.Contains(exe);
        if (dataOnly)
            Require(core.All(n=>counts[n]==old.entry_counts[n]), "未识别的主程序，无法确认配套的游戏数据。" + SteamRepair);
        GameBuild build = exe==Steam11 || hasOld ? old : modern;
        Require(!(exe==Steam11 && hasModern) && !(exe==Steam12 && hasOld),
            "主程序与游戏数据版本不一致，请先恢复同版文件。");
        string root = Path.Combine(game.Parent.FullName, ".mahoyochs-backups", game.Name, build.build_id);
        var p = new Plan { Game=game.FullName, Build=build, Original=CheckPath(root),
            Root=CheckPath(Path.Combine(root,"v13")), DataOnly=dataOnly, Targets=core };
        if (build==modern)
        {
            foreach (string name in new[] { "data00000.hfa", "data02900.hfa" })
                Require(File.Exists(FileAt(game.FullName,name)), "缺少 " + name + "，请选择完整的游戏目录。");
            p.Targets=Archives;
        }
        else
        {
            // 仅当两个图包都与已验证的素材完全相同时才复用差分。已安装的图包也要能卸载。
            var art = Archives.Skip(2).ToArray();
            bool matches = true, installed = false;
            foreach (string name in art)
            {
                string file = FileAt(p.Game,name);
                string sha = File.Exists(file) && ReadEntryCount(file)==modern.entry_counts[name] ? HashFile(file) : "";
                bool patched = sha==modern.installed_sha256["redraw"][name];
                installed |= patched;
                matches &= patched || sha==modern.original_sha256[name];
            }
            // 同名目录可能曾经安装过其他版本，历史备份不能证明此刻的图包适用。
            Require(matches || !installed || File.Exists(p.Pending),
                    "仅有一份美术封包可识别为本版，另一份异常。请先恢复配套的美术封包。");
            if (matches || File.Exists(p.Pending))
            {
                foreach (string name in art)
                {
                    old.original_sha256[name]=modern.original_sha256[name];
                    old.entry_counts[name]=modern.entry_counts[name];
                    foreach (var group in old.installed_sha256) group.Value[name]=modern.installed_sha256[group.Key][name];
                }
                p.Targets=Archives;
            }
            else p.Notes.Add("1.1 版仅处理正文、排版与字库，保留原有章节和 PLOY 图片。");
        }
        string longest = Path.Combine(p.Root, new string('0',32), "before", @"fonts\font_replace-54.bin");
        Require(longest.Length <= 259 && Path.GetDirectoryName(longest).Length <= 247,
                "备份目录路径过长，请改用较短的游戏目录。");
        return p;
    }

    private static string Sha(string path)
    {
        return File.Exists(path) ? HashFile(path) : "";
    }

    private static void Scan(Plan p, bool installing)
    {
        CheckLauncher(p);
        foreach (string name in p.Targets)
            {
                string file=FileAt(p.Game,name);
                p.Before[name]=Sha(file);
                if (p.Before[name]=="") p.Notes.Add("封包缺失，将尝试用已核验原件重建 " + name);
            }
        p.Current = p.Build.installed_sha256.Values.Any(group => p.Targets.All(n => p.Before[n] == group[n]));
        if (installing && !p.DataOnly) IdentifyExtras(p);
        foreach (string name in p.Targets)
        {
            string cur = p.Before[name], expected = p.Build.original_sha256[name];
            string label;
            if (Known.TryGetValue(cur, out label)) p.Labels.Add(label);
            if (p.DataOnly && (name==Archives[0] || name==Archives[1]))
                Require(cur==expected || label=="MahoyoCHS" || label=="JamYiz" ||
                    p.Build.installed_sha256.Values.Any(g=>g[name]==cur), "无法确认 1.1 封包来源：" + name);
            if (cur == expected) { p.Source[name] = FileAt(p.Game,name); continue; }
            foreach (string dir in new[] { p.Original, Path.Combine(p.Root,"原版"), Path.GetDirectoryName(p.Original),
                Path.Combine(p.Game,"Yozora.Originals"), Path.Combine(p.Game,"Mahoyo-Backup-"+p.Build.build_id) })
            {
                string file = FileAt(dir,name);
                if (!File.Exists(file)) continue;
                if (HashFile(file) != expected) { p.Notes.Add("跳过不匹配的备份 " + file); continue; }
                p.Source[name] = file;
                p.Notes.Add(name + " 使用已核验原件 " + dir);
                break;
            }
            if (p.Source.ContainsKey(name)) continue;
            // 从老版简中封包直接升级时，不能把它登记为 Steam 原版。
            if (installing && (name == Archives[0] || name == Archives[1]) &&
                (label == "JamYiz" || label == "MahoyoCHS") &&
                File.Exists(FileAt(p.Game,name)) && ReadEntryCount(FileAt(p.Game,name)) == p.Build.entry_counts[name])
            {
                p.Source[name] = FileAt(p.Game,name);
                p.Partial.Add(name);
                continue;
            }
            if (p.Build.installed_sha256.Values.Any(group => group[name] == cur) && File.Exists(p.Active))
            {
                var old = ReadRecord(p,p.Active);
                var item = old.Files.SingleOrDefault(e => e.Name == name);
                if (item != null && Known.ContainsKey(item.Before) && (name == Archives[0] || name == Archives[1]))
                {
                    string prev = Stored(p,old,item);
                    Require(HashFile(prev) == item.Before, "安装前文件校验失败：" + name);
                    p.Source[name] = prev;
                    p.Partial.Add(name);
                    continue;
                }
            }
            throw new InvalidDataException("缺少可校验的 Steam " + p.Build.version + " 原件 " + name +
                "。请保留旧补丁的备份，先用原安装器还原或在 Steam 验证游戏完整性。");
        }
    }

    private static string Summary(Plan p)
    {
        var info = new List<string>(p.Notes);
        if (p.Labels.Count != 0) info.Insert(0, "识别到 " + String.Join("、",p.Labels));
        if (p.Extra.Count != 0) info.Add("备份并停用 " + p.Extra.Count + " 个旧文件，保留存档和其他插件。");
        if (p.Unknown.Count != 0) info.Add("无法确认来源，默认保留 " + String.Join("、",p.Unknown.Keys));
        if (p.Partial.Count != 0) info.Add("原版备份不全，将校验重建结果并保留安装前版本。");
        if (p.Launcher != null) info.Add("将用核验过的 Steam " + p.Build.version + " 主程序替换旧启动器。");
        return String.Join(Environment.NewLine,info);
    }

    internal static InstallStatus InspectStatus(string path)
    {
        if (String.IsNullOrWhiteSpace(path)) return new InstallStatus("请先选择游戏目录。", StatusTone.Neutral, null);
        try
        {
            using (var bundle = new Bundle())
            {
                Plan p = Locate(path,bundle.Manifest);
                if (File.Exists(p.Pending))
                    return new InstallStatus("上次操作未完成，请点击安装或卸载进行恢复。",StatusTone.Error,null);
                Scan(p,true);
                var visual = VisualRedirects.Inspect(p.Game,p.Build.build_id);
                bool? jp = visual == VisualState.Japanese ? (bool?)true :
                           visual == VisualState.Original ? (bool?)false : null;
                bool active = p.Current && p.Extra.Count == 0 && p.Launcher == null;
                string state = "Steam " + p.Build.version + " · " + (active ? "已安装 v1.3" :
                    p.Labels.Count > 0 ? "检测到旧补丁，可备份并迁移" : "已就绪");
                if (p.Unknown.Count > 0) state += "，有待确认的插件";
                string detail = active && p.Targets.Length==4 && !p.DataOnly && p.Unknown.Count==0 && p.Partial.Count==0 ?
                    "已核对字库、正文和两份美术封包。可重新安装或卸载。" : Summary(p);
                return new InstallStatus(state,active ? StatusTone.Success : StatusTone.Info,
                    active ? jp : null, detail.Length==0 ? null : detail);
            }
        }
        catch (InvalidDataException ex) { return new InstallStatus("请先检查游戏目录或原版文件",StatusTone.Error,null,ex.Message); }
    }

    private static void SaveOriginals(Plan p, Action<string> log)
    {
        foreach (string name in p.Targets)
        {
            if (p.Partial.Contains(name)) continue;
            string expected = p.Build.original_sha256[name];
            string dest = FileAt(p.Original,name);
            if (p.Source[name] == dest) continue;
            if (File.Exists(dest))
            {
                if (HashFile(dest) == expected) { p.Source[name]=dest; continue; }
                dest = FileAt(Path.Combine(p.Root,"原版"),name);
                if (File.Exists(dest))
                {
                    Require(HashFile(dest)==expected, "两份原件备份均不匹配，已保留现有文件：" + name);
                    p.Source[name]=dest; continue;
                }
            }
            Directory.CreateDirectory(Path.GetDirectoryName(dest));
            string tmp=CheckPath(dest+"."+Guid.NewGuid().ToString("N"));
            try
            {
                log("正在备份原版 " + name);
                CopyArchive(p.Source[name],tmp);
                Require(HashFile(tmp)==expected,"备份校验失败：" + name);
                File.Move(tmp,dest);
                p.Source[name]=dest;
            }
            finally { if (File.Exists(tmp)) File.Delete(tmp); }
        }
    }


    // 所有路径都由本机生成。记录中的相对名只接受固定白名单，禁止按记录指定外部路径。
    public sealed class Change
    {
        public string Name {get;set;}
        public string Before {get;set;}
        public string After {get;set;}
    }
    public sealed class Record
    {
        public string Id {get;set;}
        public List<Change> Files {get;set;}
    }
    private static string Folder(Plan p, Record r) { return CheckPath(Path.Combine(p.Root,r.Id)); }
    private static string Stored(Plan p, Record r, Change change)
    {
        return FileAt(Path.Combine(Folder(p,r),"before"),change.Name);
    }
    private static string Next(Plan p, Record r, string name)
    {
        return FileAt(Path.Combine(Folder(p,r),"after"),name);
    }
    private static bool IsVisual(string name) { return name=="data00000.hfa" || name=="data02900.hfa"; }

    private static Record ReadRecord(Plan p, string file)
    {
        Require(new FileInfo(file).Length <= 65536,"备份记录异常。");
        Record r = new JavaScriptSerializer().Deserialize<Record>(File.ReadAllText(file));
        Require(r!=null && r.Id!=null && System.Text.RegularExpressions.Regex.IsMatch(r.Id,@"\A[0-9a-f]{32}\z")
            && r.Files!=null && r.Files.Count>0,"备份记录损坏。");
        var seen=new HashSet<string>();
        foreach (var item in r.Files)
        {
            Require(item!=null && item.Name!=null && seen.Add(item.Name) && (p.Targets.Contains(item.Name) ||
                IsVisual(item.Name) || Extras.ContainsKey(item.Name) || item.Name==Main), "备份文件名不受支持。");
            Require(new[]{item.Before,item.After}.All(s=>s!=null && (s=="" ||
                System.Text.RegularExpressions.Regex.IsMatch(s,@"\A[0-9a-f]{64}\z"))) && item.Before!=item.After,"备份记录校验字段有误。");
            Require(!p.DataOnly || p.Targets.Contains(item.Name) || IsVisual(item.Name),
                    "恢复旧启动器或插件前，请先还原同版主程序。");
            if (item.Name==Main)
                Require((Launchers.Contains(item.Before) && item.After==p.SteamExe) || (item.Before==p.SteamExe && Launchers.Contains(item.After)),"旧启动器记录异常。");
            if (Extras.ContainsKey(item.Name))
                Require((item.Before=="" || Extras[item.Name].Contains(item.Before) || IsOptional(item.Name)) &&
                        (item.After=="" || Extras[item.Name].Contains(item.After) || IsOptional(item.Name)), "旧文件记录异常。");
        }
        return r;
    }

    private static bool IsOptional(string name)
    {
        return String.Equals(name,Proxy,StringComparison.OrdinalIgnoreCase) ||
               String.Equals(name,"woh_data.dll",StringComparison.OrdinalIgnoreCase);
    }
    private static void Mark(Plan p, Record r)
    {
        string tmp=FileAt(Folder(p,r),"state.tmp");
        byte[] bytes=Encoding.UTF8.GetBytes(new JavaScriptSerializer().Serialize(r));
        using (var f=new FileStream(tmp,FileMode.CreateNew,FileAccess.Write,FileShare.None))
        { f.Write(bytes,0,bytes.Length); f.Flush(true); }
        File.Move(tmp,p.Pending);
    }

    private static void RollBack(Plan p, Record r, Action<string> log)
    {
        VerifyGameClosed();
        var reverse = r.Files.AsEnumerable().Reverse().ToList();
        // 先检查整个事务，确认没有后来修改的文件，再执行逆序回退。
        var todo = new List<Change>();
        foreach (var e in reverse)
        {
            string current=Sha(FileAt(p.Game,e.Name));
            if (current==e.Before) continue;
            Require(current==e.After && (e.Before=="" || Sha(Stored(p,r,e))==e.Before),
                    "回滚遇到新改动或备份缺失，已保留现场：" + e.Name);
            todo.Add(e);
        }
        foreach (var e in todo)
        {
            string live=FileAt(p.Game,e.Name);
            string prev=Stored(p,r,e);
            string next=Next(p,r,e.Name);
            Require(Sha(live)==e.After,"回滚前文件被改动：" + e.Name);
            if (e.Before=="") File.Move(live,next);
            else if (e.After=="") File.Move(prev,live);
            else File.Replace(prev,live,next);
            Require(Sha(live)==e.Before, "回滚校验失败：" + e.Name);
            log("已回滚 " + e.Name);
        }
        File.Delete(p.Pending);
    }

    private static void Commit(Plan p, Record r, bool save, bool uninstall, Action<string> log)
    {
        VerifyGameClosed();
        foreach (var pair in p.Before)
            Require(Sha(FileAt(p.Game,pair.Key))==pair.Value,"准备期间文件发生变化：" + pair.Key);
        foreach (var e in r.Files)
        {
            string prev=Stored(p,r,e);
            Directory.CreateDirectory(Path.GetDirectoryName(prev));
            Require(!File.Exists(prev) && Sha(FileAt(p.Game,e.Name))==e.Before,"替换前状态不符：" + e.Name);
            if (e.After!="") Require(Sha(Next(p,r,e.Name))==e.After,"暂存文件校验失败：" + e.Name);
        }
        VerifyGameClosed();
        Mark(p,r);
        string archived=FileAt(Folder(p,r),"上一份记录.json");
        bool moved=false;
        try
        {
            foreach (var e in r.Files)
            {
                string live=FileAt(p.Game,e.Name);
                if (e.After=="") File.Move(live,Stored(p,r,e));
                else if (e.Before=="") File.Move(Next(p,r,e.Name),live);
                else File.Replace(Next(p,r,e.Name),live,Stored(p,r,e));
                log((e.After=="" ? "已备份并停用 " : "已替换 ") + e.Name);
            }
            foreach (var e in r.Files)
            {
                Require(Sha(FileAt(p.Game,e.Name))==e.After,"安装后校验失败：" + e.Name);
                if (e.Before!="") Require(Sha(Stored(p,r,e))==e.Before,"安装前备份校验失败：" + e.Name);
            }
            if ((save || uninstall) && File.Exists(p.Active))
            {
                File.Move(p.Active,archived);
                moved=true;
            }
            if (save) File.Move(p.Pending,p.Active);
            else File.Delete(p.Pending);
        }
        catch (Exception failure)
        {
            try
            {
                if (moved) File.Move(archived,p.Active);
                RollBack(p,r,log);
            }
            catch (Exception undo)
            {
                throw new IOException("未能完整回滚，已保留现场 " + p.Root + "。"+failure.Message+" "+undo.Message,failure);
            }
            throw new IOException("操作失败，已回到操作前状态。" + failure.Message,failure);
        }
    }

    private static void Clean(Plan p, Record r, bool committed, bool save, Action<string> log)
    {
        if (File.Exists(p.Pending)) return;
        try
        {
            foreach (var e in r.Files)
            {
                string temp=Next(p,r,e.Name);
                if (File.Exists(temp)) File.Delete(temp);
                if (!committed || e.Before=="" || (save && !(p.Targets.Contains(e.Name) && e.Before==p.Build.original_sha256[e.Name]))) continue;
                string prior=Stored(p,r,e);
                // 不删除未知文件或用户自建修改。仅清掉可从原件或本安装包再生的重复副本。
                if (p.Targets.Contains(e.Name) && (e.Before==p.Build.original_sha256[e.Name] ||
                    p.Build.installed_sha256.Values.Any(group=>group[e.Name]==e.Before)))
                    File.Delete(prior);
                else if (IsVisual(e.Name) && e.After!="" && e.Before!="") File.Delete(prior);
            }
            foreach (string part in new[]{@"before\fonts",@"after\fonts","before","after",""})
            {
                string dir=CheckPath(Path.Combine(Folder(p,r),part));
                if (Directory.Exists(dir) && !Directory.EnumerateFileSystemEntries(dir).Any()) Directory.Delete(dir);
            }
        }
        catch (IOException ex) { log("已保留工作目录。" + ex.Message); }
        catch (UnauthorizedAccessException ex) { log("无法清理暂存文件。" + ex.Message); }
    }


    private static void Add(Plan p, Record r, string name, string before, string after)
    {
        if (before==after) return;
        Directory.CreateDirectory(Path.GetDirectoryName(Next(p,r,name)));
        r.Files.Add(new Change { Name=name, Before=before, After=after });
    }

    private static void PrepareRestore(Plan p, Record r, Record old)
    {
        foreach (var e in old.Files)
        {
            string live=Sha(FileAt(p.Game,e.Name));
            if (live==e.Before) continue;
            Require(live==e.After || (p.Targets.Contains(e.Name) &&
                    p.Build.installed_sha256.Values.Any(group=>group[e.Name]==live)),
                    "安装后该文件又有变化，为避免覆盖已停止：" + e.Name);
            if (e.Before=="" && p.Targets.Contains(e.Name))
            {
                // 安装前缺失的封包还原为 Steam 原件，不能再次删掉它。
                string expected=p.Build.original_sha256[e.Name];
                Require(!p.Partial.Contains(e.Name),"找不到可恢复的原件：" + e.Name);
                if (live!=expected)
                {
                    Add(p,r,e.Name,live,expected);
                    CopyArchive(p.Source[e.Name],Next(p,r,e.Name));
                }
                continue;
            }
            Require(e.Before!="","安装前记录不完整，请改用还原 Steam 原版。");
            Directory.CreateDirectory(Path.GetDirectoryName(FileAt(p.Game,e.Name)));
            string prev=Stored(p,old,e);
            if (!File.Exists(prev) && p.Targets.Contains(e.Name) && e.Before==p.Build.original_sha256[e.Name])
                prev=p.Source[e.Name];
            Require(Sha(prev)==e.Before,"找不到核验通过的安装前文件：" + e.Name);
            Add(p,r,e.Name,live,e.Before);
            CopyArchive(prev,Next(p,r,e.Name));
        }
    }

    private static void PrepareMain(Plan p, Record r, Bundle bundle, bool install, bool redraw, bool japanese, Action<string> log)
    {
        var originals=p.Build.original_sha256;
        var after=install ? p.Build.installed_sha256[redraw ? "redraw" : "original"] : originals;
        if (install)
        {
            foreach (var f in p.Extra) Add(p,r,f.Key,f.Value,"");
            if (p.Launcher!=null)
            {
                Add(p,r,Main,p.Before[Main],p.SteamExe);
                RestoreLauncher(p,Next(p,r,Main));
            }
        }
        foreach (string n in p.Targets)
        {
            if (p.Before[n]==after[n]) continue;
            Add(p,r,n,p.Before[n],after[n]);
            string dest=Next(p,r,n);
            if (install)
            {
                log("正在重建 " + n);
                string expected=p.Partial.Contains(n) ? HashFile(p.Source[n]) : originals[n];
                Require(!p.Partial.Contains(n) || Known.ContainsKey(expected),"缺少匹配的重建来源：" + n);
                StageArchive(p.Source[n],dest,bundle,n,redraw,expected);
            }
            else CopyArchive(p.Source[n],dest);
        }
        // 在独立副本改 OP 与标题头，和主封包一起提交，避免原地写入文件的其他硬链接。
        var visual=VisualRedirects.Prepare(p.Game,p.Build.build_id,install && japanese);
        foreach (string n in visual.Names())
        {
            string sha=HashFile(FileAt(p.Game,n));
            Add(p,r,n,sha,"");
            string dest=Next(p,r,n);
            visual.Stage(n,dest);
            r.Files.Last().After=HashFile(dest);
        }
    }

    private static void Space(Plan p, bool install, bool japanese, bool previous)
    {
        long needed=0;
        foreach (string n in p.Targets)
        {
            long size=new FileInfo(p.Source[n]).Length;
            if (install && !p.Partial.Contains(n) && p.Source[n] != Path.Combine(p.Original,n) &&
                p.Source[n] != Path.Combine(p.Root,"原版",n) && !File.Exists(Path.Combine(p.Original,n))) needed+=size;
            if (previous || !(install ? p.Current : p.Before[n]==p.Build.original_sha256[n]))
                needed+=size;
        }
        if (!previous)
            foreach (string n in VisualRedirects.Prepare(p.Game,p.Build.build_id,install && japanese).Names())
                needed+=new FileInfo(FileAt(p.Game,n)).Length;
        if (needed==0) return;
        needed+=100L*1024*1024;
        var drive=new DriveInfo(Path.GetPathRoot(p.Game));
        Require(drive.AvailableFreeSpace>=needed,"备份和暂存空间不足，请在游戏盘预留约 "+
            Math.Ceiling(needed/1073741824.0)+" GiB。");
    }

    private static void Apply(DirectoryInfo game, bool install, bool redraw, bool japanese, Action<string> log,
                              Func<string,bool> ask, bool restore, bool isolate)
    {
        VerifyGameClosed();
        using (var bundle=new Bundle())
        {
            Plan p=Locate(game.FullName,bundle.Manifest);
            if (File.Exists(p.Pending))
            {
                Record pending=ReadRecord(p,p.Pending);
                if (pending.Files.Any(e=>IsOptional(e.Name) && e.Before!="" && !Extras[e.Name].Contains(e.Before)))
                    Require(isolate || (ask!=null && ask("上次停用了未知来源的插件。是否确认恢复安装前文件？")),
                            "未授权还原来源不明的插件，请保留备份并检查。");
                log("上次操作中断，先恢复中断前的文件。");
                RollBack(p,pending,log);
                Clean(p,pending,false,false,log);
                p=Locate(game.FullName,bundle.Manifest);
            }
            Scan(p,install);
            log("游戏数据版本 " + p.Build.version + " · " + p.Build.build_id);
            string details=Summary(p);
            if (details.Length>0) log(details);
            bool active=File.Exists(p.Active);
            bool previous=restore;
            if (install && p.Unknown.Count>0)
            {
                string list=String.Join("、",p.Unknown.Keys);
                if (isolate || (ask!=null && ask("无法确认 "+list+" 的来源，可能是画质插件。是否也备份并停用？\n选「否」将原样保留，可能影响显示。")))
                    foreach (var item in p.Unknown) p.Extra.Add(item.Key,item.Value);
                else log("已保留未识别插件，请留意可能的显示冲突：" + list);
            }
            if (!install)
            {
                Require(!restore || active,"此目录没有可恢复的安装前记录。");
                Require(p.Launcher==null, "检测到旧启动器，请先用对应安装器还原，或选择安装本版。");
                if (active && ask!=null)
                    previous=ask("是否恢复安装前的补丁和插件？这会重新启用当时停用的文件。\n选「否」将还原 Steam 原版，旧补丁保留在备份目录。");
                Require(previous || p.Partial.Count==0,"未找到完整原版备份。请选择恢复安装前版本，或使用 Steam 验证完整性。");
                Require(previous || p.Current || p.Targets.All(n=>p.Before[n]==p.Build.original_sha256[n] ||
                    p.Build.installed_sha256.Values.Any(group=>group[n]==p.Before[n])),
                    "检测到其他版本或后续修改，不能直接卸载本版。请先安装本版或使用对应补丁的还原功能。");
            }
            var r=new Record { Id=Guid.NewGuid().ToString("N"), Files=new List<Change>() };
            bool save=install && (!p.Current && p.Targets.Any(n=>p.Before[n]!="" &&
                p.Before[n]!=p.Build.original_sha256[n]) || p.Launcher!=null || p.Extra.Count>0);
            // 在已迁移的版本上再次清理后来加入的残留时，保住第一次迁移的恢复记录。
            bool supplemental=active && p.Current && save;
            if (supplemental) save=false;
            Space(p,install,japanese,previous);
            bool committed=false;
            try
            {
                if (install) SaveOriginals(p,log);
                if (previous) PrepareRestore(p,r,ReadRecord(p,p.Active));
                else PrepareMain(p,r,bundle,install,redraw,japanese,log);
                if (r.Files.Count==0)
                {
                    log(install ? "已安装本版，无需重复安装。" : "已经是所选版本。");
                    return;
                }
                Commit(p,r,save,!install,log);
                committed=true;
                log(install ? "安装成功。请进入游戏，选择简体中文。" :
                    (previous ? "已恢复安装前文件并通过校验。" : "卸载成功，Steam 原版封包已还原。"));
                if (install) log("请保留备份 " + p.Original);
                if (supplemental) log("新增残留已单独保留在 " + Folder(p,r) + "，卸载时仍可退回首次迁移前的版本。");
            }
            finally { Clean(p,r,committed,save,log); }
        }
    }
}
