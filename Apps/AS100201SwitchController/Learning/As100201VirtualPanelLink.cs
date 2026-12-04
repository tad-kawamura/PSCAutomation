using System.Diagnostics;

namespace PSCAutomation.Apps.AS100201SwitchController;

// タッチパネル(M5Stack Tab5)の代わり(開発用、2026-11-10)。Tab5 が届く前に、学習モードの PC 側
// (操作ボタン → 台帳の行、操作ボタンでの LOGGER の停止と xdt の保存、途切れたときの受け付け)を実機の LOGGER で確かめるためのもの。
// COM ポートは開かない。パネルのスケッチと同じ行(確認応答・250ms の定期応答・PHASE / VALVE / ACT / DONE / UNDO など)をアプリの中で作り、
// 本物と同じ As100201PanelProtocol に流す。見張り・受け付けの決まり・記録の処理は本物と同じ道を通る。
// 起動は `AS100201SwitchController.exe --virtual-panel` のときだけ(作業者が誤って選ばないよう、起動の窓には出さない)。
internal sealed class As100201VirtualPanelLink : IAs100201SerialLink
{
    public const string CommandLineSwitch = "--virtual-panel";
    private const int FrameIntervalMilliseconds = 250;

    private readonly object _gate = new();
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private System.Threading.Timer? _frameTimer;
    private uint _sequence;
    private volatile bool _connected, _unplugged, _framesPaused, _disposed;

    public event Action<string>? LineReceived;
    public event Action? Disconnected;
    // PC からパネルへ送った行(ACK / NAK)。本物のパネルが表示するものを、画面に出すために知らせる。
    public event Action<string>? LineSent;

    public bool IsConnected => _connected;

    // USB を抜いた状態にする(true)・差し直す(false)。抜くと切断を知らせ、差し直すまで接続確認に失敗する。
    public bool Unplugged
    {
        get => _unplugged;
        set
        {
            _unplugged = value;
            if (!value || !_connected) return;
            _connected = false;
            Disconnected?.Invoke();
        }
    }

    // 定期応答だけ止める(USB はつながったまま固まった状態)。
    public bool FramesPaused
    {
        get => _framesPaused;
        set => _framesPaused = value;
    }

    public Task VerifyAsync(string request, Func<string, bool> isReply, Action<string>? timingLog = null)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_unplugged)
            throw new InvalidOperationException("タッチパネル（代わり・開発用）は「抜いた状態」です。画面のチェックを外すと再接続します。");
        timingLog?.Invoke("タッチパネル内訳：代わり（開発用）。COM ポートは開かず、画面の代わりのボタンで操作します。");
        // パネルのスケッチと同じく、専用の確認文字列にだけ今の版で答える。
        if (request != As100201PanelProtocol.HelloRequest ||
            !isReply(As100201PanelProtocol.HelloPrefix + As100201PanelProtocol.PanelVersion))
            throw new InvalidOperationException("タッチパネル（代わり）の確認応答を受け付けませんでした。");
        _connected = true;
        lock (_gate) _frameTimer ??= new System.Threading.Timer(_ => SendFrame(), null, 0, FrameIntervalMilliseconds);
        return Task.CompletedTask;
    }

    public Task DisconnectAsync()
    {
        _connected = false;
        return Task.CompletedTask;
    }

    public void SendLine(string line)
    {
        if (!_connected) throw new InvalidOperationException("タッチパネル（代わり）は接続されていません。");
        LineSent?.Invoke(line);
    }

    // 代わりのボタンが押された。パネルが確定した 1 行を送ったのと同じ扱い。つながっていなければ送らない(false)。
    public bool Press(string line)
    {
        if (_disposed || !_connected) return false;
        LineReceived?.Invoke(line);
        return true;
    }

    private void SendFrame()
    {
        if (_disposed || !_connected || _framesPaused) return;
        uint sequence;
        lock (_gate) sequence = ++_sequence;
        LineReceived?.Invoke($"DIAG_FRAME:{sequence}:{unchecked((uint)_clock.ElapsedMilliseconds)}");
    }

    public void Dispose()
    {
        _disposed = true;
        _connected = false;
        lock (_gate)
        {
            _frameTimer?.Dispose();
            _frameTimer = null;
        }
    }

    // 代わりのボタンに並べる行(パネルの全部の画面で確定する全部)。表示名は台帳と同じ言葉。
    public static IReadOnlyList<As100201PanelCommand> AllCommands { get; } = BuildAllCommands();

    private static List<As100201PanelCommand> BuildAllCommands()
    {
        // 版 6: 1 画面目の発振器・バルブを動かす、ノズルの画面の 合わせ始め・合わせた・測り直す・戻る、通常モードの測定停止。
        var lines = As100201PanelCommand.PhaseButtons.Select(b => "PHASE:" + b).ToList();
        // 版 11: ちょんちょんは合わせ始め・合わせた・戻る(段階の無い ACT:DEMAG:TAP は Tab5 から送らなくなった)。
        // 版 17: ちょんちょんの「合わせられない」(FAIL)。
        lines.AddRange(["VALVE", "ACT:MAG", "ACT:DEMAG:FULL", "ACT:DEMAG:TAP:START", "ACT:DEMAG:TAP:DONE", "ACT:DEMAG:TAP:FAIL", "ACT:DEMAG:TAP:CANCEL"]);
        foreach (string side in new[] { "P", "R" })
            foreach (string step in new[] { "START", "DONE", "CHECK", "FAIL", "CANCEL" })   // CHECK(見ただけ)は版 9、FAIL(合わせられない)は版 16
                lines.Add($"ACT:NOZZLE:{side}:{step}");
        lines.Add("REMEASURE");
        lines.Add("REMEASURE:OPS");   // 版 24(再調整の画面の測り直す)
        // スペーサーは厚さの組み合わせが多いので、ここでは入れた厚さ・外した厚さとも既定の厚さ、差は「測っていない」で並べ、
        // 画面の「外した」「外した差」「入れた」「差」の選択で WithSpacer に差し替えて送る(版 22。版 20・21 は外した差なし、
        // 版 15〜19 は差なし、版 14 までは厚さと差)。
        foreach (string side in new[] { "P", "R" })
            foreach (string direction in new[] { "UP", "DOWN" })
                lines.Add($"ACT:SPACER:{side}:{direction}:{As100201SpacerCatalog.DefaultThickness}:{As100201SpacerCatalog.DefaultThickness}:{As100201PanelCommand.NotMeasured}:{As100201PanelCommand.NotMeasured}");
        lines.AddRange(["ACT:REWORK:START", "ACT:REWORK:DONE"]);   // 版 19(手順外の手直し)
        lines.AddRange(["ACT:WAVEBAD:CR:FLOW", "ACT:WAVEBAD:PC:RISE", "ACT:WAVEBAD:BOTH:BOTH"]);   // 版 26(波形がおかしい)
        lines.Add("DONE");
        lines.Add("DONE:FORCE");   // 版 23(判定が未合格のまま完了)
        lines.Add("UNDO");
        lines.Add("STOP");
        lines.Add("JUDGE");   // 版 13
        lines.Add("ACT:MAXFLOW:DONE");   // 版 14
        lines.Add("PAUSE");   // 版 18
        return lines.Select(As100201PanelCommand.Parse).ToList();
    }

    // スペーサーの行の入れた厚さ・外した厚さ・入れた厚さの差・外した厚さの差を差し替える(版 22)。スペーサー以外はそのまま。
    public static As100201PanelCommand WithSpacer(As100201PanelCommand command, string thickness, string removedThickness, string difference,
        string removedDifference)
    {
        if (command.Operation is not (As100201Operation.SpacerP or As100201Operation.SpacerR)) return command;
        string[] parts = command.Line.Split(':');
        return As100201PanelCommand.Parse($"ACT:SPACER:{parts[2]}:{parts[3]}:{thickness}:{removedThickness}:{difference}:{removedDifference}");
    }
}
