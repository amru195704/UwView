using System.IO.Compression;

namespace UwView.Core;

/// <summary>Word・Excel・PDF の種類（v1.8.3 extFS E-5）。</summary>
public enum OfficeKind
{
    /// <summary>Word・Excel・PDF ではない。</summary>
    None,
    /// <summary>Word（.docx・.docm）。</summary>
    Docx,
    /// <summary>Excel（.xlsx・.xlsm）。</summary>
    Xlsx,
    /// <summary>PDF。</summary>
    Pdf,
}

/// <summary>Word・Excel・PDF のうち、読めないもの。</summary>
public enum OfficeReject
{
    None,
    /// <summary>古い Word（.doc）。</summary>
    LegacyWord,
    /// <summary>古い Excel（.xls）。</summary>
    LegacyExcel,
    /// <summary>パスワード付きの Word・Excel（中身が暗号化されて OLE の形になっている）。</summary>
    Encrypted,
    /// <summary>名前は Word・Excel で中身も zip だが、zip として読めない（途中で切れている・壊れている）。</summary>
    Corrupt,
    /// <summary>Word・Excel・PDF だが、読む部品が無い（<see cref="FormatReaders"/>）。</summary>
    Unavailable,
}

/// <summary>判定の結果。</summary>
public sealed record OfficeProbe(OfficeKind Kind, OfficeReject Reject = OfficeReject.None)
{
    public static readonly OfficeProbe NotOffice = new(OfficeKind.None);

    /// <summary>読める Word・Excel・PDF。</summary>
    public bool IsDocument => Kind != OfficeKind.None;

    /// <summary>Word・Excel だが読めない（古い形式・パスワード付き）。</summary>
    public bool IsRejected => Reject != OfficeReject.None;

    /// <summary>どちらか（Word・Excel・PDF として扱うもの）。</summary>
    public bool IsOffice => IsDocument || IsRejected;
}

/// <summary>
/// Word（.docx）・Excel（.xlsx）・PDF かどうかの見分け（v1.8.3 extFS E-5）。
///
/// 黙ってバイナリをテキストとして走査しないよう、ここで見分ける（文字を取り出して探すか断るかは呼び手が決める）。.docx・.xlsx の中身は zip なので、
/// <b>zip の判定より先に</b>ここで見ること。名前ではなく中身で見る
///（PDF は先頭の <c>%PDF-</c>、Word・Excel は zip の中の <c>word/document.xml</c>・<c>xl/workbook.xml</c>）。
/// 古い形式とパスワード付きは、どちらも OLE（複合ファイル）の形なので、名前で分ける。
/// </summary>
public static class OfficeDocumentFile
{
    /// <summary>判定に読む先頭の大きさ（PDF は先頭 1024 バイトの中に <c>%PDF-</c> があればよい決まり）。</summary>
    public const int HeadBytes = 1024;

    private static ReadOnlySpan<byte> PdfMagic => "%PDF-"u8;
    private static ReadOnlySpan<byte> ZipMagic => [0x50, 0x4B, 0x03, 0x04];
    private static ReadOnlySpan<byte> OleMagic => [0xD0, 0xCF, 0x11, 0xE0, 0xA1, 0xB1, 0x1A, 0xE1];

    /// <summary>名前が Word・Excel・PDF らしいか（たくさんのファイルから、中身を見るものを選ぶとき用）。</summary>
    public static bool NameLooksOffice(string path)
    {
        string ext = Path.GetExtension(path).ToLowerInvariant();
        return ext is ".docx" or ".docm" or ".xlsx" or ".xlsm" or ".pdf" or ".doc" or ".xls";
    }

    /// <summary>中身で見分ける。読めないファイルは <see cref="OfficeProbe.NotOffice"/>。</summary>
    public static OfficeProbe Probe(string path)
    {
        var probe = Look(path);
        // 古い形式・パスワード付き・壊れている物は、部品があっても読めないので、その理由の方を返す
        return probe.IsDocument && !FormatReaders.CanReadDocuments ? new(OfficeKind.None, OfficeReject.Unavailable) : probe;
    }

    /// <summary>中身で見分けた種類（読む部品があるかは問わない）。Word・Excel・PDF でない・読めないなら None。</summary>
    internal static OfficeKind KindByContent(string path) => Look(path).Kind;

    private static OfficeProbe Look(string path)
    {
        try
        {
            using var file = File.OpenRead(path);
            Span<byte> head = stackalloc byte[HeadBytes];
            int got = file.ReadAtLeast(head, head.Length, throwOnEndOfStream: false);
            head = head[..got];
            if (head.IndexOf(PdfMagic) >= 0) return new(OfficeKind.Pdf);
            if (head.StartsWith(OleMagic)) return new(OfficeKind.None, OleReject(path));
            // 壊れた .docx・.xlsx を「普通のファイル」として探すと、黙って 0 件になる（2026-10-10・10-14 レビュー指摘）。
            // 名前が .docx・.xlsx なら、zip でない（0 バイト・途中で切れた）・zip が読めない・Word／Excel の中身が無い、はどれも壊れたものとして知らせる
            if (!head.StartsWith(ZipMagic)) return NameLooksOoxml(path) ? Corrupt : OfficeProbe.NotOffice;
            file.Position = 0;
            OfficeKind kind;
            try { kind = ZipKind(file); }
            catch (Exception e) when (e is InvalidDataException or IOException && NameLooksOoxml(path)) { return Corrupt; }
            return kind == OfficeKind.None && NameLooksOoxml(path) ? Corrupt : new(kind);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            return OfficeProbe.NotOffice;
        }
    }

    private static OfficeProbe Corrupt => new(OfficeKind.None, OfficeReject.Corrupt);

    private static bool NameLooksOoxml(string path)
        => Path.GetExtension(path).ToLowerInvariant() is ".docx" or ".docm" or ".xlsx" or ".xlsm";

    /// <summary>zip の中の目印で Word・Excel を見分ける（どちらでもなければ普通の zip）。</summary>
    private static OfficeKind ZipKind(Stream zip)
    {
        using var archive = new ZipArchive(zip, ZipArchiveMode.Read, leaveOpen: true);
        foreach (var entry in archive.Entries)
        {
            if (entry.FullName.Equals("word/document.xml", StringComparison.OrdinalIgnoreCase)) return OfficeKind.Docx;
            if (entry.FullName.Equals("xl/workbook.xml", StringComparison.OrdinalIgnoreCase)) return OfficeKind.Xlsx;
        }
        return OfficeKind.None;
    }

    private static OfficeReject OleReject(string path) => Path.GetExtension(path).ToLowerInvariant() switch
    {
        ".doc" or ".dot" => OfficeReject.LegacyWord,
        ".xls" or ".xlt" => OfficeReject.LegacyExcel,
        ".docx" or ".docm" or ".xlsx" or ".xlsm" => OfficeReject.Encrypted,
        _ => OfficeReject.None,          // msg・古い ppt など。Word・Excel ではないので普通に扱う
    };

    /// <summary>表示に使う形式名。</summary>
    public static string Name(OfficeKind kind) => kind switch
    {
        OfficeKind.Docx => "Word", OfficeKind.Xlsx => "Excel", OfficeKind.Pdf => "PDF", _ => "Word / Excel / PDF",
    };

    internal static string NameByExtension(string name) => Path.GetExtension(name).ToLowerInvariant() switch
    {
        ".docx" or ".docm" or ".doc" or ".dot" => Name(OfficeKind.Docx),
        ".xlsx" or ".xlsm" or ".xls" or ".xlt" => Name(OfficeKind.Xlsx),
        ".pdf" => Name(OfficeKind.Pdf),
        _ => Name(OfficeKind.None),
    };

    /// <summary>読めない理由（CLI と画面で共通）。</summary>
    public static string RejectText(OfficeReject reject, string name, bool japanese) => reject switch
    {
        OfficeReject.LegacyWord => japanese
            ? $"{name} は古い Word（.doc）です。読めません（Word で .docx に保存し直してください）"
            : $"{name} is an old Word file (.doc) and cannot be read (save it as .docx in Word)",
        OfficeReject.LegacyExcel => japanese
            ? $"{name} は古い Excel（.xls）です。読めません（Excel で .xlsx に保存し直してください）"
            : $"{name} is an old Excel file (.xls) and cannot be read (save it as .xlsx in Excel)",
        OfficeReject.Encrypted => japanese
            ? $"{name} はパスワード付きです。読めません（パスワードを外して保存し直してください）"
            : $"{name} is password-protected and cannot be read (remove the password and save it again)",
        OfficeReject.Corrupt => japanese
            ? $"{name} は壊れているので読めません（途中で切れているか、Word・Excel の形になっていません）"
            : $"{name} is damaged and cannot be read (it is cut short or not in the Word/Excel form)",
        OfficeReject.Unavailable => FormatReaders.UnavailableText(name, NameByExtension(name), japanese),
        _ => "",
    };

    /// <summary>この版では探さないときの文（製品名だけで UwVGrep を案内する）。</summary>
    public static string UnsupportedText(string name, bool japanese) => japanese
        ? $"{name}: Word・Excel・PDF を探すのは UwVGrep（追加機能）の機能です"
        : $"{name}: searching Word, Excel and PDF files is an add-on feature of UwVGrep";
}
