using System.Net;
using System.Text;
using System.Text.RegularExpressions;

namespace OricalPhotos.Infrastructure.Metadata;

internal sealed record XmpPacket(int Rating, int Flag, string? Caption, IReadOnlyList<string> Tags);

/// <summary>
/// Sidecar « fichier.ext.xmp », à côté de la photo, sans modifier l'original.
/// </summary>
internal static partial class XmpSidecar
{
    public static string PathFor(string photoPath) => photoPath + ".xmp";

    public static XmpPacket? TryRead(string photoPath)
    {
        var path = PathFor(photoPath);
        if (!File.Exists(path))
        {
            var legacy = Path.ChangeExtension(photoPath, ".xmp");
            if (legacy is null || legacy.Equals(path, StringComparison.OrdinalIgnoreCase) || !File.Exists(legacy))
                return null;
            path = legacy;
        }

        try
        {
            var text = File.ReadAllText(path);
            if (!text.Contains("xmpmeta", StringComparison.OrdinalIgnoreCase) && !text.Contains("x:xmpmeta", StringComparison.OrdinalIgnoreCase))
                return null;

            var rating = ReadInt(RatingRegex(), text);
            var flag = ReadInt(PickRegex(), text);
            return new XmpPacket(
                Math.Clamp(rating ?? 0, 0, 5),
                Math.Clamp(flag ?? 0, -1, 1),
                ReadCaption(text),
                ReadTags(text));
        }
        catch (IOException)
        {
            return null;
        }
        catch (UnauthorizedAccessException)
        {
            return null;
        }
    }

    public static void Write(string photoPath, int rating, int flag, string? caption, IReadOnlyList<string> tags)
    {
        var path = PathFor(photoPath);
        var directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(directory))
            Directory.CreateDirectory(directory);

        var distinct = tags
            .Where(static tag => !string.IsNullOrWhiteSpace(tag))
            .Select(static tag => tag.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Take(40)
            .ToList();

        var body = new StringBuilder();
        body.AppendLine("""<?xml version="1.0" encoding="UTF-8"?>""");
        body.AppendLine("""<x:xmpmeta xmlns:x="adobe:ns:meta/" x:xmptk="Orical Photos">""");
        body.AppendLine("""  <rdf:RDF xmlns:rdf="http://www.w3.org/1999/02/22-rdf-syntax-ns#">""");
        body.Append("    <rdf:Description rdf:about=\"\" xmlns:xmp=\"http://ns.adobe.com/xap/1.0/\" xmlns:dc=\"http://purl.org/dc/elements/1.1/\" xmlns:lr=\"http://ns.adobe.com/lightroom/1.0/\" ");
        body.Append("xmp:Rating=\"").Append(Math.Clamp(rating, 0, 5)).Append("\" ");
        body.Append("lr:pick=\"").Append(Math.Clamp(flag, -1, 1)).AppendLine("\">");
        if (!string.IsNullOrWhiteSpace(caption))
        {
            body.AppendLine("      <dc:description><rdf:Alt><rdf:li xml:lang=\"x-default\">")
                .Append(WebUtility.HtmlEncode(caption.Trim()))
                .AppendLine("</rdf:li></rdf:Alt></dc:description>");
        }

        if (distinct.Count > 0)
        {
            body.AppendLine("      <dc:subject><rdf:Bag>");
            foreach (var tag in distinct)
                body.Append("        <rdf:li>").Append(WebUtility.HtmlEncode(tag)).AppendLine("</rdf:li>");
            body.AppendLine("      </rdf:Bag></dc:subject>");
        }

        body.AppendLine("    </rdf:Description>");
        body.AppendLine("  </rdf:RDF>");
        body.AppendLine("</x:xmpmeta>");
        File.WriteAllText(path, body.ToString(), new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
    }

    public static void MoveWithPhoto(string oldPhoto, string newPhoto)
    {
        var source = PathFor(oldPhoto);
        var target = PathFor(newPhoto);
        if (!File.Exists(source))
            return;
        var directory = Path.GetDirectoryName(target);
        if (!string.IsNullOrEmpty(directory))
            Directory.CreateDirectory(directory);
        if (File.Exists(target))
            File.Delete(target);
        File.Move(source, target);
    }

    public static void CopyWithPhoto(string sourcePhoto, string targetPhoto)
    {
        var source = PathFor(sourcePhoto);
        if (!File.Exists(source))
            return;
        var target = PathFor(targetPhoto);
        var directory = Path.GetDirectoryName(target);
        if (!string.IsNullOrEmpty(directory))
            Directory.CreateDirectory(directory);
        File.Copy(source, target, overwrite: true);
    }

    public static void DeleteWithPhoto(string photoPath)
    {
        var path = PathFor(photoPath);
        if (File.Exists(path))
            File.Delete(path);
    }

    private static int? ReadInt(Regex regex, string text)
    {
        var match = regex.Match(text);
        return match.Success && int.TryParse(match.Groups[1].Value, out var value) ? value : null;
    }

    private static string? ReadCaption(string text)
    {
        var block = Block(text, "description");
        if (block is null)
            return null;
        var match = LiRegex().Match(block);
        if (!match.Success)
            return null;
        var value = WebUtility.HtmlDecode(match.Groups[1].Value).Trim();
        return value.Length == 0 ? null : value;
    }

    private static IReadOnlyList<string> ReadTags(string text)
    {
        var block = Block(text, "subject");
        if (block is null)
            return [];
        return LiRegex().Matches(block)
            .Select(match => WebUtility.HtmlDecode(match.Groups[1].Value).Trim())
            .Where(static tag => tag.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Take(40)
            .ToList();
    }

    private static string? Block(string text, string local)
    {
        var start = text.IndexOf(local, StringComparison.OrdinalIgnoreCase);
        if (start < 0)
            return null;
        var end = text.IndexOf(local, start + local.Length, StringComparison.OrdinalIgnoreCase);
        return end < 0 ? text[start..] : text[start..end];
    }

    [GeneratedRegex("""(?:xmp:Rating|Rating)\s*=\s*["'](-?\d+)["']""", RegexOptions.IgnoreCase)]
    private static partial Regex RatingRegex();

    [GeneratedRegex("""(?:lr:pick|pick)\s*=\s*["'](-?\d+)["']""", RegexOptions.IgnoreCase)]
    private static partial Regex PickRegex();

    [GeneratedRegex("""<[^>]*li[^>]*>(.*?)</[^>]*li>""", RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex LiRegex();
}
