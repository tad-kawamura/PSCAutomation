namespace PSCAutomation.Apps.AS100201SwitchController;

// スペーサーの箱の表示(厚さ mm)の一覧(2026-11-13、人が撮った箱の写真 3 枚から読み取った。修正案件\スペーサの寸法一覧画像)。
// 正本はタッチパネルのスケッチ(firmware/Tab5LearningPanel の SPACER_THICKNESSES)。PC は届いた厚さを一覧と照らさずに記録するので、
// ここは開発用の代わりのパネルと、記録の訂正の窓(2026-12-03)の選択肢に使う。箱が増えたらスケッチとここの両方を直す。
internal static class As100201SpacerCatalog
{
    public static IReadOnlyList<string> Thicknesses { get; } =
    [
        "0.271", "0.298", "0.300", "0.310", "0.320", "0.325", "0.330", "0.340", "0.348", "0.350",
        "0.358", "0.360", "0.363", "0.370", "0.375", "0.380", "0.390", "0.394", "0.398",
        "0.400", "0.410", "0.416", "0.420", "0.425", "0.427", "0.430", "0.440", "0.450", "0.458",
        "0.460", "0.465", "0.470", "0.480", "0.483", "0.485", "0.490",
        "0.500", "0.510", "0.520", "0.530", "0.540", "0.542", "0.550", "0.560", "0.568", "0.570",
        "0.580", "0.590", "0.593"
    ];

    // 版 15(2026-12-01): 表示との差(μm)の選択肢はやめた(簡易に測れないため)。外した厚さも同じ一覧から選ぶ。
    // 版 20(2026-12-03、人の決定「簡易的に測ることにした」): 表示との差の選択肢を戻した。パネルと同じ ±3 と「測っていない」(NA)。
    public static IReadOnlyList<string> Differences { get; } =
        ["NA", "-3", "-2", "-1", "0", "+1", "+2", "+3"];

    public const string DefaultThickness = "0.450";

    // 向きと厚さが合っているか(2026-12-03、人の指摘。SN208 で「下げる」なのに 0.440 → 0.450 と厚い方を選んだ)。
    // 上げる = 入れた方が厚い、下げる = 入れた方が薄い(P 側・R 側とも)。同じ厚さはどちらとも合わない。
    // タッチパネルのスケッチ(spacerDirectionMatches)と同じ決まり。パネルは合わないと記録せずに選び直させる。
    public static bool DirectionMatches(bool up, string thickness, string removedThickness)
    {
        if (!decimal.TryParse(thickness, System.Globalization.NumberStyles.Number, System.Globalization.CultureInfo.InvariantCulture, out decimal inserted) ||
            !decimal.TryParse(removedThickness, System.Globalization.NumberStyles.Number, System.Globalization.CultureInfo.InvariantCulture, out decimal removed))
            return false;
        return up ? inserted > removed : inserted < removed;
    }
}
