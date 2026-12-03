using System.Text.Json;

namespace PSCAutomation.Apps.AS100201SwitchController;

// 画面から変える値(位相 6 つと 2 回押しの待ち時間。位相3 は版 8 で足した)。exe の隣の設定ファイルに残す。
// 位相の入力は標準の機能(2026-11-09 人の指示。試用版だけにしない)。2 回押し(待ち時間を含む)は試用中。
internal sealed record As100201SwitchSettings
{
    public const int MinDoubleWaitMilliseconds = 50;
    public const int MaxDoubleWaitMilliseconds = 1000;
    public const int MinPhaseDegrees = 0;
    public const int MaxPhaseDegrees = 359;
    public const string FileName = "AS100201SwitchController.settings.json";
    // 早送りの速さ(2026-12-03 承認。SPEC.md「追加: 早送り」)。0 なら早送りせずに今までどおり跳ばす。
    public const double MinFastForwardHz = 0.05;
    public const double MaxFastForwardHz = 1.0;

    public int DoubleWaitMilliseconds { get; init; } = As100201WaveformSettings.DoubleWaitMilliseconds;
    public int PcSinglePhaseDegrees { get; init; } = As100201WaveformSettings.PcPhaseDegrees;
    public int PcDoublePhaseDegrees { get; init; } = As100201WaveformSettings.PcDoublePhaseDegrees;
    public int CrSinglePhaseDegrees { get; init; } = As100201WaveformSettings.CrPhaseDegrees;
    public int CrDoublePhaseDegrees { get; init; } = As100201WaveformSettings.CrDoublePhaseDegrees;
    // 位相3(版 8)。今までの設定ファイルに無ければ初期値になる。
    public int PcTriplePhaseDegrees { get; init; } = As100201WaveformSettings.PcTriplePhaseDegrees;
    public int CrTriplePhaseDegrees { get; init; } = As100201WaveformSettings.CrTriplePhaseDegrees;
    // 早送りの速さ(Hz)。今までの設定ファイルに無ければ初期値になる。
    public double FastForwardHz { get; init; } = As100201WaveformSettings.FastForwardHz;

    public static As100201SwitchSettings Defaults { get; } = new();

    public int GetPhase(As100201Switch press) => (press.Button, press.Kind) switch
    {
        ("PC_go", As100201PressKind.Single) => PcSinglePhaseDegrees,
        ("PC_go", As100201PressKind.Double) => PcDoublePhaseDegrees,
        ("CR_go", As100201PressKind.Single) => CrSinglePhaseDegrees,
        ("CR_go", As100201PressKind.Double) => CrDoublePhaseDegrees,
        ("PC_go", As100201PressKind.Triple) => PcTriplePhaseDegrees,
        ("CR_go", As100201PressKind.Triple) => CrTriplePhaseDegrees,
        _ => throw new ArgumentOutOfRangeException(nameof(press), press.Line, "位相を持たないスイッチです。")
    };

    // 早送りの速さは 0(早送りしない)か 0.05〜1 Hz。
    public static bool IsValidFastForward(double hz) => hz == 0 || (hz >= MinFastForwardHz && hz <= MaxFastForwardHz);

    private static double FastForward(double value, List<string> problems)
    {
        if (IsValidFastForward(value)) return value;
        problems.Add($"{nameof(FastForwardHz)}={value}");
        return Defaults.FastForwardHz;
    }

    // 範囲外の項目だけ初期値にする。直した項目名を problems に入れる。
    public As100201SwitchSettings Normalize(List<string> problems)
    {
        int Wait(int value, int fallback, string name)
        {
            if (value is >= MinDoubleWaitMilliseconds and <= MaxDoubleWaitMilliseconds) return value;
            problems.Add($"{name}={value}");
            return fallback;
        }
        int Phase(int value, int fallback, string name)
        {
            if (value is >= MinPhaseDegrees and <= MaxPhaseDegrees) return value;
            problems.Add($"{name}={value}");
            return fallback;
        }
        return new As100201SwitchSettings
        {
            DoubleWaitMilliseconds = Wait(DoubleWaitMilliseconds, Defaults.DoubleWaitMilliseconds, nameof(DoubleWaitMilliseconds)),
            PcSinglePhaseDegrees = Phase(PcSinglePhaseDegrees, Defaults.PcSinglePhaseDegrees, nameof(PcSinglePhaseDegrees)),
            PcDoublePhaseDegrees = Phase(PcDoublePhaseDegrees, Defaults.PcDoublePhaseDegrees, nameof(PcDoublePhaseDegrees)),
            CrSinglePhaseDegrees = Phase(CrSinglePhaseDegrees, Defaults.CrSinglePhaseDegrees, nameof(CrSinglePhaseDegrees)),
            CrDoublePhaseDegrees = Phase(CrDoublePhaseDegrees, Defaults.CrDoublePhaseDegrees, nameof(CrDoublePhaseDegrees)),
            PcTriplePhaseDegrees = Phase(PcTriplePhaseDegrees, Defaults.PcTriplePhaseDegrees, nameof(PcTriplePhaseDegrees)),
            CrTriplePhaseDegrees = Phase(CrTriplePhaseDegrees, Defaults.CrTriplePhaseDegrees, nameof(CrTriplePhaseDegrees)),
            FastForwardHz = FastForward(FastForwardHz, problems),
        };
    }
}

// 設定ファイルの読み書き。exe の隣に書けなければ %LOCALAPPDATA%\AS100201SwitchController に書く(ログと同じ考え方)。
internal sealed class As100201SwitchSettingsStore
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    public As100201SwitchSettingsStore(string primaryDirectory, string fallbackDirectory)
    {
        PrimaryPath = Path.Combine(primaryDirectory, As100201SwitchSettings.FileName);
        FallbackPath = Path.Combine(fallbackDirectory, As100201SwitchSettings.FileName);
    }

    public static As100201SwitchSettingsStore CreateDefault() => new(
        AppContext.BaseDirectory,
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AS100201SwitchController"));

    public string PrimaryPath { get; }
    public string FallbackPath { get; }

    // 両方にあるときは新しい方を読む(exe の隣に書けなくなった後の値を拾うため)。
    // 無ければ初期値。読めない・壊れているときは初期値にして message に理由を返す。
    public As100201SwitchSettings Load(out string? message)
    {
        message = null;
        string? path = new[] { PrimaryPath, FallbackPath }
            .Where(File.Exists)
            .OrderByDescending(File.GetLastWriteTimeUtc)
            .FirstOrDefault();
        if (path is null) return As100201SwitchSettings.Defaults;
        try
        {
            var loaded = JsonSerializer.Deserialize<As100201SwitchSettings>(File.ReadAllText(path), JsonOptions)
                ?? throw new JsonException("中身が空です。");
            var problems = new List<string>();
            var normalized = loaded.Normalize(problems);
            if (problems.Count > 0)
                message = $"設定ファイルの範囲外の値を初期値にしました（{string.Join(", ", problems)}）：{path}";
            return normalized;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or NotSupportedException)
        {
            message = $"設定ファイルを読めないため初期値で始めます（{ex.Message}）：{path}";
            return As100201SwitchSettings.Defaults;
        }
    }

    // 保存した先のパスを返す。どちらにも書けなければ例外。
    public string Save(As100201SwitchSettings settings)
    {
        string json = JsonSerializer.Serialize(settings, JsonOptions);
        try
        {
            File.WriteAllText(PrimaryPath, json);
            return PrimaryPath;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FallbackPath)!);
            File.WriteAllText(FallbackPath, json);
            return FallbackPath;
        }
    }
}
