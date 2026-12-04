// 元: AS100201SwitchController Tests/Compatibility/Program.cs(5eb5b63)。
// 移植で直したのは using・模擬の IInstrumentSession の追加メンバー・IsIncident の呼び方(wrapper で public になった)だけ。
using PSCAutomation.Apps.AS100201SwitchController;
using PSCAutomation.Wrappers.Arduino;
using PSCAutomation.Wrappers.Instruments;
using PSCAutomation.Wrappers.WaveLogger.Automation;
using System.Globalization;
using System.Reflection;

internal static class Program
{
    private static int _passed;
    internal static void Check(bool ok, string message)
    {
        if (!ok) throw new Exception(message);
    }

    internal static void Pass(string message) { ++_passed; Console.WriteLine("PASS " + message); }

    [STAThread]
    private static int Main(string[] args)
    {
        // 実機確認用: 学習モードが残した取り込みの CSV と、同じ名前の xdt から計算し直した値を突き合わせる(2026-11-11)。
        //   AS100201.RegressionTests.exe --compare-features <xdt> [<csv>]   (csv を省くと xdt と同じ名前の .csv)
        if (args.Length is 2 or 3 && args[0] == "--compare-features")
        {
            string xdt = args[1];
            string csv = args.Length == 3 ? args[2] : As100201LearningSession.FeaturesPath(xdt);
            var problems = As100201FeatureComparison.Compare(xdt, csv);
            foreach (var p in problems.Take(20)) Console.WriteLine("NG " + p);
            Console.WriteLine(problems.Count == 0 ? $"OK 取り込みの CSV と xdt から計算した値が一致: {csv}" : $"NG {problems.Count} 件: {csv}");
            return problems.Count == 0 ? 0 : 1;
        }

        // 判定ボタン(版 13)の計算を、保存済みの xdt で確かめる(2026-12-01)。
        //   AS100201.RegressionTests.exe --judge <xdt> <区間 例 P0,C742>
        if (args.Length == 3 && args[0] == "--judge")
        {
            var result = As100201Judgement.JudgeXdt(args[1], As100201Judgement.ParseSegments(args[2]), new As100201JudgeSettings());
            Console.OutputEncoding = System.Text.Encoding.UTF8;
            Console.WriteLine(result.LedgerNote());
            Console.WriteLine(result.PanelLine());
            return 0;
        }

        // 最大流量の確認(版 14)の計算を、保存済みの xdt で確かめる(2026-12-01)。区間の書き方は --judge と同じ。
        //   AS100201.RegressionTests.exe --maxflow <xdt> <区間 例 P0,C742>
        if (args.Length == 3 && args[0] == "--maxflow")
        {
            var result = As100201Judgement.CheckMaxFlowXdt(args[1], As100201Judgement.ParseSegments(args[2]),
                new As100201JudgeSettings(), new As100201MaxFlowSettings());
            Console.OutputEncoding = System.Text.Encoding.UTF8;
            Console.WriteLine(result.LedgerNote());
            Console.WriteLine(result.PanelLine());
            return 0;
        }

        // 次の操作の指示(版 25)を、保存済みの台帳と xdt で出してみる(2026-12-04)。学習データのフォルダーには何も書かない。
        //   AS100201.RegressionTests.exe --advice <学習データのフォルダー>
        if (args.Length == 2 && args[0] == "--advice")
        {
            Console.OutputEncoding = System.Text.Encoding.UTF8;
            string folder = args[1];
            var rows = new As100201CsvLedger(Path.Combine(folder, "調整記録.csv")).ReadRows();
            var corrections = new As100201CorrectionFile(Path.Combine(folder, As100201CorrectionFile.FileName)).ReadRows();
            var settings = As100201AdviceSettings.Defaults;
            int readCount = 0, failed = 0;
            var decisions = new List<(As100201LedgerRow Row, As100201AdviceDecision Decision)>();
            As100201AdviceHistory.MeasurementValues? Read(string file, IReadOnlyList<As100201JudgeSegment> segments)
            {
                try
                {
                    var (pc, cr) = As100201Judgement.ReadAdviceXdt(Path.Combine(folder, file), segments, new As100201JudgeSettings());
                    readCount++;
                    return new(pc, cr);
                }
                catch (Exception ex)
                {
                    failed++;
                    Console.WriteLine($"読めない：{file}（{ex.Message}）");
                    return null;
                }
            }
            var examples = As100201AdviceHistory.Build(rows, corrections, Read, settings,
                (serial, decision, label) => Console.WriteLine($"{serial}\t{(int)decision.Scene}\t{label}\t{decision.Values}\t{decision.Text}"));
            Console.WriteLine($"測定 {readCount} 本を読んだ（読めない {failed} 本）、数えた調整操作 {examples.Total} 件");
            foreach (var scene in Enum.GetValues<As100201AdviceScene>())
            {
                if (examples.Count(scene) == 0) continue;
                Console.WriteLine($"場面 {(int)scene} {scene}: {examples.Describe(scene, settings.FewExamples)}");
                string prediction = examples.PredictionText(scene);
                if (prediction.Length > 0) Console.WriteLine("    " + prediction);
            }
            Console.WriteLine(examples.DemagTrendText());
            return 0;
        }

        GeneratorChecks().GetAwaiter().GetResult();
        LoggerChecks();
        ProtocolAndLogChecks();
        DoublePressChecks().GetAwaiter().GetResult();
        // 測定中の取り込みと加工(2026-11-11 承認の追加仕様)。LiveCaptureChecks.cs の 4 グループ。
        LiveCaptureChecks.Run();
        // 学習モード(2026-11-09 承認の追加仕様)。LearningChecks.cs の 9 グループ(2026-11-13 に USB と Wi-Fi・電池の 1 グループを追加)。
        LearningChecks.Run().GetAwaiter().GetResult();
        // 早送り(2026-12-03 承認)。画面を作るので、await の後に置く。
        FastForwardChecks.Run();
        // 記録の訂正(2026-12-03 承認)。CorrectionChecks.cs の 2 グループ。訂正の窓を作るので、await の後に置く。
        CorrectionChecks.Run();
        // 次の操作の指示(2026-12-04 承認。版 25)。AdviceChecks.cs の 4 グループ。
        AdviceChecks.Run();
        Console.WriteLine($"All {_passed} compatibility groups passed. No device or LOGGER application was opened.");
        return 0;
    }

    private static async Task GeneratorChecks()
    {
        CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("fr-FR");
        var fake = new FakeInstrument();
        // 移植時に、接続時に波形の形(三角波)も送るようにした(元は OFF・オフセット 0・バースト OFF の 3 つだけ)。
        Wf1973ContinuousSession.InitializeContinuousOutput(fake, As100201WaveformSettings.Waveform);
        Check(fake.Commands.SequenceEqual(new[] { ":OUTPut:STATe OFF", ":SOURce:FUNCtion:SHAPe RAMP", ":SOURce:FUNCtion:RAMP:SYMMetry 50PCT",
            ":SOURce:VOLTage:OFFSet 0", ":SOURce:BURSt:STATe OFF", "*OPC?" }), "connection initialization changed");
        Pass("continuous initialization: OFF, triangle (RAMP 50%), zero offset, burst OFF, *OPC?");
        fake.Commands.Clear();
        using var wf = new Wf1973ContinuousSession(fake);
        Check(await wf.StartWithPhaseAsync(As100201WaveformSettings.Continuous, As100201WaveformSettings.PcPhaseDegrees, () => false), "PC restart failed");
        Check(await wf.StartWithPhaseAsync(As100201WaveformSettings.Continuous, As100201WaveformSettings.CrPhaseDegrees, () => false), "CR restart failed");
        Check(fake.Commands.SequenceEqual(new[] {
            ":SOURce:VOLTage 10.2;PHASe 350;FREQuency:FIXed 0.02",
            ":SOURce:VOLTage:OFFSet 0", ":SOURce:PHASe:INITiate", ":OUTPut:STATe ON",
            ":SOURce:VOLTage 10.2;PHASe 140;FREQuency:FIXed 0.02",
            ":SOURce:VOLTage:OFFSet 0", ":SOURce:PHASe:INITiate" }), "waveform sequence or output toggling changed");
        // 版 12(2026-12-01): DC のボタンは振幅 0V・オフセット ±5V を同じ手順で送り、次の位相のボタンで三角波に戻る。
        // 2026-12-01 実機の不具合の直し: オフセット ±5V のまま振幅 10.2Vpp を送ると上限を超えて受け付けられない(振幅 0V のまま残った)。
        // DC のあと三角波に戻すときは、先に振幅 0V・オフセット 0V を送る(StepsTo)。DC 同士・ふだんの三角波は 1 回。
        Check(As100201WaveformSettings.StepsTo(As100201WaveformSettings.Continuous, true).SequenceEqual(new[] { As100201WaveformSettings.Zero, As100201WaveformSettings.Continuous }) &&
            As100201WaveformSettings.StepsTo(As100201WaveformSettings.Continuous, false).SequenceEqual(new[] { As100201WaveformSettings.Continuous }) &&
            As100201WaveformSettings.StepsTo(As100201WaveformSettings.Dc(false), true).SequenceEqual(new[] { As100201WaveformSettings.Dc(false) }) &&
            As100201WaveformSettings.Zero is { AmplitudeVpp: 0, OffsetVolts: 0 }, "steps back from DC");
        fake.Commands.Clear();
        Check(await wf.StartWithPhaseAsync(As100201WaveformSettings.Dc(true), 0, () => false) &&
            await wf.StartWithPhaseAsync(As100201WaveformSettings.Dc(false), 0, () => false), "DC restart failed");
        foreach (var step in As100201WaveformSettings.StepsTo(As100201WaveformSettings.Continuous, offsetMayBeSet: true))
            Check(await wf.StartWithPhaseAsync(step, step == As100201WaveformSettings.Continuous ? As100201WaveformSettings.PcPhaseDegrees : 0, () => false), "back to triangle failed");
        Check(fake.Commands.SequenceEqual(new[] {
            ":SOURce:VOLTage 0;PHASe 0;FREQuency:FIXed 0.02", ":SOURce:VOLTage:OFFSet 5", ":SOURce:PHASe:INITiate",
            ":SOURce:VOLTage 0;PHASe 0;FREQuency:FIXed 0.02", ":SOURce:VOLTage:OFFSet -5", ":SOURce:PHASe:INITiate",
            ":SOURce:VOLTage 0;PHASe 0;FREQuency:FIXed 0.02", ":SOURce:VOLTage:OFFSet 0", ":SOURce:PHASe:INITiate",
            ":SOURce:VOLTage 10.2;PHASe 350;FREQuency:FIXed 0.02", ":SOURce:VOLTage:OFFSet 0", ":SOURce:PHASe:INITiate" }),
            "DC command sequence: " + string.Join(" | ", fake.Commands));
        // 2026-12-01 午後: バルブを動かすで出力 OFF(StopOutput)。設定は送らず OFF だけ。次の押下で ON に戻る。
        fake.Commands.Clear();
        wf.StopOutput();
        Check(fake.Commands.SequenceEqual(new[] { ":OUTPut:STATe OFF" }), "stop output: " + string.Join(" | ", fake.Commands));
        Check(await wf.StartWithPhaseAsync(As100201WaveformSettings.Continuous, As100201WaveformSettings.CrPhaseDegrees, () => false) &&
            fake.Commands[^1] == ":OUTPut:STATe ON" && fake.Commands.Count(c => c == ":OUTPut:STATe ON") == 1, "output ON after stop: " + string.Join(" | ", fake.Commands));
        Check(await wf.StartWithPhaseAsync(As100201WaveformSettings.Continuous, As100201WaveformSettings.PcPhaseDegrees, () => false) &&
            fake.Commands.Count(c => c == ":OUTPut:STATe ON") == 1, "output ON sent twice after stop");
        Pass("PC/CR command order (default phases 350° / 140°), invariant numbers, repeated restart without OFF/ON; DC +-5 V as 0 Vpp + offset, back to triangle (v12); StopOutput sends OFF only and the next press turns it ON once");

        for (int boundary = 1; boundary <= 3; boundary++)
        {
            var interrupted = new FakeInstrument();
            using var session = new Wf1973ContinuousSession(interrupted);
            int checks = 0;
            Check(!await session.StartWithPhaseAsync(As100201WaveformSettings.Continuous, 15, () => ++checks == boundary), "superseded restart completed");
            Check(interrupted.Commands.Count == boundary && !interrupted.Commands.Contains(":OUTPut:STATe ON"), "commands sent after cancellation");
            Check(await session.StartWithPhaseAsync(As100201WaveformSettings.Continuous, 165, () => false), "latest request failed");
            Check(interrupted.Commands[^1] == ":OUTPut:STATe ON" && interrupted.Commands[^4].Contains("PHASe 165;"), "latest phase or first output ON lost");
        }
        Pass("supersession at all three yield boundaries followed by latest phase");

        var failed = new FakeInstrument { FailAt = 2 };
        using var failureSession = new Wf1973ContinuousSession(failed);
        try { await failureSession.StartWithPhaseAsync(As100201WaveformSettings.Continuous, 15, () => false); throw new Exception("write error hidden"); }
        catch (IOException) { }
        Check(failed.Commands.Count == 2, "write failure retried");
        failed.FailAt = 0;
        await failureSession.StartWithPhaseAsync(As100201WaveformSettings.Continuous, 165, () => false);
        Check(failed.Commands[^1] == ":OUTPut:STATe ON", "failed start marked output enabled");
        wf.Dispose();
        Check(!wf.IsConnected && fake.Disposals == 1, "transport not disposed once");
        try { wf.QueryIdentity(); throw new Exception("disposed session accepted query"); }
        catch (ObjectDisposedException) { }
        Pass("VISA failures propagate without retry; dispose closes transport");
    }

    private static WaveLoggerSession Session(FakeLogger fake, WaveLoggerEdition edition)
    {
        var session = new WaveLoggerSession { Lifecycle = WaveLoggerLifecycle.ReferenceOnly };
        typeof(WaveLoggerSession).GetField("_application", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(session, fake);
        typeof(WaveLoggerSession).GetProperty("ActiveEdition")!.SetValue(session, edition);
        return session;
    }

    private static void LoggerChecks()
    {
        foreach (var edition in new[] { WaveLoggerEdition.Legacy, WaveLoggerEdition.WaveLoggerX })
        {
            var fake = new FakeLogger();
            var session = Session(fake, edition);
            Check(session.Start() == 0 && session.Start() == 0, "direct start failed");
            Check(fake.Calls.SequenceEqual(new[] { "Start", "Start" }), "Start performed trigger, polling or preparation");
            fake.StartResult = -7;
            Check(session.Start() == -7, "start error code hidden");
            fake.ThrowStart = true;
            try { session.Start(); throw new Exception("start exception hidden"); }
            catch (IOException) { }
            Check(fake.Calls.Count == 4, "Start automatically retried");
            fake.Calls.Clear();
            session.Stop();
            Check(fake.Calls.SequenceEqual(new[] { "Stop" }), "stop not unconditional");
            fake.Calls.Clear();
            session.Release();
            Check(fake.Calls.Count == 0 && !session.IsInitialized, "Release stopped, quit or retained application");
            Pass($"{edition}: direct Start, return/exception propagation, Stop, release without Quit");

            fake = new FakeLogger();
            session = Session(fake, edition);
            Check(session.OpenFile("template.ydt") == -3, "OpenFile result hidden");
            Check(session.HasActiveFile(), "active file missed");
            Check(session.CloseActiveFile() == -4, "CloseActiveFile result hidden");
            fake.Calls.Clear();
            Check(session.DetectNr500Usb(0).IsDetected, "NR-500 detection failed");
            Check(fake.Calls.SequenceEqual(new[] { "ID:0", edition == WaveLoggerEdition.Legacy ? "Unit:0" : "Unit:0:0" }), "connection added diagnostic state queries");
            session.Release();
            Pass($"{edition}: file return codes and unchanged NR-500 check calls");
        }

        var state = new LoggerMeasurementState { MeasurementStarted = true };
        Check(!state.Refresh(() => 3, _ => { }) && !state.ReadyToStart && state.MeasurementStarted, "manual-trigger wait enabled");
        Check(!state.Refresh(() => 10, _ => { }) && !state.ReadyToStart && state.GetDisplayText(false) == "収集データ読み出し中", "data readout gate/display changed");
        Check(!state.Refresh(() => 12, _ => { }) && !state.ReadyToStart, "residual processing allowed restart");
        Check(state.Refresh(() => 1, _ => { }) && state.ReadyToStart, "completion not detected");
        state.ReadAfter = Environment.TickCount64 + 10000;
        state.Refresh(() => throw new Exception("state read during suppression"), _ => { });
        state.ReadAfter = 0;
        try { state.Refresh(() => throw new IOException(), _ => { }); throw new Exception("state failure hidden"); }
        catch (IOException) { }
        Check(state.State is null, "failed read retained state");
        var logs = new List<string>();
        state.Refresh(() => 11, logs.Add);
        state.Refresh(() => 11, logs.Add);
        Check(state.ReadyToStart && logs.Count == 1, "error-stop gate or repeated log changed");
        Pass("AS100 state gates, completion, read suppression, error handling and display");
    }

    private static void ProtocolAndLogChecks()
    {
        As100201Application.ConfigureDiagnostics();
        foreach (var kind in new[] { "HEARTBEAT_STALE", "FRAME_GAP", "PROTOCOL_RECOVERY", "READER_ERROR", "WRITE_ERROR" })
            Check(ArduinoDiagnosticLog.IsIncident(kind), "incident classification lost: " + kind);
        Check(!ArduinoDiagnosticLog.IsIncident("NF_STALE"), "AS110 NF incident imported");
        Check(ArduinoDiagnosticLog.ApplicationName == "AS100201SwitchController", "log fallback directory changed");
        Check(ArduinoDiagnosticLog.FallbackDirectory.EndsWith(Path.Combine("AS100201SwitchController", "Logs")), "log fallback directory changed");
        Pass("product log directory and incident kinds preserved without NF policy");
    }

    // 2 回押し(試用版、2026-11-09 追加)。スケッチの判定そのものは実機でしか確かめられない。
    private static async Task DoublePressChecks()
    {
        Check(As100201Switch.TryParse("PC_go", out var s) && s.Button == "PC_go" && s.Kind == As100201PressKind.Single, "PC_go single");
        Check(As100201Switch.TryParse("CR_go_2", out s) && s.Button == "CR_go" && s.Kind == As100201PressKind.Double && s.IsWaveform, "CR_go double");
        Check(As100201Switch.TryParse("PC_go_EXTRA", out s) && s.Kind == As100201PressKind.Extra, "PC_go extra");
        Check(As100201Switch.TryParse("F8", out s) && !s.IsWaveform && s.Kind == As100201PressKind.Single, "F8 single");
        Check(As100201Switch.TryParse("sw4", out s) && s.Button == "sw4", "sw4 single");
        foreach (string bad in new[] { "F8_2", "sw4_EXTRA", "PC_go_3", "pc_go", "PC_go ", "DOUBLE_WAIT_MS_OK:250", "AS100201_READY:2" })
            Check(!As100201Switch.TryParse(bad, out _), "accepted unknown switch line: " + bad);
        Pass("switch lines: single / _2 / _EXTRA for PC_go and CR_go only; F8 and sw4 unchanged");

        Check(As100201ArduinoProtocol.CheckHello("AS100201_READY:2") is null, "version 2 rejected");
        Check(As100201ArduinoProtocol.CheckHello("AS100201_READY:1")?.Contains("版 1") == true, "version 1 accepted");
        Check(As100201ArduinoProtocol.CheckHello(null)?.Contains("不明") == true, "missing reply accepted");
        Check(As100201ArduinoProtocol.CheckHello("AS100201_READY:20") is not null, "version 20 accepted");
        Pass("sketch version check: only AS100201_READY:2 is accepted");

        var d = As100201SwitchSettings.Defaults;
        Check(d.DoubleWaitMilliseconds == 250 && d.PcSinglePhaseDegrees == 350 && d.PcDoublePhaseDegrees == 72 &&
            d.CrSinglePhaseDegrees == 140 && d.CrDoublePhaseDegrees == 250 &&
            d.PcTriplePhaseDegrees == 171 && d.CrTriplePhaseDegrees == 189, "defaults changed");
        Check(d.GetPhase(As100201Switch.Parse("PC_go")) == 350 && d.GetPhase(As100201Switch.Parse("PC_go_2")) == 72 &&
            d.GetPhase(As100201Switch.Parse("CR_go")) == 140 && d.GetPhase(As100201Switch.Parse("CR_go_2")) == 250, "phase selection");
        try { d.GetPhase(As100201Switch.Parse("F8")); throw new Exception("F8 has phase"); }
        catch (ArgumentOutOfRangeException) { }
        var problems = new List<string>();
        var normalized = (d with { DoubleWaitMilliseconds = 10, CrDoublePhaseDegrees = 360, PcDoublePhaseDegrees = 90 }).Normalize(problems);
        Check(problems.Count == 2 && normalized.DoubleWaitMilliseconds == 250 && normalized.CrDoublePhaseDegrees == 250 &&
            normalized.PcDoublePhaseDegrees == 90, "out-of-range values not reset individually");
        Pass("settings defaults (0.25 s, 350/72, 140/250), phase selection, out-of-range reset per item");

        string root = Path.Combine(Path.GetTempPath(), "AS100201DoublePressTest_" + Guid.NewGuid().ToString("N"));
        try
        {
            string primaryDir = Path.Combine(root, "exe");
            Directory.CreateDirectory(primaryDir);
            var store = new As100201SwitchSettingsStore(primaryDir, Path.Combine(root, "local"));
            Check(store.Load(out string? message) == d && message is null, "missing file not defaults");
            var changed = d with { DoubleWaitMilliseconds = 300, PcSinglePhaseDegrees = 20 };
            Check(store.Save(changed) == store.PrimaryPath, "not saved next to exe");
            Check(store.Load(out message) == changed && message is null, "saved values not loaded");
            File.WriteAllText(store.PrimaryPath, "{ broken");
            Check(store.Load(out message) == d && message?.Contains("読めない") == true, "broken file not reported");
            File.WriteAllText(store.PrimaryPath, "{\"DoubleWaitMilliseconds\": 5000, \"CrSinglePhaseDegrees\": 170}");
            var partial = store.Load(out message);
            Check(partial.DoubleWaitMilliseconds == 250 && partial.CrSinglePhaseDegrees == 170 && partial.PcDoublePhaseDegrees == 72 &&
                message?.Contains("範囲外") == true, "partial or out-of-range file");

            // exe の隣に書けないとき(ここではフォルダーが無い)は LOCALAPPDATA 側へ。新しい方を読む。
            var noPrimary = new As100201SwitchSettingsStore(Path.Combine(root, "missing"), Path.Combine(root, "local"));
            Check(noPrimary.Save(changed) == noPrimary.FallbackPath && noPrimary.Load(out _) == changed, "fallback save/load");
            var both = new As100201SwitchSettingsStore(primaryDir, Path.Combine(root, "local"));
            File.WriteAllText(both.PrimaryPath, "{\"DoubleWaitMilliseconds\": 400}");
            File.SetLastWriteTimeUtc(both.PrimaryPath, DateTime.UtcNow.AddMinutes(-5));
            Check(both.Load(out _) == changed, "older primary file preferred over newer fallback");
            File.SetLastWriteTimeUtc(both.PrimaryPath, DateTime.UtcNow.AddMinutes(5));
            Check(both.Load(out _).DoubleWaitMilliseconds == 400, "newer primary file ignored");
        }
        finally { try { Directory.Delete(root, true); } catch (IOException) { } }
        Pass("settings file: save next to exe, fallback folder, newer file wins, broken file -> defaults");

        var fake = new FakeInstrument();
        using var wf = new Wf1973ContinuousSession(fake);
        Check(await wf.StartWithPhaseAsync(As100201WaveformSettings.Continuous, d.GetPhase(As100201Switch.Parse("PC_go_2")), () => false), "PC double failed");
        Check(await wf.StartWithPhaseAsync(As100201WaveformSettings.Continuous, d.GetPhase(As100201Switch.Parse("CR_go_2")), () => false), "CR double failed");
        Check(fake.Commands.SequenceEqual(new[] {
            ":SOURce:VOLTage 10.2;PHASe 72;FREQuency:FIXed 0.02",
            ":SOURce:VOLTage:OFFSet 0", ":SOURce:PHASe:INITiate", ":OUTPut:STATe ON",
            ":SOURce:VOLTage 10.2;PHASe 250;FREQuency:FIXed 0.02",
            ":SOURce:VOLTage:OFFSet 0", ":SOURce:PHASe:INITiate" }), "double-press restart sequence");
        Pass("double press restarts WF1973 with 75° / 250°, same amplitude and frequency, no OFF/ON");
    }
}

internal sealed class FakeInstrument : IInstrumentSession
{
    public string Address => "USB0::FAKE::INSTR";
    public string Identity => "NF,WF1973,FAKE";
    public int TimeoutMilliseconds { get; set; } = 2000;
    public string Read() => Identity;
    public List<string> Commands { get; } = new();
    public int Disposals, FailAt;
    public void Write(string command)
    {
        Commands.Add(command);
        if (FailAt == Commands.Count) throw new IOException("fake VISA write failure");
    }
    public string Query(string command) { Write(command); return command == "*OPC?" ? "1" : Identity; }
    public void Dispose() => ++Disposals;
}

// Public for the dynamic COM-compatible calls made from the separate wrapper assembly.
public sealed class FakeLogger
{
    public List<string> Calls { get; } = new();
    public long StartResult;
    public bool ThrowStart;
    public long Start() { Calls.Add("Start"); if (ThrowStart) throw new IOException("fake Start failure"); return StartResult; }
    public void Stop() => Calls.Add("Stop");
    public long Trigger() { Calls.Add("Trigger"); return 0; }
    public long GetState() { Calls.Add("State"); return 3; }
    public void Quit() => Calls.Add("Quit");
    public long OpenFile(string path) { Calls.Add("Open:" + path); return -3; }
    public long CloseActiveFile() { Calls.Add("Close"); return -4; }
    public long GetActiveFileType() => 2;
    public long GetFileCount() => 1;
    public object GetActiveFile() => this;
    public long SetIdentifier(int id) { Calls.Add("ID:" + id); return 0; }
    public long GetUnitInfo(int id) { Calls.Add("Unit:" + id); return 193; }
    public long GetUnitInfo(int group, int unit) { Calls.Add($"Unit:{group}:{unit}"); return 193; }
}
