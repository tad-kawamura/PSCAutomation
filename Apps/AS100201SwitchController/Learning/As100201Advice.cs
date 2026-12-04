using System.Globalization;
using System.Text.Json;

namespace PSCAutomation.Apps.AS100201SwitchController;

// 次の操作の指示(SPEC_次の操作の指示.md、2026-12-04 人の承認)。機器に依存しない判断の部分。
// 調整手順.md の決まりで指示を決め、過去の似た場面で熟練者がした操作を添える(過去の例は As100201AdviceHistory)。
// 数値は調整しながら変わる(人)ので、exe の隣の設定ファイルに置き、無ければ初期値。

// 指示の数値(設定ファイル AS100201SwitchController.advice.json)。
internal sealed record As100201AdviceSettings
{
    public const string FileName = "AS100201SwitchController.advice.json";

    // 立ち上がりの目標。承認のときは調整手順「PC 3.75mA / CR 9.5mA の少し右」から 3.75〜4.00・9.50〜9.80 としたが、
    // 実装のあとに 11 台の台帳と xdt で読むと、熟練者が完了にした時点の値(行き)は PC 3.35〜4.37(手直しの SN208 は 3.01)、
    // CR 9.71〜10.79 mA で、それでは完了のたびにノズルの指示が出るため、完了した範囲を目標の初期値にした(2026-12-04、AI の案を人が承認「完了の範囲でよい」)。
    // 判定ボタンの範囲(PC 3.0〜4.8・CR 9.5〜10.8)より少し狭い。
    public double PcRiseMin { get; init; } = 3.30;
    public double PcRiseMax { get; init; } = 4.40;
    public double CrRiseMin { get; init; } = 9.70;
    public double CrRiseMax { get; init; } = 10.80;
    // 最大流量(±30 mA)の「合う」の範囲。②(最大流量の確認)の暫定の範囲と同じ初期値。
    public double PcFlowMin { get; init; } = 3.5;
    public double PcFlowMax { get; init; } = 3.9;
    public double CrFlowMin { get; init; } = 4.6;
    public double CrFlowMax { get; init; } = 5.9;
    // 過去の似た場面がこの件数より少なければ「少ない」と添える。
    public int FewExamples { get; init; } = 5;

    public static As100201AdviceSettings Defaults { get; } = new();

    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    // 読めない値・逆の範囲は初期値にして problems に残す。
    public As100201AdviceSettings Normalize(List<string> problems)
    {
        var d = Defaults;
        (double, double) Pair(string name, double min, double max, double dMin, double dMax)
        {
            if (double.IsFinite(min) && double.IsFinite(max) && min < max) return (min, max);
            problems.Add(name);
            return (dMin, dMax);
        }
        var (pcRiseMin, pcRiseMax) = Pair("PcRise", PcRiseMin, PcRiseMax, d.PcRiseMin, d.PcRiseMax);
        var (crRiseMin, crRiseMax) = Pair("CrRise", CrRiseMin, CrRiseMax, d.CrRiseMin, d.CrRiseMax);
        var (pcFlowMin, pcFlowMax) = Pair("PcFlow", PcFlowMin, PcFlowMax, d.PcFlowMin, d.PcFlowMax);
        var (crFlowMin, crFlowMax) = Pair("CrFlow", CrFlowMin, CrFlowMax, d.CrFlowMin, d.CrFlowMax);
        int few = FewExamples;
        if (few < 0) { problems.Add(nameof(FewExamples)); few = d.FewExamples; }
        return new()
        {
            PcRiseMin = pcRiseMin, PcRiseMax = pcRiseMax, CrRiseMin = crRiseMin, CrRiseMax = crRiseMax,
            PcFlowMin = pcFlowMin, PcFlowMax = pcFlowMax, CrFlowMin = crFlowMin, CrFlowMax = crFlowMax, FewExamples = few
        };
    }

    // exe の隣から読む。無ければ初期値を書いておく(人が数値を直せるように。書けなくても困らない)。
    // 読めないときは初期値にして message に理由を返す。
    public static As100201AdviceSettings Load(string directory, out string? message)
    {
        message = null;
        string path = Path.Combine(directory, FileName);
        try
        {
            if (!File.Exists(path))
            {
                try { File.WriteAllText(path, JsonSerializer.Serialize(Defaults, JsonOptions)); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
                return Defaults;
            }
            var loaded = JsonSerializer.Deserialize<As100201AdviceSettings>(File.ReadAllText(path), JsonOptions)
                ?? throw new JsonException("中身が空です。");
            var problems = new List<string>();
            var normalized = loaded.Normalize(problems);
            if (problems.Count > 0) message = $"指示の設定の範囲外の値を初期値にしました（{string.Join(", ", problems)}）：{path}";
            return normalized;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or NotSupportedException)
        {
            message = $"指示の設定を読めません。初期値で指示を出します（{ex.Message}）：{path}";
            return Defaults;
        }
    }
}

// 各側の、最後の調整操作より後に読めたいちばん新しい値。
internal sealed record As100201AdviceSide(double? Rise, double? Flow, string? FlowProblem)
{
    public static readonly As100201AdviceSide Empty = new(null, null, null);

    // 流量を読んだ区間の最大の流量(Peak − Flow がはね上がりの目安。2026-12-04)。流量と一緒に変わる。
    public double? Peak { get; init; }

    // 新しく読めた値で上書きする(読めなかった値は前のまま)。流量が読めたら「流量なし」は消す。
    public As100201AdviceSide Merge(As100201AdviceReading reading) => new(
        reading.Rise ?? Rise,
        reading.Flow ?? Flow,
        reading.Flow is not null ? null : reading.FlowProblem ?? FlowProblem)
    {
        Peak = reading.Flow is not null ? reading.Peak : Peak
    };

    // 上の方のはね上がり(最大の流量 − ±30 mA の流量)。読めていなければ null。
    public double? Overshoot => Peak is double p && Flow is double f ? p - f : null;

    public bool Complete => Rise is not null && Flow is not null;
    public bool Any => Rise is not null || Flow is not null || FlowProblem is not null;
}

internal sealed record As100201AdviceState(As100201AdviceSide Pc, As100201AdviceSide Cr)
{
    public static readonly As100201AdviceState Empty = new(As100201AdviceSide.Empty, As100201AdviceSide.Empty);

    public As100201AdviceState Merge(bool pc, As100201AdviceReading reading) =>
        pc ? this with { Pc = Pc.Merge(reading) } : this with { Cr = Cr.Merge(reading) };

    // 調整操作をしたら、その操作で変わる側の値を捨てる(ノズル P は PC、ノズル R は CR、ほかは両方)。
    public As100201AdviceState AfterOperation(string operationKey) => operationKey switch
    {
        As100201Advice.KeyNozzleP => this with { Pc = As100201AdviceSide.Empty },
        As100201Advice.KeyNozzleR => this with { Cr = As100201AdviceSide.Empty },
        _ => Empty
    };
}

// 場面(SPEC の「優先の順番」の番号と揃える)。
internal enum As100201AdviceScene
{
    NotStarted = 0,
    Measure = 1,
    NozzlePIn = 2,
    NozzlePOut = 3,
    NozzleROut = 4,
    NozzleRIn = 5,
    Demag = 6,
    Magnetize = 7,
    SpacerRDown = 8,
    SpacerRUp = 9,
    DemagPcOnly = 10,
    MagnetizePcOnly = 11,
    AllMatch = 12
}

// 指示。Text は 1 行目(Tab5 の下の帯の大きい字)、Values は元にした値(指示.csv に書く)。
// Expected は、作業者が指示どおりにしたときの操作(台帳の「操作」の言葉。比べない場面は null)。
internal sealed record As100201AdviceDecision(As100201AdviceScene Scene, string Text, string Values, string? Expected)
{
    public int SceneNumber => (int)Scene;
}

internal static class As100201Advice
{
    // 台帳の「操作」の言葉(突き合わせ・過去の例の数え方に使う)。
    public const string KeyNozzleP = "ノズル P";
    public const string KeyNozzleR = "ノズル R";
    public const string KeyDemag = "減磁";
    public const string KeyMagnetize = "着磁";
    public const string KeySpacerP = "スペーサー P";
    public const string KeySpacerR = "スペーサー R";
    public const string KeyRework = "手順外の手直し";
    public const string KeyDone = "完了";

    public const string NotStartedText = "PC か CR を測ると、次の操作の指示が出ます";

    private static string F2(double v) => v.ToString("0.00", CultureInfo.InvariantCulture);
    private static string Signed(double v) => (v >= 0 ? "+" : "−") + F2(Math.Abs(v));

    public static As100201AdviceDecision Decide(As100201AdviceState state, As100201AdviceSettings s)
    {
        string values = ValuesText(state);
        if (!state.Pc.Any && !state.Cr.Any) return new(As100201AdviceScene.NotStarted, NotStartedText, values, null);

        // 立ち上がりを先に見る(手順: 立ち上がりを合わせてから最大流量。減磁のあとは右へずれるので、ノズルで戻すが先に出る)。
        if (state.Pc.Rise is double pr)
        {
            if (pr < s.PcRiseMin)
                return new(As100201AdviceScene.NozzlePIn, $"P 側ノズルを押し込む（PC 立ち上がり {F2(pr)} mA、あと {Signed(s.PcRiseMin - pr)}）", values, KeyNozzleP);
            if (pr > s.PcRiseMax)
                return new(As100201AdviceScene.NozzlePOut, $"P 側ノズルを外に出す（PC 立ち上がり {F2(pr)} mA、あと {Signed(s.PcRiseMax - pr)}）", values, KeyNozzleP);
        }
        if (state.Cr.Rise is double cr)
        {
            // CR は PC と向きが逆(左なら外に出す、右なら押し込む)。
            if (cr < s.CrRiseMin)
                return new(As100201AdviceScene.NozzleROut, $"R 側ノズルを外に出す（CR 立ち上がり {F2(cr)} mA、あと {Signed(s.CrRiseMin - cr)}）", values, KeyNozzleR);
            if (cr > s.CrRiseMax)
                return new(As100201AdviceScene.NozzleRIn, $"R 側ノズルを押し込む（CR 立ち上がり {F2(cr)} mA、あと {Signed(s.CrRiseMax - cr)}）", values, KeyNozzleR);
        }

        // まだ読めていない値がある。
        if (!state.Pc.Complete || !state.Cr.Complete)
        {
            var missing = new List<string>();
            if (!state.Pc.Complete) missing.Add("PC");
            if (!state.Cr.Complete) missing.Add("CR");
            string problem = new[] { ("PC", state.Pc), ("CR", state.Cr) }
                .Where(x => !x.Item2.Complete && x.Item2.FlowProblem is not null)
                .Select(x => $"{x.Item1} は流量なし：流路を確かめて")
                .FirstOrDefault() ?? "";
            string text = string.Join("・", missing) + " を測ってください" + (problem.Length > 0 ? $"（{problem}）" : "");
            return new(As100201AdviceScene.Measure, text, values, null);
        }

        // 最大流量(立ち上がりはどちらも目標内)。
        double pf = state.Pc.Flow!.Value, cf = state.Cr.Flow!.Value;
        int pcLevel = pf > s.PcFlowMax ? 1 : pf < s.PcFlowMin ? -1 : 0;
        int crLevel = cf > s.CrFlowMax ? 1 : cf < s.CrFlowMin ? -1 : 0;
        string flows = $"PC {F2(pf)}・CR {F2(cf)} L/min";
        if (pcLevel == 1 && crLevel == 1)
            return new(As100201AdviceScene.Demag, $"減磁（{flows}、どちらも高い）", values, KeyDemag);
        if (pcLevel == -1 && crLevel == -1)
            return new(As100201AdviceScene.Magnetize, $"着磁（{flows}、どちらも低い）", values, KeyMagnetize);
        if (crLevel == 1)
            return new(As100201AdviceScene.SpacerRDown, $"R 側スペーサーを下げる（CR {F2(cf)} L/min、高い）", values, KeySpacerR);
        if (crLevel == -1)
            return new(As100201AdviceScene.SpacerRUp, $"R 側スペーサーを上げる（CR {F2(cf)} L/min、低い）", values, KeySpacerR);
        // PC だけ外れる(調整手順に決まりが無い。仮)。
        if (pcLevel == 1)
            return new(As100201AdviceScene.DemagPcOnly, $"減磁（PC {F2(pf)} L/min だけ高い・手順に無い場面）", values, KeyDemag);
        if (pcLevel == -1)
            return new(As100201AdviceScene.MagnetizePcOnly, $"着磁（PC {F2(pf)} L/min だけ低い・手順に無い場面）", values, KeyMagnetize);
        return new(As100201AdviceScene.AllMatch, "判定を押して、〇なら完了へ（すべて目標内）", values, KeyDone);
    }

    // 元にした値(指示.csv の列、PC の画面のログ)。
    public static string ValuesText(As100201AdviceState state)
    {
        static string Side(string name, As100201AdviceSide side) =>
            $"{name} 立ち上がり {(side.Rise is double r ? F2(r) + " mA" : "―")}・流量 " +
            (side.Flow is double f ? F2(f) + " L/min" : side.FlowProblem ?? "―");
        return Side("PC", state.Pc) + "／" + Side("CR", state.Cr);
    }

    // 台帳の操作の行から、突き合わせ・過去の例に使う操作の言葉(調整操作と完了だけ。ほかは null)。
    public static string? OperationKey(As100201LedgerRow row) => row.Kind switch
    {
        As100201LedgerEventKind.Done => KeyDone,
        As100201LedgerEventKind.Operation => row.Operation switch
        {
            KeyNozzleP or KeyNozzleR or KeyDemag or KeyMagnetize or KeySpacerP or KeySpacerR or KeyRework => row.Operation,
            _ => null
        },
        _ => null
    };

    // 指示の後の操作の始まり(この時点の指示と比べ、値を捨てる行)か。
    // ノズル・ちょんちょんは「合わせ始め」の行(合わせた・見ただけ・合わせられないの行は終わり)、手直しは「始め」の行。
    public static bool IsOperationStart(As100201LedgerRow row)
    {
        string? key = OperationKey(row);
        if (key is null) return false;
        if (key == KeyDone) return true;
        if (key is KeyNozzleP or KeyNozzleR || (key == KeyDemag && row.Degree == "ちょんちょん"))
            return row.Note.StartsWith("合わせ始め", StringComparison.Ordinal);
        if (key == KeyRework) return row.Degree == "始め";
        return true;
    }

    // 過去の例・突き合わせで数える操作の名前。ノズルの「見ただけ」は、動かさなかったとして別に数える。
    public static string ActionLabel(string key, string? direction = null) =>
        key is KeySpacerP or KeySpacerR && !string.IsNullOrEmpty(direction) ? key + " " + direction : key;

    // 指示と実際の操作が一致したか。比べない場面(測ってください・まだ測っていない)は null。
    // 種類と側が同じなら一致(ノズルの向きは台帳に残らないので見ない。2026-12-01 人の決定で叩いた量・向きは記録しない)。
    public static bool? Matches(As100201AdviceDecision decision, string actualKey) =>
        decision.Expected is null ? null : decision.Expected == actualKey;
}
