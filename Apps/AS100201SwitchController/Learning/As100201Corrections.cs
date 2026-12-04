using System.Globalization;
using System.Text;

namespace PSCAutomation.Apps.AS100201SwitchController;

// 記録の訂正(2026-12-03 人の選択。SPEC_調整操作の記録.md「記録の訂正の画面」)。
// Tab5 の「取消」(直前の 1 件だけ)より前の間違いを、PC の画面で今の番号の記録の一覧から選んで直す。
// 台帳(調整記録.csv)は直さず、別の 訂正.csv に追記する。学習データとして読むときに台帳に当てて読む。
// アプリの動き(判定・完了の合格・取消・番号の続き)は訂正.csv を見ない。
internal enum As100201CorrectionKind
{
    // スペーサーの行の外した厚さ・入れた厚さを選び直す。
    Thickness,
    // 選んだ行の後に、押し忘れた操作を足す。
    Missed,
    // 測定の行を学習に使わない。
    Unused,
    // 前の訂正を取り消す(訂正の押し間違い用)。
    Cancel
}

// 訂正.csv の 1 行。追記だけ(取消も「訂正の取消」の行を足す)。
// 対象の行は 日時・種類・操作・ファイル で決める(同じ秒に測定と操作の行が並ぶことがあるため)。
// 押し忘れでは「対象」が足す位置(この行の後)、「操作」〜「外した厚さ」が足す操作の中身。
// 訂正の取消では「対象の日時」が取り消す訂正の「訂正した日時」、「対象の種類」が「訂正」、「対象の操作」がその直し方。
internal sealed record As100201CorrectionRow(DateTime Time, string SerialNumber, As100201CorrectionKind Kind)
{
    public static readonly string[] Columns =
        ["訂正した日時", "シリアル番号", "直し方", "対象の日時", "対象の種類", "対象の操作", "対象のファイル", "操作", "方向", "程度", "厚さ", "外した厚さ", "備考"];

    public const string CorrectionTargetKind = "訂正";

    public DateTime TargetTime { get; init; }
    public string TargetKind { get; init; } = "";
    public string TargetOperation { get; init; } = "";
    public string TargetFile { get; init; } = "";
    public string Operation { get; init; } = "";
    public string Direction { get; init; } = "";
    public string Degree { get; init; } = "";
    public string Thickness { get; init; } = "";
    public string RemovedThickness { get; init; } = "";
    public string Note { get; init; } = "";

    public string KindText => KindName(Kind);

    public static string KindName(As100201CorrectionKind kind) => kind switch
    {
        As100201CorrectionKind.Thickness => "厚さを直す",
        As100201CorrectionKind.Missed => "押し忘れを足す",
        As100201CorrectionKind.Unused => "測定を使わない",
        _ => "訂正の取消"
    };

    public string[] ToFields() =>
        [Text(Time), SerialNumber, KindText, Text(TargetTime), TargetKind, TargetOperation, TargetFile, Operation, Direction, Degree, Thickness, RemovedThickness, Note];

    public string ToCsvLine() => string.Join(",", ToFields().Select(As100201LedgerRow.Quote));

    public static string HeaderLine => string.Join(",", Columns);

    public static As100201CorrectionRow? FromFields(IReadOnlyList<string> fields)
    {
        if (fields.Count != Columns.Length) return null;
        if (!TryTime(fields[0], out DateTime time) || !TryTime(fields[3], out DateTime target)) return null;
        As100201CorrectionKind? kind = fields[2] switch
        {
            "厚さを直す" => As100201CorrectionKind.Thickness,
            "押し忘れを足す" => As100201CorrectionKind.Missed,
            "測定を使わない" => As100201CorrectionKind.Unused,
            "訂正の取消" => As100201CorrectionKind.Cancel,
            _ => null
        };
        if (kind is not As100201CorrectionKind k) return null;
        return new As100201CorrectionRow(time, fields[1], k)
        {
            TargetTime = target,
            TargetKind = fields[4],
            TargetOperation = fields[5],
            TargetFile = fields[6],
            Operation = fields[7],
            Direction = fields[8],
            Degree = fields[9],
            Thickness = fields[10],
            RemovedThickness = fields[11],
            Note = fields[12]
        };
    }

    // 台帳の行への訂正(厚さを直す・押し忘れを足す・測定を使わない)。
    public static As100201CorrectionRow For(DateTime time, As100201CorrectionKind kind, As100201LedgerRow target) =>
        new(time, target.SerialNumber, kind)
        {
            TargetTime = target.Time,
            TargetKind = target.KindText,
            TargetOperation = target.Operation,
            TargetFile = target.File
        };

    // 訂正の取消。
    public static As100201CorrectionRow CancelOf(DateTime time, As100201CorrectionRow correction) =>
        new(time, correction.SerialNumber, As100201CorrectionKind.Cancel)
        {
            TargetTime = correction.Time,
            TargetKind = CorrectionTargetKind,
            TargetOperation = correction.KindText,
            Note = "取消の対象: " + Text(correction.Time) + " " + correction.KindText +
                   (correction.Kind == As100201CorrectionKind.Missed ? "（" + As100201CorrectionList.DescribeMissed(correction) + "）" : "")
        };

    // この訂正が台帳の行に当たるか。
    public bool Targets(As100201LedgerRow row) =>
        row.Time == TargetTime && row.KindText == TargetKind && row.Operation == TargetOperation && row.File == TargetFile;

    // この取消が訂正に当たるか。
    public bool Cancels(As100201CorrectionRow correction) =>
        Kind == As100201CorrectionKind.Cancel && TargetKind == CorrectionTargetKind &&
        correction.Time == TargetTime && correction.KindText == TargetOperation;

    // 訂正した日時は、前の訂正より後にする(同じ秒なら 1 秒足す)。訂正の取消は対象を「訂正した日時」と直し方で決めるため。
    public static DateTime NextTime(DateTime now, IEnumerable<As100201CorrectionRow> existing)
    {
        DateTime time = new(now.Year, now.Month, now.Day, now.Hour, now.Minute, now.Second, now.Kind);
        foreach (var row in existing)
            if (row.Time >= time) time = row.Time.AddSeconds(1);
        return time;
    }

    private static string Text(DateTime time) => time.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);

    private static bool TryTime(string text, out DateTime time) =>
        DateTime.TryParseExact(text, "yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture, DateTimeStyles.None, out time);
}

// 訂正.csv(台帳と同じフォルダー)。UTF-8(BOM 付き)で、新しいファイルの先頭にだけヘッダー行を書く(台帳と同じ書き方)。
// 人が Excel で開いていても、占有されていなければ読み書きできる。占有されていれば例外(画面で知らせる。台帳の記録は止めない)。
internal sealed class As100201CorrectionFile
{
    public const string FileName = "訂正.csv";

    private static readonly Encoding Utf8WithBom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: true);
    private static readonly Encoding Utf8NoBom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);

    public As100201CorrectionFile(string path) => Location = path;

    public string Location { get; }

    public void Append(As100201CorrectionRow row)
    {
        CheckHeader();
        using var stream = new FileStream(Location, FileMode.Append, FileAccess.Write, FileShare.Read);
        bool empty = stream.Position == 0;
        var text = new StringBuilder();
        if (empty) text.Append(As100201CorrectionRow.HeaderLine).Append("\r\n");
        text.Append(row.ToCsvLine()).Append("\r\n");
        if (empty) stream.Write(Utf8WithBom.GetPreamble());
        stream.Write(Utf8NoBom.GetBytes(text.ToString()));
        stream.Flush(flushToDisk: true);
    }

    // 今までの訂正を読む。ファイルが無ければ空。列の形が違う・読めない行があれば例外(As100201LedgerFormatException)。
    public IReadOnlyList<As100201CorrectionRow> ReadRows()
    {
        if (!File.Exists(Location)) return [];
        string text;
        using (var stream = new FileStream(Location, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
        using (var reader = new StreamReader(stream, Utf8NoBom, detectEncodingFromByteOrderMarks: true))
            text = reader.ReadToEnd();
        var lines = As100201LedgerRow.ParseCsv(text);
        if (lines.Count == 0) return [];
        CheckHeaderText(string.Join(",", lines[0]));
        var rows = new List<As100201CorrectionRow>();
        for (int i = 1; i < lines.Count; i++)
        {
            if (lines[i].Count == 1 && lines[i][0].Length == 0) continue;
            rows.Add(As100201CorrectionRow.FromFields(lines[i])
                ?? throw new As100201LedgerFormatException($"訂正.csv の {i + 1} 行目を読めません（列の数か日時・直し方の形が違います）：{Location}"));
        }
        return rows;
    }

    // 写しを取る(台帳の写しと同じ時・同じフォルダー。台帳の写し\訂正_yyyyMMdd_HHmmss_<きっかけ>.csv)。ファイルが無ければ null。
    // 写し方は台帳と同じ(As100201CsvLedger.Backup はファイルを写すだけで、列の形は見ない)。
    public string? Backup(DateTime time, string reason) => new As100201CsvLedger(Location).Backup(time, reason);

    private void CheckHeader()
    {
        if (!File.Exists(Location)) return;
        string first;
        using (var stream = new FileStream(Location, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
        using (var reader = new StreamReader(stream, Utf8NoBom, detectEncodingFromByteOrderMarks: true))
            first = reader.ReadLine() ?? "";
        if (first.Length == 0) return;
        CheckHeaderText(first);
    }

    private void CheckHeaderText(string header)
    {
        if (header.TrimStart('﻿') != As100201CorrectionRow.HeaderLine)
            throw new As100201LedgerFormatException(
                "訂正.csv の列の形が今の作りと違います（Excel で保存したなど）。台帳の写しのフォルダーの写しから戻してください：" + Location);
    }
}

// 訂正の画面の一覧の 1 行。台帳の操作・測定の行か、押し忘れで足した操作。
internal sealed class As100201CorrectionItem
{
    // 台帳の行(押し忘れで足した操作のときは null)。
    public As100201LedgerRow? Row { get; init; }
    // 押し忘れで足した操作(台帳の行のときは null)。
    public As100201CorrectionRow? Missed { get; init; }
    // Tab5 の取消で取り消された行。選べない。
    public bool Undone { get; set; }
    // 効いている厚さの訂正(いちばん新しいもの)。
    public As100201CorrectionRow? ThicknessFix { get; set; }
    // 「測定を使わない」の訂正。
    public As100201CorrectionRow? Unused { get; set; }

    public bool IsMeasurement => Row?.Kind == As100201LedgerEventKind.Measurement;
    public bool IsSpacer => Row is { Kind: As100201LedgerEventKind.Operation } row && As100201CorrectionList.IsSpacer(row.Operation);
    // 波形異常の行(版 26)。「測定を使わない」と同じ訂正で、印を消せる(押し間違い用)。
    public bool IsWaveBad => Row is { Kind: As100201LedgerEventKind.Operation } row && row.Operation == As100201PanelCommand.WaveBadText;

    public bool CanFixThickness => Row is not null && !Undone && IsSpacer;
    public bool CanAddMissed => Row is not null && !Undone;
    public bool CanMarkUnused => (IsMeasurement || IsWaveBad) && !Undone && Unused is null;
    // 「この訂正を取り消す」で取り消す訂正。厚さは新しいものから 1 つずつ戻る。
    public As100201CorrectionRow? Cancellable => Missed ?? ThicknessFix ?? Unused;

    // 一覧に出す今の厚さ(訂正があれば訂正の値)。
    public string Thickness => ThicknessFix?.Thickness ?? Row?.Thickness ?? "";
    public string RemovedThickness => ThicknessFix?.RemovedThickness ?? Row?.RemovedThickness ?? "";

    public DateTime Time => Row?.Time ?? Missed!.TargetTime;

    public string TimeText => Row is null ? "（後に）" : Row.Time.ToString("HH:mm:ss", CultureInfo.InvariantCulture);

    public string WhatText => Row is null ? "＋ " + As100201CorrectionList.DescribeMissed(Missed!) : As100201CorrectionList.Describe(Row);

    public string CorrectionText
    {
        get
        {
            if (Missed is not null) return "押し忘れを足した";
            if (Undone) return "取消済み（Tab5）";
            if (ThicknessFix is not null) return $"→ 外した {ThicknessFix.RemovedThickness} → 入れた {ThicknessFix.Thickness} に訂正";
            if (Unused is not null) return IsWaveBad ? "→ 印を消した" : "→ 使わない";
            return "";
        }
    }
}

internal static class As100201CorrectionList
{
    public const string Magnetize = "着磁";
    public const string Demagnetize = "減磁";
    public const string SpacerP = "スペーサー P";
    public const string SpacerR = "スペーサー R";
    public const string Up = "上げる";
    public const string Down = "下げる";
    public const string DemagFull = "しっかり";
    public const string DemagTap = "ちょんちょん";
    // 押し忘れで足したスペーサーの「程度」(表示との差は測っていない。Tab5 の「測っていない」と同じ言葉)。
    public const string NotMeasuredDegree = "差未測定";

    // ノズル・ちょんちょん・最大流量の段階(台帳の備考の先頭。「見ただけ（動かしていない）」のように後ろに続くこともある)。一覧の説明に出す。
    private static readonly string[] Stages = ["合わせ始め", "合わせた", "見ただけ", "合わせられない", "確認した"];

    public static bool IsSpacer(string operation) => operation is SpacerP or SpacerR;

    // 今の番号の台帳の操作・測定の行と、それに当たる訂正を、一覧の行にする(古い順。押し忘れは対象の行の後に、足した順)。
    // Tab5 の取消は、番号の続きの数え方(As100201LearningSession.BuildHistory)と同じく、
    // 測定の取消は残っている最後の測定(ファイルが同じものを優先)、操作の取消は残っている最後の操作に当てる。
    public static List<As100201CorrectionItem> Build(IEnumerable<As100201LedgerRow> ledger, IEnumerable<As100201CorrectionRow> corrections, string serial)
    {
        var items = new List<As100201CorrectionItem>();
        var remaining = new List<As100201CorrectionItem>();
        foreach (var row in ledger)
        {
            if (row.SerialNumber != serial) continue;
            switch (row.Kind)
            {
                case As100201LedgerEventKind.Measurement:
                case As100201LedgerEventKind.Operation:
                    var item = new As100201CorrectionItem { Row = row };
                    items.Add(item);
                    remaining.Add(item);
                    break;
                case As100201LedgerEventKind.Undo:
                    bool measurementUndo = row.File.Length > 0;
                    int index = measurementUndo
                        ? remaining.FindLastIndex(i => i.IsMeasurement && i.Row!.File == row.File)
                        : -1;
                    if (index < 0)
                        index = remaining.FindLastIndex(i => i.IsMeasurement == measurementUndo);
                    if (index >= 0)
                    {
                        remaining[index].Undone = true;
                        remaining.RemoveAt(index);
                    }
                    break;
            }
        }

        // 取り消されずに効いている訂正(取消の行を当てて残ったもの)。
        var mine = corrections.Where(c => c.SerialNumber == serial).ToList();
        var active = new List<As100201CorrectionRow>();
        foreach (var correction in mine)
        {
            if (correction.Kind == As100201CorrectionKind.Cancel)
            {
                int index = active.FindLastIndex(correction.Cancels);
                if (index >= 0) active.RemoveAt(index);
            }
            else active.Add(correction);
        }

        var result = new List<As100201CorrectionItem>();
        foreach (var item in items)
        {
            result.Add(item);
            var row = item.Row!;
            if (item.Undone) continue;
            foreach (var correction in active.Where(c => c.Targets(row)))
            {
                switch (correction.Kind)
                {
                    case As100201CorrectionKind.Thickness when item.IsSpacer:
                        item.ThicknessFix = correction;   // 新しいものが効く
                        break;
                    case As100201CorrectionKind.Unused when item.IsMeasurement || item.IsWaveBad:
                        item.Unused ??= correction;
                        break;
                    case As100201CorrectionKind.Missed:
                        result.Add(new As100201CorrectionItem { Missed = correction });
                        break;
                }
            }
        }
        return result;
    }

    // 台帳の行の説明。例「スペーサー R 下げる 外した 0.440 → 入れた 0.427」「測定 CR（測り直す）」「減磁 ちょんちょん 合わせた」。
    public static string Describe(As100201LedgerRow row)
    {
        if (row.Kind == As100201LedgerEventKind.Measurement)
            return "測定 " + (row.Side.Length == 0 ? "側なし" : row.Side) + (row.StopTrigger.Length == 0 ? "" : "（" + row.StopTrigger + "）");
        string stage = Stages.FirstOrDefault(s => row.Note.StartsWith(s, StringComparison.Ordinal)) ?? "";
        var parts = IsSpacer(row.Operation)
            ? new[] { row.Operation, row.Direction, ThicknessText(row.RemovedThickness, row.Thickness) }
            : row.Operation == As100201PanelCommand.WaveBadText ? new[] { row.Operation, row.Side, row.Degree }   // 版 26
            : new[] { row.Operation, row.Direction, row.Degree, stage };
        return string.Join(" ", parts.Where(p => p.Length > 0));
    }

    // 押し忘れで足した操作の説明。例「着磁」「減磁 しっかり」「スペーサー P 上げる 外した 0.400 → 入れた 0.410」。
    public static string DescribeMissed(As100201CorrectionRow row)
    {
        var parts = IsSpacer(row.Operation)
            ? new[] { row.Operation, row.Direction, ThicknessText(row.RemovedThickness, row.Thickness) }
            : row.Operation == As100201PanelCommand.WaveBadText ? new[] { row.Operation, row.Direction, row.Degree }   // 版 26: 波形異常の側は「方向」の列
            : new[] { row.Operation, row.Degree };
        return string.Join(" ", parts.Where(p => p.Length > 0));
    }

    public static string ThicknessText(string removed, string inserted) =>
        removed.Length > 0 ? $"外した {removed} → 入れた {inserted}" : $"入れた {inserted}";

    // 厚さの選び直しで、向きと厚さが合うか。合わなければ理由(Tab5 の警告と同じ決まり)。
    public static string? ThicknessProblem(string direction, string removed, string inserted)
    {
        if (direction is not (Up or Down)) return null;   // 向きの無い古い行は確かめない
        if (removed.Length == 0) return null;             // 外した厚さの無い古い行(版 14 まで)は確かめない
        return As100201SpacerCatalog.DirectionMatches(direction == Up, inserted, removed)
            ? null
            : $"向きと厚さが合いません（{direction}・外した {removed} → 入れた {inserted}）。上げる＝厚いものを入れる、下げる＝薄いものを入れる。";
    }

    // 「厚さを直す」の行。
    public static As100201CorrectionRow ThicknessCorrection(DateTime time, As100201LedgerRow target, string removed, string inserted) =>
        As100201CorrectionRow.For(time, As100201CorrectionKind.Thickness, target) with
        {
            Operation = target.Operation,
            Direction = target.Direction,
            Thickness = inserted,
            RemovedThickness = removed,
            Note = "元の厚さ: " + ThicknessText(target.RemovedThickness, target.Thickness)
        };

    // 「押し忘れを足す」の行。スペーサーなら向き・厚さ、減磁なら程度(しっかり・ちょんちょん)。
    public static As100201CorrectionRow MissedCorrection(DateTime time, As100201LedgerRow after, string operation,
        string degree = "", string direction = "", string removed = "", string inserted = "") =>
        As100201CorrectionRow.For(time, As100201CorrectionKind.Missed, after) with
        {
            Operation = operation,
            Direction = IsSpacer(operation) || operation == As100201PanelCommand.WaveBadText ? direction : "",   // 版 26: 波形異常の側
            Degree = IsSpacer(operation) ? NotMeasuredDegree : degree,
            Thickness = IsSpacer(operation) ? inserted : "",
            RemovedThickness = IsSpacer(operation) ? removed : ""
        };

    // 「測定を使わない」の行。
    public static As100201CorrectionRow UnusedCorrection(DateTime time, As100201LedgerRow measurement) =>
        As100201CorrectionRow.For(time, As100201CorrectionKind.Unused, measurement);
}
