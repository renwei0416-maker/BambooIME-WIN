using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Win32;

namespace BambooIME
{
    /// <summary>本地文曲星词包（BWX1）的检查结果。头部布局与 C++ BambooWenquxing.cpp 的只读校验一致。</summary>
    public sealed class WenquxingPackInfo
    {
        public string Id = "";
        public string Title = "";
        public bool Exists;
        public bool Valid;
        public bool Builtin;
        public long Size;
        public uint Keys;
        public string Error = "";
    }

    /// <summary>
    /// 文曲星词包的本地存储：内置词包随安装包放在安装目录的 data\wenquxing（或环境变量
    /// BAMBOOIME_WENQUXING_BUILTIN 指定的目录），用户导入的 .bwx 放在数据根目录的 wenquxing。
    /// 服务端优先读用户目录，其次读内置目录，因此导入和删除后无需重启。
    /// </summary>
    public static class WenquxingPacks
    {
        public const string FolderName = "wenquxing";
        public const string Extension = ".bwx";
        public const string GeneratedPrefix = "u_";
        public const int MaxIdLength = 48;

        /// <summary>内置词包 id 及缺省标题（按 id 排序，与资源目录里的 10 个 .bwx 一一对应）。</summary>
        public static readonly string[][] Builtin =
        {
            new[] { "chuci", "楚辞" },
            new[] { "duilian", "对联对子" },
            new[] { "maozedong", "毛泽东诗词" },
            new[] { "mingju", "名句全集8767" },
            new[] { "mingshi1000", "明诗1000首" },
            new[] { "qingshi1000", "清朝诗1000首" },
            new[] { "songci1000", "宋词1000首" },
            new[] { "suyu", "俗语" },
            new[] { "tangshi1000", "唐诗1000首" },
            new[] { "zengguangxianwen", "增广贤文" }
        };

        /// <summary>用户导入词包的目录：数据根\wenquxing。</summary>
        public static string FolderPath
        {
            get { return Path.Combine(VoicePaths.Root, FolderName); }
        }

        /// <summary>内置词包目录，解析顺序与 C++ WenquxingBuiltinDirectory 相同。</summary>
        public static string BuiltinFolderPath
        {
            get
            {
                try
                {
                    string env = (Environment.GetEnvironmentVariable("BAMBOOIME_WENQUXING_BUILTIN") ?? "").Trim();
                    if (env.Length > 0) return Path.GetFullPath(env);
                }
                catch
                {
                }
                try
                {
                    using (RegistryKey root = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64))
                    using (RegistryKey key = root.OpenSubKey(@"Software\BambooIME"))
                    {
                        if (key != null)
                        {
                            string dir = (key.GetValue("InstallDir") as string ?? "").Trim();
                            if (dir.Length > 0) return Path.Combine(dir, "data", "wenquxing");
                        }
                    }
                }
                catch
                {
                }
                try
                {
                    string baseDir = AppDomain.CurrentDomain.BaseDirectory;
                    if (!string.IsNullOrEmpty(baseDir)) return Path.Combine(baseDir, "data", "wenquxing");
                }
                catch
                {
                }
                return "";
            }
        }

        public static bool IsBuiltinId(string id)
        {
            return Array.IndexOf(BuiltinIds(), id ?? "") >= 0;
        }

        public static string[] BuiltinIds()
        {
            string[] ids = new string[Builtin.Length];
            for (int i = 0; i < Builtin.Length; i++) ids[i] = Builtin[i][0];
            return ids;
        }

        public static string BuiltinTitle(string id)
        {
            for (int i = 0; i < Builtin.Length; i++)
                if (Builtin[i][0] == (id ?? "")) return Builtin[i][1];
            return id ?? "";
        }

        public static bool IsValidId(string id)
        {
            if (string.IsNullOrEmpty(id) || id.Length > MaxIdLength) return false;
            foreach (char c in id)
            {
                if (!((c >= 'a' && c <= 'z') || (c >= '0' && c <= '9') || c == '_' || c == '-'))
                    return false;
            }
            return true;
        }

        public static string BuiltinFilePath(string id)
        {
            string dir = BuiltinFolderPath;
            if (string.IsNullOrEmpty(dir)) return "";
            return Path.Combine(dir, id + Extension);
        }

        public static string UserFilePath(string id)
        {
            return Path.Combine(FolderPath, id + Extension);
        }

        /// <summary>检查文件头：BWX1、版本 1、哈希表容量为 2 的幂，各段偏移与长度都落在文件内。</summary>
        public static WenquxingPackInfo Inspect(string path, string id, bool builtin)
        {
            WenquxingPackInfo info = new WenquxingPackInfo
            {
                Id = id ?? "",
                Builtin = builtin,
                Title = builtin ? BuiltinTitle(id) : (id ?? "")
            };
            try
            {
                if (string.IsNullOrEmpty(path) || !File.Exists(path)) { info.Error = "文件不存在"; return info; }
                using (FileStream fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                {
                    info.Exists = true;
                    info.Size = fs.Length;
                    if (fs.Length < 48) { info.Error = "文件过小，不是完整的文曲星词包"; return info; }
                    byte[] h = new byte[48];
                    int got = 0;
                    while (got < h.Length)
                    {
                        int n = fs.Read(h, got, h.Length - got);
                        if (n <= 0) break;
                        got += n;
                    }
                    if (got < 48 || h[0] != (byte)'B' || h[1] != (byte)'W' || h[2] != (byte)'X' || h[3] != (byte)'1')
                    { info.Error = "不是 BWX1 文曲星词包"; return info; }
                    if (BitConverter.ToUInt16(h, 4) != 1) { info.Error = "不支持的词包格式版本"; return info; }
                    uint titleLen = BitConverter.ToUInt16(h, 6);
                    uint keyCount = BitConverter.ToUInt32(h, 8);
                    uint recCount = BitConverter.ToUInt32(h, 12);
                    uint contentCount = BitConverter.ToUInt32(h, 16);
                    uint arenaSize = BitConverter.ToUInt32(h, 20);
                    uint hashCap = BitConverter.ToUInt32(h, 24);
                    uint offHash = BitConverter.ToUInt32(h, 28);
                    uint offKeys = BitConverter.ToUInt32(h, 32);
                    uint offRecs = BitConverter.ToUInt32(h, 36);
                    uint offContents = BitConverter.ToUInt32(h, 40);
                    uint offArena = BitConverter.ToUInt32(h, 44);
                    if (keyCount == 0 || hashCap == 0 || (hashCap & (hashCap - 1)) != 0)
                    { info.Error = "词包索引无效"; return info; }
                    ulong size = (ulong)fs.Length;
                    ulong hashEnd = (ulong)offHash + (ulong)hashCap * 4;
                    ulong keysEnd = (ulong)offKeys + (ulong)keyCount * 12;
                    ulong recsEnd = (ulong)offRecs + (ulong)recCount * 4;
                    ulong contentsEnd = (ulong)offContents + (ulong)contentCount * 8;
                    ulong arenaEnd = (ulong)offArena + arenaSize;
                    if (hashEnd > size || keysEnd > size || recsEnd > size || contentsEnd > size ||
                        arenaEnd > size || titleLen > arenaSize)
                    { info.Error = "词包索引超出文件范围"; return info; }
                    info.Keys = keyCount;
                    info.Valid = true;
                    if (titleLen > 0)
                    {
                        byte[] title = new byte[titleLen];
                        fs.Seek(offArena, SeekOrigin.Begin);
                        int tgot = 0;
                        while (tgot < title.Length)
                        {
                            int n = fs.Read(title, tgot, title.Length - tgot);
                            if (n <= 0) break;
                            tgot += n;
                        }
                        if (tgot == title.Length)
                        {
                            string t = Encoding.UTF8.GetString(title).Trim();
                            if (t.Length > 0) info.Title = t;
                        }
                    }
                    if (info.Title.Length == 0) info.Title = builtin ? BuiltinTitle(id) : (id ?? "");
                    return info;
                }
            }
            catch (Exception ex)
            {
                info.Error = ex.Message;
                info.Valid = false;
                return info;
            }
        }

        /// <summary>检查内置词包目录里的 10 个 .bwx；缺失或损坏的会带 Valid=false 返回。</summary>
        public static List<WenquxingPackInfo> InspectBuiltin()
        {
            List<WenquxingPackInfo> list = new List<WenquxingPackInfo>();
            for (int i = 0; i < Builtin.Length; i++)
            {
                string id = Builtin[i][0];
                list.Add(Inspect(BuiltinFilePath(id), id, true));
            }
            return list;
        }

        /// <summary>列出数据根目录里由用户导入且通过 BWX1 校验的词包，按 id 排序。</summary>
        public static List<WenquxingPackInfo> InspectUser()
        {
            List<WenquxingPackInfo> list = new List<WenquxingPackInfo>();
            try
            {
                string dir = FolderPath;
                if (!Directory.Exists(dir)) return list;
                List<string> names = new List<string>(Directory.GetFiles(dir, "*" + Extension));
                names.Sort(StringComparer.OrdinalIgnoreCase);
                foreach (string file in names)
                {
                    string id = Path.GetFileNameWithoutExtension(file).ToLowerInvariant();
                    if (!IsValidId(id)) continue;
                    WenquxingPackInfo info = Inspect(file, id, false);
                    if (info.Valid) list.Add(info);
                }
            }
            catch
            {
            }
            return list;
        }

        /// <summary>把用户选择的 .bwx 复制到数据根目录 wenquxing；先校验 BWX1，再经临时文件替换。</summary>
        public static WenquxingPackInfo ImportFile(string sourcePath)
        {
            string path = sourcePath ?? "";
            string id = Path.GetFileNameWithoutExtension(path).Trim().ToLowerInvariant();
            if (!IsValidId(id)) throw new InvalidOperationException("文件名只能包含小写英文字母、数字、下划线或短横线，且不超过 48 个字符。");
            if (IsBuiltinId(id)) throw new InvalidOperationException("内置词包 " + id + " 不能由导入覆盖；请把文件改成其它名字（例如加 _custom）后再导入。");
            WenquxingPackInfo info = Inspect(path, id, false);
            if (!info.Valid) throw new InvalidOperationException(info.Error.Length > 0 ? info.Error : "不是有效的 BWX1 文曲星词包。");
            string dir = FolderPath;
            Directory.CreateDirectory(dir);
            string target = Path.Combine(dir, id + Extension);
            string tmp = target + ".tmp";
            File.Copy(path, tmp, true);
            try
            {
                if (File.Exists(target)) File.Replace(tmp, target, null, true);
                else File.Move(tmp, target);
            }
            catch
            {
                try { if (File.Exists(tmp)) File.Delete(tmp); } catch { }
                throw;
            }
            return info;
        }

        /// <summary>删除数据根目录里用户导入的词包；只接受合法 id，内置目录不受影响。</summary>
        public static void DeleteUser(string id)
        {
            if (!IsValidId(id ?? "")) throw new InvalidOperationException("词包标识无效。");
            string path = UserFilePath(id);
            if (File.Exists(path)) File.Delete(path);
        }

        /// <summary>
        /// 由 .txt 文件名（去扩展名后的标题）生成用户词包标识：u_ 加 SHA-256 十六进制前缀（8 位起）。
        /// 目标标识已被其它标题的词包占用时逐步加长前缀，最长 46 位十六进制（总长 48）。
        /// </summary>
        public static string GeneratedIdForTitle(string title)
        {
            string stem = (title ?? "").Trim();
            if (stem.Length == 0) throw new InvalidOperationException("词包名称为空。");
            byte[] hash;
            using (SHA256 sha = SHA256.Create())
            {
                hash = sha.ComputeHash(Encoding.UTF8.GetBytes(stem.ToLowerInvariant()));
            }
            int[] hexLengths = new int[] { 8, 12, 16, 24, 32, 40, 46 };
            for (int i = 0; i < hexLengths.Length; i++)
            {
                int hexLen = hexLengths[i];
                StringBuilder sb = new StringBuilder(GeneratedPrefix, GeneratedPrefix.Length + hexLen);
                for (int b = 0; sb.Length < GeneratedPrefix.Length + hexLen; b++) sb.Append(hash[b].ToString("x2"));
                string id = sb.ToString();
                if (!IsValidId(id)) continue;
                string target = UserFilePath(id);
                if (!File.Exists(target)) return id;
                WenquxingPackInfo existing = Inspect(target, id, false);
                if (existing.Valid && string.Equals(existing.Title, stem, StringComparison.OrdinalIgnoreCase)) return id;
            }
            throw new InvalidOperationException("找不到可用的词包标识，请重命名文本文件后再试。");
        }

        /// <summary>
        /// 把 .txt 编译为 BWX1 词包并写入数据根目录 wenquxing：标题取文件名（去扩展名），标识由标题哈希得到。
        /// 先写同目录临时文件并通过 BWX1 校验，再原子替换目标文件；失败时删除临时文件，已有词包不变。
        /// </summary>
        public static WenquxingPackInfo GenerateFromTxt(string sourcePath)
        {
            string path = sourcePath ?? "";
            if (!File.Exists(path)) throw new InvalidOperationException("找不到所选的文本文件。");
            string title = Path.GetFileNameWithoutExtension(path).Trim();
            if (title.Length == 0) throw new InvalidOperationException("无法从文件名得到词包名称：去掉扩展名后文件名为空，请重命名文件后再试。");
            WenquxingBuildResult built;
            try
            {
                built = WenquxingPackBuilder.BuildFile(path, title);
            }
            catch (OutOfMemoryException)
            {
                throw new InvalidOperationException("文本过大，生成词包时内存不足；请拆分文本后再试。");
            }
            string id = GeneratedIdForTitle(title);
            string dir = FolderPath;
            Directory.CreateDirectory(dir);
            string target = Path.Combine(dir, id + Extension);
            string tmp = target + ".tmp";
            try
            {
                File.WriteAllBytes(tmp, built.Bytes);
                WenquxingPackInfo info = Inspect(tmp, id, false);
                if (!info.Valid)
                    throw new InvalidOperationException("生成的词包未通过 BWX1 校验：" + (info.Error.Length > 0 ? info.Error : "格式无效") + "；已有词包未改动。");
                if (File.Exists(target)) File.Replace(tmp, target, null, true);
                else File.Move(tmp, target);
                WenquxingPackInfo written = Inspect(target, id, false);
                if (!written.Valid)
                    throw new InvalidOperationException("词包写入后校验失败：" + (written.Error.Length > 0 ? written.Error : "格式无效"));
                return written;
            }
            catch (InvalidOperationException)
            {
                try { if (File.Exists(tmp)) File.Delete(tmp); } catch { }
                throw;
            }
            catch (Exception ex)
            {
                try { if (File.Exists(tmp)) File.Delete(tmp); } catch { }
                throw new InvalidOperationException("写入词包文件失败（目标可能被占用或没有写入权限）：" + ex.Message, ex);
            }
        }
    }
}
