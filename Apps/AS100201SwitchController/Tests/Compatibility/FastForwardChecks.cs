// 早送り(2026-12-03 承認。SPEC.md「追加: 早送り」)の確認。機器なし。
using PSCAutomation.Apps.AS100201SwitchController;
using PSCAutomation.Wrappers.Instruments;
using System.Diagnostics;
using System.Reflection;
using System.Text.Json;

internal static class FastForwardChecks
{
    private static void Check(bool ok, string message) => Program.Check(ok, message);

    // 画面(MainForm)を作るので、await の後に呼ぶ(LearningChecks.Run の後)。
    public static void Run()
    {
        TrackerChecks();
        SettingsChecks();
        SegmentChecks();
        LedgerChecks();
        FormChecks();
        Program.Pass("fast forward (2026-12-03): phase tracking from restart/frequency changes, forward-only wait, settings 0 or 0.05-1 Hz (default 0.5), " +
            "judge/max flow skip the fast-forward range, pressed row note and time, form: 0.5 Hz (default) only while measuring and phase known, re-press keeps speed, end returns 0.02 Hz, return failure -> phase unknown + output OFF");
    }

    private static long Ticks(double seconds) => (long)(seconds * Stopwatch.Frequency);

    private static void TrackerChecks()
    {
        var t = new As100201PhaseTracker();
        Check(!t.IsKnown, "tracker known before restart");
        long t0 = 1_000_000;
        t.Restarted(350, 0.02, t0);
        Check(t.IsKnown && Math.Abs(t.PhaseAt(t0 + Ticks(10)) - 62) < 1e-6, "0.02 Hz: 10 s = 72°: " + t.PhaseAt(t0 + Ticks(10)));
        // 周波数を変えても位相を引き継ぐ(波形がつながる)。
        t.FrequencyChanged(0.2, t0 + Ticks(10));
        Check(Math.Abs(t.PhaseAt(t0 + Ticks(11)) - 134) < 1e-6, "0.2 Hz: 1 s = 72° from 62°: " + t.PhaseAt(t0 + Ticks(11)));
        // 前向きだけ: 62° → 350° は 288°(0.2 Hz で 4 秒)。すぐ後ろ(61°)へは 359°。
        Check(Math.Abs(t.TimeToReach(350, 0.2, t0 + Ticks(10)).TotalSeconds - 4) < 1e-6, "time to reach 350 at 0.2 Hz");
        Check(Math.Abs(As100201PhaseTracker.ForwardDegrees(62, 61) - 359) < 1e-9 && As100201PhaseTracker.ForwardDegrees(62, 62) == 0, "forward degrees");
        Check(As100201PhaseTracker.Normalize(-10) == 350 && As100201PhaseTracker.Normalize(720) == 0, "normalize");
        t.Forget();
        Check(!t.IsKnown, "forget");
        t.FrequencyChanged(0.02, t0);
        Check(!t.IsKnown, "frequency change made an unknown phase known");
        try { t.PhaseAt(t0); throw new Exception("phase of unknown tracker"); } catch (InvalidOperationException) { }
    }

    private static void SettingsChecks()
    {
        var d = As100201SwitchSettings.Defaults;
        Check(d.FastForwardHz == 0.5 && As100201WaveformSettings.FastForwardHz == 0.5, "fast forward default (0.5 Hz, 2026-12-03 人の決定)");
        Check(As100201SwitchSettings.IsValidFastForward(0) && As100201SwitchSettings.IsValidFastForward(0.05) && As100201SwitchSettings.IsValidFastForward(1) &&
            !As100201SwitchSettings.IsValidFastForward(0.03) && !As100201SwitchSettings.IsValidFastForward(1.5) && !As100201SwitchSettings.IsValidFastForward(-0.1), "fast forward range");
        var problems = new List<string>();
        Check((d with { FastForwardHz = 0.03 }).Normalize(problems).FastForwardHz == 0.5 && problems.Count == 1 && problems[0].StartsWith("FastForwardHz"), "out-of-range fast forward");
        problems.Clear();
        Check((d with { FastForwardHz = 0 }).Normalize(problems).FastForwardHz == 0 && problems.Count == 0, "0 Hz (jump) kept");
        // 今までの設定ファイル(項目なし)は初期値 0.5 Hz、値があれば読む。
        string root = Path.Combine(Path.GetTempPath(), "AS100201FastForward_" + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(root);
            var store = new As100201SwitchSettingsStore(root, Path.Combine(root, "local"));
            File.WriteAllText(store.PrimaryPath, "{\"PcSinglePhaseDegrees\": 350}");
            Check(store.Load(out _).FastForwardHz == 0.5, "old settings file not default 0.5 Hz");
            store.Save(d with { FastForwardHz = 0.2 });
            Check(store.Load(out string? message).FastForwardHz == 0.2 && message is null, "saved fast forward not loaded");
            Check(JsonDocument.Parse(File.ReadAllText(store.PrimaryPath)).RootElement.GetProperty("FastForwardHz").GetDouble() == 0.2, "fast forward not in file");
        }
        finally { try { Directory.Delete(root, true); } catch (IOException) { } }
    }

    // 判定・最大流量の確認は、早送りの途中(S)を読まない。読むと、早送り中に +30 mA を通ったときのおかしな流量が入る。
    private static void SegmentChecks()
    {
        var current = new List<double>();
        var flow = new List<double>();
        void Ramp(double from, double to, Func<double, double> q)
        {
            int n = (int)Math.Round(Math.Abs(to - from) / 0.024);
            for (int i = 0; i <= n; i++) { double x = from + (to - from) * i / n; current.Add(x); flow.Add(q(x)); }
        }
        static double PcFlow(double x) => x > 4 ? (x - 4) * 0.15 : 0.05;
        Ramp(-5, 30.6, PcFlow); Ramp(30.6, 25, PcFlow);
        long skipStart = current.Count;
        Ramp(25, 30.6, _ => 9.9); Ramp(30.6, 20, _ => 9.9);   // 早送りの途中(おかしな流量)
        long landed = current.Count;
        Ramp(20, 30.6, PcFlow); Ramp(30.6, 25, PcFlow);
        var judge = new As100201JudgeSettings();
        var maxFlow = new As100201MaxFlowSettings();
        var withSkip = As100201Judgement.ParseSegments($"P0,S{skipStart},P{landed}");
        Check(withSkip.Count == 3 && withSkip[1].Skip && !withSkip[0].Skip && !withSkip[2].Skip && withSkip[1].Start == skipStart, "parse S segment");
        var skipped = As100201Judgement.CheckMaxFlow(current, flow, 0.01, withSkip, judge, maxFlow);
        var notSkipped = As100201Judgement.CheckMaxFlow(current, flow, 0.01, As100201Judgement.ParseSegments($"P0,P{skipStart},P{landed}"), judge, maxFlow);
        Check(skipped.Pc.Text == "3.90 / 3.90 / 3.90 / 3.90 L/min（平均 3.90）", "skip range was read: " + skipped.Pc.Text);
        Check(notSkipped.Pc.Text.Contains("9.90"), "test data does not cross 30 mA in the fast-forward range: " + notSkipped.Pc.Text);
    }

    private static void LedgerChecks()
    {
        var ledger = new FakeLedgerForFastForward();
        DateTime now = new(2026, 12, 3, 10, 0, 0);
        var s = new As100201LearningSession(ledger, _ => 0, () => now = now.AddSeconds(1), _ => true, _ => { }) { SaveDirectory = @"C:\fake" };
        Check(s.SelectSerial("SN001", null), "serial not selected");
        var pressedAt = new DateTime(2026, 12, 3, 9, 59, 58, 123);
        s.WaveformRestarted("CR", "140", 12.5, 1250, null, "早送り 0.2Hz・3.1 秒・着いた点 1560（xdt の 1561 点目から）", pressedAt);
        var row = ledger.Rows[^1];
        Check(row.Kind == As100201LedgerEventKind.Pressed && row.Time == pressedAt &&
            row.Note == "09:59:58.123、F8 から 12.500 秒、点数 1250（xdt の 1251 点目から後）、早送り 0.2Hz・3.1 秒・着いた点 1560（xdt の 1561 点目から）",
            "fast forward pressed row: " + row.Note);
        s.WaveformRestarted("PC", "350", 20, 2000, extraNote: "跳ばした");
        Check(ledger.Rows[^1].Note.EndsWith("、跳ばした", StringComparison.Ordinal), "jump note: " + ledger.Rows[^1].Note);
    }

    private static T Get<T>(object target, string name)
    {
        var field = target.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic);
        object? value = field is not null ? field.GetValue(target)
            : target.GetType().GetProperty(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(target);
        return (T)value!;
    }
    private static void Set(object target, string name, object? value)
    {
        var field = target.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic);
        if (field is not null) field.SetValue(target, value);
        else target.GetType().GetProperty(name, BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(target, value);
    }
    private static object? Call(object target, string name, params object?[] args) =>
        target.GetType().GetMethod(name, BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(target, args);

    // 画面の早送り(模擬の発振器。LOGGER は初期化しない = 点数は読まない)。着く待ちは画面の SynchronizationContext に戻るので、
    // ここでは待たずに「着いた」「途中で止めた」を直接呼ぶ。
    private static void FormChecks()
    {
        using var form = new MainForm(As100201StartupMode.Normal, virtualPanel: true);
        var fake = new FakeInstrument();
        using var wf = new Wf1973ContinuousSession(fake);
        Set(form, "_wf1973", wf);
        Set(form, "_switchSettings", As100201SwitchSettings.Defaults);
        var tracker = Get<As100201PhaseTracker>(form, "_phaseTracker");
        var pc = As100201Switch.Parse("PC_go");
        var cr = As100201Switch.Parse("CR_go");

        // 測っていない・位相が分からない・速さ 0・DC では早送りしない(跳ばす)。
        Check(!(bool)Call(form, "CanFastForward", pc)!, "fast forward while not measuring");
        Set(form, "_measurementStarted", true);
        Check(!(bool)Call(form, "CanFastForward", pc)!, "fast forward with unknown phase");
        tracker.Restarted(170, 0.02, Stopwatch.GetTimestamp());
        Check((bool)Call(form, "CanFastForward", pc)!, "no fast forward while measuring with known phase");
        Check(!(bool)Call(form, "CanFastForward", new As100201Switch("PHASE:DCP", "PC_go", As100201PressKind.Dc))!, "fast forward for DC");
        Set(form, "_switchSettings", As100201SwitchSettings.Defaults with { FastForwardHz = 0 });
        Check(!(bool)Call(form, "CanFastForward", pc)!, "fast forward with 0 Hz");
        Set(form, "_switchSettings", As100201SwitchSettings.Defaults);

        // 早送りを始める: 周波数の 1 行だけ(位相・振幅・出力は送らない)。測っている位相は押したボタンにする。
        Call(form, "StartFastForward", pc, "PC 位相1");
        Check(fake.Commands.SequenceEqual(new[] { ":SOURce:FREQuency:FIXed 0.5" }), "start commands: " + string.Join(" | ", fake.Commands));
        Check(Get<object?>(form, "_fastForward") is not null && tracker.FrequencyHz == 0.5, "fast forward not running");
        Check(Get<(As100201Switch, int)?>(form, "_lastWaveform") is (As100201Switch p1, 350) && p1.Line == pc.Line, "last waveform not the pressed button");
        // 押し直し: 速いまま新しい位置へ(周波数は送り直さない)。
        Call(form, "StartFastForward", cr, "CR 位相1");
        Check(fake.Commands.Count == 1 && Get<(As100201Switch, int)?>(form, "_lastWaveform") is (_, 140), "re-press sent commands or kept old target");
        // 途中で止める: 0.02 Hz に戻し、位相は分かったまま。
        Call(form, "EndFastForward", "テスト");
        Check(fake.Commands[^1] == ":SOURce:FREQuency:FIXed 0.02" && Get<object?>(form, "_fastForward") is null && tracker.IsKnown && tracker.FrequencyHz == 0.02,
            "end did not return to 0.02 Hz: " + string.Join(" | ", fake.Commands));
        Call(form, "EndFastForward", "二度目");
        Check(fake.Commands.Count == 2, "end without fast forward sent commands");

        // 着いた: 0.02 Hz に戻す。
        Call(form, "StartFastForward", pc, "PC 位相1");
        object run = Get<object>(form, "_fastForward");
        Call(form, "LandFastForward", run, "PC 位相1");
        Check(fake.Commands.Count == 4 && fake.Commands[^2] == ":SOURce:FREQuency:FIXed 0.5" && fake.Commands[^1] == ":SOURce:FREQuency:FIXed 0.02" &&
            Get<object?>(form, "_fastForward") is null && tracker.FrequencyHz == 0.02, "land: " + string.Join(" | ", fake.Commands));

        // 途中で止めるときに 0.02 Hz に戻せない: 位相を分からないことにして、出力 OFF を試す(次は跳ばす)。
        Call(form, "StartFastForward", pc, "PC 位相1");
        fake.FailAt = fake.Commands.Count + 1;
        Call(form, "EndFastForward", "テスト");
        Check(!tracker.IsKnown && fake.Commands[^1] == ":OUTPut:STATe OFF" && Get<(As100201Switch, int)?>(form, "_lastWaveform") is null,
            "return failure: " + string.Join(" | ", fake.Commands));
        Check(!(bool)Call(form, "CanFastForward", pc)!, "fast forward after return failure");
        // 版 24: 出力を止めても(再調整・一時停止)、最後に出したボタンは覚えておく(再調整の画面の「測り直す」で同じ位相を出す)。
        Check(Get<As100201Switch?>(form, "_lastOutputPress") is As100201Switch kept && kept.Line == pc.Line, "last output press lost after output off");
        Call(form, "StopWaveformOutput", "テスト");
        Check(Get<(As100201Switch, int)?>(form, "_lastWaveform") is null && Get<As100201Switch?>(form, "_lastOutputPress") is As100201Switch kept2 && kept2.Line == pc.Line,
            "last output press lost after StopWaveformOutput");
        Set(form, "_measurementStarted", false);
    }
}

internal sealed class FakeLedgerForFastForward : IAs100201LearningLedger
{
    public List<As100201LedgerRow> Rows { get; } = [];
    public string Location => @"C:ake調整記録.csv";
    public void Append(As100201LedgerRow row) => Rows.Add(row);
    public void EnsureWritable() { }
    public IReadOnlyList<As100201LedgerRow> ReadRows() => Rows.ToList();
}
