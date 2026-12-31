using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace BambooIME
{
    /// <summary>
    /// 用户导入的万象辅助码。导入文件沿用快照 bamboo/codes/*.yaml 的
    /// bamboo-aux-codes/2 格式；副本保存在数据根的 .bamboo/aux-codes，
    /// 与具体 Base/Pro 方案目录分离，重新生成方案或升级不会覆盖。
    /// </summary>
    public static class WanxiangAuxLibrary
    {
        public const string Format = "bamboo-aux-codes/2";
        private const int MaxFileBytes = 16 * 1024 * 1024;

        public static string StorageDirectory
        {
            get { return Path.Combine(DataStore.InternalDir, "aux-codes"); }
        }

        /// <summary>快照内置辅助码按原顺序在前，自定义辅助码按名称附在后面。</summary>
        public static List<WanxiangAuxOption> LoadAll(WanxiangSeed seed)
        {
            List<WanxiangAuxOption> result = new List<WanxiangAuxOption>();
            foreach (WanxiangAuxOption builtIn in seed.Index.Auxiliary) result.Add(builtIn);
            result.AddRange(LoadCustom(seed));
            return result;
        }

        /// <summary>按完整辅助码标识查找；自定义标识不能覆盖或顶替内置辅助码。</summary>
        public static WanxiangAuxOption Find(WanxiangSeed seed, string code)
        {
            if (string.IsNullOrEmpty(code))
                throw new WanxiangLocalException("万象 Pro 必须选择一种辅助码版本。");
            foreach (WanxiangAuxOption builtIn in seed.Index.Auxiliary)
                if (string.Equals(builtIn.Code, code, StringComparison.Ordinal)) return builtIn;
            foreach (WanxiangAuxOption custom in LoadCustom(seed))
                if (string.Equals(custom.Code, code, StringComparison.OrdinalIgnoreCase)) return custom;
            throw new WanxiangLocalException("内置快照和自定义辅助码中没有该版本：" + code);
        }

        /// <summary>读取数据根下已导入的自定义辅助码。损坏或与内置冲突的文件会明确报错。</summary>
        public static List<WanxiangAuxOption> LoadCustom(WanxiangSeed seed)
        {
            List<WanxiangAuxOption> result = new List<WanxiangAuxOption>();
            string dir = StorageDirectory;
            if (!Directory.Exists(dir)) return result;
            string[] files = Directory.GetFiles(dir, "*.yaml", SearchOption.TopDirectoryOnly);
            Array.Sort(files, StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < files.Length; i++)
            {
                WanxiangAuxOption option = ReadAndValidate(files[i]);
                foreach (WanxiangAuxOption builtIn in seed.Index.Auxiliary)
                    if (string.Equals(builtIn.Code, option.Code, StringComparison.OrdinalIgnoreCase))
                        throw new WanxiangLocalException("已导入的辅助码标识与内置版本冲突：" + option.Code + "\r\n" + files[i]);
                foreach (WanxiangAuxOption previous in result)
                    if (string.Equals(previous.Code, option.Code, StringComparison.OrdinalIgnoreCase))
                        throw new WanxiangLocalException("已导入的辅助码标识重复：" + option.Code + "\r\n" + files[i]);
                result.Add(option);
            }
            return result;
        }

        /// <summary>校验并导入一份自定义辅助码。相同标识再次导入会原子替换旧副本。</summary>
        public static WanxiangAuxOption Import(string sourcePath, WanxiangSeed seed, out bool replaced)
        {
            replaced = false;
            if (string.IsNullOrEmpty(sourcePath)) throw new WanxiangLocalException("没有选择要导入的辅助码文件。");
            FileInfo info = new FileInfo(sourcePath);
            if (!info.Exists) throw new WanxiangLocalException("找不到要导入的辅助码文件：\r\n" + sourcePath);
            if (info.Length == 0) throw new WanxiangLocalException("辅助码文件为空：\r\n" + sourcePath);
            if (info.Length > MaxFileBytes)
                throw new WanxiangLocalException("辅助码文件超过 16 MB，无法导入：\r\n" + sourcePath);
            byte[] bytes;
            try { bytes = File.ReadAllBytes(sourcePath); }
            catch (Exception ex) { throw new WanxiangLocalException("无法读取辅助码文件：\r\n" + ex.Message); }

            WanxiangAuxOption option = ParseAndValidate(bytes, sourcePath);
            foreach (WanxiangAuxOption builtIn in seed.Index.Auxiliary)
                if (string.Equals(builtIn.Code, option.Code, StringComparison.OrdinalIgnoreCase))
                    throw new WanxiangLocalException("辅助码标识 " + option.Code +
                        " 已被内置版本占用。如果这是自定义辅助码，请修改 YAML 中的 aux 后重新导入。");

            string destination = StoragePath(option.Code);
            replaced = File.Exists(destination);
            string temp = destination + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                Directory.CreateDirectory(StorageDirectory);
                File.WriteAllBytes(temp, bytes);
                if (replaced) File.Replace(temp, destination, null, true);
                else File.Move(temp, destination);
            }
            catch (Exception ex)
            {
                try { if (File.Exists(temp)) File.Delete(temp); } catch { }
                throw new WanxiangLocalException("保存自定义辅助码失败：\r\n" + ex.Message);
            }
            option.Codes = destination;
            option.IsCustom = true;
            return option;
        }

        private static string StoragePath(string code)
        {
            // 文件名不直接采用用户提供的 aux 标识，避免保留字符、路径分隔符和大小写别名。
            byte[] input = Encoding.UTF8.GetBytes("bamboo-aux-codes/2\n" + code.ToUpperInvariant());
            using (SHA256 sha = SHA256.Create())
            {
                StringBuilder hex = new StringBuilder(64);
                foreach (byte b in sha.ComputeHash(input)) hex.Append(b.ToString("x2"));
                return Path.Combine(StorageDirectory, "aux-" + hex.ToString() + ".yaml");
            }
        }

        private static WanxiangAuxOption ReadAndValidate(string path)
        {
            byte[] bytes;
            try { bytes = File.ReadAllBytes(path); }
            catch (Exception ex) { throw new WanxiangLocalException("无法读取已导入的辅助码：\r\n" + ex.Message); }
            if (bytes.Length == 0 || bytes.Length > MaxFileBytes)
                throw new WanxiangLocalException("已导入的辅助码文件为空或超过 16 MB：\r\n" + path);
            return ParseAndValidate(bytes, path);
        }

        private static WanxiangAuxOption ParseAndValidate(byte[] bytes, string origin)
        {
            string text;
            try { text = new UTF8Encoding(false, true).GetString(bytes); }
            catch (DecoderFallbackException)
            {
                throw new WanxiangLocalException("辅助码文件不是有效的 UTF-8 编码：\r\n" + origin);
            }
            if (text.Length > 0 && text[0] == '\uFEFF') text = text.Substring(1);
            YamlNode root;
            try { root = YamlLite.Parse(text); }
            catch (Exception ex) { throw new WanxiangLocalException("无法解析辅助码 YAML：\r\n" + origin + "\r\n" + ex.Message); }
            if (root == null || root.Map == null)
                throw new WanxiangLocalException("辅助码 YAML 顶层应为字段映射：\r\n" + origin);

            string format = RequiredScalar(root, "format", origin);
            if (!string.Equals(format, Format, StringComparison.Ordinal))
                throw new WanxiangLocalException("辅助码文件格式不受支持，需要 format: " + Format + "：\r\n" + origin);

            string code = RequiredCleanScalar(root, "aux", origin, 64, false);
            string name = RequiredCleanScalar(root, "name", origin, 80, true);
            string column = RequiredCleanScalar(root, "source_column", origin, 80, true);
            if (code.IndexOf('/') >= 0 || code.IndexOf('\\') >= 0)
                throw new WanxiangLocalException("辅助码的 aux 标识不能包含路径分隔符：\r\n" + origin);

            YamlNode entries = root.Get("entries");
            if (entries == null || entries.Map == null || entries.Map.Count == 0)
                throw new WanxiangLocalException("辅助码文件没有有效的 entries 码表：\r\n" + origin);
            foreach (KeyValuePair<string, YamlNode> pair in entries.Map)
            {
                string character = pair.Key;
                if (string.IsNullOrEmpty(character) || HasControl(character) || character.IndexOf('\t') >= 0)
                    throw new WanxiangLocalException("辅助码码表包含不能写入候选注释的键：\r\n" + origin);
                if (pair.Value == null || pair.Value.List == null || pair.Value.List.Count == 0)
                    throw new WanxiangLocalException("辅助码码表项“" + character + "”应为非空读法列表：\r\n" + origin);
                foreach (YamlNode readingNode in pair.Value.List)
                {
                    string reading = readingNode == null ? null : readingNode.ScalarValue;
                    if (string.IsNullOrEmpty(reading) || HasControl(reading) || ContainsWhitespace(reading) ||
                        reading.IndexOf(',') >= 0 || reading.IndexOf(';') >= 0)
                        throw new WanxiangLocalException("辅助码码表项“" + character + "”包含空读法或保留分隔符：\r\n" + origin);
                }
            }

            WanxiangAuxOption option = new WanxiangAuxOption();
            option.Code = code;
            option.Name = name;
            option.Title = name + "（自定义）";
            option.SourceColumn = column;
            option.Codes = origin;
            option.Chaifen = "";
            option.IsCustom = true;
            return option;
        }

        private static string RequiredScalar(YamlNode root, string key, string origin)
        {
            YamlNode value = root.Get(key);
            string scalar = value == null ? null : value.ScalarValue;
            if (string.IsNullOrEmpty(scalar))
                throw new WanxiangLocalException("辅助码文件缺少字段 " + key + "：\r\n" + origin);
            return scalar;
        }

        private static string RequiredCleanScalar(YamlNode root, string key, string origin, int maxLength, bool allowSpaces)
        {
            string scalar = RequiredScalar(root, key, origin);
            if (scalar.Length > maxLength)
                throw new WanxiangLocalException("辅助码文件字段 " + key + " 超过 " + maxLength + " 个字符：\r\n" + origin);
            if (HasControl(scalar) || (!allowSpaces && ContainsWhitespace(scalar)))
                throw new WanxiangLocalException("辅助码文件字段 " + key + " 含有非法空白或控制字符：\r\n" + origin);
            return scalar;
        }

        private static bool ContainsWhitespace(string value)
        {
            for (int i = 0; i < value.Length; i++) if (char.IsWhiteSpace(value[i])) return true;
            return false;
        }

        private static bool HasControl(string value)
        {
            for (int i = 0; i < value.Length; i++) if (char.IsControl(value[i])) return true;
            return false;
        }
    }
}
