namespace PSCAutomation.Apps.AS100201SwitchController;

// 開発用: タッチパネルの代わり(--virtual-panel、2026-11-10)。Tab5 が届く前に、学習モードの PC 側を実機の LOGGER で確かめる。
// 代わりのボタンは、パネルが確定した 1 行を送ったのと同じ道(As100201PanelProtocol → PanelCommandReceived)を通る。
internal sealed partial class MainForm : Form
{
    private readonly bool _useVirtualPanel;
    private As100201VirtualPanelLink? _virtualPanel;
    private readonly ComboBox _virtualCommandComboBox = new();
    private readonly Label _virtualReplyLabel = new();
    // 版 5(2026-11-26): 直前の記録(LAST:)と「測定中に動かした」の印。
    private readonly Label _virtualLastLabel = new();
    private readonly CheckBox _virtualMovedCheckBox = new();
    private string? _virtualLastLine;

    public bool UsesVirtualPanel => _useVirtualPanel;

    private IAs100201SerialLink CreatePanelLink()
    {
        if (!_useVirtualPanel)
        {
            // USB と Wi-Fi の 2 本(2026-11-13 承認。両方つながっていれば USB、切れたらもう一方へ)。
            // Wi-Fi は 2 回続けてつながらないとき・使っていた USB が切れたときに子機をつなぎ直す(2026-11-17 人の決定 B・C)。
            _panelWifi = new As100201WifiRefreshLink(
                new As100201NetworkLink(As100201PanelNetworkSettings.Host, As100201PanelNetworkSettings.Port,
                    As100201PanelNetworkSettings.ConnectTimeout),
                new As100201WlanAdapterControl(As100201PanelNetworkSettings.Host), As100201PanelNetworkSettings.WifiProfileName);
            _panelWifi.Notice += PanelWifiNotice;
            _panelPaths = new As100201PanelPathLink(new As100201SerialLink(), _panelWifi);
            _panelPaths.PathChanged += PanelPathChanged;
            _panelPaths.PathLost += PanelPathLost;
            return _panelPaths;
        }
        _virtualPanel = new As100201VirtualPanelLink();
        _virtualPanel.LineSent += VirtualPanelLineSent;
        return _virtualPanel;
    }

    private GroupBox BuildVirtualPanelUi()
    {
        ClientSize = new Size(ClientSize.Width, ClientSize.Height + 130);

        var group = new GroupBox
        {
            Text = "タッチパネルの代わり（開発用。Tab5 の操作ボタンと同じ行をアプリの中で送ります）",
            Dock = DockStyle.Top,
            Padding = new Padding(10, 6, 10, 8),
            ForeColor = Color.DarkBlue
        };
        var table = new TableLayoutPanel
        {
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 2
        };

        var commands = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Fill, WrapContents = true, Margin = new Padding(0, 2, 0, 4) };
        _virtualCommandComboBox.DropDownStyle = ComboBoxStyle.DropDownList;
        _virtualCommandComboBox.Width = 300;
        _virtualCommandComboBox.Margin = new Padding(0, 6, 8, 0);
        _virtualCommandComboBox.FormattingEnabled = true;
        _virtualCommandComboBox.Format += (_, e) =>
        {
            if (e.ListItem is As100201PanelCommand command) e.Value = command.DisplayName;
        };
        foreach (var command in As100201VirtualPanelLink.AllCommands)
            _virtualCommandComboBox.Items.Add(command);
        _virtualCommandComboBox.SelectedIndex = 0;
        commands.Controls.Add(_virtualCommandComboBox);
        // スペーサーのときだけ使う: 外した厚さとその表示との差、入れた厚さとその表示との差(μm)。パネルの 3〜6 画面目の代わり
        // (版 22。版 20・21 は外した差なし、版 15〜19 は差なし、版 14 までは厚さと差)。
        var removed = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 80, Margin = new Padding(0, 6, 4, 0) };
        var thickness = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 80, Margin = new Padding(0, 6, 4, 0) };
        var difference = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 60, Margin = new Padding(0, 6, 8, 0) };
        var removedDifference = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 60, Margin = new Padding(0, 6, 8, 0) };
        foreach (string t in As100201SpacerCatalog.Thicknesses)
        {
            removed.Items.Add(t);
            thickness.Items.Add(t);
        }
        foreach (string d in As100201SpacerCatalog.Differences)
        {
            difference.Items.Add(d);
            removedDifference.Items.Add(d);
        }
        removed.SelectedItem = thickness.SelectedItem = As100201SpacerCatalog.DefaultThickness;
        difference.SelectedItem = removedDifference.SelectedItem = As100201PanelCommand.NotMeasured;
        void UpdateSpacerInputs() => removed.Enabled = removedDifference.Enabled = thickness.Enabled = difference.Enabled =
            _virtualCommandComboBox.SelectedItem is As100201PanelCommand { Operation: As100201Operation.SpacerP or As100201Operation.SpacerR };
        _virtualCommandComboBox.SelectedIndexChanged += (_, _) => UpdateSpacerInputs();
        UpdateSpacerInputs();
        commands.Controls.Add(new Label { AutoSize = true, Text = "外した", Margin = new Padding(0, 10, 2, 0), ForeColor = SystemColors.ControlText });
        commands.Controls.Add(removed);
        commands.Controls.Add(new Label { AutoSize = true, Text = "差μm", Margin = new Padding(0, 10, 2, 0), ForeColor = SystemColors.ControlText });
        commands.Controls.Add(removedDifference);
        commands.Controls.Add(new Label { AutoSize = true, Text = "入れた", Margin = new Padding(0, 10, 2, 0), ForeColor = SystemColors.ControlText });
        commands.Controls.Add(thickness);
        commands.Controls.Add(new Label { AutoSize = true, Text = "差μm", Margin = new Padding(0, 10, 2, 0), ForeColor = SystemColors.ControlText });
        commands.Controls.Add(difference);
        commands.Controls.Add(VirtualButton("送る", () =>
        {
            if (_virtualCommandComboBox.SelectedItem is not As100201PanelCommand selected) return;
            // 2026-12-03: タッチパネルと同じく、向きと厚さが合わなければ送らない(パネルは警告の画面で選び直させる)。
            if (selected.Operation is As100201Operation.SpacerP or As100201Operation.SpacerR &&
                !As100201SpacerCatalog.DirectionMatches(selected.Direction == "上げる", (string)thickness.SelectedItem!, (string)removed.SelectedItem!))
            {
                AppendLog($"代わりのパネル：向きと厚さが合いません（{selected.Direction}・{removed.SelectedItem}→{thickness.SelectedItem}）。" +
                          "上げる＝厚いものを入れる、下げる＝薄いものを入れる。送りません。");
                return;
            }
            PressVirtualPanel(As100201VirtualPanelLink.WithSpacer(selected, (string)thickness.SelectedItem!, (string)removed.SelectedItem!,
                    (string)difference.SelectedItem!, (string)removedDifference.SelectedItem!));
        }));
        // よく使うものはボタンにも出す(版 6: 1 画面目の PC 位相1・CR 位相1・バルブを動かす、ノズルの画面の測り直す)。
        foreach (string line in new[] { "PHASE:PC1", "PHASE:CR1", "VALVE", "REMEASURE", "ACT:MAG", "DONE", "UNDO" })
        {
            var command = As100201PanelCommand.Parse(line);
            commands.Controls.Add(VirtualButton(command.DisplayName, () => PressVirtualPanel(command)));
        }

        var faults = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Fill, WrapContents = true, Margin = new Padding(0, 0, 0, 0) };
        var paused = new CheckBox { AutoSize = true, Text = "定期応答を止める（固まった状態）", Margin = new Padding(0, 4, 16, 0), ForeColor = SystemColors.ControlText };
        paused.CheckedChanged += (_, _) =>
        {
            if (_virtualPanel is null) return;
            _virtualPanel.FramesPaused = paused.Checked;
            AppendLog(paused.Checked ? "代わりのパネル：定期応答を止めました。" : "代わりのパネル：定期応答を再開しました。");
        };
        var unplugged = new CheckBox { AutoSize = true, Text = "USB を抜いた状態", Margin = new Padding(0, 4, 16, 0), ForeColor = SystemColors.ControlText };
        unplugged.CheckedChanged += (_, _) =>
        {
            if (_virtualPanel is null) return;
            AppendLog(unplugged.Checked ? "代わりのパネル：USB を抜いた状態にしました。" : "代わりのパネル：USB を差し直しました（自動の再接続を待ちます）。");
            _virtualPanel.Unplugged = unplugged.Checked;
        };
        // パネルの画面の位置(版 4・6)。選ぶと HOME / SELECT / NOZZLE:P / NOZZLE:R を送る。
        faults.Controls.Add(new Label { AutoSize = true, Text = "パネルの画面", Margin = new Padding(0, 8, 4, 0), ForeColor = SystemColors.ControlText });
        var screen = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 210, Margin = new Padding(0, 4, 16, 0) };
        (string Line, string Text)[] screens =
        [
            (As100201PanelProtocol.HomeLine, "1 画面目（HOME）"),
            (As100201PanelProtocol.SelectingLine, "選んでいる途中（SELECT）"),
            (As100201PanelProtocol.NozzlePLine, "ノズル P 側を合わせている"),
            (As100201PanelProtocol.NozzleRLine, "ノズル R 側を合わせている"),
            (As100201PanelProtocol.TapLine, "ちょんちょんで減磁している")   // 版 11
        ];
        foreach (var s in screens) screen.Items.Add(s.Text);
        screen.SelectedIndex = 0;
        screen.SelectedIndexChanged += (_, _) =>
        {
            if (_virtualPanel is null || screen.SelectedIndex < 0) return;
            if (!_virtualPanel.Press(screens[screen.SelectedIndex].Line)) AppendLog("代わりのパネルは接続されていないため送れません。");
        };
        faults.Controls.Add(screen);
        // Tab5 の 1 画面目の「測定中に動かした」の代わり。入れると次に送る操作 1 件に :MOVED を付け、送ったら外す。
        _virtualMovedCheckBox.AutoSize = true;
        _virtualMovedCheckBox.Text = "測定中に動かした（次の操作 1 件）";
        _virtualMovedCheckBox.Margin = new Padding(0, 4, 16, 0);
        _virtualMovedCheckBox.ForeColor = SystemColors.ControlText;
        faults.Controls.Add(_virtualMovedCheckBox);
        _virtualLastLabel.AutoSize = true;
        _virtualLastLabel.Margin = new Padding(0, 5, 16, 0);
        _virtualLastLabel.Text = "直前の記録：（まだありません）";
        _virtualLastLabel.ForeColor = SystemColors.ControlText;
        faults.Controls.Add(_virtualLastLabel);
        _virtualReplyLabel.AutoSize = true;
        _virtualReplyLabel.Margin = new Padding(0, 5, 0, 0);
        _virtualReplyLabel.Text = "パネルへの返事：（まだありません）";
        _virtualReplyLabel.ForeColor = SystemColors.ControlText;
        faults.Controls.Add(paused);
        faults.Controls.Add(unplugged);
        faults.Controls.Add(_virtualReplyLabel);

        table.Controls.Add(commands, 0, 0);
        table.Controls.Add(faults, 0, 1);
        group.Controls.Add(table);
        void FitGroup() => group.Height = table.Height + group.Padding.Vertical + 22;
        table.SizeChanged += (_, _) => FitGroup();
        FitGroup();
        return group;
    }

    private static Button VirtualButton(string text, Action action)
    {
        var button = new Button
        {
            AutoSize = true,
            MinimumSize = new Size(90, 34),
            Text = text,
            Margin = new Padding(0, 0, 8, 0),
            ForeColor = SystemColors.ControlText
        };
        button.Click += (_, _) => action();
        return button;
    }

    private void PressVirtualPanel(As100201PanelCommand command)
    {
        if (_virtualPanel is null) return;
        bool moved = command.Kind == As100201PanelCommandKind.Operation && !command.Moved && _virtualMovedCheckBox.Checked;
        if (moved) command = As100201PanelCommand.Parse(command.Line + As100201PanelCommand.MovedSuffix);
        AppendLog($"代わりのパネル：{command.DisplayName}（{command.Line}）を送ります。");
        if (!_virtualPanel.Press(command.Line))
            AppendLog("代わりのパネルは接続されていないため送れません（接続確認・再接続を待ってください）。");
        else if (moved) _virtualMovedCheckBox.Checked = false;
    }

    private void VirtualPanelLineSent(string line)
    {
        PostToUi(() =>
        {
            // 今の状態(版 6)は 1 秒ごとに届くので、ログにも返事の欄にも出さない。
            if (line.StartsWith(As100201PanelProtocol.StatePrefix, StringComparison.Ordinal)) return;
            // ノズルの確認の済み(版 10)も 1 秒ごとに届く。代わりのパネルは確認の画面を持たないので出さない。
            if (line.StartsWith(As100201PanelProtocol.NozzleCheckPrefix, StringComparison.Ordinal)) return;
            // 次の操作の指示(版 25)も 1 秒ごとに届く。変わったときは PC のログに「次の操作の指示：」で出るので、ここでは出さない。
            if (line.StartsWith(As100201PanelProtocol.AdvicePrefix, StringComparison.Ordinal)) return;
            if (line.StartsWith(As100201PanelProtocol.LastPrefix, StringComparison.Ordinal))
            {
                // 直前の記録は 1 秒ごとに届くので、ログには出さず、変わったときだけ表示を書き換える。
                if (line == _virtualLastLine) return;
                _virtualLastLine = line;
                string body = line[As100201PanelProtocol.LastPrefix.Length..];
                _virtualLastLabel.Text = "直前の記録：" + (body.Length == 0 ? "取り消せるものなし"
                    : body.StartsWith("M:", StringComparison.Ordinal) ? "測定 " + body[2..]
                    : body.StartsWith("X:", StringComparison.Ordinal) ? "取消できない（" + body[2..] + "）" : "操作 " + body[2..]);
                return;
            }
            _virtualReplyLabel.Text = "パネルへの返事：" + line;
            _virtualReplyLabel.ForeColor = line.StartsWith("ACK:", StringComparison.Ordinal) ? Color.DarkGreen : Color.DarkRed;
            AppendLog("タッチパネルへの返事：" + line);
        });
    }
}
