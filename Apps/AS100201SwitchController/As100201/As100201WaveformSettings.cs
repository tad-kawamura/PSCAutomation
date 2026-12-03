namespace PSCAutomation.Apps.AS100201SwitchController;

// AS100-201の設定値。位相は画面で調整する(ここは初期値)。振幅・周波数・オフセット・形はここだけ変更する。
// AS110のバースト設定とは分け、連続出力の位相再開始に使用する。
internal static class As100201WaveformSettings
{
    public static GeneratorContinuousSettings Continuous { get; } = new(AmplitudeVpp, FrequencyHz, OffsetVolts);

    // 1 回押し・2 回押しの位相と 2 回押しの待ち時間は画面で変える(As100201SwitchSettings)。
    // ここの値は初期値(「初期値に戻す」・設定ファイルが無いとき)。2026-11-09 人の指示で PC 0° / 75°、CR 140° / 250° に更新。
    // 2026-12-01 人の決定: PC を 350° / 72° に(SN206 の調整で画面から変えて、この方がよかったため)。
    public const int PcPhaseDegrees = 350;
    public const int CrPhaseDegrees = 140;
    public const int PcDoublePhaseDegrees = 72;
    public const int CrDoublePhaseDegrees = 250;
    // 位相3(版 8、2026-12-01 人の要望): 立ち上がりの帰り(下り)を見るボタン。目安は PC +3.0mA↓ / CR -3.0mA↓。
    // 1° で約 0.34mA 動くので、近い 171°(+3.1mA↓)/ 189°(-3.1mA↓)にした(画面で微調整する)。
    public const int PcTriplePhaseDegrees = 171;
    public const int CrTriplePhaseDegrees = 189;
    public const int DoubleWaitMilliseconds = 250;
    public const double AmplitudeVpp = 10.2;
    public const double FrequencyHz = 0.02;
    // 早送りの速さの初期値(画面で 0・0.05〜1 Hz に変えられる)。2026-12-03 承認時は 0.2 Hz(実機で輪のずれ約 0.3 mA・最長 5 秒)。
    // 同じ日に人が SN208 で 0.5 Hz に変えて使い(輪のずれ約 0.9 mA・最長 2 秒)、人の決定で初期値も 0.5 Hz にした。
    public const double FastForwardHz = 0.5;
    public const double OffsetVolts = 0;
    // DC のボタン(版 12、2026-12-01 人の要望。最大流量を見る): 振幅 0V・オフセット ±5V(= ±30mA 固定)。
    // WF1973 は DC の形にしなくても、振幅 0V とオフセットで直流を出せる(人の説明。SDG1032X とは違う)。三角波のまま送るので、
    // 次に位相のボタンを押せば振幅とオフセットを送り直して三角波に戻る。
    public const double DcVolts = 5.0;
    public static GeneratorContinuousSettings Dc(bool positive) => new(0, FrequencyHz, positive ? DcVolts : -DcVolts);

    // DC から三角波に戻すときの手順(2026-12-01、実機で見つけた不具合の直し)。
    // WF1973 へは振幅 → オフセットの順に送るので、オフセット ±5V のまま振幅 10.2Vpp を送ると、山が 10.1V になって
    // 本体の上限(±10V)を超え、振幅が受け付けられずに 0V のまま残った(人の報告: DC+5V のあと PC を押しても振幅 0V)。
    // オフセットが 0 でないかもしれないときは、先に振幅 0V・オフセット 0V を送ってから目的の設定を送る。
    public static GeneratorContinuousSettings Zero { get; } = new(0, FrequencyHz, 0);

    public static IReadOnlyList<GeneratorContinuousSettings> StepsTo(GeneratorContinuousSettings target, bool offsetMayBeSet) =>
        offsetMayBeSet && target.AmplitudeVpp > 0 ? [Zero, target] : [target];

    // 指令の電圧から電流への換算(2026-11-27 人。5V = 30mA。雛形の「電流モニタ」CH の換算と同じ)。
    // タッチパネルの発振器のボタンに、位相の代わりに電流で出すのに使う(位相の入力・台帳は ° のまま)。
    public const double MilliampsPerVolt = 30.0 / 5.0;

    // 位相の点の電流(mA)と、そこから上るか。三角波(対称)は 0° が 0 から上り、90° が山、270° が谷
    // (WF1973。2026-11-10 の学習テストの xdt で、0° / 75° / 250° から出し直した直後の指令の値と向きを確かめた)。
    // 山・谷ちょうど(90° / 270°)は、そこから向かう向き(90° は下り、270° は上り)にする。
    public static (double Milliamps, bool Rising) CurrentAtPhase(int degrees)
    {
        int d = ((degrees % 360) + 360) % 360;
        double ratio = d <= 90 ? d / 90.0 : d <= 270 ? (180 - d) / 90.0 : (d - 360) / 90.0;
        double volts = OffsetVolts + AmplitudeVpp / 2 * ratio;
        return (volts * MilliampsPerVolt, d < 90 || d >= 270);
    }

    // Tab5 のボタンと同じ書き方(例 +25.5mA↑ / 0.0mA↑ / -23.8mA↓)。小数 1 桁で丸める。
    public static string CurrentText(int degrees)
    {
        var (milliamps, rising) = CurrentAtPhase(degrees);
        double rounded = Math.Round(milliamps, 1, MidpointRounding.AwayFromZero);
        string sign = rounded > 0 ? "+" : "";
        return sign + rounded.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture) + "mA" + (rising ? "↑" : "↓");
    }

    // 波形の形。接続時に WF1973 へ送る(2026-11-04 移植時に追加。元は本体の設定のままで、
    // 別のアプリが DC にした WF1973 では DC が出続けた)。三角波は対称 50%。
    public const GeneratorWaveform Waveform = GeneratorWaveform.Triangle;
}
