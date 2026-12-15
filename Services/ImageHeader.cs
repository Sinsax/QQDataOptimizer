using System.Buffers.Binary;
using System.IO;

namespace QQDataOptimizer.Services;

/// <summary>
/// 只读取图片文件头的像素尺寸，用于比较不同 Thumb 档位的清晰度（不解码像素、不修改文件）。
/// 支持 QQ Thumb 常见的 PNG / JPEG / GIF / BMP / WebP；无法识别或文件损坏时返回 false，由调用方回退到配置顺序。
/// </summary>
internal static class ImageHeader
{
    public static bool TryReadDimensions(string path, out int width, out int height)
    {
        width = 0;
        height = 0;
        try
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete, 4096, FileOptions.SequentialScan);

            var scratch = new byte[30];
            var n = 0;
            while (n < scratch.Length)
            {
                var read = fs.Read(scratch, n, scratch.Length - n);
                if (read <= 0)
                    break;
                n += read;
            }
            Span<byte> head = scratch;

            // PNG（注意：真实数据中存在扩展名是 .jpg、内容实际是 PNG 的缩略图，因此按文件头判断）
            if (n >= 24 && head[0] == 0x89 && head[1] == 0x50 && head[2] == 0x4E && head[3] == 0x47
                && head[4] == 0x0D && head[5] == 0x0A && head[6] == 0x1A && head[7] == 0x0A
                && head[12] == (byte)'I' && head[13] == (byte)'H' && head[14] == (byte)'D' && head[15] == (byte)'R')
            {
                width = BinaryPrimitives.ReadInt32BigEndian(head.Slice(16, 4));
                height = BinaryPrimitives.ReadInt32BigEndian(head.Slice(20, 4));
                return width > 0 && height > 0;
            }

            if (n >= 10 && head[0] == (byte)'G' && head[1] == (byte)'I' && head[2] == (byte)'F'
                && head[3] == (byte)'8' && (head[4] == (byte)'7' || head[4] == (byte)'9') && head[5] == (byte)'a')
            {
                width = BinaryPrimitives.ReadUInt16LittleEndian(head.Slice(6, 2));
                height = BinaryPrimitives.ReadUInt16LittleEndian(head.Slice(8, 2));
                return width > 0 && height > 0;
            }

            if (n >= 26 && head[0] == (byte)'B' && head[1] == (byte)'M')
            {
                var dibSize = BinaryPrimitives.ReadInt32LittleEndian(head.Slice(14, 4));
                if (dibSize == 12)
                {
                    width = BinaryPrimitives.ReadUInt16LittleEndian(head.Slice(18, 2));
                    height = BinaryPrimitives.ReadUInt16LittleEndian(head.Slice(20, 2));
                }
                else if (dibSize >= 40)
                {
                    width = BinaryPrimitives.ReadInt32LittleEndian(head.Slice(18, 4));
                    var signedHeight = BinaryPrimitives.ReadInt32LittleEndian(head.Slice(22, 4));
                    var absHeight = Math.Abs((long)signedHeight);
                    height = absHeight <= int.MaxValue ? (int)absHeight : 0;
                }
                return width > 0 && height > 0;
            }

            if (n >= 30 && head[0] == (byte)'R' && head[1] == (byte)'I' && head[2] == (byte)'F' && head[3] == (byte)'F'
                && head[8] == (byte)'W' && head[9] == (byte)'E' && head[10] == (byte)'B' && head[11] == (byte)'P')
            {
                if (head[12] == (byte)'V' && head[13] == (byte)'P' && head[14] == (byte)'8' && head[15] == (byte)' ')
                {
                    if (head[23] == 0x9D && head[24] == 0x01 && head[25] == 0x2A)
                    {
                        width = (BinaryPrimitives.ReadUInt16LittleEndian(head.Slice(26, 2)) & 0x3FFF);
                        height = (BinaryPrimitives.ReadUInt16LittleEndian(head.Slice(28, 2)) & 0x3FFF);
                        return width > 0 && height > 0;
                    }
                }
                else if (head[12] == (byte)'V' && head[13] == (byte)'P' && head[14] == (byte)'8' && head[15] == (byte)'L'
                         && head[20] == 0x2F)
                {
                    var bits = BinaryPrimitives.ReadUInt32LittleEndian(head.Slice(21, 4));
                    width = (int)(bits & 0x3FFF) + 1;
                    height = (int)((bits >> 14) & 0x3FFF) + 1;
                    return width > 0 && height > 0;
                }
                else if (head[12] == (byte)'V' && head[13] == (byte)'P' && head[14] == (byte)'8' && head[15] == (byte)'X')
                {
                    width = (head[24] | head[25] << 8 | head[26] << 16) + 1;
                    height = (head[27] | head[28] << 8 | head[29] << 16) + 1;
                    return width > 0 && height > 0;
                }
            }

            if (n >= 2 && head[0] == 0xFF && head[1] == 0xD8)
                return TryReadJpeg(fs, out width, out height);

            return false;
        }
        catch
        {
            width = 0;
            height = 0;
            return false;
        }
    }

    private static bool TryReadJpeg(FileStream fs, out int width, out int height)
    {
        width = 0;
        height = 0;
        fs.Position = 2;
        while (true)
        {
            var b = fs.ReadByte();
            if (b < 0)
                return false;
            if (b != 0xFF)
                continue;

            var marker = fs.ReadByte();
            while (marker == 0xFF)
                marker = fs.ReadByte();
            if (marker < 0)
                return false;

            // 无长度字段的标记：RSTn、SOI、TEM、填充字节。
            if (marker == 0x00 || marker == 0x01 || marker == 0xD8 || (marker >= 0xD0 && marker <= 0xD7))
                continue;
            // 到图像数据或结束仍未找到 SOF，放弃。
            if (marker == 0xD9 || marker == 0xDA)
                return false;

            var lenHi = fs.ReadByte();
            var lenLo = fs.ReadByte();
            if (lenHi < 0 || lenLo < 0)
                return false;
            var len = (lenHi << 8) | lenLo;
            if (len < 2)
                return false;

            if (IsStartOfFrame(marker))
            {
                if (len < 7)
                    return false;
                fs.ReadByte(); // precision
                var h1 = fs.ReadByte();
                var h2 = fs.ReadByte();
                var w1 = fs.ReadByte();
                var w2 = fs.ReadByte();
                if (h2 < 0 || w2 < 0)
                    return false;
                height = (h1 << 8) | h2;
                width = (w1 << 8) | w2;
                return width > 0 && height > 0;
            }

            if (fs.Seek(len - 2, SeekOrigin.Current) < 0)
                return false;
        }
    }

    private static bool IsStartOfFrame(int marker)
        => (marker >= 0xC0 && marker <= 0xC3)
           || (marker >= 0xC5 && marker <= 0xC7)
           || (marker >= 0xC9 && marker <= 0xCB)
           || (marker >= 0xCD && marker <= 0xCF);
}
