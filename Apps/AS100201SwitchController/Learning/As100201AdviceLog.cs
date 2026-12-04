using System.Text;

namespace PSCAutomation.Apps.AS100201SwitchController;

// 指示の記録 学習データ\学習の結果\指示.csv(2026-12-04 までは学習データの直下。SPEC_次の操作の指示.md「指示の記録」、2026-12-04 承認)。
// アプリの指示と、作業者が実際にした操作がどう違ったかを、あとで学習データとして読むためのもの。台帳の形は変えない。
//   指示      指示の文が変わったとき
//   突き合わせ 調整操作の始め・完了を記録したとき(そのとき出ていた指示と、実際の操作。一致 / 違う / 比べない)
//   終わり    ノズル・ちょんちょんを合わせ終えたとき(合わせた・見ただけ・合わせられない)
//   取消      調整操作の行を取り消したとき
internal sealed record As100201AdviceLogRow(DateTime Time, string SerialNumber, string Kind)
{
    public static readonly string[] Columns =
        ["日時", "シリアル番号", "種類", "場面", "指示", "元にした値", "過去の例", "実際の操作", "一致"];

    public const string KindAdvice = "指示";
    public const string KindCompare = "突き合わせ";
    public const string KindEnd = "終わり";
    public const string KindUndo = "取消";

    public string Scene { get; init; } = "";
    public string Advice { get; init; } = "";
    public string Values { get; init; } = "";
    public string Examples { get; init; } = "";
    public string Actual { get; init; } = "";
    public string Match { get; init; } = "";

    public static string MatchText(bool? match) => match switch { true => "一致", false => "違う", _ => "比べない" };

    public string ToCsvLine() => string.Join(",",
        new[] { Time.ToString("yyyy-MM-dd HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture), SerialNumber, Kind, Scene, Advice, Values, Examples, Actual, Match }
            .Select(As100201LedgerRow.Quote));

    public static string HeaderLine => string.Join(",", Columns);
}

internal sealed class As100201AdviceLog
{
    public const string FileName = "指示.csv";

    private static readonly Encoding Utf8WithBom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: true);
    private static readonly Encoding Utf8NoBom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);

    public As100201AdviceLog(string path) => Location = path;

    public string Location { get; }

    // 追記する。列の形が違う(Excel で保存した等)なら書かずに例外(台帳と同じく、形の違う行を混ぜない)。
    public void Append(As100201AdviceLogRow row)
    {
        string? folder = Path.GetDirectoryName(Location);
        if (!string.IsNullOrEmpty(folder)) Directory.CreateDirectory(folder);
        if (File.Exists(Location))
        {
            string first;
            using (var reader = new StreamReader(new FileStream(Location, FileMode.Open, FileAccess.Read, FileShare.ReadWrite), Utf8NoBom, true))
                first = reader.ReadLine() ?? "";
            if (first.Length > 0 && first.TrimStart('﻿') != As100201AdviceLogRow.HeaderLine)
                throw new As100201LedgerFormatException("指示.csv の列の形が今の作りと違います（Excel で保存したなど）：" + Location);
        }
        using var stream = new FileStream(Location, FileMode.Append, FileAccess.Write, FileShare.Read);
        bool empty = stream.Position == 0;
        var text = new StringBuilder();
        if (empty) text.Append(As100201AdviceLogRow.HeaderLine).Append("\r\n");
        text.Append(row.ToCsvLine()).Append("\r\n");
        if (empty) stream.Write(Utf8WithBom.GetPreamble());
        stream.Write(Utf8NoBom.GetBytes(text.ToString()));
    }
}
