namespace PSCAutomation.Apps.AS100201SwitchController;

// 位相を画面で変え、設定ファイルに残す(2026-11-09)。位相の入力は標準の機能(人の指示で試用版だけにしない)。
// 版 6(2026-11-27): 2 回押しをやめ、Tab5 の発振器のボタン 4 つ(PC 位相1・2、CR 位相1・2)の位相にした。
// 設定ファイルの項目名は今までのまま(1 回押し = 位相1、2 回押し = 位相2)。2 回押しの待ち時間は使わない。
// 版 8(2026-12-01): 位相3(立ち上がりの帰りを見る)を足し、1 行に PC / CR の 3 つずつ並べた。
internal sealed partial class MainForm : Form
{
    private readonly NumericUpDown _pcSinglePhaseInput = new();
    private readonly NumericUpDown _pcDoublePhaseInput = new();
    private readonly NumericUpDown _crSinglePhaseInput = new();
    private readonly NumericUpDown _crDoublePhaseInput = new();
    private readonly NumericUpDown _pcTriplePhaseInput = new();
    private readonly NumericUpDown _crTriplePhaseInput = new();
    // 早送りの速さ(2026-12-03 承認。0 で早送りしない = 今までどおり跳ばす。0.05〜1 Hz)。
    private readonly NumericUpDown _fastForwardInput = new();
    private readonly Button _resetSwitchSettingsButton = new();
    // 位相の右に、Tab5 のボタンに出る電流(例 °（Tab5：+25.5mA↑）)を出す(版 7、2026-11-27)。入力は ° のまま(人の決定)。
    private readonly Label[] _phaseUnitLabels = new Label[6];
    private bool _showingSwitchSettings;

    private Control BuildSwitchSettingsPanel()
    {
        var group = new GroupBox
        {
            Text = "出し直しの位相（タッチパネルの PC / CR のボタン。ボタンには電流で出ます）",
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Dock = DockStyle.Fill,
            Padding = new Padding(8, 6, 8, 6),
            Margin = new Padding(0, 0, 0, 10)
        };
        var panel = new TableLayoutPanel
        {
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Dock = DockStyle.Fill,
            ColumnCount = 9,
            RowCount = 3
        };
        for (int i = 0; i < panel.ColumnCount; i++) panel.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));

        foreach (var input in new[] { _pcSinglePhaseInput, _pcDoublePhaseInput, _pcTriplePhaseInput, _crSinglePhaseInput, _crDoublePhaseInput, _crTriplePhaseInput })
            ConfigureNumber(input, 0, 1, As100201SwitchSettings.MinPhaseDegrees, As100201SwitchSettings.MaxPhaseDegrees);

        _phaseUnitLabels[0] = AddSetting(panel, 0, 0, "PC 位相1", _pcSinglePhaseInput, "°");
        _phaseUnitLabels[1] = AddSetting(panel, 0, 3, "PC 位相2", _pcDoublePhaseInput, "°");
        _phaseUnitLabels[2] = AddSetting(panel, 0, 6, "PC 位相3", _pcTriplePhaseInput, "°");
        _phaseUnitLabels[3] = AddSetting(panel, 1, 0, "CR 位相1", _crSinglePhaseInput, "°");
        _phaseUnitLabels[4] = AddSetting(panel, 1, 3, "CR 位相2", _crDoublePhaseInput, "°");
        _phaseUnitLabels[5] = AddSetting(panel, 1, 6, "CR 位相3", _crTriplePhaseInput, "°");
        ConfigureNumber(_fastForwardInput, 2, 0.05m, 0, (decimal)As100201SwitchSettings.MaxFastForwardHz);
        var fastForwardUnit = AddSetting(panel, 2, 0, "早送り", _fastForwardInput, "Hz（測っている間に押したとき。0 で跳ばす）");
        panel.SetColumnSpan(fastForwardUnit, 7);

        _resetSwitchSettingsButton.AutoSize = true;
        _resetSwitchSettingsButton.Text = "初期値に戻す";
        _resetSwitchSettingsButton.Margin = new Padding(16, 2, 0, 2);
        _resetSwitchSettingsButton.Click += (_, _) => ApplySwitchSettings(As100201SwitchSettings.Defaults, "初期値に戻しました");
        var outer = new FlowLayoutPanel { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Dock = DockStyle.Fill, WrapContents = false };
        outer.Controls.Add(panel);
        outer.Controls.Add(_resetSwitchSettingsButton);

        group.Controls.Add(outer);
        return group;
    }

    private void ConfigureNumber(NumericUpDown input, int decimals, decimal increment, decimal minimum, decimal maximum)
    {
        input.DecimalPlaces = decimals;
        input.Increment = increment;
        input.Minimum = minimum;
        input.Maximum = maximum;
        input.Width = 70;
        input.TextAlign = HorizontalAlignment.Right;
        input.Margin = new Padding(0, 3, 4, 3);
        input.ValueChanged += SwitchSettingInputChanged;
    }

    private static Label AddSetting(TableLayoutPanel panel, int row, int column, string caption, NumericUpDown input, string unit)
    {
        panel.Controls.Add(new Label
        {
            AutoSize = true,
            Text = caption,
            Anchor = AnchorStyles.Left,
            Margin = new Padding(column == 0 ? 0 : 16, 6, 6, 0)
        }, column, row);
        panel.Controls.Add(input, column + 1, row);
        var unitLabel = new Label { AutoSize = true, Text = unit, Anchor = AnchorStyles.Left, Margin = new Padding(0, 6, 0, 0) };
        panel.Controls.Add(unitLabel, column + 2, row);
        return unitLabel;
    }

    // 設定値を入力欄に出す(ValueChanged での保存はしない)。
    private void ShowSwitchSettings()
    {
        _showingSwitchSettings = true;
        try
        {
            _pcSinglePhaseInput.Value = _switchSettings.PcSinglePhaseDegrees;
            _pcDoublePhaseInput.Value = _switchSettings.PcDoublePhaseDegrees;
            _crSinglePhaseInput.Value = _switchSettings.CrSinglePhaseDegrees;
            _crDoublePhaseInput.Value = _switchSettings.CrDoublePhaseDegrees;
            _pcTriplePhaseInput.Value = _switchSettings.PcTriplePhaseDegrees;
            _crTriplePhaseInput.Value = _switchSettings.CrTriplePhaseDegrees;
            _fastForwardInput.Value = (decimal)_switchSettings.FastForwardHz;
            int[] degrees = [_switchSettings.PcSinglePhaseDegrees, _switchSettings.PcDoublePhaseDegrees, _switchSettings.PcTriplePhaseDegrees,
                _switchSettings.CrSinglePhaseDegrees, _switchSettings.CrDoublePhaseDegrees, _switchSettings.CrTriplePhaseDegrees];
            for (int i = 0; i < degrees.Length; i++)
                if (_phaseUnitLabels[i] is { } label) label.Text = "°（Tab5：" + As100201WaveformSettings.CurrentText(degrees[i]) + "）";
        }
        finally { _showingSwitchSettings = false; }
    }

    private void SwitchSettingInputChanged(object? sender, EventArgs e)
    {
        if (_showingSwitchSettings) return;
        ApplySwitchSettings(_switchSettings with
        {
            PcSinglePhaseDegrees = (int)_pcSinglePhaseInput.Value,
            PcDoublePhaseDegrees = (int)_pcDoublePhaseInput.Value,
            CrSinglePhaseDegrees = (int)_crSinglePhaseInput.Value,
            CrDoublePhaseDegrees = (int)_crDoublePhaseInput.Value,
            PcTriplePhaseDegrees = (int)_pcTriplePhaseInput.Value,
            CrTriplePhaseDegrees = (int)_crTriplePhaseInput.Value,
            FastForwardHz = FastForwardFromInput(),
        }, null);
    }

    // 0 より大きく 0.05 未満は 0.05 にする(0 は早送りしない)。
    private double FastForwardFromInput()
    {
        double hz = (double)_fastForwardInput.Value;
        return hz > 0 && hz < As100201SwitchSettings.MinFastForwardHz ? As100201SwitchSettings.MinFastForwardHz : hz;
    }

    private void ApplySwitchSettings(As100201SwitchSettings settings, string? reason)
    {
        var previous = _switchSettings;
        _switchSettings = settings;
        ShowSwitchSettings();
        if (settings == previous && reason is null) return;

        AppendLog($"位相の設定{(reason is null ? "を変更" : "：" + reason)}：" +
            $"PC 位相1 {settings.PcSinglePhaseDegrees}°・位相2 {settings.PcDoublePhaseDegrees}°・位相3 {settings.PcTriplePhaseDegrees}°、" +
            $"CR 位相1 {settings.CrSinglePhaseDegrees}°・位相2 {settings.CrDoublePhaseDegrees}°・位相3 {settings.CrTriplePhaseDegrees}°、" +
            (settings.FastForwardHz > 0 ? $"早送り {settings.FastForwardHz:0.00}Hz" : "早送りしない（跳ばす）") + "（次に押したときから効きます）");
        // Tab5 のボタンの名前を変える。
        SendPanelState();

        try
        {
            string path = _switchSettingsStore.Save(settings);
            if (path == _switchSettingsStore.FallbackPath)
                AppendLog("exe の隣に設定ファイルを書けないため、次へ保存しました：" + path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppendLog($"位相の設定を保存できません（アプリを閉じると元に戻ります）：{ex.Message}");
        }
    }
}
