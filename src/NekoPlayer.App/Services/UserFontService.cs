using Microsoft.Extensions.Logging;
using Microsoft.Win32;
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using WinUIMusicPlayer.Helper;

namespace WinUIMusicPlayer.Services;

/// <summary>
/// 外置用户字体管理：扫描并识别 文档\NekoPlayer\Fonts\ 下的 .ttf / .otf / .ttc 字体文件，
/// 通过 Windows 10/11 当前用户级字体机制（无需管理员权限）注册到 DirectWrite / WinUI，
/// 使应用界面、常规歌词与桌面/任务栏歌词均可直接使用导入字体。
/// </summary>
internal static class UserFontService
{
    private static readonly string[] SupportedExtensions = [".ttf", ".otf", ".ttc"];
    private const string UserFontsRegSubKey = @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Fonts";
    private const uint WM_FONTCHANGE = 0x001D;
    private const uint SMTO_ABORTIFHUNG = 0x0002;
    private static readonly IntPtr HWND_BROADCAST = new(0xFFFF);

    internal sealed record FontFileMetadata(
        string RegistryTitle,
        IReadOnlyList<string> FamilyNames,
        bool IsOpenTypeCff);

    internal sealed record SyncResult(
        int ScannedFiles,
        int RegisteredCount,
        IReadOnlyList<string> RecognizedFamilies);

    internal sealed record ImportResult(
        int ImportedFiles,
        int SkippedFiles,
        IReadOnlyList<string> ImportedFamilies);

    public static bool IsSupportedFontFile(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return false;
        string ext = Path.GetExtension(path);
        foreach (string supported in SupportedExtensions)
        {
            if (string.Equals(ext, supported, StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    /// <summary>扫描 文档\NekoPlayer\Fonts\ 并将有效字体注册到当前 Windows 用户字体会话。</summary>
    public static SyncResult SyncUserFonts(ILogger? logger = null)
    {
        string userFontsDir = AppPaths.UserFonts;
        if (!Directory.Exists(userFontsDir))
            return new SyncResult(0, 0, []);

        string localWinFontsDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Microsoft", "Windows", "Fonts");

        var recognized = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        int scanned = 0;
        int registered = 0;
        bool anyFontChanged = false;

        try
        {
            Directory.CreateDirectory(localWinFontsDir);
            using RegistryKey? regKey = Registry.CurrentUser.CreateSubKey(UserFontsRegSubKey, writable: true);

            foreach (string filePath in Directory.EnumerateFiles(userFontsDir))
            {
                if (!IsSupportedFontFile(filePath)) continue;
                scanned++;

                FontFileMetadata? meta = TryReadFontMetadata(filePath);
                if (meta is null)
                {
                    logger?.LogWarning("跳过无法识别的外置字体文件: {Path}", filePath);
                    continue;
                }

                foreach (string fam in meta.FamilyNames)
                    recognized.Add(fam);

                string fileName = Path.GetFileName(filePath);
                string targetPath = Path.Combine(localWinFontsDir, fileName);
                bool copiedOrNew = false;

                try
                {
                    var srcInfo = new FileInfo(filePath);
                    bool needsCopy = !File.Exists(targetPath) || new FileInfo(targetPath).Length != srcInfo.Length;
                    if (needsCopy)
                    {
                        File.Copy(filePath, targetPath, overwrite: true);
                        copiedOrNew = true;
                    }
                }
                catch (IOException)
                {
                    // 文件已处于系统字体映射占用中，直接沿用已有目标文件。
                }
                catch (UnauthorizedAccessException)
                {
                    // 目标已加载且只读时跳过覆盖。
                }

                string regSuffix = meta.IsOpenTypeCff ? " (OpenType)" : " (TrueType)";
                string regValueName = meta.RegistryTitle.EndsWith(")", StringComparison.Ordinal)
                    ? meta.RegistryTitle
                    : meta.RegistryTitle + regSuffix;

                bool regUpdated = false;
                if (regKey is not null)
                {
                    string? existing = regKey.GetValue(regValueName) as string;
                    if (!string.Equals(existing, targetPath, StringComparison.OrdinalIgnoreCase))
                    {
                        regKey.SetValue(regValueName, targetPath, RegistryValueKind.String);
                        regUpdated = true;
                    }
                }

                int added = AddFontResourceW(targetPath);
                if (added > 0 || copiedOrNew || regUpdated)
                {
                    registered++;
                    anyFontChanged = true;
                }
            }

            if (anyFontChanged)
            {
                SendMessageTimeoutW(HWND_BROADCAST, WM_FONTCHANGE, IntPtr.Zero, IntPtr.Zero,
                    SMTO_ABORTIFHUNG, 500, out _);
            }
        }
        catch (Exception ex)
        {
            logger?.LogWarning(ex, "同步外置字体目录失败");
        }

        return new SyncResult(scanned, registered, recognized.OrderBy(s => s, StringComparer.CurrentCultureIgnoreCase).ToList());
    }

    /// <summary>校验并导入用户选择的字体文件到 文档\NekoPlayer\Fonts\，随后立即完成用户级注册。</summary>
    public static ImportResult ImportFontFiles(IReadOnlyList<string> sourcePaths, ILogger? logger = null)
    {
        if (sourcePaths is null || sourcePaths.Count == 0)
            return new ImportResult(0, 0, []);

        string userFontsDir = AppPaths.UserFonts;
        Directory.CreateDirectory(userFontsDir);

        int imported = 0;
        int skipped = 0;
        var importedFamilies = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (string src in sourcePaths)
        {
            if (string.IsNullOrWhiteSpace(src) || !File.Exists(src) || !IsSupportedFontFile(src))
            {
                skipped++;
                continue;
            }

            FontFileMetadata? meta = TryReadFontMetadata(src);
            if (meta is null)
            {
                skipped++;
                continue;
            }

            string fileName = Path.GetFileName(src);
            string dest = Path.Combine(userFontsDir, fileName);
            try
            {
                if (!string.Equals(Path.GetFullPath(src), Path.GetFullPath(dest), StringComparison.OrdinalIgnoreCase))
                {
                    File.Copy(src, dest, overwrite: true);
                }
                imported++;
                foreach (string fam in meta.FamilyNames)
                    importedFamilies.Add(fam);
            }
            catch (Exception ex)
            {
                logger?.LogWarning(ex, "导入字体文件失败: {Path}", src);
                skipped++;
            }
        }

        if (imported > 0)
        {
            SyncUserFonts(logger);
        }

        return new ImportResult(imported, skipped, importedFamilies.OrderBy(s => s, StringComparer.CurrentCultureIgnoreCase).ToList());
    }

    /// <summary>解析 TrueType / OpenType / TTC 二进制 name 表，校验文件合法性并提取家族名。</summary>
    public static FontFileMetadata? TryReadFontMetadata(string filePath)
    {
        try
        {
            using var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            if (fs.Length < 12) return null;

            Span<byte> header = stackalloc byte[12];
            fs.ReadExactly(header);
            uint tag = BinaryPrimitives.ReadUInt32BigEndian(header[..4]);

            var fontOffsets = new List<long>();
            if (tag == 0x74746366u) // 'ttcf'
            {
                uint numFonts = BinaryPrimitives.ReadUInt32BigEndian(header[8..12]);
                if (numFonts == 0 || numFonts > 64) return null;
                byte[] offsetBuf = new byte[numFonts * 4];
                fs.ReadExactly(offsetBuf);
                for (int i = 0; i < numFonts; i++)
                {
                    fontOffsets.Add(BinaryPrimitives.ReadUInt32BigEndian(offsetBuf.AsSpan(i * 4, 4)));
                }
            }
            else if (IsSingleFontTag(tag))
            {
                fontOffsets.Add(0);
            }
            else
            {
                return null;
            }

            var families = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            string? preferredFullName = null;
            bool isCff = false;

            foreach (long offset in fontOffsets)
            {
                if (offset < 0 || offset + 12 > fs.Length) continue;
                fs.Position = offset;
                Span<byte> sfnt = stackalloc byte[12];
                fs.ReadExactly(sfnt);
                uint sfntTag = BinaryPrimitives.ReadUInt32BigEndian(sfnt[..4]);
                if (!IsSingleFontTag(sfntTag)) continue;
                if (sfntTag == 0x4F54544Fu) isCff = true; // 'OTTO'

                ushort numTables = BinaryPrimitives.ReadUInt16BigEndian(sfnt[4..6]);
                if (numTables == 0 || numTables > 256) continue;

                long nameTableOffset = -1;
                uint nameTableLength = 0;
                Span<byte> rec = stackalloc byte[16];
                for (int t = 0; t < numTables; t++)
                {
                    if (fs.Position + 16 > fs.Length) break;
                    fs.ReadExactly(rec);
                    uint tableTag = BinaryPrimitives.ReadUInt32BigEndian(rec[..4]);
                    if (tableTag == 0x6E616D65u) // 'name'
                    {
                        nameTableOffset = BinaryPrimitives.ReadUInt32BigEndian(rec[8..12]);
                        nameTableLength = BinaryPrimitives.ReadUInt32BigEndian(rec[12..16]);
                        break;
                    }
                }

                if (nameTableOffset < 0 || nameTableLength < 6 || nameTableOffset + nameTableLength > fs.Length)
                    continue;

                ReadNameTable(fs, nameTableOffset, (int)Math.Min(nameTableLength, 1024 * 1024), families, ref preferredFullName);
            }

            if (families.Count == 0)
            {
                string fallbackName = Path.GetFileNameWithoutExtension(filePath);
                if (string.IsNullOrWhiteSpace(fallbackName)) return null;
                families.Add(fallbackName);
            }

            string title = !string.IsNullOrWhiteSpace(preferredFullName)
                ? preferredFullName!
                : families.First();

            return new FontFileMetadata(title, families.ToList(), isCff);
        }
        catch
        {
            return null;
        }
    }

    private static bool IsSingleFontTag(uint tag)
        => tag is 0x00010000u or 0x4F54544Fu or 0x74727565u;

    private static void ReadNameTable(
        FileStream fs,
        long tableOffset,
        int tableLength,
        HashSet<string> families,
        ref string? preferredFullName)
    {
        byte[] data = new byte[tableLength];
        fs.Position = tableOffset;
        fs.ReadExactly(data);

        ushort count = BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(2, 2));
        ushort stringOffset = BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(4, 2));
        if (6 + count * 12 > data.Length || stringOffset >= data.Length) return;

        string? enFull = null;
        string? anyFull = null;
        string? enFamily = null;

        for (int i = 0; i < count; i++)
        {
            int pos = 6 + i * 12;
            ushort platformId = BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(pos, 2));
            ushort languageId = BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(pos + 4, 2));
            ushort nameId = BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(pos + 6, 2));
            ushort len = BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(pos + 8, 2));
            ushort strOff = BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(pos + 10, 2));

            if (nameId is not (1 or 4 or 16)) continue;
            int absStart = stringOffset + strOff;
            if (len == 0 || absStart < 0 || absStart + len > data.Length) continue;

            string? decoded = DecodeNameString(platformId, data.AsSpan(absStart, len));
            if (string.IsNullOrWhiteSpace(decoded)) continue;
            decoded = decoded.Trim();

            if (nameId is 1 or 16)
            {
                families.Add(decoded);
                if (platformId == 3 && languageId == 0x0409)
                    enFamily ??= decoded;
            }
            else if (nameId == 4)
            {
                anyFull ??= decoded;
                if (platformId == 3 && languageId == 0x0409)
                    enFull ??= decoded;
            }
        }

        preferredFullName ??= enFull ?? enFamily ?? anyFull;
    }

    private static string? DecodeNameString(ushort platformId, ReadOnlySpan<byte> bytes)
    {
        try
        {
            if (platformId is 0 or 3)
                return Encoding.BigEndianUnicode.GetString(bytes);
            if (platformId == 1)
                return Encoding.ASCII.GetString(bytes);
            return null;
        }
        catch
        {
            return null;
        }
    }

    [DllImport("gdi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern int AddFontResourceW(string lpFileName);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr SendMessageTimeoutW(
        IntPtr hWnd, uint Msg, IntPtr wParam, IntPtr lParam,
        uint fuFlags, uint uTimeout, out IntPtr lpdwResult);
}
