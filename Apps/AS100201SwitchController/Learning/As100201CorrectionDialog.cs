using PSCAutomation.Wrappers.Common;

namespace PSCAutomation.Apps.AS100201SwitchController;

// 記録の訂正の窓(2026-12-03 人の選択。SPEC_調整操作の記録.md「記録の訂正の画面」)。
// 今の番号の操作・測定の一覧から行を選び、「厚さを直す」「押し忘れを足す」「測定を使わない」「この訂正を取り消す」を押す。
// 直した内容は 訂正.csv に書く(台帳は直さない)。Tab5 の操作は開いている間も記録されるので、「読み直す」で一覧を作り直す。
internal sealed class As100201CorrectionDialog : Form
{
    private readonly Func<IReadOnlyList<As100201LedgerRow>> _readLedger;
    private readonly As100201CorrectionFile _file;
    private readonly string _serial;
    private readonly Func<DateTime> _clock;
    private readonly Action<string> _log;
    private readonly ListView _list = new();
    private readonly Button _thicknessButton = new();
    private readonly Button _missedButton = new();
    private readonly Button _unusedButton = new();
    private readonly Button _cancelButton = new();
    private readonly Button _reloadButton = new();
    private readonly Button _closeButton = new();
    private readonly Label _messageLabel = new();
    private List<As100201CorrectionItem> _items = [];
    private IReadOnlyList<As100201CorrectionRow> _corrections = [];
    // 選んでいる行(一覧の SelectedIndexChanged で覚える。窓の取っ手ができる前でも選べるよう、ここで持つ)。
    private int _selectedIndex = -1;

    public As100201CorrectionDialog(string serial, Func<IReadOnlyList<As100201LedgerRow>> readLedger, As100201CorrectionFile file,
        Func<DateTime> clock, Action<string> log)
    {
        _serial = serial;
        _readLedger = readLedger;
        _file = file;
        _clock = clock;
        _log = log;

        Text = $"記録の訂正　{serial}";
        Font = new Font(Font.FontFamily, 11);
        StartPosition = FormStartPosition.CenterParent;
        MinimizeBox = false;
        ShowInTaskbar = false;
        Size = new Size(1000, 720);
        MinimumSize = new Size(800, 500);

        var title = new Label
        {
            Dock = DockStyle.Top,
            AutoSize = false,
            Height = 56,
            Padding = new Padding(10, 6, 10, 0),
            Font = new Font(Font.FontFamily, 12, FontStyle.Bold),
            Text = $"{serial} の操作と測定（古い順）。直す行を選んで、下のボタンを押してください。\r\n" +
                   "直した内容は 訂正.csv に残ります（台帳は変わりません）。直前の 1 件なら Tab5 の「取消」でも取り消せます。"
        };

        _list.Dock = DockStyle.Fill;
        _list.View = View.Details;
        _list.FullRowSelect = true;
        _list.MultiSelect = false;
        _list.HideSelection = false;
        _list.GridLines = true;
        _list.Font = new Font(Font.FontFamily, 12);
        _list.Columns.Add("時刻", 110);
        _list.Columns.Add("何をしたか", 480);
        _list.Columns.Add("訂正", 360);
        _list.SelectedIndexChanged += (_, _) =>
        {
            _selectedIndex = _list.SelectedIndices.Count == 1 ? _list.SelectedIndices[0] : -1;
            UpdateButtons();
        };

        var buttons = new FlowLayoutPanel
        {
            Dock = DockStyle.Bottom,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Padding = new Padding(6, 6, 6, 2)
        };
        Configure(_thicknessButton, "厚さを直す", FixThickness);
        Configure(_missedButton, "この後に押し忘れを足す", AddMissed);
        Configure(_unusedButton, "測定を使わない", MarkUnused);
        Configure(_cancelButton, "この訂正を取り消す", CancelCorrection);
        Configure(_reloadButton, "読み直す", () => Reload());
        Configure(_closeButton, "閉じる", Close);
        buttons.Controls.AddRange([_thicknessButton, _missedButton, _unusedButton, _cancelButton, _reloadButton, _closeButton]);

        _messageLabel.Dock = DockStyle.Bottom;
        _messageLabel.AutoSize = false;
        _messageLabel.Height = 48;
        _messageLabel.Padding = new Padding(10, 4, 10, 4);

        Controls.Add(_list);
        Controls.Add(title);
        Controls.Add(_messageLabel);
        Controls.Add(buttons);
        CancelButton = _closeButton;
        Load += (_, _) => Reload();
    }

    // 一覧に出している行(互換テストで中身を見るため)。
    internal IReadOnlyList<As100201CorrectionItem> Items => _items;

    // 一覧の行を選ぶ(互換テスト用)。
    internal void Select(int index)
    {
        SelectRow(index);
    }

    internal bool ThicknessEnabled => _thicknessButton.Enabled;
    internal bool MissedEnabled => _missedButton.Enabled;
    internal bool UnusedEnabled => _unusedButton.Enabled;
    internal bool CancelEnabled => _cancelButton.Enabled;
    internal string Message => _messageLabel.Text;

    private As100201CorrectionItem? Selected => _selectedIndex >= 0 && _selectedIndex < _items.Count ? _items[_selectedIndex] : null;

    private void SelectRow(int index)
    {
        _list.SelectedIndices.Clear();
        _selectedIndex = index >= 0 && index < _list.Items.Count ? index : -1;
        if (_selectedIndex >= 0)
        {
            _list.Items[_selectedIndex].Selected = true;
            _list.EnsureVisible(_selectedIndex);
        }
        UpdateButtons();
    }

    // 台帳と 訂正.csv を読み直して一覧を作り直す。読めなければ一覧を空にして理由を出す。
    internal bool Reload()
    {
        int selected = _selectedIndex;
        try
        {
            var ledger = _readLedger();
            _corrections = _file.ReadRows();
            _items = As100201CorrectionList.Build(ledger, _corrections, _serial);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _items = [];
            _corrections = [];
            _selectedIndex = -1;
            FillList();
            ShowMessage("台帳か 訂正.csv を読めません：" + ex.Message, error: true);
            return false;
        }
        FillList();
        if (selected >= 0 && selected < _list.Items.Count) SelectRow(selected);
        else
        {
            _selectedIndex = -1;
            if (_list.Items.Count > 0) _list.EnsureVisible(_list.Items.Count - 1);
        }
        ShowMessage(_items.Count == 0 ? "この番号の操作・測定の記録はまだありません。" : "", error: false);
        UpdateButtons();
        return true;
    }

    private void FillList()
    {
        _list.BeginUpdate();
        _list.Items.Clear();
        foreach (var item in _items)
        {
            var line = new ListViewItem([item.TimeText, item.WhatText, item.CorrectionText]);
            if (item.Undone) line.ForeColor = Color.Gray;
            else if (item.Missed is not null || item.ThicknessFix is not null || item.Unused is not null) line.ForeColor = Color.MediumBlue;
            _list.Items.Add(line);
        }
        _list.EndUpdate();
        UpdateButtons();
    }

    private void UpdateButtons()
    {
        var item = Selected;
        _thicknessButton.Enabled = item is { CanFixThickness: true };
        _missedButton.Enabled = item is { CanAddMissed: true };
        _unusedButton.Enabled = item is { CanMarkUnused: true };
        // 版 26: 波形異常の行を選んだら、同じボタンで印を消す(押し間違い用)。
        _unusedButton.Text = item is { IsWaveBad: true } ? "波形異常の印を消す" : "測定を使わない";
        _cancelButton.Enabled = item?.Cancellable is not null;
    }

    private void FixThickness()
    {
        if (Selected is not { CanFixThickness: true, Row: As100201LedgerRow row } item) return;
        if (As100201CorrectionInput.AskThickness(this, row, item.RemovedThickness, item.Thickness) is not (string removed, string inserted)) return;
        if (removed == item.RemovedThickness && inserted == item.Thickness)
        {
            ShowMessage("厚さは変わっていないので、記録しませんでした。", error: false);
            return;
        }
        Append(As100201CorrectionList.ThicknessCorrection(NextTime(), row, removed, inserted));
    }

    private void AddMissed()
    {
        if (Selected is not { CanAddMissed: true, Row: As100201LedgerRow row }) return;
        if (As100201CorrectionInput.AskMissed(this, row) is not As100201MissedChoice choice) return;
        Append(As100201CorrectionList.MissedCorrection(NextTime(), row, choice.Operation, choice.Degree, choice.Direction, choice.Removed, choice.Inserted));
    }

    private void MarkUnused()
    {
        if (Selected is not { CanMarkUnused: true, Row: As100201LedgerRow row }) return;
        Append(As100201CorrectionList.UnusedCorrection(NextTime(), row));
    }

    private void CancelCorrection()
    {
        if (Selected?.Cancellable is not As100201CorrectionRow correction) return;
        Append(As100201CorrectionRow.CancelOf(NextTime(), correction));
    }

    private DateTime NextTime() => As100201CorrectionRow.NextTime(_clock(), _corrections);

    // 訂正.csv に 1 行書いて、一覧を作り直す。書けなければ知らせる(台帳の記録・測定は止めない)。
    internal bool Append(As100201CorrectionRow row)
    {
        try
        {
            _file.Append(row);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            string text = "訂正.csv に書けません。Excel で開いていれば閉じてから、もう一度押してください。\r\n" + ex.Message;
            _log("記録の訂正：" + text.Replace("\r\n", " "));
            ShowMessage(text, error: true);
            ErrorNotification.Show(this, text, "記録の訂正", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return false;
        }
        string what = row.Kind switch
        {
            As100201CorrectionKind.Thickness => $"{Hms(row.TargetTime)} {row.Operation} の厚さを 外した {row.RemovedThickness} → 入れた {row.Thickness} に直しました",
            As100201CorrectionKind.Missed => $"{Hms(row.TargetTime)} の後に押し忘れ「{As100201CorrectionList.DescribeMissed(row)}」を足しました",
            As100201CorrectionKind.Unused when row.TargetOperation == As100201PanelCommand.WaveBadText => $"{Hms(row.TargetTime)} の波形異常の印を消しました",   // 版 26
            As100201CorrectionKind.Unused => $"{Hms(row.TargetTime)} の測定を使わないことにしました",
            _ => "訂正を取り消しました（" + row.Note + "）"
        };
        _log($"記録の訂正（{_serial}）：{what}。");
        Reload();
        ShowMessage(what + "。", error: false);
        return true;
    }

    private void ShowMessage(string text, bool error)
    {
        _messageLabel.Text = text;
        _messageLabel.ForeColor = error ? Color.DarkRed : Color.DarkGreen;
    }

    private static string Hms(DateTime time) => time.ToString("HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture);

    private static void Configure(Button button, string text, Action action)
    {
        button.AutoSize = true;
        button.MinimumSize = new Size(130, 44);
        button.Text = text;
        button.Margin = new Padding(4);
        button.Click += (_, _) => action();
    }
}

// 押し忘れで足す操作の選んだ中身。
internal sealed record As100201MissedChoice(string Operation, string Degree, string Direction, string Removed, string Inserted);

// 厚さ・押し忘れの中身を選ぶ小さな窓。文字は書かせず、ボタンと一覧から選ぶだけにする。
internal static class As100201CorrectionInput
{
    // 厚さを選び直す。外した厚さ・入れた厚さ(初めは今の値)。キャンセルなら null。向きと合わなければ警告して選び直させる。
    public static (string Removed, string Inserted)? AskThickness(IWin32Window owner, As100201LedgerRow row, string removed, string inserted)
    {
        using var form = NewForm($"厚さを直す　{row.Time:HH:mm:ss} {row.Operation} {row.Direction}");
        var removedList = ThicknessList(removed.Length > 0 ? removed : As100201SpacerCatalog.DefaultThickness);
        var insertedList = ThicknessList(inserted.Length > 0 ? inserted : As100201SpacerCatalog.DefaultThickness);
        var table = TwoLists(removedList, insertedList);
        table.Dock = DockStyle.Fill;
        AddOkCancel(form, () =>
        {
            string r = (string)removedList.SelectedItem!, i = (string)insertedList.SelectedItem!;
            if (As100201CorrectionList.ThicknessProblem(row.Direction, r, i) is string problem)
            {
                ErrorNotification.Show(form, problem, "厚さを直す", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return false;
            }
            return true;
        });
        form.Controls.Add(table);
        table.BringToFront();
        if (form.ShowDialog(owner) != DialogResult.OK) return null;
        return ((string)removedList.SelectedItem!, (string)insertedList.SelectedItem!);
    }

    // 押し忘れた操作を選ぶ。キャンセルなら null。
    public static As100201MissedChoice? AskMissed(IWin32Window owner, As100201LedgerRow after)
    {
        using var form = NewForm($"押し忘れを足す　{after.Time:HH:mm:ss} {As100201CorrectionList.Describe(after)} の後");
        var choices = new (string Label, string Operation, string Degree)[]
        {
            ("着磁", As100201CorrectionList.Magnetize, ""),
            ("減磁 しっかり", As100201CorrectionList.Demagnetize, As100201CorrectionList.DemagFull),
            ("減磁 ちょんちょん", As100201CorrectionList.Demagnetize, As100201CorrectionList.DemagTap),
            ("スペーサー P", As100201CorrectionList.SpacerP, ""),
            ("スペーサー R", As100201CorrectionList.SpacerR, "")
        };
        var operationRow = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, Padding = new Padding(8) };
        var operationButtons = choices.Select(c => new RadioButton
        {
            Text = c.Label, AutoSize = false, Size = new Size(170, 46), Appearance = Appearance.Button,
            TextAlign = ContentAlignment.MiddleCenter, Margin = new Padding(4)
        }).ToArray();
        operationRow.Controls.Add(new Label { Text = "したこと：", AutoSize = true, Margin = new Padding(0, 14, 4, 0) });
        operationRow.Controls.AddRange(operationButtons);

        var directionRow = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, Padding = new Padding(8, 0, 8, 0) };
        var up = new RadioButton { Text = "上げる", AutoSize = false, Size = new Size(140, 42), Appearance = Appearance.Button, TextAlign = ContentAlignment.MiddleCenter };
        var down = new RadioButton { Text = "下げる", AutoSize = false, Size = new Size(140, 42), Appearance = Appearance.Button, TextAlign = ContentAlignment.MiddleCenter };
        directionRow.Controls.Add(new Label { Text = "スペーサーの向き：", AutoSize = true, Margin = new Padding(0, 12, 4, 0) });
        directionRow.Controls.AddRange([up, down]);

        var removedList = ThicknessList(As100201SpacerCatalog.DefaultThickness);
        var insertedList = ThicknessList(As100201SpacerCatalog.DefaultThickness);
        var lists = TwoLists(removedList, insertedList);
        lists.Dock = DockStyle.Fill;

        void UpdateSpacer()
        {
            int index = Array.FindIndex(operationButtons, b => b.Checked);
            bool spacer = index >= 0 && As100201CorrectionList.IsSpacer(choices[index].Operation);
            directionRow.Enabled = spacer;
            lists.Enabled = spacer;
        }
        foreach (var button in operationButtons) button.CheckedChanged += (_, _) => UpdateSpacer();
        UpdateSpacer();

        As100201MissedChoice? result = null;
        AddOkCancel(form, () =>
        {
            int index = Array.FindIndex(operationButtons, b => b.Checked);
            if (index < 0)
            {
                ErrorNotification.Show(form, "したことを選んでください。", "押し忘れを足す", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return false;
            }
            var choice = choices[index];
            if (!As100201CorrectionList.IsSpacer(choice.Operation))
            {
                result = new As100201MissedChoice(choice.Operation, choice.Degree, "", "", "");
                return true;
            }
            if (!up.Checked && !down.Checked)
            {
                ErrorNotification.Show(form, "スペーサーの向き（上げる / 下げる）を選んでください。", "押し忘れを足す", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return false;
            }
            string direction = up.Checked ? As100201CorrectionList.Up : As100201CorrectionList.Down;
            string r = (string)removedList.SelectedItem!, i = (string)insertedList.SelectedItem!;
            if (As100201CorrectionList.ThicknessProblem(direction, r, i) is string problem)
            {
                ErrorNotification.Show(form, problem, "押し忘れを足す", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return false;
            }
            result = new As100201MissedChoice(choice.Operation, "", direction, r, i);
            return true;
        });
        form.Controls.Add(lists);
        form.Controls.Add(directionRow);
        form.Controls.Add(operationRow);
        lists.BringToFront();
        return form.ShowDialog(owner) == DialogResult.OK ? result : null;
    }

    private static Form NewForm(string title) => new()
    {
        Text = title,
        Font = new Font(SystemFonts.MessageBoxFont?.FontFamily ?? FontFamily.GenericSansSerif, 12),
        StartPosition = FormStartPosition.CenterParent,
        MinimizeBox = false,
        MaximizeBox = false,
        ShowInTaskbar = false,
        Size = new Size(1000, 640)
    };

    private static ListBox ThicknessList(string selected)
    {
        var list = new ListBox { Dock = DockStyle.Fill, Font = new Font(FontFamily.GenericMonospace, 14), IntegralHeight = false };
        foreach (string thickness in As100201SpacerCatalog.Thicknesses) list.Items.Add(thickness);
        int index = list.Items.IndexOf(selected);
        list.SelectedIndex = index >= 0 ? index : list.Items.IndexOf(As100201SpacerCatalog.DefaultThickness);
        return list;
    }

    private static TableLayoutPanel TwoLists(ListBox removed, ListBox inserted)
    {
        var table = new TableLayoutPanel { ColumnCount = 2, RowCount = 2, Padding = new Padding(8) };
        table.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        table.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        table.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        table.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        table.Controls.Add(new Label { Text = "外した厚さ", AutoSize = true, BackColor = Color.Khaki, Padding = new Padding(6, 2, 6, 2) }, 0, 0);
        table.Controls.Add(new Label { Text = "入れた厚さ", AutoSize = true, BackColor = Color.LightSkyBlue, Padding = new Padding(6, 2, 6, 2) }, 1, 0);
        table.Controls.Add(removed, 0, 1);
        table.Controls.Add(inserted, 1, 1);
        return table;
    }

    // 下に「記録する」「やめる」。validate が false なら閉じない。
    private static void AddOkCancel(Form form, Func<bool> validate)
    {
        var row = new FlowLayoutPanel { Dock = DockStyle.Bottom, AutoSize = true, FlowDirection = FlowDirection.RightToLeft, Padding = new Padding(8) };
        var cancel = new Button { Text = "やめる", AutoSize = true, MinimumSize = new Size(130, 46), DialogResult = DialogResult.Cancel };
        var ok = new Button { Text = "記録する", AutoSize = true, MinimumSize = new Size(160, 46) };
        ok.Click += (_, _) =>
        {
            if (!validate()) return;
            form.DialogResult = DialogResult.OK;
            form.Close();
        };
        row.Controls.AddRange([cancel, ok]);
        form.Controls.Add(row);
        form.CancelButton = cancel;
    }
}
