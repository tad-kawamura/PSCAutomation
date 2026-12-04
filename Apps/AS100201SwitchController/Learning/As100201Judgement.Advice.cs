namespace PSCAutomation.Apps.AS100201SwitchController;

// 次の操作の指示(SPEC_次の操作の指示.md、2026-12-04 承認)に使う値の読み取り。
// 判定ボタンと同じ読み方(区間・段差・測り始めの SkipSeconds・早送りの途中は読まない)で、1 つの側の
// 立ち上がり(行き)と ±30 mA の流量を数で返す。判定(〇×)はしない。
// Peak(2026-12-04 追加)は、流量を読んだ区間の中の最大の流量。Peak − Flow が上の方のはね上がり(オーバーシュート)の目安。
internal sealed record As100201AdviceReading(double? Rise, double? Flow, string? FlowProblem)
{
    public static readonly As100201AdviceReading None = new(null, null, null);

    public double? Peak { get; init; }
}

internal static partial class As100201Judgement
{
    // 保存した xdt を読んで、PC・CR の値を返す(過去の例を作るとき)。その側の区間が無ければ null。
    public static (As100201AdviceReading? Pc, As100201AdviceReading? Cr) ReadAdviceXdt(string path,
        IReadOnlyList<As100201JudgeSegment> segments, As100201JudgeSettings settings)
    {
        var (current, flow, interval) = LoadXdt(path);
        return (ReadAdviceSide(current, flow, interval, segments, true, settings), ReadAdviceSide(current, flow, interval, segments, false, settings));
    }

    // その側の区間(DC は除く)の中で、いちばん後に読めた立ち上がり(行き)と流量。
    // 流量は、読めた区間のうち最後の区間の、最後の 2 つ(行き・帰り)の平均。区間がなければ null(測っていない)。
    // 流量がどれもしきい値未満なら FlowProblem に「流量なし」(流路が反対側)。
    public static As100201AdviceReading? ReadAdviceSide(IReadOnlyList<double> current, IReadOnlyList<double> flow, double intervalSeconds,
        IReadOnlyList<As100201JudgeSegment> segments, bool pc, As100201JudgeSettings settings)
    {
        if (intervalSeconds <= 0) return null;
        var ranges = BuildRanges(current, flow, intervalSeconds, segments, settings).Where(r => r.Pc == pc && !r.Dc).ToList();
        if (ranges.Count == 0) return null;
        double sign = pc ? 1 : -1;
        double? rise = null;
        List<double>? lastFlows = null;
        double? peak = null;
        foreach (var (_, _, from, to) in ranges)
        {
            rise = RiseGoing(current, flow, from, to, pc, settings) ?? rise;
            var values = Crossings(current, flow, from, to, pc, settings).Select(e => e.Flow).ToList();
            if (values.Count == 0) continue;
            lastFlows = values;
            // その側の電流の向き(PC は +、CR は −)の所の最大の流量。
            double max = double.MinValue;
            for (int i = from; i < to; i++)
                if (sign * current[i] > 0 && flow[i] > max) max = flow[i];
            peak = max == double.MinValue ? null : max;
        }
        if (lastFlows is null) return new(rise, null, null);
        if (lastFlows.All(v => v < settings.NoFlowLimit)) return new(rise, null, NoFlow);
        var recent = lastFlows.Skip(Math.Max(0, lastFlows.Count - 2)).ToList();
        return new(rise, recent.Average(), null) { Peak = peak };
    }
}
