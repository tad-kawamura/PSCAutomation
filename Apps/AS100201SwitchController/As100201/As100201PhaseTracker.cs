using System.Diagnostics;

namespace PSCAutomation.Apps.AS100201SwitchController;

// 早送り(2026-12-03 承認。SPEC.md「追加: 早送り」)のために、WF1973 の今の位相を PC の時計で追う。
// 最後に位相を出し直した時刻と位相、そのあと周波数を変えた時刻から計算する。WF1973 は周波数を変えても波形がつながるので
// (2026-12-03 実機)、周波数を変えた時点の位相を引き継げばよい。2026-12-02 のデータでは、台帳の時刻から計算した電流と
// xdt の実際の値の差は中央値 0.12 mA だった。
// 位相が分からないとき(起動直後・出力 OFF のあと・DC のあと・送信に失敗したあと)は IsKnown が false で、早送りせずに跳ばす。
internal sealed class As100201PhaseTracker
{
    private double _basePhase;
    private long _baseTimestamp;

    public bool IsKnown { get; private set; }
    public double FrequencyHz { get; private set; }

    // 位相 phase・周波数 frequencyHz で出し直した(timestamp は Stopwatch.GetTimestamp())。
    public void Restarted(double phase, double frequencyHz, long timestamp)
    {
        _basePhase = phase;
        _baseTimestamp = timestamp;
        FrequencyHz = frequencyHz;
        IsKnown = frequencyHz > 0;
    }

    // 出したまま周波数を変えた。その時点の位相を引き継ぐ。
    public void FrequencyChanged(double frequencyHz, long timestamp)
    {
        if (!IsKnown) return;
        _basePhase = PhaseAt(timestamp);
        _baseTimestamp = timestamp;
        FrequencyHz = frequencyHz;
    }

    public void Forget() => IsKnown = false;

    // timestamp の時点の位相(0〜360°)。
    public double PhaseAt(long timestamp)
    {
        if (!IsKnown) throw new InvalidOperationException("発振器の位相が分かりません。");
        double seconds = (timestamp - _baseTimestamp) / (double)Stopwatch.Frequency;
        return Normalize(_basePhase + 360 * FrequencyHz * seconds);
    }

    // from から前向きに進んで target に着くまでの角度(0 以上 360 未満)。
    public static double ForwardDegrees(double from, double target) => Normalize(target - from);

    // 今の周波数 frequencyHz で、timestamp の時点から target に着くまでの時間。
    public TimeSpan TimeToReach(double target, double frequencyHz, long timestamp)
    {
        if (frequencyHz <= 0) throw new ArgumentOutOfRangeException(nameof(frequencyHz));
        return TimeSpan.FromSeconds(ForwardDegrees(PhaseAt(timestamp), target) / (360 * frequencyHz));
    }

    public static double Normalize(double degrees)
    {
        double d = degrees % 360;
        if (d < 0) d += 360;
        return d >= 360 ? 0 : d;
    }
}
