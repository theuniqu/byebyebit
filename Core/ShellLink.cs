using System.Text;

namespace ByeByeBit.Core;

/// <summary>
/// Чтение цели ярлыка .lnk (формат MS-SHLLINK) без COM — совместимо с NativeAOT — и ссылок .url.
/// </summary>
public static class ShellLink
{
    private const uint HasLinkTargetIdList = 0x1;
    private const uint HasLinkInfo = 0x2;
    private const uint HasName = 0x4;
    private const uint HasRelativePath = 0x8;
    private const uint HasWorkingDir = 0x10;
    private const uint HasArguments = 0x20;
    private const uint IsUnicode = 0x80;

    /// <summary>Возвращает (цель, аргументы). Для .url цель — адрес из строки URL=.</summary>
    public static (string Target, string Arguments) Read(string path)
    {
        try
        {
            if (path.EndsWith(".url", StringComparison.OrdinalIgnoreCase))
            {
                foreach (var line in File.ReadLines(path))
                    if (line.StartsWith("URL=", StringComparison.OrdinalIgnoreCase))
                        return (line[4..].Trim(), "");
                return ("", "");
            }
            return ReadLnk(File.ReadAllBytes(path));
        }
        catch
        {
            return ("", "");
        }
    }

    private static (string, string) ReadLnk(byte[] data)
    {
        if (data.Length < 0x4C || BitConverter.ToUInt32(data, 0) != 0x4C) return ("", "");
        uint flags = BitConverter.ToUInt32(data, 0x14);
        int pos = 0x4C;

        if ((flags & HasLinkTargetIdList) != 0)
            pos += 2 + BitConverter.ToUInt16(data, pos);

        string target = "";
        if ((flags & HasLinkInfo) != 0)
        {
            int infoStart = pos;
            int infoSize = BitConverter.ToInt32(data, infoStart);
            int headerSize = BitConverter.ToInt32(data, infoStart + 4);
            uint infoFlags = BitConverter.ToUInt32(data, infoStart + 8);
            if ((infoFlags & 0x1) != 0) // VolumeIDAndLocalBasePath
            {
                if (headerSize >= 0x24)
                {
                    int uniOffset = BitConverter.ToInt32(data, infoStart + 0x1C);
                    target = ReadUnicodeZ(data, infoStart + uniOffset);
                }
                if (target.Length == 0)
                {
                    int baseOffset = BitConverter.ToInt32(data, infoStart + 0x10);
                    target = ReadAnsiZ(data, infoStart + baseOffset);
                    int suffixOffset = BitConverter.ToInt32(data, infoStart + 0x18);
                    target += ReadAnsiZ(data, infoStart + suffixOffset);
                }
            }
            pos = infoStart + infoSize;
        }

        bool unicode = (flags & IsUnicode) != 0;
        string ReadStringData()
        {
            int count = BitConverter.ToUInt16(data, pos);
            pos += 2;
            int bytes = unicode ? count * 2 : count;
            var s = unicode ? Encoding.Unicode.GetString(data, pos, bytes) : Encoding.Default.GetString(data, pos, bytes);
            pos += bytes;
            return s;
        }

        string relative = "", workDir = "", args = "";
        if ((flags & HasName) != 0) ReadStringData();
        if ((flags & HasRelativePath) != 0) relative = ReadStringData();
        if ((flags & HasWorkingDir) != 0) workDir = ReadStringData();
        if ((flags & HasArguments) != 0) args = ReadStringData();

        if (target.Length == 0 && relative.Length > 0 && workDir.Length > 0)
        {
            try { target = Path.GetFullPath(Path.Combine(Environment.ExpandEnvironmentVariables(workDir), relative)); }
            catch { }
        }
        return (Environment.ExpandEnvironmentVariables(target), args);
    }

    private static string ReadAnsiZ(byte[] data, int offset)
    {
        if (offset <= 0 || offset >= data.Length) return "";
        int end = offset;
        while (end < data.Length && data[end] != 0) end++;
        return Encoding.Default.GetString(data, offset, end - offset);
    }

    private static string ReadUnicodeZ(byte[] data, int offset)
    {
        if (offset <= 0 || offset >= data.Length) return "";
        int end = offset;
        while (end + 1 < data.Length && (data[end] != 0 || data[end + 1] != 0)) end += 2;
        return Encoding.Unicode.GetString(data, offset, end - offset);
    }
}
