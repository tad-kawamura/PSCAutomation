using System.Diagnostics;

namespace PSCAutomation.Apps.AS100201SwitchController;

// タッチパネル(M5Stack Tab5)の接続・見張りと、発振器・測定のボタン(版 6、2026-11-27 人の承認。SPEC_調整操作の記録.md「版 6 の変更」)。
// 版 6 で Arduino のスイッチ箱をなくし、通常モードでも Tab5 を使う。
//   - PC / CR(PHASE:): 位相を出し直し、止まっていれば測り始める。測っている間に押したら、区切らずに位相だけ出し直す
//     (版 8、2026-12-01 人の決定。それまでは学習モードの 1 画面目だけ止めて保存してから測り直していたが、LOGGER の線が消えるため)。
//     PC と CR が 1 本の xdt に混ざることがあるので、測定の行の「側」とファイル名には、その測定で使った位相を全部書く
//   - バルブを動かす(VALVE): 測っていれば止めて保存し、WF1973 の出力を OFF にする(パネルは操作の画面へ移る。出力 OFF は 2026-12-01 午後から)
//   - 測り直す(REMEASURE): 保存して、同じ位相ですぐ測り直す(ノズルの画面。線が重なって見にくくなったとき)
//   - 測定停止(STOP): 通常モードの 1 画面目。PC の画面の「測定停止」も同じ(Tab5 が切れたとき用)
// 止めてから測り始めるまでは LOGGER が止まりきるのを待つので数秒かかる。その間はパネルの処理中(PanelBusy)として、
// Tab5 のボタンと PC の画面のボタン(測定停止を除く)を押せなくする。返事(ACK)は受け付けた時点で返し、測っている位相は STATE: で知らせる。
internal sealed partial class MainForm : Form
{
    private As100201PanelScreen _panelScreen = As100201PanelScreen.Home;
    // パネルが操作を選んでいる途中(操作の画面・減磁・スペーサー・取消の確認)。選び終わるまで測定を始めない(版 4)。
    private bool _panelSelecting => _panelScreen == As100201PanelScreen.Selecting;
    private bool _panelSequenceBusy;
    private CancellationTokenSource? _panelSequenceCancel;
    private string? _lastPanelStateLine;
    // LOGGER が止まりきるのを待つ上限(AI の仮決め)。データの読み出しが長くても、ふつうは数秒で止まる。
    private static readonly TimeSpan StopWaitLimit = TimeSpan.FromSeconds(20);

    // PC / CR で区切って測り直すなど、パネルのボタンの処理をしている(その間は測定停止のほかは押せない)。
    private bool PanelBusy => _panelSequenceBusy;

    private void InitializePanel()
    {
        _panel = new As100201PanelProtocol(CreatePanelLink());
        _panel.CommandReceived += PanelCommandReceived;
        _panel.Disconnected += PanelDisconnected;
        _panel.StatusChanged += PanelStatusChanged;
        _panel.BatteryReported += PanelBatteryReported;
        _panel.ScreenChanged += PanelScreenChanged;
        _panel.SerialFocusRequested += PanelSerialFocusRequested;
    }

    private void UpdatePanelControls()
    {
        if (_panel is null)
        {
            _panelValueLabel.Text = "未設定";
            _panelValueLabel.ForeColor = Color.DarkRed;
            return;
        }
        var details = new List<string>();
        if (_panelPaths?.ActivePath is As100201PanelPath path and not As100201PanelPath.None)
            details.Add(As100201PanelPathLink.PathName(path));
        if (_panelBattery is not null) details.Add(_panelBattery.DisplayText);
        string suffix = details.Count == 0 ? "" : "（" + string.Join("・", details) + "）";
        if (_panel.InputReady)
        {
            if (_panelSelecting) suffix += "　選択中（測定できません）";
            else if (_panelScreen is As100201PanelScreen.NozzleP or As100201PanelScreen.NozzleR)
                suffix += $"　ノズル {(_panelScreen == As100201PanelScreen.NozzleP ? 'P' : 'R')} 側を合わせています";
            else if (_panelScreen == As100201PanelScreen.Tapping) suffix += "　ちょんちょんで減磁しています";
            if (PanelBusy) suffix += "　処理中";
        }
        _panelValueLabel.Text = _panel.InputReady ? "タッチパネル　接続済み" + suffix
            : _panel.IsConnected ? "定期応答の確認中" + suffix : "接続待ち（USB / Wi-Fi を自動再確認）";
        _panelValueLabel.ForeColor = _panel.InputReady ? Color.DarkGreen : Color.DarkRed;
    }

    // 発振器のボタンの名前(PC1 など)。今までのスイッチ名の 1 回押し・2 回押しに当たる。
    // DC(版 12)は DCP(+5V)/ DCN(-5V)。
    private static string PanelButtonCode(As100201Switch press) =>
        press.Kind == As100201PressKind.Dc ? (press.Button == "PC_go" ? "DCP" : "DCN") :
        (press.Button == "PC_go" ? "PC" : "CR") + press.Kind switch
        {
            As100201PressKind.Double => "2",
            As100201PressKind.Triple => "3",
            _ => "1"
        };

    private static string PanelButtonName(As100201Switch press) => As100201PanelCommand.PhaseDisplayName(PanelButtonCode(press));

    // 今の状態を Tab5 へ知らせる(STATE:)。変わったときと、パネルが画面の位置を送ってくるたび(force)。
    private void SendPanelState(bool force = false)
    {
        if (_panel is null || _closing || IsDisposed) return;
        // 測っているが位相を出し直していない(PC の「測定開始（確認用）」だけで始めた)ときは M(版 7。Tab5 の測定停止を押せるように)。
        string? measuring = !_measurementStarted ? null : _lastWaveform is (As100201Switch press, _) ? PanelButtonCode(press) : "M";
        bool busy = PanelBusy || _operationInProgress || _checkingConnections;
        string line = As100201PanelProtocol.State(IsLearningMode, measuring, busy, _switchSettings);
        if (!force && line == _lastPanelStateLine) return;
        if (_panel.TrySend(line)) _lastPanelStateLine = line;
    }

    // 直前の記録(取消の対象)をパネルへ知らせる(版 5、2026-11-26。学習モードだけ)。返事は求めない。
    // 測っている最中なら、取消は止めた測定を「使わない」にするので、今の測定を対象として出す(版 6。触れても止まらなくなったため)。
    private void SendLastRecord()
    {
        if (_panel is null || _learning is null || _closing) return;
        if (_measurementStarted && _learning is { Blocked: false, SerialNumber: not null })
        {
            var (side, _, _) = DescribeMeasurementWaveforms();
            _panel.TrySend(As100201PanelProtocol.LastPrefix + "M:今の測定 " + (side.Length == 0 ? "側なし" : side) + "（止めて使わない）");
        }
        else _panel.TrySend(_learning.LastLine());
        // ノズルの確認が済んだか(版 10)。同じ時に送る(番号を決めた・確かめた・取り消したときと、1 秒ごと)。
        _panel.TrySend(_learning.NozzleCheckLine());
        // 最大流量の確認が済んだか(版 14)。同じ時に送る。
        _panel.TrySend(_learning.MaxFlowCheckLine());
        // ②で今の測定の間に読んだ PC・CR の最大流量(版 21)。同じ時に送る(読めたときは ReadMaxFlowLive がすぐ送る)。
        string live = MaxFlowLiveLine();
        if (_panel.TrySend(live)) _lastMaxFlowLiveLine = live;
        // 手順外の手直しの途中か(版 19)。同じ時に送る。
        _panel.TrySend(_learning.ReworkLine());
        // 完了の前の判定が合格か(版 23)。同じ時に送る。
        _panel.TrySend(_learning.JudgeOkLine());
        // 次の操作の指示(版 25)。同じ時に送る(変わったときは UpdateAdvice がすぐ送る)。
        SendAdvice(force: true);
    }

    // 接続確認(版 6 からは Arduino を探さないので、ほかの確認と重ならない)。失敗理由を返す。
    private async Task<string?> VerifyPanelAsync()
    {
        if (_panel is null) return null;
        var details = new List<string>();
        var timer = Stopwatch.StartNew();
        Exception? error = null;
        try { await Task.Run(() => _panel.VerifyAsync(details.Add)); }
        catch (Exception ex) { error = ex; }
        timer.Stop();
        foreach (string detail in details) AppendLog(detail.Replace("Arduino内訳", "タッチパネル内訳"));
        AppendLog($"処理時間：タッチパネル接続確認 = {timer.Elapsed.TotalSeconds:F3} 秒" + (error is null ? "（成功）" : "（失敗）"));
        return error is null ? null : "タッチパネル: " + error.Message + "（タッチパネルがないと測定できません。" +
            "Tab5 の電源、USB ケーブル、または PC の Wi-Fi 子機が Tab5 の Wi-Fi につながっているかを確かめてください。" +
            "Tab5 が無いまま試すときは、引数 " + As100201VirtualPanelLink.CommandLineSwitch + " で起動してください。開発用）";
    }

    // 確認が通った道が前回と違う(最初につながったときも)。両方つながっていれば USB、切れたらもう一方へ移る(2026-11-13 承認)。
    // Wi-Fi の子機をつなぎ直した・つなぎ直せなかった(2026-11-17)。
    private void PanelWifiNotice(string message) => PostToUi(() => AppendLog(message));

    // 使っていた USB が切れたら、Wi-Fi の失敗を待たずに子機をつなぎ直す(2026-11-17 人の決定 C)。
    // アプリが USB を開くと Tab5 が再起動し、子機は古いつながりのまま残っていることがほぼ確実なため。
    private void PanelPathLost(As100201PanelPath path)
    {
        if (path == As100201PanelPath.Usb) _panelWifi?.RefreshNow("使っていた USB が切れたため");
    }

    // Wi-Fi で使っている最中に Tab5 の USB が挿されたら、空いているときに USB へ戻す(2026-11-18 人の決定)。
    // 決まりは As100201UsbReturnWatch。見張りの周期(0.5 秒)ごとに呼ぶ。
    // 空いている = 測っていない・1 画面目(ノズルの画面も含めて、ほかの画面では戻さない。USB を開くと Tab5 が再起動して 1 画面目に戻るため)。
    private async Task ReturnPanelToUsbIfIdleAsync()
    {
        if (_panel is null || _panelPaths is null || _closing) return;
        As100201PanelPath path = _panelPaths.ActivePath;
        As100201UsbState usb = path == As100201PanelPath.Wifi
            ? await Task.Run(As100201SerialLink.PanelUsbState)
            : As100201UsbState.Unknown;
        if (_closing || IsDisposed) return;
        bool idle = _panel.InputReady && !_measurementStarted && _panelScreen == As100201PanelScreen.Home &&
            !_operationInProgress && !_waveformRestartInProgress && !PanelBusy;
        if (!_usbReturnWatch.Update(path, usb, idle, Environment.TickCount64)) return;
        // 選び直しは数秒かかるので待たない(見張りの周期を止めないため)。見張り(MaintainAsync)とは同じ鍵で順番になる。
        _ = ReselectPanelForUsbAsync();
    }

    private async Task ReselectPanelForUsbAsync()
    {
        if (_panel is null || _panelPaths is null) return;
        AppendLog("タッチパネルの USB が挿されたので、USB に戻します（数秒、パネルの操作と測定の開始を受け付けません）。");
        // 選び直す間はパネルの画面がどこにあるか分からなくなる。つながったらパネルが画面の位置を送り直す。
        _panelBattery = null;
        _panelScreen = As100201PanelScreen.Home;
        RefreshReadiness();
        UpdateControls();
        bool connected = await _panel.ReselectAsync();
        if (_closing || IsDisposed) return;
        As100201PanelPath now = _panelPaths.ActivePath;
        if (!connected)
            AppendLog("タッチパネルを選び直せませんでした。自動で再接続を確認します（USB を先に、なければ Wi-Fi）。");
        else if (now == As100201PanelPath.Wifi)
            AppendLog("タッチパネルの USB では確認できず、Wi-Fi のままです。USB に戻すには、USB を挿し直すか「確認」を押してください。");
        RefreshReadiness();
        UpdateControls();
    }

    private void PanelPathChanged(As100201PanelPath path)
    {
        PostToUi(() =>
        {
            string name = As100201PanelPathLink.PathName(path);
            AppendLog(_lastPanelPath == As100201PanelPath.None
                ? $"タッチパネルは {name} でつながっています。"
                : $"タッチパネルの道を {As100201PanelPathLink.PathName(_lastPanelPath)} から {name} に切り替えました。");
            _lastPanelPath = path;
            UpdateControls();
        });
    }

    // 電池残量(30 秒ごと)。少なくなったら 1 回だけログに出す(2026-11-13 承認)。
    private void PanelBatteryReported(As100201PanelBattery battery)
    {
        PostToUi(() =>
        {
            _panelBattery = battery;
            if (_batteryWatch.Update(battery) is string warning) AppendLog(warning);
            UpdateControls();
        });
    }

    // パネルの画面の位置(HOME / SELECT / NOZZLE:)。1 秒ごとと確認の直後に届くので、そのたびに直前の記録(LAST:)と
    // 今の状態(STATE:)も送り直す(つなぎ直し・パネルの再起動のあとも、パネルの表示が PC と揃うように)。
    private void PanelScreenChanged(As100201PanelScreen screen) => PostToUi(() =>
    {
        SetPanelScreen(screen);
        SendLastRecord();
        SendPanelState(force: true);
    });

    private void SetPanelScreen(As100201PanelScreen screen)
    {
        if (_panelScreen == screen) return;
        _panelScreen = screen;
        AppendLog(screen switch
        {
            As100201PanelScreen.Selecting => "タッチパネルで操作を選んでいます。選び終わるまで測定を始めません。",
            As100201PanelScreen.NozzleP => "タッチパネル：ノズル P 側の立ち上がりを合わせる画面です（CR は押せません）。",
            As100201PanelScreen.NozzleR => "タッチパネル：ノズル R 側の立ち上がりを合わせる画面です（PC は押せません）。",
            As100201PanelScreen.Tapping => "タッチパネル：ちょんちょんで減磁する画面です（PC・CR とも押せます。「合わせた」まで区切りません）。",
            _ => "タッチパネルが 1 画面目に戻りました。測定を始められます。"
        });
        RefreshReadiness();
        UpdateControls();
    }

    private void PanelDisconnected()
    {
        PostToUi(() =>
        {
            _panelBattery = null;
            // パネルの画面がどこにあるか分からなくなる。つなぎ直したらパネルが画面の位置を送り直す。
            _panelScreen = As100201PanelScreen.Home;
            _lastPanelStateLine = null;
            AppendLog("タッチパネルの通信が途切れました。自動で再接続を確認します（USB を先に、なければ Wi-Fi）。" +
                "途切れている間は測定を始められません（測っていれば続きます。止めるときは PC の画面の「測定停止」）。");
            RefreshReadiness();
            UpdateControls();
        });
    }

    private void PanelStatusChanged(string message)
    {
        PostToUi(() =>
        {
            if (_lastPanelStatus == message) return;
            _lastPanelStatus = message;
            AppendLog(message);
        });
    }

    private void PanelCommandReceived(As100201PanelCommand command)
    {
        long receivedAt = Stopwatch.GetTimestamp();
        long version = _panel!.RequestVersion;
        PostToUi(() =>
        {
            if (_panel is null) return;
            if (version != _panel.RequestVersion || !_panel.InputReady ||
                Stopwatch.GetElapsedTime(receivedAt).TotalSeconds >= 1)
            {
                ArduinoDiagnosticLog.Write("PANEL_COMMAND_DROPPED", "遅延または復旧前の操作を破棄 / " + command.Line);
                _panel.TrySend(As100201PanelProtocol.Nak("接続の確認中です。押し直してください"));
                return;
            }
            ExecutePanelCommand(command);
        });
    }

    private void ExecutePanelCommand(As100201PanelCommand command)
    {
        if (_panel is null) return;
        using var observation = PcDelayObservation.Begin("UI.Panel:" + command.Line);
        AppendLog($"タッチパネル {command.DisplayName} を受信");
        if (PanelBusy || _operationInProgress)
        {
            AppendLog($"処理中のため、{command.DisplayName} は受け付けません。");
            _panel.TrySend(As100201PanelProtocol.Nak("処理中です。終わってから押し直してください"));
            return;
        }
        switch (command.Kind)
        {
            case As100201PanelCommandKind.Phase:
                HandlePanelPhase(command);
                break;
            case As100201PanelCommandKind.Remeasure:
                HandlePanelRemeasure(command);
                break;
            case As100201PanelCommandKind.Valve:
                // 番号が入っていない間は断る(Tab5 は 1 画面目に戻り、理由を出す。2026-11-27 人の指摘)。
                // 版 19: 手順外の手直しの途中も断る。
                if (IsLearningMode && _learning?.ValveRefusal(_measurementStarted) is string valveRefusal)
                {
                    AppendLog($"{command.DisplayName}：受け付けません（{valveRefusal}）。");
                    _panel.TrySend(As100201PanelProtocol.Nak(valveRefusal));
                    break;
                }
                _panel.TrySend(As100201PanelProtocol.Ack(command));
                StopForPanel(command, As100201LearningSession.StopByValve);
                // 指令信号も止める(2026-12-01 人の要望。バルブ・スペーサーを触る間に出し続けない)。
                StopWaveformOutput(command.DisplayName);
                if (IsLearningMode) AfterLearningChange();
                break;
            case As100201PanelCommandKind.Pause:
                // 一時停止(版 18、2026-12-02 人の要望と選択)。「バルブを動かす」と同じ止め方(測っていれば止めて保存し、指令信号も止める)。
                // 台帳にほかの行は書かず、合わせている途中・①②も変えない。番号が無くても受け付ける(止めるだけなので)。
                // 再開は発振器のボタン(StartWithPhaseAsync が出力を ON に戻す)。
                _panel.TrySend(As100201PanelProtocol.Ack(command));
                StopForPanel(command, As100201LearningSession.StopByPause);
                StopWaveformOutput(command.DisplayName);
                if (IsLearningMode) AfterLearningChange();
                break;
            case As100201PanelCommandKind.Judge:
                HandlePanelJudge(command);
                break;
            case As100201PanelCommandKind.Serial:
                HandlePanelSerial(command);   // 版 27: Tab5 の数字の画面で打ったシリアル番号
                break;
            case As100201PanelCommandKind.MaxFlowCheck:
                HandlePanelMaxFlow(command);
                break;
            case As100201PanelCommandKind.Stop:
                _panel.TrySend(As100201PanelProtocol.Ack(command));
                // 版 7 から学習モードの 1 画面目にもある(止めて保存し、1 画面目のまま。停止のきっかけ「Tab5 の測定停止」)。
                StopMeasurement(As100201LearningSession.StopByPanelStop, "タッチパネルの測定停止");
                if (IsLearningMode) AfterLearningChange();
                ShowLoggerForPanel("タッチパネルの測定停止");
                break;
            default:
                if (!IsLearningMode)
                {
                    // 通常モードの Tab5 には測定のボタンしか出ない(版 6)。念のため記録せずに断る。
                    AppendLog($"通常モードでは {command.DisplayName} を記録しません。");
                    _panel.TrySend(As100201PanelProtocol.Nak("通常モードでは記録しません"));
                    return;
                }
                ExecuteLearningCommand(command);
                break;
        }
        SendPanelState();
        UpdateControls();
    }

    // 測っていれば止めて、そこまでの波形を測定の行にする(xdt は LOGGER が停止に戻ったときに保存する)。
    private void StopForPanel(As100201PanelCommand command, string trigger)
    {
        EndFastForward(command.DisplayName);   // 早送りの途中なら、先に 0.02 Hz に戻す(2026-12-03 人の決定)
        if (!_measurementStarted || !_logger.IsInitialized || !_templateLoaded) return;
        // 保存できず止まっているときも止める(測定の行は覚えておく)。
        _logger.Stop();
        _measurementState.ReadAfter = 0;
        AppendLog($"タッチパネル（{command.DisplayName}）のため WAVE LOGGER へ停止を要求しました。");
        LearningMeasurementStopped(trigger);
        RefreshLoggerState();
        ShowLoggerForPanel($"タッチパネル（{command.DisplayName}）");
    }

    // PC / CR(版 6)。ノズルの画面では、合わせている側でないボタンは押し間違いなので受け付けない(2026-11-27 人の決定)。
    private void HandlePanelPhase(As100201PanelCommand command)
    {
        As100201Switch press = command.ToSwitch();
        string name = PanelButtonName(press);
        if ((_panelScreen == As100201PanelScreen.NozzleP && press.Button == "CR_go") ||
            (_panelScreen == As100201PanelScreen.NozzleR && press.Button == "PC_go"))
        {
            char side = _panelScreen == As100201PanelScreen.NozzleP ? 'P' : 'R';
            AppendLog($"ノズル {side} 側を合わせている間は {name} を受け付けません（押し間違い）。");
            _panel!.TrySend(As100201PanelProtocol.Nak($"{side} 側を合わせている間は {name[..2]} を押せません"));
            return;
        }
        // 測っている間は区切らずに位相だけ出し直す(版 8、2026-12-01 人の決定「いつも線を残す」)。
        // それまでは学習モードの 1 画面目だけ、止めて保存してから測り直していた(LOGGER の線が消えていた)。
        bool keepMeasuring = _measurementStarted;
        string refusal;
        if (keepMeasuring ? !CanRestartWhileMeasuring(out refusal) : !CanExecuteSwitch(press, out refusal))
        {
            AppendLog($"{name}：{refusal}");
            _panel!.TrySend(As100201PanelProtocol.Nak(refusal));
            return;
        }
        _panel!.TrySend(As100201PanelProtocol.Ack(command));
        // 測っている間は、跳ばさずに早送りする(2026-12-03 人の承認。SPEC.md「追加: 早送り」)。処理中にしない(押し直しを受け付ける)。
        if (keepMeasuring && CanFastForward(press))
        {
            StartFastForward(press, name);
            return;
        }
        _ = RunPanelSequenceAsync(name, async cancel =>
        {
            if (!await RestartWaveformAsync(press, cancel)) return;
            if (!keepMeasuring) StartFromPanel(name);
        });
    }

    // 測り直す(版 6、ノズルの画面)。保存して、同じ位相ですぐ測り始める(WF1973 は出したまま)。
    private void HandlePanelRemeasure(As100201PanelCommand command)
    {
        if (!_measurementStarted && command.FromOperations)
        {
            HandlePanelRemeasureFromOperations(command);
            return;
        }
        if (!_measurementStarted)
        {
            AppendLog("測り直す：測定していません。");
            _panel!.TrySend(As100201PanelProtocol.Nak("測定していません"));
            return;
        }
        _panel!.TrySend(As100201PanelProtocol.Ack(command));
        _ = RunPanelSequenceAsync("測り直す", async cancel =>
        {
            if (!await StopAndWaitAsync(As100201LearningSession.StopByRemeasure, "測り直す", cancel)) return;
            StartFromPanel("測り直す");
        });
    }

    // 再調整の画面の「測り直す」(版 24、2026-12-03 人の要望と選択。SPEC_調整操作の記録.md「版 24 の変更」)。
    // 再調整で止めた測定を、止める前に出していた位相(_lastOutputPress)で出し直して測り始める。Tab5 は送った時点で 1 画面目へ移る。
    // 「戻る」のあと発振器のボタンを押すのと同じ(台帳に書くのは押した行と測定の行だけ。再調整の操作は記録しない)。
    private void HandlePanelRemeasureFromOperations(As100201PanelCommand command)
    {
        // Tab5 は 1 画面目に移ってから画面の位置(HOME)を送るので、この行が先に届く。選んでいる途中のままだと測定を断るため、先に 1 画面目にする。
        SetPanelScreen(As100201PanelScreen.Home);
        if (_lastOutputPress is not As100201Switch press)
        {
            AppendLog($"{command.DisplayName}：止める前の位相が分からないため、測り始めません。");
            _panel!.TrySend(As100201PanelProtocol.Nak(NakNoLastPhase));
            return;
        }
        string name = PanelButtonName(press);
        if (!CanExecuteSwitch(press, out string refusal))
        {
            AppendLog($"{command.DisplayName}（{name}）：{refusal}");
            _panel!.TrySend(As100201PanelProtocol.Nak(refusal));
            return;
        }
        _panel!.TrySend(As100201PanelProtocol.Ack(command));
        AppendLog($"{command.DisplayName}：止める前と同じ {name} で測り始めます。");
        _ = RunPanelSequenceAsync(command.DisplayName, async cancel =>
        {
            if (!await RestartWaveformAsync(press, cancel)) return;
            StartFromPanel(command.DisplayName);
        });
    }

    internal const string NakNoLastPhase = "止める前の位相が分かりません。発振器のボタンで測り始めてください";

    // 判定の合格範囲・しきい値(結果の Excel の雛形の値。版 13)。
    private static readonly As100201JudgeSettings JudgeSettings = new();

    // 判定(版 13、2026-12-01 人の要望と回答。SPEC_調整操作の記録.md「版 13 の変更」)。測っていれば止めて保存し、
    // WF1973 の出力も止めて、保存した xdt で簡易判定する。結果は Tab5(JUDGE:)・ログ・台帳(判定の行)に出す。
    private void HandlePanelJudge(As100201PanelCommand command) =>
        ReadMeasurementForPanel(command, "判定", As100201LearningSession.StopByJudge, _learning?.JudgeRefusal(_measurementStarted),
            "判定します", "判定できませんでした", async (learning, path, segments, cancel) =>
            {
                var result = await Task.Run(() => As100201Judgement.JudgeXdt(path, segments, JudgeSettings), cancel);
                AppendLog($"判定（{As100201LearningSession.LedgerFileText(path)}）：{result.LedgerNote()}");
                learning.RecordJudgement(path, result);
                // 版 23: 完了の前の判定(合わせたもの)を先に知らせ、そのあと結果の画面を出す。
                _panel?.TrySend(learning.JudgeOkLine());
                _panel?.TrySend(result.PanelLine());
            });

    // 最大流量の確認の「合う」の範囲(暫定。版 14)。
    private static readonly As100201MaxFlowSettings MaxFlowSettings = new();

    // 最大流量の確認の「確認した」(画面②、版 14、2026-12-01 人の要望と決定。SPEC_調整操作の記録.md「版 14 の変更」)。
    // 判定と同じく xdt を用意して PC は +30 mA、CR は −30 mA の流量を読み、高い・合う・低いを出す。台帳に操作「最大流量の確認」の
    // 行を書いて②を済んだにし、Tab5 に MAXFLOWCHECK:1 と結果(MAXFLOW:)を送る。読めなければ記録せず、Tab5 は②のまま。
    // 版 21(2026-12-03): 両方の側を測定中に読めている(済み)ときだけ受け付け、その値をそのまま結果と台帳に書く
    // (Tab5 に出した値と台帳を揃える。xdt は今までどおり止めて保存し、台帳の「ファイル」に書く)。
    private void HandlePanelMaxFlow(As100201PanelCommand command)
    {
        var (pc, cr) = (_maxFlowLivePc, _maxFlowLiveCr);
        ReadMeasurementForPanel(command, "最大流量の確認", As100201LearningSession.StopByMaxFlowChecked,
            _learning?.MaxFlowRefusal(_measurementStarted) ?? MaxFlowLiveRefusal(),
            "最大流量を記録します", "最大流量を確かめられませんでした", (learning, path, segments, cancel) =>
            {
                var result = new As100201MaxFlowResult(pc!, cr!, MaxFlowSettings, JudgeSettings.RatedCurrent);
                AppendLog($"最大流量の確認（{As100201LearningSession.LedgerFileText(path)}）：{result.LedgerNote()}");
                if (learning.RecordMaxFlowCheck(path, result.LedgerNote()) is string nak)
                {
                    _panel?.TrySend(As100201PanelProtocol.Message('E', "最大流量の確認を記録できませんでした：" + nak[(nak.IndexOf(':') + 1)..]));
                    return Task.CompletedTask;
                }
                SendLastRecord();   // MAXFLOWCHECK:1 を先に(結果の画面を閉じたら操作の画面になるように)
                _panel?.TrySend(result.PanelLine());
                return Task.CompletedTask;
            });
    }

    // 判定(版 13)と最大流量の確認(版 14)で読む xdt を用意して use に渡す。測っていれば止めて保存し(WF1973 の出力も止める)、
    // 測っていなければ直前に止めた測定の xdt(版 14、2026-12-01 人の要望「測定停止の波形も判定したい」。それまでは断っていた)。
    // 止めた測定でも WF1973 の出力は止める(判定のあとは操作に進むため。測っていたときと同じ)。
    private void ReadMeasurementForPanel(As100201PanelCommand command, string name, string stopTrigger, string? refusal,
        string purpose, string failure, Func<As100201LearningSession, string, List<As100201JudgeSegment>, CancellationToken, Task> use)
    {
        if (!IsLearningMode || _learning is null)
        {
            AppendLog($"通常モードでは{name}をしません。");
            _panel!.TrySend(As100201PanelProtocol.Nak($"通常モードでは{name}をしません"));
            return;
        }
        if (refusal is not null)
        {
            AppendLog($"{name}：{refusal}");
            _panel!.TrySend(As100201PanelProtocol.Nak(refusal));
            return;
        }
        _panel!.TrySend(As100201PanelProtocol.Ack(command));
        bool measuring = _measurementStarted;
        // 止めた測定のときも、区間は直前の測定のもの(次の測定を始めるまで消さない)。
        var segments = _measurementSegments.ToList();
        bool segmentsKnown = _measurementSegmentsKnown;
        var learning = _learning;
        string? stoppedPath = measuring ? null : learning.StoppedMeasurementXdt;
        _ = RunPanelSequenceAsync(name, async cancel =>
        {
            string? path;
            if (measuring)
            {
                learning.LastSavedXdtPath = null;
                bool stopped = await StopAndWaitAsync(stopTrigger, name, cancel,
                    purpose: "保存してから" + purpose, giveUp: failure, panelFailure: failure,
                    afterStop: () => StopWaveformOutput(name));
                if (!stopped) return;
                path = learning.LastSavedXdtPath;
            }
            else
            {
                path = stoppedPath;
                if (path is not null) AppendLog($"{name}：止めてある直前の測定（{As100201LearningSession.LedgerFileText(path)}）を読みます。");
                StopWaveformOutput(name);
            }
            string? problem = path is null || !File.Exists(path) ? "xdt を保存できなかったため"
                : !segmentsKnown ? "測っている間に LOGGER の点数を読めず、PC と CR の区間を分けられないため"
                : segments.Count == 0 ? "どの発振器のボタンで測ったか分からないため（PC の「測定開始（確認用）」で始めた測定など）"
                : null;
            if (problem is not null)
            {
                AppendLog($"{name}：{problem}、読めません。");
                _panel?.TrySend(As100201PanelProtocol.Message('E', $"{failure}：{problem}"));
                return;
            }
            try { await use(learning, path!, segments, cancel); }
            catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or KeyNotFoundException or InvalidOperationException)
            {
                AppendLog($"{name}：xdt を読めません（{ex.Message}）。");
                _panel?.TrySend(As100201PanelProtocol.Message('E', $"{failure}：xdt を読めません"));
                return;
            }
            AfterLearningChange();
        });
    }

    // 測ったまま位相を出し直してよいか(発振器と LOGGER がつながっている)。
    private bool CanRestartWhileMeasuring(out string refusal)
    {
        refusal = As100201LearningGate.NotReady;
        return ConnectionsReady && _templateLoaded && !_operationInProgress;
    }

    // パネルのボタンの処理(数秒かかる)。その間は PanelBusy にし、測定停止のほかは押せなくする。
    // PC の画面の「測定停止」で止められる(cancel)。失敗したらログと Tab5 の下の帯に出す。
    private async Task RunPanelSequenceAsync(string name, Func<CancellationToken, Task> body)
    {
        using var cancel = new CancellationTokenSource();
        _panelSequenceCancel = cancel;
        _panelSequenceBusy = true;
        SendPanelState();
        UpdateControls();
        try { await body(cancel.Token); }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested)
        {
            AppendLog($"{name}：途中で止めました。");
        }
        catch (Exception ex)
        {
            AppendLog($"{name} の処理に失敗：{ex.Message}");
            _panel?.TrySend(As100201PanelProtocol.Message('E', $"{name} の処理に失敗しました：{ex.Message}"));
            if (!_closing && !IsDisposed)
                ErrorNotification.Show(this, ex.Message, $"{name} 実行エラー", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
        finally
        {
            _panelSequenceBusy = false;
            if (ReferenceEquals(_panelSequenceCancel, cancel)) _panelSequenceCancel = null;
            if (!_closing && !IsDisposed)
            {
                SendPanelState();
                RefreshReadiness();
                UpdateControls();
                // 位相の出し直し・測り始め・測り直しで LOGGER の画面が変わるので、毎回前に出す(2026-11-27 人の指示)。
                ShowLoggerForPanel(name);
            }
        }
    }

    // 止めて、LOGGER が停止に戻るまで待つ(戻った時点で xdt を保存する)。止まりきらなければ false。
    // 判定(版 13)は止めた直後に WF1973 の出力も止める(afterStop)ので、言葉を替えられるようにした。
    private async Task<bool> StopAndWaitAsync(string trigger, string name, CancellationToken cancel,
        string purpose = "保存してから測り直します", string giveUp = "新しい測定を始めませんでした",
        string panelFailure = "測り始められませんでした", Action? afterStop = null)
    {
        EndFastForward(name);   // 早送りの途中なら、先に 0.02 Hz に戻す(2026-12-03 人の決定)
        _logger.Stop();
        _measurementState.ReadAfter = 0;
        AppendLog($"{name}：WAVE LOGGER へ停止を要求しました（{purpose}）。");
        LearningMeasurementStopped(trigger);
        afterStop?.Invoke();
        var timer = Stopwatch.StartNew();
        while (true)
        {
            RefreshLoggerState();
            if (!_measurementStarted) return true;
            if (timer.Elapsed >= StopWaitLimit)
            {
                string message = $"WAVE LOGGER が {StopWaitLimit.TotalSeconds:F0} 秒たっても止まりきらないため、{giveUp}（{_measurementState.GetDisplayText(describeHardwareStop: false)}）。";
                AppendLog($"{name}：{message}");
                _panel?.TrySend(As100201PanelProtocol.Message('E', panelFailure + "：LOGGER が止まりきりません"));
                return false;
            }
            await Task.Delay(100, cancel);
        }
    }

    // パネルのボタンから測り始める(F8 と同じ決まりで確かめる)。始められなければ理由をログと Tab5 に出す。
    private void StartFromPanel(string name)
    {
        if (_closing || IsDisposed) return;
        RefreshReadiness();
        if (!CanExecuteSwitch(As100201Switch.Parse("F8"), out string refusal))
        {
            AppendLog($"{name}：測定を始めません：{refusal}");
            _panel?.TrySend(As100201PanelProtocol.Message('E', "測り始められませんでした：" + refusal));
            return;
        }
        RefreshTemplateState();
        if (!_templateLoaded) return;
        RefreshLoggerState();
        if (!_measurementState.ReadyToStart)
        {
            string state = _measurementState.GetDisplayText(describeHardwareStop: false);
            AppendLog($"{name}：WAVE LOGGER は{state}のため、測定を始めません。");
            _panel?.TrySend(As100201PanelProtocol.Message('E', $"測り始められませんでした：LOGGER が{state}です"));
            return;
        }
        StartMeasurement();
    }
}
