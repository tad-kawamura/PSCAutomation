using System.Diagnostics;

namespace PSCAutomation.Apps.AS100201SwitchController;

// タッチパネル(M5Stack Tab5)との取り決め。Arduino の As100201ArduinoProtocol と同じ作り(SPEC_調整操作の記録.md「異常時」):
// 250ms ごとの定期応答 DIAG_FRAME を見張り、1 秒止まれば操作禁止、3 秒止まる・切断で 2 秒おきに再接続、
// 復旧後 1 秒は操作を捨てる。確認文字列は Arduino とぶつからない専用のもの(COM ポートを総当たりで探すため)。
// 通信部品にはボタンの意味を持ち込まず、ここで解釈する。通信は IAs100201SerialLink 経由なので模擬に差し替えられる。
internal sealed class As100201PanelProtocol : IDisposable
{
    private readonly IAs100201SerialLink _link;
    private readonly SemaphoreSlim _maintenanceGate = new(1, 1);
    private readonly object _gate = new();
    private long _lastFrameAt, _stableSince, _version, _nextAttempt;
    private uint? _lastSequence, _lastBoardMillis;
    private bool _verified, _staleLogged;
    private volatile bool _disposed;
    private static readonly TimeSpan FreshLimit = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan RecoveryTime = TimeSpan.FromSeconds(1);
    public const string HelloRequest = "AS100201_PANEL_PING";
    public const string HelloPrefix = "AS100201_PANEL_READY:";
    // 版 2(2026-11-13): USB と Wi-Fi の両方でつながり、電池残量 BATT: を送る。版 1 の行はそのまま。
    // 版 3(2026-11-13): ノズルは方向だけ、スペーサーは厚さと表示との差を付ける、パネルに触れたら HOLD を送る。
    // 版 4(2026-11-13): 2 画面目以降に入ったら SELECT、1 画面目に戻ったら HOME を送る(選び終わるまで測定を始めない)。
    // 版 5(2026-11-26): 操作の行の後ろに :MOVED(測定中に動かした)が付く。PC は直前の記録(取消の対象)を LAST: で知らせる。
    // 版 6(2026-11-27): Arduino のスイッチを Tab5 にまとめた。PHASE: / VALVE / REMEASURE / STOP、ノズルは START / DONE / CANCEL、
    //   HOLD はなくした。画面の位置に NOZZLE:P / NOZZLE:R を足した。PC は STATE: で測っている位相などを、GOTO: で戻る画面を、
    //   MSG: で後から分かった知らせを送る。
    // 版 7(2026-11-27): STATE: の位相 4 つの所を、電流(mA の 10 倍、符号付き)と向き U / D にした(ボタンに mA で出す)。
    // 版 9(2026-12-01): ノズルの画面に「見ただけ」(ACT:NOZZLE:P|R:CHECK)を足した。
    // 版 10(2026-12-01): 番号ごとに最初にノズルの P 側・R 側を確かめる。PC は済んだかを NOZZLECHECK: で知らせる。
    // 版 11(2026-12-01): 減磁のちょんちょんを、ノズルと同じく波形を見ながら合わせる画面にした(ACT:DEMAG:TAP:START|DONE|CANCEL、
    //   画面の位置 DEMAG:TAP、GOTO:DEMAG:TAP)。減磁したらノズルの確認を最初からにする(NOZZLECHECK: が 0:0 になる)。
    // 版 12(2026-12-01): ちょんちょんの画面に DC のボタン(PHASE:DCP = +5V・+30mA 固定 / PHASE:DCN = -5V・-30mA 固定)を足した。
    //   STATE: の測っている位相の所に DCP / DCN が入ることがある。
    // 版 13(2026-12-01): 1 画面目に判定ボタン(JUDGE)を足した。PC は止めて保存した xdt で簡易判定し、
    //   結果を JUDGE:<…>(As100201JudgeResult.PanelLine)で返す。Tab5 は結果の画面を出す。
    // 版 14(2026-12-01): ノズルの確認(①)のあとに最大流量の確認(②)。PC は済んだかを MAXFLOWCHECK:<0|1> で知らせ、
    //   Tab5 は①が両方済んで②が 0 の間、1 画面目の代わりに②を出す(画面の位置は HOME のまま)。「確認した」は ACT:MAXFLOW:DONE、
    //   PC は読んだ結果を MAXFLOW:<…>(As100201MaxFlowResult.PanelLine)で返す。判定・確認したは、測っていなくても
    //   直前の記録が止めた測定ならその xdt を読む(Tab5 は LAST:M のとき押せる)。
    // 版 15(2026-12-01): スペーサーの表示との差をやめ、外した厚さを選ぶ(ACT:SPACER:<側>:<向き>:<入れた厚さ>:<外した厚さ>)。
    // 版 16(2026-12-02): ノズルの画面に「合わせられない」(ACT:NOZZLE:P|R:FAIL)。ノズルの確認は済んだことにせず、Tab5 は操作の画面へ進む。
    //   ①の画面の「減磁が要るとき」(12-02 に足した)はなくした。
    // 版 17(2026-12-02): ちょんちょんの画面にも「合わせられない」(ACT:DEMAG:TAP:FAIL)。減磁(ちょんちょん)の行を書き、
    //   「合わせた」と同じくノズルの確認を最初からにする。Tab5 は操作の画面へ進む(次の操作が原因と結果として台帳に並ぶ)。
    // 版 18(2026-12-02): 上の帯の「一時停止」(PAUSE)。測っていれば止めて保存し(停止のきっかけ「一時停止」)、WF1973 の出力も止める。
    //   台帳にほかの行は書かず、画面・合わせている途中・①②は変えない。番号が無くても受け付ける。
    // 版 19(2026-12-02): 手順外の手直しの区切り(ACT:REWORK:START|DONE)。始めから終えまでは手直し中(PC → Tab5 の REWORK:0|1)。
    //   手直し中の測定の行の備考に「手直し中」、完了・バルブを動かす・ほかの操作は断る。終えたらノズルの確認(①②)から。
    // 版 20(2026-12-03): スペーサーの表示との差(μm)を戻した。外した厚さ → 入れた厚さ → 差
    //   (ACT:SPACER:<側>:<向き>:<入れた厚さ>:<外した厚さ>:<差>。差は版 14 までと同じく台帳の「程度」の列)。
    // 版 21(2026-12-03): 最大流量の確認(②)のボタンを PC・CR の位相2 だけにした。PC は測っている間に各側の ±30 mA の流量を読み、
    //   MAXFLOWLIVE:<PC>;<CR> で知らせる。Tab5 は読めた側を「済み」(値と高い・合う・低い、押せない)にし、両方済むまで
    //   「確認した」を押せなくする。「確認した」の結果(MAXFLOW:)は、この測定中に読んだ値。
    // 版 22(2026-12-03、人の指摘と選択): 外す(外した)スペーサーにも表示との差のページ。向き → 外す厚さ → 外す差 → 入れる厚さ → 入れる差
    //   (ACT:SPACER:<側>:<向き>:<入れた厚さ>:<外した厚さ>:<入れた差>:<外した差>。外した差は台帳の新しい列「外した厚さの差」)。
    // 版 23(2026-12-03、人の提案と選択): 完了は判定が合格になってから。PC は最後の調整操作のあとの判定を合わせ、
    //   JUDGEOK:<0|1>:<そろっていない項目の文>(As100201JudgeTally.PanelLine)で知らせる。Tab5 は 0 のあいだ完了ボタンに「判定 未」を出し、
    //   押すと確認の画面。「それでも完了する」は DONE:FORCE。PC は 0 のときの DONE を断る。
    //   「バルブを動かす」→「再調整」の改名とスペーサーの厚さの絞り込み(Tab5 の画面だけ)もこの版で入れる。
    // 版 24(2026-12-03、人の要望と選択): 再調整の画面(操作の画面)に「測り直す」。REMEASURE:OPS を送り、PC は止める前の位相で出し直して
    //   測り始める。Tab5 は 1 画面目へ。
    // 版 25(2026-12-04、人の要望・承認。SPEC_次の操作の指示.md): 次の操作の指示 ADVICE:<1 行目>|<2 行目> を送る。Tab5 は下の知らせの
    //   帯にいつも出し、PC と切れたときだけ今の赤い知らせに替える。学習モードだけ。
    // 版 26(2026-12-04、人の要望と選択。SN169): 判定の結果の画面の「波形がおかしい」ACT:WAVEBAD:<側>:<値>。波形異常の行と手順外の手直し(始め)を書く。
    // 版 27(2026-12-04、人の提案と選択): シリアル番号を Tab5 の数字の画面で入れる。SERIAL:<数字> を受け、前に記録がある番号なら
    //   SERIALASK:<番号>:<今までの記録の文> で Tab5 に続きにするかを確かめてもらい、SERIAL:<数字>:CONTINUE で決める。
    //   Tab5 は番号の案内に触れても FOCUS:SERIAL を送らなくなった(PC の受け取りは残す)。
    public const int PanelVersion = 27;
    // 前に記録がある番号の確かめ(版 27)。SERIALASK:<番号>:<文>(文は PC の確認の窓と同じ「未完了・測定 12 回・…」)。返事は求めない。
    // Tab5 は確かめの画面を出し、「はい、続きにする」で SERIAL:<数字>:CONTINUE を送る。「いいえ」は送らない。
    public const string SerialAskPrefix = "SERIALASK:";
    public static string SerialAsk(string serial, string summary) =>
        SerialAskPrefix + serial + ":" + summary.Replace("\r", "").Replace("\n", " ");
    // 直前の記録(取消の対象)の知らせ。LAST:M:<測定の説明> / LAST:O:<操作の説明> / LAST:(取り消せるものなし)。返事は求めない。
    public const string LastPrefix = "LAST:";
    public static string Last(As100201UndoTarget? target) => target is null
        ? LastPrefix
        : LastPrefix + (target.IsMeasurement ? "M:" : "O:") + target.Description;
    // 取消そのものを受け付けない理由(版 7 に追加、2026-11-27 人の指摘)。LAST:X:<理由>。シリアル番号が入っていないとき。
    // パネルは「取消」を押したときに確認を開かず、NAK と同じ形で理由を出す。この行を知らない Tab5 は「取り消せるものなし」と同じに扱う。
    public static string LastRefused(string reason) => LastPrefix + "X:" + reason;
    // パネルが操作を選んでいる途中(2 画面目以降)・1 画面目・ノズルの立ち上がりを合わせる画面(版 6)にいる。
    // ページを移ったとき・1 秒ごと・PC の確認に答えた直後に送られる。
    public const string SelectingLine = "SELECT";
    public const string HomeLine = "HOME";
    public const string NozzlePLine = "NOZZLE:P";
    public const string NozzleRLine = "NOZZLE:R";
    // ちょんちょんで合わせる画面(版 11)。ノズルの画面と同じく測定できる。
    public const string TapLine = "DEMAG:TAP";
    // 「シリアル番号を入れてください」を出している Tab5 に人が触れた(2026-12-04 人の要望。版 24 のまま)。
    // PC はアプリの画面を前に出し、番号の欄に入力先を移す。返事は求めない。知らない古いアプリは異常ログに残すだけ。
    // 版 27 の Tab5 は送らない(触れると Tab5 に数字の画面が出る。人の選択)。届いても害は無いので受け取りは残す。
    public const string FocusSerialLine = "FOCUS:SERIAL";

    public static bool TryParseScreen(string line, out As100201PanelScreen screen)
    {
        switch (line)
        {
            case SelectingLine: screen = As100201PanelScreen.Selecting; return true;
            case HomeLine: screen = As100201PanelScreen.Home; return true;
            case NozzlePLine: screen = As100201PanelScreen.NozzleP; return true;
            case NozzleRLine: screen = As100201PanelScreen.NozzleR; return true;
            case TapLine: screen = As100201PanelScreen.Tapping; return true;
            default: screen = As100201PanelScreen.Home; return false;
        }
    }

    // 今の状態の知らせ(版 6)。STATE:<モード L / N>:<測っている位相 PC1 など、止まっていれば ->:<処理中 0 / 1>:<電流 6 つ>
    // 版 8(2026-12-01): 電流は PC 位相1・2・3、CR 位相1・2・3 の順に 6 つ(版 7 までは位相3 が無く 4 つ)。
    // 電流は位相の点の mA の 10 倍(符号付き)と向き U 上り / D 下り(版 7。版 6 は位相°)。
    // 例 STATE:L:PC2:0:0U:255U:136D:-238D(位相 0° / 75° / 140° / 250°)。パネルは測っている位相のボタンに枠を付け、
    // 処理中はボタンを押せなくし、電流をボタンの名前に出す(+25.5mA↑)。
    // 画面の位置(HOME / SELECT / NOZZLE:)を受けるたびと、変わったときに送る。返事は求めない。
    public const string StatePrefix = "STATE:";
    public static string State(bool learning, string? measuringButton, bool busy, As100201SwitchSettings phases) =>
        string.Create(System.Globalization.CultureInfo.InvariantCulture,
            $"{StatePrefix}{(learning ? 'L' : 'N')}:{(string.IsNullOrEmpty(measuringButton) ? "-" : measuringButton)}:{(busy ? 1 : 0)}:" +
            $"{Current(phases.PcSinglePhaseDegrees)}:{Current(phases.PcDoublePhaseDegrees)}:{Current(phases.PcTriplePhaseDegrees)}:" +
            $"{Current(phases.CrSinglePhaseDegrees)}:{Current(phases.CrDoublePhaseDegrees)}:{Current(phases.CrTriplePhaseDegrees)}");

    // 位相 1 つ分の電流の欄(例 255U)。
    private static string Current(int degrees)
    {
        var (milliamps, rising) = As100201WaveformSettings.CurrentAtPhase(degrees);
        long tenths = (long)Math.Round(milliamps * 10, MidpointRounding.AwayFromZero);
        return string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{tenths}{(rising ? 'U' : 'D')}");
    }

    // ノズルの画面へ戻す(版 6。「合わせた」を取り消したとき)。GOTO:NOZZLE:P / GOTO:NOZZLE:R。
    public static string GotoNozzle(char side) => "GOTO:NOZZLE:" + side;
    // ちょんちょんの画面へ戻す(版 11。ちょんちょんの「合わせた」を取り消したとき)。
    public const string GotoTap = "GOTO:DEMAG:TAP";

    // ノズルの確認が済んだか(版 10、2026-12-01 人の決定)。NOZZLECHECK:<P 側 0|1>:<R 側 0|1>。返事は求めない。
    // 学習モードで、今の番号のノズル P 側・R 側を「合わせた」か「見ただけ」で確かめたら 1。番号が無いときは 0:0。
    // Tab5 は両方 1 になるまで、1 画面目に「ノズル P 側の確認」「ノズル R 側の確認」と取消だけを出す。LAST: と同じく 1 秒ごとに届く。
    public const string NozzleCheckPrefix = "NOZZLECHECK:";
    public static string NozzleCheck(bool p, bool r) => $"{NozzleCheckPrefix}{(p ? 1 : 0)}:{(r ? 1 : 0)}";

    // 最大流量の確認(②)が済んだか(版 14、2026-12-01 人の要望と決定)。MAXFLOWCHECK:<0|1>。NOZZLECHECK: と同じ時に届く。返事は求めない。
    // 着磁・減磁・スペーサー・番号を決めたとき・完了で 0 に戻る(ノズルの確認と同じ)。
    public const string MaxFlowCheckPrefix = "MAXFLOWCHECK:";
    public static string MaxFlowCheck(bool done) => MaxFlowCheckPrefix + (done ? 1 : 0);

    // ②で今の測定の間に読んだ PC・CR の最大流量(版 21、2026-12-03 人の案と回答)。MAXFLOWLIVE:<PC>;<CR>。返事は求めない。
    // 項目は「-」(まだ読めていない)か <H|M|L|N>|<短い文>(H 高い・M 合う・L 低い は済み、N は読めなかった理由。例「M|3.68 L/min」
    // 「N|流量なし（流路の切り替え?）」)。新しい測定を始めると両方「-」に戻る。読めたとき・NOZZLECHECK: と同じ時(1 秒ごと)に届く。
    public const string MaxFlowLivePrefix = "MAXFLOWLIVE:";
    public static string MaxFlowLive(As100201MaxFlowItem? pc, As100201MaxFlowItem? cr) =>
        MaxFlowLivePrefix + LiveItem(pc) + ";" + LiveItem(cr);

    private static string LiveItem(As100201MaxFlowItem? item) =>
        item is null ? "-" : item.LevelCode + "|" + As100201JudgeResult.Clean(item.ShortText);

    // 手順外の手直しの途中か(版 19、2026-12-02 人の相談と選択)。REWORK:<0|1>。NOZZLECHECK: と同じ時に届く。返事は求めない。
    // Tab5 は 1 のあいだ 1 画面目に「手直し中（手順外）」を出し、「バルブを動かす」の所を「手直しを終えた」にし、完了を押せなくする。
    public const string ReworkPrefix = "REWORK:";
    public static string Rework(bool reworking) => ReworkPrefix + (reworking ? 1 : 0);

    // 次の操作の指示(版 25)。ADVICE:<1 行目>|<2 行目>。区切りの | と改行は文から除く。
    public const string AdvicePrefix = "ADVICE:";
    public static string Advice(string title, string detail) => AdvicePrefix + CleanAdvice(title) + "|" + CleanAdvice(detail);
    private static string CleanAdvice(string text) => text.Replace("|", "/").Replace("\r", "").Replace("\n", " ");

    // 後から分かった知らせ(版 6。測り始められなかった、など)。MSG:E:<文>(異常)/ MSG:W:<文>(注意)/ MSG:I:<文>。
    public static string Message(char kind, string text) => $"MSG:{kind}:{text}";
    private string? _helloReply;

    public event Action<As100201PanelCommand>? CommandReceived;
    public event Action? Disconnected;
    public event Action<string>? StatusChanged;
    public event Action<As100201PanelBattery>? BatteryReported;
    // パネルの画面の位置(HOME / SELECT / NOZZLE:P / NOZZLE:R / DEMAG:TAP)。
    public event Action<As100201PanelScreen>? ScreenChanged;
    // 番号の案内に人が触れた(FOCUS:SERIAL)。アプリの画面を前に出す合図。
    public event Action? SerialFocusRequested;

    public As100201PanelProtocol(IAs100201SerialLink link)
    {
        _link = link;
        _link.LineReceived += HandleLine;
        _link.Disconnected += HandleDisconnected;
    }

    public bool IsConnected { get { lock (_gate) return _verified && _link.IsConnected; } }
    public long RequestVersion { get { lock (_gate) return _version; } }
    public bool InputReady
    {
        get
        {
            lock (_gate) return !_disposed && _verified && _link.IsConnected &&
                _lastFrameAt != 0 && Stopwatch.GetElapsedTime(_lastFrameAt) < FreshLimit &&
                _stableSince != 0 && Stopwatch.GetElapsedTime(_stableSince) >= RecoveryTime;
        }
    }

    // 初期化時の確認(版 6 からは Arduino を探さないので、ほかの確認と重ならない)。
    public async Task VerifyAsync(Action<string>? timingLog = null)
    {
        await _maintenanceGate.WaitAsync().ConfigureAwait(false);
        try { await Task.Run(() => VerifyCoreAsync(timingLog)).ConfigureAwait(false); }
        finally { _maintenanceGate.Release(); }
    }

    private async Task VerifyCoreAsync(Action<string>? timingLog = null)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (!_link.IsConnected) Reset();
        Volatile.Write(ref _helloReply, null);
        await _link.VerifyAsync(HelloRequest, line =>
        {
            if (!line.StartsWith(HelloPrefix, StringComparison.Ordinal)) return false;
            Volatile.Write(ref _helloReply, line);
            return true;
        }, timingLog).ConfigureAwait(false);
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (CheckHello(Volatile.Read(ref _helloReply)) is string versionError)
        {
            await _link.DisconnectAsync().ConfigureAwait(false);
            ArduinoDiagnosticLog.Write("PANEL_VERSION", versionError);
            throw new As100201PanelVersionException(versionError);
        }
        lock (_gate) _verified = true;
    }

    // 確認応答の版を見る。今の版なら null、それ以外は人に見せる理由。
    public static string? CheckHello(string? reply)
    {
        string version = reply is not null && reply.StartsWith(HelloPrefix, StringComparison.Ordinal)
            ? reply[HelloPrefix.Length..] : "不明";
        return version == PanelVersion.ToString(System.Globalization.CultureInfo.InvariantCulture) ? null :
            $"タッチパネルのスケッチの版が合いません（版 {version}、このアプリは版 {PanelVersion}）。" +
            "firmware のタッチパネル用スケッチを書き込み直してください。";
    }

    // 受信が一時停止しただけなら同じポートでの受信再開を待つ。3 秒以上応答がない・切断ではポートを開き直して確認する。
    // LOGGER・WF1973・Arduino には触れない。
    public async Task MaintainAsync()
    {
        if (_disposed || !await _maintenanceGate.WaitAsync(0).ConfigureAwait(false)) return;
        bool attempted = false;
        try
        {
            if (InputReady)
            {
                ArduinoDiagnosticLog.CompleteIfActive("タッチパネルの定期応答が安定しました。");
                return;
            }
            bool connected = IsConnected;
            double age;
            bool report = false;
            lock (_gate)
            {
                age = _lastFrameAt == 0 ? double.PositiveInfinity : Stopwatch.GetElapsedTime(_lastFrameAt).TotalSeconds;
                if (connected && age >= 1 && !_staleLogged)
                {
                    _staleLogged = true;
                    _stableSince = 0;
                    _version++;
                    report = true;
                }
            }
            if (report)
            {
                ArduinoDiagnosticLog.Write("PANEL_HEARTBEAT_STALE", "タッチパネルの定期応答が1秒以上停止。操作ボタンと測定開始を禁止します。");
                StatusChanged?.Invoke("タッチパネルの定期応答が停止。受信再開を待っています。");
            }
            if (connected && age < 3) return;
            if (Environment.TickCount64 < _nextAttempt) return;
            attempted = true;
            _nextAttempt = Environment.TickCount64 + 2000;
            await Task.Run(async () =>
            {
                Reset();
                await _link.DisconnectAsync().ConfigureAwait(false);
                if (_disposed) return;
                await VerifyCoreAsync().ConfigureAwait(false);
            }).ConfigureAwait(false);
            if (!_disposed) StatusChanged?.Invoke("タッチパネルを再接続しました。定期応答の安定を確認しています。");
        }
        catch (Exception ex)
        {
            Reset();
            if (!_disposed)
            {
                ArduinoDiagnosticLog.Write("PANEL_RECONNECT_WAIT", ex.Message);
                StatusChanged?.Invoke(ex is As100201PanelVersionException
                    ? ex.Message
                    : "タッチパネルの接続を待っています。USB か Wi-Fi でつながれば自動で再確認します。");
            }
        }
        finally
        {
            if (attempted) _nextAttempt = Environment.TickCount64 + 2000;
            _maintenanceGate.Release();
        }
    }

    // 今の道を閉じて、USB → Wi-Fi の順に選び直す(2026-11-18 人の決定: Wi-Fi 中に USB が挿されたら、空いているときに USB へ戻す)。
    // 見張りの再接続と同じ手順。つながれば true。つながらなければ false で、見張り(MaintainAsync)が 2 秒おきに再接続する。
    // 見張りや接続確認が動いている間は何もせず false。
    public async Task<bool> ReselectAsync()
    {
        if (_disposed || !await _maintenanceGate.WaitAsync(0).ConfigureAwait(false)) return false;
        try
        {
            await Task.Run(async () =>
            {
                Reset();
                await _link.DisconnectAsync().ConfigureAwait(false);
                ObjectDisposedException.ThrowIf(_disposed, this);
                await VerifyCoreAsync().ConfigureAwait(false);
            }).ConfigureAwait(false);
            if (!_disposed) StatusChanged?.Invoke("タッチパネルを再接続しました。定期応答の安定を確認しています。");
            return true;
        }
        catch (Exception ex)
        {
            Reset();
            if (!_disposed)
            {
                ArduinoDiagnosticLog.Write("PANEL_RECONNECT_WAIT", ex.Message);
                StatusChanged?.Invoke(ex is As100201PanelVersionException
                    ? ex.Message
                    : "タッチパネルの接続を待っています。USB か Wi-Fi でつながれば自動で再確認します。");
            }
            return false;
        }
        finally
        {
            _nextAttempt = Environment.TickCount64 + 2000;
            _maintenanceGate.Release();
        }
    }

    // 記録できた(ACK:<受け取った行>)・できなかった(NAK:<理由>)をパネルへ返す。パネルは短く表示する。
    // 送れなくても呼び出し側の記録は済んでいるので、例外は異常ログに残して次の再接続に任せる。
    public bool TrySend(string line)
    {
        if (_disposed || !_link.IsConnected) return false;
        try
        {
            _link.SendLine(line);
            return true;
        }
        catch (Exception ex) when (ex is InvalidOperationException or IOException or TimeoutException or UnauthorizedAccessException)
        {
            ArduinoDiagnosticLog.Write("PANEL_SEND_ERROR", line + " / " + ex.Message);
            return false;
        }
    }

    public static string Ack(As100201PanelCommand command) => "ACK:" + command.Line;
    public static string Nak(string reason) => "NAK:" + reason;

    private void HandleLine(string line)
    {
        if (_disposed) return;
        if (line == "DIAG_BOOT:1")
        {
            // 接続の確認応答とは別。パネル再起動後の古い操作を無効にする。
            Reset();
            ArduinoDiagnosticLog.Write("PANEL_BOOT", "タッチパネルの起動通知");
        }
        else if (line.StartsWith("DIAG_FRAME:"))
        {
            string[] parts = line.Split(':');
            if (parts.Length != 3 || !uint.TryParse(parts[1], out uint sequence) ||
                !uint.TryParse(parts[2], out uint boardMillis)) return;
            long now = Stopwatch.GetTimestamp();
            lock (_gate)
            {
                bool gap = _lastFrameAt == 0 || Stopwatch.GetElapsedTime(_lastFrameAt, now) >= FreshLimit;
                if (_lastSequence is uint previous && _lastBoardMillis is uint previousMillis)
                {
                    uint step = unchecked(sequence - previous);
                    uint boardDelta = unchecked(boardMillis - previousMillis);
                    double pcDelta = Stopwatch.GetElapsedTime(_lastFrameAt, now).TotalMilliseconds;
                    if (step != 1 || boardDelta >= 1000 || pcDelta >= 1000)
                    {
                        ArduinoDiagnosticLog.Write("PANEL_FRAME_GAP", $"seq={previous}->{sequence} / パネル経過={boardDelta}ms / PC受信間隔={pcDelta:F1}ms");
                        gap = true;
                    }
                }
                if (gap || _stableSince == 0)
                {
                    _stableSince = now;
                    _version++;
                    ArduinoDiagnosticLog.Write(_lastFrameAt == 0 ? "PANEL_WARMUP" : "PANEL_RECOVERY", "タッチパネルの定期応答の継続を1秒間確認。古い操作は破棄します。");
                }
                _lastFrameAt = now;
                _lastSequence = sequence;
                _lastBoardMillis = boardMillis;
                _staleLogged = false;
            }
        }
        else if (line.StartsWith(As100201PanelBattery.Prefix, StringComparison.Ordinal))
        {
            // 電池残量は受け付けの決まり(定期応答の安定)と関係なく知らせる。形が違えば異常ログにだけ残す。
            if (As100201PanelBattery.TryParse(line, out var battery)) BatteryReported?.Invoke(battery);
            else ArduinoDiagnosticLog.Write("PANEL_UNKNOWN_LINE", line);
        }
        else if (TryParseScreen(line, out var screen))
        {
            // パネルの画面の位置(版 4・6)。受け付けの決まり(定期応答の安定)と関係なく知らせる。つなぎ直した直後にも届くため。
            ScreenChanged?.Invoke(screen);
        }
        else if (line == FocusSerialLine)
        {
            // 画面を前に出すだけで記録は変えないので、定期応答の安定を待たずに知らせる。
            SerialFocusRequested?.Invoke();
        }
        else if (As100201PanelCommand.TryParse(line, out var command))
        {
            if (InputReady) CommandReceived?.Invoke(command);
            else
            {
                ArduinoDiagnosticLog.Write("PANEL_COMMAND_DROPPED", "復旧確認中の操作を破棄 / " + line);
                TrySend(Nak("接続の確認中です。少し待ってから押し直してください"));
            }
        }
        else if (!line.StartsWith(HelloPrefix, StringComparison.Ordinal))
        {
            // 接続確認の応答は通信部品が受け取る。それ以外の知らない行は異常ログにだけ残す。
            ArduinoDiagnosticLog.Write("PANEL_UNKNOWN_LINE", line);
        }
    }

    private void Reset()
    {
        lock (_gate)
        {
            _verified = false;
            _lastFrameAt = _stableSince = 0;
            _lastSequence = _lastBoardMillis = null;
            _staleLogged = false;
            _version++;
        }
    }

    private void HandleDisconnected()
    {
        Reset();
        if (!_disposed) Disconnected?.Invoke();
    }

    public void Dispose()
    {
        _disposed = true;
        Reset();
        _link.LineReceived -= HandleLine;
        _link.Disconnected -= HandleDisconnected;
        _link.Dispose();
    }
}

// パネルの画面の位置(版 6)。Selecting は操作を選んでいる途中(操作の画面・減磁・スペーサー・取消の確認)で、測定を始めない。
// NozzleP / NozzleR はノズルの立ち上がりを合わせる画面で、測定できる(測っている間は PC / CR を押しても区切らない)。
// Tapping は減磁のちょんちょんで合わせる画面(版 11)。ノズルの画面と同じく測定でき、PC も CR も押せる。
internal enum As100201PanelScreen
{
    Home,
    Selecting,
    NozzleP,
    NozzleR,
    Tapping
}

// タッチパネルのスケッチの版がアプリと合わない(書き込み直しが要る)。
internal sealed class As100201PanelVersionException(string message) : InvalidOperationException(message);
