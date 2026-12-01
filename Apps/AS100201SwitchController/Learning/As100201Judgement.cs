using System.Globalization;

namespace PSCAutomation.Apps.AS100201SwitchController;

// 判定ボタン(版 13、2026-12-01 人の要望と回答。SPEC_調整操作の記録.md「版 13 の変更」)の値。
// 合格範囲・しきい値は結果の Excel の雛形(20250902_盲栓_SN154_AS100-203_測定データ.xlsx)の式から写した。雛形の式が変わったら直す。
// 判定は人が完了を押すための目安で、正式な判定は今までどおり結果の Excel。
internal sealed record As100201JudgeSettings
{
    // 立ち上がり判定: 流量がしきい値を超えた点の 6 点前の電流(Excel と同じ読み方。人の決定)。
    public double PcRiseThreshold { get; init; } = 0.132;
    public double CrRiseThreshold { get; init; } = 0.143;
    public int RiseOffsetPoints { get; init; } = 6;
    public double PcRiseMin { get; init; } = 3.5;
    public double PcRiseMax { get; init; } = 4.8;
    public double CrRiseMin { get; init; } = 9.5;
    public double CrRiseMax { get; init; } = 10.8;
    // 定格流量判定: PC は +30 mA、CR は −30 mA を通るときの流量(Excel は最大値だが、アプリはちょうど ±30 mA で見る。人の決定)。
    public double RatedCurrent { get; init; } = 30;
    public double PcRatedMin { get; init; } = 3.5;
    public double PcRatedMax { get; init; } = 5.3;
    public double CrRatedMin { get; init; } = 4.6;
    public double CrRatedMax { get; init; } = 6.4;
    // 測り始めの 1 秒はありえない値が入るので読まない(SN158 で見えた)。
    public double SkipSeconds { get; init; } = 1;
    // ±30 mA でもこれ未満なら「流量なし」(電磁弁が反対側の流路のまま。流路は人が手で切り替えている)。
    public double NoFlowLimit { get; init; } = 0.2;
    // 電流が 1 点でこれより大きく動いた所(位相の出し直し・出力 OFF の段差)は ±30 mA を通ったと見なさない。三角波は 1 点 約 0.024 mA。
    public double MaxStep { get; init; } = 1.0;
    // ±30 mA を出てからこの点数のうちに戻ったら、雑音で出入りしただけと見て 1 回にまとめる。
    public int MergePoints { get; init; } = 30;
    // 立ち上がりは、その前のこの点数のあいだ流量が閉じていて、電流がなめらか(1 点 CalmStep 以下)な所だけ読む
    // (位相を出し直した直後は、電流が跳んだあと流量が遅れて上がるので、誤った電流を読まないため)。
    public int CalmPoints { get; init; } = 100;
    public double CalmStep { get; init; } = 0.3;
    // DC±5V の区間は、押してからこの秒数を除いた流量の平均。
    public double DcSettleSeconds { get; init; } = 1;
}

internal enum As100201JudgeMark { Pass, Fail, None }

// 1 項目の結果。Text は値(例「3.66 / 3.70 L/min」)か、判定しない理由(例「測っていない」)。
internal sealed record As100201JudgeItem(As100201JudgeMark Mark, string Text)
{
    public string MarkText => Mark switch { As100201JudgeMark.Pass => "〇", As100201JudgeMark.Fail => "×", _ => "―" };
    public char MarkCode => Mark switch { As100201JudgeMark.Pass => 'O', As100201JudgeMark.Fail => 'X', _ => 'N' };
    public string Describe() => Mark == As100201JudgeMark.None ? $"―（{Text}）" : $"{Text} {MarkText}";
}

internal sealed record As100201JudgeResult(As100201JudgeItem PcRise, As100201JudgeItem PcRated, As100201JudgeItem CrRise, As100201JudgeItem CrRated,
    As100201JudgeSettings Settings)
{
    public const string PanelPrefix = "JUDGE:";

    // 合格範囲の説明(Tab5 の結果の画面の下に出す)。
    public string PcRangeText => string.Create(CultureInfo.InvariantCulture,
        $"PC 立ち上がり {Settings.PcRiseMin}〜{Settings.PcRiseMax}mA・定格 {Settings.PcRatedMin}〜{Settings.PcRatedMax}L/min（+{Settings.RatedCurrent}mA）");
    public string CrRangeText => string.Create(CultureInfo.InvariantCulture,
        $"CR 立ち上がり {Settings.CrRiseMin}〜{Settings.CrRiseMax}mA・定格 {Settings.CrRatedMin}〜{Settings.CrRatedMax}L/min（-{Settings.RatedCurrent}mA）");

    // Tab5 へ送る行(版 13)。JUDGE:<PC 立ち上がり>;<PC 定格>;<CR 立ち上がり>;<CR 定格>;<PC の範囲>;<CR の範囲>。
    // 項目は <O|X|N>|<文>(O 合格・X 不合格・N 判定しない)。文には ; と | を入れない。
    public string PanelLine() => PanelPrefix + string.Join(";",
        Item(PcRise), Item(PcRated), Item(CrRise), Item(CrRated), Clean(PcRangeText), Clean(CrRangeText));

    private static string Item(As100201JudgeItem item) => item.MarkCode + "|" + Clean(item.Text);
    private static string Clean(string text) => text.Replace(";", "、").Replace("|", "/").Replace("\n", " ").Replace("\r", "");

    // 台帳の備考(人の決定: 値と〇×も書く)。
    public string LedgerNote() =>
        $"PC 立ち上がり {PcRise.Describe()}、PC 定格 {PcRated.Describe()}、CR 立ち上がり {CrRise.Describe()}、CR 定格 {CrRated.Describe()}";

    // 判定できた項目が 1 つも無い。
    public bool Empty => new[] { PcRise, PcRated, CrRise, CrRated }.All(i => i.Mark == As100201JudgeMark.None);
}

// 1 本の xdt の中の区間(版 8 から PC と CR が混ざる)。Start は xdt の何点目から(0 始まり。台帳の「押した」行の点数)。
internal readonly record struct As100201JudgeSegment(bool Pc, bool Dc, long Start);

// 判定の計算(機器なしで確かめられるよう、電流と流量の配列だけを受け取る)。
internal static class As100201Judgement
{
    public const string NotMeasured = "測っていない";
    public const string NotReached = "30mA まで届いていない";
    public const string NoFlow = "流量なし（流路の切り替え?）";
    public const string RiseNotFound = "立ち上がりを測っていない";
    // 雛形の CH(完成データ.md): CH2 電流モニタ(mA)、CH5 流量(L/min)。
    public const int CurrentChannel = 2;
    public const int FlowChannel = 5;

    // 保存した xdt を読んで判定する。
    public static As100201JudgeResult JudgeXdt(string path, IReadOnlyList<As100201JudgeSegment> segments, As100201JudgeSettings settings)
    {
        var file = PSCAutomation.Wrappers.LoggerFiles.XdtFile.Load(path);
        double interval = file.SampleInterval?.TotalSeconds is double seconds && seconds > 0 ? seconds : 0.01;
        return Judge(file.GetChannel(CurrentChannel).ReadProcessedValues(), file.GetChannel(FlowChannel).ReadProcessedValues(),
            interval, segments, settings);
    }

    // 区間の書き方(確かめる道具用): 「P0,C742」「PD0」のように、P(PC)/ C(CR)、DC なら D、xdt の何点目から。
    public static List<As100201JudgeSegment> ParseSegments(string text) =>
        text.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(part =>
        {
            bool pc = part[0] switch { 'P' => true, 'C' => false, _ => throw new FormatException("区間は P か C で始めます: " + part) };
            bool dc = part.Length > 1 && part[1] == 'D';
            return new As100201JudgeSegment(pc, dc, long.Parse(part[(dc ? 2 : 1)..], CultureInfo.InvariantCulture));
        }).ToList();

    public static As100201JudgeResult Judge(IReadOnlyList<double> current, IReadOnlyList<double> flow, double intervalSeconds,
        IReadOnlyList<As100201JudgeSegment> segments, As100201JudgeSettings settings)
    {
        int count = Math.Min(current.Count, flow.Count);
        int skip = (int)Math.Ceiling(settings.SkipSeconds / intervalSeconds);
        var ordered = segments.OrderBy(s => s.Start).ToList();
        var ranges = new List<(bool Pc, bool Dc, int From, int To)>();
        for (int k = 0; k < ordered.Count; k++)
        {
            int from = (int)Math.Clamp(ordered[k].Start, 0, count);
            int to = k + 1 < ordered.Count ? (int)Math.Clamp(ordered[k + 1].Start, 0, count) : count;
            from = Math.Max(from, skip);
            if (to - from >= 2) ranges.Add((ordered[k].Pc, ordered[k].Dc, from, to));
        }
        As100201JudgeItem Rise(bool pc) => JudgeRise(current, flow, ranges.Where(r => r.Pc == pc && !r.Dc).Select(r => (r.From, r.To)).ToList(),
            ranges.Any(r => r.Pc == pc), pc, settings);
        As100201JudgeItem Rated(bool pc) => JudgeRated(current, flow, ranges.Where(r => r.Pc == pc).Select(r => (r.Dc, r.From, r.To)).ToList(),
            pc, intervalSeconds, settings);
        return new As100201JudgeResult(Rise(true), Rated(true), Rise(false), Rated(false), settings);
    }

    // 定格流量: その側の区間で ±30 mA を通る所(行き・帰り)の流量。DC は区間の流量の平均。
    private static As100201JudgeItem JudgeRated(IReadOnlyList<double> current, IReadOnlyList<double> flow,
        List<(bool Dc, int From, int To)> ranges, bool pc, double interval, As100201JudgeSettings s)
    {
        if (ranges.Count == 0) return new(As100201JudgeMark.None, NotMeasured);
        double sign = pc ? 1 : -1;
        double target = sign * s.RatedCurrent;
        var values = new List<double>();
        foreach (var (dc, from, to) in ranges)
        {
            if (dc)
            {
                int settle = from + (int)Math.Ceiling(s.DcSettleSeconds / interval);
                if (to - settle >= 10) values.Add(Enumerable.Range(settle, to - settle).Average(i => flow[i]));
                continue;
            }
            // 出入りの印(入る = +1、出る = -1)と、そのときの流量。段差のある所は読まない。
            var events = new List<(int Index, int Kind, double Flow)>();
            for (int i = from + 1; i < to; i++)
            {
                bool before = sign * current[i - 1] >= s.RatedCurrent, now = sign * current[i] >= s.RatedCurrent;
                if (before == now) continue;
                if (Math.Abs(current[i] - current[i - 1]) > s.MaxStep) continue;
                double r = (target - current[i - 1]) / (current[i] - current[i - 1]);
                events.Add((i, now ? 1 : -1, flow[i - 1] + r * (flow[i] - flow[i - 1])));
            }
            // 出てすぐ入り直したものは、雑音で出入りしただけ。両方とも捨てる。
            for (int k = events.Count - 2; k >= 0; k--)
            {
                if (k + 1 < events.Count && events[k].Kind == -1 && events[k + 1].Kind == 1 &&
                    events[k + 1].Index - events[k].Index < s.MergePoints)
                {
                    events.RemoveAt(k + 1);
                    events.RemoveAt(k);
                }
            }
            values.AddRange(events.Select(e => e.Flow));
        }
        if (values.Count == 0) return new(As100201JudgeMark.None, NotReached);
        if (values.All(v => v < s.NoFlowLimit)) return new(As100201JudgeMark.None, NoFlow);
        double min = pc ? s.PcRatedMin : s.CrRatedMin, max = pc ? s.PcRatedMax : s.CrRatedMax;
        bool pass = values.All(v => v >= min && v <= max);
        string text = string.Join(" / ", values.Select(v => v.ToString("0.00", CultureInfo.InvariantCulture))) + " L/min";
        return new(pass ? As100201JudgeMark.Pass : As100201JudgeMark.Fail, text);
    }

    // 立ち上がり: PC は電流が上がっていく所、CR は下がっていく所で、流量がしきい値を超えた点の 6 点前の電流(符号はそのまま)。
    // CR は +30 mA から下がっていく途中の +9.5 mA あたりで流れ始める(SN158 の結果の Excel と xdt で確かめた。2026-12-01)。
    // 区間の中に何回かあれば最後のもの。超える前の CalmPoints 点は流量が閉じていて、電流がなめらかなことを確かめる。
    private static As100201JudgeItem JudgeRise(IReadOnlyList<double> current, IReadOnlyList<double> flow,
        List<(int From, int To)> ranges, bool sideMeasured, bool pc, As100201JudgeSettings s)
    {
        if (!sideMeasured) return new(As100201JudgeMark.None, NotMeasured);
        double sign = pc ? 1 : -1;
        double threshold = pc ? s.PcRiseThreshold : s.CrRiseThreshold;
        double? found = null;
        foreach (var (from, to) in ranges)
        {
            for (int i = from + s.CalmPoints; i < to; i++)
            {
                if (!(flow[i - 1] < threshold && flow[i] >= threshold)) continue;
                if (sign * (current[i] - current[i - s.CalmPoints]) <= 0) continue;
                bool calm = true;
                for (int j = i - s.CalmPoints + 1; j < i && calm; j++)
                    calm = Math.Abs(current[j] - current[j - 1]) <= s.CalmStep && flow[j - 1] < threshold;
                if (!calm) continue;
                // Excel は「しきい値以上で一番小さい流量」の点(同じ値なら先の点)を選ぶ(MIN(IF(…>=0.132…)) と MATCH)。
                // 超えた直後の CalmPoints 点の中で同じ選び方をする(SN158 の CR は、最初に超えた点 0.154 の次の 0.153 を選んでいた)。
                int pick = i;
                for (int j = i + 1; j < Math.Min(to, i + s.CalmPoints); j++)
                    if (flow[j] >= threshold && flow[j] < flow[pick]) pick = j;
                int read = pick - s.RiseOffsetPoints;
                if (read < from) continue;
                found = current[read];
            }
        }
        if (found is not double value) return new(As100201JudgeMark.None, RiseNotFound);
        double min = pc ? s.PcRiseMin : s.CrRiseMin, max = pc ? s.PcRiseMax : s.CrRiseMax;
        bool pass = value >= min && value <= max;
        return new(pass ? As100201JudgeMark.Pass : As100201JudgeMark.Fail, value.ToString("0.00", CultureInfo.InvariantCulture) + " mA");
    }
}
