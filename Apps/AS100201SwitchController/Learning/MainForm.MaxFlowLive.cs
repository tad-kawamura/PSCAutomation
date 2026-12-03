namespace PSCAutomation.Apps.AS100201SwitchController;

// 最大流量の確認(画面②)の測定中の読み取り(版 21、2026-12-03 人の案と回答。SPEC_調整操作の記録.md「版 21 の変更」)。
//   - ②のボタンは PC・CR の位相2 だけ(Tab5)。押して測っている間、測定中の取り込み(0.2 秒ごと)の値で、その側が ±30 mA に
//     入って出たら流量を読み、高い・合う・低いを Tab5 へ知らせる(MAXFLOWLIVE:)。読めた側は Tab5 で「済み」(押せない)
//   - 流量なし(流路が反対側のまま)は済みにせず理由を知らせ、次の周期(約 50 秒後)にまた読む
//   - 新しい測定を始めたら(測り直す・一時停止のあとの再開など)、両方とも未測定に戻す(人の選択。台帳の行が 1 本の xdt を指すように)
//   - 「確認した」は両方済んでいるときだけ受け付け、ここで読んだ値をそのまま結果と台帳に書く(画面に出した値と台帳を揃える)
internal sealed partial class MainForm : Form
{
    private As100201MaxFlowItem? _maxFlowLivePc, _maxFlowLiveCr;
    private string? _lastMaxFlowLiveLine;

    // 断る理由(両方済んでいなければ)。済んでいれば null。
    public const string NakMaxFlowLiveNotDone = "PC と CR の両方の最大流量が出てから「確認した」を押してください";

    // ②を出している間か(学習モードで番号があり、①が両方済み、②がまだ、手直し中でない。Tab5 の maxFlowGateShown と同じ決まり)。
    // 2026-12-03(人の要望): ①が両方済んでも、Tab5 は「最大流量の確認へ進む」を押すまで①のまま(ノズル位置再確認を選べる)。
    // それは PC に知らせないので、ノズルを合わせている間(位置再確認のノズルの画面)は読まない。読むと、ノズルの測定で
    // ②が「済み」になり、その xdt で「確認した」が通ってしまうため。
    private bool MaxFlowGateActive =>
        _learning is { SerialNumber: not null, NozzleChecksDone: true, MaxFlowChecked: false, Reworking: false, AligningNozzleSide: null };

    private string MaxFlowLiveLine() => As100201PanelProtocol.MaxFlowLive(_maxFlowLivePc, _maxFlowLiveCr);

    // 新しい測定を始めた。両方とも未測定に戻す。
    private void ResetMaxFlowLive()
    {
        if (_maxFlowLivePc is null && _maxFlowLiveCr is null) return;
        _maxFlowLivePc = _maxFlowLiveCr = null;
        if (MaxFlowGateActive) AppendLog("最大流量の確認：新しい測定を始めたので、PC・CR とも未測定に戻しました。");
        SendMaxFlowLive();
    }

    // 変わったときに送る(1 秒ごとは SendLastRecord が送る)。
    private void SendMaxFlowLive()
    {
        if (_panel is null || _closing) return;
        string line = MaxFlowLiveLine();
        if (line == _lastMaxFlowLiveLine) return;
        if (_panel.TrySend(line)) _lastMaxFlowLiveLine = line;
    }

    // 取り込みのたび(0.2 秒ごと)。②を出していて測っている間だけ、まだ済んでいない側を読む。
    private void ReadMaxFlowLive(As100201LiveCapture capture)
    {
        if (!_measurementStarted || !_measurementSegmentsKnown || !MaxFlowGateActive) return;
        if (_maxFlowLivePc is { Done: true } && _maxFlowLiveCr is { Done: true }) return;
        var current = capture.ChannelValues(As100201Judgement.CurrentChannel);
        var flow = capture.ChannelValues(As100201Judgement.FlowChannel);
        if (current is null || flow is null || capture.IntervalSeconds <= 0) return;
        bool changed = false;
        foreach (bool pc in new[] { true, false })
        {
            var before = pc ? _maxFlowLivePc : _maxFlowLiveCr;
            if (before is { Done: true }) continue;
            var item = As100201Judgement.ReadMaxFlowLive(current, flow, capture.IntervalSeconds, _measurementSegments, pc,
                JudgeSettings, MaxFlowSettings);
            if (item is null || item == before) continue;
            if (pc) _maxFlowLivePc = item;
            else _maxFlowLiveCr = item;
            changed = true;
            string name = pc ? "PC" : "CR";
            AppendLog(item.Done
                ? $"最大流量の確認：{name} {item.Describe()}（測定中に読みました。{name} は済み）"
                : $"最大流量の確認：{name} を読めません（{item.Text}）。流路を確かめてください。次の周期にまた読みます。");
        }
        if (changed) SendMaxFlowLive();
    }

    // 「確認した」の前に、両方済んでいるか。
    private string? MaxFlowLiveRefusal() =>
        _maxFlowLivePc is { Done: true } && _maxFlowLiveCr is { Done: true } ? null : NakMaxFlowLiveNotDone;
}
