// Changes one true/false value in a project's project.json (shared and often hand-edited) and keeps
// everything else: the literal is swapped in place when the value is already written, so comments and
// layout stay; otherwise the file is re-serialised with the value added (comments are then lost).

using System.Text.Json;
using System.Text.Json.Nodes;

namespace Therion.Workspace;

public static class ProjectSettingsJson
{
    /// <summary>
    /// The bytes of <paramref name="existing"/> (null: no file yet) with <c>section.key</c> set to
    /// <paramref name="value"/>. Names match in any case, as the reader matches them.
    /// </summary>
    /// <exception cref="JsonException">The existing file is not a JSON object.</exception>
    public static byte[] SetBool(byte[]? existing, string section, string key, bool value) =>
        (existing is null ? null : ReplaceBool(existing, section, key, value)) ?? Rewrite(existing, section, key, value);

    /// <summary>The file with the literal of <c>section.key</c> swapped in place; null when no such true/false value is written.</summary>
    public static byte[]? ReplaceBool(byte[] utf8, string section, string key, bool value)
    {
        var reader = new Utf8JsonReader(utf8, new JsonReaderOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
        bool inSection = false;
        while (reader.Read())
        {
            if (reader.TokenType != JsonTokenType.PropertyName) continue;
            var name = reader.GetString();
            if (reader.CurrentDepth == 1)
            {
                if (!reader.Read()) return null;
                inSection = string.Equals(name, section, StringComparison.OrdinalIgnoreCase) && reader.TokenType == JsonTokenType.StartObject;
                if (!inSection) reader.Skip();
            }
            else if (inSection && reader.CurrentDepth == 2 && string.Equals(name, key, StringComparison.OrdinalIgnoreCase))
            {
                if (!reader.Read() || reader.TokenType is not (JsonTokenType.True or JsonTokenType.False)) return null;
                int start = (int)reader.TokenStartIndex, length = reader.ValueSpan.Length;
                var literal = value ? "true"u8 : "false"u8;
                return [.. utf8.AsSpan(0, start), .. literal, .. utf8.AsSpan(start + length)];
            }
        }
        return null;
    }

    private static byte[] Rewrite(byte[]? existing, string section, string key, bool value)
    {
        var root = existing is null ? new JsonObject { ["version"] = 1 }
            : JsonNode.Parse(existing, documentOptions: new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true }) as JsonObject
              ?? throw new JsonException("not an object");
        var sectionKey = root.Select(p => p.Key).FirstOrDefault(k => string.Equals(k, section, StringComparison.OrdinalIgnoreCase)) ?? section;
        if (root[sectionKey] is not JsonObject obj)
        {
            obj = new JsonObject();
            root[sectionKey] = obj;
        }
        var valueKey = obj.Select(p => p.Key).FirstOrDefault(k => string.Equals(k, key, StringComparison.OrdinalIgnoreCase)) ?? key;
        obj[valueKey] = value;
        return System.Text.Encoding.UTF8.GetBytes(root.ToJsonString(ProjectLocalConfig.JsonOptions));
    }
}
