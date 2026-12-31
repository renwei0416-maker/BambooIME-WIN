using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading;

namespace BambooIME
{
    /// <summary>扩展词库的暂存、启停、注释注入与事务恢复。只在本地调用方提供的目录中写文件。</summary>
    public static partial class WanxiangExtras
    {
        private const string BaseTopDict = "wanxiang.dict.yaml";
        private const string ProTopDict = "wanxiang_pro.dict.yaml";

        private static string TopDict(string targetId)
        {
            return targetId == WanxiangCatalog.ProId ? ProTopDict : BaseTopDict;
        }

        private static string GeneratedRelative(string targetId, string id)
        {
            return "dicts/" + id + (targetId == WanxiangCatalog.ProId ? ".pro" : "");
        }

        private static string GeneratedFileRelative(string targetId, string id)
        {
            return GeneratedRelative(targetId, id) + ".dict.yaml";
        }

        private static HashSet<string> EnabledSet(IEnumerable<string> enabled)
        {
            HashSet<string> set = new HashSet<string>(StringComparer.Ordinal);
            if (enabled != null) foreach (string id in enabled) if (!string.IsNullOrEmpty(id)) set.Add(id);
            return set;
        }

        private static WanxiangExtraEntry FindEntry(WanxiangExtrasState state, string id)
        {
            foreach (WanxiangExtraEntry entry in state.Entries)
                if (string.Equals(entry.Id, id, StringComparison.Ordinal)) return entry;
            return null;
        }

        private static void TryDelete(string path)
        {
            try { if (File.Exists(path)) File.Delete(path); } catch { }
        }

        private static void TryDeleteDir(string path)
        {
            try { if (Directory.Exists(path)) Directory.Delete(path, true); } catch { }
        }

        /// <summary>
        /// 更新成功后清理早期版本遗留在方案根目录与原始缓存里的增量词库文件。
        /// Base 还清理旧安装包遗留的 dicts/BambooPopular.dict.yaml：仅当它未启用且本地状态没有采用过它时才删除，
        /// 已启用或已记录过来源的词库保留，避免升级后断词。
        /// </summary>
        private static void CleanupLegacyFiles(string root, string targetId, string targetDir)
        {
            TryDelete(Path.Combine(targetDir, LegacyBambooId + ".dict.yaml"));
            TryDelete(RawPath(root, LegacyBambooId));
            if (targetId != WanxiangCatalog.BaseId) return;
            bool keep = false;
            try
            {
                WanxiangExtrasState state = LoadState(root, targetId);
                if (state != null)
                {
                    string popular = WanxiangExtras.BambooIds[1];
                    keep = WanxiangExtras.EffectiveEnabled(state).Contains(popular) ||
                        state.Sources.ContainsKey(popular);
                }
            }
            catch { keep = true; }
            if (!keep) TryDelete(Path.Combine(targetDir, "dicts", WanxiangExtras.BambooIds[1] + ".dict.yaml"));
        }

        private static string NormalizeNewlines(string text)
        {
            return text.TrimStart('\uFEFF').Replace("\r\n", "\n").Replace('\r', '\n');
        }

        private static bool IsSafeGenerated(string relative)
        {
            if (relative == null || relative.Length == 0) return false;
            return relative.StartsWith("dicts/", StringComparison.Ordinal) &&
                relative.IndexOf('\\') < 0 && relative.IndexOf(':') < 0 &&
                relative.IndexOf("..", StringComparison.Ordinal) < 0;
        }

        private static string CopyText(string source)
        {
            byte[] bytes = File.ReadAllBytes(source);
            return new UTF8Encoding(false, true).GetString(bytes);
        }

        /// <summary>严格检查下载的 Rime 词典原始字节，拒绝伪装成词库的任意文本。</summary>
        /// <remarks>BambooUpdate 出厂时刻意只有 YAML 头、可在补齐词条前直接部署，因此允许它为空正文。</remarks>
        public static bool ValidateDictionary(byte[] raw, string expectedId, out string error, bool allowEmpty = false)
        {
            error = null;
            if (raw == null || raw.Length == 0 || raw.Length > 160L * 1024 * 1024)
            {
                error = "词库文件为空或超出大小限制。";
                return false;
            }
            string text;
            try { text = new UTF8Encoding(false, true).GetString(raw); }
            catch { error = "词库文件不是有效的 UTF-8 文本。"; return false; }
            if (text.IndexOf('\0') >= 0)
            {
                error = "词库文件含有无效的空字符。";
                return false;
            }
            string normalized = NormalizeNewlines(text);
            string[] lines = normalized.Split('\n');
            int yamlStart = -1;
            for (int i = 0; i < lines.Length; i++)
            {
                if (lines[i].Trim() == "---") { yamlStart = i; break; }
                if (lines[i].Trim().Length != 0 && !lines[i].TrimStart().StartsWith("#", StringComparison.Ordinal))
                {
                    error = "词库文件缺少 Rime 词典的 YAML 头（首个有效内容前需要 ---）。";
                    return false;
                }
            }
            if (yamlStart < 0) { error = "词库文件缺少 Rime 词典的 YAML 头。"; return false; }
            int headerEnd = -1;
            for (int i = yamlStart + 1; i < lines.Length; i++)
            {
                string trimmed = lines[i].Trim();
                if (trimmed == "..." || trimmed == "---") { headerEnd = i; break; }
            }
            if (headerEnd < 0) { error = "词库文件的 YAML 头没有结束标记。"; return false; }
            string name = null, version = null, sort = null;
            for (int i = yamlStart + 1; i < headerEnd; i++)
            {
                string trimmed = lines[i].Trim();
                if (trimmed.Length == 0 || trimmed.StartsWith("#", StringComparison.Ordinal)) continue;
                int colon = trimmed.IndexOf(':');
                if (colon <= 0) { error = "词库文件的 YAML 头含有无法识别的行。"; return false; }
                string key = trimmed.Substring(0, colon).Trim();
                string value = trimmed.Substring(colon + 1).Trim();
                if (key == "name") name = value;
                else if (key == "version") version = value;
                else if (key == "sort") sort = value;
            }
            if (string.IsNullOrEmpty(name) || string.IsNullOrEmpty(version) || string.IsNullOrEmpty(sort))
            {
                error = "词库文件的 YAML 头缺少 name、version 或 sort。";
                return false;
            }
            if (!string.IsNullOrEmpty(expectedId) && !string.Equals(name.Trim('"', '\''), expectedId, StringComparison.Ordinal))
            {
                error = "词库名称与清单标识不一致（" + expectedId + "）。";
                return false;
            }
            int entries = 0;
            for (int i = headerEnd + 1; i < lines.Length; i++)
            {
                string trimmed = lines[i].Trim();
                if (trimmed.Length == 0 || trimmed.StartsWith("#", StringComparison.Ordinal)) continue;
                string[] columns = lines[i].Split('\t');
                if (columns.Length < 2 || columns[0].Trim().Length == 0 || columns[1].Trim().Length == 0)
                {
                    error = "词库正文含有无效词条（需要以制表符分隔的文本和编码）。";
                    return false;
                }
                entries++;
            }
            if (entries == 0 && !allowEmpty) { error = "词库正文没有任何有效词条。"; return false; }
            return true;
        }

        private sealed class StagePlan
        {
            public List<string> WriteIds = new List<string>();
            public List<string> DeleteIds = new List<string>();
            public bool HasChanges;
        }

        private static WanxiangExtraEntry FindEntry(IList<WanxiangExtraEntry> entries, string id)
        {
            if (entries == null) return null;
            foreach (WanxiangExtraEntry entry in entries)
                if (string.Equals(entry.Id, id, StringComparison.Ordinal)) return entry;
            return null;
        }

        /// <summary>Pro 下 abbrev/en/mixed 与 Base 一样直接使用原始文件；其余（含扩展）为带辅助码的派生文件。</summary>
        public static bool TargetIsPassthrough(string targetId, WanxiangExtraEntry entry)
        {
            return string.Equals(TargetRelative(targetId, entry), entry.TargetBase, StringComparison.Ordinal);
        }

        private static bool IsPassthrough(string targetId, WanxiangExtraEntry entry)
        {
            return TargetIsPassthrough(targetId, entry);
        }

        private static bool HashEquals(string path, WanxiangExtraEntry entry)
        {
            try
            {
                if (!File.Exists(path) || new FileInfo(path).Length != entry.Size) return false;
                return string.Equals(WanxiangCatalog.ComputeSha256(path), entry.Sha256, StringComparison.OrdinalIgnoreCase);
            }
            catch { return false; }
        }

        private static bool IsTargetCurrent(string targetId, string targetDir, WanxiangExtrasState state,
            WanxiangExtraEntry entry, string rel)
        {
            try
            {
                string path = Path.Combine(targetDir, rel.Replace('/', Path.DirectorySeparatorChar));
                if (!File.Exists(path)) return false;
                bool passthrough = targetId == WanxiangCatalog.BaseId || IsPassthrough(targetId, entry);
                string recorded;
                if (state != null && state.Sources.TryGetValue(entry.Id, out recorded))
                {
                    if (!string.Equals(recorded, entry.Sha256, StringComparison.OrdinalIgnoreCase)) return false;
                    // Base 原始文件直接复核字节；Pro 派生文件与原始表哈希不同，只能信任上次成功采用的源哈希与文件存在。
                    return passthrough ? HashEquals(path, entry) : true;
                }
                if (passthrough) return HashEquals(path, entry);
                if (state != null)
                {
                    // 旧状态只记录扩展条目：源哈希一致说明派生文件仍基于同一份清单源。
                    foreach (WanxiangExtraEntry old in state.Entries)
                    {
                        if (string.Equals(old.Id, entry.Id, StringComparison.Ordinal) &&
                            string.Equals(old.Sha256, entry.Sha256, StringComparison.OrdinalIgnoreCase)) return true;
                    }
                }
                return false;
            }
            catch { return false; }
        }

        /// <summary>只读预览每个词库对目标方案的状态；不改动任何文件或状态。</summary>
        public static List<WanxiangDictItemStatus> Preview(string root, string targetId, string auxCode,
            IList<WanxiangExtraEntry> manifest, IList<string> enabled)
        {
            List<WanxiangDictItemStatus> list = new List<WanxiangDictItemStatus>();
            if (manifest == null) return list;
            string targetDir = Path.Combine(root, targetId);
            WanxiangExtrasState state = LoadState(root, targetId);
            HashSet<string> on = EnabledSet(enabled ?? WanxiangMount.EnabledIds(targetDir, targetId));
            foreach (WanxiangExtraEntry entry in manifest)
            {
                WanxiangDictItemStatus item = new WanxiangDictItemStatus();
                item.Entry = entry;
                string rel = TargetRelative(targetId, entry);
                item.Applicable = rel != null;
                item.Enabled = (entry.IsExtra || entry.IsBamboo) && on.Contains(entry.Id);
                bool cached;
                item.Cached = IsCachedCurrent(root, entry, out cached);
                item.Current = item.Applicable && IsTargetCurrent(targetId, targetDir, state, entry, rel);
                list.Add(item);
            }
            return list;
        }

        private static StagePlan BuildPlan(string root, string targetId, WanxiangExtrasState state, IList<WanxiangDictItemStatus> statuses,
            IList<string> enabled, string auxCode)
        {
            StagePlan plan = new StagePlan();
            HashSet<string> on = EnabledSet(enabled);
            HashSet<string> wasOn = EnabledSet(WanxiangMount.EnabledIds(Path.Combine(root, targetId), targetId));
            bool auxChanged = targetId == WanxiangCatalog.ProId &&
                !string.Equals(state.AuxCode ?? "", auxCode ?? "", StringComparison.Ordinal);
            foreach (WanxiangDictItemStatus s in statuses)
            {
                if (!s.Applicable || !s.Entry.IsBuiltin) continue;
                bool derived = targetId == WanxiangCatalog.ProId && !IsPassthrough(targetId, s.Entry);
                if (!s.Current || (derived && auxChanged)) plan.WriteIds.Add(s.Entry.Id);
            }
            foreach (WanxiangDictItemStatus s in statuses)
            {
                if (!s.Entry.IsExtra) continue;
                bool isOn = on.Contains(s.Entry.Id);
                bool was = wasOn.Contains(s.Entry.Id);
                if (isOn)
                {
                    bool derived = targetId == WanxiangCatalog.ProId;
                    if (!s.Current || !was || (derived && auxChanged)) plan.WriteIds.Add(s.Entry.Id);
                }
                // 停用的扩展词库只从 bamboo 的词库层移除；已下载文件保留在本机，便于再次启用时免下载。
            }
            foreach (WanxiangDictItemStatus s in statuses)
            {
                if (!s.Applicable || !s.Entry.IsBamboo) continue;
                bool isOn = on.Contains(s.Entry.Id);
                bool was = wasOn.Contains(s.Entry.Id);
                if (isOn)
                {
                    bool derived = targetId == WanxiangCatalog.ProId && !IsPassthrough(targetId, s.Entry);
                    if (!s.Current || !was || (derived && auxChanged)) plan.WriteIds.Add(s.Entry.Id);
                }
                // 停用的增量词库同样只移出词库层。
            }
            plan.HasChanges = plan.WriteIds.Count > 0 || plan.DeleteIds.Count > 0 || !on.SetEquals(wasOn);
            return plan;
        }

        /// <summary>
        /// 把将要写入的原始/派生文件构建到暂存目录：校验每个原始文件的大小、SHA-256、YAML 头与词条；
        /// Pro 的派生内置词库（含 BambooUpdate / BambooPopular）与已启用扩展按当前辅助码重生成，并重建顶层 dictionary 的 import_tables。
        /// </summary>
        private static bool BuildStage(string root, string targetId, string auxCode, IList<WanxiangExtraEntry> entries,
            IList<string> layerItems, string targetDir, string stage, IList<string> writeIds, string seedOverride,
            out string error, out string warning, out List<string> writtenRels)
        {
            error = null;
            warning = null;
            writtenRels = new List<string>();
            try
            {
                if (Directory.Exists(stage)) Directory.Delete(stage, true);
                Directory.CreateDirectory(stage);
                string topName = TopDict(targetId);
                string targetTop = Path.Combine(targetDir, topName);
                if (!File.Exists(targetTop))
                {
                    error = "当前 " + targetId + " 方案缺少 " + topName + "，无法更新词库。";
                    return false;
                }
                Dictionary<string, string> auxMap = null;
                foreach (string id in writeIds)
                {
                    if (targetId != WanxiangCatalog.ProId) continue;
                    WanxiangExtraEntry probe = FindEntry(entries, id);
                    if (probe != null && !IsPassthrough(targetId, probe))
                    {
                        if (string.IsNullOrEmpty(auxCode)) { error = "当前 Pro 方案没有可用的辅助码，无法生成词库读音注释。"; return false; }
                        using (WanxiangSeed seed = WanxiangSeed.Open(seedOverride))
                            auxMap = WanxiangLocalRenderer.LoadAuxMap(seed, auxCode);
                        break;
                    }
                }
                foreach (string id in writeIds)
                {
                    WanxiangExtraEntry entry = FindEntry(entries, id);
                    if (entry == null) { error = "缺少词库条目：" + id; return false; }
                    string rel = TargetRelative(targetId, entry);
                    if (rel == null) { error = "词库“" + entry.Name + "”不适用于当前方案。"; return false; }
                    if (!IsSafeGenerated(rel)) { error = "词库输出路径不合法：" + id; return false; }
                    string raw = RawPath(root, id);
                    if (!VerifyFile(raw, entry))
                    {
                        error = "词库“" + entry.Name + "”缓存缺失或校验失败，请重新下载。";
                        return false;
                    }
                    byte[] original = File.ReadAllBytes(raw);
                    string shapeError;
                    bool allowEmpty = string.Equals(id, "BambooUpdate", StringComparison.Ordinal);
                    if (!ValidateDictionary(original, entry.IsExtra || entry.IsBamboo ? id : "", out shapeError, allowEmpty))
                    {
                        error = "词库“" + entry.Name + "”格式无效：" + shapeError;
                        return false;
                    }
                    string dest = Path.Combine(stage, rel.Replace('/', Path.DirectorySeparatorChar));
                    Directory.CreateDirectory(Path.GetDirectoryName(dest));
                    bool derived = targetId == WanxiangCatalog.ProId && !IsPassthrough(targetId, entry);
                    if (!derived)
                    {
                        File.WriteAllBytes(dest, original);
                    }
                    else
                    {
                        string source = NormalizeNewlines(CopyText(raw));
                        string injectWarning;
                        string output = WanxiangLocalRenderer.InjectAuxCodesTolerant(source, auxMap, ";", out injectWarning);
                        if (output == null) { error = "词库“" + entry.Name + "”无法生成辅助码注释：" + injectWarning; return false; }
                        if (!ValidateDictionary(new UTF8Encoding(false, true).GetBytes(output), entry.IsExtra || entry.IsBamboo ? id : "", out shapeError, allowEmpty))
                        {
                            error = "词库“" + entry.Name + "”生成后格式校验失败：" + shapeError;
                            return false;
                        }
                        if (warning == null && injectWarning != null) warning = entry.Name + "：" + injectWarning;
                        File.WriteAllText(dest, output, new UTF8Encoding(false));
                    }
                    writtenRels.Add(rel);
                }
                // 顶层词库保持不变；核心词库与词库层写入新建的 bamboo.dict.yaml。
                string bambooText = WanxiangMount.BuildTextFromTarget(targetDir, targetId, layerItems, out error);
                if (bambooText == null) return false;
                File.WriteAllText(Path.Combine(stage, WanxiangMount.DictFile), bambooText, new UTF8Encoding(false));
                writtenRels.Add(WanxiangMount.DictFile);
                return true;
            }
            catch (Exception ex)
            {
                error = ex.Message;
                return false;
            }
        }

        private static void AtomicCopy(string source, string target)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(target));
            string temp = target + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                File.Copy(source, temp, true);
                if (File.Exists(target)) File.Replace(temp, target, null); else File.Move(temp, target);
            }
            catch
            {
                try { File.Copy(source, target, true); } finally { TryDelete(temp); }
                throw;
            }
            finally { TryDelete(temp); }
        }

        private static string BackupFile(string target, string backupRoot, string relative)
        {
            if (!File.Exists(target)) return null;
            string dest = Path.Combine(backupRoot, relative.Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(Path.GetDirectoryName(dest));
            File.Copy(target, dest, true);
            return dest;
        }

        private static void RollbackApplied(string target, string backupDir, List<string> touched)
        {
            if (touched == null) return;
            foreach (string rel in touched)
            {
                if (rel == null) continue;
                try
                {
                    string backup = Path.Combine(backupDir ?? "", rel.Replace('/', Path.DirectorySeparatorChar));
                    string file = Path.Combine(target, rel.Replace('/', Path.DirectorySeparatorChar));
                    if (backupDir != null && File.Exists(backup))
                    {
                        Directory.CreateDirectory(Path.GetDirectoryName(file));
                        File.Copy(backup, file, true);
                    }
                    else TryDelete(file);
                }
                catch { }
            }
        }

        private static bool ApplyStageSimple(string stage, string target, string work, out string backupDir,
            out List<string> touched, out string error)
        {
            error = null;
            backupDir = Path.Combine(work, "apply-" + Guid.NewGuid().ToString("N"));
            touched = new List<string>();
            try
            {
                Directory.CreateDirectory(backupDir);
                foreach (string source in Directory.GetFiles(stage, "*", SearchOption.AllDirectories))
                {
                    string rel = source.Substring(stage.Length).TrimStart(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                        .Replace(Path.DirectorySeparatorChar, '/');
                    if (!IsSafeGenerated(rel) && rel != TopDict(WanxiangCatalog.BaseId) && rel != TopDict(WanxiangCatalog.ProId) &&
                        rel != WanxiangMount.DictFile && rel != WanxiangMount.DictName) continue;
                    touched.Add(rel);
                    string file = Path.Combine(target, rel.Replace('/', Path.DirectorySeparatorChar));
                    BackupFile(file, backupDir, rel);
                }
                foreach (string rel in touched)
                {
                    string source = Path.Combine(stage, rel.Replace('/', Path.DirectorySeparatorChar));
                    string file = Path.Combine(target, rel.Replace('/', Path.DirectorySeparatorChar));
                    AtomicCopy(source, file);
                }
                return true;
            }
            catch (Exception ex)
            {
                error = ex.Message;
                RollbackApplied(target, backupDir, touched);
                return false;
            }
        }

        /// <summary>在停止服务/写方案包之前下载并验证已启用项，避免网络等待发生在输入法不可用期间。</summary>
        public static bool EnsureEnabledCached(string root, string targetId, out string error,
            Action<string, long, long> progress)
        {
            error = null;
            try
            {
                if (!KnownTarget(targetId)) { error = "未知的方案目标：" + targetId; return false; }
                WanxiangExtrasState state = LoadState(root, targetId);
                foreach (string id in WanxiangMount.EnabledIds(Path.Combine(root, targetId), targetId))
                {
                    WanxiangExtraEntry entry = FindEntry(state, id);
                    if (entry == null)
                    {
                        if (IsBambooId(id)) continue;
                        error = "已启用的扩展词库在本地状态中没有条目：" + id;
                        return false;
                    }
                    if (!EnsureDownloaded(root, entry, out error, progress)) return false;
                }
                return true;
            }
            catch (Exception ex) { error = ex.Message; return false; }
        }

        /// <summary>
        /// 本地渲染/更新流程在写入方案文件后调用；根据已保存状态注入注释并启用目标目录的导入。
        /// 调用方已有整个目标目录的备份和回滚；这里自己也会在失败时恢复本次碰过的文件。
        /// </summary>
        public static bool ApplyEnabledToTarget(string root, string targetId, string auxCode, string targetDir,
            string seedOverride, out string error, out string warning)
        {
            error = null;
            warning = null;
            try
            {
                if (!KnownTarget(targetId)) { error = "未知的方案目标：" + targetId; return false; }
                CleanupLegacyFiles(root, targetId, targetDir);
                WanxiangExtrasState state = LoadState(root, targetId);
                List<string> layerItems = WanxiangMount.LayerItems(targetDir, targetId);
                List<string> writeIds = new List<string>();
                foreach (string id in WanxiangMount.EnabledIds(targetDir, targetId))
                {
                    WanxiangExtraEntry entry = FindEntry(state, id);
                    if (entry == null)
                    {
                        if (IsBambooId(id)) continue;
                        error = "已启用的扩展词库在本地状态中没有条目：" + id;
                        return false;
                    }
                    writeIds.Add(id);
                }
                string work = Path.Combine(StoreRoot(root), "work-" + Guid.NewGuid().ToString("N"));
                string stage = Path.Combine(work, "stage");
                string backupDir;
                List<string> touched;
                try
                {
                    state.TargetId = targetId;
                    if (targetId != WanxiangCatalog.ProId) auxCode = "";
                    List<string> written;
                    if (!BuildStage(root, targetId, auxCode, state.Entries, layerItems, targetDir, stage,
                        writeIds, seedOverride, out error, out warning, out written)) return false;
                    if (!ApplyStageSimple(stage, targetDir, work, out backupDir, out touched, out error)) return false;
                    return true;
                }
                finally { TryDeleteDir(work); }
            }
            catch (Exception ex) { error = ex.Message; return false; }
        }

        private static void RestoreStateBytes(string statePath, byte[] oldState)
        {
            try
            {
                if (oldState == null) TryDelete(statePath);
                else
                {
                    string temp = statePath + "." + Guid.NewGuid().ToString("N") + ".tmp";
                    File.WriteAllBytes(temp, oldState);
                    if (File.Exists(statePath)) File.Replace(temp, statePath, null); else File.Move(temp, statePath);
                }
            }
            catch { }
        }

        private static string RollbackCommit(string target, string backupDir, List<string> touched, string statePath,
            byte[] oldState, bool startServerNeeded, Action startServer, Func<ToolResult> deploy)
        {
            string problems = "";
            try
            {
                RollbackApplied(target, backupDir, touched);
                RestoreStateBytes(statePath, oldState);
                if (startServerNeeded && startServer != null)
                {
                    try { startServer(); } catch (Exception ex) { problems += "重新启动输入法服务失败：" + ex.Message + "\r\n"; }
                }
                if (deploy != null)
                {
                    try
                    {
                        ToolResult again = deploy();
                        if (again == null || !again.Ok)
                            problems += "旧词库状态重新部署失败：" + (again == null ? "未知错误" : again.ToMessage()) + "\r\n";
                    }
                    catch (Exception ex) { problems += "旧词库状态重新部署失败：" + ex.Message + "\r\n"; }
                }
            }
            catch (Exception ex) { problems += ex.Message; }
            return problems;
        }

        private static void AddUnique(List<string> list, string value)
        {
            if (!string.IsNullOrEmpty(value) && !list.Contains(value)) list.Add(value);
        }

        /// <summary>
        /// 手动“更新并部署”的统一事务：
        /// 1) 只读比较目标方案已有文件与清单；无变化直接返回；
        /// 2) 下载所有需要的原始词库到缓存并逐文件校验大小、SHA-256（不触碰方案目录）；
        /// 3) 在暂存构建新文件（Base 原始 11 份；Pro 实际 10 份，其中 7 份派生与已启用的自有词库按当前辅助码重生成；已启用扩展保留）；
        /// 4) 停服务 → 备份词库/顶层 dictionary/状态 → 写状态 → 删除旧词库文件 → 复制新文件 → 部署 → 启动服务；
        /// 5) 部署失败时恢复旧文件与旧状态、重新启动服务并重新部署旧状态。
        /// </summary>
        public static WanxiangDictOutcome CommitDictUpdates(string root, string targetId, string auxCode,
            IList<WanxiangExtraEntry> manifest, IList<string> enabled, Func<ToolResult> deploy,
            Func<bool> isServerRunning, Func<ToolResult> stopServer, Action startServer,
            string seedOverride, WanxiangDictProgress progress)
        {
            WanxiangDictOutcome outcome = new WanxiangDictOutcome();
            if (manifest == null || manifest.Count == 0) { outcome.Error = "词库清单为空。"; return outcome; }
            if (!KnownTarget(targetId)) { outcome.Error = "未知的方案目标：" + targetId; return outcome; }
            if (targetId != WanxiangCatalog.ProId) auxCode = "";
            string target = Path.Combine(root, targetId);
            string work = null;
            List<string> touched = null;
            string backupDir = null;
            byte[] oldState = null;
            bool serviceStopped = false;
            bool stateSaved = false;
            bool filesApplied = false;
            string statePath = StatePath(root, targetId);
            try
            {
                if (!Directory.Exists(target)) { outcome.Error = "目标方案目录不存在：" + target; return outcome; }
                HashSet<string> on = EnabledSet(enabled);
                foreach (string id in on)
                    if (!IsExtraId(id) && !IsBambooId(id)) { outcome.Error = "启用的词库不是可选扩展词库：" + id; return outcome; }
                WanxiangExtrasState old = LoadState(root, targetId);
                WanxiangExtrasState next = MergeWithManifest(old, manifest);
                next.TargetId = targetId;
                next.AuxCode = auxCode ?? "";
                List<string> orderedEnabled = new List<string>();
                foreach (string id in ExtraIds) if (on.Contains(id)) orderedEnabled.Add(id);
                foreach (string id in BambooIds) if (on.Contains(id)) orderedEnabled.Add(id);
                next.Enabled = orderedEnabled;
                next.BambooDecided = true;
                List<string> layerItems = WanxiangMount.ComposeLayers(targetId, orderedEnabled, WanxiangMount.LayerItems(target, targetId));

                List<WanxiangDictItemStatus> statuses = Preview(root, targetId, auxCode, manifest, orderedEnabled);
                StagePlan plan = BuildPlan(root, targetId, old, statuses, orderedEnabled, auxCode);
                if (progress != null) progress("preview", 0, 0, "", 0, 0);
                if (!plan.HasChanges)
                {
                    outcome.Ok = true;
                    outcome.Changed = false;
                    DataStore.Log("wanxiang dicts already current target=" + targetId);
                    return outcome;
                }

                // ── 1) 下载并校验（服务仍在运行、方案目录未动）──
                WanxiangExtras.ResetSourcePreference();
                int index = 0;
                foreach (string id in plan.WriteIds)
                {
                    WanxiangExtraEntry entry = FindEntry(manifest, id);
                    if (entry == null) { outcome.Error = "清单中缺少词库：" + id; return outcome; }
                    index++;
                    bool already;
                    IsCachedCurrent(root, entry, out already);
                    string name = entry.Name;
                    int capturedIndex = index;
                    int capturedTotal = plan.WriteIds.Count;
                    long total = entry.Size;
                    Action<string, long, long> inner = null;
                    if (progress != null)
                    {
                        inner = delegate(string label, long done, long size)
                        {
                            progress("download", capturedIndex, capturedTotal, label, done, size);
                        };
                    }
                    if (progress != null) progress("download", capturedIndex, capturedTotal, name, 0, total);
                    string downloadError;
                    if (!EnsureDownloaded(root, entry, out downloadError, inner))
                    {
                        outcome.Error = downloadError;
                        return outcome;
                    }
                    if (!already) outcome.Downloaded++;
                }

                // ── 2) 暂存构建完整新文件集（不触碰方案目录）──
                work = Path.Combine(StoreRoot(root), "work-" + Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(work);
                string stage = Path.Combine(work, "stage");
                if (progress != null) progress("build", 0, 0, "", 0, 0);
                List<string> stageRels;
                if (!BuildStage(root, targetId, next.AuxCode, next.Entries, layerItems, target, stage,
                    plan.WriteIds, seedOverride, out outcome.Error, out outcome.Warning, out stageRels)) return outcome;

                // ── 3) 停止服务（若正在运行）──
                bool wasRunning = isServerRunning != null && isServerRunning();
                if (wasRunning && stopServer != null)
                {
                    if (progress != null) progress("stop", 0, 0, "", 0, 0);
                    ToolResult stop = null;
                    string stopError = null;
                    try { stop = stopServer(); } catch (Exception ex) { stopError = ex.Message; }
                    if (stopError != null || stop == null || !stop.Ok)
                    {
                        outcome.Error = "无法停止输入法服务，尚未改动任何词库文件：" +
                            (stopError ?? (stop == null ? "未知错误" : stop.ToMessage()));
                        return outcome;
                    }
                    for (int i = 0; i < 40 && isServerRunning(); i++) Thread.Sleep(100);
                    if (isServerRunning()) { outcome.Error = "输入法服务仍在运行，尚未改动任何词库文件。"; return outcome; }
                }
                serviceStopped = wasRunning;

                // ── 4) 备份旧词库、顶层 dictionary 与状态 ──
                if (progress != null) progress("backup", 0, 0, "", 0, 0);
                backupDir = Path.Combine(work, "backup");
                Directory.CreateDirectory(backupDir);
                touched = new List<string>();
                foreach (string rel in stageRels) AddUnique(touched, rel);
                foreach (string id in plan.DeleteIds)
                {
                    WanxiangExtraEntry entry = FindEntry(manifest, id);
                    string rel = entry == null ? null : TargetRelative(targetId, entry);
                    if (rel != null) AddUnique(touched, rel);
                }
                foreach (string rel in touched)
                {
                    string file = Path.Combine(target, rel.Replace('/', Path.DirectorySeparatorChar));
                    BackupFile(file, backupDir, rel);
                }
                if (File.Exists(statePath)) oldState = File.ReadAllBytes(statePath);

                // ── 5) 最终替换：先删除旧词库文件，再复制新文件（按用户确认的顺序）──
                if (progress != null) progress("apply", 0, 0, "", 0, 0);
                filesApplied = true;
                foreach (string rel in touched)
                {
                    string file = Path.Combine(target, rel.Replace('/', Path.DirectorySeparatorChar));
                    if (File.Exists(file)) File.Delete(file);
                }
                foreach (string rel in stageRels)
                {
                    string source = Path.Combine(stage, rel.Replace('/', Path.DirectorySeparatorChar));
                    string file = Path.Combine(target, rel.Replace('/', Path.DirectorySeparatorChar));
                    Directory.CreateDirectory(Path.GetDirectoryName(file));
                    File.Copy(source, file, true);
                    outcome.FilesWritten++;
                }

                // ── 6) 文件替换完成后更新状态：记录本次采用每个词库的清单源 SHA（Pro 派生文件只认源哈希）──
                // 状态最后写：若进程在文件替换与状态保存之间中断，旧状态会让下次启动重新生成并写入，不会把旧文件误判为最新。
                foreach (string id in plan.WriteIds)
                {
                    WanxiangExtraEntry entry = FindEntry(manifest, id);
                    if (entry != null) next.Sources[id] = entry.Sha256;
                }
                foreach (string id in plan.DeleteIds) next.Sources.Remove(id);
                string saveError = SaveState(root, next);
                if (saveError != null)
                {
                    outcome.Error = "保存词库状态失败：" + saveError;
                    string p0 = RollbackCommit(target, backupDir, touched, statePath, oldState, serviceStopped, startServer, deploy);
                    outcome.Restored = true;
                    if (p0.Length > 0) outcome.Error += "\r\n" + p0.Trim();
                    return outcome;
                }
                stateSaved = true;

                // ── 7) 部署；失败时完整回滚并重新部署旧状态 ──
                if (deploy != null)
                {
                    if (progress != null) progress("deploy", 0, 0, "", 0, 0);
                    ToolResult result = null;
                    string deployError = null;
                    try { result = deploy(); } catch (Exception ex) { deployError = ex.Message; }
                    if (deployError != null || result == null || !result.Ok)
                    {
                        outcome.Error = "部署失败，已恢复旧词库文件：" +
                            (deployError ?? (result == null ? "未知错误" : result.ToMessage()));
                        string problems = RollbackCommit(target, backupDir, touched, statePath, oldState,
                            serviceStopped, startServer, deploy);
                        outcome.Restored = true;
                        if (problems.Length > 0) outcome.Error += "\r\n" + problems.Trim();
                        return outcome;
                    }
                    outcome.Deployed = true;
                }

                // ── 8) 成功：启动服务并清理备份（finally 中删除工作目录）──
                if (serviceStopped && startServer != null)
                {
                    if (progress != null) progress("start", 0, 0, "", 0, 0);
                    try { startServer(); } catch (Exception ex) { outcome.Warning = (outcome.Warning ?? "") + " 启动输入法服务失败：" + ex.Message; }
                    serviceStopped = false;
                }
                foreach (string id in plan.WriteIds)
                {
                    WanxiangExtraEntry entry = FindEntry(manifest, id);
                    if (entry == null) continue;
                    if (entry.IsBuiltin) outcome.BuiltinUpdated++;
                    else if (entry.IsBamboo) outcome.BambooUpdated++;
                    else outcome.ExtrasUpdated++;
                }
                foreach (string id in plan.DeleteIds)
                {
                    if (IsBambooId(id)) outcome.BambooUpdated++; else outcome.ExtrasUpdated++;
                }
                CleanupLegacyFiles(root, targetId, target);
                outcome.Changed = true;
                outcome.Ok = true;
                DataStore.Log("wanxiang dicts updated target=" + targetId + " files=" + outcome.FilesWritten +
                    " builtin=" + outcome.BuiltinUpdated + " extras=" + outcome.ExtrasUpdated + " bamboo=" + outcome.BambooUpdated);
                if (progress != null) progress("done", 0, 0, "", 0, 0);
                return outcome;
            }
            catch (Exception ex)
            {
                outcome.Error = ex.Message;
                if (stateSaved || filesApplied)
                {
                    try
                    {
                        string problems = RollbackCommit(target, backupDir, touched ?? new List<string>(), statePath, oldState,
                            serviceStopped, startServer, deploy);
                        outcome.Restored = true;
                        if (problems.Length > 0) outcome.Error += "\r\n" + problems.Trim();
                    }
                    catch { }
                }
                return outcome;
            }
            finally
            {
                if (work != null) TryDeleteDir(work);
            }
        }

        /// <summary>从保存的选择或已生成 Pro 字库中确定辅助码，用于启用扩展词库的精确注入。</summary>
        public static string ResolveAuxCode(string root, string targetId, string targetDir, string seedOverride)
        {
            WanxiangExtrasState state = LoadState(root, targetId);
            if (targetId == WanxiangCatalog.BaseId) return "";
            if (targetId != WanxiangCatalog.ProId) return "";
            try
            {
                using (WanxiangSeed seed = WanxiangSeed.Open(seedOverride))
                {
                    if (!string.IsNullOrEmpty(state.AuxCode))
                    {
                        WanxiangAuxOption known = WanxiangAuxLibrary.Find(seed, state.AuxCode);
                        if (known != null) return known.Code;
                    }
                    // 顶层词典只有 import_tables；带辅助码的正文实际渲染在单字词典中。
                    string zi = Path.Combine(targetDir, "dicts", "zi.pro.dict.yaml");
                    if (!File.Exists(zi)) return "";
                    string text = NormalizeNewlines(CopyText(zi));
                    bool body = false;
                    List<KeyValuePair<string, string>> columns = new List<KeyValuePair<string, string>>();
                    string sep = seed.Index.InjectSeparator;
                    foreach (string line in text.Split('\n'))
                    {
                        if (!body) { if (line.IndexOf("...", StringComparison.Ordinal) >= 0) body = true; continue; }
                        if (line.Length == 0 || line.StartsWith("#", StringComparison.Ordinal)) continue;
                        string[] cols = line.Split('\t');
                        if (cols.Length < 2 || cols[0].Length != 1 || cols[1].IndexOf(' ') >= 0) continue;
                        int at = cols[1].LastIndexOf(sep, StringComparison.Ordinal);
                        if (at <= 0 || at + sep.Length >= cols[1].Length) continue;
                        columns.Add(new KeyValuePair<string, string>(cols[0], cols[1].Substring(at + sep.Length)));
                        if (columns.Count >= 4096) break;
                    }
                    if (columns.Count == 0) return "";
                    string bestCode = "";
                    int bestMatched = 0;
                    foreach (WanxiangAuxOption aux in WanxiangAuxLibrary.LoadAll(seed))
                    {
                        Dictionary<string, string> map;
                        try { map = WanxiangLocalRenderer.LoadAuxMap(seed, aux.Code); } catch { continue; }
                        bool matched = true;
                        int matchedRows = 0;
                        foreach (KeyValuePair<string, string> col in columns)
                        {
                            string expected;
                            if (!map.TryGetValue(col.Key, out expected)) continue;
                            matchedRows++;
                            if (!string.Equals(col.Value, expected, StringComparison.Ordinal)) { matched = false; break; }
                        }
                        if (matched && matchedRows > bestMatched)
                        {
                            bestCode = aux.Code;
                            bestMatched = matchedRows;
                        }
                    }
                    return bestCode;
                }
            }
            catch { }
            return "";
        }
    }

    /// <summary>词库在某个方案目标下的只读状态，用于设置页显示“已是最新/可更新”。</summary>
    public sealed class WanxiangDictItemStatus
    {
        public WanxiangExtraEntry Entry;
        public bool Applicable;
        public bool Enabled;
        public bool Current;
        public bool Cached;
    }
}
