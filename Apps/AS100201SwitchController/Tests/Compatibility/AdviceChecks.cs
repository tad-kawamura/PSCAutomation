// 次の操作の指示(SPEC_次の操作の指示.md、2026-12-04 承認。版 25)の模擬テスト。機器は使わない。
// グループ: 指示の決め方 / 過去の例の数え方と区間の読み取り / 指示.csv・設定ファイル・ADVICE: の行 / 測った値の読み取り
using System.Globalization;
using PSCAutomation.Apps.AS100201SwitchController;

internal static class AdviceChecks
{
    private static void Check(bool ok, string message) => Program.Check(ok, message);
    private static void Pass(string message) => Program.Pass(message);

    // 決め方の確かめは、目標の初期値(データで変わる)によらないよう、承認のときの値で固定する。
    private static readonly As100201AdviceSettings S = new() { PcRiseMin = 3.75, PcRiseMax = 4.00, CrRiseMin = 9.50, CrRiseMax = 9.80 };

    private static As100201AdviceState State(double? pcRise, double? pcFlow, double? crRise, double? crFlow) =>
        new(new(pcRise, pcFlow, null), new(crRise, crFlow, null));

    public static void Run()
    {
        DecideChecks();
        HistoryChecks();
        FileChecks();
        ReadingChecks();
    }

    private static void DecideChecks()
    {
        var d = As100201Advice.Decide(As100201AdviceState.Empty, S);
        Check(d.Scene == As100201AdviceScene.NotStarted && d.Expected is null && d.Text == As100201Advice.NotStartedText, "advice not started");

        // 立ち上がりが先(流量が外れていても、まずノズル)。PC は左なら押し込む、右なら外に出す。目標までの差は近い方の端まで。
        d = As100201Advice.Decide(State(3.42, 4.5, 9.6, 5.0), S);
        Check(d.Scene == As100201AdviceScene.NozzlePIn && d.Expected == "ノズル P" && d.Text.Contains("押し込む") && d.Text.Contains("+0.33"), "advice nozzle P in: " + d.Text);
        d = As100201Advice.Decide(State(4.21, null, null, null), S);
        Check(d.Scene == As100201AdviceScene.NozzlePOut && d.Text.Contains("外に出す") && d.Text.Contains("−0.21"), "advice nozzle P out: " + d.Text);
        // CR は向きが逆(左なら外に出す、右なら押し込む)。PC が目標内なら CR を見る。
        d = As100201Advice.Decide(State(3.80, 3.7, 9.30, 5.0), S);
        Check(d.Scene == As100201AdviceScene.NozzleROut && d.Expected == "ノズル R" && d.Text.Contains("R 側ノズルを外に出す") && d.Text.Contains("+0.20"), "advice nozzle R out: " + d.Text);
        d = As100201Advice.Decide(State(3.80, 3.7, 10.10, 5.0), S);
        Check(d.Scene == As100201AdviceScene.NozzleRIn && d.Text.Contains("R 側ノズルを押し込む") && d.Text.Contains("−0.30"), "advice nozzle R in: " + d.Text);
        // 片方だけ読めている(CR がまだ)→ 測ってください。比べない。
        d = As100201Advice.Decide(State(3.80, 3.7, null, null), S);
        Check(d.Scene == As100201AdviceScene.Measure && d.Text == "CR を測ってください" && d.Expected is null, "advice measure CR: " + d.Text);
        var noFlow = new As100201AdviceState(new(3.80, 3.7, null), new(null, null, As100201Judgement.NoFlow));
        d = As100201Advice.Decide(noFlow, S);
        Check(d.Scene == As100201AdviceScene.Measure && d.Text.Contains("流路"), "advice measure no flow: " + d.Text);
        // 最大流量: 両方高い → 減磁、両方低い → 着磁、CR だけ → R 側スペーサー、PC だけ → 手順に無い場面。
        d = As100201Advice.Decide(State(3.80, 4.12, 9.6, 6.10), S);
        Check(d.Scene == As100201AdviceScene.Demag && d.Expected == "減磁" && d.Text.Contains("4.12") && d.Text.Contains("6.10"), "advice demag: " + d.Text);
        d = As100201Advice.Decide(State(3.80, 3.27, 9.6, 4.47), S);
        Check(d.Scene == As100201AdviceScene.Magnetize && d.Expected == "着磁", "advice magnetize: " + d.Text);
        d = As100201Advice.Decide(State(3.80, 3.7, 9.6, 6.2), S);
        Check(d.Scene == As100201AdviceScene.SpacerRDown && d.Expected == "スペーサー R" && d.Text.Contains("下げる"), "advice spacer down: " + d.Text);
        d = As100201Advice.Decide(State(3.80, 3.7, 9.6, 4.4), S);
        Check(d.Scene == As100201AdviceScene.SpacerRUp && d.Text.Contains("上げる"), "advice spacer up: " + d.Text);
        d = As100201Advice.Decide(State(3.80, 4.2, 9.6, 5.0), S);
        Check(d.Scene == As100201AdviceScene.DemagPcOnly && d.Text.Contains("手順に無い"), "advice PC only: " + d.Text);
        d = As100201Advice.Decide(State(3.80, 3.7, 9.6, 5.0), S);
        Check(d.Scene == As100201AdviceScene.AllMatch && d.Expected == "完了" && d.Text.Contains("判定"), "advice all match: " + d.Text);
        // 境目は目標内(3.75・4.00・9.50・9.80)。
        Check(As100201Advice.Decide(State(3.75, 3.7, 9.80, 5.0), S).Scene == As100201AdviceScene.AllMatch, "advice edges inside");
        // 1 行目は Tab5 の帯に収まる長さ(縮めても読める 40 字ほどまで)。
        foreach (var st in new[] { State(3.42, null, null, null), State(3.80, 4.12, 9.6, 6.10), State(3.80, 3.7, 9.6, 5.0), State(3.80, 4.2, 9.6, 5.0) })
            Check(As100201Advice.Decide(st, S).Text.Length <= 44, "advice text too long: " + As100201Advice.Decide(st, S).Text);

        // 値の上書きと、操作のあとに捨てる側。
        var state = As100201AdviceState.Empty.Merge(true, new(3.9, null, null)).Merge(true, new(null, 3.6, null));
        Check(state.Pc.Rise == 3.9 && state.Pc.Flow == 3.6, "advice merge keeps older value");
        state = state.Merge(false, new(null, null, As100201Judgement.NoFlow));
        Check(state.Cr.FlowProblem is not null && state.Merge(false, new(null, 5.0, null)).Cr.FlowProblem is null, "advice merge clears no flow");
        state = State(3.8, 3.7, 9.6, 5.0);
        Check(state.AfterOperation("ノズル P").Pc == As100201AdviceSide.Empty && state.AfterOperation("ノズル P").Cr.Rise == 9.6, "advice reset nozzle P");
        Check(state.AfterOperation("ノズル R").Cr == As100201AdviceSide.Empty && state.AfterOperation("ノズル R").Pc.Rise == 3.8, "advice reset nozzle R");
        Check(state.AfterOperation("減磁") == As100201AdviceState.Empty && state.AfterOperation("スペーサー R") == As100201AdviceState.Empty, "advice reset both");

        // 操作の始まりと突き合わせ。
        static As100201LedgerRow Op(string op, string note = "", string degree = "") =>
            new(DateTime.Now, As100201LedgerEventKind.Operation) { SerialNumber = "SN1", Operation = op, Note = note, Degree = degree };
        Check(As100201Advice.IsOperationStart(Op("ノズル P", "合わせ始め、直前の測定なし")) && !As100201Advice.IsOperationStart(Op("ノズル P", "合わせた")) &&
              As100201Advice.IsOperationStart(Op("減磁", "合わせ始め", "ちょんちょん")) && !As100201Advice.IsOperationStart(Op("減磁", "合わせた", "ちょんちょん")) &&
              As100201Advice.IsOperationStart(Op("減磁", "", "しっかり")) && As100201Advice.IsOperationStart(Op("着磁")) &&
              As100201Advice.IsOperationStart(Op("手順外の手直し", "", "始め")) && !As100201Advice.IsOperationStart(Op("手順外の手直し", "", "終え")) &&
              !As100201Advice.IsOperationStart(Op("最大流量の確認", "確認した")) &&
              As100201Advice.IsOperationStart(new(DateTime.Now, As100201LedgerEventKind.Done)), "advice operation start");
        var nozzle = As100201Advice.Decide(State(3.42, null, null, null), S);
        Check(As100201Advice.Matches(nozzle, "ノズル P") == true && As100201Advice.Matches(nozzle, "減磁") == false &&
              As100201Advice.Matches(As100201Advice.Decide(State(3.8, 3.7, null, null), S), "ノズル R") is null, "advice matches");
        Pass("next-step advice decision");
    }

    private static void HistoryChecks()
    {
        static DateTime T(int m, int s) => new(2026, 12, 3, 17, m, s);
        // 押した行の備考から区間(SN164 の台帳の書き方)。
        var presses = new List<As100201LedgerRow>
        {
            new(T(25, 53), As100201LedgerEventKind.Pressed) { SerialNumber = "SN1", Side = "PC（位相2）", Note = "17:25:53.488、測定していないとき" },
            new(T(25, 58), As100201LedgerEventKind.Pressed) { SerialNumber = "SN1", Side = "CR（位相2）", Note = "17:25:58.602、F8 から 5.022 秒、点数 498（xdt の 499 点目から後）、早送り 0.5Hz・0.8 秒・着いた点 570（xdt の 571 点目から）" },
            new(T(28, 4), As100201LedgerEventKind.Pressed) { SerialNumber = "SN1", Side = "DC+5V", Note = "17:28:04.631、F8 から 1.265 秒、点数 124（xdt の 125 点目から後）、跳ばした" }
        };
        var segments = As100201AdviceHistory.SegmentsOf(presses)!;
        Check(As100201AdviceHistory.SegmentsText(segments) == "P0,S498,C570,PD124", "advice segments: " + As100201AdviceHistory.SegmentsText(segments));
        Check(As100201AdviceHistory.SegmentsOf([new(T(1, 0), As100201LedgerEventKind.Pressed) { Side = "PC", Note = "点数を読めません" }]) is null, "advice segments unknown");

        // 台帳をなぞる: 測定(PC 左) → ノズル P 合わせ始め → 測定 → 合わせた → 測定(両方、流量高い) → 減磁(ちょんちょん) → 見ただけ…
        var rows = new List<As100201LedgerRow>
        {
            new(T(0, 0), As100201LedgerEventKind.SerialSet) { SerialNumber = "SN1", Note = "新規" },
            Press(T(0, 1), "PC"), Meas(T(0, 10), "a.xdt"),
            OpRow(T(0, 11), "ノズル P", "合わせ始め"),
            Press(T(0, 12), "PC"), Meas(T(0, 20), "b.xdt"),
            OpRow(T(0, 21), "ノズル P", "合わせた"),
            Press(T(0, 22), "PC"), Press2(T(0, 30), "CR", 900), Meas(T(0, 40), "c.xdt"),
            OpRow(T(0, 41), "減磁", "合わせ始め", "ちょんちょん"),
            Press(T(0, 42), "PC"), Meas(T(0, 48), "f.xdt"),
            OpRow(T(0, 50), "減磁", "合わせた", "ちょんちょん"),
            // 取り消した測定は数えない。
            Press(T(1, 0), "PC"), Meas(T(1, 10), "d.xdt"),
            new(T(1, 11), As100201LedgerEventKind.Undo) { SerialNumber = "SN1", File = "d.xdt", Note = "取消の対象: 測定" },
            OpRow(T(1, 12), "ノズル P", "合わせ始め"),
            new(T(1, 13), As100201LedgerEventKind.Undo) { SerialNumber = "SN1", Operation = "ノズル P", Note = "取消の対象: ノズル P（合わせ始め）（戻る）" },
            Press(T(1, 20), "PC"), Meas(T(1, 30), "e.xdt"),
            OpRow(T(1, 31), "ノズル P", "合わせ始め"),
            OpRow(T(1, 40), "ノズル P", "見ただけ（動かしていない）"),
            new(T(2, 0), As100201LedgerEventKind.Done) { SerialNumber = "SN1" }
        };
        var values = new Dictionary<string, As100201AdviceHistory.MeasurementValues>
        {
            ["a.xdt"] = new(new(3.40, null, null), null),
            ["b.xdt"] = new(new(3.85, 4.20, null), null),
            ["c.xdt"] = new(new(3.85, 4.20, null) { Peak = 4.6 }, new(9.60, 6.20, null)),
            ["f.xdt"] = new(new(3.95, 3.80, null) { Peak = 3.9 }, null),
            ["d.xdt"] = new(new(5.00, null, null), null),
            ["e.xdt"] = new(new(3.80, 3.70, null), null)
        };
        var read = new List<string>();
        var examples = As100201AdviceHistory.Build(rows, [], (file, segs) => { read.Add(file + ":" + As100201AdviceHistory.SegmentsText(segs)); return values[file]; }, S);
        Check(read.Contains("c.xdt:P0,C900") && !read.Any(r => r.StartsWith("d.xdt", StringComparison.Ordinal)), "advice history reads: " + string.Join(" ", read));
        Check(examples.Count(As100201AdviceScene.NozzlePIn, "ノズル P") == 1, "advice history nozzle P");
        Check(examples.Count(As100201AdviceScene.Demag, "減磁") == 1, "advice history demag");
        // 減磁のあと両方捨てた。e.xdt の PC だけ → CR がまだ = 測ってくださいの場面で見ただけ。完了はノズル P のあと(値なし)。
        Check(examples.Count(As100201AdviceScene.Measure, "ノズル P（見ただけ）") == 1 && examples.Count(As100201AdviceScene.NotStarted, "完了") == 1, "advice history check");
        Check(examples.Total == 4, "advice history total " + examples.Total);
        // 予測: 完了までに数えた調整操作は ノズル P → 減磁 → ノズル P（見ただけ）(戻るで取り消した合わせ始めは除く)。
        Check(examples.Outcomes(As100201AdviceScene.NozzlePIn, "ノズル P").SequenceEqual([2]) && examples.Outcomes(As100201AdviceScene.Demag, "減磁").SequenceEqual([1]) &&
              examples.Outcomes(As100201AdviceScene.Measure, "ノズル P（見ただけ）").SequenceEqual([0]), "advice history outcomes");
        // 減磁の傾向: ちょんちょんの前(c.xdt)と合わせている間(f.xdt)。PC 立ち上がり 3.85 → 3.95 右へ、流量 4.20 → 3.80 下がる、はね上がり 0.40 → 0.10 減る。
        Check(examples.DemagCount == 1 && examples.DemagTrend("PC 立ち上がり") == (1, 0, 0) && examples.DemagTrend("PC 流量") == (0, 1, 0) &&
              examples.DemagTrend("はね上がり") == (0, 1, 0) && examples.DemagTrend("CR 流量") == (0, 0, 0), "advice demag trend");
        string trend = examples.DemagTrendText();
        Check(trend == "減磁の傾向（参考・1 回）：PC 立ち上がり 右へ 1/1・PC 流量 下がる 1/1・はね上がり 減る 1/1", "advice demag trend text: " + trend);
        var made = new As100201AdviceExamples();
        made.AddOutcome(As100201AdviceScene.NozzlePOut, "ノズル P", 3); made.AddOutcome(As100201AdviceScene.NozzlePOut, "ノズル P", 2);
        made.AddOutcome(As100201AdviceScene.NozzlePOut, "ノズル R", 6); made.AddOutcome(As100201AdviceScene.NozzlePOut, "ノズル R", 8);
        made.AddOutcome(As100201AdviceScene.NozzlePOut, "減磁", 1);
        string prediction = made.PredictionText(As100201AdviceScene.NozzlePOut);
        Check(prediction == "早く終わった：ノズル P（このあと平均 2.5 回で完了・2 件）" && made.PredictionText(As100201AdviceScene.NozzlePIn) == "" &&
              new As100201AdviceExamples().DemagTrendText() == "減磁の傾向：まだ無し", "advice prediction: " + prediction);
        string text = examples.Describe(As100201AdviceScene.NozzlePIn, 5);
        Check(text == "過去の似た場面 1 件（少ない）：ノズル P 1", "advice describe: " + text);
        Check(examples.Describe(As100201AdviceScene.Magnetize, 5) == "過去の似た場面：まだ無し" && examples.Describe(As100201AdviceScene.Measure, 5) == "", "advice describe empty");
        Check(As100201AdviceHistory.EndLabel("ノズル R", "合わせられない") == "ノズル R（合わせられない）", "advice end label");
        // 訂正.csv の「測定を使わない」(取り消した訂正は戻す)。
        var unused = As100201CorrectionRow.For(T(3, 0), As100201CorrectionKind.Unused, Meas(T(0, 10), "a.xdt"));
        var unused2 = As100201CorrectionRow.For(T(3, 1), As100201CorrectionKind.Unused, Meas(T(0, 20), "b.xdt"));
        var files = As100201AdviceHistory.UnusedFiles(rows, [unused, unused2, As100201CorrectionRow.CancelOf(T(3, 2), unused2)]);
        Check(files.Contains("a.xdt") && !files.Contains("b.xdt") && files.Contains("d.xdt"), "advice unused files");
        Pass("next-step advice history");

        static As100201LedgerRow Press(DateTime t, string side) =>
            new(t, As100201LedgerEventKind.Pressed) { SerialNumber = "SN1", Side = side, Note = "測定していないとき" };
        static As100201LedgerRow Press2(DateTime t, string side, int point) =>
            new(t, As100201LedgerEventKind.Pressed) { SerialNumber = "SN1", Side = side, Note = $"点数 {point}（xdt の {point + 1} 点目から後）、跳ばした" };
        static As100201LedgerRow Meas(DateTime t, string file) =>
            new(t, As100201LedgerEventKind.Measurement) { SerialNumber = "SN1", Side = "PC", File = file };
        static As100201LedgerRow OpRow(DateTime t, string op, string note, string degree = "") =>
            new(t, As100201LedgerEventKind.Operation) { SerialNumber = "SN1", Operation = op, Note = note, Degree = degree };
    }

    private static void FileChecks()
    {
        string root = Path.Combine(Path.GetTempPath(), "AS100201AdviceTest_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            // 指示.csv: 見出し付きで追記、Excel で保存したような見出しなら書かない。
            var log = new As100201AdviceLog(Path.Combine(root, "学習データ", As100201AdviceLog.FileName));
            log.Append(new(new DateTime(2026, 12, 4, 9, 0, 0), "SN1", As100201AdviceLogRow.KindAdvice) { Scene = "2", Advice = "P 側ノズルを押し込む（…、あと +0.33）", Values = "PC …" });
            log.Append(new(new DateTime(2026, 12, 4, 9, 1, 0), "SN1", As100201AdviceLogRow.KindCompare) { Actual = "減磁", Match = As100201AdviceLogRow.MatchText(false) });
            var bytes = File.ReadAllBytes(log.Location);
            var lines = File.ReadAllLines(log.Location);
            Check(bytes[0] == 0xEF && lines.Length == 3 && lines[0].TrimStart('﻿') == As100201AdviceLogRow.HeaderLine &&
                  lines[1].StartsWith("2026-12-04 09:00:00,SN1,指示,2,", StringComparison.Ordinal) && lines[2].EndsWith(",減磁,違う", StringComparison.Ordinal), "advice log rows");
            File.WriteAllText(log.Location, "日時;シリアル番号\r\n");
            bool refused = false;
            try { log.Append(new(DateTime.Now, "SN1", As100201AdviceLogRow.KindAdvice)); }
            catch (As100201LedgerFormatException) { refused = true; }
            Check(refused, "advice log wrong header");

            // 設定ファイル: 無ければ初期値を書く、逆の範囲は初期値に戻す。
            var settings = As100201AdviceSettings.Load(root, out string? message);
            Check(settings == As100201AdviceSettings.Defaults && message is null && File.Exists(Path.Combine(root, As100201AdviceSettings.FileName)), "advice settings default");
            File.WriteAllText(Path.Combine(root, As100201AdviceSettings.FileName), "{ \"PcRiseMin\": 3.8, \"PcRiseMax\": 4.1, \"CrRiseMin\": 10, \"CrRiseMax\": 9 }");
            settings = As100201AdviceSettings.Load(root, out message);
            Check(settings.PcRiseMin == 3.8 && settings.PcRiseMax == 4.1 && settings.CrRiseMin == As100201AdviceSettings.Defaults.CrRiseMin && message?.Contains("CrRise") == true, "advice settings normalize");
            File.WriteAllText(Path.Combine(root, As100201AdviceSettings.FileName), "{ 壊れた");
            settings = As100201AdviceSettings.Load(root, out message);
            Check(settings == As100201AdviceSettings.Defaults && message?.Contains("読めません") == true, "advice settings broken");

            // 覚えておくファイル(指示の元.csv)。書いて読み直すと同じ値。
            string cachePath = Path.Combine(root, As100201AdviceHistory.CacheFileName);
            var cache = new Dictionary<string, As100201AdviceHistory.MeasurementValues>
            {
                [As100201AdviceHistory.CacheKey(@"SN1\a.xdt", "P0,C900")] = new(new(3.85, 4.2, null) { Peak = 4.75 }, new(null, null, As100201Judgement.NoFlow)),
                [As100201AdviceHistory.CacheKey(@"SN1\b.xdt", "P0")] = new(null, null, "読めない")
            };
            As100201AdviceHistory.SaveCache(cachePath, cache);
            var back = As100201AdviceHistory.LoadCache(cachePath);
            var a = back[As100201AdviceHistory.CacheKey(@"SN1\a.xdt", "P0,C900")];
            Check(back.Count == 2 && a.Pc!.Rise == 3.85 && a.Pc.Flow == 4.2 && a.Pc.Peak == 4.75 && a.Cr!.Peak is null && a.Cr!.FlowProblem == As100201Judgement.NoFlow && a.Cr.Rise is null &&
                  back[As100201AdviceHistory.CacheKey(@"SN1\b.xdt", "P0")].Problem == "読めない", "advice cache round trip");

            // 学習の結果の置き場(2026-12-04): 前の置き場(直下)の 指示.csv・指示の元.csv を 学習の結果 へ移す。
            // 移した先に同じ名前があれば移さずに残す。2 回目は何もしない。指示の元.csv は 学習の結果 に書く。
            string data = Path.Combine(root, "移す");
            Directory.CreateDirectory(data);
            File.WriteAllText(Path.Combine(data, As100201AdviceLog.FileName), "前の指示");
            File.WriteAllText(Path.Combine(data, As100201AdviceHistory.CacheFileName), "前の元");
            var moved = As100201LearningResults.MoveOldFiles(data);
            Check(moved.Count == 2 && !File.Exists(Path.Combine(data, As100201AdviceLog.FileName)) &&
                  File.ReadAllText(As100201LearningResults.PathOf(data, As100201AdviceLog.FileName)) == "前の指示" &&
                  File.ReadAllText(As100201LearningResults.PathOf(data, As100201AdviceHistory.CacheFileName)) == "前の元", "learning results move");
            Check(As100201LearningResults.MoveOldFiles(data).Count == 0, "learning results move twice");
            File.WriteAllText(Path.Combine(data, As100201AdviceLog.FileName), "直下にまた");
            moved = As100201LearningResults.MoveOldFiles(data);
            Check(moved.Count == 1 && moved[0].Contains("両方") && File.ReadAllText(Path.Combine(data, As100201AdviceLog.FileName)) == "直下にまた" &&
                  File.ReadAllText(As100201LearningResults.PathOf(data, As100201AdviceLog.FileName)) == "前の指示", "learning results both kept");
            string empty = Path.Combine(root, "空");
            Directory.CreateDirectory(empty);
            As100201AdviceHistory.BuildFromFolder(empty, [], [], new As100201JudgeSettings(), As100201AdviceSettings.Defaults, out int newlyRead, CancellationToken.None);
            As100201AdviceHistory.SaveCache(As100201LearningResults.PathOf(empty, As100201AdviceHistory.CacheFileName), cache);
            Check(newlyRead == 0 && File.Exists(Path.Combine(empty, As100201LearningResults.FolderName, As100201AdviceHistory.CacheFileName)) &&
                  !File.Exists(Path.Combine(empty, As100201AdviceHistory.CacheFileName)), "learning results cache folder");

            // ADVICE: の行(区切りの | と改行は文から除く)。
            Check(As100201PanelProtocol.Advice("減磁|あ", "過去\r\nの例") == "ADVICE:減磁/あ|過去 の例" && As100201PanelProtocol.Advice("", "") == "ADVICE:|", "advice line");
        }
        finally
        {
            try { Directory.Delete(root, recursive: true); } catch (IOException) { }
        }
        Pass("next-step advice files and line");
    }

    // 判定と同じ模擬の三角波(PC: 0 → +40 → -40 mA。流量は +3.5 mA を超えると流れ始め、+30 mA で 3.70)で値を読む。
    private static void ReadingChecks()
    {
        var current = new List<double>();
        var flow = new List<double>();
        double interval = 0.01;
        // 測り始めの 1 秒は読まない。
        for (int i = 0; i < 150; i++) { current.Add(0); flow.Add(0); }
        for (double c = 0; c <= 40; c += 0.024) { current.Add(c); flow.Add(c < 3.8 ? 0 : 0.14 + (c - 3.8) * 0.135); }
        for (double c = 40; c >= 0; c -= 0.024) { current.Add(c); flow.Add(c < 3.4 ? 0 : 0.14 + (c - 3.4) * 0.135); }
        var reading = As100201Judgement.ReadAdviceSide(current, flow, interval, [new(true, false, 0)], true, new As100201JudgeSettings());
        // 立ち上がりは超えた点の 6 点前の電流(≒ 3.8 − 6×0.024)。流量は行き・帰りの平均。
        Check(reading?.Rise is double rise && Math.Abs(rise - 3.66) < 0.05, "advice reading rise " + reading?.Rise?.ToString(CultureInfo.InvariantCulture));
        double expected = ((0.14 + 26.2 * 0.135) + (0.14 + 26.6 * 0.135)) / 2;
        Check(reading?.Flow is double f && Math.Abs(f - expected) < 0.02, "advice reading flow " + reading?.Flow?.ToString(CultureInfo.InvariantCulture));
        // 最大の流量: PC の向き(+)の所の最大(帰りの 40 mA で 0.14 + 36.6 × 0.135)。
        Check(reading?.Peak is double peak && Math.Abs(peak - (0.14 + 36.6 * 0.135)) < 0.01, "advice reading peak " + reading?.Peak?.ToString(CultureInfo.InvariantCulture));
        Check(As100201Judgement.ReadAdviceSide(current, flow, interval, [new(true, false, 0)], false, new As100201JudgeSettings()) is null, "advice reading other side");
        // 流量なし(流路が反対側)。
        var zero = flow.Select(_ => 0.0).ToList();
        var none = As100201Judgement.ReadAdviceSide(current, zero, interval, [new(true, false, 0)], true, new As100201JudgeSettings());
        Check(none is { Rise: null, Flow: null, FlowProblem: As100201Judgement.NoFlow }, "advice reading no flow");
        Pass("next-step advice reading");
    }
}
