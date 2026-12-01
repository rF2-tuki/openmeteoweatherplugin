using System.Globalization;
using System.IO.Compression;
using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Net.Http;
using System.Runtime.InteropServices;

namespace RFactor2WeatherTool;

public sealed class MainForm : Form
{
    private readonly DateTimePicker datePicker = new();
    private readonly TextBox userDataFolderTextBox = new();
    private readonly TextBox latitudeTextBox = new();
    private readonly TextBox longitudeTextBox = new();
    private readonly TextBox raceStartTimeTextBox = new();
    private readonly TextBox rainMmHTextBox = new();
    private readonly ComboBox timeScaleComboBox = new();
    private readonly ComboBox qualifyDayComboBox = new();
    private readonly ComboBox warmupDayComboBox = new();
    private readonly ComboBox raceDayComboBox = new();
    private readonly TextBox updateIntervalTextBox = new();
    private readonly CheckBox logEnabledCheckBox = new();
    private readonly CheckBox closeAfterRunCheckBox = new();
    private readonly Button manualRunButton = new();
    private readonly Button randomRunButton = new();
    private readonly Button randomYearRunButton = new();
    private readonly Button gdbDateRunButton = new();
    private readonly Button gdbYearRandomRunButton = new();
    private readonly HashSet<string> generatedCsvFiles = new(StringComparer.OrdinalIgnoreCase);
    private DateTime? gdbRaceDate;
    // コースのGDBから取得した開始時刻 (各セッション対応キーのみ)。
    // セッション開始時刻の第二の参照先 (プロフィールJSONの次)。
    private string? gdbTestDayStartTime;
    private string? gdbPracticeStartTime;
    private string? gdbQualifyStartTime;
    private string? gdbWarmupStartTime;
    // プロフィールJSONの Practice1StartingTime /
    // QualifyingStartingTime / WarmupStartingTime (0:00からの分) から
    // 取得した開始時刻。セッション開始時刻の第一の参照先。
    private string? jsonPracticeStartTime;
    private string? jsonQualifyStartTime;
    private string? jsonWarmupStartTime;
    // 使用中MODの rFm (Installed\rFm のMAS内) から取得した開始時刻。
    // セッション開始時刻の第三の参照先 (JSON → GDB → rFm の順)。
    private string? rfmTestDayStartTime;
    private string? rfmPracticeStartTime;
    private string? rfmQualifyStartTime;
    private string? rfmWarmupStartTime;
    private int datasetUtcOffsetSeconds;

    // UI言語: ini [Settings] Language=en で英語、未指定/ja で日本語。
    // 起動時に1回だけ読む。
    private static bool? englishUiCache;
    private static bool EnglishUi
    {
        get
        {
            if (englishUiCache == null)
            {
                englishUiCache = string.Equals(
                    LoadIniSetting("Language", "ja").Trim(),
                    "en", StringComparison.OrdinalIgnoreCase);
            }
            return englishUiCache.Value;
        }
    }

    // UI表示文字列の言語切り替え用ヘルパー。
    // (WeatherCsvReader からも使うため internal)
    internal static string L(string ja, string en) => EnglishUi ? en : ja;

    // 起動引数でモードが指定されたときの無人実行 (Luaプラグイン、
    // コマンドプロンプト、他のアプリからの起動用)。フォーム表示直後
    // に対応するボタンを押したときと同じ一括処理を自動実行し、成功
    // 時は完了ダイアログを出さずにそのまま終了する。
    //   --manual           手動 (日付ピッカーの日付、または --date)
    //   --random           ランダム
    //   --random-year      年だけランダム
    //   --gdb              GDBから
    //   --gdb-year-random  GDBから (年はランダム)
    //   --date=yyyy-MM-dd  手動/年だけランダムの基準日 (--date 単独
    //                      でも手動モードになる)
    // "/" 始まりでも可。モード指定が複数あれば最初のものを採用する。
    private readonly RunMode? autoRunMode;
    private readonly DateTime? autoRunDate;
    private readonly string? autoRunDateError;
    private bool autoRunStarted;

    // Open-Meteoアーカイブの制約で指定できる最も新しい日 (今日の4日前)。
    // カレンダーの「今日」を押したときの飛び先として使う。
    private readonly DateTime latestAllowedDate =
        DateTime.Today.AddDays(-4).Date;

    private static readonly Random Random = new();
    private static readonly HttpClient HttpClient = new();

    public MainForm(string[]? args = null)
    {
        (autoRunMode, autoRunDate, autoRunDateError) = ParseAutoRunArgs(args);

        // iniファイル名の変更 (WeatherBridge.ini -> rF2OpenMeteoweather.ini)
        // に伴う設定の引き継ぎ。新iniが無く旧iniがある場合だけコピーし、
        // RainMmHForFullScale は新セクション名にも書き直す。
        MigrateLegacyIniIfNeeded();

        Text = "rF2OpenMeteosender";
        StartPosition = FormStartPosition.CenterScreen;
        // ウィンドウサイズは固定。クライアント領域は全行・全列が収まる大きさにする
        // (列: ラベル140 + 入力列(日付欄130が最大)で幅は Padding込み 318,
        //  行: 入力行 29x9 + ボタン行 (2段) 64 = 325, Padding込みで高さ 357)。
        ClientSize = new Size(360, 473);
        FormBorderStyle = FormBorderStyle.FixedSingle;
        MaximizeBox = false;
        var fixedWindowSize = SizeFromClientSize(ClientSize);
        MinimumSize = fixedWindowSize;
        MaximumSize = fixedWindowSize;

        datePicker.Format = DateTimePickerFormat.Custom;
        datePicker.CustomFormat = "yyyy-MM-dd";
        datePicker.MinDate = latestAllowedDate.AddYears(-10);
        // MaxDate は「今日」にしておく。latestAllowedDate にすると
        // カレンダー下部の「今日」が範囲外で押せなくなるため。
        // 実際に指定できる上限 (4日前) は、ドロップダウンを閉じた
        // 時点とフォーカスが外れた時点でクランプして守る
        // (ClampDatePickerToAllowedRange)。そのため「今日」を押すと
        // 指定できる最も新しい日 (4日前) に飛ぶ。
        datePicker.MaxDate = DateTime.Today;
        datePicker.Value = latestAllowedDate;
        datePicker.Width = 130;
        datePicker.CloseUp += (_, _) => ClampDatePickerToAllowedRange();
        datePicker.Leave += (_, _) => ClampDatePickerToAllowedRange();

        userDataFolderTextBox.PlaceholderText = L("UserData内のフォルダ名", "Folder name inside UserData");
        userDataFolderTextBox.Width = 90;
        userDataFolderTextBox.Text = LoadUserDataFolderName();
        userDataFolderTextBox.Leave += (_, _) => SaveUserDataFolderName();


        latitudeTextBox.Text = "0";
        latitudeTextBox.Width = 90;
        longitudeTextBox.Text = "0";
        longitudeTextBox.Width = 90;

        // 旧バージョンの手動セッション開始時刻キー (PracticeStartTime /
        // QualifyStartTime / WarmupStartTime) は廃止した。既存の
        // rF2OpenMeteoweather.ini に残っていたら削除する (開始時刻は rFm /
        // GDB から取得する方式に移行)。
        DeleteLegacySessionStartKeys();

        // レース開始時刻は [Settings] RaceStartTime に保存され、
        // 起動時に復元される。保存値が不正な形式なら既定の 12:00。
        raceStartTimeTextBox.Text = LoadRaceStartTime();
        raceStartTimeTextBox.Width = 90;
        raceStartTimeTextBox.PlaceholderText = "HH:mm";
        raceStartTimeTextBox.Leave += (_, _) => SaveRaceStartTime();

        timeScaleComboBox.DropDownStyle = ComboBoxStyle.DropDownList;
        timeScaleComboBox.Width = 90;
        timeScaleComboBox.Items.AddRange(new object[] { "x1", "x2", "x3", "x4", "x5", "x10", "x15", "x20", "x25", "x30", "x45", "x60" });
        // Time Scale は [Settings] TimeScale に保存され、起動時に復元される。
        var savedTimeScale = LoadIniSetting("TimeScale", "x1");
        timeScaleComboBox.SelectedItem =
            timeScaleComboBox.Items.Contains(savedTimeScale)
                ? savedTimeScale
                : "x1";
        timeScaleComboBox.SelectedIndexChanged += (_, _) => SaveTimeScale();

        // Qualify / Warmup / Race の各セッションが、CSVの何日目の
        // 天気を使うか。TestDay / Practice は常に初日を使う。
        // 値は rF2OpenMeteoweather.ini の [Settings] QualifyDayOffset /
        // WarmupDayOffset / RaceDayOffset (0=初日, 1=2日目, 2=3日目)。
        // 初期値は Qualify=2日目、Warmup=3日目、Race=3日目。
        ConfigureDayOffsetComboBox(
            qualifyDayComboBox, LoadDayOffset("QualifyDayOffset", 1));
        ConfigureDayOffsetComboBox(
            warmupDayComboBox, LoadDayOffset("WarmupDayOffset", 2));
        ConfigureDayOffsetComboBox(
            raceDayComboBox, LoadDayOffset("RaceDayOffset", 2));

        // ゲーム内天気の更新間隔 (秒)。[Settings] UpdateIntervalSeconds
        // に保存され、dataset_start でも毎回送る。初期値は1秒。
        updateIntervalTextBox.Width = 90;
        updateIntervalTextBox.PlaceholderText = "秒";
        updateIntervalTextBox.Text = LoadUpdateIntervalSeconds().ToString(
            CultureInfo.InvariantCulture);
        updateIntervalTextBox.Leave += (_, _) => SaveUpdateIntervalSeconds();

        // DLL側 rF2OpenMeteoweather.log の出力ON/OFF。
        // 値は [Settings] LogEnabled に保存され、dataset_start でも毎回送る。
        logEnabledCheckBox.Text = L("出力する", "Enable");
        logEnabledCheckBox.AutoSize = true;
        logEnabledCheckBox.Checked = LoadLogEnabled();
        closeAfterRunCheckBox.AutoSize = true;
        closeAfterRunCheckBox.Checked =
            LoadIniSetting("CloseAfterRun", "0") == "1";
        closeAfterRunCheckBox.CheckedChanged +=
            (_, _) => SaveLogAndRaceDaySettings();
        logEnabledCheckBox.CheckedChanged += (_, _) => SaveLogAndRaceDaySettings();

        // CSVの降水量 (mm/h) を rFactor 2 内の雨量100%に換算する基準値。
        // rF2OpenMeteoweather.ini の [rF2OpenMeteoweather] RainMmHForFullScale と連動し、
        // dataset_start でも毎回送るため、ゲーム起動中の変更も次回送信から
        // DLL側に反映される (ini値はDLL起動時の初期値)。
        rainMmHTextBox.Width = 90;
        rainMmHTextBox.PlaceholderText = "mm/h";
        rainMmHTextBox.Text = LoadRainMmHForFullScale().ToString(
            "0.##", CultureInfo.InvariantCulture);
        rainMmHTextBox.Leave += (_, _) => SaveRainMmHForFullScale();


        // 最下段のボタン: 日付の決め方を選んで、そのまま一括処理を実行する。
        // 配置は3列x2行 (下のグリッド配置を参照)。
        ConfigureRunButton(manualRunButton, L("手動", "Manual"));
        manualRunButton.Click += async (_, _) => await RunAllAsync(RunMode.Manual);

        ConfigureRunButton(randomRunButton, L("ランダム", "Random"));
        randomRunButton.Click += async (_, _) => await RunAllAsync(RunMode.Random);

        ConfigureRunButton(randomYearRunButton, L("年だけランダム", "Random year only"));
        randomYearRunButton.Click += async (_, _) => await RunAllAsync(RunMode.RandomYear);

        // GDBの RaceDate の日の天気を取得する。RaceDate は座標取得
        // (GDB特定) の後に判明するため、RunAllAsync 内で解決する。
        ConfigureRunButton(gdbDateRunButton, L("GDBから", "From GDB"));
        gdbDateRunButton.Click += async (_, _) => await RunAllAsync(RunMode.GdbDate);

        // GDBの RaceDate の月日で、年だけランダムにする。
        ConfigureRunButton(gdbYearRandomRunButton, L("GDBから(年はランダム)", "From GDB (random year)"));
        // 3列グリッドの1マス (約94px) に収まるようフォントを小さくする。
        gdbYearRandomRunButton.Font = new Font(
            gdbYearRandomRunButton.Font.FontFamily, 7.5F,
            gdbYearRandomRunButton.Font.Style);
        gdbYearRandomRunButton.Click += async (_, _) => await RunAllAsync(RunMode.GdbDateYearRandom);

        // ランダム実行で日付表示を隠した後、ユーザーが日付欄を操作したら
        // 表示を戻す。ピッカーの値自体はランダム日付には書き換わって
        // いない (ランダム日付はピッカーを経由しない) ため、表示を戻して
        // もランダムで決めた日付が漏れることはない。
        datePicker.Enter += (_, _) => ShowDatePickerDisplay();
        datePicker.MouseDown += (_, _) => ShowDatePickerDisplay();


        var root = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            Padding = new Padding(16),
            ColumnCount = 3,
            RowCount = 14,
        };
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 176));
        root.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        // 説明ラベルを置かない右列は幅0にして、テキストボックス右側の余白をなくす。
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 0));
        for (var i = 0; i < 14; i++) root.RowStyles.Add(new RowStyle(SizeType.Absolute, 29));
        root.RowStyles[13] = new RowStyle(SizeType.Absolute, 64);

        root.Controls.Add(new Label { Text = L("開始日", "Start date"), AutoSize = true, Anchor = AnchorStyles.Left }, 0, 0);
        var datePanel = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Dock = DockStyle.Fill };
        datePanel.Controls.Add(datePicker);
        root.Controls.Add(datePanel, 1, 0);

        root.Controls.Add(new Label { Text = L("UserDataフォルダ名", "UserData folder name"), AutoSize = true, Anchor = AnchorStyles.Left }, 0, 1);
        root.Controls.Add(userDataFolderTextBox, 1, 1);

        root.Controls.Add(new Label { Text = L("緯度", "Latitude"), AutoSize = true, Anchor = AnchorStyles.Left }, 0, 2);
        root.Controls.Add(latitudeTextBox, 1, 2);
        //root.Controls.Add(new Label { Text = "自動取得または手動入力", AutoSize = true, Anchor = AnchorStyles.Left }, 2, 2);

        root.Controls.Add(new Label { Text = L("経度", "Longitude"), AutoSize = true, Anchor = AnchorStyles.Left }, 0, 3);
        root.Controls.Add(longitudeTextBox, 1, 3);

        root.Controls.Add(new Label { Text = L("レース開始時刻", "Race start time"), AutoSize = true, Anchor = AnchorStyles.Left }, 0, 4);
        root.Controls.Add(raceStartTimeTextBox, 1, 4);
        //root.Controls.Add(new Label { Text = "Race開始時刻（外部入力）", AutoSize = true, Anchor = AnchorStyles.Left }, 2, 4);

        root.Controls.Add(new Label { Text = "Time Scale", AutoSize = true, Anchor = AnchorStyles.Left }, 0, 5);
        root.Controls.Add(timeScaleComboBox, 1, 5);
        //root.Controls.Add(new Label { Text = "ゲーム内時間の進行倍率", AutoSize = true, Anchor = AnchorStyles.Left }, 2, 5);

        root.Controls.Add(new Label { Text = L("Qualify開始日", "Qualify start day"), AutoSize = true, Anchor = AnchorStyles.Left }, 0, 6);
        root.Controls.Add(qualifyDayComboBox, 1, 6);

        root.Controls.Add(new Label { Text = L("Warmup開始日", "Warmup start day"), AutoSize = true, Anchor = AnchorStyles.Left }, 0, 7);
        root.Controls.Add(warmupDayComboBox, 1, 7);

        root.Controls.Add(new Label { Text = L("レース開始日", "Race start day"), AutoSize = true, Anchor = AnchorStyles.Left }, 0, 8);
        root.Controls.Add(raceDayComboBox, 1, 8);

        root.Controls.Add(new Label { Text = L("雨量100% (mm/h)", "Rainfall for 100% (mm/h)"), AutoSize = true, Anchor = AnchorStyles.Left }, 0, 9);
        root.Controls.Add(rainMmHTextBox, 1, 9);

        root.Controls.Add(new Label { Text = L("天気更新間隔 (秒)", "Weather update interval (sec)"), AutoSize = true, Anchor = AnchorStyles.Left }, 0, 10);
        root.Controls.Add(updateIntervalTextBox, 1, 10);

        root.Controls.Add(new Label { Text = L("ログ出力", "Log output"), AutoSize = true, Anchor = AnchorStyles.Left }, 0, 11);
        root.Controls.Add(logEnabledCheckBox, 1, 11);

        // ボタンの上の行: 処理終了後にアプリも終了するチェック。
        // 他の行と同じく、文言は左列 (列0) のラベル、チェック
        // ボックスは右列 (列1) に置き、ログ出力のチェックボックスと
        // 横位置を揃える。
        root.Controls.Add(new Label { Text = L("処理終了後にアプリも終了する", "Exit the app after processing"), AutoSize = true, Anchor = AnchorStyles.Left }, 0, 12);
        root.Controls.Add(closeAfterRunCheckBox, 1, 12);

        // 実行ボタンは6列グリッドで配置:
        //   上段: 手動 / ランダム / 年だけランダム (各2列分)
        //   下段: GDBから / GDBから(年はランダム) (各3列分 = 上段の1.5倍幅)
        var runPanel = new TableLayoutPanel
        {
            ColumnCount = 6,
            RowCount = 2,
            Dock = DockStyle.Fill,
        };
        for (var i = 0; i < 6; i++)
            runPanel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 16.667F));
        for (var i = 0; i < 2; i++)
            runPanel.RowStyles.Add(new RowStyle(SizeType.Percent, 50F));
        runPanel.Controls.Add(manualRunButton, 0, 0);
        runPanel.SetColumnSpan(manualRunButton, 2);
        runPanel.Controls.Add(randomRunButton, 2, 0);
        runPanel.SetColumnSpan(randomRunButton, 2);
        runPanel.Controls.Add(randomYearRunButton, 4, 0);
        runPanel.SetColumnSpan(randomYearRunButton, 2);
        runPanel.Controls.Add(gdbDateRunButton, 0, 1);
        runPanel.SetColumnSpan(gdbDateRunButton, 3);
        runPanel.Controls.Add(gdbYearRandomRunButton, 3, 1);
        runPanel.SetColumnSpan(gdbYearRandomRunButton, 3);
        root.Controls.Add(runPanel, 0, 13);
        root.SetColumnSpan(runPanel, 3);

        FormClosed += (_, _) => CleanupGeneratedCsvFiles();

        // 無人起動 (起動引数でモード指定): フォームが表示されたら
        // 一度だけ、指定モードの実行を自動で開始する。Shown は再表示
        // でも発火し得るため、autoRunStarted で二重実行を防ぐ。成功
        // したら RunAllAsync が完了ダイアログを省略するので、その
        // まま終了する (終了時のCSV掃除は FormClosed 側で従来通り
        // 行われる。送信済みデータセットは DLL 側メモリにあるため、
        // アプリ終了の影響はない)。
        // 失敗時 (日付引数が不正な場合を含む) はエラーダイアログが
        // 表示され、アプリは開いたままになる。
        Shown += async (_, _) =>
        {
            if (autoRunMode == null || autoRunStarted) return;
            autoRunStarted = true;
            if (autoRunDateError != null)
            {
                MessageBox.Show(
                    this,
                    L($"起動引数 --date の値が不正です: {autoRunDateError}\n", $"Invalid value for the --date startup argument: {autoRunDateError}\n") +
                    L("yyyy-MM-dd 形式で指定してください (例: --date=2023-12-12)。", "Specify it in yyyy-MM-dd format (e.g. --date=2023-12-12)."),
                    L("rFactor 2天候連携 起動引数エラー", "rFactor 2 Weather Link - Startup argument error"),
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Error);
                return;
            }
            if (await RunAllAsync(autoRunMode.Value, auto: true, autoRunDate))
                Close();
        };

        Controls.Add(root);
    }

    // 起動引数を解釈し、無人実行のモードと基準日を取り出す。
    // 対応する引数は autoRunMode の宣言コメントを参照。モード指定が
    // 複数あれば最初のものを採用する。--date は "--date=yyyy-MM-dd"
    // でも "--date yyyy-MM-dd" でもよい。日付として解釈できない値が
    // 指定された場合は、その文字列をエラーとして返す。
    private static (RunMode?, DateTime?, string?) ParseAutoRunArgs(
        string[]? args)
    {
        RunMode? mode = null;
        DateTime? date = null;
        string? dateError = null;
        if (args == null)
            return (null, null, null);

        for (var i = 0; i < args.Length; i++)
        {
            var token = args[i].Trim();
            var name = token.TrimStart('-', '/');
            string? inlineValue = null;
            var eq = name.IndexOf('=');
            if (eq >= 0)
            {
                inlineValue = name[(eq + 1)..];
                name = name[..eq];
            }

            switch (name.ToLowerInvariant())
            {
                case "manual":
                    mode ??= RunMode.Manual;
                    break;
                case "random":
                    mode ??= RunMode.Random;
                    break;
                case "random-year":
                    mode ??= RunMode.RandomYear;
                    break;
                case "gdb":
                    mode ??= RunMode.GdbDate;
                    break;
                case "gdb-year-random":
                    mode ??= RunMode.GdbDateYearRandom;
                    break;
                case "date":
                    var raw = inlineValue ??
                        (i + 1 < args.Length ? args[++i] : "");
                    if (DateTime.TryParseExact(
                            raw, "yyyy-MM-dd",
                            CultureInfo.InvariantCulture,
                            DateTimeStyles.None, out var parsed))
                        date = parsed.Date;
                    else
                        dateError = raw;
                    break;
            }
        }

        // --date だけが指定された場合は手動モードとして実行する。
        if (mode == null && (date != null || dateError != null))
            mode = RunMode.Manual;
        return (mode, date, dateError);
    }

    private static string GetSettingsIniPath() =>
        Path.Combine(AppContext.BaseDirectory, "rF2OpenMeteoweather.ini");

    // ini の引き継ぎと修復 (起動時に1回だけ呼ばれる)。
    //
    // 背景: 同梱iniは UTF-8 BOM付きで配布されていた。Windows の
    // プロファイルAPI (Get/WritePrivateProfileString) は UTF-16 で
    // ないファイルを ANSI として扱うため、BOM が先頭行の
    // セクションヘッダを壊し、第1セクション ([rF2OpenMeteoweather])
    // が認識できなくなっていた。その結果、RainMmHForFullScale の
    // 読み取りは常に既定値に落ち、書き込みはファイル末尾に新しい
    // セクションを追加してキーが2個になっていた (DLL側の ANSI 読み
    // でも同じで、第1セクションの値は昔から効いていなかった)。
    //
    // ここでは API を使わずテキスト処理で正規化する:
    // - 旧名 ini (WeatherBridge.ini) しか無い場合は設定を引き継ぐ
    // - BOM がある、RainMmHForFullScale が複数ある、または旧形式の
    //   [Settings] セクションが残っている場合は、BOMなし・全キーを
    //   [rF2OpenMeteoweather] 1セクションにまとめた正規形に書き直す
    //   (RainMmHForFullScale は最後に現れた値を採用する = アプリが
    //    実際に保存してきた値。他のキーは重複を除いて保持する)
    private static void MigrateLegacyIniIfNeeded()
    {
        try
        {
            var newPath = GetSettingsIniPath();
            if (File.Exists(newPath))
            {
                NormalizeSettingsIni(newPath);
                return;
            }

            var legacyPath = Path.Combine(
                AppContext.BaseDirectory, "WeatherBridge.ini");
            if (!File.Exists(legacyPath))
                return;

            var text = File.ReadAllText(legacyPath);
            WriteCanonicalIni(
                newPath,
                ExtractLastIniValue(text, "RainMmHForFullScale"),
                MergeIniBodies(
                    ExtractIniSectionBody(text, "WeatherBridge"),
                    ExtractIniSectionBody(text, "Settings")));
        }
        catch
        {
            // 引き継ぎ・修復に失敗しても起動は続ける。
        }
    }

    private static void NormalizeSettingsIni(string path)
    {
        var bytes = File.ReadAllBytes(path);
        var hasBom = bytes.Length >= 3 &&
            bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF;
        var text = File.ReadAllText(path);
        var rainCount = Regex.Matches(
            text, @"(?im)^\s*RainMmHForFullScale\s*=").Count;
        // v27で [Settings] を [rF2OpenMeteoweather] に統合した。
        // 旧形式 ([Settings] がある) ini も正規化の対象にする。
        var hasLegacySection = Regex.IsMatch(
            text, @"(?im)^\s*\[Settings\]");
        if (!hasBom && rainCount <= 1 && !hasLegacySection)
            return;

        WriteCanonicalIni(
            path,
            ExtractLastIniValue(text, "RainMmHForFullScale"),
            MergeIniBodies(
                ExtractIniSectionBody(text, "rF2OpenMeteoweather"),
                ExtractIniSectionBody(text, "Settings")));
    }

    // ini の正規形を書く: BOMなし ASCII、全キーを
    // [rF2OpenMeteoweather] セクション1つにまとめた構成にする。
    private static void WriteCanonicalIni(
        string path, string? rainMmHForFullScale, string? mergedBody)
    {
        var builder = new StringBuilder();
        builder.Append("[rF2OpenMeteoweather]\r\n");
        if (!string.IsNullOrWhiteSpace(rainMmHForFullScale))
            builder.Append(
                $"RainMmHForFullScale={rainMmHForFullScale.Trim()}\r\n");
        if (!string.IsNullOrWhiteSpace(mergedBody))
            builder.Append(mergedBody.Trim()).Append("\r\n");
        File.WriteAllText(path, builder.ToString(), Encoding.ASCII);
    }

    // 2つのセクションの中身を1つに統合する。RainMmHForFullScale の
    // 行は除き (正規形では先頭に別途書く)、同じキーが複数ある場合は
    // 後ろのものを採用する。
    private static string? MergeIniBodies(string? first, string? second)
    {
        var lines = new List<string>();
        void AddBody(string? body)
        {
            if (body == null)
                return;
            foreach (var raw in body.Split('\n'))
            {
                var line = raw.TrimEnd('\r');
                if (line.Trim().Length > 0)
                    lines.Add(line);
            }
        }

        AddBody(first);
        AddBody(second);

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var kept = new List<string>();
        for (var i = lines.Count - 1; i >= 0; i--)
        {
            var line = lines[i];
            var eq = line.IndexOf('=');
            if (eq > 0)
            {
                var key = line[..eq].Trim();
                if (key.Equals(
                        "RainMmHForFullScale",
                        StringComparison.OrdinalIgnoreCase) ||
                    !seen.Add(key))
                    continue;
            }
            kept.Add(line);
        }
        kept.Reverse();
        return kept.Count > 0 ? string.Join("\r\n", kept) : null;
    }

    // iniテキストから、指定キーの最後に現れた値を取り出す。
    private static string? ExtractLastIniValue(string text, string key)
    {
        var matches = Regex.Matches(
            text, $@"(?im)^\s*{Regex.Escape(key)}\s*=\s*([^\r\n]+)");
        if (matches.Count == 0)
            return null;
        var value = matches[^1].Groups[1].Value.Trim();
        return value.Length > 0 ? value : null;
    }

    // iniテキストから、指定セクションの中身 (キー=値の行) を取り出す。
    // セクションが複数ある場合は最後のものを採用する。
    private static string? ExtractIniSectionBody(string text, string section)
    {
        var matches = Regex.Matches(
            text,
            $@"(?ims)^\s*\[{Regex.Escape(section)}\]\s*\r?\n(.*?)(?=^\s*\[|\z)");
        if (matches.Count == 0)
            return null;
        var body = matches[^1].Groups[1].Value.Trim();
        return body.Length > 0 ? body : null;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern uint GetPrivateProfileString(
        string lpAppName,
        string lpKeyName,
        string lpDefault,
        char[] lpReturnedString,
        uint nSize,
        string lpFileName);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool WritePrivateProfileString(
        string? lpAppName,
        string? lpKeyName,
        string? lpString,
        string lpFileName);

    private static string LoadUserDataFolderName()
    {
        var value = ReadUserDataFolderName(GetSettingsIniPath());
        if (!string.IsNullOrWhiteSpace(value))
            return value;

        // One-time compatibility with older builds that used WeatherTool.ini.
        var legacyPath = Path.Combine(AppContext.BaseDirectory, "WeatherTool.ini");
        return ReadUserDataFolderName(legacyPath);
    }

    private static string ReadUserDataFolderName(string iniPath)
    {
        if (!File.Exists(iniPath))
            return string.Empty;

        var buffer = new char[512];
        var length = GetPrivateProfileString(
            "rF2OpenMeteoweather",
            "UserDataFolder",
            "",
            buffer,
            (uint)buffer.Length,
            iniPath);

        return new string(buffer, 0, (int)length).Trim();
    }

    private static string LoadIniSetting(string key, string defaultValue)
    {
        var iniPath = GetSettingsIniPath();
        if (!File.Exists(iniPath))
            return defaultValue;

        var buffer = new char[64];
        var length = GetPrivateProfileString(
            "rF2OpenMeteoweather",
            key,
            "",
            buffer,
            (uint)buffer.Length,
            iniPath);

        var value = new string(buffer, 0, (int)length).Trim();
        return value.Length > 0 ? value : defaultValue;
    }

    private static bool LoadLogEnabled() =>
        LoadIniSetting("LogEnabled", "1") != "0";

    // 日オフセット系コンボボックス (初日/2日目/3日目) の共通設定。
    private void ConfigureDayOffsetComboBox(ComboBox comboBox, int selectedIndex)
    {
        comboBox.DropDownStyle = ComboBoxStyle.DropDownList;
        comboBox.Width = 90;
        comboBox.Items.AddRange(new object[] { L("初日", "Day 1"), L("2日目", "Day 2"), L("3日目", "Day 3") });
        comboBox.SelectedIndex = selectedIndex;
        comboBox.SelectedIndexChanged += (_, _) => SaveLogAndRaceDaySettings();
    }

    // [Settings] の日オフセット (0=初日, 1=2日目, 2=3日目) を読む。
    // 値が無い・範囲外なら defaultIndex。
    private static int LoadDayOffset(string key, int defaultIndex)
    {
        return int.TryParse(
                   LoadIniSetting(key, defaultIndex.ToString(
                       CultureInfo.InvariantCulture)),
                   NumberStyles.Integer, CultureInfo.InvariantCulture,
                   out var value) &&
               value >= 0 && value <= 2
            ? value
            : defaultIndex;
    }

    private static int GetSelectedDayOffset(ComboBox comboBox) =>
        comboBox.SelectedIndex >= 0 && comboBox.SelectedIndex <= 2
            ? comboBox.SelectedIndex
            : 0;

    private void SaveLogAndRaceDaySettings()
    {
        var iniPath = GetSettingsIniPath();
        WritePrivateProfileString(
            "rF2OpenMeteoweather", "LogEnabled",
            logEnabledCheckBox.Checked ? "1" : "0", iniPath);
        WritePrivateProfileString(
            "rF2OpenMeteoweather", "CloseAfterRun",
            closeAfterRunCheckBox.Checked ? "1" : "0", iniPath);
        WritePrivateProfileString(
            "rF2OpenMeteoweather", "QualifyDayOffset",
            GetSelectedDayOffset(qualifyDayComboBox).ToString(
                CultureInfo.InvariantCulture), iniPath);
        WritePrivateProfileString(
            "rF2OpenMeteoweather", "WarmupDayOffset",
            GetSelectedDayOffset(warmupDayComboBox).ToString(
                CultureInfo.InvariantCulture), iniPath);
        WritePrivateProfileString(
            "rF2OpenMeteoweather", "RaceDayOffset",
            GetSelectedDayOffset(raceDayComboBox).ToString(
                CultureInfo.InvariantCulture), iniPath);
    }

    // [Settings] UpdateIntervalSeconds を読む。1〜3600 の整数で
    // なければ既定の1秒。
    private static int LoadUpdateIntervalSeconds()
    {
        return int.TryParse(
                   LoadIniSetting("UpdateIntervalSeconds", "1"),
                   NumberStyles.Integer, CultureInfo.InvariantCulture,
                   out var value) &&
               value >= 1 && value <= 3600
            ? value
            : 1;
    }

    // 更新間隔 (秒) を取得する。送信時に使うため、不正な値は
    // エラーにする。
    private int GetUpdateIntervalSeconds()
    {
        if (!int.TryParse(
                updateIntervalTextBox.Text.Trim(),
                NumberStyles.Integer, CultureInfo.InvariantCulture,
                out var value) ||
            value < 1 || value > 3600)
            throw new InvalidOperationException(
                L("天気更新間隔は1〜3600の整数 (秒) で入力してください。", "Enter the weather update interval as an integer between 1 and 3600 (seconds)."));
        return value;
    }

    // 更新間隔を [Settings] UpdateIntervalSeconds に保存する。
    // 正しい値の場合だけ保存し、表示も正規化する。
    private void SaveUpdateIntervalSeconds()
    {
        int value;
        try
        {
            value = GetUpdateIntervalSeconds();
        }
        catch (InvalidOperationException)
        {
            return;
        }

        updateIntervalTextBox.Text = value.ToString(
            CultureInfo.InvariantCulture);
        WritePrivateProfileString(
            "rF2OpenMeteoweather", "UpdateIntervalSeconds",
            value.ToString(CultureInfo.InvariantCulture),
            GetSettingsIniPath());
    }

    // [Settings] RaceStartTime を読む。不正な形式なら既定の 12:00。
    private static string LoadRaceStartTime()
    {
        try
        {
            return ValidateRaceStartTime(
                LoadIniSetting("RaceStartTime", "12:00"));
        }
        catch (FormatException)
        {
            return "12:00";
        }
    }

    // レース開始時刻を [Settings] RaceStartTime に保存する。
    // HH:mm として正しい場合だけ保存し、表示も正規化する
    // (不正な値のままなら保存せず、送信時にエラーとして扱う)。
    private void SaveRaceStartTime()
    {
        string normalized;
        try
        {
            normalized = ValidateRaceStartTime(raceStartTimeTextBox.Text);
        }
        catch (FormatException)
        {
            return;
        }

        raceStartTimeTextBox.Text = normalized;
        WritePrivateProfileString(
            "rF2OpenMeteoweather", "RaceStartTime", normalized, GetSettingsIniPath());
    }

    // Time Scale の選択を [Settings] TimeScale に保存する。
    private void SaveTimeScale()
    {
        WritePrivateProfileString(
            "rF2OpenMeteoweather", "TimeScale",
            timeScaleComboBox.SelectedItem?.ToString() ?? "x1",
            GetSettingsIniPath());
    }

    // 廃止した手動セッション開始時刻キーを rF2OpenMeteoweather.ini の
    // [Settings] から削除する。WritePrivateProfileString で値を null に
    // するとキーが削除される。ini が無ければ何もしない。
    private static void DeleteLegacySessionStartKeys()
    {
        var iniPath = GetSettingsIniPath();
        if (!File.Exists(iniPath))
            return;

        WritePrivateProfileString("rF2OpenMeteoweather", "PracticeStartTime", null, iniPath);
        WritePrivateProfileString("rF2OpenMeteoweather", "QualifyStartTime", null, iniPath);
        WritePrivateProfileString("rF2OpenMeteoweather", "WarmupStartTime", null, iniPath);
    }

    // [rF2OpenMeteoweather] RainMmHForFullScale を読む。DLL側の既定値と同じ
    // 20 をフォールバックにする。不正値 (0以下・数値でない) も 20。
    private static double LoadRainMmHForFullScale()
    {
        var iniPath = GetSettingsIniPath();
        if (!File.Exists(iniPath))
            return 20.0;

        var buffer = new char[64];
        var length = GetPrivateProfileString(
            "rF2OpenMeteoweather",
            "RainMmHForFullScale",
            "",
            buffer,
            (uint)buffer.Length,
            iniPath);

        var value = new string(buffer, 0, (int)length).Trim();
        return TryParseRainMmH(value, out var parsed) ? parsed : 20.0;
    }

    private static bool TryParseRainMmH(string text, out double value)
    {
        // 小数点は "." でも "," でも受け付ける。
        var normalized = text.Trim().Replace(',', '.');
        return double.TryParse(
                   normalized, NumberStyles.Float,
                   CultureInfo.InvariantCulture, out value) &&
               value > 0.0;
    }

    private double GetRainMmHForFullScale()
    {
        // 入力欄の現在値。不正な入力の場合は ini の保存値を返す。
        return TryParseRainMmH(rainMmHTextBox.Text, out var value)
            ? value
            : LoadRainMmHForFullScale();
    }

    private void SaveRainMmHForFullScale()
    {
        var value = GetRainMmHForFullScale();
        rainMmHTextBox.Text = value.ToString(
            "0.##", CultureInfo.InvariantCulture);
        WritePrivateProfileString(
            "rF2OpenMeteoweather", "RainMmHForFullScale",
            rainMmHTextBox.Text, GetSettingsIniPath());
    }

    private void SaveUserDataFolderName()
    {
        var value = userDataFolderTextBox.Text.Trim();

        if(value.Length == 0)
            return;

        WritePrivateProfileString(
            "rF2OpenMeteoweather",
            "UserDataFolder",
            value,
            GetSettingsIniPath());
    }

    private static void ConfigureRunButton(Button button, string text)
    {
        button.Text = text;
        button.AutoSize = false;
        button.Dock = DockStyle.Fill;
        button.Margin = new Padding(1, 2, 1, 2);
    }

    // ランダム日付はピッカーに書き込まない。ピッカー経由にすると
    // 画面表示・カレンダーから日付が分かってしまうため、戻り値として
    // だけ RunAllAsync に渡す。
    private static DateTime ComputeRandomDate()
    {
        var latest = DateTime.Today.AddDays(-4).Date;
        var earliest = latest.AddYears(-10);
        var days = (latest - earliest).Days;
        return earliest.AddDays(Random.Next(days + 1));
    }

    private static DateTime ComputeRandomYearDate(DateTime baseDate)
    {
        // 月日は baseDate のまま、年だけを選択可能範囲
        // (10年前～4日前の年) でランダムにする。
        var latest = DateTime.Today.AddDays(-4).Date;
        var earliest = latest.AddYears(-10);
        var year = Random.Next(earliest.Year, latest.Year + 1);
        var day = Math.Min(baseDate.Day, DateTime.DaysInMonth(year, baseDate.Month));
        var candidate = new DateTime(year, baseDate.Month, day);
        if (candidate < earliest) candidate = earliest;
        if (candidate > latest) candidate = latest;
        return candidate;
    }

    // 日付ピッカーの表示だけを隠す/戻す。CustomFormat を空白1文字に
    // すると値は保持したまま何も表示されなくなる。
    private void HideDatePickerDisplay() =>
        datePicker.CustomFormat = " ";

    private void ShowDatePickerDisplay() =>
        datePicker.CustomFormat = "yyyy-MM-dd";

    // 指定可能範囲 (10年前 ～ 今日の4日前) の外の値になっていたら
    // 範囲内に寄せる。カレンダーの「今日」を押すと値が今日になるが、
    // ドロップダウンが閉じる時点でここが呼ばれ、指定できる最も
    // 新しい日 (4日前) に飛ぶ。キーボードで直接入力した場合も
    // フォーカスが外れた時点で同様に寄せる。
    private void ClampDatePickerToAllowedRange()
    {
        if (datePicker.Value.Date > latestAllowedDate)
            datePicker.Value = latestAllowedDate;
        else if (datePicker.Value.Date < datePicker.MinDate)
            datePicker.Value = datePicker.MinDate;
    }

    private string GetRFactor2Root()
    {
        // Expected location: rFactor 2\\Bin64\\Plugins\\ThisExe.exe
        var plugins = AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var bin64 = Directory.GetParent(plugins)?.FullName;
        var root = bin64 == null ? null : Directory.GetParent(bin64)?.FullName;
        if (root == null || !Directory.Exists(Path.Combine(root, "UserData")))
            throw new InvalidOperationException(L("rFactor 2のルートフォルダを特定できません。exeを rFactor 2\\Bin64\\Plugins に置いてください。", "Could not determine the rFactor 2 root folder. Place the exe in rFactor 2\\Bin64\\Plugins."));
        return root;
    }

    private async Task GetCourseCoordinatesCoreAsync()
    {
        var folderName = userDataFolderTextBox.Text.Trim();

        if (string.IsNullOrWhiteSpace(folderName))
            throw new InvalidOperationException(L("UserDataフォルダ名を入力してください。", "Enter the UserData folder name."));

        if (folderName.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
            throw new InvalidOperationException(L("UserDataフォルダ名に使用できない文字が含まれています。", "The UserData folder name contains characters that cannot be used."));

        var root = GetRFactor2Root();
        var userData = Path.Combine(root, "UserData");
        var profileDir = Path.Combine(userData, folderName);
        var jsonPath = Path.Combine(profileDir, folderName + ".json");

        if (!File.Exists(jsonPath))
            throw new FileNotFoundException(
                L("指定されたフォルダのJSONファイルが見つかりません。", "The JSON file for the specified folder was not found."), jsonPath);

        // コース特定は SCENE/AIW方式のみ (rf2WeatherPluginと同じ)。
        // プロフィールJSONの SCENE が指すAIWからGDBを直接特定するため、
        // トラック名やフォルダ名の不一致では失敗しない。
        // 特定できない場合はエラーにする (フォールバック経路は廃止)。
        CourseInfo? courseInfo = null;
        try
        {
            courseInfo = await FindCourseInfoBySceneAsync(jsonPath, root);
        }
        catch
        {
            courseInfo = null;
        }

        if (courseInfo == null)
            throw new InvalidOperationException(
                L("SCENEからコースを特定できませんでした。\n", "Could not identify the course from SCENE.\n") +
                L("対象コースを一度 rFactor 2 で読み込んでから実行してください。\n", "Load the target course in rFactor 2 once, then run again.\n") +
                L("(SCENEにAI Database Fileが無い、またはGDBから座標を取得できない可能性があります。暗号化MASの場合は読み取れません。)", "(The SCENE may have no AI Database File, or the coordinates may not be obtainable from the GDB. Encrypted MAS files cannot be read.)"));

        latitudeTextBox.Text =
            courseInfo.Value.Latitude.ToString(
                "0.########", CultureInfo.InvariantCulture);

        longitudeTextBox.Text =
            courseInfo.Value.Longitude.ToString(
                "0.########", CultureInfo.InvariantCulture);

        gdbRaceDate = courseInfo.Value.RaceDate;
        gdbTestDayStartTime = courseInfo.Value.TestDayStartTime;
        gdbPracticeStartTime = courseInfo.Value.PracticeStartTime;
        gdbQualifyStartTime = courseInfo.Value.QualifyStartTime;
        gdbWarmupStartTime = courseInfo.Value.WarmupStartTime;

        // セッション開始時刻の参照順序は、セッションごとに
        //   1. プロフィールJSONの Practice1StartingTime /
        //      QualifyStartingTime / WarmupStartingTime
        //      (夜中の0:00を基準にした分単位の数値。負数は未設定)
        //   2. コースのGDB (TestDaystart / Practice1Start /
        //      QualifyStart / WarmupStart)
        //   3. 使用中MODの rFm (Practice1Start / QualifyStart /
        //      WarmupStart)
        //   4. 既定値 (13:00 / 13:00 / 9:30)
        // rFmの確認は、JSONとGDBの両方で不足する項目がある場合
        // (TestDay の GDBキーが無い場合を含む) だけ行う。
        JsonSessionStartTimes? jsonTimes = null;
        try
        {
            jsonTimes = await ExtractJsonSessionStartTimesAsync(jsonPath);
        }
        catch
        {
            jsonTimes = null;
        }

        jsonPracticeStartTime = jsonTimes?.PracticeStartTime;
        jsonQualifyStartTime = jsonTimes?.QualifyStartTime;
        jsonWarmupStartTime = jsonTimes?.WarmupStartTime;

        RfmSessionStartTimes? rfmTimes = null;
        if ((jsonPracticeStartTime ?? gdbPracticeStartTime) == null ||
            (jsonQualifyStartTime ?? gdbQualifyStartTime) == null ||
            (jsonWarmupStartTime ?? gdbWarmupStartTime) == null ||
            gdbTestDayStartTime == null)
        {
            try
            {
                rfmTimes = await FindRfmSessionStartTimesAsync(jsonPath, root);
            }
            catch
            {
                rfmTimes = null;
            }
        }

        rfmTestDayStartTime = rfmTimes?.TestDayStartTime;
        rfmPracticeStartTime = rfmTimes?.PracticeStartTime;
        rfmQualifyStartTime = rfmTimes?.QualifyStartTime;
        rfmWarmupStartTime = rfmTimes?.WarmupStartTime;

        if (jsonTimes == null &&
            gdbPracticeStartTime == null &&
            gdbQualifyStartTime == null &&
            gdbWarmupStartTime == null &&
            rfmTimes == null)
        {
            MessageBox.Show(
                this,
                L("プロフィールJSONにもGDBにもrFmにもセッション開始時刻がありません。\n\n", "No session start times were found in the profile JSON, the GDB, or the rFm.\n\n") +
                L("このまま処理を続行しますが、天気データとセッション開始時刻の連動は行われません。", "Processing will continue, but the weather data will not be linked to the session start times."),
                L("天気と時刻の連動なし", "No weather/time link"),
                MessageBoxButtons.OK,
                MessageBoxIcon.Warning);
        }

    }

    

    private readonly record struct CourseInfo(
        double Latitude,
        double Longitude,
        string? TestDayStartTime,
        string? PracticeStartTime,
        string? QualifyStartTime,
        string? WarmupStartTime,
        DateTime? RaceDate);

    // トラック名の表記ゆれを吸収するための正規化。
    // 英数字以外 (空白・アンダースコア・記号など) を取り除き、小文字化する。
    
    // フォルダ名に依存しないコース検索:
    // Locations 以下の全 MAS の格納ファイル一覧を確認し、トラック名と
    // 一致するファイル名の GDB を含む MAS があれば、その MAS と同じ
    // フォルダにある MAS 一式を返す。
    // MAS の読み込みはヘッダ (格納ファイル一覧) のみなので軽量。
    // 暗号化/非対応 MAS は読み込みに失敗するためスキップされる。
    
    
    // GDBテキスト1つ分から座標・セッション開始時刻・RaceDate を
    // 取り出す。緯度・経度を取得できた「このGDB」からのみ時刻を
    // 取得する。ここで返す時刻は各キー生の値で、JSON / rFm との
    // 優先順位と既定値の適用は GetCourseSessionStartTimes で行う。
    private static CourseInfo? ParseCourseInfoFromGdbText(string text)
    {
        var lat = ParseGdbValue(text, "Latitude");
        var lon = ParseGdbValue(text, "Longitude");
        if (!lat.HasValue || !lon.HasValue ||
            lat.Value < -90 || lat.Value > 90 ||
            lon.Value < -180 || lon.Value > 180)
            return null;

        // GDBからは各セッション対応するキーだけを読む (継承はしない)。
        // セッション間の優先順位は GetCourseSessionStartTimes で解決
        // する。
        var testDay = ParseSessionStartTime(text, new[]
        {
            "TestDaystart"
        });
        var practice = ParseSessionStartTime(text, new[]
        {
            "Practice1Start"
        });
        var qualify = ParseSessionStartTime(text, new[]
        {
            "QualifyStart"
        });
        var warmup = ParseSessionStartTime(text, new[]
        {
            "WarmupStart"
        });

        return new CourseInfo(
            lat.Value,
            lon.Value,
            testDay,
            practice,
            qualify,
            warmup,
            ParseGdbRaceDate(text));
    }

    // GDBの "RaceDate = March 4, 2020" (レースの既定日付) を解析する。
    // 値の後ろの "// ..." コメントは切り捨てる。形式は英語月名表記が
    // 標準だが、念のため数値表記も試す。読めない場合は null。
    private static DateTime? ParseGdbRaceDate(string text)
    {
        var match = Regex.Match(text, @"(?im)^\s*RaceDate\s*=\s*([^#;\r\n]+)");
        if (!match.Success) return null;

        var value = match.Groups[1].Value.Trim().Trim('"');
        var commentIndex = value.IndexOf("//", StringComparison.Ordinal);
        if (commentIndex >= 0) value = value[..commentIndex].Trim();
        if (value.Length == 0) return null;

        var formats = new[]
        {
            "MMMM d, yyyy",
            "MMMM dd, yyyy",
            "d MMMM yyyy",
            "dd MMMM yyyy",
            "yyyy-MM-dd",
            "yyyy/MM/dd",
        };
        if (DateTime.TryParseExact(
                value, formats, CultureInfo.GetCultureInfo("en-US"),
                DateTimeStyles.None, out var exact))
            return exact.Date;

        if (DateTime.TryParse(
                value, CultureInfo.GetCultureInfo("en-US"),
                DateTimeStyles.None, out var parsed))
            return parsed.Date;

        return null;
    }

    // rf2WeatherPlugin (Stefan Loos) と同じ方式のコース特定:
    // プロフィールJSONの "SCENE" には、最後に読み込まれたコースについて
    //   "AI Database File"  = そのレイアウトの .aiw のフルパス
    //   "Scene Description" = レイアウト名 (= GDBのベース名)
    // が記録されている。AIWのパスからGDBを直接特定できるため、
    // トラック名やフォルダ名での検索が一切不要になる。
    private static async Task<(string? AiFile, string? Description)?>
        ExtractSceneInfoAsync(string jsonPath)
    {
        var json = await File.ReadAllTextAsync(jsonPath, Encoding.UTF8);
        string? aiFile = null;
        string? description = null;
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.TryGetProperty("SCENE", out var scene) &&
                scene.ValueKind == JsonValueKind.Object)
            {
                if (scene.TryGetProperty("AI Database File", out var ai))
                    aiFile = ai.GetString();
                if (scene.TryGetProperty("Scene Description", out var desc))
                    description = desc.GetString();
            }
        }
        catch (JsonException)
        {
            // 下の正規表現フォールバックで拾う。
        }

        aiFile ??= ExtractJsonStringByRegex(json, "AI Database File");
        description ??= ExtractJsonStringByRegex(json, "Scene Description");

        if (string.IsNullOrWhiteSpace(aiFile) &&
            string.IsNullOrWhiteSpace(description))
            return null;
        return (aiFile, description);
    }

    private static string? ExtractJsonStringByRegex(string json, string key)
    {
        var match = Regex.Match(
            json,
            $@"""{Regex.Escape(key)}""\s*:\s*""((?:\\.|[^""\\])*)""",
            RegexOptions.Singleline);
        return match.Success
            ? JsonSerializer.Deserialize<string>(
                "\"" + match.Groups[1].Value + "\"")
            : null;
    }

    // SCENE経路: AIWパス -> GDB特定 -> 座標取得。
    // 特定できない/読めない場合は null を返し、呼び出し側でエラーにする。
    private async Task<CourseInfo?> FindCourseInfoBySceneAsync(
        string jsonPath,
        string rFactor2Root)
    {
        var scene = await ExtractSceneInfoAsync(jsonPath);
        if (scene == null || string.IsNullOrWhiteSpace(scene.Value.AiFile))
            return null;

        var aiFile = scene.Value.AiFile.Trim().Trim('"').Replace('/', '\\');
        var aiwPath = Path.IsPathFullyQualified(aiFile)
            ? aiFile
            : Path.GetFullPath(
                Path.Combine(rFactor2Root, aiFile.TrimStart('\\')));

        var gdbFileName = Path.GetFileName(
            Path.ChangeExtension(aiwPath, ".gdb"));
        var aiwDir = Path.GetDirectoryName(aiwPath);
        if (string.IsNullOrEmpty(gdbFileName) ||
            string.IsNullOrEmpty(aiwDir))
            return null;

        // 1) 展開済みGDBがそのまま置かれている場合 (同プラグインも最初に確認する)
        var looseGdbPath = Path.ChangeExtension(aiwPath, ".gdb");
        if (File.Exists(looseGdbPath))
        {
            var looseInfo = ParseCourseInfoFromGdbText(
                await File.ReadAllTextAsync(looseGdbPath));
            if (looseInfo != null)
                return looseInfo;
        }

        if (!Directory.Exists(aiwDir))
            return null;

        // 2) AIWと同名のMAS (同プラグインの第1推測)
        // 3) そのフォルダ以下の .mft に列挙されたMAS (同プラグインの GetGDBByMFT。
        //    元実装は最初の.mftしか読まないが、ここでは全.mftを読む)
        // 4) AIWと同じフォルダ直下の全MAS
        // いずれも「目的のGDBを格納しているMAS」だけを対象にするため、
        // 複数レイアウトのGDBが混ざることはない。
        var candidateMasFiles = new List<string>();
        var guessedMasPath = Path.ChangeExtension(aiwPath, ".mas");
        if (File.Exists(guessedMasPath))
            candidateMasFiles.Add(guessedMasPath);
        candidateMasFiles.AddRange(EnumerateMasFilesFromMftFiles(aiwDir));
        candidateMasFiles.AddRange(Directory.EnumerateFiles(
            aiwDir, "*.mas", SearchOption.TopDirectoryOnly));
        candidateMasFiles = candidateMasFiles
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        foreach (var masPath in candidateMasFiles)
        {
            try
            {
                var reader = new MAS2Reader(masPath);
                var file = reader.Files.FirstOrDefault(f =>
                    string.Equals(
                        f.Filename, gdbFileName,
                        StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(
                        Path.GetFileName(f.Path), gdbFileName,
                        StringComparison.OrdinalIgnoreCase));
                if (file == null)
                    continue;

                var info = ParseCourseInfoFromGdbText(
                    reader.ExtractString(file));
                if (info != null)
                    return info;
            }
            catch
            {
                // 暗号化/非対応MASは次のMASを検索する。
            }
        }

        return null;
    }

    private readonly record struct JsonSessionStartTimes(
        string? PracticeStartTime,
        string? QualifyStartTime,
        string? WarmupStartTime);

    // プロフィールJSONからセッション開始時刻を取得する。
    // キーは Practice1StartingTime / QualifyingStartingTime /
    // WarmupStartingTime で、値は夜中の0:00を基準にした「分」
    // (例: 570 = 9:30)。JSONのどの階層にあっても拾えるよう
    // 再帰的に探し、見つからなければ正規表現でも探す。
    // 値が負数 (未設定) または 1440 以上 (時刻として不正) の項目は
    // null にし、呼び出し側で GDB にフォールバックさせる。
    // 3項目とも取得できなければ null を返す。
    private static async Task<JsonSessionStartTimes?> ExtractJsonSessionStartTimesAsync(
        string jsonPath)
    {
        var json = await File.ReadAllTextAsync(jsonPath, Encoding.UTF8);
        int? practice = null;
        int? qualify = null;
        int? warmup = null;
        try
        {
            using var doc = JsonDocument.Parse(json);
            practice = FindJsonIntValue(doc.RootElement, "Practice1StartingTime");
            qualify = FindJsonIntValue(doc.RootElement, "QualifyingStartingTime");
            warmup = FindJsonIntValue(doc.RootElement, "WarmupStartingTime");
        }
        catch (JsonException)
        {
            // 下の正規表現フォールバックで拾う。
        }

        practice ??= ExtractJsonIntByRegex(json, "Practice1StartingTime");
        qualify ??= ExtractJsonIntByRegex(json, "QualifyingStartingTime");
        warmup ??= ExtractJsonIntByRegex(json, "WarmupStartingTime");

        var result = new JsonSessionStartTimes(
            MinutesSinceMidnightToClock(practice),
            MinutesSinceMidnightToClock(qualify),
            MinutesSinceMidnightToClock(warmup));
        return result.PracticeStartTime == null &&
               result.QualifyStartTime == null &&
               result.WarmupStartTime == null
            ? null
            : result;
    }

    // JSON要素を再帰的にたどり、指定キーの数値を探す。
    private static int? FindJsonIntValue(JsonElement element, string key)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
                if (element.TryGetProperty(key, out var value) &&
                    value.ValueKind == JsonValueKind.Number)
                {
                    if (value.TryGetInt32(out var intValue))
                        return intValue;
                    if (value.TryGetDouble(out var doubleValue))
                        return (int)Math.Round(doubleValue);
                }

                foreach (var property in element.EnumerateObject())
                {
                    var found = FindJsonIntValue(property.Value, key);
                    if (found != null)
                        return found;
                }
                break;

            case JsonValueKind.Array:
                foreach (var item in element.EnumerateArray())
                {
                    var found = FindJsonIntValue(item, key);
                    if (found != null)
                        return found;
                }
                break;
        }

        return null;
    }

    private static int? ExtractJsonIntByRegex(string json, string key)
    {
        var match = Regex.Match(
            json,
            $"\"{Regex.Escape(key)}\"\\s*:\\s*(-?\\d+(?:\\.\\d+)?)");
        if (!match.Success ||
            !double.TryParse(
                match.Groups[1].Value, NumberStyles.Float,
                CultureInfo.InvariantCulture, out var value))
            return null;
        return (int)Math.Round(value);
    }

    // 0:00からの分を "HH:mm" に変換する。負数・1440以上は不正として
    // null (未設定扱い) にする。
    private static string? MinutesSinceMidnightToClock(int? minutes)
    {
        if (minutes == null || minutes < 0 || minutes >= 1440)
            return null;
        return $"{minutes.Value / 60:00}:{minutes.Value % 60:00}";
    }

    private readonly record struct RfmSessionStartTimes(
        string? TestDayStartTime,
        string? PracticeStartTime,
        string? QualifyStartTime,
        string? WarmupStartTime);

    // プロフィールJSONのルートにある "Game Description" (使用中MODの
    // 表示名+バージョン、例: "weathertest 1.0") を取得する。
    private static async Task<string?> ExtractGameDescriptionAsync(string jsonPath)
    {
        var json = await File.ReadAllTextAsync(jsonPath, Encoding.UTF8);
        string? description = null;
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.TryGetProperty("Game Description", out var value) &&
                value.ValueKind == JsonValueKind.String)
                description = value.GetString();
        }
        catch (JsonException)
        {
            // 下の正規表現フォールバックで拾う。
        }

        description ??= ExtractJsonStringByRegex(json, "Game Description");
        return string.IsNullOrWhiteSpace(description) ? null : description.Trim();
    }

    // 表記ゆれ吸収用の正規化: 英数字以外を取り除いて小文字化する。
    // "weathertest 1.0" -> "weathertest10"、"weathertest_10" -> 同じく
    // "weathertest10" となり、Game Description とMASファイル名を
    // 記号の違いを無視して照合できる。
    private static string NormalizeModName(string text) =>
        new string(text.Where(char.IsLetterOrDigit).ToArray()).ToLowerInvariant();

    // 使用中MODの rFm からセッション開始時刻を取得する:
    //   プロフィールJSONの "Game Description" で Installed\rFm 内の
    //   MASを特定し、そのMASに入っている同名の .rfm ファイルの
    //   DefaultScoring から Practice1Start / QualifyStart / WarmupStart
    //   を読む。
    // MASの特定は2段階: (1) ファイル名の正規化一致、(2) 全MASの中身の
    // .rfm の "Mod Name" + "Mod Version" との正規化一致。
    // 特定できない・読めない場合は null (呼び出し側でGDBにフォールバック)。
    private static async Task<RfmSessionStartTimes?> FindRfmSessionStartTimesAsync(
        string jsonPath,
        string rFactor2Root)
    {
        var gameDescription = await ExtractGameDescriptionAsync(jsonPath);
        if (string.IsNullOrWhiteSpace(gameDescription))
            return null;

        var rfmDir = Path.Combine(rFactor2Root, "Installed", "rFm");
        if (!Directory.Exists(rfmDir))
            return null;

        var target = NormalizeModName(gameDescription);
        if (target.Length == 0)
            return null;

        var masFiles = Directory.EnumerateFiles(
            rfmDir, "*.mas", SearchOption.TopDirectoryOnly).ToList();

        // (1) ファイル名で特定する。
        foreach (var masPath in masFiles)
        {
            var masName = NormalizeModName(
                Path.GetFileNameWithoutExtension(masPath));
            if (masName == target)
            {
                var times = TryReadRfmTimesFromMas(masPath);
                if (times != null)
                    return times;
            }
        }

        // (2) 中身の .rfm の Mod Name / Mod Version で特定する。
        foreach (var masPath in masFiles)
        {
            var times = TryReadRfmTimesFromMas(masPath, target);
            if (times != null)
                return times;
        }

        return null;
    }

    // MAS内の .rfm を1つ読み、開始時刻を取り出す。
    // expectedModName (正規化済み) が指定された場合は、その .rfm の
    // "Mod Name"+"Mod Version" の正規化が一致する場合だけ採用する。
    // .rfm はMASと同名のものを優先し、無ければ最初の .rfm を使う。
    private static RfmSessionStartTimes? TryReadRfmTimesFromMas(
        string masPath,
        string? expectedModName = null)
    {
        try
        {
            var reader = new MAS2Reader(masPath);
            var rfmFiles = reader.Files.Where(f =>
                string.Equals(
                    Path.GetExtension(f.Filename), ".rfm",
                    StringComparison.OrdinalIgnoreCase) ||
                string.Equals(
                    Path.GetExtension(f.Path), ".rfm",
                    StringComparison.OrdinalIgnoreCase)).ToList();
            if (rfmFiles.Count == 0)
                return null;

            var masBaseName = Path.GetFileNameWithoutExtension(masPath);
            var file = rfmFiles.FirstOrDefault(f =>
                    string.Equals(
                        Path.GetFileNameWithoutExtension(f.Filename),
                        masBaseName, StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(
                        Path.GetFileNameWithoutExtension(f.Path),
                        masBaseName, StringComparison.OrdinalIgnoreCase))
                ?? rfmFiles[0];

            var text = reader.ExtractString(file);

            if (expectedModName != null)
            {
                var modName = ParseRfmValue(text, "Mod Name");
                var modVersion = ParseRfmValue(text, "Mod Version");
                if (modName == null)
                    return null;
                var combined = NormalizeModName(modName + (modVersion ?? ""));
                var nameOnly = NormalizeModName(modName);
                if (combined != expectedModName && nameOnly != expectedModName)
                    return null;
            }

            // rFmの DefaultScoring 内のキー ("Practice1Start = 11:00"
            // 形式) を ParseSessionStartTime で読む。TestDayStart は
            // TestDay のフォールバック用。
            var testDay = ParseSessionStartTime(text, new[] { "TestDayStart" });
            var practice = ParseSessionStartTime(text, new[] { "Practice1Start" });
            var qualify = ParseSessionStartTime(text, new[] { "QualifyStart" });
            var warmup = ParseSessionStartTime(text, new[] { "WarmupStart" });
            if (testDay == null && practice == null &&
                qualify == null && warmup == null)
                return null;

            return new RfmSessionStartTimes(
                testDay, practice, qualify, warmup);
        }
        catch
        {
            // 暗号化/非対応MASは読み取れないものとして扱う。
            return null;
        }
    }

    // rFmテキストから "キー = 値" の値を1つ取り出す (行末コメント除去)。
    private static string? ParseRfmValue(string text, string key)
    {
        var match = Regex.Match(text, $@"(?im)^\s*{Regex.Escape(key)}\s*=\s*([^#;\r\n]+)");
        if (!match.Success) return null;

        var value = match.Groups[1].Value.Trim().Trim('"');
        var commentIndex = value.IndexOf("//", StringComparison.Ordinal);
        if (commentIndex >= 0) value = value[..commentIndex].Trim();
        return value.Length > 0 ? value : null;
    }

    // .mft (コンポーネントのマニフェスト) 内の "MASFile=" 行から
    // MASファイルのパスを列挙する。値はファイル名のみの場合と
    // パスの場合があり、引用符付きの場合もある。
    private static List<string> EnumerateMasFilesFromMftFiles(string folder)
    {
        var result = new List<string>();
        foreach (var mftPath in Directory.EnumerateFiles(
            folder, "*.mft", SearchOption.AllDirectories))
        {
            string[] lines;
            try
            {
                lines = File.ReadAllLines(mftPath);
            }
            catch
            {
                continue;
            }

            foreach (var line in lines)
            {
                var index = line.IndexOf(
                    "MASFile=", StringComparison.OrdinalIgnoreCase);
                if (index < 0)
                    continue;

                var rest = line[(index + "MASFile=".Length)..].Trim();
                string masName;
                if (rest.StartsWith("\""))
                {
                    var endQuote = rest.IndexOf('"', 1);
                    masName = endQuote > 1 ? rest[1..endQuote] : rest.Trim('"');
                }
                else
                {
                    var spaceIndex = rest.IndexOf(' ');
                    masName = spaceIndex >= 0 ? rest[..spaceIndex] : rest;
                }

                if (masName.Length == 0)
                    continue;

                var masPath = Path.IsPathFullyQualified(masName)
                    ? masName
                    : Path.Combine(folder, masName);
                if (File.Exists(masPath))
                    result.Add(masPath);
            }
        }

        return result;
    }

    private static double? ParseGdbValue(string text, string key)
    {
        var match = Regex.Match(text, $@"(?im)^\s*{Regex.Escape(key)}\s*=\s*([-+]?\d+(?:\.\d+)?)");
        if (match.Success && double.TryParse(match.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var value)) return value;
        return null;
    }

    private static string? ParseSessionStartTime(string text, IEnumerable<string> keys)
    {
        foreach (var key in keys)
        {
            var match = Regex.Match(text, $@"(?im)^\s*{Regex.Escape(key)}\s*=\s*([^#;\r\n]+)");
            if (!match.Success) continue;

            var value = match.Groups[1].Value.Trim().Trim('"');

            // rFactor 2 track GDBs normally use keys such as Practice1Start = 10:00.
            var clock = Regex.Match(value, @"^(\d{1,2}):(\d{2})(?::(\d{2}))?$");
            if (clock.Success &&
                int.TryParse(clock.Groups[1].Value, out var hour) &&
                int.TryParse(clock.Groups[2].Value, out var minute))
            {
                var second = clock.Groups[3].Success
                    ? int.Parse(clock.Groups[3].Value, CultureInfo.InvariantCulture)
                    : 0;
                if (hour >= 0 && hour < 24 && minute >= 0 && minute < 60 && second >= 0 && second < 60)
                    return value;
            }

        }
        return null;
    }

    private static string ValidateRaceStartTime(string text)
    {
        var value = text.Trim();
        var match = Regex.Match(value, @"^(\d{1,2}):(\d{2})$");
        if (!match.Success ||
            !int.TryParse(match.Groups[1].Value, out var hour) ||
            !int.TryParse(match.Groups[2].Value, out var minute) ||
            hour < 0 || hour > 23 || minute < 0 || minute > 59)
            throw new FormatException(L("レース開始時刻は HH:mm 形式で入力してください。", "Enter the race start time in HH:mm format."));

        return $"{hour:00}:{minute:00}";
    }

    private async Task<string> FetchWeatherCoreAsync(DateTime startDate, bool hideDate)
    {
        startDate = startDate.Date;
        var latestAllowedDate = DateTime.Today.AddDays(-4).Date;

        if (startDate > latestAllowedDate)
            throw new InvalidOperationException(
                L("開始日は今日から4日以上前にしてください。", "The start date must be at least 4 days before today."));

        if (!double.TryParse(
                latitudeTextBox.Text.Trim(),
                NumberStyles.Float,
                CultureInfo.InvariantCulture,
                out var latitude) ||
            latitude < -90 || latitude > 90)
            throw new InvalidOperationException(L("緯度が不正です。", "The latitude is invalid."));

        if (!double.TryParse(
                longitudeTextBox.Text.Trim(),
                NumberStyles.Float,
                CultureInfo.InvariantCulture,
                out var longitude) ||
            longitude < -180 || longitude > 180)
            throw new InvalidOperationException(L("経度が不正です。", "The longitude is invalid."));

        var endDate = startDate.AddDays(2);

        var url = "https://archive-api.open-meteo.com/v1/archive" +
                  $"?latitude={Uri.EscapeDataString(latitude.ToString(CultureInfo.InvariantCulture))}" +
                  $"&longitude={Uri.EscapeDataString(longitude.ToString(CultureInfo.InvariantCulture))}" +
                  $"&start_date={startDate:yyyy-MM-dd}" +
                  $"&end_date={endDate:yyyy-MM-dd}" +
                  "&hourly=temperature_2m,precipitation,cloud_cover,wind_speed_10m,relative_humidity_2m" +
                  "&temperature_unit=celsius&precipitation_unit=mm" +
                  "&timezone=auto&wind_speed_unit=ms";

        using var response = await HttpClient.GetAsync(url);
        response.EnsureSuccessStatusCode();

        using var doc =
            JsonDocument.Parse(await response.Content.ReadAsStringAsync());

        datasetUtcOffsetSeconds =
            doc.RootElement.TryGetProperty("utc_offset_seconds", out var utcOffsetElement)
                ? utcOffsetElement.GetInt32()
                : 0;

        var hourly = doc.RootElement.GetProperty("hourly");
        var times = hourly.GetProperty("time");
        var temps = hourly.GetProperty("temperature_2m");
        var precipitation = hourly.GetProperty("precipitation");
        var clouds = hourly.GetProperty("cloud_cover");
        var winds = hourly.GetProperty("wind_speed_10m");
        var humidity = hourly.GetProperty("relative_humidity_2m");

        // ランダム実行時はファイル名からも日付が分からないようにする。
        var fileName = hideDate
            ? $"weather_hidden_{latitude:0.0000}_{longitude:0.0000}.csv"
            : $"weather_{startDate:yyyy-MM-dd}_{latitude:0.0000}_{longitude:0.0000}.csv";

        var outputPath =
            Path.Combine(Environment.CurrentDirectory, fileName);

        await CsvWriter.WriteAsync(
            outputPath, times, temps, precipitation, clouds, winds, humidity);

        generatedCsvFiles.Add(Path.GetFullPath(outputPath));
        return outputPath;
    }

    private async Task SendCsvFileToRFactor2Async(string csvPath)
    {
        var startTime =
            ValidateRaceStartTime(raceStartTimeTextBox.Text);

        raceStartTimeTextBox.Text = startTime;

        var rows = WeatherCsvReader.Read(csvPath);

        if (!double.TryParse(latitudeTextBox.Text.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var datasetLatitude) ||
            !double.TryParse(longitudeTextBox.Text.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var datasetLongitude))
            throw new InvalidOperationException(L("緯度・経度が不正です。", "The latitude/longitude is invalid."));

        await WeatherNamedPipeSender.SendDatasetAsync(
            rows,
            GetCourseSessionStartTimes(),
            startTime,
            GetSelectedTimeScale(),
            GetSelectedDayOffset(qualifyDayComboBox),
            GetSelectedDayOffset(warmupDayComboBox),
            GetSelectedDayOffset(raceDayComboBox),
            GetUpdateIntervalSeconds(),
            logEnabledCheckBox.Checked,
            GetRainMmHForFullScale(),
            datasetLatitude,
            datasetLongitude,
            datasetUtcOffsetSeconds);

    }

    // セッション開始時刻の解決 (セッションごとに個別の参照順序):
    // Practice: JSON Practice1StartingTime -> GDB Practice1Start
    //           -> rFm Practice1Start -> 既定値 13:00
    // Qualify:  JSON QualifyingStartingTime -> GDB QualifyStart
    //           -> rFm QualifyStart -> 既定値 13:00
    // Warmup:   JSON WarmupStartingTime -> GDB WarmupStart
    //           -> rFm WarmupStart -> 既定値 9:30
    // TestDay:  JSONにキーが無いため、GDB TestDaystart
    //           -> rFm TestDayStart -> rFm Practice1Start
    //           -> 解決済みの Practice と同時刻
    // GDB・rFmとも、セッション間で時刻を引き継ぐことはしない。
    private SessionStartTimes GetCourseSessionStartTimes()
    {
        var practice =
            jsonPracticeStartTime ?? gdbPracticeStartTime ??
            rfmPracticeStartTime ?? "13:00";
        return new(
            gdbTestDayStartTime ?? rfmTestDayStartTime ??
                rfmPracticeStartTime ?? practice,
            practice,
            jsonQualifyStartTime ?? gdbQualifyStartTime ??
                rfmQualifyStartTime ?? "13:00",
            jsonWarmupStartTime ?? gdbWarmupStartTime ??
                rfmWarmupStartTime ?? "9:30");
    }

    private double GetSelectedTimeScale()
    {
        var text = timeScaleComboBox.SelectedItem?.ToString() ?? "x1";
        if (!double.TryParse(text.TrimStart('x', 'X'), NumberStyles.Float, CultureInfo.InvariantCulture, out var value) || value <= 0)
            return 1.0;
        return value;
    }

    // 生成済みCSVを1つ削除し、終了時掃除の対象からも外す。
    private void DeleteGeneratedCsvFile(string path)
    {
        generatedCsvFiles.Remove(Path.GetFullPath(path));
        try
        {
            if (File.Exists(path)) File.Delete(path);
        }
        catch { /* 削除できなくても終了は続ける */ }
    }

    private void CleanupGeneratedCsvFiles()
    {
        foreach (var path in generatedCsvFiles.ToArray())
        {
            try
            {
                if (File.Exists(path)) File.Delete(path);
            }
            catch { /* rFactor 2 may still have the file open; do not block app exit. */ }
        }
        generatedCsvFiles.Clear();
    }

    private enum RunMode
    {
        Manual,
        Random,
        RandomYear,
        GdbDate,
        GdbDateYearRandom,
    }

    // 戻り値: 処理が最後まで成功したら true、途中で失敗したら false。
    // auto = true (起動引数による無人実行) のときは、成功時の完了
    // ダイアログを表示しない。呼び出し側は true を受けてフォームを
    // 閉じる。エラーダイアログは auto でも従来通り表示する。
    // startDateOverride は起動引数 --date で指定された基準日で、
    // 手動モードではピッカーの代わりに、年だけランダムでは月日の
    // 基準として使う (GDB系モードでは使わない)。
    private async Task<bool> RunAllAsync(
        RunMode mode, bool auto = false, DateTime? startDateOverride = null)
    {
        // ランダム系 (年だけランダム系を含む) は日付をアプリ上で
        // 確認できない仕様にする:
        // - 日付ピッカーには書き込まない (表示も空白にする)
        // - CSVファイル名に日付を入れない
        // 完了ダイアログには全モードともCSVパスを表示しない。
        var hideDate = mode is RunMode.Random or RunMode.RandomYear
            or RunMode.GdbDateYearRandom;
        try
        {
            SaveUserDataFolderName();
            SaveRainMmHForFullScale();
            SaveLogAndRaceDaySettings();
            SaveRaceStartTime();
            SaveTimeScale();
            SaveUpdateIntervalSeconds();
            SetBusy(true);

            if (hideDate)
                HideDatePickerDisplay();

            await GetCourseCoordinatesCoreAsync();

            DateTime startDate;
            switch (mode)
            {
                case RunMode.Random:
                    startDate = ComputeRandomDate();
                    break;
                case RunMode.RandomYear:
                    startDate = ComputeRandomYearDate(
                        startDateOverride ?? datePicker.Value.Date);
                    break;
                case RunMode.GdbDateYearRandom:
                    if (gdbRaceDate == null)
                        throw new InvalidOperationException(
                            L("座標を取得したGDBに RaceDate が無いため、GDBの日付では取得できません。", "The GDB used for the coordinates has no RaceDate, so the GDB date cannot be used."));
                    startDate = ComputeRandomYearDate(gdbRaceDate.Value);
                    break;
                case RunMode.GdbDate:
                    if (gdbRaceDate == null)
                        throw new InvalidOperationException(
                            L("座標を取得したGDBに RaceDate が無いため、GDBの日付では取得できません。", "The GDB used for the coordinates has no RaceDate, so the GDB date cannot be used."));
                    startDate = gdbRaceDate.Value;
                    // 指定可能範囲 (ピッカーの最小日 ～ 4日前) 内なら、
                    // 選ばれた日付として表示する。
                    if (startDate >= datePicker.MinDate && startDate <= latestAllowedDate)
                    {
                        ShowDatePickerDisplay();
                        datePicker.Value = startDate;
                    }
                    break;
                default:
                    ShowDatePickerDisplay();
                    // 念のため: 範囲外のまま実行された場合は最新日に寄せる。
                    startDate = startDateOverride ?? datePicker.Value.Date;
                    if (startDate > latestAllowedDate)
                        startDate = latestAllowedDate;
                    break;
            }

            var csvPath = await FetchWeatherCoreAsync(startDate, hideDate);

            await SendCsvFileToRFactor2Async(csvPath);

            if (!auto && closeAfterRunCheckBox.Checked)
            {
                // 「処理終了後にアプリも終了する」: 完了メッセージは
                // 出さず、取得したCSVを削除してアプリを終了する。
                // (送信済みデータセットはDLL側メモリにあるため、
                // アプリ終了の影響はない)
                DeleteGeneratedCsvFile(csvPath);
                Close();
                return true;
            }

            if (!auto)
            {
                MessageBox.Show(
                    this,
                    L("全処理が完了しました。", "All processing is complete."),
                    L("rFactor 2天候連携 完了", "rFactor 2 Weather Link - Complete"),
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Information);
            }
            return true;
        }
        catch (Exception ex)
        {
            MessageBox.Show(
                this,
                ex.Message,
                L("一括処理エラー", "Processing error"),
                MessageBoxButtons.OK,
                MessageBoxIcon.Error);
            return false;
        }
        finally
        {
            SetBusy(false);
        }
    }

    private void SetBusy(bool busy)
    {
        Cursor = busy ? Cursors.WaitCursor : Cursors.Default;
        manualRunButton.Enabled = !busy;
        randomRunButton.Enabled = !busy;
        randomYearRunButton.Enabled = !busy;
        gdbDateRunButton.Enabled = !busy;
        gdbYearRandomRunButton.Enabled = !busy;
    }
}

public sealed class MAS2File
{
    public uint Index { get; }
    public string Filename { get; }
    public string Path { get; }
    public bool IsCompressed => CompressedSize != UncompressedSize;
    public uint CompressedSize { get; }
    public uint UncompressedSize { get; }
    public uint FileOffset { get; }
    public MAS2File(uint index, string filename, string path, uint compressedSize, uint uncompressedSize, uint fileOffset)
    { Index = index; Filename = filename; Path = path; CompressedSize = compressedSize; UncompressedSize = uncompressedSize; FileOffset = fileOffset; }
}

// Adapted from nlhans/MAS2Extract MAS2Reader.cs. The archive is read in-memory;
// files are not extracted to disk. The original project is GPLv3.
public sealed class MAS2Reader
{
    private readonly string file;
    private readonly List<MAS2File> files = new();
    public IReadOnlyList<MAS2File> Files => files;

    private static readonly byte[] FileTypeKeys =
    {
        0x42,0xF8,0x95,0x20,0xDE,0x5F,0xC1,0x10,0xD9,0xC8,0xAE,0xD0,0x0F,0x0D,0x70,0xAB
    };
    private static readonly byte[] FileHeaderKeys =
    {
        0xB8,0xA8,0x8B,0x07,0x8A,0x0E,0xF2,0x11,0x68,0xFB,0xBC,0xDB,0x12,0xD0,0xB6,0xB3,0x9F,0x69,0x55,0x5F,0xC7,0xCA,0x61,0xAD,0x3C,0x56,0xC1,0xDF,0x46,0x13,0x28,0x1C,0x4B,0x20,0x3B,0x75,0xAC,0xE7,0x3E,0x9A,0xB1,0x8D,0xE1,0x6E,0x6F,0x14,0xC0,0x88,0x97,0x95,0x6B,0xB0,0xD7,0x64,0x17,0x30,0xA4,0xCE,0x66,0x9E,0x70,0x03,0x1E,0xEC,0xE9,0xDE,0x5A,0xB2,0x90,0xA2,0xBA,0x4A,0x2A,0xF8,0x6D,0xE6,0x23,0x59,0x7A,0xEE,0xF6,0xDA,0x3A,0x60,0xB5,0xFE,0x06,0x2B,0xEA,0xD4,0xE3,0x72,0x62,0x27,0xA1,0x4C,0x0B,0x3D,0x8F,0x34,0xEB,0x15,0x18,0x39,0xC5,0x22,0x58,0x94,0xF5,0x42,0xA3,0xC2,0x25,0x87,0x81,0x48,0x93,0x02,0xD6,0xC9,0x71,0x7D,0x35,0xBD,0xD3,0x09,0x9D,0x7F,0x53,0xCD,0xAE,0x21,0x4E,0x77,0xE8,0x43,0xD1,0xB9,0xFF,0x33,0xBB,0xF7,0x8C,0xB4,0xBF,0xD9,0xAB,0x4F,0x4D,0xE0,0x6A,0xD5,0xF3,0xD8,0xC6,0x08,0x83,0x1D,0xFA,0x05,0x41,0xCB,0xD2,0xF9,0xC3,0x84,0x65,0x40,0x49,0x54,0xCC,0xEF,0x0F,0xA6,0xA9,0xAF,0x5C,0x91,0x1A,0x36,0xBE,0x01,0x2F,0x16,0x1F,0xA5,0xFD,0x45,0x96,0x52,0x79,0xE5,0x10,0x1B,0x67,0x63,0x24,0x32,0x80,0x9C,0x2E,0x47,0x57,0x2D,0x8E,0x7E,0xE4,0x78,0xA0,0x99,0xDC,0xB7,0xFC,0x76,0xF4,0x19,0x3F,0xAA,0x5D,0x04,0x26,0x7C,0xF0,0xF1,0x37,0xA7,0xED,0x86,0xDD,0x98,0xC4,0x82,0x89,0x31,0x5B,0x74,0x0C,0x92,0x0D,0x6C,0x38,0xCF,0x51,0x2C,0x7B,0x44,0x50,0x0A,0x9B,0x5E,0,0x73,0x29,0x85,0xC8,0xE2
    };

    public MAS2Reader(string file)
    {
        this.file = file;
        using var reader = new BinaryReader(File.OpenRead(file));
        var type = reader.ReadBytes(16);
        for (var i = 0; i < 16; i++) type[i] = (byte)(type[i] ^ (FileTypeKeys[i] >> 1));
        var typeString = Encoding.ASCII.GetString(type).Replace('\0', ' ').Trim();
        if (!typeString.Equals("GMOTOR_MAS_2.90", StringComparison.Ordinal)) throw new InvalidDataException("Unsupported or encrypted MAS format.");

        var salt = reader.ReadBytes(8);
        uint saltKey = BitConverter.ToUInt32(salt, 0), saltKey2 = BitConverter.ToUInt32(salt, 4);
        if (saltKey < 64) saltKey += 64;
        if (saltKey2 < 64) saltKey2 += 64;
        _ = reader.ReadBytes(120 - 16 - 8);
        var headerSize = reader.ReadInt32();
        var bf = reader.ReadBytes(headerSize);
        var decoded = DecodeHeader(bf, saltKey, saltKey2);
        var count = decoded.Length / 256;
        var filePosition = (uint)reader.BaseStream.Position;
        for (var i = 0; i < count; i++)
        {
            var baseIndex = i * 256;
            var filename = ReadNullString(decoded, baseIndex + 16, 128);
            var path = ReadNullString(decoded, baseIndex + 16 + filename.Length + 1, 128);
            var index = BitConverter.ToUInt32(decoded, baseIndex);
            var compressed = BitConverter.ToUInt32(decoded, baseIndex + 65 * 4);
            var uncompressed = BitConverter.ToUInt32(decoded, baseIndex + 63 * 4);
            files.Add(new MAS2File(index, filename, path, compressed, uncompressed, filePosition));
            filePosition += compressed;
        }
    }

    private static string ReadNullString(byte[] data, int offset, int max)
    {
        var len = 0; while (len < max && data[offset + len] != 0) len++;
        return Encoding.ASCII.GetString(data, offset, len);
    }

    private static byte[] DecodeHeader(byte[] bf, uint saltKey, uint saltKey2)
    {
        var output = new byte[bf.Length]; uint gigabyteIndex = 0;
        for (var byteIndex = 0; byteIndex < bf.Length; byteIndex++)
        {
            var ind = (byte)((byteIndex + byteIndex / 256) % 256); var c = (byte)(byteIndex & 0x3F);
            ulong value = ((ulong)FileHeaderKeys[ind]) << c;
            var valueH = value & 0xFFFFFFFF00000000UL; valueH >>= 32;
            var valueL = ((ulong)byteIndex) | ((ulong)saltKey & value);
            valueH = gigabyteIndex | ((ulong)saltKey2 & valueH);
            value = valueL | valueH << 32;
            output[byteIndex] = (byte)(bf[byteIndex] ^ Shift(value, c));
            gigabyteIndex = (uint)Shift((ulong)byteIndex, 32);
        }
        return output;
    }
    private static ulong Shift(ulong value, byte shift) => shift > 0x40 ? 64 : value >> shift;

    public string ExtractString(MAS2File f) => Encoding.ASCII.GetString(ExtractBytes(f));
    public byte[] ExtractBytes(MAS2File f)
    {
        using var stream = File.OpenRead(file); stream.Seek(f.FileOffset, SeekOrigin.Begin);
        var raw = new byte[checked((int)f.CompressedSize)]; var read = 0;
        while (read < raw.Length) { var n = stream.Read(raw, read, raw.Length - read); if (n == 0) throw new EndOfStreamException(); read += n; }
        if (!f.IsCompressed) return raw;
        using var input = new MemoryStream(raw); using var z = new ZLibStream(input, CompressionMode.Decompress); using var output = new MemoryStream((int)f.UncompressedSize);
        z.CopyTo(output); return output.ToArray();
    }
}

public static class CsvWriter
{
    public static async Task WriteAsync(string path, JsonElement times, JsonElement temps, JsonElement precipitation, JsonElement clouds, JsonElement winds, JsonElement humidity)
    {
        await using var stream = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.Read);
        await using var writer = new StreamWriter(stream, new UTF8Encoding(true));
        await writer.WriteLineAsync("datetime,temperature_2m_c,precipitation_mm,cloud_cover_percent,wind_speed_10m_ms,relative_humidity_2m_percent");
        for (var i = 0; i < times.GetArrayLength(); i++)
        {
            var time = times[i].GetString() ?? "";
            var temp = temps[i].ValueKind == JsonValueKind.Null ? "" : temps[i].ToString();
            var rain = precipitation[i].ValueKind == JsonValueKind.Null ? "" : precipitation[i].ToString();
            var cloud = clouds[i].ValueKind == JsonValueKind.Null ? "" : clouds[i].ToString();
            var wind = winds[i].ValueKind == JsonValueKind.Null ? "" : winds[i].ToString();
            var rh = humidity[i].ValueKind == JsonValueKind.Null ? "" : humidity[i].ToString();
            await writer.WriteLineAsync($"{time},{temp},{rain},{cloud},{wind},{rh}");
        }
    }
}

public sealed record WeatherCsvRow(DateTime DateTime, double? TemperatureC, double? PrecipitationMm, double? CloudPercent, double? WindSpeedMs, double? RelativeHumidity);

public static class WeatherCsvReader
{
    public static List<WeatherCsvRow> Read(string path)
    {
        var rows = new List<WeatherCsvRow>();
        foreach (var raw in File.ReadLines(path, Encoding.UTF8))
        {
            var line = raw.Trim();
            if (line.Length == 0 || line.StartsWith("datetime,", StringComparison.OrdinalIgnoreCase)) continue;
            var parts = line.Split(',');
            if (parts.Length < 4) continue;
            if (!DateTime.TryParse(parts[0], CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal, out var dt))
                throw new FormatException(MainForm.L($"日時を解析できません: {parts[0]}", $"Could not parse the date/time: {parts[0]}"));
            double? N(int i) => i < parts.Length && double.TryParse(parts[i], NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : null;
            rows.Add(new WeatherCsvRow(dt, N(1), N(2), N(3), N(4), N(5)));
        }
        if (rows.Count == 0) throw new InvalidDataException(MainForm.L("有効な天候データがありません。", "There is no valid weather data."));
        rows.Sort((a,b) => a.DateTime.CompareTo(b.DateTime));
        return rows;
    }
}

public readonly record struct SessionStartTimes(
    string TestDay,
    string Practice,
    string Qualify,
    string Warmup);

public static class WeatherNamedPipeSender
{
    private const string PipeName = "rFactor2WeatherBridge";

    public static async Task SendDatasetAsync(
        IReadOnlyList<WeatherCsvRow> rows,
        SessionStartTimes sessionStarts,
        string raceStartTime,
        double timeScale,
        int qualifyDayOffset,
        int warmupDayOffset,
        int raceDayOffset,
        int updateIntervalSeconds,
        bool logEnabled,
        double rainMmHForFullScale,
        double latitude,
        double longitude,
        int utcOffsetSeconds)
    {
        using var pipe = new System.IO.Pipes.NamedPipeClientStream(
            ".", PipeName, PipeDirection.Out, PipeOptions.Asynchronous);

        await pipe.ConnectAsync(5000);
        using var writer = new StreamWriter(pipe, new UTF8Encoding(false), 4096, leaveOpen: true)
        {
            AutoFlush = true,
            NewLine = "\n"
        };

        var start = rows[0].DateTime;
        await writer.WriteLineAsync(JsonSerializer.Serialize(new
        {
            type = "dataset_start",
            count = rows.Count,
            start_datetime = start.ToString("yyyy-MM-ddTHH:mm:ss", CultureInfo.InvariantCulture),
            session_start_time = raceStartTime,
            testday_start_time = sessionStarts.TestDay,
            practice_start_time = sessionStarts.Practice,
            qualify_start_time = sessionStarts.Qualify,
            warmup_start_time = sessionStarts.Warmup,
            race_start_time = raceStartTime,
            qualify_day_offset = qualifyDayOffset,
            warmup_day_offset = warmupDayOffset,
            race_day_offset = raceDayOffset,
            update_interval_seconds = updateIntervalSeconds,
            log_enabled = logEnabled,
            rain_mmh_for_full_scale = rainMmHForFullScale,
            time_scale = timeScale,
            latitude = latitude,
            longitude = longitude,
            utc_offset_seconds = utcOffsetSeconds
        }));

        for (var i = 0; i < rows.Count; i++)
        {
            var r = rows[i];
            await writer.WriteLineAsync(JsonSerializer.Serialize(new
            {
                type = "weather",
                index = i,
                datetime = r.DateTime.ToString("yyyy-MM-ddTHH:mm:ss", CultureInfo.InvariantCulture),
                temperature_c = r.TemperatureC,
                precipitation_mm = r.PrecipitationMm,
                cloud_percent = r.CloudPercent,
                wind_speed_ms = r.WindSpeedMs,
                relative_humidity_2m = r.RelativeHumidity
            }));
        }

        await writer.WriteLineAsync(JsonSerializer.Serialize(new
        {
            type = "dataset_end",
            count = rows.Count
        }));
    }
}
