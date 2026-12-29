using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;

namespace AssetInventory
{
    internal sealed class Asset
    {
        internal string Name, Path, Owner, Note;
        internal int Kind;
        internal long Bytes;
        internal bool Partial;
    }

    // Each scan has its own discovery table and hard-link IDs. No snapshot is loaded.
    internal sealed class Inventory
    {
        internal const int App=0, Cli=1, Plugin=2, Skill=3, Mcp=4, Flow=5,
            Model=6, Source=7, Runtime=8, Cache=9, Other=10, Embedded=11;
        internal static readonly string[] Titles = {
            "应用与软件", "命令行工具", "插件与扩展", "Skill", "本地 MCP 与相关文件",
            "工作流", "本地模型权重", "下载项目与源代码", "运行环境与依赖",
            "缓存与其他版本", "其他本地 AI 文件", "软件内置模型"
        };
        static readonly int[] Order = { Model, Embedded, Skill, Mcp, Flow, Plugin, Cli, App, Source, Runtime, Other, Cache };
        static readonly StringComparer Ignore = StringComparer.OrdinalIgnoreCase;
        readonly Dictionary<string,Asset> roots = new Dictionary<string,Asset>(Ignore);
        readonly Dictionary<string,bool> safeDirs = new Dictionary<string,bool>(Ignore);
        readonly HashSet<string> linked = new HashSet<string>(Ignore);
        readonly HashSet<string> drives = new HashSet<string>(Ignore);
        readonly string home, local, roaming, programs, programFiles;
        internal readonly List<Asset> Items = new List<Asset>();
        internal int Errors, Duplicates;
        internal long Files;
        internal volatile int[] Found;
        internal volatile int Active = -1;
        internal volatile int Completed;
        internal DateTime Finished;

        internal Inventory()
        {
            home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            roaming = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
            programs = Join(local, "Programs");
            foreach (var d in DriveInfo.GetDrives())
                if (d.DriveType == DriveType.Fixed) drives.Add(d.Name);
        }
        static string Join(string parent, string sub)
        {
            return String.IsNullOrEmpty(parent) ? null : Path.Combine(parent, sub.Replace('/', '\\'));
        }
        static string Leaf(string path) { return Path.GetFileName(path); }
        static readonly Regex Private = new Regex(
            @"^(?:\.env(?:\..*)?|\.ssh|\.aws|\.gnupg|\.azure|\.git|\.sandbox-secrets|private|history|session[s]?|session-env|archived_sessions|archives_sessions|chats?|conversations?|attachments?|accounts?|media_cas|logs?|crashes|backups?|user data|browser[_-]data|local storage|login data|keychain|codex-history|credentials?|secrets?|tokens?|cookies?|auth)$|(?:^|[-_.])(?:auth|token|credential|password|secret|cookie|api[-_]?key)s?(?:[-_.]|$)|\.(?:pem|pfx|key|kdbx|dpapi|log|sqlite3?|db|jsonl)$",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);
        const int Unavailable = 0x400 | 0x1000 | 0x40000 | 0x400000; // link, offline or recall
        static bool Allowed(string path) { return !Private.IsMatch(Leaf(path)); }

        // Check ancestors, too, so even an indirect junction cannot redirect a known location.
        bool Safe(string path)
        {
            if (String.IsNullOrEmpty(path) || path.Length < 3 || path[1] != ':' ||
                !drives.Contains(Path.GetPathRoot(path))) return false;
            if (path.Length == 3) return true;
            bool cached;
            if (safeDirs.TryGetValue(path, out cached)) return cached;
            if (!Allowed(path) || !Safe(Path.GetDirectoryName(path))) return false;
            try
            {
                var a = File.GetAttributes(path);
                bool ok = ((int)a & Unavailable) == 0;
                if ((a & FileAttributes.Directory) != 0) safeDirs[path] = ok;
                return ok;
            }
            catch (FileNotFoundException) { }
            catch (DirectoryNotFoundException) { }
            catch (IOException) { Errors++; }
            catch (UnauthorizedAccessException) { Errors++; }
            return false;
        }
        static string[] None = new string[0];
        string[] Children(string path, bool directoriesOnly = false)
        {
            if (!Safe(path) || !Directory.Exists(path)) return None;
            try
            {
                var names = directoriesOnly ? Directory.GetDirectories(path) : Directory.GetFileSystemEntries(path);
                return names.Where(p => Allowed(p) && Safe(p)).ToArray();
            }
            catch (IOException) { Errors++; }
            catch (UnauthorizedAccessException) { Errors++; }
            return None;
        }
        string[] Dirs(string path) { return Children(path, true); }
        void Add(string path, int kind, string name = null, string owner = "", string note = "")
        {
            if (!Safe(path)) return;
            roots[path] = new Asset { Path=path, Kind=kind, Name=name ?? Leaf(path), Owner=owner, Note=note };
        }
        void Skills(string dir, string owner, string origin = "")
        {
            foreach (var skill in Dirs(dir))
            {
                string file = Join(skill, "SKILL.md");
                if (Safe(file) && File.Exists(file)) Add(skill, Skill, null, owner, origin);
            }
        }
        void PluginDir(string dir, string owner, string name = null)
        {
            name = name ?? Leaf(dir);
            Add(dir, Plugin, name, owner, "按本地文件统计，附属 Skill 和 MCP 单列");
            Skills(Join(dir, "skills"), owner, name);
            foreach (var file in new[]{"mcp.json",".mcp.json","server.mjs"})
                Add(Join(dir, file), Mcp, name + " · " + file, owner, "仅统计文件大小");
        }
        void Bundles(string folder, string owner)
        {
            foreach (var vendor in Dirs(folder))
                foreach (var plugin in Dirs(Join(vendor, "plugins"))) PluginDir(plugin, owner);
        }
        void StoreApps()
        {
            const string key = @"Software\Classes\Local Settings\Software\Microsoft\Windows\CurrentVersion\AppModel\Repository\Packages";
            try
            {
                using (var packages = Registry.CurrentUser.OpenSubKey(key))
                {
                    if (packages == null) return;
                    foreach (var id in packages.GetSubKeyNames())
                    {
                        if (!Regex.IsMatch(id, @"^(OpenAI\.Codex(?:PrimaryRuntime[^_]*)?|OpenAI\.ChatGPT|Claude)_", RegexOptions.IgnoreCase)) continue;
                        using (var entry = packages.OpenSubKey(id))
                        {
                            var root = entry == null ? null : entry.GetValue("PackageRootFolder", null, RegistryValueOptions.DoNotExpandEnvironmentNames) as string;
                            if (String.IsNullOrEmpty(root) || root.Length < 4 || root[1] != ':' || root[2] != '\\' ||
                                !Ignore.Equals(Leaf(root), id) || !Ignore.Equals(Leaf(Path.GetDirectoryName(root)), "WindowsApps") ||
                                root.Contains("..") || !Safe(root)) continue;
                            string product = id.Split('_')[0];
                            if (product.Contains("PrimaryRuntime"))
                            {
                                Add(root, Runtime, "Codex Primary Runtime", "Codex");
                                Bundles(Join(root, "plugins"), "Codex");
                            }
                            else
                            {
                                Add(root, App, product, "", "Microsoft Store");
                                if (product != "OpenAI.Codex") continue;
                                var res = Join(root, "app/resources");
                                Add(Join(res, "codex.exe"), Cli, "Codex CLI", "Codex");
                                Add(Join(res, "cua_node"), Runtime, "电脑操作运行时", "Codex");
                                Bundles(Join(res, "plugins"), "Codex");
                                Skills(Join(res, "skills/skills/.curated"), "Codex", "桌面应用随附");
                            }
                        }
                    }
                }
            }
            catch (System.Security.SecurityException) { Errors++; }
            catch (UnauthorizedAccessException) { Errors++; }
            catch (IOException) { Errors++; }
            catch (ArgumentException) { Errors++; }
        }
        static readonly Regex Weight = new Regex(@"\.(gguf|safetensors|ckpt|pth(?:\.tar)?|pt|onnx|tflite|ggml|sft|bin)$",RegexOptions.IgnoreCase);
        void FindFiles(string root, int kind, string owner, string note)
        {
            foreach (var p in Children(root))
            {
                if (Directory.Exists(p)) FindFiles(p, kind, owner, note);
                else if (kind == Flow ? p.EndsWith(".json", StringComparison.OrdinalIgnoreCase) : Weight.IsMatch(p))
                    Add(p, kind, null, owner, note);
            }
        }
        void Comfy(string core)
        {
            if (!Safe(core)) return;
            Add(core, App, "ComfyUI", "Comfy", "不计输入、输出和临时目录");
            Add(Join(core, ".venv"), Runtime, "Python 虚拟环境", "Comfy");
            foreach (var p in Children(Join(core,"custom_nodes")))
                if (!Leaf(p).StartsWith("_") && !Leaf(p).StartsWith(".") && (Directory.Exists(p) || p.EndsWith(".py")))
                    Add(p, Plugin, null, "Comfy");
            foreach (var user in Dirs(Join(core,"user")))
                FindFiles(Join(user,"workflows"), Flow, "Comfy", "工作流文件");
            FindFiles(Join(core,"models"), Model, "Comfy", "模型目录");
        }
        void Discover()
        {
            StoreApps();
            foreach (string app in new[]{"t3code","DeepSeek Harness","Antigravity","LM Studio","Ollama","Claude","ChatGPT","Cursor","Windsurf","Jan","ComfyUI","AnythingLLM"})
                Add(Join(programs, app), App, app == "t3code" ? "T3 Code" : app);
            foreach (string app in new[]{"Comfy Desktop","Ollama","LM Studio","GPT4All","Jan","AnythingLLM"})
                Add(Join(programFiles, app), App, app);
            foreach (var app in Dirs(Join(local,"AnthropicClaude")))
                if (Leaf(app).StartsWith("app-")) Add(app, App, "Claude " + Leaf(app).Substring(4));
            foreach (var app in new[]{"Claude","ChatGPT","Ollama","Cursor","Windsurf"})
                foreach (var version in Dirs(Join(local,app)))
                    if (Leaf(version).StartsWith("app-")) Add(version, App, app + " " + Leaf(version).Substring(4));
            Add(Join(local,"Doubao/Application"), App,"豆包");
            Add(Join(local,"JianyingHubMCP/runtime-builds"), Mcp,"剪映 MCP");
            Add(Join(programFiles,"Microsoft Office/root/Office16/AI"),Embedded,"Office · 内置模型");
            Add(Join(roaming,"baidu/BaiduNetdisk/module/AiEngine/model/ocr"),Embedded,"百度网盘 · OCR");
            foreach (var ver in Dirs(Join(programFiles, "Tencent/WeMeet")))
                if (Regex.IsMatch(Leaf(ver),@"^[\d.]+$"))
                    foreach (var sub in new[]{"sr_model","sr_model_all","ytface_tracker"})
                        Add(Join(ver,"resources/raw/"+sub),Embedded,"腾讯会议 · "+sub);
            foreach (var host in new[]{".agents",".codex",".claude",".gemini",".cursor",".windsurf",".copilot"})
            {
                var folder = Join(home, host);
                string owner = host == ".agents" ? "通用" : host == ".codex" ? "Codex" : host.Substring(1);
                Skills(Join(folder,"skills"),owner);
                Skills(Join(folder,"skills/.system"),owner,"系统随附");
                foreach (string file in new[]{"mcp.json",".mcp.json"}) Add(Join(folder,file),Mcp,owner+" · "+file,owner,"仅统计文件大小");
                foreach (var vendor in Dirs(Join(folder,"plugins/cache")))
                    foreach (var pkg in Dirs(vendor))
                        foreach (var version in Dirs(pkg))
                            PluginDir(version,owner, Leaf(pkg)+" "+Leaf(version));
            }
            var codex = Join(home,".codex");
            Add(Join(codex,"plugins/.plugin-appserver"),Runtime,"插件宿主","Codex");
            Add(Join(codex,".tmp/plugins/plugins"),Cache,"插件市场缓存","Codex");
            Add(Join(codex,"cache"),Cache,"Codex 缓存","Codex");
            Add(Join(codex,"generated_images"),Other,"生成图片","Codex");
            Add(Join(local,"OpenAI/Codex/runtimes"),Runtime,"Codex 运行时","Codex");
            foreach (var dir in Dirs(Join(local,"OpenAI/Codex/bin"))) Add(dir,Cli,"Codex · "+Leaf(dir),"Codex");
            foreach (var dir in Dirs(Join(home,".cache/codex-runtimes")))
            {
                Add(dir,Runtime,null,"Codex");
                Bundles(Join(dir,"plugins"),"Codex");
            }
            foreach (var host in new[]{"antigravity","antigravity-cli"})
            {
                var dir = Join(home,".gemini/"+host);
                Skills(Join(dir,"builtin/skills"),"Gemini",host);
                foreach (var p in Dirs(Join(dir,"builtin/plugins"))) PluginDir(p,"Gemini");
                Add(Join(dir,"lib"),Runtime,host+" · 依赖");
            }
            foreach (var extRoot in new[]{".vscode/extensions",".cursor/extensions",".windsurf/extensions"})
                foreach (var p in Dirs(Join(home,extRoot)))
                    if (Regex.IsMatch(Leaf(p),@"^(github\.copilot|openai\.chatgpt|anthropic\.claude|continue\.continue|saoudrizwan\.claude-dev|rooveterinaryinc\.roo-cline)",RegexOptions.IgnoreCase))
                        Add(p,Plugin,null,"",extRoot);
            foreach (var p in Dirs(Join(home,".dsh/profiles")))
            {
                var nm = Join(p,"node_modules");
                Add(nm,Runtime,"DSH · 附属依赖","DSH");
                foreach (var dep in Dirs(nm)) if (Leaf(dep).StartsWith("dsh-")) PluginDir(dep,"DSH");
            }
            foreach (var sub in new[]{"dsh-runtimes","tools","bin"})
                foreach (var p in Children(Join(home,".dsh/"+sub))) Add(p,Runtime,null,"DSH");
            var t3 = Join(home,".t3");
            foreach (var p in Dirs(Join(t3,"tools/codex"))) Add(p,Cli,"Codex CLI · "+Leaf(p),"T3");
            Add(Join(t3,"bin/t3.cmd"),Cli,"T3 启动入口","T3");
            Add(Join(t3,"caches"),Cache,"T3 缓存","T3");
            FindFiles(Join(t3,"userdata/speech/models"),Model,"T3","语音模型");
            foreach (var file in new[]{"claude","codex","gemini","ollama","aider","opencode"})
            {
                Add(Join(home,".local/bin/"+file+".exe"),Cli,file);
                Add(Join(roaming,"npm/"+file+".cmd"),Cli,file+" · npm");
            }
            foreach (var pkg in new[]{"@openai/codex","@anthropic-ai/claude-code","@google/gemini-cli","opencode-ai","@github/copilot"})
                Add(Join(roaming,"npm/node_modules/"+pkg),Cli,pkg);
            Add(Join(home,".local/share/claude/versions"),Cache,"Claude Code · 历史版本");
            var comfy = Join(local,"Comfy-Desktop");
            Add(Join(comfy,"ComfyUI-Cache"),Cache,"下载缓存","Comfy");
            foreach (var install in Dirs(Join(comfy,"ComfyUI-Installs")))
            {
                Comfy(Join(install,"ComfyUI"));
                Add(Join(install,"standalone-env"),Runtime,"独立环境","Comfy");
            }
            Comfy(Join(home,"ComfyUI"));
            Comfy(Join(home,"Documents/ComfyUI"));
            FindFiles(Join(comfy,"ComfyUI-Shared/models"),Model,"Comfy","共享模型");
            foreach (var folder in new[]{".lmstudio/models",".cache/lm-studio/models",".cache/whisper",".cache/torch/hub/checkpoints",".cache/gpt4all",".cache/clip"})
                FindFiles(Join(home,folder),Model,"",folder);
            Add(Join(home,".ollama/models/blobs"),Model,"Ollama · 模型数据","", "包含模型层和附属数据");
            Add(Join(home,".paddleocr/whl"),Model,"PaddleOCR · 模型包");
            foreach (var repo in Dirs(Join(home,".cache/huggingface/hub")))
            {
                if (!Leaf(repo).StartsWith("models--")) continue;
                FindFiles(repo,Model,"",Leaf(repo));
                Add(repo,Cache,Leaf(repo),"","权重文件单列，无扩展名的数据块计入缓存");
            }
            string downloads = Join(home,"Downloads");
            if (Safe(downloads))
            {
                foreach (var child in Names(downloads).Where(p => Regex.IsMatch(Leaf(p),
                    @"^(?:comfyui|stable-diffusion|ollama|llama\.cpp|chatgpt|openai-|deepseek-|codex-|claude-|faster-whisper|whisper\.cpp|lm[. -]studio|antigravity-|flux-dev|qwen)|\.(?:gguf|safetensors)$",RegexOptions.IgnoreCase)))
                {
                    if (!Safe(child)) continue;
                    if (Directory.Exists(child)) Add(child,Source);
                    else if (Weight.IsMatch(child)) Add(child,Model);
                    else if (Regex.IsMatch(child,@"\.(zip|7z|rar|gz|tar|exe|msi)$",RegexOptions.IgnoreCase)) Add(child,Source);
                }
            }
        }

        string[] Names(string path)
        {
            try { return Directory.GetFileSystemEntries(path); }
            catch (IOException) { Errors++; }
            catch (UnauthorizedAccessException) { Errors++; }
            return None;
        }
        [StructLayout(LayoutKind.Sequential)]
        struct FileInfoNative
        {
            public uint Attributes;
            public System.Runtime.InteropServices.ComTypes.FILETIME Creation, Access, Write;
            public uint Volume, High, Low, Links, IndexHigh, IndexLow;
        }
        [DllImport("kernel32.dll", CharSet=CharSet.Unicode, SetLastError=true)]
        static extern SafeFileHandle CreateFile(string name, uint access, uint share, IntPtr security, uint mode, uint flags, IntPtr template);
        [DllImport("kernel32.dll", SetLastError=true)]
        static extern bool GetFileInformationByHandle(SafeFileHandle handle, out FileInfoNative info);

        long Measure(string path, string root, FileAttributes? known = null)
        {
            try
            {
                var attrs = known ?? File.GetAttributes(path);
                if (((int)attrs & Unavailable) != 0) return 0;
                if ((attrs & FileAttributes.Directory) != 0)
                {
                    long sum = 0;
                    foreach (var entry in new DirectoryInfo(path).EnumerateFileSystemInfos())
                    {
                        string child = entry.FullName;
                        if (roots.ContainsKey(child) || !Allowed(child)) continue;
                        if (path == root && Ignore.Equals(Leaf(root), "ComfyUI") &&
                            Regex.IsMatch(Leaf(child),"^(input|output|temp)$",RegexOptions.IgnoreCase)) continue;
                        sum += Measure(child, root, entry.Attributes);
                    }
                    return sum;
                }
                // Desired access zero requests metadata only. Never read a file's contents.
                using (var h = CreateFile(path,0,7,IntPtr.Zero,3,0x00200000,IntPtr.Zero))
                {
                    FileInfoNative info;
                    if (h.IsInvalid || !GetFileInformationByHandle(h,out info)) { Errors++; return 0; }
                    if ((info.Attributes & Unavailable) != 0) return 0;
                    if (info.Links > 1 && !linked.Add(info.Volume+"-"+info.IndexHigh+"-"+info.IndexLow))
                    { Duplicates++; return 0; }
                    System.Threading.Interlocked.Increment(ref Files);
                    return ((long)info.High << 32) + info.Low;
                }
            }
            catch (IOException) { Errors++; }
            catch (UnauthorizedAccessException) { Errors++; }
            return 0;
        }
        internal Inventory Run()
        {
            Discover();
            Found = Titles.Select((t, k) => roots.Values.Count(a => a.Kind == k)).ToArray();
            foreach (var item in roots.Values.OrderBy(a => Array.IndexOf(Order,a.Kind))
                .ThenByDescending(a => a.Path.Length).ThenBy(a => a.Path, Ignore))
            {
                int errors = Errors, duplicates = Duplicates;
                Active = item.Kind;
                item.Bytes = Measure(item.Path,item.Path);
                Completed++;
                item.Partial = Errors != errors;
                if (!item.Partial && item.Bytes == 0 && duplicates == Duplicates &&
                    (item.Kind == Cache || item.Kind == Other || item.Kind == Runtime || item.Kind == Model || item.Kind == Flow)) continue;
                if (duplicates != Duplicates) item.Note = (item.Note+" · 已扣除重复硬链接").Trim(' ', '·');
                Items.Add(item);
            }
            Finished = DateTime.Now;
            return this;
        }
    }
}
