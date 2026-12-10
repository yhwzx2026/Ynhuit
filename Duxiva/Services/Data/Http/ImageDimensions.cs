using System;

namespace Duxiva.Services.Data.Http;

/// <summary>只读图片文件头拿宽高（PNG IHDR / JPEG SOF / GIF / WebP VP8/VP8L/VP8X），不解码整图；发图片消息填 media 的宽高用。</summary>
public static class ImageDimensions
{
    public static bool TryRead(byte[] bytes, out long width, out long height)
    {
        width = 0;
        height = 0;
        if (bytes.Length < 12) return false;
        // PNG：8 字节签名 + IHDR（宽高在第 16/20 字节，大端）
        if (bytes[0] == 0x89 && bytes[1] == 0x50 && bytes[2] == 0x4E && bytes[3] == 0x47)
        {
            if (bytes.Length < 24) return false;
            width = ReadBE32(bytes, 16);
            height = ReadBE32(bytes, 20);
            return width > 0 && height > 0;
        }
        // GIF：宽高在第 6/8 字节，小端
        if (bytes[0] == 0x47 && bytes[1] == 0x49 && bytes[2] == 0x46)
        {
            if (bytes.Length < 10) return false;
            width = bytes[6] | (bytes[7] << 8);
            height = bytes[8] | (bytes[9] << 8);
            return width > 0 && height > 0;
        }
        // WebP：RIFF....WEBP
        if (bytes[0] == 0x52 && bytes[1] == 0x49 && bytes[2] == 0x46 && bytes[3] == 0x46 &&
            bytes[8] == 0x57 && bytes[9] == 0x45 && bytes[10] == 0x42 && bytes[11] == 0x50)
        {
            if (bytes.Length < 30) return false;
            // VP8X：宽高在第 24/27 字节（3 字节小端，+1）
            if (bytes[12] == 0x56 && bytes[13] == 0x50 && bytes[14] == 0x38 && bytes[15] == 0x58)
            {
                width = (bytes[24] | (bytes[25] << 8) | (bytes[26] << 16)) + 1;
                height = (bytes[27] | (bytes[28] << 8) | (bytes[29] << 16)) + 1;
                return width > 0 && height > 0;
            }
            // VP8L：0x2F 签名后 4 字节里各 14 位宽高（+1）
            if (bytes[12] == 0x56 && bytes[13] == 0x50 && bytes[14] == 0x38 && bytes[15] == 0x4C)
            {
                if (bytes.Length < 25) return false;
                var v = bytes[21] | (bytes[22] << 8) | (bytes[23] << 16) | (bytes[24] << 24);
                width = (v & 0x3FFF) + 1;
                height = ((v >> 14) & 0x3FFF) + 1;
                return width > 0 && height > 0;
            }
            // VP8 有损：帧头后宽高在第 26/28 字节（小端 14 位）
            if (bytes[12] == 0x56 && bytes[13] == 0x50 && bytes[14] == 0x38 && bytes[15] == 0x20)
            {
                width = (bytes[26] | (bytes[27] << 8)) & 0x3FFF;
                height = (bytes[28] | (bytes[29] << 8)) & 0x3FFF;
                return width > 0 && height > 0;
            }
            return false;
        }
        // JPEG：扫 SOF0/SOF1/SOF2 段（0xFF 0xC0/0xC1/0xC2），宽高在段内第 5/7 字节（大端）
        if (bytes[0] == 0xFF && bytes[1] == 0xD8)
        {
            var i = 2;
            while (i + 9 < bytes.Length)
            {
                if (bytes[i] != 0xFF) { i++; continue; }
                var marker = bytes[i + 1];
                if (marker is 0xC0 or 0xC1 or 0xC2)
                {
                    height = ReadBE16(bytes, i + 5);
                    width = ReadBE16(bytes, i + 7);
                    return width > 0 && height > 0;
                }
                if (marker == 0x01 || (marker >= 0xD0 && marker <= 0xD9)) { i += 2; continue; }
                var len = ReadBE16(bytes, i + 2);
                if (len < 2) return false;
                i += 2 + (int)len;
            }
        }
        return false;
    }

    private static long ReadBE32(byte[] b, int off) =>
        ((long)b[off] << 24) | ((long)b[off + 1] << 16) | ((long)b[off + 2] << 8) | b[off + 3];

    private static long ReadBE16(byte[] b, int off) => ((long)b[off] << 8) | b[off + 1];
}
