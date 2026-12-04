namespace PSCAutomation.Apps.AS100201SwitchController;

// 次の操作の指示(SPEC_次の操作の指示.md、2026-12-04 人の要望・承認。版 25)。学習モードだけ。
//   - 測っている間(取り込み 0.2 秒ごと)に PC・CR の立ち上がり(行き)と ±30 mA の流量を判定と同じ読み方で読み、
//     最後の調整操作より後に読めたいちばん新しい値から、調整手順の決まりで次の操作を決めて Tab5 へ送る(ADVICE:)
//   - 2 行目に、過去の台帳で同じ場面のときに熟練者がした操作の数(As100201AdviceHistory。起動時に裏で読む)
//   - 指示が変わったとき・調整操作を記録したときに 学習データ\指示.csv に書く(アプリの指示と実際の操作の違い。2026-12-04 から 学習データ\学習の結果\指示.csv)
//   - 試用の間は熟練者が作業し、指示は参考にしない(人)。判断は台帳・測定・Tab5 のほかの動きを変えない
internal sealed partial class MainForm : Form
{
    private As100201AdviceSettings _adviceSettings = As100201AdviceSettings.Defaults;
    private As100201AdviceState _adviceState = As100201AdviceState.Empty;
    private As100201AdviceDecision? _adviceDecision;
    private As100201AdviceExamples? _adviceExamples;   // 読み終わるまで null
    private As100201AdviceLog? _adviceLog;
    private (As100201AdviceDecision Decision, string Key)? _adviceAligning;   // ノズル・ちょんちょんを合わせている間
    private string? _lastAdviceLine;
    private bool _adviceLogFailed;
    private readonly CancellationTokenSource _adviceCancel = new();

    public const string AdviceReworkingText = "手順外の手直し中です（指示は「手直しを終えた」のあとに出します）";
    public const string AdviceLoadingText = "過去の例を読んでいます…";

    private void InitializeAdvice(string directory)
    {
        if (_learning is null) return;
        _adviceSettings = As100201AdviceSettings.Load(AppContext.BaseDirectory, out string? message);
        if (message is not null) AppendLog(message);
        // 指示.csv・指示の元.csv は 学習データ\学習の結果\ に置く(2026-12-04 人の選択)。前の置き場にあれば先に移す。
        foreach (string moved in As100201LearningResults.MoveOldFiles(directory)) AppendLog(moved);
        _adviceLog = new As100201AdviceLog(As100201LearningResults.PathOf(directory, As100201AdviceLog.FileName));
        _learning.RowAppended += AdviceLedgerRowAppended;
        _ = LoadAdviceExamplesAsync(directory);
    }

    // 過去の例を裏で読む(初回は保存済みの xdt を全部読むので時間がかかる。2 回目からは 指示の元.csv にある分は読まない)。
    private async Task LoadAdviceExamplesAsync(string directory)
    {
        if (_ledgerFile is null) return;
        try
        {
            var rows = _ledgerFile.ReadRows();
            var corrections = _correctionFile?.ReadRows() ?? [];
            var settings = _adviceSettings;
            var cancel = _adviceCancel.Token;
            int newlyRead = 0;
            var examples = await Task.Run(() => As100201AdviceHistory.BuildFromFolder(directory, rows, corrections, JudgeSettings, settings,
                out newlyRead, cancel), cancel);
            if (_closing || IsDisposed) return;
            _adviceExamples = examples;
            AppendLog($"次の操作の指示：過去の例を読みました（調整操作 {examples.Total} 件、新しく読んだ測定 {newlyRead} 本）。");
            UpdateAdvice();
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            if (_closing || IsDisposed) return;
            _adviceExamples = As100201AdviceExamples.Empty;
            AppendLog("次の操作の指示：過去の例を読めません（指示は出します）：" + ex.Message);
            UpdateAdvice();
        }
    }

    // 取り込みのたび(0.2 秒ごと)。今の測定の PC・CR の値を読み、読めた値で今の値を上書きする。
    private void ReadAdviceLive(As100201LiveCapture capture)
    {
        if (!_measurementStarted || !_measurementSegmentsKnown || _learning is not { SerialNumber: not null, Reworking: false }) return;
        var current = capture.ChannelValues(As100201Judgement.CurrentChannel);
        var flow = capture.ChannelValues(As100201Judgement.FlowChannel);
        if (current is null || flow is null || capture.IntervalSeconds <= 0) return;
        var state = _adviceState;
        foreach (bool pc in new[] { true, false })
        {
            var reading = As100201Judgement.ReadAdviceSide(current, flow, capture.IntervalSeconds, _measurementSegments, pc, JudgeSettings);
            if (reading is not null) state = state.Merge(pc, reading);
        }
        if (state == _adviceState) return;
        _adviceState = state;
        UpdateAdvice();
    }

    // 指示を決め直し、変わったら記録して送る。
    private void UpdateAdvice()
    {
        if (_learning is null || _closing || IsDisposed) return;
        var decision = As100201Advice.Decide(_adviceState, _adviceSettings);
        bool changed = _adviceDecision is null || decision.Text != _adviceDecision.Text;
        _adviceDecision = decision;
        if (changed && _learning.SerialNumber is string serial && decision.Scene != As100201AdviceScene.NotStarted)
        {
            AppendLog($"次の操作の指示：{decision.Text}（{decision.Values}）");
            WriteAdviceLog(new As100201AdviceLogRow(DateTime.Now, serial, As100201AdviceLogRow.KindAdvice)
            {
                Scene = decision.SceneNumber.ToString(System.Globalization.CultureInfo.InvariantCulture),
                Advice = decision.Text,
                Values = decision.Values,
                Examples = ExamplesText(decision)
            });
        }
        SendAdvice();
    }

    // 2 行目(過去の例)。2026-12-04(人「あてにならなくてもいいから今の学習の結果を Tab5 に」): 減磁を指示しているとき・
    // ちょんちょんで合わせているときは減磁の傾向、ほかは「早く終わった操作」(予測)と過去の似た場面の数。
    private string ExamplesText(As100201AdviceDecision decision)
    {
        if (decision.Scene is As100201AdviceScene.NotStarted or As100201AdviceScene.Measure && !AligningTap) return "";
        if (_adviceExamples is null) return AdviceLoadingText;
        if (AligningTap || decision.Scene is As100201AdviceScene.Demag or As100201AdviceScene.DemagPcOnly)
            return _adviceExamples.DemagTrendText();
        string prediction = _adviceExamples.PredictionText(decision.Scene);
        string examples = _adviceExamples.Describe(decision.Scene, _adviceSettings.FewExamples);
        return prediction.Length == 0 ? examples : prediction + "／" + examples;
    }

    private bool AligningTap => _adviceAligning is { Key: As100201Advice.KeyDemag };

    // Tab5 へ送る行。番号が無いときは空(Tab5 は番号の案内を出している)。
    private string AdviceLine()
    {
        if (_learning is not { SerialNumber: not null } || _adviceDecision is not { } decision) return As100201PanelProtocol.Advice("", "");
        if (_learning.Reworking) return As100201PanelProtocol.Advice(AdviceReworkingText, "");
        string detail = decision.Scene is As100201AdviceScene.Measure && !AligningTap ? "読めている値：" + decision.Values : ExamplesText(decision);
        return As100201PanelProtocol.Advice(decision.Text, detail);
    }

    // 変わったときに送る。force は 1 秒ごと(SendLastRecord から。つなぎ直した Tab5 にも届くように)。
    private void SendAdvice(bool force = false)
    {
        if (_panel is null || _closing || !IsLearningMode) return;
        if (_adviceDecision is null) _adviceDecision = As100201Advice.Decide(_adviceState, _adviceSettings);
        string line = AdviceLine();
        if (!force && line == _lastAdviceLine) return;
        if (_panel.TrySend(line)) _lastAdviceLine = line;
    }

    // 台帳に行が書けた。調整操作の始め・終わり・取消と番号の決め直しを見る。
    private void AdviceLedgerRowAppended(As100201LedgerRow row)
    {
        if (InvokeRequired)
        {
            BeginInvoke(new Action(() => AdviceLedgerRowAppended(row)));
            return;
        }
        if (_closing || IsDisposed) return;
        switch (row.Kind)
        {
            case As100201LedgerEventKind.SerialSet:
                _adviceState = As100201AdviceState.Empty;
                _adviceAligning = null;
                _adviceDecision = null;
                UpdateAdvice();
                return;
            case As100201LedgerEventKind.Undo:
                if (row.Operation.Length == 0) return;   // 測定の取消は、値を戻さない(次の測定で読み直す)
                if (_adviceAligning is { } a && a.Key == row.Operation) _adviceAligning = null;
                WriteAdviceLog(new As100201AdviceLogRow(row.Time, row.SerialNumber, As100201AdviceLogRow.KindUndo)
                {
                    Actual = row.Operation,
                    Values = row.Note
                });
                return;
        }
        string? key = As100201Advice.OperationKey(row);
        if (key is null) return;
        if (As100201Advice.IsOperationStart(row))
        {
            var decision = _adviceDecision ?? As100201Advice.Decide(_adviceState, _adviceSettings);
            string actual = As100201Advice.ActionLabel(key, row.Direction);
            bool? match = As100201Advice.Matches(decision, key);
            WriteAdviceLog(new As100201AdviceLogRow(row.Time, row.SerialNumber, As100201AdviceLogRow.KindCompare)
            {
                Scene = decision.SceneNumber.ToString(System.Globalization.CultureInfo.InvariantCulture),
                Advice = decision.Text,
                Values = decision.Values,
                Examples = ExamplesText(decision),
                Actual = actual,
                Match = As100201AdviceLogRow.MatchText(match)
            });
            AppendLog($"次の操作の指示：実際の操作 {actual}（指示 {decision.Text}、{As100201AdviceLogRow.MatchText(match)}）");
            bool aligning = key is As100201Advice.KeyNozzleP or As100201Advice.KeyNozzleR ||
                            (key == As100201Advice.KeyDemag && row.Degree == "ちょんちょん");
            if (aligning) _adviceAligning = (decision, key);
            else _adviceExamples?.Add(decision.Scene, actual);
            if (key != As100201Advice.KeyDone) _adviceState = _adviceState.AfterOperation(key);
            UpdateAdvice();
            return;
        }
        // 合わせ終わり(合わせた・見ただけ・合わせられない)。
        if (_adviceAligning is { } open && open.Key == key)
        {
            _adviceAligning = null;
            string label = As100201AdviceHistory.EndLabel(key, row.Note);
            _adviceExamples?.Add(open.Decision.Scene, label);
            WriteAdviceLog(new As100201AdviceLogRow(row.Time, row.SerialNumber, As100201AdviceLogRow.KindEnd)
            {
                Scene = open.Decision.SceneNumber.ToString(System.Globalization.CultureInfo.InvariantCulture),
                Advice = open.Decision.Text,
                Values = As100201Advice.ValuesText(_adviceState),
                Actual = label
            });
        }
    }

    // 指示.csv に書く。書けなくても調整は止めない(最初の 1 回だけログに出す)。
    private void WriteAdviceLog(As100201AdviceLogRow row)
    {
        if (_adviceLog is null) return;
        try
        {
            _adviceLog.Append(row);
            _adviceLogFailed = false;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            if (_adviceLogFailed) return;
            _adviceLogFailed = true;
            AppendLog("次の操作の指示：指示.csv に書けません（調整の記録は続けます）：" + ex.Message);
        }
    }

    private void StopAdvice()
    {
        try { _adviceCancel.Cancel(); }
        catch (ObjectDisposedException) { }
    }
}
