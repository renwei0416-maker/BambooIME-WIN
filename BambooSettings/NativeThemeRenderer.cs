using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Text;

namespace BambooIME
{
    /// <summary>
    /// 把一组主题样式交给 WeaselUI.dll 的真实画面管线（D2D/DirectWrite/WeaselPanel）
    /// 渲染为一张带透明度的候选窗位图。设置中心只负责摆放这张位图，不模拟候选窗。
    /// </summary>
    internal static class NativeThemeRenderer
    {
        private const string PreviewScheme = "preset_color_schemes/__bamboo_preview__";

        [DllImport("BambooPreview.dll", CallingConvention = CallingConvention.Cdecl)]
        private static extern int BambooPreviewRender(byte[] spec, int count, out IntPtr pixels, out int width, out int height);

        [DllImport("BambooPreview.dll", CallingConvention = CallingConvention.Cdecl)]
        private static extern void BambooPreviewFree(IntPtr pixels);

        private static readonly object Gate = new object();
        private static readonly Dictionary<string, Bitmap> Cache = new Dictionary<string, Bitmap>();
        private static readonly List<string> CacheOrder = new List<string>();
        private static string _lastError = "";

        public static string LastError { get { lock (Gate) return _lastError; } }

        /// <summary>返回共享缓存位图；调用方只读，不要 Dispose。</summary>
        public static Bitmap Get(ThemeView view, int candidates)
        {
            string spec = BuildSpec(view);
            if (spec.Length == 0) { lock (Gate) _lastError = "当前配色没有可渲染的原生字段"; return null; }
            int count = Math.Max(1, Math.Min(6, candidates));
            string key = count.ToString() + "\n" + spec;
            lock (Gate)
            {
                Bitmap hit;
                if (Cache.TryGetValue(key, out hit)) return hit;
                IntPtr pixels = IntPtr.Zero;
                int width = 0, height = 0;
                try
                {
                    byte[] bytes = Encoding.UTF8.GetBytes(spec);
                    int rc = BambooPreviewRender(bytes, count, out pixels, out width, out height);
                    if (rc != 0 || pixels == IntPtr.Zero || width <= 0 || height <= 0)
                    {
                        _lastError = "原生预览渲染失败（代码 " + rc + "）";
                        return null;
                    }
                    // Weasel's D2D surface already contains premultiplied BGRA.
                    // Labelling it as straight ARGB darkens translucent shadows and anti-aliased text.
                    Bitmap bmp = new Bitmap(width, height, PixelFormat.Format32bppPArgb);
                    BitmapData data = bmp.LockBits(new Rectangle(0, 0, width, height), ImageLockMode.WriteOnly, PixelFormat.Format32bppPArgb);
                    try
                    {
                        int stride = width * 4;
                        byte[] row = new byte[stride];
                        for (int y = 0; y < height; y++)
                        {
                            Marshal.Copy(new IntPtr(pixels.ToInt64() + (long)y * stride), row, 0, stride);
                            Marshal.Copy(row, 0, new IntPtr(data.Scan0.ToInt64() + (long)y * data.Stride), stride);
                        }
                    }
                    finally { bmp.UnlockBits(data); }
                    Cache[key] = bmp;
                    CacheOrder.Add(key);
                    while (CacheOrder.Count > 32)
                    {
                        Bitmap old;
                        if (Cache.TryGetValue(CacheOrder[0], out old)) old.Dispose();
                        Cache.Remove(CacheOrder[0]);
                        CacheOrder.RemoveAt(0);
                    }
                    _lastError = "";
                    return bmp;
                }
                catch (DllNotFoundException) { _lastError = "未找到原生预览组件 BambooPreview.dll"; return null; }
                catch (BadImageFormatException) { _lastError = "原生预览组件位数不匹配"; return null; }
                catch (Exception ex) { _lastError = "原生预览不可用：" + ex.Message; return null; }
                finally { if (pixels != IntPtr.Zero) BambooPreviewFree(pixels); }
            }
        }

        internal static string BuildSpec(ThemeView view)
        {
            if (view == null || view.Scheme == null || view.Scheme.Node == null) return "";
            TYNode root = view.Root;
            TYNode style = root != null && root.IsMap ? root.Get("style") : null;
            if (style == null) style = view.Style;
            StringBuilder sb = new StringBuilder();
            Flatten(sb, "style", style);
            Flatten(sb, PreviewScheme, view.Scheme.Node);
            return sb.ToString();
        }

        private static void Flatten(StringBuilder sb, string prefix, TYNode node)
        {
            if (node == null) return;
            if (node.IsScalar)
            {
                string value = (node.Value ?? "").Replace("\r", "").Replace("\n", " ");
                sb.Append(prefix).Append('=').Append(value).Append('\n');
                return;
            }
            if (node.IsList)
            {
                if (node.Seq == null) return;
                for (int i = 0; i < node.Seq.Count; i++)
                    Flatten(sb, prefix + "/" + i.ToString(), node.Seq[i]);
                return;
            }
            if (!node.IsMap || node.Items == null) return;
            foreach (KeyValuePair<string, TYNode> kv in node.Items)
            {
                if (string.IsNullOrEmpty(kv.Key) || kv.Key.IndexOf('/') >= 0 || kv.Key.IndexOf('=') >= 0) continue;
                Flatten(sb, prefix + "/" + kv.Key, kv.Value);
            }
        }
    }
}
