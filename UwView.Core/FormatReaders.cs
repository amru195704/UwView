namespace UwView.Core;

/// <summary>圧縮ファイル（1 つのテキストを圧縮したもの）を、展開しながら読む部品。</summary>
public interface ICompressedReader
{
    /// <summary>いま読めるか。読めないときは、開く前の判定（<see cref="CompressedInput.Probe"/>）が断る。</summary>
    bool IsAvailable { get; }

    /// <summary>
    /// 中身が書庫（tar）か。<see cref="IsAvailable"/> より先に聞く（どのみち読めない物を「この機能があれば読める」と案内しないため）。
    /// 見分けられなければ false。
    /// </summary>
    bool LooksTar(string path, CompressedKind kind) => false;

    /// <summary>展開しながら読むストリーム（前方専用。閉じると <paramref name="compressed"/> も閉じる）。</summary>
    /// <param name="path">文言用の名前。</param>
    /// <param name="threads">展開に使うスレッド数。</param>
    /// <param name="verifiesEnd">
    /// 途中で切れた入力を、読みの中で例外にするか。false なら呼び手が <see cref="CompressedInput.VerifyGzipOutput"/> で照らす。
    /// </param>
    Stream Open(Stream compressed, CompressedKind kind, string path, int threads, out bool verifiesEnd);
}

/// <summary>Word・Excel・PDF から文字の行を取り出す部品。</summary>
public interface IDocumentReader
{
    /// <summary>いま読めるか。読めないときは、開く前の判定（<see cref="OfficeDocumentFile.Probe"/>）が断る。</summary>
    bool IsAvailable { get; }

    /// <summary>取り出した文字の行（読み進みは <paramref name="progress"/> に 0〜1 で）。</summary>
    IEnumerable<string> Lines(string path, OfficeKind kind, bool raw, Action<double>? progress);

    /// <summary>取り出す前に、読めるかだけを確かめる（読めれば null）。</summary>
    Documents.OfficeRejectedException? Precheck(string path, OfficeKind kind);
}

/// <summary>
/// 平文でない形式を読む部品の差し込み口。既定は部品なし。部品が無いか、<c>IsAvailable</c> が false なら、
/// その形式は開く前に断る（文字化けしたまま探さない）。種類の見分けは、部品が無くてもできる。
///
/// 断るのは開く前の判定だけなので、もう開いている物はそのまま最後まで読める。
/// </summary>
public static class FormatReaders
{
    public static ICompressedReader? Compressed { get; set; }

    public static IDocumentReader? Documents { get; set; }

    public static bool CanReadCompressed => Compressed is { IsAvailable: true };

    public static bool CanReadDocuments => Documents is { IsAvailable: true };

    /// <summary>読む部品が無い形式を断る文（ファイルの名前・形式の名前・日本語か。まとめて断るときの名前は「a.gz ほか 2 本」の形）。アプリごとに替えてよい。</summary>
    public static Func<string, string, bool, string> UnavailableText { get; set; } = (name, format, japanese) => japanese
        ? $"{name}（{format}）は、このアプリでは開けません。この形式は UwVGrep（追加機能）の機能です"
        : $"This app cannot open {name} ({format}); this format is an add-on feature of UwVGrep";

    /// <summary>読む部品が無いファイルを、1 つの文にまとめて断る（1 本ずつ同じ案内を繰り返さない）。</summary>
    public static string UnavailableMany(IReadOnlyList<string> paths, bool japanese)
    {
        string first = Path.GetFileName(paths[0]);
        string name = paths.Count == 1 ? first : japanese ? $"{first} ほか {paths.Count - 1:N0} 本" : $"{first} and {paths.Count - 1:N0} more";
        return UnavailableText(name, string.Join(japanese ? "・" : ", ", paths.Select(FormatName).Distinct()), japanese)
               + (paths.Select(p => TarHint(p, japanese)).FirstOrDefault(h => h.Length > 0) ?? "");
    }

    /// <summary>
    /// 名前で形式の分からない圧縮ファイルを断る文に足す一言。展開する部品が無いと中身が書庫（tar）かは分からず、
    /// 書庫なら案内先でも読めないため。
    /// </summary>
    public static string TarHint(string path, bool japanese)
        => Compressed is not null || CompressedInput.NameLooksCompressed(path) || !CompressedFormats.IsSingleStream(CompressedFormats.Sniff(path)) ? ""
            : japanese ? "（中身が tar の書庫なら、先に展開してください）" : " (if it contains a tar archive, extract it first)";

    /// <summary>断りの文に出す形式の名前。中身で決める（.docx でない名前の Word を「zip」と言わない）。</summary>
    private static string FormatName(string path)
        => OfficeDocumentFile.KindByContent(path) is var kind && kind != OfficeKind.None ? OfficeDocumentFile.Name(kind)
            : OfficeDocumentFile.NameLooksOffice(path) ? OfficeDocumentFile.NameByExtension(path) : CompressedFormats.NameOf(path);

    /// <summary>展開しながら読む（部品が無ければ <see cref="NotSupportedException"/>）。</summary>
    public static Stream OpenCompressed(Stream compressed, CompressedKind kind, string path, int threads, out bool verifiesEnd)
        => (Compressed ?? throw new NotSupportedException(UnavailableText(Path.GetFileName(path), CompressedFormats.Name(kind), false)))
            .Open(compressed, kind, path, threads, out verifiesEnd);

    internal static IDocumentReader DocumentsOrThrow(string path, OfficeKind kind)
        => Documents ?? throw new NotSupportedException(UnavailableText(Path.GetFileName(path), OfficeDocumentFile.Name(kind), false));
}
