namespace PSCAutomation.Apps.AS100201SwitchController;

// 学習の結果の置き場(2026-12-04 人の選択)。学習データの直下は作業の記録(台帳・訂正・番号のフォルダー)だけにし、
// アプリが記録から作るもの(指示.csv・指示の元.csv)は 学習データ\学習の結果\ に置く。
// 人が見てよいもの(学習の結果)と、Excel で保存してはいけないもの(台帳)を分け、台帳を間違って開くことを減らすため。
internal static class As100201LearningResults
{
    public const string FolderName = "学習の結果";

    public static readonly string[] FileNames = [As100201AdviceLog.FileName, As100201AdviceHistory.CacheFileName];

    public static string Folder(string saveDirectory) => Path.Combine(saveDirectory, FolderName);

    public static string PathOf(string saveDirectory, string fileName) => Path.Combine(Folder(saveDirectory), fileName);

    // 前の置き場(学習データの直下)にある 指示.csv・指示の元.csv を 学習の結果 へ移す(起動のとき)。
    // 移した先に同じ名前があれば移さず、そのまま残す(どちらかを消すことはしない)。移せなければ理由を返すだけにする
    // (指示の元.csv は無くても作り直せる。指示.csv は新しい置き場に書き始める)。返すのはログに出す文。
    public static IReadOnlyList<string> MoveOldFiles(string saveDirectory)
    {
        var messages = new List<string>();
        foreach (string name in FileNames)
        {
            string from = Path.Combine(saveDirectory, name);
            if (!File.Exists(from)) continue;
            string to = PathOf(saveDirectory, name);
            if (File.Exists(to))
            {
                messages.Add($"{name} が学習データの直下と {FolderName} の両方にあります。直下のものは使わずに残します：{from}");
                continue;
            }
            try
            {
                Directory.CreateDirectory(Folder(saveDirectory));
                File.Move(from, to);
                messages.Add($"{name} を {FolderName} のフォルダーへ移しました：{to}");
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                messages.Add($"{name} を {FolderName} へ移せません（Excel で開いているなど）。直下のものは使わずに残します：{ex.Message}");
            }
        }
        return messages;
    }
}
