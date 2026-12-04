namespace PSCAutomation.Apps.AS100201SwitchController;

internal enum As100201PanelCommandKind
{
    // 操作ボタン(着磁・減磁・ノズル P/R の合わせ始めと合わせた・スペーサー P/R)
    Operation,
    // 完了ボタン(盲栓確認 OK。1 個体の終わり)
    // 版 23: 判定が合格になっていないときは Tab5 の確認の画面で「それでも完了する」を押すと DONE:FORCE(Force が true)
    Done,
    // 取消ボタン(直前の記録を無効にする。パネル側で確認「はい」を押したあとに届く)
    Undo,
    // 発振器のボタン(版 6、2026-11-27)。位相を出し直し、止まっていれば測り始める。PhaseButton に PC1 / PC2 / CR1 / CR2
    Phase,
    // 「バルブを動かす」(版 6)。測定中なら止めて保存する。パネルは操作の画面へ移る
    Valve,
    // 「測り直す」(版 6、ノズルの画面)。測定中なら保存して、同じ位相ですぐ測り直す
    // 版 24: 再調整の画面の「測り直す」は REMEASURE:OPS(FromOperations が true)。止める前の位相で出し直して測り始める
    Remeasure,
    // 「測定停止」(版 6、通常モードの 1 画面目)
    Stop,
    // ノズルの画面の「戻る」(版 6、押し間違い)。合わせ始めの行を取り消す。
    // 版 11: ちょんちょんの画面の「戻る」(ACT:DEMAG:TAP:CANCEL)も同じ扱い(Operation は Demagnetize)
    NozzleCancel,
    // 「判定」(版 13、2026-12-01 人の要望。1 画面目)。測っていれば止めて保存し、WF1973 の出力も止めて、その xdt で簡易判定する
    // 版 14: 測っていなくても、直前の記録が止めた測定なら、その xdt で判定する(人の要望「測定停止の波形も判定したい」)
    Judge,
    // 最大流量の確認の「確認した」(版 14、画面②。ACT:MAXFLOW:DONE)。判定と同じく xdt を用意して ±30 mA の流量を読み、
    // 高い・合う・低いを出して、操作「最大流量の確認」の行を書く(行は PC が読んだあとに書く。ここでは書かない)
    MaxFlowCheck,
    // 「一時停止」(版 18、2026-12-02 人の要望。上の帯)。測っていれば止めて保存し、WF1973 の出力も止める。台帳にほかの行は書かず、
    // 画面の位置・合わせている途中・①②は変えない。再開は発振器のボタン
    Pause,
    // シリアル番号(版 27、2026-12-04 人の提案と選択)。Tab5 の数字の画面で打った数字(SERIAL:<数字>)。
    // 前に記録がある番号を続きにすると答えたら SERIAL:<数字>:CONTINUE(ContinueExisting が true)
    Serial
}

internal enum As100201Operation
{
    Magnetize,
    Demagnetize,
    NozzleP,
    NozzleR,
    SpacerP,
    SpacerR,
    // 最大流量の確認(版 14)。バルブは動かしていない(ノズルの「見ただけ」と同じく、確かめたことを操作の行に残す)
    MaxFlow,
    // 手順外の手直し(版 19、2026-12-02 人の相談と選択。SN208)。作業者の手順に無い大きな手直しの始めと終わり(程度「始め」「終え」)。
    // 中身は残さない。始めから終えまでの測定は学習に使わない(備考「手直し中」)
    Rework,
    // 波形異常(版 26、2026-12-04 人の要望と選択。SN169)。判定は〇でも人が見て波形がおかしい(コイルがアーマチュアに当たるなど)。
    // 側(PC・CR・両方)と使えない値(最大流量・立ち上がり・どちらも)を残し、続けて手順外の手直しを始める
    WaveBad
}

// ノズルの立ち上がりを合わせる作業の段階(版 6、2026-11-26 承認)。ノズル以外は None。
// 版 11(2026-12-01、人の要望): 減磁のちょんちょんも波形を見ながら合わせるので、合わせ始め(Start)と合わせた(Aligned)を使う。
internal enum As100201NozzleStep
{
    None,
    // ノズル P 側(R 側)を選んだ = 合わせ始め
    Start,
    // 「P 側の立ち上がりを合わせた」
    Aligned,
    // 「見ただけ（動かしていない）」(版 9、2026-12-01 人の要望)。ノズルの位置を確かめただけで、ノズルは動かしていない
    Checked,
    // 「合わせられない」(版 16、2026-12-02 人の要望)。合わせてみたが合わなかった。起きたことだけを残す
    // (減磁かスペーサーかは次に選んだ操作の行で分かる)。ノズルの確認は済んだことにしない
    // 版 17(2026-12-02、人の要望): ちょんちょんにも使う。ちょんちょんはしたので、「合わせた」と同じくノズルの確認を最初からにする
    Failed
}

// タッチパネル(M5Stack Tab5)から届く確定済みの 1 行(SPEC_調整操作の記録.md「タッチパネルとのやり取り」「版 6 の変更」)。
// 2 画面目以降の選択と取消の確認はパネルの中で完結し、PC には確定した 1 行だけが届く。
//   ACT:MAG / ACT:DEMAG:FULL|TAP / ACT:NOZZLE:P|R:START|DONE|CHECK(CHECK は版 9)・FAIL(版 16)/ ACT:SPACER:P|R:UP|DOWN:<入れた厚さ>:<外した厚さ>:<差>(版 20。版 15〜19 は差なし)/ DONE / UNDO
//   PHASE:PC1|PC2|PC3|CR1|CR2|CR3(位相3 は版 8) / VALVE / REMEASURE / STOP / ACT:NOZZLE:P|R:CANCEL
//   ACT:DEMAG:TAP:START|DONE|CANCEL(版 11。ちょんちょんの合わせ始め・合わせた・戻る)・FAIL(版 17。合わせられない)
//   JUDGE(版 13。判定ボタン)
//   ACT:MAXFLOW:DONE(版 14。最大流量の確認の「確認した」。:MOVED は付かない)
//   PAUSE(版 18。上の帯の一時停止)
//   ACT:REWORK:START|DONE(版 19。手順外の手直しを始める・終えた。:MOVED が付くことがある)
//   DONE:FORCE(版 23。判定が合格になっていないまま完了する)
//   REMEASURE:OPS(版 24。再調整の画面の「測り直す」)
//   ACT:WAVEBAD:PC|CR|BOTH:FLOW|RISE|BOTH(版 26。判定の結果の画面の「波形がおかしい」。:MOVED は付かない)
//   SERIAL:<数字> / SERIAL:<数字>:CONTINUE(版 27。数字の画面の「決定」と、前に記録がある番号の「はい、続きにする」)
// 版 3(2026-11-13、人の指示): スペーサーは向きのあとに厚さ(箱の表示、mm。例 0.450)と、表示との差(μm。例 +2 / -1 / 0、
// 測っていなければ NA)を選ぶ。台帳に書く言葉(操作・方向・程度・厚さ)はここで決める。スペーサーの差は「程度」の列に書く。
// 版 15(2026-12-01、人の決定): 表示との差はミクロン単位で簡易に測れないのでやめ、代わりに外した厚さ(箱の表示)を選ぶ。
// 行は ACT:SPACER:<側>:<向き>:<入れた厚さ>:<外した厚さ>。入れた厚さは今までどおり「厚さ」、外した厚さは「外した厚さ」の列に書き、「程度」は空。
// 版 20(2026-12-03、人の決定「簡易的に測ることにした」): 入れた厚さの表示との差(μm)を戻した。外した厚さ → 入れた厚さ → 差。
// 行は ACT:SPACER:<側>:<向き>:<入れた厚さ>:<外した厚さ>:<差>。差は版 3〜14 と同じく「程度」の列(差+2μm / 差0μm / 差未測定)。
// 版 5(2026-11-26、人の決定): 操作の行(ACT:、戻るを除く)の後ろに :MOVED(測定中に動かした)が付くことがある。
// 版 6(2026-11-27、人の承認): Arduino のスイッチを Tab5 にまとめた(発振器・バルブを動かす・測り直す・測定停止)。
// ノズルは方向(近づける / 離す)をやめ、合わせ始め(START)と合わせた(DONE)にした。パネルに触れた合図(HOLD)はなくした。
internal readonly record struct As100201PanelCommand(
    string Line, As100201PanelCommandKind Kind, As100201Operation? Operation, string Direction, string Degree, string Thickness = "")
{
    // 表示との差として受け付ける範囲(μm)。パネルが出すのは ±3 だが、パネル側の選択肢を広げても PC を直さなくてよいようにする(版 3・版 20)。
    public const int MaxThicknessDifferenceMicrometers = 50;
    public const string NotMeasured = "NA";
    // 版 5(2026-11-26): 「測定中に動かした」の印。操作の行の後ろに付く(例 ACT:SPACER:P:UP:0.450:0.460:NA:MOVED)。
    public const string MovedSuffix = ":MOVED";
    public const string MovedText = "測定中に動かした";
    // 台帳の「備考」に書くノズルの段階(版 6)。
    public const string NozzleStartText = "合わせ始め";
    public const string NozzleAlignedText = "合わせた";
    public const string NozzleCheckedText = "見ただけ（動かしていない）";
    public const string NozzleFailedText = "合わせられない";   // 版 16
    // 手順外の手直し(版 19)の台帳の言葉。操作の列と、程度の列の始め・終え。
    public const string ReworkText = "手順外の手直し";
    public const string ReworkStartDegree = "始め";
    public const string ReworkDoneDegree = "終え";
    public bool IsReworkStart => Operation == As100201Operation.Rework && Degree == ReworkStartDegree;
    public bool IsReworkDone => Operation == As100201Operation.Rework && Degree == ReworkDoneDegree;
    // 版 26: 波形異常の台帳の言葉。操作の列、側の列(PC・CR・PC・CR)、程度の列(使えない値)。
    public const string WaveBadText = "波形異常";
    public const string WaveBadFlowDegree = "最大流量が使えない";
    public const string WaveBadRiseDegree = "立ち上がりが使えない";
    public const string WaveBadBothDegree = "どちらも使えない";
    public const string WaveBadBothSides = "PC・CR";
    public bool IsWaveBad => Operation == As100201Operation.WaveBad;
    // 波形異常の側(台帳の「側」の列に書く。PC / CR / PC・CR)。波形異常以外は空。
    public string WaveSide { get; init; } = "";
    // 手順外の手直し(始め)の行(版 26。波形異常の続きに書く)。
    public static As100201PanelCommand ReworkStartCommand => new("ACT:REWORK:START", As100201PanelCommandKind.Operation,
        As100201Operation.Rework, "", ReworkStartDegree) { PhaseButton = "" };
    // 発振器のボタンの名前(版 6)。PC の画面の位相 4 つ(PC 1 回押し・2 回押し・CR 1 回押し・2 回押しだった欄)に当たる。
    // 版 8(2026-12-01): 位相3(PC3 / CR3。立ち上がりの帰りを見る)を足した。
    // 版 12(2026-12-01): DC のボタン DCP(+5V・+30mA 固定)/ DCN(-5V・-30mA 固定)を足した(ちょんちょんの画面。最大流量を見る)。
    public static readonly string[] PhaseButtons = ["PC1", "PC2", "PC3", "CR1", "CR2", "CR3", "DCP", "DCN"];

    // 測定中に動かした(パネルを押す前に、測定したまま手を動かした)印が付いている(版 5)。
    public bool Moved { get; init; }
    // ノズルの段階(版 6)。ノズル以外は None。
    public As100201NozzleStep NozzleStep { get; init; }
    // 発振器のボタン(PC1 / PC2 / CR1 / CR2)。Phase 以外は空。
    public string PhaseButton { get; init; } = "";

    // 判定が合格になっていないまま完了する(DONE:FORCE。版 23)。
    public bool Force { get; init; }

    // 再調整の画面の「測り直す」(REMEASURE:OPS。版 24)。
    public bool FromOperations { get; init; }

    // 版 27: Tab5 で打ったシリアル番号の数字(SERIAL: の後ろ。番号の形にするのは PC の画面と同じ TryFormatSerial)。それ以外は空。
    public string SerialInput { get; init; } = "";
    // 版 27: 前に記録がある番号を、Tab5 の確かめで「続きにする」と答えた(SERIAL:<数字>:CONTINUE)。
    public bool ContinueExisting { get; init; }
    // 版 27: 受け付ける数字の桁の上限(Tab5 は 5 桁まで。これより長い行は形が違うとして読まない)。
    public const int MaxSerialDigits = 8;

    // スペーサーで外した厚さ(箱の表示 mm。版 15)。スペーサー以外は空。
    public string RemovedThickness { get; init; } = "";

    // スペーサーで外した厚さの表示との差(版 22。「差-1μm」「差0μm」「差未測定」)。スペーサー以外は空。
    // 入れた厚さの差は今までどおり Degree(台帳の「程度」の列)。
    public string RemovedDegree { get; init; } = "";

    // 押されたボタンのノズルの側(ノズルの行・戻るのとき 'P' / 'R'。それ以外は null)。
    public char? NozzleSide => Operation switch
    {
        As100201Operation.NozzleP => 'P',
        As100201Operation.NozzleR => 'R',
        _ => null
    };

    public string OperationText => Operation switch
    {
        As100201Operation.Magnetize => "着磁",
        As100201Operation.Demagnetize => "減磁",
        As100201Operation.NozzleP => "ノズル P",
        As100201Operation.NozzleR => "ノズル R",
        As100201Operation.SpacerP => "スペーサー P",
        As100201Operation.SpacerR => "スペーサー R",
        As100201Operation.MaxFlow => "最大流量の確認",
        As100201Operation.Rework => ReworkText,
        As100201Operation.WaveBad => WaveBadText,
        _ => ""
    };

    // ノズルの段階を台帳の備考に書く言葉(合わせ始め / 合わせた)。ノズル以外は空。
    public string NozzleStepText => NozzleStep switch
    {
        As100201NozzleStep.Start => NozzleStartText,
        As100201NozzleStep.Aligned => NozzleAlignedText,
        As100201NozzleStep.Checked => NozzleCheckedText,
        As100201NozzleStep.Failed => NozzleFailedText,
        _ => ""
    };

    // 発振器のボタンを、今までの PC_go / CR_go の 1 回押し・2 回押しに置き換える(位相の設定と台帳の「側」を今までどおり使うため)。
    public As100201Switch ToSwitch() => PhaseButton switch
    {
        "PC1" => new As100201Switch("PC_go", "PC_go", As100201PressKind.Single),
        "PC2" => new As100201Switch("PC_go_2", "PC_go", As100201PressKind.Double),
        "CR1" => new As100201Switch("CR_go", "CR_go", As100201PressKind.Single),
        "CR2" => new As100201Switch("CR_go_2", "CR_go", As100201PressKind.Double),
        "PC3" => new As100201Switch("PC_go_3", "PC_go", As100201PressKind.Triple),
        "CR3" => new As100201Switch("CR_go_3", "CR_go", As100201PressKind.Triple),
        "DCP" => new As100201Switch("PC_dc", "PC_go", As100201PressKind.Dc),
        "DCN" => new As100201Switch("CR_dc", "CR_go", As100201PressKind.Dc),
        _ => throw new InvalidOperationException("発振器のボタンの行ではありません: " + Line)
    };

    // ログに出す名前。例: 「ノズル P 側（合わせ始め）」「スペーサー R 側（下げる・0.550→0.540）」「減磁（しっかり）」「PC 位相1」
    public string DisplayName
    {
        get
        {
            switch (Kind)
            {
                case As100201PanelCommandKind.Done: return Force ? "完了（判定が未合格のまま）" : "完了";
                case As100201PanelCommandKind.Undo: return "取消";
                case As100201PanelCommandKind.Phase: return PhaseDisplayName(PhaseButton);
                case As100201PanelCommandKind.Valve: return "再調整";   // 2026-12-03 「バルブを動かす」から(Tab5 のボタン名に合わせた)
                case As100201PanelCommandKind.Remeasure: return FromOperations ? "測り直す（再調整の画面）" : "測り直す";
                case As100201PanelCommandKind.Stop: return "測定停止";
                case As100201PanelCommandKind.Judge: return "判定";
                case As100201PanelCommandKind.MaxFlowCheck: return "最大流量を確認した";
                case As100201PanelCommandKind.Pause: return "一時停止";
                case As100201PanelCommandKind.Serial: return $"シリアル番号 {SerialInput}" + (ContinueExisting ? "（続きにする）" : "");   // 版 27
                case As100201PanelCommandKind.NozzleCancel:
                    return Operation == As100201Operation.Demagnetize ? $"{OperationText}（{Degree}・戻る）" : OperationText + " 側（戻る）";
            }
            if (IsWaveBad) return $"{OperationText}（{WaveSide}・{Degree}）";   // 版 26
            string name = Operation is As100201Operation.NozzleP or As100201Operation.NozzleR
                or As100201Operation.SpacerP or As100201Operation.SpacerR ? OperationText + " 側" : OperationText;
            // 減磁(版 11 のちょんちょん)は程度を先に書く(例「減磁（ちょんちょん・合わせ始め）」)。
            string[] parts = Operation == As100201Operation.Demagnetize
                ? [Degree, NozzleStepText, Moved ? MovedText : ""]
                : [NozzleStepText, Direction, ThicknessText(RemovedThickness, Thickness), Degree, RemovedDegreeText(RemovedDegree), Moved ? MovedText : ""];
            string details = string.Join("・", parts.Where(s => s.Length > 0));
            return details.Length == 0 ? name : $"{name}（{details}）";
        }
    }

    // スペーサーの厚さの説明(版 15)。外した厚さがあれば「0.550→0.540」、なければ入れた厚さだけ(版 14 までの行)。
    public static string ThicknessText(string removed, string inserted) =>
        removed.Length > 0 && inserted.Length > 0 ? $"{removed}→{inserted}" : inserted;

    // 外した厚さの差の説明(版 22)。ログ・取消の説明で入れた厚さの差と見分けるため「外した」を前に付ける(例「外した差-1μm」)。
    public static string RemovedDegreeText(string removedDegree) => removedDegree.Length > 0 ? "外した" + removedDegree : "";

    public static string PhaseDisplayName(string button) => button switch
    {
        "DCP" => "DC+5V",
        "DCN" => "DC-5V",
        _ => button.Length == 3 ? $"{button[..2]} 位相{button[2]}" : button
    };

    public static As100201PanelCommand Parse(string line) =>
        TryParse(line, out var result) ? result : throw new FormatException("タッチパネルの操作の行ではありません: " + line);

    public static bool TryParse(string line, out As100201PanelCommand result)
    {
        result = default;
        As100201PanelCommandKind? simple = line switch
        {
            "DONE" => As100201PanelCommandKind.Done,
            "UNDO" => As100201PanelCommandKind.Undo,
            "VALVE" => As100201PanelCommandKind.Valve,
            "REMEASURE" => As100201PanelCommandKind.Remeasure,
            "STOP" => As100201PanelCommandKind.Stop,
            "JUDGE" => As100201PanelCommandKind.Judge,
            "PAUSE" => As100201PanelCommandKind.Pause,   // 版 18
            _ => null
        };
        if (simple is As100201PanelCommandKind kind)
        {
            result = new(line, kind, null, "", "") { PhaseButton = "" };
            return true;
        }
        if (line == "DONE:FORCE")
        {
            result = new(line, As100201PanelCommandKind.Done, null, "", "") { PhaseButton = "", Force = true };   // 版 23
            return true;
        }
        if (line == "REMEASURE:OPS")
        {
            result = new(line, As100201PanelCommandKind.Remeasure, null, "", "") { PhaseButton = "", FromOperations = true };   // 版 24
            return true;
        }
        // 版 27: Tab5 の数字の画面で打ったシリアル番号。数字だけ(1〜8 桁)。番号の形にするのは PC(TryFormatSerial)。
        if (line.StartsWith("SERIAL:", StringComparison.Ordinal))
        {
            string[] s = line.Split(':');
            if (s.Length is < 2 or > 3 || (s.Length == 3 && s[2] != "CONTINUE")) return false;
            if (s[1].Length is 0 or > MaxSerialDigits || !s[1].All(char.IsAsciiDigit)) return false;
            result = new(line, As100201PanelCommandKind.Serial, null, "", "")
                { PhaseButton = "", SerialInput = s[1], ContinueExisting = s.Length == 3 };
            return true;
        }
        if (line.StartsWith("PHASE:", StringComparison.Ordinal))
        {
            string button = line["PHASE:".Length..];
            if (!PhaseButtons.Contains(button)) return false;
            result = new(line, As100201PanelCommandKind.Phase, null, "", "") { PhaseButton = button };
            return true;
        }
        if (line == "ACT:MAXFLOW:DONE")
        {
            // 版 14: 「測定中に動かした」の印は付かない(バルブを動かす操作ではないため)。
            result = new(line, As100201PanelCommandKind.MaxFlowCheck, As100201Operation.MaxFlow, "", "") { PhaseButton = "" };
            return true;
        }
        // 版 26: 波形がおかしい(判定の結果の画面)。:MOVED は付かない(バルブを動かす操作ではないため)。
        if (line.StartsWith("ACT:WAVEBAD:", StringComparison.Ordinal))
        {
            string[] w = line.Split(':');
            if (w.Length != 4) return false;
            string? side = w[2] switch { "PC" => "PC", "CR" => "CR", "BOTH" => WaveBadBothSides, _ => null };
            string? degree = w[3] switch { "FLOW" => WaveBadFlowDegree, "RISE" => WaveBadRiseDegree, "BOTH" => WaveBadBothDegree, _ => null };
            if (side is null || degree is null) return false;
            result = new(line, As100201PanelCommandKind.Operation, As100201Operation.WaveBad, "", degree) { PhaseButton = "", WaveSide = side };
            return true;
        }
        if (!line.StartsWith("ACT:", StringComparison.Ordinal)) return false;
        // 版 5: 後ろの :MOVED は印。外した残りを今までどおり読み、読めたら印を付ける(戻るには付かない)。
        if (line.EndsWith(MovedSuffix, StringComparison.Ordinal))
        {
            string body = line[..^MovedSuffix.Length];
            if (body.EndsWith(MovedSuffix, StringComparison.Ordinal) || !TryParse(body, out var inner) ||
                inner.Kind != As100201PanelCommandKind.Operation) return false;
            result = inner with { Line = line, Moved = true };
            return true;
        }
        string[] parts = line.Split(':');
        switch (parts[1])
        {
            case "MAG" when parts.Length == 2:
                result = new(line, As100201PanelCommandKind.Operation, As100201Operation.Magnetize, "", "") { PhaseButton = "" };
                return true;
            case "DEMAG" when parts.Length == 3 && parts[2] is "FULL" or "TAP":
                result = new(line, As100201PanelCommandKind.Operation, As100201Operation.Demagnetize, "",
                    parts[2] == "FULL" ? "しっかり" : "ちょんちょん") { PhaseButton = "" };
                return true;
            // 版 11(2026-12-01): ちょんちょんは合わせ始め(START)・合わせた(DONE)・戻る(CANCEL)。
            // 段階の無い ACT:DEMAG:TAP(版 10 まで)も上で読む(代わりのパネルなど。合わせた と同じく減磁を終えたものとして記録する)。
            // 版 17(2026-12-02): FAIL(合わせられない。波形を見てスペーサーなどを変えると決めた)を足した。
            case "DEMAG" when parts.Length == 4 && parts[2] == "TAP" && parts[3] is "START" or "DONE" or "FAIL" or "CANCEL":
                result = parts[3] == "CANCEL"
                    ? new(line, As100201PanelCommandKind.NozzleCancel, As100201Operation.Demagnetize, "", "ちょんちょん") { PhaseButton = "" }
                    : new(line, As100201PanelCommandKind.Operation, As100201Operation.Demagnetize, "", "ちょんちょん")
                    {
                        PhaseButton = "",
                        NozzleStep = parts[3] switch
                        {
                            "START" => As100201NozzleStep.Start,
                            "FAIL" => As100201NozzleStep.Failed,
                            _ => As100201NozzleStep.Aligned
                        }
                    };
                return true;
            // 版 9: CHECK(見ただけ。ノズルは動かしていない)を足した。
            // 版 16: FAIL(合わせられない)を足した。
            case "NOZZLE" when parts.Length == 4 && parts[2] is "P" or "R" && parts[3] is "START" or "DONE" or "CHECK" or "FAIL" or "CANCEL":
                var operation = parts[2] == "P" ? As100201Operation.NozzleP : As100201Operation.NozzleR;
                result = parts[3] == "CANCEL"
                    ? new(line, As100201PanelCommandKind.NozzleCancel, operation, "", "") { PhaseButton = "" }
                    : new(line, As100201PanelCommandKind.Operation, operation, "", "")
                    {
                        PhaseButton = "",
                        NozzleStep = parts[3] switch
                        {
                            "START" => As100201NozzleStep.Start,
                            "CHECK" => As100201NozzleStep.Checked,
                            "FAIL" => As100201NozzleStep.Failed,
                            _ => As100201NozzleStep.Aligned
                        }
                    };
                return true;
            // 版 19(2026-12-02): 手順外の手直しを始める(START)・終えた(DONE)。程度の列に「始め」「終え」。
            case "REWORK" when parts.Length == 3 && parts[2] is "START" or "DONE":
                result = new(line, As100201PanelCommandKind.Operation, As100201Operation.Rework, "",
                    parts[2] == "START" ? ReworkStartDegree : ReworkDoneDegree) { PhaseButton = "" };
                return true;
            // 版 20: 5 つ目は入れた厚さ、6 つ目は外した厚さ、7 つ目は入れた厚さの表示との差。
            // 版 22: 8 つ目に外した厚さの表示との差(版 20・21 の 7 つの形、版 15〜19 の差なしの形は受け付けない)。
            case "SPACER" when parts.Length == 8 && parts[2] is "P" or "R" && parts[3] is "UP" or "DOWN" &&
                IsThickness(parts[4]) && IsThickness(parts[5]) && TryDescribeDifference(parts[6], out string difference) &&
                TryDescribeDifference(parts[7], out string removedDifference):
                result = new(line, As100201PanelCommandKind.Operation,
                    parts[2] == "P" ? As100201Operation.SpacerP : As100201Operation.SpacerR,
                    parts[3] == "UP" ? "上げる" : "下げる", difference, parts[4])
                    { PhaseButton = "", RemovedThickness = parts[5], RemovedDegree = removedDifference };
                return true;
            default:
                return false;
        }
    }

    // 箱の表示の厚さ(mm)。「0.450」の形(整数 1 桁・小数 3 桁)だけ受け付ける。
    private static bool IsThickness(string text) =>
        text.Length == 5 && char.IsAsciiDigit(text[0]) && text[1] == '.' &&
        char.IsAsciiDigit(text[2]) && char.IsAsciiDigit(text[3]) && char.IsAsciiDigit(text[4]);

    // 表示との差(μm)。NA(測っていない)・0・+n・-n。台帳の「程度」の列に書く言葉にする(版 3〜14。版 20 で戻した)。
    private static bool TryDescribeDifference(string text, out string description)
    {
        description = "";
        if (text == NotMeasured)
        {
            description = "差未測定";
            return true;
        }
        if (text.Length == 0 || (text != "0" && text[0] is not ('+' or '-'))) return false;
        if (!int.TryParse(text, System.Globalization.NumberStyles.AllowLeadingSign, System.Globalization.CultureInfo.InvariantCulture, out int value) ||
            Math.Abs(value) > MaxThicknessDifferenceMicrometers || (value == 0 && text != "0")) return false;
        description = value == 0 ? "差0μm" : $"差{value:+0;-0}μm";
        return true;
    }
}
