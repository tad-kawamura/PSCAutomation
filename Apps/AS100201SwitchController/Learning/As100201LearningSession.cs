namespace PSCAutomation.Apps.AS100201SwitchController;

// 学習モードの記録の中身(SPEC_調整操作の記録.md「記録の考え方」「出力」「異常時」)。画面・機器に依存しない。
// 1 個体は「測定 → 操作 → … → 測定 → 完了」の列。台帳へ 1 行 1 出来事で追記し、測定のたびに xdt を保存する。
//   - 測定の行は LOGGER が止まった時点で書き(sw4 / 操作ボタン)、xdt は LOGGER の状態が停止に戻った時点で保存する
//     (停止直後はデータの読み出し中のことがあるため)。LOGGER が自動で止まったときは、停止に戻った時点で行と xdt を一緒に書く
//   - 完了のあとに操作が来たら「完了の取消」(同じ個体の続き)。測定の行がないのに操作が来たら「直前の測定なし」
//   - 取消は直前の測定か操作の 1 件だけ(測定は版 5、2026-11-26 から)。完了・番号のあとと、取り消したあとは取り消せない
//   - 台帳や xdt に書けなかったら止まる(Blocked)。測定の行と xdt は覚えておいて「再試行」で書き直す。
//     操作ボタンには NAK を返し、記録しない(再試行のあとに押し直してもらう)
//   - 2026-11-26 からシリアル番号で個体を分ける(SPEC_調整操作の記録.md「シリアル番号で管理する」)。番号は PC の画面で入れ、
//     起動直後と完了のあとは空。空の間は操作・完了・取消に NAK を返す(測定の開始は MainForm が止める)。
//     同じ番号をもう一度入れたら、台帳から数え直して続きにする。完了済みの番号の続きは、次の操作で「完了の取消」
internal sealed class As100201LearningSession
{
    private readonly IAs100201LearningLedger _ledger;
    private readonly Func<string, long> _saveXdt;
    private readonly Func<DateTime> _clock;
    private readonly Func<string, bool> _fileExists;
    private readonly Action<string> _createDirectory;
    private readonly List<PendingWrite> _pending = [];
    private string? _armedXdtPath;
    private As100201UndoTarget? _undoable;
    private bool _lastEventIsMeasurement;
    // ノズルの立ち上がりを合わせている途中(版 6)。合わせ始めの行と、その後に測ったか。
    private As100201UndoTarget? _nozzleStart;
    private bool _measuredSinceNozzleStart;
    // 版 10(2026-12-01、人の決定): 番号ごとに最初にノズルの P 側・R 側を確かめる(「合わせた」か「見ただけ」)。
    // 確かめた操作の行(その側で最初のもの)を覚える。番号を決めたとき(続きでも。アプリを開き直したときも最初から)と完了で消す。
    // 取り消したのがその行なら、その側は確かめていないに戻す。あとから同じ側を触り直した行を取り消しても戻さない
    // (両方済んだあとにノズルを触っても、確認の画面には戻さない。人の決定)。
    private As100201UndoTarget? _nozzleCheckedP, _nozzleCheckedR;
    // 版 14(2026-12-01、人の要望と決定): ノズルの確認(①)のあとに最大流量の確認(②)。「確認した」の行を覚える。
    // ①と同じく、着磁・減磁・スペーサーを記録したとき・番号を決めたとき・完了で消す。取り消したのがその行なら済んでいないに戻す。
    private As100201UndoTarget? _maxFlowChecked;
    // 版 19(2026-12-02、人の相談と選択): 手順外の手直しの「始め」の行。手直し中だけ入る(「終え」で消す)。
    // 番号を「続き」で入れ直したときは、台帳でその番号の最後の手直しの行が「始め」なら、その行から手直し中を続ける。
    private As100201UndoTarget? _reworkStart;
    // 版 23(2026-12-03、人の提案と選択): 最後の調整操作のあとの判定を合わせたもの。4 項目〇で完了できる。
    // 操作を記録したとき(ノズルの「見ただけ」と最大流量の「確認した」を除く)・番号を決めたとき・完了で消す。
    // 取り消したら、取り消した記録の前に戻す(As100201UndoTarget.JudgedBefore)。
    private As100201JudgeTally _judged = As100201JudgeTally.None;
    // 最後に書いた判定の行(版 26。波形異常の行のファイルと備考に使う)。番号を変えたら消す。
    private As100201LedgerRow? _lastJudge;

    private sealed record PendingWrite(string Description, Action Write);

    public const string StopBySwitch = "sw4";
    public const string StopByPanel = "操作ボタン";
    // 版 6(2026-11-27): Arduino のスイッチをなくし、止めるきっかけを Tab5 と PC の画面のボタンにした。
    public const string StopByPcButton = "PC の測定停止";
    public const string StopByPhase = "PC / CR";
    // 2026-12-03: Tab5 のボタン名は「再調整」に変えたが、台帳の停止のきっかけはこれまでの行と揃えるためこの言葉のまま。
    public const string StopByValve = "バルブを動かす";
    public const string StopByRemeasure = "測り直す";
    public const string StopByAligned = "合わせた";
    public const string StopByChecked = "見ただけ";   // 版 9
    public const string StopByFailed = "合わせられない";   // 版 16
    public const string StopByNozzleBack = "戻る";
    // Tab5 の「測定停止」(版 6 は通常モードだけ。版 7 で学習モードの 1 画面目にも置いた。2026-11-27 人の決定)。
    public const string StopByPanelStop = "Tab5 の測定停止";
    public const string StopByLogger = "LOGGER の停止";
    // 測定中の取り込みに失敗して、アプリが LOGGER を止めた(SPEC_測定中の取り込み.md、2026-11-11)。
    public const string StopByCapture = "取り込み異常";
    // 判定ボタン(版 13)。
    public const string StopByJudge = "判定";
    // 一時停止(版 18、2026-12-02 人の要望。話しかけられたりして作業が止まるとき)。
    public const string StopByPause = "一時停止";
    // 最大流量の確認の「確認した」(版 14)。
    public const string StopByMaxFlowChecked = "確認した";
    // 手順外の手直しを始める・終えた(版 19)。
    public const string StopByReworkStart = "手直しを始める";
    public const string StopByReworkDone = "手直しを終えた";
    // 早送りのあと発振器を 0.02 Hz に戻せなかった(2026-12-03、早送り)。
    public const string StopByFastForwardFailed = "早送りの戻し失敗";
    // 手直し中の測定の行の備考(版 19。学習側はこの行を使わない)。
    public const string ReworkingNote = "手直し中";
    // 手直し中に断るときの返事(版 19。Tab5 の下の帯に出る)。
    // 判定が合格になっていないのに DONE が届いたとき(版 23。Tab5 は確認の画面を出して DONE:FORCE を送るので、行き違いの守り)。
    public const string NakJudgeNotPassed = "判定が合格になっていません";
    public const string NakReworkingDone ="手直し中です（「手直しを終えた」を押してから完了してください）";
    public const string NakReworkingOperation = "手直し中です（手直しの中身は記録しません。「手直しを終えた」を押してから操作を記録してください）";
    public const string NakReworkingAlready = "手直し中です（もう始めています）";
    public const string NakReworkNotStarted = "手直しを始めていません";
    public const string NakNotMeasuring = "測っていません（PC / CR を押して測ってから判定してください）";
    // 番号が空の間にパネルの操作・完了・取消が届いたときの返事(Tab5 の下の帯に出る)。
    // Tab5 は「（」の前を大きく、括弧の中を下の行に出す(版 7、2026-11-27 人の指摘: 押したボタンより、番号が無いから操作できないと伝える)。
    public const string NakNoSerial = "シリアル番号が入っていないため、操作できません（PC の画面の「シリアル番号」に番号を入れて「決定」を押してください）";

    public As100201LearningSession(IAs100201LearningLedger ledger, Func<string, long> saveXdt,
        Func<DateTime>? clock = null, Func<string, bool>? fileExists = null, Action<string>? createDirectory = null)
    {
        _ledger = ledger;
        _saveXdt = saveXdt;
        _clock = clock ?? (() => DateTime.Now);
        _fileExists = fileExists ?? File.Exists;
        _createDirectory = createDirectory ?? (path => Directory.CreateDirectory(path));
    }

    // 保存先フォルダー。exe の隣の「学習データ」(2026-11-10 人の決定。それまでは雛形と同じフォルダー)。
    // 台帳はこの直下(呼び出し側が ledger に渡す)、xdt はシリアル番号のフォルダー SaveDirectory\SN145\ に置く
    // (2026-11-26。それまでは日付フォルダー)。無ければ作る。
    public string SaveDirectory { get; init; } = "";
    public string LedgerLocation => _ledger.Location;

    public event Action<string>? Log;

    // 台帳か xdt に書けず、保存できるまで止めている。
    public bool Blocked { get; private set; }
    public string? BlockReason { get; private set; }
    // 止まった測定の xdt をまだ保存していない(LOGGER の停止待ち)。
    public bool HasArmedWaveform => _armedXdtPath is not null;
    public int MeasurementCount { get; private set; }
    public int OperationCount { get; private set; }
    public bool Completed { get; private set; }
    public int PendingCount => _pending.Count;
    // 今の個体のシリアル番号(SN145 の形)。起動直後と完了のあとは null(入れるまで測定・操作を受け付けない)。
    public string? SerialNumber { get; private set; }
    // ノズルの立ち上がりを合わせている側('P' / 'R')。合わせていなければ null(版 6)。
    public char? AligningNozzleSide => _nozzleStart?.Row.Operation switch
    {
        "ノズル P" => 'P',
        "ノズル R" => 'R',
        _ => null
    };
    // ちょんちょんで合わせている途中(版 11。合わせ始めの行は操作「減磁」)。
    public bool AligningTap => _nozzleStart?.Row.Operation == "減磁";
    // 合わせている画面へ Tab5 を戻す行(「合わせた」を取り消したとき)。合わせていなければ null。
    public string? AligningGotoLine => AligningNozzleSide is char side ? As100201PanelProtocol.GotoNozzle(side)
        : AligningTap ? As100201PanelProtocol.GotoTap : null;

    // 今の番号のノズルを確かめたか(版 10)。番号が無いときは false。
    public bool NozzleCheckedP => SerialNumber is not null && _nozzleCheckedP is not null;
    public bool NozzleCheckedR => SerialNumber is not null && _nozzleCheckedR is not null;
    public bool NozzleChecksDone => NozzleCheckedP && NozzleCheckedR;
    // Tab5 へ知らせる行(NOZZLECHECK:)。
    public string NozzleCheckLine() => As100201PanelProtocol.NozzleCheck(NozzleCheckedP, NozzleCheckedR);
    // 今の番号の最大流量の確認(②)が済んだか(版 14)。番号が無いときは false。
    public bool MaxFlowChecked => SerialNumber is not null && _maxFlowChecked is not null;
    // Tab5 へ知らせる行(MAXFLOWCHECK:)。
    public string MaxFlowCheckLine() => As100201PanelProtocol.MaxFlowCheck(MaxFlowChecked);
    // 今の番号が手順外の手直しの途中か(版 19)。番号が無いときは false。
    public bool Reworking => SerialNumber is not null && _reworkStart is not null;
    // Tab5 へ知らせる行(REWORK:)。
    public string ReworkLine() => As100201PanelProtocol.Rework(Reworking);
    // 今の番号の完了の前の判定(版 23)。番号が無いときは何も判定していない。
    public As100201JudgeTally Judged => SerialNumber is null ? As100201JudgeTally.None : _judged;
    // Tab5 へ知らせる行(JUDGEOK:)。
    public string JudgeOkLine() => Judged.PanelLine();

    public string StateText => Blocked
        ? $"保存できず停止中：{BlockReason}"
        : SerialNumber is null
            ? "シリアル番号を入れてください（入れるまで測定・操作を受け付けません）"
            : $"記録中：{SerialNumber}　この個体の測定 {MeasurementCount} 回・操作 {OperationCount} 回" + (Completed ? "（完了済み）" : "") +
              (Reworking ? "　手直し中（手順外。測定は学習に使いません）" : "");

    // 番号が無いときの xdt の置き場(番号を入れずに LOGGER が止まったときなど。ふだんは使わない。AI の仮決め)。
    public const string NoSerialFolderName = "番号なし";

    // 入れた文字をシリアル番号にする: 数字だけ(先頭の SN は付けても付けなくてもよい)。3 桁にそろえ、1000 以上はそのまま。
    // 0 と 6 桁以上は受け付けない(打ち間違いとみなす。AI の仮決め)。
    public static bool TryFormatSerial(string? input, out string serial, out string error)
    {
        serial = "";
        string text = (input ?? "").Trim();
        if (text.StartsWith("SN", StringComparison.OrdinalIgnoreCase)) text = text[2..].Trim();
        if (text.Length == 0) { error = "シリアル番号を数字で入れてください。"; return false; }
        if (!text.All(char.IsAsciiDigit)) { error = "シリアル番号は数字だけで入れてください（SN は自動で付きます）：" + input; return false; }
        string digits = text.TrimStart('0');
        if (digits.Length == 0) { error = "シリアル番号に 0 は使えません。"; return false; }
        if (digits.Length > 5) { error = "シリアル番号の桁が多すぎます：" + input; return false; }
        serial = "SN" + digits.PadLeft(3, '0');
        error = "";
        return true;
    }

    // ファイル名: yyyyMMdd_HHmmss_<番号>_<側>.xdt(側は PC / CR、2 回押しは PC2 / CR2。側が無ければ側を付けない)。
    // 同じ秒に 2 つできたら _2, _3 … を付ける(2026-11-09 人の決定。台帳の行と 1 対 1)。
    // 置き場はシリアル番号のフォルダー SaveDirectory\SN145\(2026-11-26 人の決定。それまでは日付フォルダー)。
    public string BuildXdtPath(DateTime time, string sideCode)
    {
        var culture = System.Globalization.CultureInfo.InvariantCulture;
        string directory = Path.Combine(SaveDirectory, SerialNumber ?? NoSerialFolderName);
        string stem = time.ToString("yyyyMMdd_HHmmss", culture) + (SerialNumber is null ? "" : "_" + SerialNumber) +
            (sideCode.Length == 0 ? "" : "_" + sideCode);
        string path = Path.Combine(directory, stem + ".xdt");
        for (int n = 2; _fileExists(path); n++) path = Path.Combine(directory, $"{stem}_{n}.xdt");
        return path;
    }

    // 台帳にある、ある番号の今までの記録(続きとして数え直すため)。
    public sealed record SerialHistory(string SerialNumber, int MeasurementCount, int OperationCount, bool Completed,
        bool LastIsMeasurement, DateTime LastTime)
    {
        // 手順外の手直しの途中で終わっていれば、その「始め」の行(版 19)。手直し中でなければ null。
        public As100201LedgerRow? ReworkStartRow { get; init; }

        // 今までの記録の文(PC の確認の窓と Tab5 の確かめの画面(版 27)で同じ言葉)。例「未完了・測定 12 回・操作 8 回（最後の記録 2026-12-04 10:56）」
        public string Summary =>
            $"{(Completed ? "完了済み" : "未完了")}・測定 {MeasurementCount} 回・操作 {OperationCount} 回" +
            $"（最後の記録 {LastTime.ToString("yyyy-MM-dd HH:mm", System.Globalization.CultureInfo.InvariantCulture)}）";
    }

    // 台帳からその番号の記録を探す。無ければ null。台帳を読めなければ例外(呼び出し側で知らせる)。
    public SerialHistory? FindSerial(string serial) => BuildHistory(_ledger.ReadRows(), serial);

    // 台帳の行から、その番号の測定・操作の回数と完了かどうかを数える。取消は直前の操作を消す(押した・番号の行は数えない)。
    public static SerialHistory? BuildHistory(IEnumerable<As100201LedgerRow> rows, string serial)
    {
        // 版 19: 取り消されずに残った操作の行も持つ(最後の手順外の手直しの行が「始め」なら手直し中)。
        var events = new List<(As100201LedgerEventKind Kind, As100201LedgerRow Row)>();
        int measurements = 0, operations = 0;
        bool completed = false, found = false;
        DateTime last = default;
        foreach (var row in rows)
        {
            if (row.SerialNumber != serial) continue;
            found = true;
            last = row.Time;
            switch (row.Kind)
            {
                case As100201LedgerEventKind.Measurement:
                    measurements++;
                    events.Add((row.Kind, row));
                    break;
                case As100201LedgerEventKind.Operation:
                    operations++;
                    completed = false;
                    events.Add((row.Kind, row));
                    break;
                case As100201LedgerEventKind.Done:
                    completed = true;
                    events.Add((row.Kind, row));
                    break;
                case As100201LedgerEventKind.Undo:
                    // 「ファイル」列があるのは測定の取消(版 5)、無いのは操作の取消。
                    bool measurementUndo = row.File.Length > 0;
                    var undone = measurementUndo ? As100201LedgerEventKind.Measurement : As100201LedgerEventKind.Operation;
                    int index = events.FindLastIndex(e => e.Kind == undone);
                    if (index >= 0)
                    {
                        events.RemoveAt(index);
                        if (measurementUndo) measurements--;
                        else operations--;
                    }
                    break;
            }
        }
        if (!found) return null;
        var lastRework = events.LastOrDefault(e => e.Kind == As100201LedgerEventKind.Operation &&
            e.Row.Operation == As100201PanelCommand.ReworkText).Row;
        return new SerialHistory(serial, measurements, operations, completed,
            events.Count > 0 && events[^1].Kind == As100201LedgerEventKind.Measurement, last)
        {
            ReworkStartRow = lastRework?.Degree == As100201PanelCommand.ReworkStartDegree ? lastRework : null
        };
    }

    // 台帳を読めるか・列の形が合うかを確かめる(起動時)。読めなければ止めて理由を出す(「再試行」で確かめ直す)。
    public bool CheckLedger()
    {
        try
        {
            _ledger.ReadRows();
            return true;
        }
        catch (Exception ex) when (IsWriteFailure(ex))
        {
            Block("台帳を読めません：" + ex.Message);
            return false;
        }
    }

    // PC の画面でシリアル番号を決めた。番号の行を書き、台帳の記録から回数と完了かどうかを引き継ぐ。
    // history: FindSerial の結果(新しい番号なら null)。続きにするかの確認は呼び出し側(画面)で済ませておく。
    // 書けなければ止めて false(番号は変えない)。
    public bool SelectSerial(string serial, SerialHistory? history)
    {
        if (Blocked)
        {
            Log?.Invoke($"シリアル番号 {serial} は、保存できるまで決められません（{BlockReason}）。");
            return false;
        }
        var notes = new List<string>
        {
            history is null ? "新規" : history.Completed ? "続き（完了済み）" : "続き（未完了）"
        };
        string? previous = SerialNumber;
        bool previousUnfinished = previous is not null && previous != serial && !Completed;
        if (previousUnfinished) notes.Add($"前の番号 {previous} は完了せず切り替え");
        var row = new As100201LedgerRow(_clock(), As100201LedgerEventKind.SerialSet)
        {
            SerialNumber = serial,
            Note = string.Join("、", notes)
        };
        if (!TryWrite("番号の行", row, out _)) return false;
        SerialNumber = serial;
        MeasurementCount = history?.MeasurementCount ?? 0;
        OperationCount = history?.OperationCount ?? 0;
        Completed = history?.Completed ?? false;
        _lastEventIsMeasurement = history?.LastIsMeasurement ?? false;
        _undoable = null;
        _nozzleStart = null;
        _nozzleCheckedP = _nozzleCheckedR = null;   // 版 10: 番号を決めたら(続きでも)ノズルの確認から
        _maxFlowChecked = null;                     // 版 14: 最大流量の確認も
        _judged = As100201JudgeTally.None;          // 版 23: 完了の前の判定も
        _lastJudge = null;                          // 版 26
        bool previousReworking = previous is not null && previous != serial && _reworkStart is not null;
        // 版 19: 手直しの途中で終わっていた番号の続きなら、手直し中から続ける(取り消せる記録にはしない)。
        _reworkStart = history?.ReworkStartRow is As100201LedgerRow reworkRow
            ? new As100201UndoTarget(reworkRow, MeasurementBefore: false, IsMeasurement: false)
            : null;
        if (previousUnfinished) Log?.Invoke($"{previous} は完了せずに次の番号へ切り替えました。" + (previousReworking ? "（手直し中のまま）" : ""));
        if (_reworkStart is not null) Log?.Invoke($"{serial} は手順外の手直しの途中です（台帳の最後の手直しの行が「始め」）。手直し中として続けます。");
        Log?.Invoke(history is null
            ? $"シリアル番号 {serial} を記録します（新規）。"
            : $"シリアル番号 {serial} の続きを記録します（{(history.Completed ? "完了済み" : "未完了")}、これまでの測定 {history.MeasurementCount} 回・操作 {history.OperationCount} 回）。");
        return true;
    }

    // 台帳の「ファイル」列: 台帳のフォルダーからの相対パス(番号のフォルダー\ファイル名)。
    public static string LedgerFileText(string xdtPath) =>
        Path.Combine(Path.GetFileName(Path.GetDirectoryName(xdtPath)) ?? "", Path.GetFileName(xdtPath));

    // LOGGER を止めた(sw4 か操作ボタン)。測定の行を書き、xdt の保存を停止待ちにする。
    public void MeasurementStopped(string side, string sideCode, string phase, string trigger)
    {
        DateTime now = _clock();
        string path = BuildXdtPath(now, sideCode);
        var row = BuildMeasurementRow(now, side, phase, trigger, path);
        _armedXdtPath = path;
        WriteOrQueue("測定の行", row);
    }

    // LOGGER の状態が停止に戻った。止めてあった測定の xdt を保存する。止めていなければ(自動で止まった)行も書く。
    // features: 測定中に取り込んで加工した値(SPEC_測定中の取り込み.md)。xdt の後に、同じ名前の .csv で書く。
    // 書けなければ xdt と同じく覚えておいて止め、「再試行」で書き直す。
    public void MeasurementCompleted(string side, string sideCode, string phase, As100201FeatureTable? features = null)
    {
        string? path = _armedXdtPath;
        if (path is null)
        {
            DateTime now = _clock();
            path = BuildXdtPath(now, sideCode);
            WriteOrQueue("測定の行", BuildMeasurementRow(now, side, phase, StopByLogger, path));
        }
        _armedXdtPath = null;
        string target = path;
        RunOrQueue("xdt の保存", () => SaveWaveform(target));
        if (features is not null)
        {
            string csv = FeaturesPath(target);
            RunOrQueue("取り込みの CSV", () => SaveFeatures(features, csv));
        }
    }

    // PC_go / CR_go で WF1973 を出し直した(2026-11-12。SPEC_測定中の取り込み.md「押した瞬間の記録」)。
    // 区間をあとで切り出せるよう、押すたびに「押した」行を足す。細かい値は「備考」に書く(形は試しながら変える。AI の仮決め)。
    //   secondsSinceStart / pointCount: 測定中なら F8 からの秒と、そのときの LOGGER の点数。測定していなければ null
    //   countProblem: 測定中なのに点数を読めなかったときの理由
    // 押した行は個体の数え方・「直前の測定なし」・取消の対象を変えない(調整の操作ではないため)。
    // 書けなければ測定の行と同じく覚えておいて止め、「再試行」で書き直す。
    // extraNote: 早送り(2026-12-03)の様子(「早送り 0.2Hz・3.1 秒・着いた点 N」「跳ばした」など)。備考の最後に足す。
    // pressedAt: 早送りは着いてから書くので、押した時刻を渡す(無ければ今)。
    public void WaveformRestarted(string side, string phase, double? secondsSinceStart, long? pointCount, string? countProblem = null,
        string? extraNote = null, DateTime? pressedAt = null)
    {
        DateTime now = pressedAt ?? _clock();
        var culture = System.Globalization.CultureInfo.InvariantCulture;
        var notes = new List<string> { now.ToString("HH:mm:ss.fff", culture) };
        if (secondsSinceStart is double seconds) notes.Add("F8 から " + seconds.ToString("0.000", culture) + " 秒");
        else notes.Add("測定していないとき");
        if (pointCount is long count) notes.Add($"点数 {count}（xdt の {count + 1} 点目から後）");
        else if (countProblem is not null) notes.Add("点数を読めず：" + countProblem);
        if (extraNote is { Length: > 0 }) notes.Add(extraNote);
        var row = new As100201LedgerRow(now, As100201LedgerEventKind.Pressed)
        {
            SerialNumber = SerialNumber ?? "",
            Side = side,
            Phase = phase,
            Note = string.Join("、", notes)
        };
        WriteOrQueue("押した行", row);
        // 書けなかった(待たせた)ときは WriteOrQueue / Block がログを出す。
        if (!Blocked) Log?.Invoke($"押した {(side.Length == 0 ? "（側なし）" : side)}（位相 {phase}°）を台帳に記録：{row.Note}");
    }

    // 取り込みの CSV: xdt と同じフォルダー・同じ名前で拡張子だけ .csv。
    public static string FeaturesPath(string xdtPath) => Path.ChangeExtension(xdtPath, ".csv");

    private void SaveFeatures(As100201FeatureTable features, string path)
    {
        if (Path.GetDirectoryName(path) is { Length: > 0 } directory) _createDirectory(directory);
        features.Write(path);
        Log?.Invoke($"取り込みの CSV を保存：{LedgerFileText(path)}（{features.Rows.Count} 行）");
    }

    private As100201LedgerRow BuildMeasurementRow(DateTime now, string side, string phase, string trigger, string path)
    {
        // 個体の区切りはシリアル番号(2026-11-26)。完了済みの番号の続きで測っても、同じ個体のまま数える
        // (それまでは「完了の次の測定から新しい個体」として数え直していた)。
        MeasurementCount++;
        bool measurementBefore = _lastEventIsMeasurement;
        _lastEventIsMeasurement = true;
        if (_nozzleStart is not null) _measuredSinceNozzleStart = true;
        var row = new As100201LedgerRow(now, As100201LedgerEventKind.Measurement)
        {
            SerialNumber = SerialNumber ?? "",
            Side = side,
            Phase = phase,
            StopTrigger = trigger,
            File = LedgerFileText(path),
            // 版 19: 手順外の手直しの途中の測定には「手直し中」(学習側はこの行を使わない)。
            Note = string.Join("、", new[] { side.Length == 0 ? "位相の出し直しなし" : "", Reworking ? ReworkingNote : "" }.Where(s => s.Length > 0))
        };
        // 版 5(2026-11-26): 直前の測定も取消で「使わない」にできる。
        // 版 23: 取り消したら、この測定で出た判定も消す(測定の前の判定に戻す)。
        _undoable = new As100201UndoTarget(row, measurementBefore, IsMeasurement: true) { JudgedBefore = _judged };
        return row;
    }

    private void SaveWaveform(string path)
    {
        if (Path.GetDirectoryName(path) is { Length: > 0 } directory) _createDirectory(directory);
        long result = _saveXdt(path);
        if (result != 0)
            throw new InvalidOperationException($"WAVE LOGGER が xdt を保存できませんでした（戻り値 {result}）：{path}");
        LastSavedXdtPath = path;
        Log?.Invoke("xdt を保存：" + LedgerFileText(path));
    }

    // 最後に保存できた xdt(判定ボタンで読む。版 13)。呼び出し側が判定の前に null にして、保存されたかを見る。
    public string? LastSavedXdtPath { get; set; }

    // 判定ボタンを断る理由(版 13)。番号が無い・保存を止めている・読む測定が無いときは断る。断らないときは null。
    // 版 14(2026-12-01、人の要望「測定停止の波形も判定したい」): 測っていなくても、直前の記録が止めた測定で、その xdt を
    // 保存し終えていれば、それを読む(StoppedMeasurementXdt)。直前の記録が操作なら断る(前の測定を、そのあとの操作のあとに
    // 判定してしまわないため)。保存がまだなら、少し待ってもらう。
    public string? JudgeRefusal(bool measuring) => ReadRefusal(measuring, NakNotMeasuring);

    // 最大流量の確認の「確認した」を断る理由(版 14)。判定と同じ決まり。
    public string? MaxFlowRefusal(bool measuring) => ReadRefusal(measuring, NakMaxFlowNotMeasured);
    public const string NakMaxFlowNotMeasured = "測っていません（PC と CR を続けて測ってから「確認した」を押してください）";

    private string? ReadRefusal(bool measuring, string notMeasured) =>
        SerialNumber is null ? NakNoSerial
        : Blocked ? "保存できるまで記録を止めています。再試行してください"
        : measuring ? null
        : _armedXdtPath is not null && UndoTarget is { IsMeasurement: true } ? "波形を保存しています（少し待ってから押し直してください）"
        : StoppedMeasurementXdt is null ? notMeasured
        : null;

    // 直前の記録が止めた測定で、その xdt を保存し終えていれば、その xdt(版 14)。それ以外は null。
    public string? StoppedMeasurementXdt =>
        UndoTarget is { IsMeasurement: true } target && LastSavedXdtPath is string path && LedgerFileText(path) == target.Row.File
            ? path : null;

    // 最大流量の確認の「確認した」(版 14)。読んだ結果(note)を備考に書いた操作「最大流量の確認」の行を足し、②を済んだにする。
    // xdt は「ファイル」列に書く(判定の行と同じ)。書けなければ止めて NAK の行を返す。書けたら null。
    public string? RecordMaxFlowCheck(string xdtPath, string note)
    {
        var command = new As100201PanelCommand("ACT:MAXFLOW:DONE", As100201PanelCommandKind.Operation, As100201Operation.MaxFlow, "", "")
        {
            PhaseButton = ""
        };
        string? refusal = SerialNumber is null ? As100201PanelProtocol.Nak(NakNoSerial)
            : Blocked ? As100201PanelProtocol.Nak("保存できるまで記録を止めています。再試行してください")
            : Reworking ? As100201PanelProtocol.Nak(NakReworkingOperation)   // 版 19(Tab5 は手直し中に②を出さない)
            : null;
        if (refusal is not null) return refusal;
        string reply = RecordOperation(command, note, LedgerFileText(xdtPath));
        if (!reply.StartsWith("ACK:", StringComparison.Ordinal)) return reply;
        _maxFlowChecked = _undoable;
        Log?.Invoke($"{SerialNumber} の最大流量の確認が済みました（Tab5 で着磁・減磁・スペーサーに進めます）。");
        return null;
    }

    // 判定の行(版 13)。測定の行(停止のきっかけ「判定」)のあとに書く。個体の数え方・「直前の測定なし」・取消の対象は変えない
    // (判定は記録を変えないため)。書けなければ止めて false。
    public bool RecordJudgement(string xdtPath, string note)
    {
        var row = new As100201LedgerRow(_clock(), As100201LedgerEventKind.Judge)
        {
            SerialNumber = SerialNumber ?? "",
            File = LedgerFileText(xdtPath),
            Note = note
        };
        if (!TryWrite("判定の行", row, out _)) return false;
        _lastJudge = row;   // 版 26: 「波形がおかしい」の行に、どの判定を不合格にしたかを書く
        Log?.Invoke("判定を台帳に記録：" + note);
        return true;
    }

    // 判定の行を書き、完了の前の判定に合わせる(版 23)。書けなければ止めて false(合わせない)。
    public bool RecordJudgement(string xdtPath, As100201JudgeResult result)
    {
        if (!RecordJudgement(xdtPath, result.LedgerNote())) return false;
        _judged = _judged.Merge(result);
        Log?.Invoke("完了の判定：" + _judged.Summary +
            (_judged.Passed ? "（そろいました。完了できます）" : $"（あと {_judged.MissingText}）"));
        return true;
    }

    // パネルの行を 1 つ処理し、パネルへ返す行(ACK / NAK)を返す。
    // 発振器・バルブを動かす・測り直す・測定停止(版 6)は台帳に書かない(測定の行と押した行は呼び出し側の MainForm が書く)。
    // 「バルブを動かす」を断る理由(2026-11-27 人の指摘)。番号が入っていない間は操作を記録できないので、操作の画面へ進ませない。
    // 測っている間は、止めて保存するのを優先して受け付ける(断ると測定が止まらない)。断らないときは null。
    // 版 19: 手順外の手直しの途中も断る(手直しの中身は記録しないため。Tab5 は手直し中に「バルブを動かす」を出さない)。
    public string? ValveRefusal(bool measuring) => !measuring && SerialNumber is null ? NakNoSerial
        : Reworking ? NakReworkingOperation
        : null;

    // 取消の確認に出す行(LAST:)。番号が入っていない間は、取消そのものを断る理由(LAST:X:)を出す(2026-11-27 人の指摘)。
    public string LastLine() => !Blocked && SerialNumber is null
        ? As100201PanelProtocol.LastRefused(NakNoSerial)
        : As100201PanelProtocol.Last(UndoTarget);

    public string HandleCommand(As100201PanelCommand command)
    {
        if (command.Kind is As100201PanelCommandKind.Phase or As100201PanelCommandKind.Valve or
            As100201PanelCommandKind.Remeasure or As100201PanelCommandKind.Stop or As100201PanelCommandKind.Judge or
            As100201PanelCommandKind.MaxFlowCheck or As100201PanelCommandKind.Pause) return As100201PanelProtocol.Ack(command);
        if (Blocked)
        {
            Log?.Invoke($"{command.DisplayName} を受信しましたが、保存できるまで記録を止めています（{BlockReason}）。");
            return As100201PanelProtocol.Nak("保存できるまで記録を止めています。再試行してください");
        }
        if (SerialNumber is null)
        {
            Log?.Invoke($"{command.DisplayName} を受信しましたが、シリアル番号が入っていないため記録しません（PC の画面で入れてください）。");
            return As100201PanelProtocol.Nak(NakNoSerial);
        }
        if (ReworkRefusal(command) is string reworkRefusal)
        {
            Log?.Invoke($"{command.DisplayName}：{reworkRefusal}");
            return As100201PanelProtocol.Nak(reworkRefusal);
        }
        return command.Kind switch
        {
            As100201PanelCommandKind.Operation when command.IsWaveBad => RecordWaveBad(command),
            As100201PanelCommandKind.Operation => RecordOperation(command),
            As100201PanelCommandKind.Done => RecordDone(command),
            As100201PanelCommandKind.NozzleCancel => RecordNozzleCancel(command),
            _ => RecordUndo(command)
        };
    }

    // 手順外の手直し(版 19)で断る理由。手直し中は完了とほかの操作を断り(取消・戻るは受け付ける)、
    // 始めていないのに「終えた」、始めているのに「始める」も断る。断らないときは null。
    private string? ReworkRefusal(As100201PanelCommand command)
    {
        if (command.IsReworkStart || command.IsWaveBad) return Reworking ? NakReworkingAlready : null;   // 版 26: 波形異常も手直しを始める
        if (command.IsReworkDone) return Reworking ? null : NakReworkNotStarted;
        if (!Reworking) return null;
        return command.Kind switch
        {
            As100201PanelCommandKind.Done => NakReworkingDone,
            As100201PanelCommandKind.Operation => NakReworkingOperation,
            _ => null
        };
    }

    // 合わせている途中に、その「合わせた」「戻る」でない記録が来た(Tab5 の電源が切れた・アプリを起動し直したなど)。
    // 備考に「ノズル P の合わせた なし」を足し、合わせている状態を終える(AI の仮決め。SPEC_調整操作の記録.md「版 6 の変更」)。
    private void EndNozzleWithoutAligned(List<string> notes)
    {
        if (_nozzleStart is not As100201UndoTarget start) return;
        notes.Add(start.Row.Operation + " の合わせた なし");
        _nozzleStart = null;
    }

    // ノズルの画面の「戻る」(押し間違い、版 6)。合わせ始めの行を取り消す行を足す(測ったものは測定のまま残る)。
    // 版 11: ちょんちょんの画面の「戻る」も同じ(合わせ始めの行の操作は「減磁」)。
    private string RecordNozzleCancel(As100201PanelCommand command)
    {
        if (_nozzleStart is not As100201UndoTarget start || start.Row.Operation != command.OperationText)
        {
            Log?.Invoke($"{command.DisplayName}：取り消す合わせ始めの記録がありません（何も記録しません）。");
            return As100201PanelProtocol.Ack(command);
        }
        var row = new As100201LedgerRow(_clock(), As100201LedgerEventKind.Undo)
        {
            SerialNumber = SerialNumber ?? "",
            Operation = start.Row.Operation,
            Note = "取消の対象: " + start.Description + "（戻る）"
        };
        if (!TryWrite("取消の行", row, out string nak)) return nak;
        OperationCount--;
        // 合わせ始めのあとに測っていなければ、合わせ始めの前の状態に戻す。測っていれば直前は測定のまま。
        if (!_measuredSinceNozzleStart) _lastEventIsMeasurement = start.MeasurementBefore;
        // 版 23: 合わせ始めで消した判定も、そのあと測っていなければ戻す(測っていれば、そのあとの判定のまま)。
        if (!_measuredSinceNozzleStart && start.JudgedBefore is As100201JudgeTally judgedBefore) _judged = judgedBefore;
        _nozzleStart = null;
        _undoable = null;
        Log?.Invoke($"取消を記録：{start.Description} を無効にしました（{(AligningTapRow(start) ? "ちょんちょん" : "ノズル")}の画面の「戻る」）");
        return As100201PanelProtocol.Ack(command);
    }

    // firstNote / file: 最大流量の確認(版 14)の備考の先頭(読んだ結果)と、読んだ xdt。ほかの操作は空。
    private string RecordOperation(As100201PanelCommand command, string firstNote = "", string file = "")
    {
        var notes = new List<string>();
        if (firstNote.Length > 0) notes.Add(firstNote);
        // 版 6: ノズルの段階(合わせ始め / 合わせた)を備考の先頭に書く。かかった時間は 2 行の日時の差で、画面には出さない。
        if (command.NozzleStepText.Length > 0) notes.Add(command.NozzleStepText);
        // 「見ただけ」(版 9)・「合わせられない」(版 16)も「合わせた」と同じく、合わせている状態を終える(取り消すと合わせている状態に戻る)。
        bool endsNozzle = command.NozzleStep is As100201NozzleStep.Aligned or As100201NozzleStep.Checked or As100201NozzleStep.Failed;
        bool alignedOwnNozzle = endsNozzle &&
            _nozzleStart is { } open && open.Row.Operation == command.OperationText;
        if (endsNozzle && _nozzleStart is null) notes.Add("合わせ始め なし");
        var endedNozzle = _nozzleStart;
        if (!alignedOwnNozzle) EndNozzleWithoutAligned(notes);
        bool cancelsDone = Completed;
        if (cancelsDone) notes.Add("完了の取消");
        bool measurementBefore = _lastEventIsMeasurement;
        if (!measurementBefore) notes.Add("直前の測定なし");
        // 版 5(2026-11-26): パネルを押す前に、測定したまま手を動かした印。直前の測定は途中で弁が変わっている。
        if (command.Moved) notes.Add(As100201PanelCommand.MovedText);
        var row = new As100201LedgerRow(_clock(), As100201LedgerEventKind.Operation)
        {
            SerialNumber = SerialNumber ?? "",
            Operation = command.OperationText,
            Direction = command.Direction,
            Degree = command.Degree,
            Thickness = command.Thickness,
            RemovedThickness = command.RemovedThickness,
            RemovedDegree = command.RemovedDegree,
            File = file,
            Note = string.Join("、", notes)
        };
        if (!TryWrite("操作の行", row, out string nak))
        {
            _nozzleStart = endedNozzle;   // 書けなければ合わせている状態も元のまま
            return nak;
        }
        if (cancelsDone) Completed = false;
        OperationCount++;
        _lastEventIsMeasurement = false;
        _undoable = new As100201UndoTarget(row, measurementBefore, IsMeasurement: false) { Label = command.NozzleStepText, JudgedBefore = _judged };
        // 版 23: 調整したので、完了の前の判定を消す(取り消せば戻す)。ノズルの「見ただけ」と最大流量の「確認した」は部品を触らないので消さない。
        if (command.NozzleStep != As100201NozzleStep.Checked && command.Operation != As100201Operation.MaxFlow && _judged != As100201JudgeTally.None)
        {
            _judged = As100201JudgeTally.None;
            Log?.Invoke($"{command.OperationText} を記録したので、完了の前の判定を消しました（調整のあとにもう一度判定してください）。");
        }
        if (command.NozzleStep == As100201NozzleStep.Start)
        {
            _nozzleStart = _undoable;
            _measuredSinceNozzleStart = false;
        }
        else if (alignedOwnNozzle)
        {
            // 「合わせた」を取り消したら、合わせている状態に戻す(合わせ始めを覚えておく)。
            _undoable = _undoable with { ReopensNozzle = endedNozzle };
            _nozzleStart = null;
        }
        Log?.Invoke($"操作 {command.DisplayName} を記録" + (notes.Count == 0 ? "" : $"（{row.Note}）"));
        // 版 16: 「合わせられない」はノズルの確認が済んだことにしない(次に着磁・減磁・スペーサーを選び、①からやり直す)。
        if (endsNozzle && command.NozzleStep != As100201NozzleStep.Failed) RememberNozzleCheck(command.NozzleSide, _undoable);
        // 版 11(2026-12-01、人の決定「減磁はすべて」): 減磁はバルブを動かしたことになるので(立ち上がりが動く)、
        // しっかりは記録した時点、ちょんちょんは「合わせた」の時点で、ノズルの確認を最初からにする。取り消せば元の確認に戻す。
        // 2026-12-01 午後(人の要望。SN207 の調整中。やり取りは変えないので版 12 のまま): 着磁・スペーサーも同じく、記録した時点でノズルの確認を最初からにする。
        if (ResetsNozzleChecks(command.Operation) && command.NozzleStep != As100201NozzleStep.Start)
            ResetNozzleChecksForDemag(command.OperationText);
        // 版 19: 手順外の手直し。始めたら手直し中にし、終えたら解く(取り消すと手直し中に戻す)。
        // ノズルの確認(①②)は、上で始め・終えのどちらでも最初からにしている(取り消せば前に戻る)。
        if (command.IsReworkStart)
        {
            _reworkStart = _undoable;
            Log?.Invoke($"{SerialNumber} の手順外の手直しを始めました。終えるまでの測定は備考に「{ReworkingNote}」と書きます（学習に使いません）。");
        }
        else if (command.IsReworkDone)
        {
            _undoable = _undoable! with { ReopensRework = _reworkStart };
            _reworkStart = null;
            Log?.Invoke($"{SerialNumber} の手順外の手直しを終えました。ノズルの確認（①）から始めてください。");
        }
        return As100201PanelProtocol.Ack(command);
    }

    // 版 26(2026-12-04、人の要望と選択。SN169): 判定の結果の画面の「波形がおかしい」。波形異常の行を書き、続けて手順外の手直し(始め)の行を書く。
    // 波形異常の行のファイルは最後の判定の xdt、備考は「人が判断」と直前の判定。取消は 1 回で 2 行とも取り消す(手直しの始めの行に覚える)。
    // 完了の前の判定は、手直しの始めで今までどおり消える。
    private string RecordWaveBad(As100201PanelCommand command)
    {
        var notes = new List<string> { "人が判断" };
        if (_lastJudge is As100201LedgerRow judge)
            notes.Add($"直前の判定 {judge.Time.ToString("HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture)}（{judge.Note}）");
        else notes.Add("直前の判定なし");
        var row = new As100201LedgerRow(_clock(), As100201LedgerEventKind.Operation)
        {
            SerialNumber = SerialNumber ?? "",
            Side = command.WaveSide,
            Operation = command.OperationText,
            Degree = command.Degree,
            File = _lastJudge?.File ?? "",
            Note = string.Join("、", notes)
        };
        if (!TryWrite("波形異常の行", row, out string nak)) return nak;
        OperationCount++;
        Log?.Invoke($"操作 {command.DisplayName} を記録（{row.Note}）。続けて手順外の手直しを始めます。");
        string reply = RecordOperation(As100201PanelCommand.ReworkStartCommand);
        if (!reply.StartsWith("ACK:", StringComparison.Ordinal))
        {
            // 手直しの始めを書けなかった(保存を止めている)。波形異常の行は台帳に残り、取消の対象にはしない(AI の仮決め)。
            Log?.Invoke("波形異常は記録しましたが、手直しの始めを書けませんでした。再試行のあと、操作の画面の「手順外の手直しを始める」を押してください。");
            return reply;
        }
        // 取消で 2 行とも取り消すよう、手直しの始めの行に波形異常の行を覚える(手直し中の印も同じものに付け替える)。
        _undoable = _undoable! with { WaveBadRow = row };
        _reworkStart = _undoable;
        return As100201PanelProtocol.Ack(command);
    }

    private static bool AligningTapRow(As100201UndoTarget target) => target.Row.Operation == "減磁";

    // ノズルの確認を最初からにする操作(版 11 は減磁だけ、2026-12-01 午後から着磁・スペーサーも)。ノズルの操作そのものは除く。
    // 版 19: 手順外の手直しも(始め・終えとも)。
    private static bool ResetsNozzleChecks(As100201Operation? operation) => operation is
        As100201Operation.Demagnetize or As100201Operation.Magnetize or As100201Operation.SpacerP or As100201Operation.SpacerR or
        As100201Operation.Rework;

    // 減磁・着磁・スペーサーを記録した(版 11・13)。ノズルの確認を最初からにし、取り消したときに戻せるよう前の確認をその行に覚える。
    private void ResetNozzleChecksForDemag(string operationText)
    {
        if (_undoable is not As100201UndoTarget demag) return;
        // 版 14: 最大流量の確認(②)も最初からにし、取り消したら戻す。
        _undoable = demag with { NozzleChecksBefore = (_nozzleCheckedP, _nozzleCheckedR), MaxFlowCheckBefore = _maxFlowChecked };
        bool hadChecks = _nozzleCheckedP is not null || _nozzleCheckedR is not null;
        _nozzleCheckedP = _nozzleCheckedR = null;
        _maxFlowChecked = null;
        if (hadChecks) Log?.Invoke($"{operationText} を記録したので、ノズルの確認を最初からにしました（Tab5 はノズルの確認の画面に戻ります）。");
    }

    // ノズルを確かめた(版 10)。その側で最初の行だけ覚える。両方そろったらログに出す。
    private void RememberNozzleCheck(char? side, As100201UndoTarget row)
    {
        bool wasDone = NozzleChecksDone;
        if (side == 'P') _nozzleCheckedP ??= row;
        else if (side == 'R') _nozzleCheckedR ??= row;
        if (!wasDone && NozzleChecksDone)
            Log?.Invoke($"{SerialNumber} のノズル P 側・R 側の確認が済みました（Tab5 で着磁・減磁・スペーサーに進めます）。");
    }

    // 取り消した行が、ノズルを確かめた行なら、その側は確かめていないに戻す(版 10)。
    private void ForgetNozzleCheck(As100201UndoTarget target)
    {
        if (ReferenceEquals(target, _nozzleCheckedP)) _nozzleCheckedP = null;
        else if (ReferenceEquals(target, _nozzleCheckedR)) _nozzleCheckedR = null;
        else return;
        Log?.Invoke("ノズルの確認を取り消しました（両方済むまで、Tab5 はノズルの確認の画面を出します）。");
    }

    private string RecordDone(As100201PanelCommand command)
    {
        if (Completed)
        {
            Log?.Invoke("完了は記録済みです（続けて押された完了は何もしません）。");
            return As100201PanelProtocol.Nak("完了は記録済みです");
        }
        // 版 23: 判定が合格になっていなければ、DONE:FORCE(Tab5 の確認の画面の「それでも完了する」)だけ受け付ける。
        var judged = _judged;
        if (!judged.Passed && !command.Force)
        {
            Log?.Invoke($"完了：判定が合格になっていないため記録しません（{judged.MissingText}）。");
            return As100201PanelProtocol.Nak($"{NakJudgeNotPassed}（{judged.MissingText}）");
        }
        var notes = new List<string>
        {
            $"この個体の測定 {MeasurementCount} 回・操作 {OperationCount} 回",
            judged.Passed ? "判定 合格" : $"判定が未合格のまま完了（{judged.MissingText}）"
        };
        var endedNozzle = _nozzleStart;
        EndNozzleWithoutAligned(notes);
        var row = new As100201LedgerRow(_clock(), As100201LedgerEventKind.Done)
        {
            SerialNumber = SerialNumber ?? "",
            Note = string.Join("、", notes)
        };
        if (!TryWrite("完了の行", row, out string nak))
        {
            _nozzleStart = endedNozzle;
            return nak;
        }
        Completed = true;
        _lastEventIsMeasurement = false;
        _undoable = null;
        _nozzleCheckedP = _nozzleCheckedR = null;   // 版 10
        _maxFlowChecked = null;                     // 版 14
        _judged = As100201JudgeTally.None;          // 版 23
        _lastJudge = null;                          // 版 26
        Log?.Invoke($"完了を記録：{SerialNumber}（{row.Note}）。次の個体のシリアル番号を PC の画面で入れてください。");
        // 完了したら番号を空にする。次の個体の番号を入れるまで測定・操作を受け付けない(2026-11-26 人の決定)。
        SerialNumber = null;
        return As100201PanelProtocol.Ack(command);
    }

    private string RecordUndo(As100201PanelCommand command)
    {
        if (_undoable is not As100201UndoTarget target)
        {
            Log?.Invoke("取消：取り消せる記録がありません（直前の測定か操作だけ取り消せます。完了・番号のあとと、取り消したあとは取り消せません）。");
            return As100201PanelProtocol.Nak("取り消せる記録がありません");
        }
        // 版 5(2026-11-26): 測定の取消は「ファイル」列にその xdt を、操作の取消は「操作」などの列に対象の操作を書く
        // (台帳だけで、どれを使わないかが分かるように)。
        var row = target.IsMeasurement
            ? new As100201LedgerRow(_clock(), As100201LedgerEventKind.Undo)
            {
                SerialNumber = SerialNumber ?? "",
                File = target.Row.File,
                Note = $"取消の対象: 測定 {target.Description}（使わない）"
            }
            : new As100201LedgerRow(_clock(), As100201LedgerEventKind.Undo)
            {
                SerialNumber = SerialNumber ?? "",
                Operation = target.Row.Operation,
                Direction = target.Row.Direction,
                Degree = target.Row.Degree,
                Thickness = target.Row.Thickness,
                RemovedThickness = target.Row.RemovedThickness,
                RemovedDegree = target.Row.RemovedDegree,
                Note = "取消の対象: " + target.Description
            };
        if (!TryWrite("取消の行", row, out string nak)) return nak;
        if (target.IsMeasurement) MeasurementCount--;
        else OperationCount--;
        // 版 26: 波形異常から始めた手直しは、波形異常の行も取り消す(1 回の取消で 2 行)。
        if (target.WaveBadRow is As100201LedgerRow waveBad)
        {
            var waveUndo = new As100201LedgerRow(_clock(), As100201LedgerEventKind.Undo)
            {
                SerialNumber = SerialNumber ?? "",
                Side = waveBad.Side,
                Operation = waveBad.Operation,
                Degree = waveBad.Degree,
                Note = $"取消の対象: {waveBad.Time.ToString("HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture)} {waveBad.Operation}（{waveBad.Side}・{waveBad.Degree}）"
            };
            // 書けなければ止める(手直しの始めの取消は書けている。再試行のあとに残りを書く)。
            WriteOrQueue("波形異常の取消の行", waveUndo);
            OperationCount--;
        }
        _undoable = null;
        _lastEventIsMeasurement = target.MeasurementBefore;
        // 版 23: 完了の前の判定を、取り消した記録の前に戻す(測定ならその測定で出た判定が消え、操作なら操作で消した判定が戻る)。
        if (target.JudgedBefore is As100201JudgeTally judgedBefore && judgedBefore != _judged)
        {
            _judged = judgedBefore;
            Log?.Invoke("完了の前の判定を、取り消した記録の前に戻しました：" + _judged.Summary);
        }
        // 「合わせた」を取り消したら、合わせている状態に戻す(版 6)。合わせ始めを取り消したら、合わせている状態を終える。
        if (target.ReopensNozzle is not null)
        {
            _nozzleStart = target.ReopensNozzle;
            _measuredSinceNozzleStart = true;
        }
        else if (ReferenceEquals(target, _nozzleStart)) _nozzleStart = null;
        // 版 19: 「終え」を取り消したら手直し中に戻し、「始め」を取り消したら手直し中を解く。
        if (target.ReopensRework is not null)
        {
            _reworkStart = target.ReopensRework;
            Log?.Invoke("手直しを終えたのを取り消したので、手直し中に戻しました。");
        }
        else if (ReferenceEquals(target, _reworkStart))
        {
            _reworkStart = null;
            Log?.Invoke("手直しを始めたのを取り消したので、手直し中を解きました。");
        }
        Log?.Invoke(target.IsMeasurement
            ? $"取消を記録：測定 {target.Description}（{target.Row.File}）を使わないにしました"
            : $"取消を記録：{target.Description} を無効にしました");
        // 減磁を取り消したら、減磁の前のノズルの確認に戻す(版 11)。
        if (target.NozzleChecksBefore is var (checkedP, checkedR))
        {
            _nozzleCheckedP = checkedP;
            _nozzleCheckedR = checkedR;
            _maxFlowChecked = target.MaxFlowCheckBefore;   // 版 14
            if (NozzleChecksDone) Log?.Invoke($"{target.Row.Operation}を取り消したので、ノズルの確認{(MaxFlowChecked ? "・最大流量の確認" : "")}は済んだに戻しました。");
        }
        ForgetNozzleCheck(target);
        if (ReferenceEquals(target, _maxFlowChecked))
        {
            _maxFlowChecked = null;
            Log?.Invoke("最大流量の確認を取り消しました（Tab5 は最大流量の確認の画面に戻ります）。");
        }
        return As100201PanelProtocol.Ack(command);
    }

    // 今、取消で取り消せる記録(パネルの確認に出す。LAST: で知らせる)。保存の停止中・番号が空の間は取り消せないので null。
    public As100201UndoTarget? UndoTarget => Blocked || SerialNumber is null ? null : _undoable;

    // 操作・完了・取消の行。書けなければ止めて NAK(行は覚えない。再試行のあとに押し直してもらう)。
    private bool TryWrite(string description, As100201LedgerRow row, out string nak)
    {
        try
        {
            AppendRow(row);
            nak = "";
            return true;
        }
        catch (Exception ex) when (IsWriteFailure(ex))
        {
            Block($"{description}を台帳に書けません：{ex.Message}");
            nak = As100201PanelProtocol.Nak("台帳に書けません。保存先を直して再試行してください");
            return false;
        }
    }

    // 測定の行。止まっていれば順番を守るため後ろに並べる。書けなければ覚えておいて止める。
    private void WriteOrQueue(string description, As100201LedgerRow row) =>
        RunOrQueue(description, () => AppendRow(row));

    // 台帳への追記。保存先フォルダーが無ければ先に作る(消されていても次の行で作り直す)。
    private void AppendRow(As100201LedgerRow row)
    {
        EnsureSaveDirectory();
        _ledger.Append(row);
        RowAppended?.Invoke(row);
    }

    // 台帳に 1 行書けた(次の操作の指示の突き合わせに使う。2026-12-04)。
    public event Action<As100201LedgerRow>? RowAppended;

    private void EnsureSaveDirectory()
    {
        if (SaveDirectory.Length > 0) _createDirectory(SaveDirectory);
    }

    private void RunOrQueue(string description, Action write)
    {
        if (Blocked)
        {
            _pending.Add(new PendingWrite(description, write));
            Log?.Invoke($"{description}は保存できるようになってから書きます（{_pending.Count} 件待ち）。");
            return;
        }
        try { write(); }
        catch (Exception ex) when (IsWriteFailure(ex))
        {
            _pending.Add(new PendingWrite(description, write));
            Block($"{description}に失敗：{ex.Message}");
        }
    }

    // 「再試行」。覚えていたものを順に書き直し、台帳が書けることを確かめて再開する。失敗したら止まったまま。
    public bool Retry()
    {
        try
        {
            while (_pending.Count > 0)
            {
                var item = _pending[0];
                item.Write();
                _pending.RemoveAt(0);
                Log?.Invoke($"再試行：{item.Description}を書きました。");
            }
            EnsureSaveDirectory();
            _ledger.EnsureWritable();
        }
        catch (Exception ex) when (IsWriteFailure(ex))
        {
            Block($"再試行に失敗：{ex.Message}");
            return false;
        }
        if (Blocked) Log?.Invoke("再試行：保存できるようになりました。記録を再開します。");
        Blocked = false;
        BlockReason = null;
        return true;
    }

    private void Block(string reason)
    {
        Blocked = true;
        BlockReason = reason;
        Log?.Invoke(reason + " / 保存できるまでタッチパネルの PC / CR と操作ボタンを受け付けません。保存先を直して「再試行」を押してください。");
    }

    // 台帳(ファイル)と xdt(LOGGER の COM 呼び出し)の失敗。プログラムの誤り(引数など)は止めずに上へ出す。
    private static bool IsWriteFailure(Exception ex) => ex is IOException or UnauthorizedAccessException or
        InvalidOperationException or System.Runtime.InteropServices.COMException or NotSupportedException;
}

// 取消で取り消せる記録(直前の測定か操作。版 5 で測定も対象にした、2026-11-26)。
// MeasurementBefore: その記録の前の出来事が測定だったか(取り消したあとの「直前の測定なし」の判断を元に戻すため)。
internal sealed record As100201UndoTarget(As100201LedgerRow Row, bool MeasurementBefore, bool IsMeasurement)
{
    // 説明に足す言葉(ノズルの「合わせ始め」「合わせた」。版 6)。
    public string Label { get; init; } = "";
    // 取り消すと、ノズルの合わせている状態に戻る(「合わせた」の行のとき、その合わせ始め。版 6)。
    public As100201UndoTarget? ReopensNozzle { get; init; }
    // 減磁の行(版 11)で、記録する前のノズルの確認(P 側・R 側を確かめた行)。取り消したらこれに戻す。減磁以外は null。
    public (As100201UndoTarget? P, As100201UndoTarget? R)? NozzleChecksBefore { get; init; }
    // 同じく、記録する前の最大流量の確認(「確認した」の行。版 14)。NozzleChecksBefore があるときだけ使う。
    public As100201UndoTarget? MaxFlowCheckBefore { get; init; }
    // 取り消すと、手順外の手直しの途中に戻る(「終え」の行のとき、その「始め」。版 19)。
    public As100201UndoTarget? ReopensRework { get; init; }
    // 記録する前の完了の前の判定(版 23)。取り消したらこれに戻す。番号の続きで作った手直しの行などは null(戻さない)。
    public As100201JudgeTally? JudgedBefore { get; init; }
    // 手直しの始めの前に書いた波形異常の行(版 26)。取り消すとこの行も取り消す。ほかは null。
    public As100201LedgerRow? WaveBadRow { get; init; }

    // パネルの確認とログに出す説明。測定は「10:15:03 PC（2回押し）」、操作は「10:15:03 ノズル P（近づける）」。
    public string Description
    {
        get
        {
            string time = Row.Time.ToString("HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture);
            if (IsMeasurement) return $"{time} {(Row.Side.Length == 0 ? "側なし" : Row.Side)}";
            string details = string.Join("・", new[] { Label, Row.Direction, As100201PanelCommand.ThicknessText(Row.RemovedThickness, Row.Thickness), Row.Degree, As100201PanelCommand.RemovedDegreeText(Row.RemovedDegree) }.Where(s => s.Length > 0));
            return $"{time} {Row.Operation}" + (details.Length == 0 ? "" : $"（{details}）");
        }
    }
}
