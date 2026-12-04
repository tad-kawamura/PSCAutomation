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
    // PC の下限は 2026-12-03 に人の指示で 3.5 → 3.0(上限 4.8 は同じ)。結果の Excel の雛形の値とは別になった。
    public double PcRiseMin { get; init; } = 3.0;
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
    // 区間の始め(測り始めは SkipSeconds のあと)から CalmPoints 点たたないうちに流れ始めたとき(2026-12-04、人の承認)は、
    // 前の ShortCalmPoints 点だけを見て読む。その間に流量が ShortCalmDrop より下がっていないこと(前に流れていた流量が減っていく所を
    // 読まない)と、区間の始めからそこまで電流に MaxStep を超える段差が無いこと(跳ばした段差のあとを読まない)を足して確かめる。
    // PC 0°・CR 140° から測ると約 1.4 秒で流れ始め、CalmPoints だけでは読めなかった(SN163・SN165)。
    public int ShortCalmPoints { get; init; } = 30;
    public double ShortCalmDrop { get; init; } = 0.02;
    // 立ち上がりの帰り(2026-12-03)は、下回る前の CalmPoints 点と下回ったあとの数点で、流量が 1 点でこれより大きく動いた所を読まない
    // (人が流路を手で切り替えると、+25 mA でも流量が 1 点で 3 L/min → 0 に落ちる。SN161 で見えた。弁が閉じていくときは 1 点 0.01 前後)。
    public double BackFlowStep { get; init; } = 0.3;
    public int BackAfterPoints { get; init; } = 10;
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
        $"PC 立ち上がり {Settings.PcRiseMin:0.0##}〜{Settings.PcRiseMax:0.0##}mA・定格 {Settings.PcRatedMin}〜{Settings.PcRatedMax}L/min（+{Settings.RatedCurrent}mA）");
    public string CrRangeText => string.Create(CultureInfo.InvariantCulture,
        $"CR 立ち上がり {Settings.CrRiseMin:0.0##}〜{Settings.CrRiseMax:0.0##}mA・定格 {Settings.CrRatedMin}〜{Settings.CrRatedMax}L/min（-{Settings.RatedCurrent}mA）");

    // Tab5 へ送る行(版 13)。JUDGE:<PC 立ち上がり>;<PC 定格>;<CR 立ち上がり>;<CR 定格>;<PC の範囲>;<CR の範囲>。
    // 項目は <O|X|N>|<文>(O 合格・X 不合格・N 判定しない)。文には ; と | を入れない。
    public string PanelLine() => PanelPrefix + string.Join(";",
        Item(PcRise), Item(PcRated), Item(CrRise), Item(CrRated), Clean(PcRangeText), Clean(CrRangeText));

    private static string Item(As100201JudgeItem item) => item.MarkCode + "|" + Clean(item.Text);
    // Tab5 へ送る文から、区切りに使う ; と | と改行を除く(最大流量の確認の行でも使う。版 14)。
    internal static string Clean(string text) => text.Replace(";", "、").Replace("|", "/").Replace("\n", " ").Replace("\r", "");

    // 台帳の備考(人の決定: 値と〇×も書く)。
    public string LedgerNote() =>
        $"PC 立ち上がり {PcRise.Describe()}、PC 定格 {PcRated.Describe()}、CR 立ち上がり {CrRise.Describe()}、CR 定格 {CrRated.Describe()}";

    // 判定できた項目が 1 つも無い。
    public bool Empty => new[] { PcRise, PcRated, CrRise, CrRated }.All(i => i.Mark == As100201JudgeMark.None);
}

// 完了の前の判定(版 23、2026-12-03 人の提案と選択。SPEC_調整操作の記録.md「版 23 の変更」)。
// 最後の調整操作のあとの判定を項目ごとに合わせる。同じ項目をもう一度判定したらその値に置き換え(〇のあとに×なら×)、
// 「―」(測っていない・届いていない・流量なし)の項目は前の値のまま。まだ判定していない項目は null。4 項目すべて〇で合格。
internal sealed record As100201JudgeTally(As100201JudgeItem? PcRise, As100201JudgeItem? PcRated, As100201JudgeItem? CrRise, As100201JudgeItem? CrRated)
{
    public const string PanelPrefix = "JUDGEOK:";
    public static readonly As100201JudgeTally None = new(null, null, null, null);

    public As100201JudgeTally Merge(As100201JudgeResult result) =>
        new(Pick(PcRise, result.PcRise), Pick(PcRated, result.PcRated), Pick(CrRise, result.CrRise), Pick(CrRated, result.CrRated));

    private static As100201JudgeItem? Pick(As100201JudgeItem? before, As100201JudgeItem next) =>
        next.Mark == As100201JudgeMark.None ? before : next;

    private IEnumerable<(string Name, As100201JudgeItem? Item)> Items =>
        [("PC 立ち上がり", PcRise), ("PC 定格", PcRated), ("CR 立ち上がり", CrRise), ("CR 定格", CrRated)];

    public bool Passed => Items.All(i => i.Item?.Mark == As100201JudgeMark.Pass);

    // そろっていない項目(例「PC 立ち上がり 3.40 mA ×、CR 定格 ―」)。合格なら空。
    public string MissingText => string.Join("、", Items.Where(i => i.Item?.Mark != As100201JudgeMark.Pass)
        .Select(i => i.Item is null ? $"{i.Name} ―" : $"{i.Name} {i.Item.Text} {i.Item.MarkText}"));

    // ログに出す合わせた結果(例「PC 立ち上がり 〇・定格 〇、CR 立ち上がり ―・定格 ×」)。
    public string Summary =>
        $"PC 立ち上がり {Mark(PcRise)}・定格 {Mark(PcRated)}、CR 立ち上がり {Mark(CrRise)}・定格 {Mark(CrRated)}";
    private static string Mark(As100201JudgeItem? item) => item?.MarkText ?? "―";

    // Tab5 へ送る行(版 23)。JUDGEOK:<0|1>:<そろっていない項目の文>。
    public string PanelLine() => PanelPrefix + (Passed ? "1" : "0") + ":" + As100201JudgeResult.Clean(MissingText);
}

// 最大流量の確認(画面②、版 14、2026-12-01 人の要望と決定。SPEC_調整操作の記録.md「版 14 の変更」)の「合う」の範囲。
// **暫定**(人の決定)。調整を重ねて見直すので、変わったらここを直す。±30 mA の流量の読み方は判定(As100201JudgeSettings)と同じ。
internal sealed record As100201MaxFlowSettings
{
    public double PcMatchMin { get; init; } = 3.5;
    public double PcMatchMax { get; init; } = 3.9;
    public double CrMatchMin { get; init; } = 4.6;
    public double CrMatchMax { get; init; } = 5.9;
}

// 最大流量の高い・合う・低い(版 14)。None は読めなかった(測っていない・30 mA まで届いていない・流量なし)。
internal enum As100201FlowLevel { High, Match, Low, None }

// PC か CR の 1 つ分。Text は値(例「3.66 / 3.70 L/min（平均 3.68）」)か、読めなかった理由。
internal sealed record As100201MaxFlowItem(As100201FlowLevel Level, string Text)
{
    // 読んだ流量の平均(読めなかったときは null)。Tab5 の②のボタンに短く出す(版 21)。
    public double? Average { get; init; }
    // Tab5 の②のボタンに出す短い文(版 21)。読めたら平均(例「3.68 L/min」)、読めなければ理由。
    public string ShortText => Average is double a ? a.ToString("0.00", CultureInfo.InvariantCulture) + " L/min" : Text;
    // 読めた(高い・合う・低いのどれか)。版 21 の②では、読めた側を「済み」にする。
    public bool Done => Level != As100201FlowLevel.None;
    public string LevelText => Level switch
    {
        As100201FlowLevel.High => "高い",
        As100201FlowLevel.Match => "合う",
        As100201FlowLevel.Low => "低い",
        _ => "―"
    };
    public char LevelCode => Level switch
    {
        As100201FlowLevel.High => 'H',
        As100201FlowLevel.Match => 'M',
        As100201FlowLevel.Low => 'L',
        _ => 'N'
    };
    public string Describe() => Level == As100201FlowLevel.None ? $"―（{Text}）" : $"{Text} {LevelText}";
}

internal sealed record As100201MaxFlowResult(As100201MaxFlowItem Pc, As100201MaxFlowItem Cr, As100201MaxFlowSettings Settings, double RatedCurrent)
{
    public const string PanelPrefix = "MAXFLOW:";

    public string RangeText => string.Create(CultureInfo.InvariantCulture,
        $"合う範囲（暫定） PC {Settings.PcMatchMin}〜{Settings.PcMatchMax}L/min（+{RatedCurrent}mA）・CR {Settings.CrMatchMin}〜{Settings.CrMatchMax}L/min（-{RatedCurrent}mA）");

    // Tab5 へ送る行(版 14)。MAXFLOW:<PC>;<CR>;<合う範囲>。項目は <H|M|L|N>|<文>(H 高い・M 合う・L 低い・N 読めなかった)。
    public string PanelLine() => PanelPrefix + string.Join(";", Item(Pc), Item(Cr), As100201JudgeResult.Clean(RangeText));

    private static string Item(As100201MaxFlowItem item) => item.LevelCode + "|" + As100201JudgeResult.Clean(item.Text);

    // 台帳の備考(操作「最大流量の確認」の行)。
    public string LedgerNote() => $"確認した、PC {Pc.Describe()}、CR {Cr.Describe()}";
}

// 1 本の xdt の中の区間(版 8 から PC と CR が混ざる)。Start は xdt の何点目から(0 始まり。台帳の「押した」行の点数)。
// Skip(早送り、2026-12-03)は、早送りの途中(押した点から着いた点まで)で、判定・最大流量の確認では読まない。
internal readonly record struct As100201JudgeSegment(bool Pc, bool Dc, long Start, bool Skip = false);

// 判定の計算(機器なしで確かめられるよう、電流と流量の配列だけを受け取る)。
internal static partial class As100201Judgement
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
        var (current, flow, interval) = LoadXdt(path);
        return Judge(current, flow, interval, segments, settings);
    }

    // 保存した xdt を読んで、最大流量を確かめる(版 14)。
    public static As100201MaxFlowResult CheckMaxFlowXdt(string path, IReadOnlyList<As100201JudgeSegment> segments,
        As100201JudgeSettings settings, As100201MaxFlowSettings maxFlow)
    {
        var (current, flow, interval) = LoadXdt(path);
        return CheckMaxFlow(current, flow, interval, segments, settings, maxFlow);
    }

    private static (IReadOnlyList<double> Current, IReadOnlyList<double> Flow, double Interval) LoadXdt(string path)
    {
        var file = PSCAutomation.Wrappers.LoggerFiles.XdtFile.Load(path);
        double interval = file.SampleInterval?.TotalSeconds is double seconds && seconds > 0 ? seconds : 0.01;
        return (file.GetChannel(CurrentChannel).ReadProcessedValues(), file.GetChannel(FlowChannel).ReadProcessedValues(), interval);
    }

    // 区間の書き方(確かめる道具用): 「P0,C742」「PD0」のように、P(PC)/ C(CR)、DC なら D、xdt の何点目から。
    // 早送りの途中は S(例「P0,S1000,C1210」。2026-12-03)。
    public static List<As100201JudgeSegment> ParseSegments(string text) =>
        text.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(part =>
        {
            bool pc = part[0] switch { 'P' => true, 'C' => false, 'S' => false, _ => throw new FormatException("区間は P か C で始めます: " + part) };
            bool dc = part.Length > 1 && part[1] == 'D';
            return new As100201JudgeSegment(pc, dc, long.Parse(part[(dc ? 2 : 1)..], CultureInfo.InvariantCulture), part[0] == 'S');
        }).ToList();

    public static As100201JudgeResult Judge(IReadOnlyList<double> current, IReadOnlyList<double> flow, double intervalSeconds,
        IReadOnlyList<As100201JudgeSegment> segments, As100201JudgeSettings settings)
    {
        var ranges = BuildRanges(current, flow, intervalSeconds, segments, settings);
        As100201JudgeItem Rise(bool pc) => JudgeRise(current, flow, ranges.Where(r => r.Pc == pc && !r.Dc).Select(r => (r.From, r.To)).ToList(),
            ranges.Any(r => r.Pc == pc), pc, settings);
        As100201JudgeItem Rated(bool pc) => JudgeRated(current, flow, ranges.Where(r => r.Pc == pc).Select(r => (r.Dc, r.From, r.To)).ToList(),
            pc, intervalSeconds, settings);
        return new As100201JudgeResult(Rise(true), Rated(true), Rise(false), Rated(false), settings);
    }

    // 最大流量の確認(版 14): PC は +30 mA、CR は −30 mA を通るときの流量(判定の定格流量と同じ読み方)を、
    // 「合う」の範囲(暫定)と比べて高い・合う・低いにする。行きと帰りの 2 回通れば、その平均で決める(AI の仮決め)。
    public static As100201MaxFlowResult CheckMaxFlow(IReadOnlyList<double> current, IReadOnlyList<double> flow, double intervalSeconds,
        IReadOnlyList<As100201JudgeSegment> segments, As100201JudgeSettings settings, As100201MaxFlowSettings maxFlow)
    {
        var ranges = BuildRanges(current, flow, intervalSeconds, segments, settings);
        As100201MaxFlowItem Side(bool pc)
        {
            var (values, reason) = RatedValues(current, flow, ranges.Where(r => r.Pc == pc).Select(r => (r.Dc, r.From, r.To)).ToList(),
                pc, intervalSeconds, settings);
            return FlowItem(values, reason, pc, maxFlow);
        }
        return new As100201MaxFlowResult(Side(true), Side(false), maxFlow, settings.RatedCurrent);
    }

    // 読んだ流量を「合う」の範囲と比べる(版 14。版 21 の測定中の読み取りでも使う)。
    private static As100201MaxFlowItem FlowItem(List<double> values, string? reason, bool pc, As100201MaxFlowSettings maxFlow)
    {
        if (reason is not null) return new(As100201FlowLevel.None, reason);
        double average = values.Average();
        double min = pc ? maxFlow.PcMatchMin : maxFlow.CrMatchMin, max = pc ? maxFlow.PcMatchMax : maxFlow.CrMatchMax;
        var level = average > max ? As100201FlowLevel.High : average < min ? As100201FlowLevel.Low : As100201FlowLevel.Match;
        string text = ValuesText(values) +
            (values.Count > 1 ? "（平均 " + average.ToString("0.00", CultureInfo.InvariantCulture) + "）" : "");
        return new(level, text) { Average = average };
    }

    // 最大流量の確認の測定中の読み取り(版 21、2026-12-03 人の案と回答。SPEC_調整操作の記録.md「版 21 の変更」)。
    // その側の最後の区間(早送りの途中・DC は除く)で、±30 mA に入って出た組のうち最後のものがそろったら、その 2 つの流量で
    // 高い・合う・低いを出す。出てから MergePoints 点たつまでは、雑音で出入りしただけかもしれないので待つ。
    // まだそろっていなければ null。流量なしなら Level が None(済みにしない。次の周期でまた読む)。
    // 読み方(±30 mA を通る所の流量、段差は読まない、測り始めの SkipSeconds は読まない)は「確認した」(版 14)と同じ。
    public static As100201MaxFlowItem? ReadMaxFlowLive(IReadOnlyList<double> current, IReadOnlyList<double> flow, double intervalSeconds,
        IReadOnlyList<As100201JudgeSegment> segments, bool pc, As100201JudgeSettings settings, As100201MaxFlowSettings maxFlow)
    {
        var ranges = BuildRanges(current, flow, intervalSeconds, segments, settings).Where(r => r.Pc == pc && !r.Dc).ToList();
        if (ranges.Count == 0) return null;
        var (_, _, from, to) = ranges[^1];
        var events = Crossings(current, flow, from, to, pc, settings);
        for (int k = events.Count - 2; k >= 0; k--)
        {
            if (events[k].Kind != 1 || events[k + 1].Kind != -1 || events[k + 1].Index + settings.MergePoints > to) continue;
            var values = new List<double> { events[k].Flow, events[k + 1].Flow };
            return FlowItem(values, values.All(v => v < settings.NoFlowLimit) ? NoFlow : null, pc, maxFlow);
        }
        return null;
    }

    private static string ValuesText(List<double> values) =>
        string.Join(" / ", values.Select(v => v.ToString("0.00", CultureInfo.InvariantCulture))) + " L/min";

    // 押した区間ごとの xdt の範囲(測り始めの SkipSeconds は読まない)。
    private static List<(bool Pc, bool Dc, int From, int To)> BuildRanges(IReadOnlyList<double> current, IReadOnlyList<double> flow,
        double intervalSeconds, IReadOnlyList<As100201JudgeSegment> segments, As100201JudgeSettings settings)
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
            if (ordered[k].Skip) continue;   // 早送りの途中は読まない
            if (to - from >= 2) ranges.Add((ordered[k].Pc, ordered[k].Dc, from, to));
        }
        return ranges;
    }

    // 定格流量: その側の区間で ±30 mA を通る所(行き・帰り)の流量。DC は区間の流量の平均。
    private static As100201JudgeItem JudgeRated(IReadOnlyList<double> current, IReadOnlyList<double> flow,
        List<(bool Dc, int From, int To)> ranges, bool pc, double interval, As100201JudgeSettings s)
    {
        var (values, reason) = RatedValues(current, flow, ranges, pc, interval, s);
        if (reason is not null) return new(As100201JudgeMark.None, reason);
        double min = pc ? s.PcRatedMin : s.CrRatedMin, max = pc ? s.PcRatedMax : s.CrRatedMax;
        // 2026-12-03(人の指示「行き帰りどちらかの値が入っていたら OK」): 読んだ値のどれか 1 つでも範囲内なら合格。
        // それまでは全部が範囲内で合格だった。
        bool pass = values.Any(v => v >= min && v <= max);
        return new(pass ? As100201JudgeMark.Pass : As100201JudgeMark.Fail, ValuesText(values));
    }

    // その側で ±30 mA を通る所の流量(判定の定格流量・最大流量の確認で共通)。読めなければ理由(測っていない・届いていない・流量なし)。
    private static (List<double> Values, string? Reason) RatedValues(IReadOnlyList<double> current, IReadOnlyList<double> flow,
        List<(bool Dc, int From, int To)> ranges, bool pc, double interval, As100201JudgeSettings s)
    {
        if (ranges.Count == 0) return ([], NotMeasured);
        var values = new List<double>();
        foreach (var (dc, from, to) in ranges)
        {
            if (dc)
            {
                int settle = from + (int)Math.Ceiling(s.DcSettleSeconds / interval);
                if (to - settle >= 10) values.Add(Enumerable.Range(settle, to - settle).Average(i => flow[i]));
                continue;
            }
            values.AddRange(Crossings(current, flow, from, to, pc, s).Select(e => e.Flow));
        }
        if (values.Count == 0) return (values, NotReached);
        if (values.All(v => v < s.NoFlowLimit)) return (values, NoFlow);
        return (values, null);
    }

    // 区間 [from, to) で ±30 mA を出入りする所(入る = +1、出る = -1)と、そのときの流量
    // (版 14 の RatedValues の中にあったものを、版 21 の測定中の読み取りでも使うため分けた。読み方は変えていない)。
    private static List<(int Index, int Kind, double Flow)> Crossings(IReadOnlyList<double> current, IReadOnlyList<double> flow,
        int from, int to, bool pc, As100201JudgeSettings s)
    {
        double sign = pc ? 1 : -1;
        double target = sign * s.RatedCurrent;
        // 出入りの印と、そのときの流量。段差のある所は読まない。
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
        return events;
    }

    // 立ち上がり: PC は電流が上がっていく所、CR は下がっていく所で、流量がしきい値を超えた点の 6 点前の電流(符号はそのまま)。
    // CR は +30 mA から下がっていく途中の +9.5 mA あたりで流れ始める(SN158 の結果の Excel と xdt で確かめた。2026-12-01)。
    // 区間の中に何回かあれば最後のもの。超える前の CalmPoints 点は流量が閉じていて、電流がなめらかなことを確かめる。
    // 2026-12-03(人の指示「行き帰りどちらかの値が入っていたら OK」): 帰り(PC は電流が下がっていく所、CR は上がっていく所)で
    // 流量がしきい値を下回る所も読み、行き・帰りのどちらかが範囲内なら合格。帰りの読み方は行きを時間で裏返したもの(RiseBack)。
    private static As100201JudgeItem JudgeRise(IReadOnlyList<double> current, IReadOnlyList<double> flow,
        List<(int From, int To)> ranges, bool sideMeasured, bool pc, As100201JudgeSettings s)
    {
        if (!sideMeasured) return new(As100201JudgeMark.None, NotMeasured);
        double? going = null, back = null;
        foreach (var (from, to) in ranges)
        {
            going = RiseGoing(current, flow, from, to, pc, s) ?? going;
            back = RiseBack(current, flow, from, to, pc, s) ?? back;
        }
        if (going is null && back is null) return new(As100201JudgeMark.None, RiseNotFound);
        double min = pc ? s.PcRiseMin : s.CrRiseMin, max = pc ? s.PcRiseMax : s.CrRiseMax;
        bool InRange(double? v) => v is double x && x >= min && x <= max;
        bool pass = InRange(going) || InRange(back);
        return new(pass ? As100201JudgeMark.Pass : As100201JudgeMark.Fail, RiseText(going, back));
    }

    // 立ち上がりの値の文(例「行き 4.74 / 帰り 4.10 mA」。片方だけなら「行き 4.74 mA」)。
    private static string RiseText(double? going, double? back)
    {
        static string F(double v) => v.ToString("0.00", CultureInfo.InvariantCulture);
        if (going is double g && back is double b) return $"行き {F(g)} / 帰り {F(b)} mA";
        return going is double g1 ? $"行き {F(g1)} mA" : $"帰り {F(back!.Value)} mA";
    }

    // 行き(流れ始め)。区間 [from, to) の中で最後のもの。無ければ null。読み方は版 13 のまま。
    // 2026-12-04: 区間の始めから CalmPoints 点たたないうちに流れ始めたときは、前の ShortCalmPoints 点で読む(ShortCalmPoints の説明)。
    private static double? RiseGoing(IReadOnlyList<double> current, IReadOnlyList<double> flow, int from, int to, bool pc, As100201JudgeSettings s)
    {
        double sign = pc ? 1 : -1;
        double threshold = pc ? s.PcRiseThreshold : s.CrRiseThreshold;
        int shortCalm = Math.Clamp(s.ShortCalmPoints, 1, s.CalmPoints);
        double? found = null;
        for (int i = from + shortCalm; i < to; i++)
        {
            if (!(flow[i - 1] < threshold && flow[i] >= threshold)) continue;
            bool near = i - from < s.CalmPoints;
            int calmPoints = near ? shortCalm : s.CalmPoints;
            if (sign * (current[i] - current[i - calmPoints]) <= 0) continue;
            bool calm = true;
            for (int j = i - calmPoints + 1; j < i && calm; j++)
                calm = Math.Abs(current[j] - current[j - 1]) <= s.CalmStep && flow[j - 1] < threshold;
            if (calm && near)
            {
                // 前に流れていた流量が減っていく所ではない(窓の中で、それまでの最大から ShortCalmDrop より下がらない)。
                double peak = double.MinValue;
                for (int j = i - calmPoints; j < i && calm; j++) { peak = Math.Max(peak, flow[j]); calm = peak - flow[j] <= s.ShortCalmDrop; }
                // 区間の始めからここまで、位相を跳ばした段差が無い(早送りで着いた直後の速い所は段差ではない)。
                for (int j = from + 1; j <= i && calm; j++) calm = Math.Abs(current[j] - current[j - 1]) <= s.MaxStep;
            }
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
        return found;
    }

    // 帰り(流れ終わり、2026-12-03)。行きを時間で裏返して読む: 流量がしきい値を下回る前の CalmPoints 点の中で、
    // しきい値以上で一番小さい流量の点(同じ値なら後の点)の 6 点前の電流。下回ったあとの CalmPoints 点は流量が閉じていて、
    // 電流がなめらかで、行きと逆の向き(PC は下がる、CR は上がる)に動いていること。流量が跳んだ所(流路の切り替え)は読まない。
    // 区間の中で最後のもの。無ければ null。
    private static double? RiseBack(IReadOnlyList<double> current, IReadOnlyList<double> flow, int from, int to, bool pc, As100201JudgeSettings s)
    {
        double sign = pc ? 1 : -1;
        double threshold = pc ? s.PcRiseThreshold : s.CrRiseThreshold;
        double? found = null;
        for (int i = from + 1; i + s.CalmPoints <= to; i++)
        {
            if (!(flow[i - 1] >= threshold && flow[i] < threshold)) continue;
            if (sign * (current[i + s.CalmPoints - 1] - current[i - 1]) >= 0) continue;
            bool calm = true;
            for (int j = i + 1; j < i + s.CalmPoints && calm; j++)
                calm = Math.Abs(current[j] - current[j - 1]) <= s.CalmStep && flow[j] < threshold;
            // 流路の切り替えのような流量の跳びがあれば読まない(BackFlowStep)。
            for (int j = Math.Max(from + 1, i - s.CalmPoints + 1); j <= Math.Min(to - 1, i + s.BackAfterPoints) && calm; j++)
                calm = Math.Abs(flow[j] - flow[j - 1]) <= s.BackFlowStep;
            if (!calm) continue;
            int pick = i - 1;
            for (int j = i - 2; j >= Math.Max(from, i - s.CalmPoints); j--)
                if (flow[j] >= threshold && flow[j] < flow[pick]) pick = j;
            int read = pick - s.RiseOffsetPoints;
            if (read < from) continue;
            found = current[read];
        }
        return found;
    }
}
