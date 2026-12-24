using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace BambooIME
{
    public enum WorkspaceMethod { Full, Incremental, Release }

    public enum WorkspaceDisposition { Backup, Overwrite, Clear }

    public enum WorkspaceRowState { Added, Modified, Unchanged, LocalOnly, RemoteDeleted, ReleaseFile }

    /// <summary>下拉框/来源管理使用的统一来源模型。Release 支持由 SchemeReleaseService.IsSupportedHost 判定。</summary>
    public sealed class WorkspaceSourceOption
    {
        public string Id = "";
        public string Name = "";
        public string Host = "github.com";
        public string Repo = "";
        public string Branch = "";
        public string Root = "";
        public string Type = "git";
        public bool IsCustom;
        public string Note = "";
        public List<string> Exclude = new List<string>();
        public bool SynthesizeDefault;
        public List<string> SchemaList = new List<string>();

        public bool ReleaseSupported { get { return SchemeReleaseService.IsSupportedHost(Host) && Repo.Length > 0; } }

        public string Display
        {
            get
            {
                string host = string.IsNullOrEmpty(Host) ? "?" : Host;
                string name = string.IsNullOrEmpty(Name) ? Id : Name;
                string text = name + "  ·  " + (IsCustom ? "自定义" : "内置") + " · " + host + "/" + Repo;
                if (!ReleaseSupported) text += "  ·  不支持 Release";
                return text;
            }
        }

        public SchemeFilter BuildFilter() { return new SchemeFilter(Exclude); }

        public SchemeCatalogEntry ToCatalogEntry()
        {
            return new SchemeCatalogEntry
            {
                Id = Id, Name = Name, Host = Host, Repo = Repo, Branch = Branch, Root = Root, Type = Type,
                Exclude = new List<string>(Exclude), SynthesizeDefault = SynthesizeDefault,
                SchemaList = new List<string>(SchemaList), Note = Note, Release = ReleaseSupported ? "auto" : "none"
            };
        }

        public static WorkspaceSourceOption FromCatalog(SchemeCatalogEntry e)
        {
            return new WorkspaceSourceOption
            {
                Id = e.Id, Name = string.IsNullOrEmpty(e.Name) ? e.Id : e.Name, Host = e.Host, Repo = e.Repo,
                Branch = e.Branch, Root = e.Root, Type = "git", IsCustom = false, Note = e.Note,
                Exclude = new List<string>(e.Exclude), SynthesizeDefault = e.SynthesizeDefault,
                SchemaList = new List<string>(e.SchemaList)
            };
        }

        public static WorkspaceSourceOption FromCustom(CustomSource s)
        {
            return new WorkspaceSourceOption
            {
                Id = s.Id, Name = string.IsNullOrEmpty(s.Name) ? s.Id : s.Name, Host = s.Host, Repo = s.Repo,
                Branch = s.Branch, Root = s.Root, Type = "git", IsCustom = true, Note = s.Note,
                SynthesizeDefault = s.SynthesizeDefault, SchemaList = new List<string>(s.SchemaList ?? new List<string>()),
                Exclude = new List<string>()
            };
        }
    }

    /// <summary>工作区结果表中的一行。纯数据，不依赖 WinForms，便于逻辑测试。</summary>
    public sealed class WorkspaceDiffRow
    {
        public string Path = "";
        public WorkspaceRowState State;
        public long Size;
        public string Sha = "";
        public bool Checked;
        public bool Selectable;
    }

    public sealed class WorkspaceSummary
    {
        public int Added, Modified, Unchanged, LocalOnly, RemoteDeleted, ReleaseFiles;
        public int Selected, SelectedWrites, SelectedDeletes;
        public long SelectedBytes;
    }

    public static class SchemeWorkspaceRules
    {
        public const string IncrementalNeedsFull = "增量更新需要目标目录中已有的同步清单（" + SchemeStore.ManifestName + "）。目标尚无由方案工具安装的方案，请先选择「全量」完成首次拉取。";

        public static WorkspaceMethod MethodOf(int index)
        {
            if (index == 1) return WorkspaceMethod.Incremental;
            if (index == 2) return WorkspaceMethod.Release;
            return WorkspaceMethod.Full;
        }

        public static int IndexOf(WorkspaceMethod method)
        {
            if (method == WorkspaceMethod.Incremental) return 1;
            if (method == WorkspaceMethod.Release) return 2;
            return 0;
        }

        public static string MethodName(WorkspaceMethod method)
        {
            if (method == WorkspaceMethod.Incremental) return "增量";
            if (method == WorkspaceMethod.Release) return "Release";
            return "全量";
        }

        public static string DispositionName(WorkspaceDisposition d)
        {
            if (d == WorkspaceDisposition.Overwrite) return "直接覆盖";
            if (d == WorkspaceDisposition.Clear) return "清空后写入";
            return "备份后覆盖";
        }

        public static Disposition ToDisposition(WorkspaceDisposition d)
        {
            if (d == WorkspaceDisposition.Overwrite) return Disposition.Direct;
            if (d == WorkspaceDisposition.Clear) return Disposition.Clear;
            return Disposition.Backup;
        }

        public static string DefaultTarget(string sourceId)
        {
            string id = string.IsNullOrEmpty(sourceId) ? "scheme" : sourceId;
            try { id = DataStore.SanitizeId(id); } catch { }
            if (id.Length == 0) id = "scheme";
            return Path.Combine(DataStore.Root, id);
        }

        /// <summary>校验目标目录：不得是磁盘根、数据根本身或其祖先、内部缓存目录，也不得是已有文件。</summary>
        public static string ValidateTarget(string dir)
        {
            if (string.IsNullOrEmpty(dir) || dir.Trim().Length == 0) return "请选择目标目录。";
            string full;
            try { full = Path.GetFullPath(dir.Trim()); }
            catch (Exception) { return "目标目录路径无效，请重新选择。"; }
            string root = Path.GetFullPath(DataStore.Root).TrimEnd('\\');
            string trimmed = full.TrimEnd('\\');
            if (string.Equals(trimmed, Path.GetPathRoot(full).TrimEnd('\\'), StringComparison.OrdinalIgnoreCase)) return "不能直接写入磁盘根目录，请选择方案专用文件夹。";
            if (File.Exists(full)) return "目标路径是一个文件，请选择文件夹。";
            StringComparison cmp = StringComparison.OrdinalIgnoreCase;
            if (string.Equals(trimmed, root, cmp)) return "不能直接写入数据根本身，请选择数据根下的独立方案目录。";
            if (root.StartsWith(trimmed + "\\", cmp)) return "不能选择数据根的上级目录，请选择数据根下的独立方案目录。";
            string internalDir = Path.GetFullPath(DataStore.InternalDir).TrimEnd('\\');
            if (string.Equals(trimmed, internalDir, cmp) || trimmed.StartsWith(internalDir + "\\", cmp)) return "不能写入方案工具的内部缓存或日志目录，请另选目标目录。";
            return null;
        }

        /// <summary>目标是否已有普通文件（不含工具自己的备份、staging 与清单元数据）。</summary>
        public static bool HasUserFiles(string dir)
        {
            if (!Directory.Exists(dir)) return false;
            try
            {
                foreach (string file in Directory.GetFiles(dir, "*", SearchOption.AllDirectories))
                {
                    string rel = file.Substring(Path.GetFullPath(dir).TrimEnd('\\').Length).TrimStart('\\').Replace('\\', '/');
                    if (rel == SchemeStore.ManifestName || rel == SchemeStore.HistoryName || rel == SchemeStore.SourcesName) continue;
                    if (rel.StartsWith(".backup-", StringComparison.OrdinalIgnoreCase) || rel.StartsWith(".staging/", StringComparison.OrdinalIgnoreCase)) continue;
                    return true;
                }
                return false;
            }
            catch { }
            return true;
        }

        public static int CountUserFiles(string dir)
        {
            if (!Directory.Exists(dir)) return 0;
            int count = 0;
            try
            {
                foreach (string file in Directory.GetFiles(dir, "*", SearchOption.AllDirectories))
                {
                    string rel = file.Substring(Path.GetFullPath(dir).TrimEnd('\\').Length).TrimStart('\\').Replace('\\', '/');
                    if (rel == SchemeStore.ManifestName || rel == SchemeStore.HistoryName || rel == SchemeStore.SourcesName) continue;
                    if (rel.StartsWith(".backup-", StringComparison.OrdinalIgnoreCase) || rel.StartsWith(".staging/", StringComparison.OrdinalIgnoreCase)) continue;
                    count++;
                }
            }
            catch { }
            return count;
        }

        /// <summary>
        /// 「清空后写入」的受控清空：删除目标中的普通文件/空目录，但保留备份目录、staging
        /// 以及工具自己的同步清单/历史/来源元数据。这样清空后仍可在历史记录中找到本次安装
        /// 与之前的备份；调用方应先通过 SchemeApplier.Backup() 留下可恢复副本。
        /// 与 SchemeApplier.ClearKeepingBackups 不同，本方法不删除根部的 .bamboo-* 元数据文件。
        /// </summary>
        public static int ClearUserFilesKeepingMetadata(string dir)
        {
            if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir)) return 0;
            string root = Path.GetFullPath(dir).TrimEnd('\\');
            int removed = 0;
            foreach (string child in Directory.GetFileSystemEntries(root))
            {
                string name = Path.GetFileName(child);
                if (name.StartsWith(".backup-", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(name, SchemeApplier.StagingDirName, StringComparison.OrdinalIgnoreCase))
                    continue;
                FileAttributes attrs = File.GetAttributes(child);
                bool isDir = (attrs & FileAttributes.Directory) == FileAttributes.Directory;
                if (!isDir)
                {
                    if (string.Equals(name, SchemeStore.ManifestName, StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(name, SchemeStore.HistoryName, StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(name, SchemeStore.SourcesName, StringComparison.OrdinalIgnoreCase))
                        continue;
                    File.Delete(child);
                    removed++;
                    continue;
                }
                // 不跟随联接点/符号链接，避免清理越过用户选择的方案目录。
                if ((attrs & FileAttributes.ReparsePoint) == FileAttributes.ReparsePoint) continue;
                removed += ClearDirectoryContents(child);
                try { Directory.Delete(child, false); } catch { }
            }
            return removed;
        }

        private static int ClearDirectoryContents(string dir)
        {
            int removed = 0;
            foreach (string file in Directory.GetFiles(dir))
            {
                FileAttributes attrs = File.GetAttributes(file);
                if ((attrs & FileAttributes.ReparsePoint) == FileAttributes.ReparsePoint) continue;
                File.Delete(file);
                removed++;
            }
            foreach (string sub in Directory.GetDirectories(dir))
            {
                FileAttributes attrs = File.GetAttributes(sub);
                if ((attrs & FileAttributes.ReparsePoint) == FileAttributes.ReparsePoint) continue;
                removed += ClearDirectoryContents(sub);
                try { Directory.Delete(sub, false); } catch { }
            }
            return removed;
        }

        /// <summary>增量仅在目标已有同步清单时可用。返回 null 表示可用，否则返回给用户看的原因。</summary>
        public static string IncrementalBlockReason(string targetDir)
        {
            SchemeManifest manifest = SchemeStore.ReadManifest(targetDir);
            if (manifest == null) return IncrementalNeedsFull;
            return null;
        }

        public static bool IsSelectable(WorkspaceMethod method, WorkspaceRowState state)
        {
            if (state == WorkspaceRowState.LocalOnly) return false;
            if (state == WorkspaceRowState.Unchanged) return method != WorkspaceMethod.Incremental;
            if (state == WorkspaceRowState.RemoteDeleted) return method != WorkspaceMethod.Release;
            return true;
        }

        public static bool DefaultChecked(WorkspaceMethod method, WorkspaceRowState state)
        {
            // 「推荐选择」只勾选有改动和新增的文件：未变化（即使是全量/Release）、仅本地、
            // 远端已删除都默认不勾选；未变化项仍可由用户手动勾选后强制重写。
            return state == WorkspaceRowState.Added || state == WorkspaceRowState.Modified;
        }

        public static string StateText(WorkspaceRowState state)
        {
            switch (state)
            {
                case WorkspaceRowState.Added: return "新增";
                case WorkspaceRowState.Modified: return "修改";
                case WorkspaceRowState.Unchanged: return "未变化";
                case WorkspaceRowState.LocalOnly: return "仅本地";
                case WorkspaceRowState.RemoteDeleted: return "远端已删除";
                default: return "压缩包文件";
            }
        }

        /// <summary>
        /// 全量/增量比较后的结果行。未变化项在全量可勾选，增量不可勾选；仅本地项永远不自动删除；
        /// 远端已删除项来自上次同步清单而非“本地多出来的文件”，默认不勾选。
        /// </summary>
        public static List<WorkspaceDiffRow> BuildRows(WorkspaceMethod method, SchemeTreeResult tree, SyncPlan plan,
            SchemeManifest prior, bool useManifestForRemoteDeleted)
        {
            List<WorkspaceDiffRow> rows = new List<WorkspaceDiffRow>();
            if (plan == null) return rows;
            AddEntries(rows, method, plan.Added, WorkspaceRowState.Added);
            AddEntries(rows, method, plan.Modified, WorkspaceRowState.Modified);
            AddEntries(rows, method, plan.Unchanged, WorkspaceRowState.Unchanged);
            HashSet<string> remote = new HashSet<string>(StringComparer.Ordinal);
            if (tree != null && tree.Snapshot != null) foreach (string path in tree.Snapshot.Entries.Keys) remote.Add(path);
            HashSet<string> priorFiles = new HashSet<string>(StringComparer.Ordinal);
            if (useManifestForRemoteDeleted && prior != null)
                foreach (string path in prior.Files.Keys) priorFiles.Add(path);

            foreach (string path in plan.Removed)
            {
                if (priorFiles.Contains(path)) continue; // 由下面远端删除分支处理，无论它此刻是否还在本地
                WorkspaceDiffRow row = new WorkspaceDiffRow { Path = path, State = WorkspaceRowState.LocalOnly, Size = 0, Sha = "", Checked = false, Selectable = false };
                rows.Add(row);
            }
            if (useManifestForRemoteDeleted && prior != null)
            {
                List<string> deletedRemote = new List<string>();
                foreach (string path in prior.Files.Keys) if (!remote.Contains(path)) deletedRemote.Add(path);
                deletedRemote.Sort(StringComparer.Ordinal);
                foreach (string path in deletedRemote)
                {
                    WorkspaceDiffRow row = new WorkspaceDiffRow { Path = path, State = WorkspaceRowState.RemoteDeleted, Size = 0, Sha = "", Checked = false, Selectable = IsSelectable(method, WorkspaceRowState.RemoteDeleted) };
                    rows.Add(row);
                }
            }
            rows.Sort(delegate(WorkspaceDiffRow a, WorkspaceDiffRow b)
            {
                int state = StateOrder(a.State).CompareTo(StateOrder(b.State));
                return state != 0 ? state : string.CompareOrdinal(a.Path, b.Path);
            });
            return rows;
        }

        private static int StateOrder(WorkspaceRowState s)
        {
            switch (s)
            {
                case WorkspaceRowState.Modified: return 0;
                case WorkspaceRowState.Added: return 1;
                case WorkspaceRowState.RemoteDeleted: return 2;
                case WorkspaceRowState.Unchanged: return 3;
                case WorkspaceRowState.LocalOnly: return 4;
                default: return 5;
            }
        }

        private static void AddEntries(List<WorkspaceDiffRow> rows, WorkspaceMethod method, List<SchemeEntry> entries, WorkspaceRowState state)
        {
            foreach (SchemeEntry e in entries)
            {
                WorkspaceDiffRow row = new WorkspaceDiffRow();
                row.Path = e.Path;
                row.State = state;
                row.Size = e.Size;
                row.Sha = e.Sha ?? "";
                row.Selectable = IsSelectable(method, state);
                row.Checked = row.Selectable && DefaultChecked(method, state);
                rows.Add(row);
            }
        }

        /// <summary>
        /// Release 压缩包与目标目录现有文件逐文件比较：包内有而本地无 = 新增；大小或 SHA-256
        /// 不同 = 修改；完全一致 = 未变化；只有本地有 = 仅本地（不可勾选、不会被删除）。
        /// 新增/修改默认勾选，未变化默认不勾选但允许手动勾选后强制重写。
        /// </summary>
        public static List<WorkspaceDiffRow> BuildReleaseRows(List<SchemeZip.ZipEntryInfo> entries, SchemeSnapshot local)
        {
            List<WorkspaceDiffRow> rows = new List<WorkspaceDiffRow>();
            if (entries == null) return rows;
            HashSet<string> remotePaths = new HashSet<string>(StringComparer.Ordinal);
            foreach (SchemeZip.ZipEntryInfo e in entries)
            {
                remotePaths.Add(e.Path);
                WorkspaceRowState state;
                SchemeEntry le = null;
                if (local == null || local.Entries == null || !local.Entries.TryGetValue(e.Path, out le) || le == null)
                    state = WorkspaceRowState.Added;
                else if (le.Size == e.Size && string.Equals(le.Sha ?? "", e.Sha ?? "", StringComparison.OrdinalIgnoreCase))
                    state = WorkspaceRowState.Unchanged;
                else
                    state = WorkspaceRowState.Modified;
                WorkspaceDiffRow row = new WorkspaceDiffRow();
                row.Path = e.Path;
                row.State = state;
                row.Size = e.Size;
                row.Sha = e.Sha ?? "";
                row.Selectable = IsSelectable(WorkspaceMethod.Release, state);
                row.Checked = row.Selectable && DefaultChecked(WorkspaceMethod.Release, state);
                rows.Add(row);
            }
            if (local != null && local.Entries != null)
            {
                List<string> localOnly = new List<string>();
                foreach (string path in local.Entries.Keys) if (!remotePaths.Contains(path)) localOnly.Add(path);
                localOnly.Sort(StringComparer.Ordinal);
                foreach (string path in localOnly)
                    rows.Add(new WorkspaceDiffRow { Path = path, State = WorkspaceRowState.LocalOnly, Size = 0, Sha = "", Checked = false, Selectable = false });
            }
            rows.Sort(delegate(WorkspaceDiffRow a, WorkspaceDiffRow b)
            {
                int state = StateOrder(a.State).CompareTo(StateOrder(b.State));
                return state != 0 ? state : string.CompareOrdinal(a.Path, b.Path);
            });
            return rows;
        }

        public static bool CanApply(WorkspaceMethod method, List<WorkspaceDiffRow> rows)
        {
            return SelectedWrites(method, rows).Count > 0 || SelectedDeletes(method, rows).Count > 0;
        }

        public static List<WorkspaceDiffRow> SelectedWrites(WorkspaceMethod method, List<WorkspaceDiffRow> rows)
        {
            List<WorkspaceDiffRow> list = new List<WorkspaceDiffRow>();
            if (rows == null) return list;
            foreach (WorkspaceDiffRow row in rows)
            {
                if (!row.Checked || !IsSelectable(method, row.State)) continue;
                if (row.State == WorkspaceRowState.Added || row.State == WorkspaceRowState.Modified ||
                    row.State == WorkspaceRowState.Unchanged || row.State == WorkspaceRowState.ReleaseFile)
                    list.Add(row);
            }
            return list;
        }

        public static List<WorkspaceDiffRow> SelectedDeletes(WorkspaceMethod method, List<WorkspaceDiffRow> rows)
        {
            List<WorkspaceDiffRow> list = new List<WorkspaceDiffRow>();
            if (rows == null) return list;
            foreach (WorkspaceDiffRow row in rows)
                if (row.Checked && row.State == WorkspaceRowState.RemoteDeleted && IsSelectable(method, row.State)) list.Add(row);
            return list;
        }

        public static WorkspaceSummary Summarize(List<WorkspaceDiffRow> rows)
        {
            WorkspaceSummary s = new WorkspaceSummary();
            if (rows == null) return s;
            foreach (WorkspaceDiffRow row in rows)
            {
                switch (row.State)
                {
                    case WorkspaceRowState.Added: s.Added++; break;
                    case WorkspaceRowState.Modified: s.Modified++; break;
                    case WorkspaceRowState.Unchanged: s.Unchanged++; break;
                    case WorkspaceRowState.LocalOnly: s.LocalOnly++; break;
                    case WorkspaceRowState.RemoteDeleted: s.RemoteDeleted++; break;
                    case WorkspaceRowState.ReleaseFile: s.ReleaseFiles++; break;
                }
                if (row.Checked && row.Selectable)
                {
                    s.Selected++;
                    if (row.State == WorkspaceRowState.RemoteDeleted) s.SelectedDeletes++;
                    else { s.SelectedWrites++; s.SelectedBytes += Math.Max(0, row.Size); }
                }
            }
            return s;
        }
    }

    /// <summary>变更预览目录树中当前层的一个条目：子文件夹或文件。</summary>
    public sealed class WorkspaceTreeItem
    {
        public string Name = "";
        public string Path = "";
        public bool IsDir;
        public WorkspaceDiffRow Row;
        /// <summary>文件夹下（递归）可勾选文件总数与已勾选数；文件行分别为 1/0。</summary>
        public int SelectableCount;
        public int CheckedCount;

        public bool AllChecked { get { return SelectableCount > 0 && CheckedCount == SelectableCount; } }
        public bool SomeChecked { get { return CheckedCount > 0 && CheckedCount < SelectableCount; } }
    }

    /// <summary>
    /// 变更预览的目录树浏览规则（纯逻辑，不依赖 WinForms）。树上只决定“当前显示哪一层”；
    /// 勾选状态始终写在 WorkspaceDiffRow.Checked 上，因此切换目录不会丢失手动选择。
    /// </summary>
    public static class WorkspaceTree
    {
        public static string Normalize(string dir)
        {
            if (string.IsNullOrEmpty(dir)) return "";
            string s = dir.Replace('\\', '/');
            while (s.StartsWith("/", StringComparison.Ordinal)) s = s.Substring(1);
            while (s.EndsWith("/", StringComparison.Ordinal)) s = s.Substring(0, s.Length - 1);
            return s;
        }

        public static string ParentOf(string dir)
        {
            string s = Normalize(dir);
            int slash = s.LastIndexOf('/');
            return slash < 0 ? "" : s.Substring(0, slash);
        }

        /// <summary>面包屑：根“全部文件” → 每一级目录；Value 为该级完整相对目录（根为 ""）。</summary>
        public static List<KeyValuePair<string, string>> Breadcrumb(string dir)
        {
            List<KeyValuePair<string, string>> list = new List<KeyValuePair<string, string>>();
            list.Add(new KeyValuePair<string, string>("全部文件", ""));
            string s = Normalize(dir);
            if (s.Length == 0) return list;
            string[] parts = s.Split('/');
            string acc = "";
            foreach (string part in parts)
            {
                if (part.Length == 0) continue;
                acc = acc.Length == 0 ? part : acc + "/" + part;
                list.Add(new KeyValuePair<string, string>(part, acc));
            }
            return list;
        }

        public static bool DirectoryExists(List<WorkspaceDiffRow> rows, string dir)
        {
            string prefix = Normalize(dir);
            if (prefix.Length == 0) return true;
            if (rows == null) return false;
            foreach (WorkspaceDiffRow row in rows)
            {
                string path = Normalize(row.Path ?? "");
                if (path.StartsWith(prefix + "/", StringComparison.Ordinal)) return true;
            }
            return false;
        }

        /// <summary>当前目录直接包含的子文件夹（在前）与文件。</summary>
        public static List<WorkspaceTreeItem> Build(List<WorkspaceDiffRow> rows, string currentDir)
        {
            List<WorkspaceTreeItem> dirs = new List<WorkspaceTreeItem>();
            List<WorkspaceTreeItem> files = new List<WorkspaceTreeItem>();
            if (rows == null) return dirs;
            string prefix = Normalize(currentDir);
            Dictionary<string, WorkspaceTreeItem> seen = new Dictionary<string, WorkspaceTreeItem>(StringComparer.OrdinalIgnoreCase);
            foreach (WorkspaceDiffRow row in rows)
            {
                if (row == null) continue;
                string path = Normalize(row.Path ?? "");
                string rel;
                if (prefix.Length == 0) rel = path;
                else
                {
                    if (!path.StartsWith(prefix + "/", StringComparison.Ordinal)) continue;
                    rel = path.Substring(prefix.Length + 1);
                }
                if (rel.Length == 0) continue;
                int slash = rel.IndexOf('/');
                if (slash > 0)
                {
                    string name = rel.Substring(0, slash);
                    WorkspaceTreeItem item;
                    if (!seen.TryGetValue(name, out item))
                    {
                        item = new WorkspaceTreeItem();
                        item.Name = name;
                        item.Path = prefix.Length == 0 ? name : prefix + "/" + name;
                        item.IsDir = true;
                        seen[name] = item;
                        dirs.Add(item);
                    }
                }
                else if (rel.Length > 0)
                {
                    WorkspaceTreeItem item = new WorkspaceTreeItem();
                    item.Name = rel;
                    item.Path = path;
                    item.Row = row;
                    item.SelectableCount = row.Selectable ? 1 : 0;
                    item.CheckedCount = (row.Selectable && row.Checked) ? 1 : 0;
                    files.Add(item);
                }
            }
            foreach (WorkspaceTreeItem dir in dirs)
            {
                string dirPrefix = dir.Path + "/";
                foreach (WorkspaceDiffRow row in rows)
                {
                    if (row == null || !row.Selectable) continue;
                    if (!Normalize(row.Path ?? "").StartsWith(dirPrefix, StringComparison.Ordinal)) continue;
                    dir.SelectableCount++;
                    if (row.Checked) dir.CheckedCount++;
                }
            }
            Comparison<WorkspaceTreeItem> cmp = delegate(WorkspaceTreeItem a, WorkspaceTreeItem b)
            {
                int c = string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase);
                return c != 0 ? c : string.CompareOrdinal(a.Name, b.Name);
            };
            dirs.Sort(cmp);
            files.Sort(cmp);
            dirs.AddRange(files);
            return dirs;
        }

        public static List<WorkspaceDiffRow> Descendants(List<WorkspaceDiffRow> rows, string dir)
        {
            List<WorkspaceDiffRow> list = new List<WorkspaceDiffRow>();
            if (rows == null) return list;
            string prefix = Normalize(dir);
            if (prefix.Length == 0) { list.AddRange(rows); return list; }
            string needle = prefix + "/";
            foreach (WorkspaceDiffRow row in rows)
                if (row != null && Normalize(row.Path ?? "").StartsWith(needle, StringComparison.Ordinal)) list.Add(row);
            return list;
        }

        /// <summary>
        /// 勾选/取消一个文件夹：若其下所有可选文件都已勾选则全部取消（含未变化项），否则全部勾选。
        /// 不可选中的仅本地文件保持不变。返回操作后该文件夹是否全选。
        /// </summary>
        public static bool ToggleFolder(List<WorkspaceDiffRow> rows, string dir)
        {
            List<WorkspaceDiffRow> children = Descendants(rows, dir);
            bool all = true;
            int selectable = 0;
            foreach (WorkspaceDiffRow row in children)
            {
                if (row == null || !row.Selectable) continue;
                selectable++;
                if (!row.Checked) all = false;
            }
            if (selectable == 0) return false;
            bool next = !all;
            foreach (WorkspaceDiffRow row in children)
            {
                if (row == null || !row.Selectable) continue;
                row.Checked = next;
            }
            return next;
        }
    }

    /// <summary>最近目标目录与上次选择，保存在数据根内部目录（工作区偏好，不是安装元数据）。</summary>
    public static class SchemeWorkspacePrefs
    {
        private static string PrefFile { get { return Path.Combine(DataStore.InternalDir, "workspace-prefs.txt"); } }

        public static List<string> LoadRecentTargets()
        {
            List<string> result = new List<string>();
            try
            {
                if (!File.Exists(PrefFile)) return result;
                foreach (string raw in File.ReadAllLines(PrefFile, Encoding.UTF8))
                {
                    string line = (raw ?? "").Trim();
                    if (line.Length == 0 || !Directory.Exists(line)) continue;
                    bool exists = false;
                    foreach (string seen in result) if (string.Equals(seen, line, StringComparison.OrdinalIgnoreCase)) { exists = true; break; }
                    if (!exists) result.Add(line);
                    if (result.Count >= 8) break;
                }
            }
            catch { }
            return result;
        }

        public static void RememberTarget(string dir)
        {
            try
            {
                if (string.IsNullOrEmpty(dir)) return;
                string full = Path.GetFullPath(dir.Trim());
                List<string> list = new List<string> { full };
                foreach (string old in LoadRecentTargets())
                    if (!string.Equals(old, full, StringComparison.OrdinalIgnoreCase)) list.Add(old);
                if (list.Count > 8) list.RemoveRange(8, list.Count - 8);
                Directory.CreateDirectory(DataStore.InternalDir);
                File.WriteAllLines(PrefFile, list.ToArray(), new UTF8Encoding(false));
            }
            catch { }
        }

        public static void ResetRecent()
        {
            try { if (File.Exists(PrefFile)) File.Delete(PrefFile); } catch { }
        }
    }
}
