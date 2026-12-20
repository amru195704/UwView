using System.Buffers;
using System.Text;
using System.Text.Json;
using System.Xml;

namespace UwView.Core;

/// <summary>1 行をどう見せたか。</summary>
public enum LineFormatKind { Text, Json, Xml }

/// <summary>
/// 選んだ 1 行を読みやすくする（v3.1.0）。JSON・XML なら字下げし、そうでない物・壊れた物は元の文のまま返す。
/// 値の書き方（数の桁・エスケープ・属性の並び）は変えない。変えるのは、値の外の空白と改行だけ。
/// </summary>
public static class LineFormatter
{
    /// <summary>読む長さの上限（バイト）。これより長い行は、先頭のここまでを元の文のまま見せる。</summary>
    public const int MaxBytes = 16 << 20;

    private const int MaxDepth = 1000;
    private const int MaxOutput = 64 << 20;      // 深い入れ子は字下げだけで何倍にもなる。超えたら元の文のまま
    private const int MaxIndent = 200;

    public static (LineFormatKind Kind, string Text) Format(string line, CancellationToken ct = default)
    {
        string body = line.Trim();
        if (body.Length < 2) return (LineFormatKind.Text, line);
        if (body[0] == '<') return Xml(body, ct) is { } xml ? (LineFormatKind.Xml, xml) : (LineFormatKind.Text, line);

        if (body[^1] is not ('}' or ']')) return (LineFormatKind.Text, line);
        if (body[0] is '{' or '[' && Json(body, ct) is { } whole) return (LineFormatKind.Json, whole);

        // 全体が JSON のつもりで壊れている物は、元の文のまま（中の一部だけを整形して、正しいように見せない）
        if (body[0] == '{' || body[0] == '[' && body.AsSpan(1).TrimStart() is ['{' or '[' or '"', ..]) return (LineFormatKind.Text, line);

        // ログの「日時 INFO {…}」: 前の文はそのまま 1 行にして、行の終わりまで続く JSON を字下げする
        int tries = 0;
        for (int i = 1; i < body.Length && tries < 8; i++)
        {
            if (body[i] is not ('{' or '[')) continue;
            int next = i + 1;
            while (next < body.Length && char.IsWhiteSpace(body[next])) next++;
            if (next >= body.Length || body[next] != (body[i] == '{' ? '"' : '{')) continue;
            tries++;
            if (Json(body[i..], ct) is { } json) return (LineFormatKind.Json, body[..i].TrimEnd() + "\n" + json);
        }
        return (LineFormatKind.Text, line);
    }

    private static string? Json(string text, CancellationToken ct)
    {
        byte[] utf8 = Encoding.UTF8.GetBytes(text);
        var output = new ArrayBufferWriter<byte>(utf8.Length + (utf8.Length >> 1));
        var reader = new Utf8JsonReader(utf8, new JsonReaderOptions { MaxDepth = MaxDepth });
        int depth = 0, count = 0;
        bool first = true, afterName = false;
        try
        {
            while (reader.Read())
            {
                if ((++count & 0xFFFF) == 0) ct.ThrowIfCancellationRequested();
                if (output.WrittenCount > MaxOutput) return null;
                var token = reader.TokenType;
                if (token is JsonTokenType.EndObject or JsonTokenType.EndArray)
                {
                    depth--;
                    if (!first) NewLine(output, depth);      // 空の {}・[] は 1 行のまま
                    output.Write(token is JsonTokenType.EndObject ? "}"u8 : "]"u8);
                    first = false;
                    continue;
                }
                if (afterName) afterName = false;
                else if (output.WrittenCount > 0)
                {
                    if (!first) output.Write(","u8);
                    NewLine(output, depth);
                }
                first = false;
                // 書いてあったとおりに写す（読み取った値から作り直すと、1.0 やエスケープの書き方が変わる）
                int start = (int)reader.TokenStartIndex, length = reader.ValueSpan.Length;
                switch (token)
                {
                    case JsonTokenType.StartObject: output.Write("{"u8); depth++; first = true; break;
                    case JsonTokenType.StartArray: output.Write("["u8); depth++; first = true; break;
                    case JsonTokenType.PropertyName:
                        output.Write(utf8.AsSpan(start, length + 2));
                        output.Write(": "u8);
                        afterName = true;
                        break;
                    case JsonTokenType.String: output.Write(utf8.AsSpan(start, length + 2)); break;
                    default: output.Write(utf8.AsSpan(start, length)); break;
                }
            }
        }
        catch (JsonException) { return null; }
        return Encoding.UTF8.GetString(output.WrittenSpan);
    }

    private static void NewLine(ArrayBufferWriter<byte> output, int depth)
    {
        int spaces = Math.Min(depth * 2, MaxIndent);
        var span = output.GetSpan(spaces + 1);
        span[0] = (byte)'\n';
        span.Slice(1, spaces).Fill((byte)' ');
        output.Advance(spaces + 1);
    }

    private static string? Xml(string text, CancellationToken ct)
    {
        // 正しい XML かは標準の読み取りで確かめる（外の定義は読まない・DTD のある物は整形しない）
        try
        {
            using var reader = XmlReader.Create(new StringReader(text), new XmlReaderSettings
            {
                ConformanceLevel = ConformanceLevel.Auto, DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null,
            });
            int count = 0;
            while (reader.Read())
                if ((++count & 0xFFFF) == 0) ct.ThrowIfCancellationRequested();
        }
        catch (XmlException) { return null; }

        var sb = new StringBuilder(text.Length + (text.Length >> 1));
        int depth = 0;
        void Line(ReadOnlySpan<char> s)
        {
            if (sb.Length > 0) sb.Append('\n');
            sb.Append(' ', Math.Min(depth * 2, MaxIndent)).Append(s);
        }
        for (int at = 0; at < text.Length;)
        {
            if (sb.Length > MaxOutput) return null;
            int end = TokenEnd(text, at);
            var token = text.AsSpan(at, end - at);
            if (!IsTag(token))
            {
                if (token.Trim() is { Length: > 0 } words) Line(words);
            }
            else if (token.StartsWith("</"))
            {
                depth--;
                Line(token);
            }
            else if (token.EndsWith("/>") || token[1] is '?' or '!') Line(token);
            else
            {
                // 中身が文だけの要素は 1 行にまとめる（文の中の空白も変えない）
                int inner = end;
                while (inner < text.Length && TokenEnd(text, inner) is var e && !IsTag(text.AsSpan(inner, e - inner))) inner = e;
                if (inner < text.Length && text.AsSpan(inner).StartsWith("</"))
                {
                    end = TokenEnd(text, inner);
                    Line(text.AsSpan(at, end - at));
                }
                else
                {
                    Line(token);
                    depth++;
                }
            }
            at = end;
        }
        return sb.ToString();
    }

    /// <summary>タグか（文と CDATA でない物）。</summary>
    private static bool IsTag(ReadOnlySpan<char> token) => token[0] == '<' && !token.StartsWith("<![CDATA[");

    /// <summary>ひと続きの終わり（タグ・注釈・CDATA・文。正しい XML と確かめた後に使う）。</summary>
    private static int TokenEnd(string s, int at)
    {
        int After(string mark, int from) => s.IndexOf(mark, from, StringComparison.Ordinal) is >= 0 and var i ? i + mark.Length : s.Length;
        if (s[at] != '<') return s.IndexOf('<', at) is >= 0 and var next ? next : s.Length;
        if (string.CompareOrdinal(s, at, "<!--", 0, 4) == 0) return After("-->", at + 4);
        if (string.CompareOrdinal(s, at, "<![CDATA[", 0, 9) == 0) return After("]]>", at + 9);
        if (string.CompareOrdinal(s, at, "<?", 0, 2) == 0) return After("?>", at + 2);
        char quote = '\0';
        for (int i = at + 1; i < s.Length; i++)
        {
            if (quote != '\0') { if (s[i] == quote) quote = '\0'; }
            else if (s[i] is '"' or '\'') quote = s[i];
            else if (s[i] == '>') return i + 1;
        }
        return s.Length;
    }

    /// <summary>幅（半角のます目の数）で折り返して、1 行ずつ改行で区切った UTF-8 にする（先頭に BOM。画面の表示用）。</summary>
    public static byte[] Wrap(string text, int cells, CancellationToken ct = default)
    {
        cells = Math.Max(8, cells);
        var output = new ArrayBufferWriter<byte>(text.Length + 16);
        output.Write(Encoding.UTF8.Preamble);
        int start = 0, cell = 0;
        void Row(int end)
        {
            Encoding.UTF8.GetBytes(text.AsSpan(start, end - start), output);
            output.Write("\n"u8);
            start = end;
            cell = 0;
        }
        for (int i = 0; i < text.Length; i++)
        {
            if ((i & 0xFFFFF) == 0) ct.ThrowIfCancellationRequested();
            char c = text[i];
            if (c == '\n') { Row(i); start = i + 1; continue; }
            int w = c == '\t' ? 8 - cell % 8 : char.IsHighSurrogate(c) || TextCells.IsWide(c) ? 2 : char.IsLowSurrogate(c) ? 0 : 1;
            if (cell + w > cells && i > start && !char.IsLowSurrogate(c)) { Row(i); if (c == '\t') w = 8; }
            cell += w;
        }
        if (start < text.Length || text.Length == 0 || text[^1] == '\n') Row(text.Length);
        return output.WrittenSpan.ToArray();
    }
}

/// <summary>メモリにある中身を読む <see cref="IByteSource"/>（整形した 1 行を本文と同じ部品で見せるため）。</summary>
public sealed class BytesSource(byte[] data) : IByteSource
{
    public long Length => data.Length;

    public int Read(long offset, Span<byte> buffer)
    {
        if (offset >= data.Length) return 0;
        int n = (int)Math.Min(data.Length - offset, buffer.Length);
        data.AsSpan((int)offset, n).CopyTo(buffer);
        return n;
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}
