using System.IO.Compression;
using System.Text;

namespace Glyphix.Core.Services;

/// <summary>
/// OOXML 包（docx / xlsx）的公共写入：Zip 容器 + XML 文本转义。
/// 只为导出生成最小可用包，不引入 Office 组件或第三方文档库（设计文档 §15.2）。
/// </summary>
internal static class OoxmlPackage
{
    /// <summary>各部件统一的 XML 声明。</summary>
    public const string Declaration = "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>";

    /// <summary>包关系命名空间。</summary>
    public const string RelationshipNamespace = "http://schemas.openxmlformats.org/package/2006/relationships";

    /// <summary>按「包内路径 → 字节内容」创建 OOXML 包。</summary>
    public static byte[] Create(IEnumerable<(string Name, byte[] Content)> parts)
    {
        using var buffer = new MemoryStream();

        using (var archive = new ZipArchive(buffer, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var (name, content) in parts)
            {
                var entry = archive.CreateEntry(name, CompressionLevel.Optimal);
                using var stream = entry.Open();
                stream.Write(content);
            }
        }

        return buffer.ToArray();
    }

    /// <summary>XML 部件（UTF-8 无 BOM）。</summary>
    public static (string Name, byte[] Content) Text(string name, string content) =>
        (name, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false).GetBytes(content));

    /// <summary>二进制部件（图片等）。</summary>
    public static (string Name, byte[] Content) Binary(string name, byte[] content) => (name, content);

    /// <summary>
    /// 转义文本节点 / 属性值，并剔除 XML 1.0 不允许的控制字符：
    /// 识别结果里偶发 <c>\u0000</c>～<c>\u001F</c> 会让 Word / Excel 直接判定文件损坏。
    /// </summary>
    public static string Escape(string? value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return string.Empty;
        }

        var builder = new StringBuilder(value.Length + 16);
        foreach (var ch in value)
        {
            switch (ch)
            {
                case '&':
                    builder.Append("&amp;");
                    break;
                case '<':
                    builder.Append("&lt;");
                    break;
                case '>':
                    builder.Append("&gt;");
                    break;
                case '"':
                    builder.Append("&quot;");
                    break;
                case '\'':
                    builder.Append("&apos;");
                    break;
                default:
                    builder.Append(IsXmlChar(ch) ? ch : ' ');
                    break;
            }
        }

        return builder.ToString();
    }

    private static bool IsXmlChar(char ch) =>
        ch is '\t' or '\n' or '\r' || (ch >= '\u0020' && ch is not '\uFFFE' and not '\uFFFF');
}
