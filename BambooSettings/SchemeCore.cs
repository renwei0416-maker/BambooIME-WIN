using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace BambooIME
{
    public enum ShaKind { GitBlobSha1, Sha256 }

    /// <summary>同步文件摘要：git 仓库用 blob sha1，Release 资产用 sha256。</summary>
    public static class SchemeDigest
    {
        public static string KindId(ShaKind kind) { return kind == ShaKind.GitBlobSha1 ? "git-sha1" : "sha256"; }

        public static ShaKind ParseKind(string id)
        {
            return string.Equals(id, "sha256", StringComparison.OrdinalIgnoreCase) ? ShaKind.Sha256 : ShaKind.GitBlobSha1;
        }

        public static string Of(string path, ShaKind kind)
        {
            return kind == ShaKind.Sha256 ? Sha256(path) : GitBlobSha1(path);
        }

        public static string GitBlobSha1(string path)
        {
            using (SHA1 sha = SHA1.Create())
            {
                long length = new FileInfo(path).Length;
                byte[] header = Encoding.UTF8.GetBytes("blob " + length.ToString(CultureInfo.InvariantCulture) + "\0");
                sha.TransformBlock(header, 0, header.Length, null, 0);
                using (FileStream input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
                {
                    byte[] buffer = new byte[65536];
                    int read;
                    while ((read = input.Read(buffer, 0, buffer.Length)) > 0) sha.TransformBlock(buffer, 0, read, null, 0);
                }
                sha.TransformFinalBlock(new byte[0], 0, 0);
                return Hex(sha.Hash);
            }
        }

        public static string Sha256(string path)
        {
            using (SHA256 sha = SHA256.Create())
            using (FileStream input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
                return Hex(sha.ComputeHash(input));
        }

        public static string Sha256(Stream input)
        {
            using (SHA256 sha = SHA256.Create()) return Hex(sha.ComputeHash(input));
        }

        public static string Sha256(byte[] bytes)
        {
            using (SHA256 sha = SHA256.Create()) return Hex(sha.ComputeHash(bytes));
        }

        private static string Hex(byte[] hash)
        {
            StringBuilder sb = new StringBuilder(hash.Length * 2);
            foreach (byte b in hash) sb.Append(b.ToString("x2", CultureInfo.InvariantCulture));
            return sb.ToString();
        }
    }

    public sealed class SchemeEntry
    {
        public string Path;
        public long Size;
        public string Sha;

        public SchemeEntry(string path, long size, string sha) { Path = path; Size = size; Sha = sha ?? ""; }
    }

    public sealed class SchemeFileInfo
    {
        public long Size;
        public string Sha = "";
    }

    public sealed class SchemeSourceInfo
    {
        public string Type = "git";
        public string Host = "github.com";
        public string Repo = "";
        public string Branch = "";
        public string Root = "";
        public string Tag = "";
        public string Asset = "";

        public SchemeSourceInfo Clone()
        {
            return new SchemeSourceInfo { Type = Type, Host = Host, Repo = Repo, Branch = Branch, Root = Root, Tag = Tag, Asset = Asset };
        }

        public string Label
        {
            get
            {
                string name = string.IsNullOrEmpty(Repo) ? "未知来源" : Repo;
                string reference = !string.IsNullOrEmpty(Tag) ? Tag : (!string.IsNullOrEmpty(Branch) ? Branch : "");
                return string.IsNullOrEmpty(reference) ? name : name + "@" + reference + (string.IsNullOrEmpty(Asset) ? "" : " · " + Asset);
            }
        }
    }

    /// <summary>包目录根部的 .bamboo-scheme.json：只记录同步事实。</summary>
    public sealed class SchemeManifest
    {
        public const int CurrentVersion = 1;
        public int Version = CurrentVersion;
        public SchemeSourceInfo Source = new SchemeSourceInfo();
        public string ShaKind = "git-sha1";
        public string LastCommit = "";
        public string UpdatedAt = "";
        public Dictionary<string, SchemeFileInfo> Files = new Dictionary<string, SchemeFileInfo>(StringComparer.Ordinal);
    }

    public sealed class SchemeHistoryRecord
    {
        public string Time = "";
        public string Host = "github.com";
        public string Repo = "";
        public string Branch = "";
        public string Root = "";
        public string Tag = "";
        public string Asset = "";
        public string Commit = "";
        public string Mode = "";
        public string Disposition = "";
        public int Written;
        public int Added;
        public int Modified;
        public int Deleted;
        public long Bytes;
        public int Failures;
        public string BackupName = "";

        public string Label
        {
            get
            {
                string repoPart = Repo.Length > 0 && Repo.Contains("/") ? Repo.Substring(Repo.LastIndexOf('/') + 1) : (Repo.Length > 0 ? Repo : "未知");
                string reference = !string.IsNullOrEmpty(Tag) ? Tag : (!string.IsNullOrEmpty(Branch) ? Branch : (Commit.Length > 7 ? Commit.Substring(0, 7) : Commit));
                return repoPart + "@" + reference;
            }
        }
    }

    public sealed class SchemeCatalogEntry
    {
        public string Id = "";
        public string Name = "";
        public string Host = "github.com";
        public string Repo = "";
        public string Branch = "";
        public string Type = "git";
        public string Root = "";
        public List<string> Exclude = new List<string>();
        public bool SynthesizeDefault;
        public List<string> SchemaList = new List<string>();
        public string Release = "auto";
        public long EstSize;
        public string Note = "";

        public bool IsRelease { get { return string.Equals(Type, "release", StringComparison.OrdinalIgnoreCase); } }

        public SchemeFilter BuildFilter() { return new SchemeFilter(Exclude); }
    }

    public static class SchemeCatalog
    {
        public static List<SchemeCatalogEntry> Bundled()
        {
            try { return Parse(SchemeCatalogData.BundledJson); }
            catch { return new List<SchemeCatalogEntry>(); }
        }

        public static List<SchemeCatalogEntry> Parse(string json)
        {
            List<SchemeCatalogEntry> result = new List<SchemeCatalogEntry>();
            Dictionary<string, object> root = JsonUtil.Parse(json);
            object[] schemes = root.ContainsKey("schemes") ? root["schemes"] as object[] : null;
            if (schemes == null) return result;
            foreach (object item in schemes)
            {
                Dictionary<string, object> d = item as Dictionary<string, object>;
                if (d == null) continue;
                SchemeCatalogEntry e = new SchemeCatalogEntry();
                e.Id = JsonUtil.Str(d, "id", "");
                if (e.Id.Length == 0) continue;
                e.Name = JsonUtil.Str(d, "name", e.Id);
                e.Host = JsonUtil.Str(d, "host", "github.com");
                e.Repo = JsonUtil.Str(d, "repo", "");
                e.Branch = JsonUtil.Str(d, "branch", "");
                e.Type = JsonUtil.Str(d, "type", "git");
                e.Root = JsonUtil.Str(d, "root", "");
                e.Exclude = StringList(d, "exclude");
                e.SynthesizeDefault = d.ContainsKey("synthesizeDefault") && Convert.ToBoolean(d["synthesizeDefault"]);
                e.SchemaList = StringList(d, "schemaList");
                e.Release = JsonUtil.Str(d, "release", "auto");
                e.EstSize = d.ContainsKey("estSize") && d["estSize"] != null ? Convert.ToInt64(d["estSize"]) : 0;
                e.Note = JsonUtil.Str(d, "note", "");
                result.Add(e);
            }
            return result;
        }

        private static List<string> StringList(Dictionary<string, object> d, string key)
        {
            List<string> list = new List<string>();
            object raw;
            if (!d.TryGetValue(key, out raw) || raw == null) return list;
            object[] arr = raw as object[];
            if (arr != null) { foreach (object o in arr) if (o != null) list.Add(Convert.ToString(o)); }
            return list;
        }
    }

    /// <summary>用户自己添加的方案源，存 .bamboo-sources.json。</summary>
    public sealed class CustomSource
    {
        public string Id = "";
        public string Name = "";
        public string Host = "github.com";
        public string Repo = "";
        public string Branch = "";
        public string Root = "";
        public bool SynthesizeDefault;
        public List<string> SchemaList = new List<string>();
        public string Note = "";

        public SchemeCatalogEntry ToEntry()
        {
            return new SchemeCatalogEntry
            {
                Id = Id, Name = string.IsNullOrEmpty(Name) ? Repo : Name, Host = Host, Repo = Repo, Branch = Branch,
                Type = "git", Root = Root, SynthesizeDefault = SynthesizeDefault, SchemaList = new List<string>(SchemaList), Note = Note
            };
        }
    }

    public sealed class SchemeFilter
    {
        private static readonly HashSet<string> ExcludedDirs = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            ".github", ".git", "build", "sync", "docs", "doc", "md", "readmeimg", "images", "img", "screenshots",
            "program", "scripts", "tools", "test", "tests", "recipes"
        };

        private static readonly Regex[] GlobalFiles = BuildGlobals();

        private readonly List<Regex> extras = new List<Regex>();

        public SchemeFilter() { }

        public SchemeFilter(IEnumerable<string> extraExcludes)
        {
            if (extraExcludes == null) return;
            foreach (string glob in extraExcludes)
            {
                string trimmed = (glob ?? "").Trim();
                if (trimmed.Length == 0) continue;
                bool basenameOnly = trimmed.IndexOf('/') < 0;
                extras.Add(GlobToRegex(trimmed, basenameOnly));
            }
        }

        public bool Keep(string path)
        {
            if (path == null) return false;
            string normalized = path.Replace('\\', '/').Trim('/');
            if (normalized.Length == 0) return false;
            string[] segments = normalized.Split('/');
            foreach (string seg in segments) if (seg.Length == 0 || seg.StartsWith(".")) return false;
            string name = segments[segments.Length - 1];
            if (name == "default.custom.yaml") return false;
            for (int i = 0; i < segments.Length - 1; i++) if (ExcludedDirs.Contains(segments[i])) return false;
            foreach (Regex regex in GlobalFiles) if (regex.IsMatch(name)) return false;
            bool inOthers = false;
            for (int i = 0; i < segments.Length - 1; i++) if (string.Equals(segments[i], "others", StringComparison.OrdinalIgnoreCase)) inOthers = true;
            if (inOthers && !name.EndsWith(".yaml", StringComparison.OrdinalIgnoreCase)) return false;
            foreach (Regex regex in extras)
            {
                // basenameOnly 的表达式只匹配文件名；路径表达式匹配完整相对路径
                if (regex.IsMatch(normalized) || regex.IsMatch(name)) return false;
            }
            return true;
        }

        private static Regex[] BuildGlobals()
        {
            string[] globs = new string[]
            {
                "*.md", "*.png", "*.jpg", "*.jpeg", "*.gif", "*.webp", "*.svg", "*.ico",
                "*.exe", "*.msi", "*.dmg", "*.pkg", "*.zip", "*.7z", "*.tar.*",
                "*.ps1", "*.py", "*.js", "*.ts", "*.cs",
                "LICENSE", ".gitignore", "AGENTS.md", "CHANGELOG*",
                "weasel*.yaml", "squirrel*.yaml", "fcitx5.yaml", "user.yaml", "installation.yaml", "*.userdb"
            };
            List<Regex> list = new List<Regex>();
            foreach (string g in globs) list.Add(GlobToRegex(g, true));
            return list.ToArray();
        }

        private static Regex GlobToRegex(string glob, bool basenameOnly)
        {
            StringBuilder sb = new StringBuilder("^");
            for (int i = 0; i < glob.Length; i++)
            {
                char c = glob[i];
                if (c == '*')
                {
                    if (i + 1 < glob.Length && glob[i + 1] == '*') { sb.Append(".*"); i++; }
                    else sb.Append(basenameOnly ? ".*" : "[^/]*");
                }
                else if (c == '?') sb.Append(basenameOnly ? "." : "[^/]");
                else if (" .() +|^$@%{}[]\\".IndexOf(c) >= 0 && c != ' ') sb.Append('\\').Append(c);
                else sb.Append(c);
            }
            sb.Append('$');
            return new Regex(sb.ToString(), RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        }
    }

    public sealed class SchemeSnapshot
    {
        public ShaKind Kind;
        public Dictionary<string, SchemeEntry> Entries = new Dictionary<string, SchemeEntry>(StringComparer.Ordinal);

        public long TotalBytes
        {
            get { long total = 0; foreach (SchemeEntry e in Entries.Values) total += Math.Max(0, e.Size); return total; }
        }

        public static SchemeSnapshot FromDirectory(string root, ShaKind kind, SchemeFilter filter, Action<long, long> onProgress)
        {
            SchemeSnapshot snapshot = new SchemeSnapshot();
            snapshot.Kind = kind;
            if (!Directory.Exists(root)) return snapshot;
            List<string> files = new List<string>();
            Stack<string> pending = new Stack<string>();
            pending.Push(root);
            while (pending.Count > 0)
            {
                string dir = pending.Pop();
                string[] children;
                try { children = Directory.GetDirectories(dir); } catch { children = new string[0]; }
                foreach (string child in children) if (!System.IO.Path.GetFileName(child).StartsWith(".")) pending.Push(child);
                string[] direct;
                try { direct = Directory.GetFiles(dir); } catch { direct = new string[0]; }
                files.AddRange(direct);
            }
            List<KeyValuePair<string, string>> kept = new List<KeyValuePair<string, string>>();
            foreach (string file in files)
            {
                string relative = file.Substring(root.Length).TrimStart('\\', '/').Replace('\\', '/');
                if (filter.Keep(relative)) kept.Add(new KeyValuePair<string, string>(relative, file));
            }
            kept.Sort(delegate(KeyValuePair<string, string> a, KeyValuePair<string, string> b) { return string.CompareOrdinal(a.Key, b.Key); });
            long total = 0;
            foreach (KeyValuePair<string, string> pair in kept) { try { total += new FileInfo(pair.Value).Length; } catch { } }
            long done = 0;
            foreach (KeyValuePair<string, string> pair in kept)
            {
                long size = 0;
                string sha = "";
                try
                {
                    size = new FileInfo(pair.Value).Length;
                    sha = SchemeDigest.Of(pair.Value, kind);
                }
                catch { }
                snapshot.Entries[pair.Key] = new SchemeEntry(pair.Key, size, sha);
                done += size;
                if (onProgress != null) onProgress(done, total);
            }
            return snapshot;
        }

        public static SchemeSnapshot Build(ShaKind kind, IEnumerable<SchemeEntry> entries)
        {
            SchemeSnapshot snapshot = new SchemeSnapshot();
            snapshot.Kind = kind;
            foreach (SchemeEntry e in entries) snapshot.Entries[e.Path] = e;
            return snapshot;
        }

        public static SchemeSnapshot FromManifest(SchemeManifest manifest)
        {
            SchemeSnapshot snapshot = new SchemeSnapshot();
            snapshot.Kind = manifest != null ? SchemeDigest.ParseKind(manifest.ShaKind) : ShaKind.GitBlobSha1;
            if (manifest != null)
                foreach (KeyValuePair<string, SchemeFileInfo> pair in manifest.Files)
                    snapshot.Entries[pair.Key] = new SchemeEntry(pair.Key, pair.Value.Size, pair.Value.Sha);
            return snapshot;
        }
    }

    public enum SyncMode { Incremental, Overwrite }

    public sealed class SyncPlan
    {
        public List<SchemeEntry> Added = new List<SchemeEntry>();
        public List<SchemeEntry> Modified = new List<SchemeEntry>();
        public List<SchemeEntry> Unchanged = new List<SchemeEntry>();
        public List<string> Removed = new List<string>();
        /// <summary>上次同步清单里有、但远端已没有的文件（才属于“远端已删除”）。</summary>
        public List<string> DeletedRemotely = new List<string>();

        public List<SchemeEntry> Changed
        {
            get { List<SchemeEntry> list = new List<SchemeEntry>(Added); list.AddRange(Modified); return list; }
        }

        public bool IsEmpty { get { return Added.Count == 0 && Modified.Count == 0; } }

        public List<SchemeEntry> WritesFor(SyncMode mode)
        {
            if (mode == SyncMode.Incremental) return Changed;
            List<SchemeEntry> list = new List<SchemeEntry>(Added);
            list.AddRange(Modified);
            list.AddRange(Unchanged);
            return list;
        }

        public long BytesOf(IEnumerable<SchemeEntry> entries)
        {
            long total = 0;
            foreach (SchemeEntry e in entries) total += Math.Max(0, e.Size);
            return total;
        }
    }

    public static class SchemeSyncPlanner
    {
        public static SyncPlan Plan(SchemeSnapshot remote, SchemeSnapshot local)
        {
            SyncPlan plan = new SyncPlan();
            List<SchemeEntry> remoteList = new List<SchemeEntry>(remote.Entries.Values);
            remoteList.Sort(delegate(SchemeEntry a, SchemeEntry b) { return string.CompareOrdinal(a.Path, b.Path); });
            foreach (SchemeEntry entry in remoteList)
            {
                SchemeEntry localEntry = null;
                if (local != null) local.Entries.TryGetValue(entry.Path, out localEntry);
                if (localEntry == null) plan.Added.Add(entry);
                else if (localEntry.Size == entry.Size && string.Equals(localEntry.Sha, entry.Sha, StringComparison.OrdinalIgnoreCase)) plan.Unchanged.Add(entry);
                else plan.Modified.Add(entry);
            }
            if (local != null)
            {
                List<string> removed = new List<string>();
                foreach (string path in local.Entries.Keys) if (!remote.Entries.ContainsKey(path)) removed.Add(path);
                removed.Sort(StringComparer.Ordinal);
                plan.Removed = removed;
            }
            return plan;
        }
    }

    public static class SchemeStore
    {
        public const string ManifestName = ".bamboo-scheme.json";
        public const string HistoryName = ".bamboo-history.json";
        public const string SourcesName = ".bamboo-sources.json";
        public const int MaxHistory = 30;

        public static string UtcNow()
        {
            return DateTime.UtcNow.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);
        }

        public static SchemeManifest ReadManifest(string packageDir)
        {
            try
            {
                string file = System.IO.Path.Combine(packageDir, ManifestName);
                if (!File.Exists(file)) return null;
                Dictionary<string, object> d = JsonUtil.Parse(File.ReadAllText(file, Encoding.UTF8));
                if (d.Count == 0) return null;
                SchemeManifest m = new SchemeManifest();
                m.Version = JsonUtil.Int(d, "version", 1);
                Dictionary<string, object> src = JsonUtil.Obj(d, "source");
                if (src != null)
                {
                    m.Source.Type = JsonUtil.Str(src, "type", "git");
                    m.Source.Host = JsonUtil.Str(src, "host", "github.com");
                    m.Source.Repo = JsonUtil.Str(src, "repo", "");
                    m.Source.Branch = JsonUtil.Str(src, "branch", "");
                    m.Source.Root = JsonUtil.Str(src, "root", "");
                    m.Source.Tag = JsonUtil.Str(src, "tag", "");
                    m.Source.Asset = JsonUtil.Str(src, "asset", "");
                }
                m.ShaKind = JsonUtil.Str(d, "shaKind", "git-sha1");
                m.LastCommit = JsonUtil.Str(d, "lastCommit", "");
                m.UpdatedAt = JsonUtil.Str(d, "updatedAt", "");
                Dictionary<string, object> files = JsonUtil.Obj(d, "files");
                if (files != null)
                {
                    foreach (KeyValuePair<string, object> pair in files)
                    {
                        Dictionary<string, object> f = pair.Value as Dictionary<string, object>;
                        if (f == null) continue;
                        SchemeFileInfo info = new SchemeFileInfo();
                        info.Size = f.ContainsKey("size") && f["size"] != null ? Convert.ToInt64(f["size"]) : 0;
                        info.Sha = JsonUtil.Str(f, "sha", "");
                        m.Files[pair.Key] = info;
                    }
                }
                return m;
            }
            catch { return null; }
        }

        public static bool WriteManifest(string packageDir, SchemeManifest m)
        {
            try
            {
                Directory.CreateDirectory(packageDir);
                Dictionary<string, object> d = new Dictionary<string, object>();
                d["version"] = SchemeManifest.CurrentVersion;
                Dictionary<string, object> src = new Dictionary<string, object>();
                src["type"] = m.Source.Type; src["host"] = m.Source.Host; src["repo"] = m.Source.Repo;
                src["branch"] = m.Source.Branch; src["root"] = m.Source.Root; src["tag"] = m.Source.Tag; src["asset"] = m.Source.Asset;
                d["source"] = src;
                d["shaKind"] = m.ShaKind;
                d["lastCommit"] = m.LastCommit ?? "";
                d["updatedAt"] = m.UpdatedAt ?? "";
                Dictionary<string, object> files = new Dictionary<string, object>();
                foreach (KeyValuePair<string, SchemeFileInfo> pair in m.Files)
                {
                    Dictionary<string, object> f = new Dictionary<string, object>();
                    f["size"] = pair.Value.Size; f["sha"] = pair.Value.Sha ?? "";
                    files[pair.Key] = f;
                }
                d["files"] = files;
                string target = System.IO.Path.Combine(packageDir, ManifestName);
                string temp = target + ".tmp";
                File.WriteAllText(temp, JsonUtil.Serialize(d), new UTF8Encoding(false));
                if (File.Exists(target)) File.Delete(target);
                File.Move(temp, target);
                return true;
            }
            catch (Exception ex) { DataStore.Log("scheme manifest write failed: " + ex.Message); return false; }
        }

        public static List<SchemeHistoryRecord> ReadHistory(string packageDir)
        {
            List<SchemeHistoryRecord> result = new List<SchemeHistoryRecord>();
            try
            {
                string file = System.IO.Path.Combine(packageDir, HistoryName);
                if (!File.Exists(file)) return result;
                object root = new System.Web.Script.Serialization.JavaScriptSerializer { MaxJsonLength = int.MaxValue }.DeserializeObject(File.ReadAllText(file, Encoding.UTF8));
                object[] list = root as object[];
                if (list == null) return result;
                foreach (object item in list)
                {
                    Dictionary<string, object> d = item as Dictionary<string, object>;
                    if (d == null) continue;
                    SchemeHistoryRecord r = new SchemeHistoryRecord();
                    r.Time = JsonUtil.Str(d, "time", ""); r.Host = JsonUtil.Str(d, "host", "github.com");
                    r.Repo = JsonUtil.Str(d, "repo", ""); r.Branch = JsonUtil.Str(d, "branch", ""); r.Root = JsonUtil.Str(d, "root", "");
                    r.Tag = JsonUtil.Str(d, "tag", ""); r.Asset = JsonUtil.Str(d, "asset", ""); r.Commit = JsonUtil.Str(d, "commit", "");
                    r.Mode = JsonUtil.Str(d, "mode", ""); r.Disposition = JsonUtil.Str(d, "disposition", ""); r.BackupName = JsonUtil.Str(d, "backupName", "");
                    r.Written = JsonUtil.Int(d, "written", 0); r.Added = JsonUtil.Int(d, "added", 0); r.Modified = JsonUtil.Int(d, "modified", 0);
                    r.Deleted = JsonUtil.Int(d, "deleted", 0); r.Failures = JsonUtil.Int(d, "failures", 0);
                    r.Bytes = d.ContainsKey("bytes") && d["bytes"] != null ? Convert.ToInt64(d["bytes"]) : 0;
                    result.Add(r);
                }
            }
            catch { }
            return result;
        }

        public static bool AppendHistory(string packageDir, SchemeHistoryRecord r)
        {
            try
            {
                List<SchemeHistoryRecord> records = ReadHistory(packageDir);
                records.Insert(0, r);
                while (records.Count > MaxHistory) records.RemoveAt(records.Count - 1);
                List<object> list = new List<object>();
                foreach (SchemeHistoryRecord rec in records)
                {
                    Dictionary<string, object> d = new Dictionary<string, object>();
                    d["time"] = rec.Time; d["host"] = rec.Host; d["repo"] = rec.Repo; d["branch"] = rec.Branch; d["root"] = rec.Root;
                    d["tag"] = rec.Tag; d["asset"] = rec.Asset; d["commit"] = rec.Commit; d["mode"] = rec.Mode;
                    d["disposition"] = rec.Disposition; d["written"] = rec.Written; d["added"] = rec.Added; d["modified"] = rec.Modified;
                    d["deleted"] = rec.Deleted; d["bytes"] = rec.Bytes; d["failures"] = rec.Failures; d["backupName"] = rec.BackupName ?? "";
                    list.Add(d);
                }
                Directory.CreateDirectory(packageDir);
                string target = System.IO.Path.Combine(packageDir, HistoryName);
                string temp = target + ".tmp";
                File.WriteAllText(temp, JsonUtil.Serialize(list), new UTF8Encoding(false));
                if (File.Exists(target)) File.Delete(target);
                File.Move(temp, target);
                return true;
            }
            catch { return false; }
        }

        public static List<CustomSource> ReadSources()
        {
            List<CustomSource> result = new List<CustomSource>();
            try
            {
                string file = System.IO.Path.Combine(DataStore.Root, SourcesName);
                if (!File.Exists(file)) return result;
                Dictionary<string, object> root = JsonUtil.Parse(File.ReadAllText(file, Encoding.UTF8));
                object raw;
                object[] arr = root.TryGetValue("sources", out raw) ? raw as object[] : null;
                if (arr == null) return result;
                foreach (object item in arr)
                {
                    Dictionary<string, object> d = item as Dictionary<string, object>;
                    if (d == null) continue;
                    CustomSource s = new CustomSource();
                    s.Id = JsonUtil.Str(d, "id", ""); s.Name = JsonUtil.Str(d, "name", ""); s.Host = JsonUtil.Str(d, "host", "github.com");
                    s.Repo = JsonUtil.Str(d, "repo", ""); s.Branch = JsonUtil.Str(d, "branch", ""); s.Root = JsonUtil.Str(d, "root", "");
                    s.Note = JsonUtil.Str(d, "note", "");
                    s.SynthesizeDefault = d.ContainsKey("synthesizeDefault") && d["synthesizeDefault"] != null && Convert.ToBoolean(d["synthesizeDefault"]);
                    object rawList;
                    object[] sl = d.TryGetValue("schemaList", out rawList) ? rawList as object[] : null;
                    if (sl != null) foreach (object o in sl) if (o != null) s.SchemaList.Add(Convert.ToString(o));
                    if (s.Id.Length > 0) result.Add(s);
                }
            }
            catch { }
            return result;
        }

        public static bool WriteSources(List<CustomSource> sources)
        {
            try
            {
                List<object> list = new List<object>();
                foreach (CustomSource s in sources)
                {
                    Dictionary<string, object> d = new Dictionary<string, object>();
                    d["id"] = s.Id; d["name"] = s.Name ?? ""; d["host"] = s.Host ?? "github.com"; d["repo"] = s.Repo ?? "";
                    d["branch"] = s.Branch ?? ""; d["root"] = s.Root ?? ""; d["synthesizeDefault"] = s.SynthesizeDefault;
                    d["schemaList"] = s.SchemaList != null ? s.SchemaList.ToArray() : new string[0]; d["note"] = s.Note ?? "";
                    list.Add(d);
                }
                Dictionary<string, object> root = new Dictionary<string, object>();
                root["version"] = 1; root["sources"] = list;
                Directory.CreateDirectory(DataStore.Root);
                string file = System.IO.Path.Combine(DataStore.Root, SourcesName);
                File.WriteAllText(file, JsonUtil.SerializePretty(root), new UTF8Encoding(false));
                return true;
            }
            catch (Exception ex) { DataStore.Log("scheme sources write failed: " + ex.Message); return false; }
        }
    }
}
