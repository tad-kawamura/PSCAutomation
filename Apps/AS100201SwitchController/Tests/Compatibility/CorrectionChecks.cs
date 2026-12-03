// 記録の訂正(SPEC_調整操作の記録.md「記録の訂正の画面」、2026-12-03 承認)の模擬テスト。機器は使わない。
// グループ: 訂正.csv の行と一覧の組み立て / 訂正の窓(画面は出さずに一覧とボタンの押せる・押せないを見る)
using PSCAutomation.Apps.AS100201SwitchController;

internal static class CorrectionChecks
{
    private static void Check(bool ok, string message) => Program.Check(ok, message);
    private static void Pass(string message) => Program.Pass(message);

    private static DateTime T(int h, int m, int s) => new(2026, 12, 3, h, m, s);

    // SN160 の台帳の行(押した・番号・判定・ほかの番号の行も混ぜる)。
    private static List<As100201LedgerRow> Ledger() =>
    [
        new(T(15, 34, 0), As100201LedgerEventKind.SerialSet) { SerialNumber = "SN160", Note = "新規" },
        new(T(15, 34, 0), As100201LedgerEventKind.Operation) { SerialNumber = "SN160", Operation = "ノズル P", Note = "合わせ始め、直前の測定なし" },
        new(T(15, 34, 36), As100201LedgerEventKind.Pressed) { SerialNumber = "SN160", Side = "PC", Phase = "350" },
        new(T(15, 35, 10), As100201LedgerEventKind.Measurement) { SerialNumber = "SN160", Side = "PC", Phase = "350", StopTrigger = "合わせた", File = @"SN160\a_PC.xdt" },
        new(T(15, 35, 10), As100201LedgerEventKind.Operation) { SerialNumber = "SN160", Operation = "ノズル P", Note = "見ただけ（動かしていない）" },
        new(T(15, 36, 8), As100201LedgerEventKind.Operation) { SerialNumber = "SN160", Operation = "着磁", Note = "直前の測定なし" },
        new(T(15, 37, 0), As100201LedgerEventKind.Operation) { SerialNumber = "SN161", Operation = "着磁" },
        new(T(15, 38, 25), As100201LedgerEventKind.Measurement) { SerialNumber = "SN160", Side = "CR", Phase = "140", StopTrigger = "測り直す", File = @"SN160\b_CR.xdt" },
        new(T(15, 38, 30), As100201LedgerEventKind.Undo) { SerialNumber = "SN160", File = @"SN160\b_CR.xdt", Note = "取消の対象: 測定 15:38:25 CR（使わない）" },
        new(T(15, 39, 1), As100201LedgerEventKind.Operation) { SerialNumber = "SN160", Operation = "スペーサー R", Direction = "下げる", Degree = "差+1μm", Thickness = "0.427", RemovedThickness = "0.440", RemovedDegree = "差+3μm", Note = "直前の測定なし" },
        new(T(15, 39, 40), As100201LedgerEventKind.Operation) { SerialNumber = "SN160", Operation = "減磁", Degree = "しっかり" },
        new(T(15, 39, 45), As100201LedgerEventKind.Undo) { SerialNumber = "SN160", Operation = "減磁", Degree = "しっかり", Note = "取消の対象: 15:39:40 減磁（しっかり）" },
        new(T(15, 40, 48), As100201LedgerEventKind.Measurement) { SerialNumber = "SN160", Side = "PC（位相2）・PC・CR", StopTrigger = "合わせた", File = @"SN160\c.xdt" },
        new(T(15, 40, 48), As100201LedgerEventKind.Operation) { SerialNumber = "SN160", Operation = "減磁", Degree = "ちょんちょん", Note = "合わせた" },
        new(T(15, 41, 0), As100201LedgerEventKind.Judge) { SerialNumber = "SN160", Note = "判定" }
    ];

    public static void Run()
    {
        string root = Path.Combine(Path.GetTempPath(), "AS100201CorrectionTest_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            FileAndListChecks(root);
            DialogChecks(root);
        }
        finally
        {
            try { Directory.Delete(root, recursive: true); } catch (IOException) { }
        }
    }

    private static void FileAndListChecks(string root)
    {
        var ledger = Ledger();
        // 一覧: 今の番号の操作・測定だけ(押した・番号・判定・取消の行・ほかの番号は出さない)。Tab5 の取消は灰色(取消済み)。
        var items = As100201CorrectionList.Build(ledger, [], "SN160");
        Check(items.Count == 9, $"correction list count {items.Count}");
        Check(items.Select(i => i.WhatText).SequenceEqual(new[]
        {
            "ノズル P 合わせ始め", "測定 PC（合わせた）", "ノズル P 見ただけ", "着磁", "測定 CR（測り直す）",
            "スペーサー R 下げる 外した 0.440 → 入れた 0.427", "減磁 しっかり", "測定 PC（位相2）・PC・CR（合わせた）", "減磁 ちょんちょん 合わせた"
        }), "correction list descriptions: " + string.Join(" / ", items.Select(i => i.WhatText)));
        Check(items[4].Undone && items[6].Undone && items.Count(i => i.Undone) == 2 && items[4].CorrectionText == "取消済み（Tab5）", "undone rows in correction list");
        Check(!items[4].CanMarkUnused && !items[6].CanAddMissed && items[1].CanMarkUnused && !items[3].CanMarkUnused &&
              items[5].CanFixThickness && !items[3].CanFixThickness && !items[1].CanFixThickness && items[3].CanAddMissed && items[1].CanAddMissed,
              "correction actions per row");

        // 訂正.csv: 新しいファイルにヘッダー、追記、読み戻し。
        string data = Path.Combine(root, "学習データ");
        Directory.CreateDirectory(data);
        var file = new As100201CorrectionFile(Path.Combine(data, As100201CorrectionFile.FileName));
        Check(file.ReadRows().Count == 0, "missing correction file not empty");
        var spacer = ledger[9];
        var t1 = As100201CorrectionRow.NextTime(T(17, 0, 0), []);
        file.Append(As100201CorrectionList.ThicknessCorrection(t1, spacer, "0.440", "0.430"));
        var rows = file.ReadRows();
        var t2 = As100201CorrectionRow.NextTime(T(17, 0, 0), rows);
        Check(t1 == T(17, 0, 0) && t2 == T(17, 0, 1), "correction time not moved past the previous one");
        file.Append(As100201CorrectionList.ThicknessCorrection(t2, spacer, "0.440", "0.420"));
        file.Append(As100201CorrectionList.MissedCorrection(T(17, 1, 0), ledger[5], "減磁", degree: "しっかり"));
        file.Append(As100201CorrectionList.MissedCorrection(T(17, 1, 5), ledger[5], "スペーサー P", direction: "上げる", removed: "0.400", inserted: "0.410"));
        file.Append(As100201CorrectionList.UnusedCorrection(T(17, 2, 0), ledger[3]));
        string[] lines = File.ReadAllLines(file.Location);
        Check(File.ReadAllBytes(file.Location).Take(3).SequenceEqual(new byte[] { 0xEF, 0xBB, 0xBF }) && lines.Length == 6 &&
              lines[0].TrimStart('﻿') == "訂正した日時,シリアル番号,直し方,対象の日時,対象の種類,対象の操作,対象のファイル,操作,方向,程度,厚さ,外した厚さ,備考" &&
              lines[1] == "2026-12-03 17:00:00,SN160,厚さを直す,2026-12-03 15:39:01,操作,スペーサー R,,スペーサー R,下げる,,0.430,0.440,元の厚さ: 外した 0.440 → 入れた 0.427" &&
              lines[3] == "2026-12-03 17:01:00,SN160,押し忘れを足す,2026-12-03 15:36:08,操作,着磁,,減磁,,しっかり,,," &&
              lines[4] == "2026-12-03 17:01:05,SN160,押し忘れを足す,2026-12-03 15:36:08,操作,着磁,,スペーサー P,上げる,差未測定,0.410,0.400," &&
              lines[5] == @"2026-12-03 17:02:00,SN160,測定を使わない,2026-12-03 15:35:10,測定,,SN160\a_PC.xdt,,,,,,", "correction csv lines:\n" + string.Join("\n", lines));
        rows = file.ReadRows();
        Check(rows.Count == 5 && rows[0] == As100201CorrectionList.ThicknessCorrection(t1, spacer, "0.440", "0.430"), "correction rows round trip");

        // 一覧に当てる: 厚さは新しい訂正が効く、押し忘れは対象の行の後に足した順、使わないの印。
        items = As100201CorrectionList.Build(ledger, rows, "SN160");
        var fixedSpacer = items.Single(i => i.Row == spacer);
        Check(items.Count == 11 && fixedSpacer.ThicknessFix == rows[1] && fixedSpacer.Thickness == "0.420" &&
              fixedSpacer.CorrectionText == "→ 外した 0.440 → 入れた 0.420 に訂正", "thickness correction in list");
        int magnetize = items.FindIndex(i => i.Row == ledger[5]);
        Check(items[magnetize + 1].Missed == rows[2] && items[magnetize + 1].WhatText == "＋ 減磁 しっかり" &&
              items[magnetize + 2].WhatText == "＋ スペーサー P 上げる 外した 0.400 → 入れた 0.410" && items[magnetize + 2].Cancellable == rows[3] &&
              !items[magnetize + 1].CanAddMissed && !items[magnetize + 1].CanFixThickness, "missed operations in list");
        Check(items.Single(i => i.Row == ledger[3]) is { Unused: not null, CanMarkUnused: false, CorrectionText: "→ 使わない" }, "unused measurement in list");
        Check(As100201CorrectionList.Build(ledger, rows, "SN161").Count == 1, "other serial corrections leaked");

        // 訂正の取消: 厚さは 1 つ前の訂正に戻る、押し忘れは一覧から消える。
        file.Append(As100201CorrectionRow.CancelOf(T(17, 3, 0), fixedSpacer.Cancellable!));
        file.Append(As100201CorrectionRow.CancelOf(T(17, 3, 1), rows[2]));
        rows = file.ReadRows();
        Check(rows[5].Kind == As100201CorrectionKind.Cancel && rows[5].TargetKind == "訂正" && rows[5].TargetOperation == "厚さを直す" &&
              rows[5].TargetTime == t2 && rows[6].Note == "取消の対象: 2026-12-03 17:01:00 押し忘れを足す（減磁 しっかり）", "cancel rows");
        items = As100201CorrectionList.Build(ledger, rows, "SN160");
        Check(items.Count == 10 && items.Single(i => i.Row == spacer).Thickness == "0.430" &&
              items[magnetize + 1].WhatText == "＋ スペーサー P 上げる 外した 0.400 → 入れた 0.410", "cancelled corrections still applied");

        // 向きと厚さ(Tab5 と同じ決まり): 下げる = 薄いものを入れる。外した厚さの無い古い行は確かめない。
        Check(As100201CorrectionList.ThicknessProblem("下げる", "0.440", "0.450") is string p && p.Contains("向きと厚さが合いません") &&
              As100201CorrectionList.ThicknessProblem("下げる", "0.440", "0.440") is not null &&
              As100201CorrectionList.ThicknessProblem("下げる", "0.440", "0.430") is null &&
              As100201CorrectionList.ThicknessProblem("上げる", "0.440", "0.450") is null &&
              As100201CorrectionList.ThicknessProblem("上げる", "", "0.450") is null, "thickness direction check");

        // 写し(台帳と同じフォルダー・名前の付け方)。無ければ取らない。
        string? copy = file.Backup(T(17, 5, 0), "SN161");
        Check(copy == Path.Combine(data, As100201CsvLedger.BackupFolderName, "訂正_20261203_170500_SN161.csv") &&
              File.ReadAllBytes(copy!).AsSpan().SequenceEqual(File.ReadAllBytes(file.Location)), "correction backup");
        Check(new As100201CorrectionFile(Path.Combine(root, "none.csv")).Backup(T(17, 5, 0), "起動") is null, "backup of missing correction file");

        // Excel で保存したなどで形が違うときは読まず・書き足さない。ほかで占有されていれば書けない(例外。窓で知らせる)。
        string broken = Path.Combine(root, "壊れた訂正.csv");
        File.WriteAllText(broken, "訂正した日時,シリアル番号\r\n2026/12/3 17:00,SN160\r\n");
        try { new As100201CorrectionFile(broken).ReadRows(); throw new Exception("broken correction file read"); }
        catch (As100201LedgerFormatException) { }
        try { new As100201CorrectionFile(broken).Append(rows[0]); throw new Exception("appended to broken correction file"); }
        catch (As100201LedgerFormatException) { }
        using (new FileStream(file.Location, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            try { file.Append(rows[0]); throw new Exception("appended to locked correction file"); }
            catch (IOException ex) when (ex is not As100201LedgerFormatException) { }
        }
        Pass("correction file: rows, list of operations and measurements, thickness/missed/unused, cancel, direction check, backup, broken and locked file");
    }

    private static void DialogChecks(string root)
    {
        var ledger = Ledger();
        string data = Path.Combine(root, "窓");
        Directory.CreateDirectory(data);
        var file = new As100201CorrectionFile(Path.Combine(data, As100201CorrectionFile.FileName));
        var logs = new List<string>();
        var now = T(18, 0, 0);
        using var dialog = new As100201CorrectionDialog("SN160", () => ledger, file, () => now, logs.Add);
        _ = dialog.Handle;
        Check(dialog.Reload() && dialog.Items.Count == 9 && dialog.Text == "記録の訂正　SN160", "dialog list");
        Check(!dialog.ThicknessEnabled && !dialog.MissedEnabled && !dialog.UnusedEnabled && !dialog.CancelEnabled, "buttons enabled without selection");
        dialog.Select(5);   // スペーサー R
        Check(dialog.ThicknessEnabled && dialog.MissedEnabled && !dialog.UnusedEnabled && !dialog.CancelEnabled, "buttons for spacer row");
        dialog.Select(4);   // Tab5 で取り消した測定
        Check(!dialog.ThicknessEnabled && !dialog.MissedEnabled && !dialog.UnusedEnabled && !dialog.CancelEnabled, "buttons for undone row");
        dialog.Select(1);   // 測定
        Check(!dialog.ThicknessEnabled && dialog.MissedEnabled && dialog.UnusedEnabled, "buttons for measurement row");
        Check(dialog.Append(As100201CorrectionList.UnusedCorrection(now, ledger[3])) && dialog.Items.Count == 9 &&
              dialog.Items[1].Unused is not null && dialog.Message.Contains("使わないことにしました") &&
              logs[^1] == "記録の訂正（SN160）：15:35:10 の測定を使わないことにしました。", "unused from dialog: " + (logs.Count > 0 ? logs[^1] : ""));
        dialog.Select(1);
        Check(!dialog.UnusedEnabled && dialog.CancelEnabled, "buttons after unused");
        // Tab5 で記録が増えたら「読み直す」で一覧に出る。
        ledger.Add(new As100201LedgerRow(T(18, 1, 0), As100201LedgerEventKind.Operation) { SerialNumber = "SN160", Operation = "着磁" });
        Check(dialog.Reload() && dialog.Items.Count == 10 && dialog.Items[^1].WhatText == "着磁", "reload after new ledger row");
        Check(File.ReadAllLines(file.Location).Length == 2, "correction file lines from dialog");
        Pass("correction dialog: list, buttons per row, unused and reload");
    }
}
