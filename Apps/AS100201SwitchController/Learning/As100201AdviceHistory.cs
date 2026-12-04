using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace PSCAutomation.Apps.AS100201SwitchController;

// 次の操作の指示の「過去の似た場面」(SPEC_次の操作の指示.md、2026-12-04 承認)。
// 台帳(と訂正.csv)を頭からなぞり、アプリが今するのと同じ決め方で、各調整操作の始めの時点の場面を出して、
// そのとき熟練者が実際にした操作を場面ごとに数える。測定の値は保存した xdt を判定と同じ読み方で読む。
// xdt の読み取りは時間がかかるので、学習データ\指示の元.csv に覚えておき、次からは新しい測定の分だけ読む。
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
}

internal static class As100201AdviceHistory
{
    public const string CacheFileName = "指示の元.csv";
    // 読み方を変えたら上げる(覚えた値を読み直す)。
    public const string ReaderVersion = "1";
    private static readonly string[] CacheColumns =
        ["ファイル", "区間", "読み方", "PC 立ち上がり", "PC 流量", "PC 流量の問題", "CR 立ち上がり", "CR 流量", "CR 流量の問題", "読めない理由"];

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

    // 台帳をなぞって数える。readValues は測定の行のファイル(台帳の書き方)と区間から値を返す(読めなければ null)。
    public static As100201AdviceExamples Build(IReadOnlyList<As100201LedgerRow> rows, IReadOnlyList<As100201CorrectionRow> corrections,
        Func<string, IReadOnlyList<As100201JudgeSegment>, MeasurementValues?> readValues, As100201AdviceSettings settings,
        Action<string, As100201AdviceDecision, string>? observe = null)
    {
        var examples = new As100201AdviceExamples();
        var unused = UnusedFiles(rows, corrections);
        var states = new Dictionary<string, As100201AdviceState>(StringComparer.Ordinal);
        var presses = new Dictionary<string, List<As100201LedgerRow>>(StringComparer.Ordinal);
        var pending = new Dictionary<string, (As100201AdviceDecision Decision, string Key)>(StringComparer.Ordinal);
        void Count(string serial, As100201AdviceDecision decision, string label)
        {
            examples.Add(decision.Scene, label);
            observe?.Invoke(serial, decision, label);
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
                    states[serial] = As100201AdviceState.Empty;
                    presses.Remove(serial);
                    pending.Remove(serial);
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
                    if (values.Pc is not null) state = state.Merge(true, values.Pc);
                    if (values.Cr is not null) state = state.Merge(false, values.Cr);
                    states[serial] = state;
                    continue;
                }
                case As100201LedgerEventKind.Undo:
                    // 合わせ始めの取消(ノズルの「戻る」など)は数えない。
                    if (pending.TryGetValue(serial, out var p) && p.Key == row.Operation) pending.Remove(serial);
                    continue;
            }
            string? key = As100201Advice.OperationKey(row);
            if (key is null) continue;
            if (As100201Advice.IsOperationStart(row))
            {
                var decision = As100201Advice.Decide(state, settings);
                bool aligning = key is As100201Advice.KeyNozzleP or As100201Advice.KeyNozzleR ||
                                (key == As100201Advice.KeyDemag && row.Degree == "ちょんちょん");
                if (aligning) pending[serial] = (decision, key);
                else Count(serial, decision, As100201Advice.ActionLabel(key, row.Direction));
                states[serial] = state.AfterOperation(key);
                continue;
            }
            // 合わせ終わり(合わせた・見ただけ・合わせられない)。合わせ始めの時点の場面で数える。
            if (pending.TryGetValue(serial, out var open) && open.Key == key)
            {
                pending.Remove(serial);
                Count(serial, open.Decision, EndLabel(key, row.Note));
            }
        }
        return examples;
    }

    // 合わせ終わりの行から、数える操作の名前(「見ただけ」は動かしていないので分ける)。
    public static string EndLabel(string key, string note) =>
        note.StartsWith("見ただけ", StringComparison.Ordinal) ? key + "（見ただけ）"
        : note.StartsWith("合わせられない", StringComparison.Ordinal) ? key + "（合わせられない）"
        : key;

    // ---- 覚えておくファイル(学習データ\指示の元.csv) ----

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
            As100201AdviceReading? Side(int i) => f[i] == "-" ? null : new(D(f[i]), D(f[i + 1]), S(f[i + 2]));
            cache[CacheKey(f[0], f[1])] = new(Side(3), Side(6), S(f[9]));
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
                r is null ? ["-", "", ""] : [D(r.Rise), D(r.Flow), r.FlowProblem ?? ""];
            var fields = new[] { key[..bar], key[(bar + 1)..], ReaderVersion }.Concat(Side(v.Pc)).Concat(Side(v.Cr)).Append(v.Problem ?? "");
            text.Append(string.Join(",", fields.Select(As100201LedgerRow.Quote))).Append("\r\n");
        }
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
        string cachePath = Path.Combine(saveDirectory, CacheFileName);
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
