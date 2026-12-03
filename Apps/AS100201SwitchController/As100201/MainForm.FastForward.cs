using System.Diagnostics;
using System.Globalization;

namespace PSCAutomation.Apps.AS100201SwitchController;

// 早送り(2026-12-03 人の承認。SPEC.md「追加: 早送り」、根拠は specs/AS100201SwitchController/分析/位相の跳びと早送り_データ確認.md)。
// 測っている間に PC / CR(位相 1・2・3)を押したら、位相を跳ばさずに、周波数を一時的に早送りの速さ(画面の欄、初期 0.5 Hz)にして
// 目当ての位相まで進め、着いたら 0.02 Hz に戻す。跳ばすと約 80 ms 別の電流を通って弁が一瞬開閉し、XY 画面に余計な線が出るうえ、
// 跳ばした直後の 1 回目の立ち上がりがずれるため。早送りはいつも前向きで、山・谷を必ず通る。
//   - 測っていないとき・速さが 0・位相が分からない(起動直後、出力 OFF・DC のあと)ときは、今までどおり跳ばす
//   - 早送りは「処理中」にしない。途中でまた PC / CR を押したら、最後に押した位置へ向かい直す(人の決定)
//   - 途中で測定を止めるボタン・出力を止める・確認・雛形の削除・閉じるときは、0.02 Hz に戻してから進む(EndFastForward。人の決定)
//   - 0.02 Hz に戻せなければ、測定を止めて保存し、出力 OFF も試し、PC の画面・ログ・Tab5 で知らせる(人の決定)
//   - 判定・最大流量の確認は、押した点から着いた点までを読まない(As100201JudgeSegment.Skip)
//   - 学習モードの台帳: 「押した」行は着いてから(途中で終わったら終わった時に)書く。時刻・点数は押した時のもの、備考に早送りの様子
internal sealed partial class MainForm : Form
{
    private readonly As100201PhaseTracker _phaseTracker = new();
    private FastForwardRun? _fastForward;

    private sealed class FastForwardRun
    {
        public required As100201Switch Press { get; init; }
        public required int Phase { get; init; }
        public required double Hz { get; init; }
        public required DateTime PressedAt { get; init; }
        public required long StartedTimestamp { get; init; }
        public double? Seconds { get; set; }
        public long? Point { get; set; }
        public string? CountProblem { get; set; }
        public CancellationTokenSource Cancel { get; } = new();
        public double ElapsedSeconds => Stopwatch.GetElapsedTime(StartedTimestamp).TotalSeconds;
    }

    private static string HzText(double hz) => hz.ToString("0.###", CultureInfo.InvariantCulture);

    // 測っている間に押した PC / CR を早送りにできるか(できなければ今までどおり跳ばす)。
    private bool CanFastForward(As100201Switch press) =>
        _measurementStarted && press.Kind != As100201PressKind.Dc && _switchSettings.FastForwardHz > 0 &&
        _phaseTracker.IsKnown && _wf1973 is not null && !_wf1973OffsetMayBeSet;

    // 早送りを始める(早送り中なら、速いまま新しい位置へ向かい直す)。
    private void StartFastForward(As100201Switch press, string name)
    {
        var wf = _wf1973!;
        int phase = _switchSettings.GetPhase(press);
        long now = Stopwatch.GetTimestamp();
        double hz;
        if (_fastForward is { } previous)
        {
            // 押し直し(人の決定「新しい位置へ早送りし直す」)。周波数は速いまま。前の押下は途中で次を押したと書く。
            _fastForward = null;
            previous.Cancel.Cancel();
            hz = previous.Hz;
            WriteFastForwardPress(previous, $"早送り {HzText(previous.Hz)}Hz の途中で次を押した（{previous.ElapsedSeconds:0.0} 秒）");
        }
        else
        {
            hz = _switchSettings.FastForwardHz;
            try { wf.SetFrequency(hz); }
            catch (Exception ex)
            {
                // 周波数は変わっていないはずだが、確かでないので位相は分からないことにする(次は跳ばす)。
                _phaseTracker.Forget();
                AppendLog($"{name}：早送りを始められません（{ex.Message}）。今の位置のまま測り続けます。");
                _panel?.TrySend(As100201PanelProtocol.Message('E', "早送りを始められませんでした：" + ex.Message));
                return;
            }
            _phaseTracker.FrequencyChanged(hz, now);
        }

        var run = new FastForwardRun { Press = press, Phase = phase, Hz = hz, PressedAt = DateTime.Now, StartedTimestamp = now };
        if (_logger.IsInitialized)
        {
            run.Seconds = _capture?.SecondsSinceBegin(now);
            try { run.Point = _logger.GetDataCount(); }
            catch (Exception ex) { run.CountProblem = ex.Message; }
        }
        // 押した点から着く点までは、判定・最大流量の確認で読まない。
        if (run.Point is long point) _measurementSegments.Add(new As100201JudgeSegment(press.Button == "PC_go", false, point, Skip: true));
        else _measurementSegmentsKnown = false;
        _lastWaveform = (press, phase);
        _lastOutputPress = press;   // 版 24: 再調整の画面の「測り直す」用
        RememberMeasurementWaveform();
        _fastForward = run;
        TimeSpan wait = _phaseTracker.TimeToReach(phase, hz, now);
        AppendLog($"WF1973 早送り：{name}（位相 {phase}°）へ {HzText(hz)}Hz で {wait.TotalSeconds:0.0} 秒");
        _ = RunFastForwardAsync(run, wait, name);
    }

    private async Task RunFastForwardAsync(FastForwardRun run, TimeSpan wait, string name)
    {
        // CancellationTokenSource は時間で止める形にしていないので、捨てずに置いてよい(押し直し・止めるでは Cancel だけ)。
        try { await Task.Delay(wait, run.Cancel.Token); }
        catch (OperationCanceledException) { return; }   // 押し直し・止めるボタン(後始末はそちらでする)
        if (!ReferenceEquals(_fastForward, run) || _closing || IsDisposed) return;
        LandFastForward(run, name);
    }

    // 目当ての位相に着いた。0.02 Hz に戻し、着いた点から区間を始める。
    private void LandFastForward(FastForwardRun run, string name)
    {
        _fastForward = null;
        double seconds = run.ElapsedSeconds;
        if (!TryReturnToNormalFrequency(out Exception? error))
        {
            WriteFastForwardPress(run, $"早送り {HzText(run.Hz)}Hz・{seconds:0.0} 秒・0.02Hz に戻せず");
            FastForwardReturnFailed(name, error!);
            return;
        }
        long? landed = null;
        string? problem = null;
        if (_measurementStarted && _logger.IsInitialized)
        {
            try { landed = _logger.GetDataCount(); }
            catch (Exception ex) { problem = ex.Message; }
            if (landed is long start) _measurementSegments.Add(new As100201JudgeSegment(run.Press.Button == "PC_go", false, start));
            else _measurementSegmentsKnown = false;
        }
        string where = landed is long l ? $"着いた点 {l}（xdt の {l + 1} 点目から）" : problem is null ? "測定は止まっていた" : "着いた点を読めず：" + problem;
        WriteFastForwardPress(run, $"早送り {HzText(run.Hz)}Hz・{seconds:0.0} 秒・{where}");
        AppendLog($"WF1973 早送り：{name}（位相 {run.Phase}°）に着きました（{seconds:0.0} 秒、0.02Hz に戻しました）。");
        SendPanelState();
        UpdateControls();
    }

    // 早送りの途中で、測定を止める・出力を止める・出し直す・確認・雛形の削除・閉じるとき。先に 0.02 Hz に戻す(人の決定)。
    // 戻せなければ位相を分からないことにして、出力 OFF を試す(呼び出し元が測定を止めるので、ここでは止めない)。
    private void EndFastForward(string reason)
    {
        if (_fastForward is not { } run) return;
        _fastForward = null;
        run.Cancel.Cancel();
        double seconds = run.ElapsedSeconds;
        if (TryReturnToNormalFrequency(out Exception? error))
        {
            WriteFastForwardPress(run, $"早送り {HzText(run.Hz)}Hz の途中で止めた（{reason}・{seconds:0.0} 秒）");
            AppendLog($"WF1973 早送り：{reason}のため途中で 0.02Hz に戻しました。");
            return;
        }
        WriteFastForwardPress(run, $"早送り {HzText(run.Hz)}Hz の途中で止めた（{reason}・{seconds:0.0} 秒）・0.02Hz に戻せず");
        AppendLog($"発振器を 0.02 Hz に戻せませんでした（{error!.Message}）。出力 OFF を試します。");
        _panel?.TrySend(As100201PanelProtocol.Message('E', "発振器を 0.02 Hz に戻せませんでした"));
        try { _wf1973?.StopOutput(); }
        catch (Exception ex) { AppendLog("発振器の出力も止められませんでした：" + ex.Message); }
        _lastWaveform = null;
    }

    private bool TryReturnToNormalFrequency(out Exception? error)
    {
        error = null;
        try
        {
            if (_wf1973 is null) throw new InvalidOperationException("発振器（WF1973）との接続が切れています。");
            _wf1973.SetFrequency(As100201WaveformSettings.FrequencyHz);
            _phaseTracker.FrequencyChanged(As100201WaveformSettings.FrequencyHz, Stopwatch.GetTimestamp());
            return true;
        }
        catch (Exception ex)
        {
            _phaseTracker.Forget();
            error = ex;
            return false;
        }
    }

    // 着いたのに 0.02 Hz に戻せなかった。速いままの波形を測り続けないよう、測定を止めて保存し、出力 OFF も試して知らせる(人の決定)。
    private void FastForwardReturnFailed(string name, Exception error)
    {
        string message = $"発振器を 0.02 Hz に戻せませんでした（{error.Message}）。測定を止めて保存し、発振器の出力を止めます。";
        AppendLog($"{name}：{message}");
        _panel?.TrySend(As100201PanelProtocol.Message('E', "発振器を 0.02 Hz に戻せませんでした。測定を止めました"));
        if (_measurementStarted) StopMeasurement(As100201LearningSession.StopByFastForwardFailed, "早送りの戻し失敗");
        StopWaveformOutput("早送りを 0.02 Hz に戻せなかったため");
        if (!_closing && !IsDisposed)
            ErrorNotification.Show(this, message, "早送りの戻し失敗", MessageBoxButtons.OK, MessageBoxIcon.Error);
    }

    // 学習モード: 早送りした押下の「押した」行。時刻・F8 からの秒・点数は押した時のもの。
    private void WriteFastForwardPress(FastForwardRun run, string note)
    {
        if (_learning is null) return;
        try
        {
            var (side, _, phase) = DescribeWaveform(run.Press, run.Phase);
            _learning.WaveformRestarted(side, phase, run.Seconds, run.Point, run.CountProblem, note, run.PressedAt);
        }
        catch (Exception ex)
        {
            AppendLog("押した行を記録できません：" + ex.Message);
        }
        AfterLearningChange();
    }
}
