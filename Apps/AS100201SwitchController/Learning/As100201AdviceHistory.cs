using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace PSCAutomation.Apps.AS100201SwitchController;

// 次の操作の指示の「過去の似た場面」(SPEC_次の操作の指示.md、2026-12-04 承認)。
// 台帳(と訂正.csv)を頭からなぞり、アプリが今するのと同じ決め方で、各調整操作の始めの時点の場面を出して、
// そのとき熟練者が実際にした操作を場面ごとに数える。測定の値は保存した xdt を判定と同じ読み方で読む。
// xdt の読み取りは時間がかかるので、学習データ\学習の結果\指示の元.csv に覚えておき、次からは新しい測定の分だけ読む。
internal sealed class As100201AdviceExamples
{
    private readonly Dictionary<As100201AdviceScene, Dictionary<string, int>> _counts = [];

    public static readonly As100201AdviceExamples Empty = new();

    public void Add(As100201AdviceScene scene, string action)
    {
        if (!_counts.TryGetValue(scene, out var actions)) _counts[scene] = actions = [];
        actions[action] = actions.GetValueOrDefault(action) + 1;
    }

    public int Count(As100201AdviceScene scene) => _counts.TryGetValue(scene, out var a) ? a.Values.Sum() : 0;

    public int Count(As100201AdviceScene scene, string action) =>
        _counts.TryGetValue(scene, out var a) ? a.GetValueOrDefault(action) : 0;

    public int Total => _counts.Values.Sum(a => a.Values.Sum());

    // Tab5 の 2 行目(例「過去の似た場面 14 件：ノズル P 11・減磁 2・ノズル R 1」)。多い順に 4 つまで。
    public string Describe(As100201AdviceScene scene, int fewExamples)
    {
        if (scene is As100201AdviceScene.NotStarted or As100201AdviceScene.Measure) return "";
        int total = Count(scene);
        if (total == 0) return "過去の似た場面：まだ無し";
        var top = _counts[scene].OrderByDescending(p => p.Value).ThenBy(p => p.Key, StringComparer.Ordinal).ToList();
        string list = string.Join("・", top.Take(4).Select(p => $"{p.Key} {p.Value}")) + (top.Count > 4 ? "・ほか" : "");
        return $"過去の似た場面 {total} 件{(total < fewExamples ? "（少ない）" : "")}：{list}";
    }

    // ---- 予測(2026-12-04、人「あてにならなくてもいいから今の学習の結果を Tab5 に」) ----
    // 場面ごと・操作ごとに、その操作の始めから完了までに、あと何回調整操作をしたか。完了した番号だけ。
    private readonly Dictionary<(As100201AdviceScene Scene, string Action), List<int>> _remaining = [];

    public void AddOutcome(As100201AdviceScene scene, string action, int remainingOperations)
    {
        if (!_remaining.TryGetValue((scene, action), out var list)) _remaining[(scene, action)] = list = [];
        list.Add(remainingOperations);
    }

    public IReadOnlyList<int> Outcomes(As100201AdviceScene scene, string action) =>
        _remaining.TryGetValue((scene, action), out var list) ? list : [];

    // この場面で、完了までの操作の回数が平均でいちばん少なかった操作(各 MinOutcomes 件以上、比べる操作が 2 つ以上のときだけ)。
    // 例「早く終わった：ノズル R（このあと平均 4.2 回で完了・5 件）」。言えなければ空。
    public const int MinOutcomes = 2;

    public string PredictionText(As100201AdviceScene scene)
    {
        if (scene is As100201AdviceScene.NotStarted or As100201AdviceScene.Measure or As100201AdviceScene.AllMatch) return "";
        var candidates = _remaining.Where(p => p.Key.Scene == scene && p.Key.Action != As100201Advice.KeyDone && p.Value.Count >= MinOutcomes)
            .Select(p => (p.Key.Action, Average: p.Value.Average(), p.Value.Count))
            .OrderBy(c => c.Average).ThenByDescending(c => c.Count).ThenBy(c => c.Action, StringComparer.Ordinal).ToList();
        if (candidates.Count < 2) return "";
        var best = candidates[0];
        return $"早く終わった：{best.Action}（このあと平均 {best.Average.ToString("0.0", CultureInfo.InvariantCulture)} 回で完了・{best.Count} 件）";
    }

    // ---- 減磁で波形が変わる方向・傾向(2026-12-04、人「量ではなく、変化する方向や傾向を学習して欲しい」) ----
    // 項目ごとに、減磁の前後で増えた・減った・変わらない(差が小さい)の回数。
    public const double TrendSameLimit = 0.05;
    private readonly Dictionary<string, (int Up, int Down, int Same)> _demagTrend = new(StringComparer.Ordinal);
    public int DemagCount { get; private set; }

    public static readonly string[] TrendItems = ["PC 立ち上がり", "CR 立ち上がり", "PC 流量", "CR 流量", "はね上がり"];

    public void AddDemag(As100201AdviceState before, As100201AdviceState after)
    {
        DemagCount++;
        void Item(string name, double? b, double? a)
        {
            if (b is not double x || a is not double y) return;
            var (up, down, same) = _demagTrend.GetValueOrDefault(name);
            double d = y - x;
            _demagTrend[name] = d > TrendSameLimit ? (up + 1, down, same) : d < -TrendSameLimit ? (up, down + 1, same) : (up, down, same + 1);
        }
        Item(TrendItems[0], before.Pc.Rise, after.Pc.Rise);
        Item(TrendItems[1], before.Cr.Rise, after.Cr.Rise);
        Item(TrendItems[2], before.Pc.Flow, after.Pc.Flow);
        Item(TrendItems[3], before.Cr.Flow, after.Cr.Flow);
        Item(TrendItems[4], before.Pc.Overshoot, after.Pc.Overshoot);
        Item(TrendItems[4], before.Cr.Overshoot, after.Cr.Overshoot);
    }

    public (int Up, int Down, int Same) DemagTrend(string item) => _demagTrend.GetValueOrDefault(item);

    // Tab5 の 2 行目(減磁を指示しているとき・ちょんちょんで合わせているとき)。
    // 例「減磁の傾向（参考・20 回）：PC 立ち上がり 右へ 15/18・CR 立ち上がり 右へ 9/12・PC 流量 下がる 17/18・CR 流量 下がる 10/12・はね上がり 減る 8/10」
    // 項目ごとに多い方の向きと「その回数/比べられた回数」(変わらないも分母に入る)。
    public string DemagTrendText()
    {
        if (DemagCount == 0) return "減磁の傾向：まだ無し";
        var parts = new List<string>();
        for (int i = 0; i < TrendItems.Length; i++)
        {
            var (up, down, same) = DemagTrend(TrendItems[i]);
            int n = up + down + same;
            if (n == 0) continue;
            bool rise = i < 2;
            string word = up > down ? (rise ? "右へ" : "増える") : down > up ? (rise ? "左へ" : i == 4 ? "減る" : "下がる") : "どちらとも";
            if (!rise && up > down && i < 4) word = "上がる";
            parts.Add($"{TrendItems[i]} {word} {Math.Max(up, down)}/{n}");
        }
        return $"減磁の傾向（参考・{DemagCount} 回）：" + (parts.Count == 0 ? "比べられる値なし" : string.Join("・", parts));
    }
}

internal static class As100201AdviceHistory
{
    public const string CacheFileName = "指示の元.csv";
    // 読み方を変えたら上げる(覚えた値を読み直す)。
    // 2: 最大の流量(はね上がりの目安)の列を足した(2026-12-04)。
    public const string ReaderVersion = "2";
    private static readonly string[] CacheColumns =
        ["ファイル", "区間", "読み方", "PC 立ち上がり", "PC 流量", "PC 流量の問題", "PC 最大の流量", "CR 立ち上がり", "CR 流量", "CR 流量の問題", "CR 最大の流量", "読めない理由"];

    public sealed record MeasurementValues(As100201AdviceReading? Pc, As100201AdviceReading? Cr, string? Problem = null);

    // 台帳の「押した」行の備考から、その押下が xdt の何点目から始まるか(SPEC_測定中の取り込み.md「押した瞬間の記録」)。
    //   「測定していないとき」 → 0 点目から(押して測り始めた)
    //   「点数 N（…）」 → N 点目から。早送りなら「着いた点 M」まで読まない区間、M から本当の区間
    // 点数が無い(読めなかった)ときは null。
    private static readonly Regex CountPattern = new(@"点数 (\d+)", RegexOptions.CultureInvariant);
    private static readonly Regex LandedPattern = new(@"着いた点 (\d+)", RegexOptions.CultureInvariant);

    public static List<As100201JudgeSegment>? SegmentsOf(IReadOnlyList<As100201LedgerRow> presses)
    {
        var segments = new List<As100201JudgeSegment>();
        foreach (var press in presses)
        {
            bool dc = press.Side.StartsWith("DC", StringComparison.Ordinal);
            bool pc = dc ? press.Side.StartsWith("DC+", StringComparison.Ordinal) : press.Side.StartsWith("PC", StringComparison.Ordinal);
            if (!dc && !press.Side.StartsWith("CR", StringComparison.Ordinal) && !pc) return null;
            if (press.Note.Contains("測定していないとき", StringComparison.Ordinal))
            {
                segments.Clear();   // 押して測り始めた。それより前の押下はこの測定に入らない
                segments.Add(new(pc, dc, 0));
                continue;
            }
            var count = CountPattern.Match(press.Note);
            if (!count.Success) return null;
            long start = long.Parse(count.Groups[1].Value, CultureInfo.InvariantCulture);
            var landed = LandedPattern.Match(press.Note);
            if (landed.Success)
            {
                segments.Add(new(pc, dc, start, Skip: true));
                segments.Add(new(pc, dc, long.Parse(landed.Groups[1].Value, CultureInfo.InvariantCulture)));
            }
            else if (press.Note.Contains("早送り", StringComparison.Ordinal)) return null;   // 着いた点が分からない
            else segments.Add(new(pc, dc, start));
        }
        return segments.Count == 0 ? null : segments;
    }

    public static string SegmentsText(IEnumerable<As100201JudgeSegment> segments) =>
        string.Join(",", segments.Select(s => (s.Skip ? "S" : s.Pc ? "P" : "C") + (s.Dc ? "D" : "") + s.Start.ToString(CultureInfo.InvariantCulture)));

    // 使わない測定(取消した・訂正.csv で「測定を使わない」にした)のファイル。
    public static HashSet<string> UnusedFiles(IReadOnlyList<As100201LedgerRow> rows, IReadOnlyList<As100201CorrectionRow> corrections)
    {
        var unused = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var row in rows)
            if (row.Kind == As100201LedgerEventKind.Undo && row.File.Length > 0) unused.Add(row.File);
        foreach (var c in corrections)
            if (c.Kind == As100201CorrectionKind.Unused && c.TargetFile.Length > 0 && !corrections.Any(x => x.Cancels(c)))
                unused.Add(c.TargetFile);
        return unused;
    }

    // 波形異常の印(版 26、2026-12-04 人の要望と選択。SN169)。From より後、Time まで(含む)のその番号の測定は、選んだ側の選んだ値を読めないとして扱う。
    // From はその印の前の手順外の手直し(終え)の時刻(無ければ最小)。
    public sealed record WaveBadMark(string Serial, DateTime From, DateTime Time, bool Pc, bool Cr, bool Rise, bool Flow)
    {
        public bool Covers(As100201LedgerRow row) => row.SerialNumber == Serial && row.Time > From && row.Time <= Time;

        public static WaveBadMark Create(string serial, DateTime from, DateTime time, string side, string degree) => new(serial, from, time,
            Pc: side is "PC" or As100201PanelCommand.WaveBadBothSides,
            Cr: side is "CR" or As100201PanelCommand.WaveBadBothSides,
            Rise: degree is As100201PanelCommand.WaveBadRiseDegree or As100201PanelCommand.WaveBadBothDegree,
            Flow: degree is As100201PanelCommand.WaveBadFlowDegree or As100201PanelCommand.WaveBadBothDegree);
    }

    // 台帳の波形異常の行(Tab5 の取消で取り消したもの・訂正で印を消したものを除く)と、訂正で後から足した波形異常(押し忘れ。側は「方向」の列)。
    public static List<WaveBadMark> WaveBadMarks(IReadOnlyList<As100201LedgerRow> rows, IReadOnlyList<As100201CorrectionRow> corrections)
    {
        bool Active(As100201CorrectionRow c) => !corrections.Any(x => x.Cancels(c));
        var lastReworkDone = new Dictionary<string, DateTime>(StringComparer.Ordinal);
        var found = new List<(As100201LedgerRow Row, DateTime From)>();
        foreach (var row in rows)
        {
            if (row.Operation == As100201PanelCommand.ReworkText && row.Kind == As100201LedgerEventKind.Operation &&
                row.Degree == As100201PanelCommand.ReworkDoneDegree)
                lastReworkDone[row.SerialNumber] = row.Time;
            if (row.Operation != As100201PanelCommand.WaveBadText) continue;
            if (row.Kind == As100201LedgerEventKind.Operation)
                found.Add((row, lastReworkDone.GetValueOrDefault(row.SerialNumber, DateTime.MinValue)));
            else if (row.Kind == As100201LedgerEventKind.Undo)
            {
                int index = found.FindLastIndex(f => f.Row.SerialNumber == row.SerialNumber);
                if (index >= 0) found.RemoveAt(index);
            }
        }
        var marks = found
            .Where(f => !corrections.Any(c => c.Kind == As100201CorrectionKind.Unused && c.Targets(f.Row) && Active(c)))
            .Select(f => WaveBadMark.Create(f.Row.SerialNumber, f.From, f.Row.Time, f.Row.Side, f.Row.Degree))
            .ToList();
        foreach (var c in corrections)
        {
            if (c.Kind != As100201CorrectionKind.Missed || c.Operation != As100201PanelCommand.WaveBadText || !Active(c)) continue;
            DateTime from = rows.Where(r => r.SerialNumber == c.SerialNumber && r.Kind == As100201LedgerEventKind.Operation &&
                    r.Operation == As100201PanelCommand.ReworkText && r.Degree == As100201PanelCommand.ReworkDoneDegree && r.Time <= c.TargetTime)
                .Select(r => r.Time).DefaultIfEmpty(DateTime.MinValue).Max();
            marks.Add(WaveBadMark.Create(c.SerialNumber, from, c.TargetTime, c.Direction, c.Degree));
        }
        return marks;
    }

    // 波形異常の印に当たる測定の値から、選んだ側の選んだ値を外す(版 26)。
    public static MeasurementValues MaskWaveBad(MeasurementValues values, As100201LedgerRow row, IReadOnlyList<WaveBadMark> marks)
    {
        foreach (var mark in marks)
        {
            if (!mark.Covers(row)) continue;
            values = values with
            {
                Pc = mark.Pc ? Mask(values.Pc, mark) : values.Pc,
                Cr = mark.Cr ? Mask(values.Cr, mark) : values.Cr
            };
        }
        return values;

        static As100201AdviceReading? Mask(As100201AdviceReading? reading, WaveBadMark mark) => reading is null ? null :
            reading with
            {
                Rise = mark.Rise ? null : reading.Rise,
                Flow = mark.Flow ? null : reading.Flow,
                FlowProblem = mark.Flow ? null : reading.FlowProblem,
                Peak = mark.Flow ? null : reading.Peak
            };
    }

    // 台帳をなぞって数える。readValues は測定の行のファイル(台帳の書き方)と区間から値を返す(読めなければ null)。
    // 2026-12-04 追加: 完了までの操作の回数(予測)と、減磁の前後の向き(減磁の傾向)も数える。
    public static As100201AdviceExamples Build(IReadOnlyList<As100201LedgerRow> rows, IReadOnlyList<As100201CorrectionRow> corrections,
        Func<string, IReadOnlyList<As100201JudgeSegment>, MeasurementValues?> readValues, As100201AdviceSettings settings,
        Action<string, As100201AdviceDecision, string>? observe = null)
    {
        var examples = new As100201AdviceExamples();
        var unused = UnusedFiles(rows, corrections);
        var waveBad = WaveBadMarks(rows, corrections);   // 版 26
        var states = new Dictionary<string, As100201AdviceState>(StringComparer.Ordinal);
        var presses = new Dictionary<string, List<As100201LedgerRow>>(StringComparer.Ordinal);
        var pending = new Dictionary<string, (As100201AdviceDecision Decision, string Key, OperationEvent Event, As100201AdviceState Before)>(StringComparer.Ordinal);
        // 番号ごとの、完了までの調整操作の並び(完了したときに「このあと何回」を数える)。
        var events = new Dictionary<string, List<OperationEvent>>(StringComparer.Ordinal);
        // しっかり減磁のあと、次の測定を待っている(前の値)。次の調整操作が先に来たら捨てる。
        var demagWaiting = new Dictionary<string, As100201AdviceState>(StringComparer.Ordinal);
        void Count(string serial, As100201AdviceDecision decision, string label)
        {
            examples.Add(decision.Scene, label);
            observe?.Invoke(serial, decision, label);
        }
        OperationEvent NewEvent(string serial, As100201AdviceScene scene, string? label)
        {
            if (!events.TryGetValue(serial, out var list)) events[serial] = list = [];
            var e = new OperationEvent(scene) { Label = label };
            list.Add(e);
            return e;
        }
        foreach (var row in rows)
        {
            string serial = row.SerialNumber;
            if (serial.Length == 0) continue;
            var state = states.GetValueOrDefault(serial) ?? As100201AdviceState.Empty;
            switch (row.Kind)
            {
                case As100201LedgerEventKind.SerialSet:
                    // 番号を決め直したら、アプリと同じく最初から(続きでも、前の値は持ち越さない)。
                    // 新しく始めた番号は、前の途中の操作の並びも捨てる(続きなら持ち越す)。
                    states[serial] = As100201AdviceState.Empty;
                    presses.Remove(serial);
                    pending.Remove(serial);
                    demagWaiting.Remove(serial);
                    if (row.Note.StartsWith("新規", StringComparison.Ordinal)) events.Remove(serial);
                    continue;
                case As100201LedgerEventKind.Pressed:
                    if (!presses.TryGetValue(serial, out var list)) presses[serial] = list = [];
                    list.Add(row);
                    continue;
                case As100201LedgerEventKind.Measurement:
                {
                    var pressed = presses.GetValueOrDefault(serial) ?? [];
                    presses.Remove(serial);
                    if (row.File.Length == 0 || unused.Contains(row.File) || row.Note.Contains(As100201LearningSession.ReworkingNote, StringComparison.Ordinal))
                        continue;
                    var segments = SegmentsOf(pressed);
                    if (segments is null) continue;
                    var values = readValues(row.File, segments);
                    if (values is null) continue;
                    values = MaskWaveBad(values, row, waveBad);   // 版 26: 波形異常の印より前の、選んだ側の選んだ値は使わない
                    if (values.Pc is not null) state = state.Merge(true, values.Pc);
                    if (values.Cr is not null) state = state.Merge(false, values.Cr);
                    states[serial] = state;
                    if (demagWaiting.Remove(serial, out var beforeDemag)) examples.AddDemag(beforeDemag, state);
                    continue;
                }
                case As100201LedgerEventKind.Undo:
                    // 合わせ始めの取消(ノズルの「戻る」など)は数えない。
                    if (pending.TryGetValue(serial, out var p) && p.Key == row.Operation)
                    {
                        pending.Remove(serial);
                        events.GetValueOrDefault(serial)?.Remove(p.Event);
                    }
                    continue;
            }
            string? key = As100201Advice.OperationKey(row);
            if (key is null) continue;
            if (As100201Advice.IsOperationStart(row))
            {
                var decision = As100201Advice.Decide(state, settings);
                demagWaiting.Remove(serial);
                if (key == As100201Advice.KeyDone)
                {
                    Count(serial, decision, key);
                    // 完了。この番号の操作ごとに「このあと何回の調整操作で完了したか」を数える。
                    if (events.Remove(serial, out var done))
                    {
                        var counted = done.Where(e => e.Label is not null).ToList();
                        for (int i = 0; i < counted.Count; i++) examples.AddOutcome(counted[i].Scene, counted[i].Label!, counted.Count - 1 - i);
                    }
                    continue;
                }
                bool aligning = key is As100201Advice.KeyNozzleP or As100201Advice.KeyNozzleR ||
                                (key == As100201Advice.KeyDemag && row.Degree == "ちょんちょん");
                if (aligning) pending[serial] = (decision, key, NewEvent(serial, decision.Scene, null), state);
                else
                {
                    string label = As100201Advice.ActionLabel(key, row.Direction);
                    Count(serial, decision, label);
                    NewEvent(serial, decision.Scene, label);
                    // しっかり減磁は、次の測定の値と比べる(その前に次の操作が来たら比べない)。
                    if (key == As100201Advice.KeyDemag) demagWaiting[serial] = state;
                }
                states[serial] = state.AfterOperation(key);
                continue;
            }
            // 合わせ終わり(合わせた・見ただけ・合わせられない)。合わせ始めの時点の場面で数える。
            if (pending.TryGetValue(serial, out var open) && open.Key == key)
            {
                pending.Remove(serial);
                string label = EndLabel(key, row.Note);
                Count(serial, open.Decision, label);
                open.Event.Label = label;
                // ちょんちょんは、合わせ始めの前の値と、合わせている間に測った値を比べる(見ただけは無い)。
                if (key == As100201Advice.KeyDemag) examples.AddDemag(open.Before, state);
            }
        }
        return examples;
    }

    private sealed class OperationEvent(As100201AdviceScene scene)
    {
        public As100201AdviceScene Scene { get; } = scene;
        public string? Label { get; set; }
    }

    // 合わせ終わりの行から、数える操作の名前(「見ただけ」は動かしていないので分ける)。
    public static string EndLabel(string key, string note) =>
        note.StartsWith("見ただけ", StringComparison.Ordinal) ? key + "（見ただけ）"
        : note.StartsWith("合わせられない", StringComparison.Ordinal) ? key + "（合わせられない）"
        : key;

    // ---- 覚えておくファイル(学習データ\学習の結果\指示の元.csv。2026-12-04 までは学習データの直下) ----

    public static Dictionary<string, MeasurementValues> LoadCache(string path)
    {
        var cache = new Dictionary<string, MeasurementValues>(StringComparer.OrdinalIgnoreCase);
        if (!File.Exists(path)) return cache;
        string text;
        try { text = File.ReadAllText(path, Encoding.UTF8); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return cache; }
        var lines = As100201LedgerRow.ParseCsv(text);
        if (lines.Count == 0 || string.Join(",", lines[0]).TrimStart('﻿') != string.Join(",", CacheColumns)) return cache;
        foreach (var f in lines.Skip(1))
        {
            if (f.Count != CacheColumns.Length || f[2] != ReaderVersion) continue;
            static double? D(string s) => double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out double v) ? v : null;
            static string? S(string s) => s.Length == 0 ? null : s;
            As100201AdviceReading? Side(int i) => f[i] == "-" ? null : new(D(f[i]), D(f[i + 1]), S(f[i + 2])) { Peak = D(f[i + 3]) };
            cache[CacheKey(f[0], f[1])] = new(Side(3), Side(7), S(f[11]));
        }
        return cache;
    }

    public static void SaveCache(string path, IReadOnlyDictionary<string, MeasurementValues> cache)
    {
        var text = new StringBuilder();
        text.Append(string.Join(",", CacheColumns)).Append("\r\n");
        foreach (var (key, v) in cache.OrderBy(p => p.Key, StringComparer.Ordinal))
        {
            int bar = key.IndexOf('|');
            static string D(double? x) => x?.ToString("R", CultureInfo.InvariantCulture) ?? "";
            static IEnumerable<string> Side(As100201AdviceReading? r) =>
                r is null ? ["-", "", "", ""] : [D(r.Rise), D(r.Flow), r.FlowProblem ?? "", D(r.Peak)];
            var fields = new[] { key[..bar], key[(bar + 1)..], ReaderVersion }.Concat(Side(v.Pc)).Concat(Side(v.Cr)).Append(v.Problem ?? "");
            text.Append(string.Join(",", fields.Select(As100201LedgerRow.Quote))).Append("\r\n");
        }
        string? folder = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(folder)) Directory.CreateDirectory(folder);
        string temp = path + ".tmp";
        File.WriteAllText(temp, text.ToString(), new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
        File.Move(temp, path, overwrite: true);
    }

    public static string CacheKey(string file, string segments) => file + "|" + segments;

    // 学習データのフォルダーから作る(起動時に裏で)。読み直した数を newlyRead に返す。
    public static As100201AdviceExamples BuildFromFolder(string saveDirectory, IReadOnlyList<As100201LedgerRow> rows,
        IReadOnlyList<As100201CorrectionRow> corrections, As100201JudgeSettings judge, As100201AdviceSettings settings,
        out int newlyRead, CancellationToken cancel)
    {
        string cachePath = As100201LearningResults.PathOf(saveDirectory, CacheFileName);   // 学習データ\学習の結果\(2026-12-04)
        var cache = LoadCache(cachePath);
        int read = 0;
        MeasurementValues? ReadValues(string file, IReadOnlyList<As100201JudgeSegment> segments)
        {
            cancel.ThrowIfCancellationRequested();
            string key = CacheKey(file, SegmentsText(segments));
            if (cache.TryGetValue(key, out var known)) return known.Problem is null ? known : null;
            MeasurementValues values;
            try
            {
                var (pc, cr) = As100201Judgement.ReadAdviceXdt(Path.Combine(saveDirectory, file), segments, judge);
                values = new(pc, cr);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or FormatException or ArgumentException or KeyNotFoundException or InvalidOperationException)
            {
                values = new(null, null, ex.Message.Replace("\r", " ").Replace("\n", " "));
            }
            cache[key] = values;
            read++;
            return values.Problem is null ? values : null;
        }
        var examples = Build(rows, corrections, ReadValues, settings);
        newlyRead = read;
        if (read > 0)
        {
            try { SaveCache(cachePath, cache); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
        return examples;
    }
}
