#nullable enable
using Microsoft.Graphics.Canvas.Text;
using System;

namespace AnimatedWin2dControls
{
    /// <summary>
    /// 英文/非中文 + 中文双字体组合工具。
    /// XAML 使用 "LatinFont, ChineseFont" 逗号字体栈；DirectWrite 的 CanvasTextFormat
    /// 只接受单一字体名，本类拆分主字体并在 CanvasTextLayout 上按中文字符区间应用 SetFontFamily。
    /// </summary>
    public static class CompositeFontHelper
    {
        public static string Combine(string? latinFont, string? chineseFont)
        {
            string primary = string.IsNullOrWhiteSpace(latinFont) ? "Segoe UI" : latinFont.Trim();
            string secondary = string.IsNullOrWhiteSpace(chineseFont) ? string.Empty : chineseFont.Trim();
            if (secondary.Length == 0 || string.Equals(primary, secondary, StringComparison.OrdinalIgnoreCase))
                return primary;
            return $"{primary}, {secondary}";
        }

        public static (string Primary, string? Chinese) Split(string? compositeFont)
        {
            if (string.IsNullOrWhiteSpace(compositeFont))
                return ("Segoe UI", null);
            int comma = compositeFont.IndexOf(',');
            if (comma < 0)
                return (compositeFont.Trim(), null);
            string primary = compositeFont[..comma].Trim();
            string chinese = compositeFont[(comma + 1)..].Trim();
            if (primary.Length == 0)
                return (chinese.Length > 0 ? chinese : "Segoe UI", null);
            if (chinese.Length == 0 || string.Equals(primary, chinese, StringComparison.OrdinalIgnoreCase))
                return (primary, null);
            return (primary, chinese);
        }

        public static void ApplyChineseFontRuns(CanvasTextLayout? layout, string? text, string? chineseFont)
        {
            if (layout is null || string.IsNullOrEmpty(text) || string.IsNullOrWhiteSpace(chineseFont))
                return;

            int i = 0;
            int len = text.Length;
            while (i < len)
            {
                if (!IsChineseAt(text, i, out int step))
                {
                    i += step;
                    continue;
                }
                int runStart = i;
                i += step;
                while (i < len && IsChineseAt(text, i, out int nextStep))
                {
                    i += nextStep;
                }
                layout.SetFontFamily(runStart, i - runStart, chineseFont);
            }
        }

        public static bool IsChineseChar(char ch)
        {
            // 中文/日文汉字（CJK 统一表意文字与扩展 A/兼容区）、CJK 符号标点、
            // 日文平/片假名（与日文汉字统一字体风格，所选中文字体缺假名时 DirectWrite 会自动回退系统日文字体），
            // 以及中文全角标点。
            return (ch >= '\u4E00' && ch <= '\u9FFF')
                || (ch >= '\u3400' && ch <= '\u4DBF')
                || (ch >= '\uF900' && ch <= '\uFAFF')
                || (ch >= '\u3000' && ch <= '\u30FF')
                || (ch >= '\u31F0' && ch <= '\u31FF')
                || (ch >= '\uFF01' && ch <= '\uFF0F')
                || (ch >= '\uFF1A' && ch <= '\uFF20')
                || (ch >= '\uFF3B' && ch <= '\uFF40')
                || (ch >= '\uFF5B' && ch <= '\uFF60');
        }

        public static bool IsChineseAt(string text, int index, out int utf16Length)
        {
            char ch = text[index];
            if (char.IsHighSurrogate(ch) && index + 1 < text.Length && char.IsLowSurrogate(text[index + 1]))
            {
                utf16Length = 2;
                int cp = char.ConvertToUtf32(ch, text[index + 1]);
                return (cp >= 0x20000 && cp <= 0x2FA1F) || (cp >= 0x30000 && cp <= 0x323AF);
            }
            utf16Length = 1;
            return IsChineseChar(ch);
        }
    }
}
