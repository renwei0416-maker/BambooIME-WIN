using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace BambooIME
{
    public class SchemaChoice
    {
        public string Id;
        public string Title;
        public override string ToString() { return string.IsNullOrEmpty(Title) ? Id : Title + "  (" + Id + ")"; }
    }

    public class MainDictionaryInfo
    {
        public string ProfileId;
        public string ProfileDir;
        public string SchemaId;
        public string SchemaPath;
        public string DictionaryName;
        public string DictFilePath;
        public string ImportPrefix = "dicts/";
        public bool Supported;
        public string Reason = "";
        public int ImportCount;
        public bool HasImportTables;
    }

    public class DictImportResult
    {
        public bool Ok;
        public string Error = "";
        public List<string> Added = new List<string>();
        public List<string> Messages = new List<string>();
    }

    public class UserDictEntry
    {
        public string Name;
        public string Dir;
        public long Bytes;
        public DateTime ModifiedUtc;
    }

    /// <summary>
    /// 词库导入与用户词管理的非界面逻辑：主词库能力检测、import_tables 受控编辑、备份/回滚、
    /// 以及 WeaselDeployer 的 /dict 维护命令。不访问界面。
    /// </summary>
    public static class DictManager
    {
        // 测试可以替换为假的工具执行器；生产环境走 WeaselDeployer.exe。
        public static Func<string, string, int, ToolResult> RunTool = delegate(string exe, string args, int timeout) { return RimeBridge.RunTool(exe, args, timeout); };

        public static string ActiveProfileId()
        {
            return DataStore.GetActiveProfile(DataStore.LoadState());
        }

        public static string ProfileDir(string profileId)
        {
            return Path.Combine(DataStore.Root, DataStore.SanitizeId(profileId));
        }

        public static List<SchemaChoice> EnabledSchemas(string profileDir)
        {
            List<SchemaChoice> result = new List<SchemaChoice>();
            foreach (string id in YamlStore.ReadEnabledSchemaIds(profileDir))
                result.Add(new SchemaChoice { Id = id, Title = YamlStore.SchemaDisplayName(profileDir, id) });
            return result;
        }

        private static string[] SplitLines(string text)
        {
            return text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
        }

        private static string DetectEol(string text)
        {
            return text.IndexOf("\r\n", StringComparison.Ordinal) >= 0 ? "\r\n" : "\n";
        }

        private static int LeadingSpaces(string line)
        {
            int i = 0;
            while (i < line.Length && (line[i] == ' ' || line[i] == '\t')) i++;
            return i;
        }

        private static string StripYamlValue(string raw)
        {
            if (raw == null) return "";
            string s = raw.Trim();
            if (s.Length == 0) return "";
            // 去掉行内注释（仅引号外、前面有空白的 #）
            char quote = '\0';
            for (int i = 0; i < s.Length; i++)
            {
                char c = s[i];
                if (quote != '\0') { if (c == quote) quote = '\0'; continue; }
                if (c == '"' || c == '\'') { quote = c; continue; }
                if (c == '#' && (i == 0 || char.IsWhiteSpace(s[i - 1]))) { s = s.Substring(0, i).Trim(); break; }
            }
            if (s.Length >= 2 && ((s[0] == '"' && s[s.Length - 1] == '"') || (s[0] == '\'' && s[s.Length - 1] == '\'')))
                s = s.Substring(1, s.Length - 2);
            return s.Trim();
        }

        // 读取 schema 顶部 translator: 块内的 dictionary / user_dict
        public static string ReadSchemaTranslatorValue(string schemaText, string key)
        {
            string[] lines = SplitLines(schemaText ?? "");
            int start = -1;
            for (int i = 0; i < lines.Length; i++)
            {
                string l = lines[i];
                if (l.TrimEnd() == "translator:" || l.StartsWith("translator:") && LeadingSpaces(l) == 0) { start = i; break; }
            }
            if (start >= 0)
            {
                for (int j = start + 1; j < lines.Length; j++)
                {
                    string l = lines[j];
                    if (l.Trim().Length == 0 || l.TrimStart().StartsWith("#")) continue;
                    if (LeadingSpaces(l) == 0) break;
                    string t = l.TrimStart();
                    if (t.StartsWith(key + ":"))
                        return StripYamlValue(t.Substring(key.Length + 1));
                }
            }
            return null;
        }

        public static MainDictionaryInfo Describe(string profileDir, string schemaId)
        {
            MainDictionaryInfo info = new MainDictionaryInfo { ProfileDir = profileDir, SchemaId = schemaId };
            if (string.IsNullOrEmpty(schemaId)) { info.Reason = "没有可用的输入方案。"; return info; }
            info.SchemaPath = Path.Combine(profileDir, schemaId + ".schema.yaml");
            if (!File.Exists(info.SchemaPath)) { info.Reason = "找不到方案文件 " + info.SchemaPath + "。"; return info; }
            string schemaText = ReadText(info.SchemaPath);
            info.DictionaryName = ReadSchemaTranslatorValue(schemaText, "dictionary");
            if (string.IsNullOrEmpty(info.DictionaryName))
            {
                info.Reason = "方案没有声明 translator.dictionary，无法确定主词库。";
                return info;
            }
            if (info.DictionaryName.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || info.DictionaryName.Contains("\\") || info.DictionaryName.Contains("/"))
            {
                info.Reason = "主词库名不是有效的文件名：" + info.DictionaryName;
                return info;
            }
            // 万象受管主方案已把 translator.dictionary 指向 bamboo：词库管理读写 bamboo.dict.yaml（导入到其 import_tables）。
            if (WanxiangMount.IsMounted(profileDir, schemaId)) info.DictionaryName = WanxiangMount.DictName;
            info.DictFilePath = Path.Combine(profileDir, info.DictionaryName + ".dict.yaml");
            if (!File.Exists(info.DictFilePath)) { info.Reason = "主词库文件 " + info.DictionaryName + ".dict.yaml 不存在。"; return info; }
            string dictText = ReadText(info.DictFilePath);
            string[] lines = SplitLines(dictText);
            bool looksLikeDict = false;
            foreach (string l in lines)
            {
                if (l.StartsWith("name:") || l.TrimStart().StartsWith("# Rime dictionary")) { looksLikeDict = true; break; }
            }
            if (!looksLikeDict) { info.Reason = "主词库文件格式无法识别（缺少 Rime 词典头）。"; return info; }
            int idx = FindImportTables(lines);
            info.HasImportTables = idx >= 0;
            if (idx >= 0)
            {
                string prefix = "";
                foreach (int item in ImportItems(lines, idx))
                {
                    string v = StripYamlValue(lines[item].Trim().Substring(1));
                    if (v.Length == 0) continue;
                    info.ImportCount++;
                    if (prefix.Length == 0 && v.IndexOf('/') > 0) prefix = v.Substring(0, v.LastIndexOf('/') + 1);
                }
                if (prefix.Length > 0) info.ImportPrefix = prefix;
                else if (!Directory.Exists(Path.Combine(profileDir, "dicts"))) info.ImportPrefix = "";
            }
            else
            {
                // 没有 import_tables 的方案：如果存在 dicts 目录则沿用约定，否则放到方案目录根部。
                info.ImportPrefix = Directory.Exists(Path.Combine(profileDir, "dicts")) ? "dicts/" : "";
            }
            info.Supported = true;
            return info;
        }

        private static int FindImportTables(string[] lines)
        {
            for (int i = 0; i < lines.Length; i++)
            {
                string l = lines[i];
                if (l.StartsWith("import_tables:") && LeadingSpaces(l) == 0) return i;
            }
            return -1;
        }

        private static List<int> ImportItems(string[] lines, int importIndex)
        {
            List<int> items = new List<int>();
            for (int j = importIndex + 1; j < lines.Length; j++)
            {
                string l = lines[j];
                string t = l.Trim();
                if (t.Length == 0 || t.StartsWith("#")) continue;
                int indent = LeadingSpaces(l);
                if (indent == 0 && !t.StartsWith("- ")) break;
                if (t.StartsWith("- ")) items.Add(j);
            }
            return items;
        }

        public static string ReadText(string path)
        {
            byte[] bytes = File.ReadAllBytes(path);
            int offset = 0;
            if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF) offset = 3;
            return Encoding.UTF8.GetString(bytes, offset, bytes.Length - offset);
        }

        private static void WriteTextPreservingBom(string path, string text, bool bom)
        {
            File.WriteAllText(path, text, new UTF8Encoding(bom));
        }

        public static string ReadDictName(string dictText)
        {
            string[] lines = SplitLines(dictText ?? "");
            foreach (string l in lines)
            {
                if (l.StartsWith("name:")) return StripYamlValue(l.Substring(5));
            }
            return null;
        }

        public static string ValidateDictFile(string path)
        {
            if (string.IsNullOrEmpty(path) || !File.Exists(path)) return "文件不存在。";
            if (!path.EndsWith(".dict.yaml", StringComparison.OrdinalIgnoreCase)) return "只能导入 .dict.yaml 词库文件。";
            FileInfo fi = new FileInfo(path);
            if (fi.Length <= 0) return "文件为空。";
            if (fi.Length > 512L * 1024 * 1024) return "文件超过 512 MB 上限。";
            byte[] head = ReadHead(path, 65536);
            string text = Encoding.UTF8.GetString(head);
            bool hasName = false, hasEnd = false;
            foreach (string l in SplitLines(text))
            {
                if (l.StartsWith("name:") && !string.IsNullOrEmpty(StripYamlValue(l.Substring(5)))) hasName = true;
                if (l.Trim() == "...") hasEnd = true;
            }
            if (!hasName) return "不是有效的 Rime 词库：缺少 name 头。";
            if (!hasEnd) return "不是有效的 Rime 词库：缺少结束标记 ...。";
            return null;
        }

        private static byte[] ReadHead(string path, int max)
        {
            using (FileStream fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            {
                int len = (int)Math.Min(max, fs.Length);
                byte[] buffer = new byte[len];
                int read = 0;
                while (read < len)
                {
                    int n = fs.Read(buffer, read, len - read);
                    if (n <= 0) break;
                    read += n;
                }
                if (read == len) return buffer;
                byte[] copy = new byte[read];
                Array.Copy(buffer, copy, read);
                return copy;
            }
        }

        public static string BaseNameOfDictFile(string path)
        {
            string name = Path.GetFileName(path);
            return name.Substring(0, name.Length - ".dict.yaml".Length);
        }

        private static string AddEntriesToText(string dictText, IList<string> entries)
        {
            string[] lines = SplitLines(dictText);
            List<string> work = new List<string>(lines);
            int idx = FindImportTables(work.ToArray());
            List<string> missing = new List<string>();
            foreach (string e in entries)
            {
                bool found = false;
                if (idx >= 0)
                {
                    foreach (int item in ImportItems(work.ToArray(), idx))
                        if (StripYamlValue(work[item].Trim().Substring(1)) == e) { found = true; break; }
                }
                if (!found) missing.Add(e);
            }
            if (missing.Count == 0) return dictText;
            if (idx >= 0)
            {
                List<int> items = ImportItems(work.ToArray(), idx);
                int indent = 2;
                int insertAt;
                if (items.Count > 0)
                {
                    indent = LeadingSpaces(work[items[items.Count - 1]]);
                    insertAt = items[items.Count - 1] + 1;
                }
                else
                {
                    insertAt = idx + 1;
                    string keyLine = work[idx];
                    int colon = keyLine.IndexOf(':');
                    if (colon >= 0)
                    {
                        string rest = keyLine.Substring(colon + 1).Trim();
                        if (rest.StartsWith("[")) work[idx] = keyLine.Substring(0, colon + 1);
                    }
                }
                List<string> toAdd = new List<string>();
                foreach (string e in missing) toAdd.Add(new string(' ', indent) + "- " + e);
                work.InsertRange(insertAt, toAdd);
            }
            else
            {
                List<string> block = new List<string>();
                block.Add("import_tables:");
                foreach (string e in missing) block.Add("  - " + e);
                int docEnd = -1;
                for (int i = 0; i < work.Count; i++) if (work[i].Trim() == "...") { docEnd = i; break; }
                if (docEnd >= 0) work.InsertRange(docEnd, block);
                else work.AddRange(block);
            }
            return string.Join(DetectEol(dictText), work.ToArray());
        }

        private static string RemoveEntryFromText(string dictText, string entry)
        {
            string[] lines = SplitLines(dictText);
            List<string> work = new List<string>(lines);
            int idx = FindImportTables(work.ToArray());
            if (idx < 0) return dictText;
            List<int> items = ImportItems(work.ToArray(), idx);
            for (int k = items.Count - 1; k >= 0; k--)
            {
                string v = StripYamlValue(work[items[k]].Trim().Substring(1));
                if (v == entry) work.RemoveAt(items[k]);
            }
            return string.Join(DetectEol(dictText), work.ToArray());
        }

        private static bool ContainsEntry(string dictText, string entry)
        {
            string[] lines = SplitLines(dictText);
            int idx = FindImportTables(lines);
            if (idx < 0) return false;
            foreach (int item in ImportItems(lines, idx))
                if (StripYamlValue(lines[item].Trim().Substring(1)) == entry) return true;
            return false;
        }

        // ---------------- 导入记录（只记录本工具添加的条目） ----------------
        private static Dictionary<string, object> LoadRegistry()
        {
            string path = Path.Combine(DataStore.InternalDir, "dict-imports.json");
            try { if (File.Exists(path)) { Dictionary<string, object> d = JsonUtil.Parse(File.ReadAllText(path, Encoding.UTF8)); if (d != null) return d; } }
            catch { }
            return new Dictionary<string, object>();
        }

        private static void SaveRegistry(Dictionary<string, object> registry)
        {
            Directory.CreateDirectory(DataStore.InternalDir);
            File.WriteAllText(Path.Combine(DataStore.InternalDir, "dict-imports.json"), JsonUtil.SerializePretty(registry), new UTF8Encoding(false));
        }

        private static string RegKey(string schemaId, string dictName) { return schemaId + "/" + dictName; }

        public static List<string> ReadImported(string profileId, string schemaId, string dictName)
        {
            List<string> list = new List<string>();
            Dictionary<string, object> root = LoadRegistry();
            Dictionary<string, object> prof = JsonUtil.Obj(root, DataStore.SanitizeId(profileId));
            if (prof == null) return list;
            object raw;
            if (!prof.TryGetValue(RegKey(schemaId, dictName), out raw) || raw == null) return list;
            if (raw is object[]) { foreach (object o in (object[])raw) if (o != null) list.Add(Convert.ToString(o)); }
            else if (raw is ArrayList) { foreach (object o in (ArrayList)raw) if (o != null) list.Add(Convert.ToString(o)); }
            return list;
        }

        private static void WriteImported(string profileId, string schemaId, string dictName, List<string> entries)
        {
            Dictionary<string, object> root = LoadRegistry();
            string pid = DataStore.SanitizeId(profileId);
            Dictionary<string, object> prof = JsonUtil.Obj(root, pid);
            if (prof == null) { prof = new Dictionary<string, object>(); root[pid] = prof; }
            if (entries == null || entries.Count == 0) prof.Remove(RegKey(schemaId, dictName));
            else prof[RegKey(schemaId, dictName)] = entries.ToArray();
            SaveRegistry(root);
        }

        private static string BackupFile(string dictFile, string tag)
        {
            string dir = Path.Combine(DataStore.BackupsDir, tag + "-" + DateTime.Now.ToString("yyyyMMdd-HHmmss-fff"));
            Directory.CreateDirectory(dir);
            string target = Path.Combine(dir, Path.GetFileName(dictFile));
            File.Copy(dictFile, target, true);
            try { DataRetention.PruneBackups(DataStore.BackupsDir); } catch { }
            return target;
        }

        private static ToolResult Deploy()
        {
            return RunTool("WeaselDeployer.exe", "/deploy", 900000);
        }

        public static DictImportResult ImportFiles(string profileId, string profileDir, string schemaId, string[] sourceFiles)
        {
            DictImportResult res = new DictImportResult();
            MainDictionaryInfo info = Describe(profileDir, schemaId);
            if (!info.Supported) { res.Error = info.Reason; return res; }
            if (sourceFiles == null || sourceFiles.Length == 0) { res.Error = "没有选择文件。"; return res; }
            if (sourceFiles.Length > 128) { res.Error = "一次最多导入 128 个文件。"; return res; }
            string mainName = Path.GetFileNameWithoutExtension(info.DictFilePath);
            if (mainName.EndsWith(".dict", StringComparison.OrdinalIgnoreCase)) mainName = mainName.Substring(0, mainName.Length - 5);
            List<string> entries = new List<string>();
            List<string> targets = new List<string>();
            List<bool> existed = new List<bool>();
            List<int> sourceIndex = new List<int>();
            HashSet<string> seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < sourceFiles.Length; i++)
            {
                string src = sourceFiles[i];
                string err = ValidateDictFile(src);
                if (err != null) { res.Error = Path.GetFileName(src) + "：" + err; return res; }
                string baseName = BaseNameOfDictFile(src);
                if (string.IsNullOrEmpty(baseName) || baseName == "." || baseName == "..") { res.Error = "词库文件名无效：" + Path.GetFileName(src); return res; }
                if (string.Equals(baseName, mainName, StringComparison.OrdinalIgnoreCase)) { res.Error = "不能把主词库本身导入为附加词库：" + Path.GetFileName(src); return res; }
                string entry = info.ImportPrefix + baseName;
                if (!seen.Add(entry)) { res.Messages.Add("跳过重复选择的 " + Path.GetFileName(src)); continue; }
                string target = Path.Combine(profileDir, (info.ImportPrefix + baseName + ".dict.yaml").Replace('/', Path.DirectorySeparatorChar));
                if (File.Exists(target))
                {
                    if (!FilesEqual(src, target)) { res.Error = "目标位置已存在同名但内容不同的词库：" + target + "。请先移除它或重命名后再导入。"; return res; }
                }
                entries.Add(entry); targets.Add(target); existed.Add(File.Exists(target)); sourceIndex.Add(i);
            }
            if (entries.Count == 0) { res.Error = "没有可导入的词典。"; return res; }

            string dictText = ReadText(info.DictFilePath);
            byte[] dictBytes = File.ReadAllBytes(info.DictFilePath);
            bool bom = dictBytes.Length >= 3 && dictBytes[0] == 0xEF && dictBytes[1] == 0xBB && dictBytes[2] == 0xBF;
            string newText = AddEntriesToText(dictText, entries);
            List<string> added = new List<string>();
            foreach (string e in entries) if (!ContainsEntry(dictText, e)) added.Add(e);

            string backupPath = null;
            List<string> createdFiles = new List<string>();
            try
            {
                if (newText != dictText) { backupPath = BackupFile(info.DictFilePath, "dict-import"); WriteTextPreservingBom(info.DictFilePath, newText, bom); }
                for (int k = 0; k < entries.Count; k++)
                {
                    if (!existed[k])
                    {
                        Directory.CreateDirectory(Path.GetDirectoryName(targets[k]));
                        File.Copy(sourceFiles[sourceIndex[k]], targets[k], false);
                        createdFiles.Add(targets[k]);
                    }
                }
            }
            catch (Exception ex)
            {
                RollbackDict(info, backupPath, createdFiles);
                res.Error = "写入词库失败：" + ex.Message;
                return res;
            }
            ToolResult deploy = Deploy();
            if (!deploy.Ok)
            {
                RollbackDict(info, backupPath, createdFiles);
                try { Deploy(); } catch { }
                res.Error = "Rime 部署失败，已回滚词库修改：" + deploy.ToMessage();
                return res;
            }
            List<string> reg = ReadImported(profileId, schemaId, info.DictionaryName);
            foreach (string e in entries) if (!reg.Contains(e)) reg.Add(e);
            WriteImported(profileId, schemaId, info.DictionaryName, reg);
            res.Ok = true;
            res.Added.AddRange(entries);
            if (added.Count == 0) res.Messages.Add("所选词库已在 import_tables 中，无需重复添加。");
            else res.Messages.Add("已导入并重新部署 " + added.Count + " 个词库。");
            res.Messages.Add("主词库：" + info.DictFilePath);
            return res;
        }

        private static bool FilesEqual(string a, string b)
        {
            try
            {
                FileInfo fa = new FileInfo(a), fb = new FileInfo(b);
                if (fa.Length != fb.Length) return false;
                using (SHA256 sha = SHA256.Create())
                using (FileStream sa = File.OpenRead(a))
                using (FileStream sb = File.OpenRead(b))
                {
                    byte[] ha = sha.ComputeHash(sa), hb = sha.ComputeHash(sb);
                    for (int i = 0; i < ha.Length; i++) if (ha[i] != hb[i]) return false;
                    return true;
                }
            }
            catch { return false; }
        }

        private static void RollbackDict(MainDictionaryInfo info, string backupPath, List<string> createdFiles)
        {
            try { if (backupPath != null && File.Exists(backupPath)) File.Copy(backupPath, info.DictFilePath, true); } catch { }
            foreach (string f in createdFiles) { try { if (File.Exists(f)) File.Delete(f); } catch { } }
        }

        public static DictImportResult RemoveImport(string profileId, string profileDir, string schemaId, string entry)
        {
            DictImportResult res = new DictImportResult();
            MainDictionaryInfo info = Describe(profileDir, schemaId);
            if (!info.Supported) { res.Error = info.Reason; return res; }
            string dictText = ReadText(info.DictFilePath);
            bool present = ContainsEntry(dictText, entry);
            if (present)
            {
                byte[] dictBytes = File.ReadAllBytes(info.DictFilePath);
                bool bom = dictBytes.Length >= 3 && dictBytes[0] == 0xEF && dictBytes[1] == 0xBB && dictBytes[2] == 0xBF;
                string newText = RemoveEntryFromText(dictText, entry);
                string backupPath = BackupFile(info.DictFilePath, "dict-remove");
                WriteTextPreservingBom(info.DictFilePath, newText, bom);
                ToolResult deploy = Deploy();
                if (!deploy.Ok)
                {
                    try { File.Copy(backupPath, info.DictFilePath, true); } catch { }
                    try { Deploy(); } catch { }
                    res.Error = "Rime 部署失败，已恢复词库修改：" + deploy.ToMessage();
                    return res;
                }
            }
            List<string> reg = ReadImported(profileId, schemaId, info.DictionaryName);
            reg.Remove(entry);
            WriteImported(profileId, schemaId, info.DictionaryName, reg);
            res.Ok = true;
            res.Messages.Add(present ? "已从 import_tables 移除 " + entry + " 并重新部署；源文件保留在原处。" : "词库文件中已经没有该条目，已清理导入记录。");
            return res;
        }

        // ---------------- 用户词 ----------------
        public static List<UserDictEntry> ListUserDicts(string profileDir)
        {
            List<UserDictEntry> list = new List<UserDictEntry>();
            if (string.IsNullOrEmpty(profileDir) || !Directory.Exists(profileDir)) return list;
            foreach (string dir in Directory.GetDirectories(profileDir, "*.userdb"))
            {
                try
                {
                    FileAttributes attr = File.GetAttributes(dir);
                    if ((attr & FileAttributes.ReparsePoint) != 0) continue;
                    string name = Path.GetFileName(dir);
                    name = name.Substring(0, name.Length - ".userdb".Length);
                    if (name.Length == 0) continue;
                    long bytes = 0; DateTime modified = DateTime.MinValue;
                    foreach (string f in Directory.GetFiles(dir, "*", SearchOption.AllDirectories))
                    {
                        try { FileInfo fi = new FileInfo(f); bytes += fi.Length; if (fi.LastWriteTimeUtc > modified) modified = fi.LastWriteTimeUtc; } catch { }
                    }
                    list.Add(new UserDictEntry { Name = name, Dir = dir, Bytes = bytes, ModifiedUtc = modified });
                }
                catch { }
            }
            list.Sort(delegate(UserDictEntry a, UserDictEntry b) { return string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase); });
            return list;
        }

        public static string PreferredUserDictName(string profileDir)
        {
            string schemaId = YamlStore.CurrentSchemaId(profileDir);
            if (string.IsNullOrEmpty(schemaId)) return null;
            string schemaPath = Path.Combine(profileDir, schemaId + ".schema.yaml");
            if (!File.Exists(schemaPath)) return null;
            string text = ReadText(schemaPath);
            string name = ReadSchemaTranslatorValue(text, "user_dict");
            if (!string.IsNullOrEmpty(name)) return name;
            string dict = ReadSchemaTranslatorValue(text, "dictionary");
            // 有些方案（如万象 Pro）把 user_dict 放在 user_dict_set / add_user_dict 等附属 translator 中。
            foreach (string l in SplitLines(text))
            {
                string t = l.TrimStart();
                if (!t.StartsWith("user_dict:")) continue;
                int indent = LeadingSpaces(l);
                if (indent <= 0) continue;
                string v = StripYamlValue(t.Substring("user_dict:".Length));
                if (!string.IsNullOrEmpty(v)) return v;
            }
            return dict;
        }

        public static string QuoteArg(string s)
        {
            return "\"" + (s ?? "").Replace("\"", "\\\"") + "\"";
        }

        public static ToolResult UserDictTool(string command)
        {
            return RunTool("WeaselDeployer.exe", "/dict " + command, 900000);
        }

        public static ToolResult ExportUserDict(string name, string file)
        {
            return UserDictTool("export " + QuoteArg(name) + " " + QuoteArg(file));
        }

        public static ToolResult ImportUserDict(string name, string file)
        {
            return UserDictTool("import " + QuoteArg(name) + " " + QuoteArg(file));
        }

        public static ToolResult BackupUserDict(string name)
        {
            return UserDictTool("backup " + QuoteArg(name));
        }

        public static ToolResult RestoreUserDict(string file)
        {
            return UserDictTool("restore " + QuoteArg(file));
        }

        public static string SyncDir(string profileDir)
        {
            string install = Path.Combine(profileDir, "installation.yaml");
            try
            {
                if (File.Exists(install))
                {
                    foreach (string l in SplitLines(ReadText(install)))
                    {
                        string t = l.TrimStart();
                        if (t.StartsWith("sync_dir:"))
                        {
                            string v = StripYamlValue(t.Substring("sync_dir:".Length));
                            if (!string.IsNullOrEmpty(v)) return Environment.ExpandEnvironmentVariables(v);
                        }
                    }
                }
            }
            catch { }
            return Path.Combine(profileDir, "sync");
        }

        public static List<string> ListSnapshots(string profileDir)
        {
            List<string> list = new List<string>();
            string dir = SyncDir(profileDir);
            try
            {
                if (Directory.Exists(dir))
                    foreach (string f in Directory.GetFiles(dir, "*.userdb.*")) list.Add(f);
            }
            catch { }
            list.Sort(StringComparer.OrdinalIgnoreCase);
            return list;
        }

        // 在改动用户词前保存一份可导出的快照；返回文件路径（失败返回 null 并给出错误）。
        public static string SnapshotBeforeChange(string name, out string error)
        {
            error = null;
            try
            {
                string dir = Path.Combine(DataStore.BackupsDir, "userdict-" + DateTime.Now.ToString("yyyyMMdd-HHmmss-fff"));
                Directory.CreateDirectory(dir);
                string file = Path.Combine(dir, name + ".userdb.tsv");
                ToolResult r = ExportUserDict(name, file);
                if (!r.Ok || !File.Exists(file)) { error = r.ToMessage(); return null; }
                try { DataRetention.PruneBackups(DataStore.BackupsDir); } catch { }
                return file;
            }
            catch (Exception ex) { error = ex.Message; return null; }
        }

        public static string Sha256File(string path)
        {
            using (SHA256 sha = SHA256.Create())
            using (FileStream fs = File.OpenRead(path))
            {
                byte[] h = sha.ComputeHash(fs);
                StringBuilder sb = new StringBuilder();
                foreach (byte b in h) sb.Append(b.ToString("x2"));
                return sb.ToString();
            }
        }
    }
}
