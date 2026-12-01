using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Media;
using System;
using System.Collections.Generic;
using WinUIMusicPlayer.Utils;

namespace WinUIMusicPlayer.Helper;

/// <summary>将 GitHub Release Markdown 更新日志渲染为原生 WinUI 排版块（无反射绑定，支持剪裁）。</summary>
internal static class MarkdownChangelogRenderer
{
    public static StackPanel Build(string? markdown)
    {
        var panel = new StackPanel { Spacing = 8 };
        if (string.IsNullOrWhiteSpace(markdown))
        {
            panel.Children.Add(new TextBlock
            {
                Text = ToolUtils.GetString("UpdateEmptyNotes"),
                TextWrapping = TextWrapping.Wrap,
                Opacity = 0.75,
            });
            return panel;
        }

        string[] lines = markdown.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
        var paragraphBuffer = new List<string>();

        void FlushParagraph()
        {
            if (paragraphBuffer.Count == 0) return;
            string joined = string.Join(" ", paragraphBuffer).Trim();
            paragraphBuffer.Clear();
            if (joined.Length == 0) return;

            var rtb = CreateRichTextBlock(joined, secondary: true);
            panel.Children.Add(rtb);
        }

        foreach (string rawLine in lines)
        {
            string line = rawLine.Trim();
            if (line.Length == 0)
            {
                FlushParagraph();
                continue;
            }

            if (TryParseHeading(line, out int level, out string headingText))
            {
                FlushParagraph();
                var header = new TextBlock
                {
                    Text = CleanInlineMarkers(headingText),
                    TextWrapping = TextWrapping.Wrap,
                    FontWeight = FontWeights.SemiBold,
                    FontSize = level switch { 1 => 17, 2 => 15, _ => 14 },
                    Margin = new Thickness(0, panel.Children.Count > 0 ? 6 : 0, 0, 2),
                    IsTextSelectionEnabled = true,
                };
                panel.Children.Add(header);
                continue;
            }

            if (TryParseListItem(line, out string marker, out string itemText))
            {
                FlushParagraph();
                var row = new Grid
                {
                    ColumnDefinitions =
                    {
                        new ColumnDefinition { Width = new GridLength(18) },
                        new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) },
                    },
                    Margin = new Thickness(2, 0, 0, 0),
                };
                var bullet = new TextBlock
                {
                    Text = marker,
                    Opacity = 0.85,
                    FontWeight = FontWeights.SemiBold,
                    VerticalAlignment = VerticalAlignment.Top,
                };
                var text = CreateRichTextBlock(itemText, secondary: false);
                Grid.SetColumn(bullet, 0);
                Grid.SetColumn(text, 1);
                row.Children.Add(bullet);
                row.Children.Add(text);
                panel.Children.Add(row);
                continue;
            }

            if (line.StartsWith("---", StringComparison.Ordinal) || line.StartsWith("***", StringComparison.Ordinal))
            {
                FlushParagraph();
                panel.Children.Add(new Border
                {
                    Height = 1,
                    Margin = new Thickness(0, 4, 0, 4),
                    Opacity = 0.18,
                    Background = new SolidColorBrush(Microsoft.UI.Colors.Gray),
                });
                continue;
            }

            paragraphBuffer.Add(line);
        }

        FlushParagraph();
        return panel;
    }

    private static bool TryParseHeading(string line, out int level, out string text)
    {
        level = 0;
        while (level < line.Length && level < 6 && line[level] == '#') level++;
        if (level > 0 && level < line.Length && line[level] == ' ')
        {
            text = line[(level + 1)..].Trim();
            return text.Length > 0;
        }
        level = 0;
        text = string.Empty;
        return false;
    }

    private static bool TryParseListItem(string line, out string marker, out string text)
    {
        if (line.Length > 2 && (line[0] is '-' or '*' or '•') && line[1] == ' ')
        {
            marker = "•";
            text = line[2..].Trim();
            return true;
        }

        int dotIdx = line.IndexOf(". ", StringComparison.Ordinal);
        if (dotIdx is >= 1 and <= 3)
        {
            bool allDigits = true;
            for (int i = 0; i < dotIdx; i++)
            {
                if (!char.IsAsciiDigit(line[i])) { allDigits = false; break; }
            }
            if (allDigits)
            {
                marker = line[..(dotIdx + 1)];
                text = line[(dotIdx + 2)..].Trim();
                return true;
            }
        }

        marker = string.Empty;
        text = string.Empty;
        return false;
    }

    private static string CleanInlineMarkers(string text)
        => text.Replace("**", string.Empty, StringComparison.Ordinal)
               .Replace("`", string.Empty, StringComparison.Ordinal);

    private static RichTextBlock CreateRichTextBlock(string text, bool secondary)
    {
        var rtb = new RichTextBlock
        {
            TextWrapping = TextWrapping.Wrap,
            IsTextSelectionEnabled = true,
            LineHeight = 20,
            Opacity = secondary ? 0.78 : 1.0,
        };
        var paragraph = new Paragraph();
        AddFormattedInlines(paragraph.Inlines, text);
        rtb.Blocks.Add(paragraph);
        return rtb;
    }

    private static void AddFormattedInlines(InlineCollection inlines, string text)
    {
        int i = 0;
        while (i < text.Length)
        {
            int nextBold = text.IndexOf("**", i, StringComparison.Ordinal);
            int nextCode = text.IndexOf('`', i);
            int next = MinPositive(nextBold, nextCode);
            if (next < 0)
            {
                inlines.Add(new Run { Text = text[i..] });
                break;
            }

            if (next > i)
                inlines.Add(new Run { Text = text[i..next] });

            if (next == nextBold)
            {
                int end = text.IndexOf("**", next + 2, StringComparison.Ordinal);
                if (end > next + 2)
                {
                    inlines.Add(new Run
                    {
                        Text = text[(next + 2)..end],
                        FontWeight = FontWeights.SemiBold,
                    });
                    i = end + 2;
                    continue;
                }
            }
            else if (next == nextCode)
            {
                int end = text.IndexOf('`', next + 1);
                if (end > next + 1)
                {
                    inlines.Add(new Run
                    {
                        Text = text[(next + 1)..end],
                        FontFamily = new FontFamily("Consolas"),
                    });
                    i = end + 1;
                    continue;
                }
            }

            inlines.Add(new Run { Text = text[next].ToString() });
            i = next + 1;
        }
    }

    private static int MinPositive(int a, int b)
    {
        if (a < 0) return b;
        if (b < 0) return a;
        return Math.Min(a, b);
    }
}
