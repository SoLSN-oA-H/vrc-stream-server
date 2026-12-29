using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Net.NetworkInformation;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace VrcStreamServer
{
    public class MainForm : Form
    {
        // パス（設定とデータは %LOCALAPPDATA%\VrcStreamServer に置く。exe はどこに置いてもよい）
        static readonly string root = Environment.GetEnvironmentVariable("VRCSS_DATA_DIR") ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "VrcStreamServer");
        string MtxDir => Path.Combine(root, "mediamtx");
        string MtxExe => Path.Combine(MtxDir, "mediamtx.exe");
        string ConfigPath => Path.Combine(MtxDir, "mediamtx.yml");
        string SettingsPath => Path.Combine(root, "settings.json");
        string UpnpRecordPath => Path.Combine(root, "upnp-mapped.txt");

        // 状態
        Settings settings;
        NetInfo net;
        MapE mape;
        Process server;
        bool ready, stopping, fetching, checkingUpdates, preparing = true, startingServer, restartingServer, closeAfterUpdate;
        CancellationTokenSource updateCancellation;
        string progressText = "";
        long updateReceived, updateLength;
        Button btnUpdate;
        string videoCodec;   // OBS から来ている映像のコーデック（H264 / H265 / AV1 など）
        StatusSnapshot prevSnap;
        DateTime prevTime;

        // UI
        Label lblState, lblProgress, lblInput, lblTotal, lblLine, lblFirewall, lblSpeed, lblUpnp, lblWarn, lblHealth;
        Button btnStart, btnPort, btnPortList, btnNewKey, btnFolder, btnRules;
        TextBox txtObsServer, txtObsKey, txtUrlWan, txtUrlLan, txtLog, txtPort;
        ListView lvViewers;
        ComboBox cboNet, cboLang, cboTheme;
        Label lblAdvice;
        CheckBox chkSelf;
        Label lblSelf;
        Button btnAddLoopback;
        TabControl tabs;
        TabPage tabHome, tabNet, tabMore;
        System.Windows.Forms.Timer timer;

        static Color Ok => Th.Ok;
        static Color Bad => Th.Bad;
        static Color Warn => Th.Warn;

        // Windows 11 のウィンドウの枠を水色にする（Windows 10 では何も起きない）
        [System.Runtime.InteropServices.DllImport("dwmapi.dll")]
        static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);
        const int DWMWA_BORDER_COLOR = 34;
        static readonly Color Accent = Color.FromArgb(90, 185, 235);

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            try { int c = Accent.R | (Accent.G << 8) | (Accent.B << 16); DwmSetWindowAttribute(Handle, DWMWA_BORDER_COLOR, ref c, 4); } catch { }
            Th.TitleBar(this);
        }

        public MainForm()
        {
            try { Directory.CreateDirectory(root); } catch { }
            L.Set(Settings.PeekLang(SettingsPath));
            Th.Set(Settings.PeekTheme(SettingsPath));

            Text = "VRC Stream Server " + Application.ProductVersion;
            Font = new Font(L.FontName, 9.5f);
            AutoScaleMode = AutoScaleMode.Font;
            StartPosition = FormStartPosition.CenterScreen;
            ClientSize = new Size(800, 780);
            MinimumSize = new Size(680, 560);
            try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { }
            BuildUi();
            StartSpeedWatch();
            timer = new System.Windows.Forms.Timer { Interval = 2000 };
            timer.Tick += (s, e) => PollStatus();
            Shown += async (s, e) => await PrepareAsync();
            // サーバーが動いていないときも、残っている UPnP の登録は消してから閉じる
            FormClosing += (s, e) =>
            {
                if (updateCancellation != null)
                {
                    closeAfterUpdate = true;
                    updateCancellation.Cancel();
                    if (e.CloseReason == CloseReason.UserClosing) { e.Cancel = true; return; }
                }
                bool running = server != null;
                StopServer();
                if (!running) RemoveUpnpMapping();
            };
            // 「Windows に合わせる」のときは、Windows 側でライト／ダークを切り替えたら追いかける
            Microsoft.Win32.SystemEvents.UserPreferenceChanged += OnWindowsThemeChanged;
            FormClosed += (s, e) => Microsoft.Win32.SystemEvents.UserPreferenceChanged -= OnWindowsThemeChanged;
        }

        // ================================================================ UI 構築
        // 上：状態・言語・起動ボタンと、ひとことの診断。下のタブ：ホーム（3 ステップと視聴者）／ネットワーク／詳細
        void BuildUi()
        {
            // ---- 見出し
            var head = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 3, Padding = new Padding(10, 8, 10, 0) };
            head.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            head.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            head.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            lblState = new Label { Text = L.T("準備中"), AutoSize = true, Font = new Font(Font.FontFamily, 16f, FontStyle.Bold), Margin = new Padding(3, 6, 12, 3) };
            lblProgress = new Label { Text = "", AutoSize = true, Anchor = AnchorStyles.Left, ForeColor = Th.Dim, Margin = new Padding(6, 0, 3, 0), Visible = false };
            cboLang = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 120, Anchor = AnchorStyles.Right, Margin = new Padding(3, 10, 10, 3) };
            cboLang.Items.AddRange(L.Names);
            cboLang.SelectedIndex = Math.Max(0, Array.IndexOf(L.Codes, L.Lang));
            cboLang.SelectedIndexChanged += (s, e) => OnLanguageChanged();
            // 画面の明るさ：Windows に合わせる／ライト／ダーク
            cboTheme = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 130, Anchor = AnchorStyles.Right, Margin = new Padding(3, 10, 3, 3) };
            cboTheme.Items.AddRange(new object[] { L.T("Windows に合わせる"), L.T("ライト"), L.T("ダーク") });
            cboTheme.SelectedIndex = Math.Max(0, Array.IndexOf(Th.Modes, Th.Mode));
            // 一番長い項目（「Windows に合わせる」など）が切れない幅にする
            cboTheme.Width = cboTheme.Items.Cast<object>().Max(o => TextRenderer.MeasureText(o.ToString(), Font).Width) + SystemInformation.VerticalScrollBarWidth + 12;
            cboTheme.SelectedIndexChanged += (s, e) => OnThemeChanged();
            btnStart = new Button { Text = L.T("サーバー起動"), AutoSize = true, Enabled = false, Padding = new Padding(18, 8, 18, 8), Font = new Font(Font.FontFamily, 11f, FontStyle.Bold) };
            btnStart.Click += async (s, e) => { if (server == null) await StartServerAsync(); else StopServer(); };
            // 作者への支援：押すと Ko-fi（カード・PayPal）と 爱发电（支付宝・微信）を選べる。中文のときは 爱发电 を上に
            var btnDonate = new Button { Text = L.T("♥ 開発者を支援"), AutoSize = true, Anchor = AnchorStyles.Right, Margin = new Padding(3, 9, 6, 3), ForeColor = Th.Heart, Visible = Donate.Any };
            var menu = new ContextMenuStrip();
            var kofi = new ToolStripMenuItem(L.T("Ko-fi（クレジットカード・PayPal）"), null, (s, e) => Donate.Open(Donate.KoFi)) { Visible = Donate.IsSafe(Donate.KoFi) };
            var afd = new ToolStripMenuItem(L.T("爱发电（支付宝・微信支付）"), null, (s, e) => Donate.Open(Donate.Afdian)) { Visible = Donate.IsSafe(Donate.Afdian) };
            var gh = new ToolStripMenuItem(L.T("GitHub Sponsors（クレジットカードなど）"), null, (s, e) => Donate.Open(Donate.GitHubSponsors)) { Visible = Donate.IsSafe(Donate.GitHubSponsors) };
            menu.Items.Add(gh);
            if (L.Lang == "zh") menu.Items.AddRange(new ToolStripItem[] { afd, kofi }); else menu.Items.AddRange(new ToolStripItem[] { kofi, afd });
            // 支援先が 1 つだけなら、メニューを出さずにそのまま開く
            btnDonate.Click += (s, e) => { if (Donate.All.Length == 1) Donate.Open(Donate.All[0]); else menu.Show(btnDonate, new Point(0, btnDonate.Height)); };
            btnUpdate = new Button { AutoSize = true, Anchor = AnchorStyles.Right, Margin = new Padding(3, 9, 6, 3) };
            RefreshUpdateButton();
            btnUpdate.Click += async (s, e) => await CheckUpdatesAsync();
            // 右から並べる。上の段：明るさ・言語、下の段：更新・支援（窓が狭ければさらに折り返す。重ならないように）
            var opts = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, WrapContents = true, FlowDirection = FlowDirection.RightToLeft, Margin = Padding.Empty };
            opts.Controls.AddRange(new Control[] { cboLang, cboTheme, btnDonate, btnUpdate });
            opts.SetFlowBreak(cboTheme, true);
            head.Controls.Add(lblState, 0, 0); head.Controls.Add(opts, 1, 0); head.Controls.Add(btnStart, 2, 0);
            // 進み具合の文は長くなるので、ボタンの並びに入れず下の行に横幅いっぱいで出す（狭いと 1 文字ずつ折り返されるため）
            head.Controls.Add(lblProgress, 0, 1); head.SetColumnSpan(lblProgress, 3);

            lblHealth = new Label { Dock = DockStyle.Top, AutoSize = false, Height = 34, Padding = new Padding(16, 8, 10, 0), Font = new Font(Font.FontFamily, 10f, FontStyle.Bold), Text = "" };
            lblHealth.Resize += (s, e) => FitHealth();

            tabs = new ThemedTabs { Dock = DockStyle.Fill, Padding = new Point(14, 5) };
            tabHome = new TabPage(L.T("ホーム")) { AutoScroll = true, Padding = new Padding(8) };
            tabNet = new TabPage(L.T("ネットワーク")) { AutoScroll = true, Padding = new Padding(8) };
            tabMore = new TabPage(L.T("詳細")) { Padding = new Padding(8) };
            tabs.TabPages.AddRange(new[] { tabHome, tabNet, tabMore });
            if (int.TryParse(Environment.GetEnvironmentVariable("VRCSS_TAB"), out int startTab) && startTab >= 0 && startTab < 3) tabs.SelectedIndex = startTab;   // 開発用

            Controls.Add(tabs);
            Controls.Add(lblHealth);
            Controls.Add(head);

            // ---- ホーム
            // ホームは、上の 3 つを必要な高さで並べ、残りの高さを全部「見ている人」に使う（スクロールしないで済むように）
            var home = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 4 };
            home.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            for (int r = 0; r < 3; r++) home.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            home.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            tabHome.Controls.Add(home);
            tabHome.AutoScrollMinSize = new Size(0, 450);   // 窓をとても小さくしたときだけスクロール
            var gObs = Group(L.T("① OBS に貼り付ける（設定 → 配信 → サービス：カスタム）"), out var tObs);
            txtObsServer = AddCopyRow(tObs, L.T("サーバー"));
            txtObsKey = AddCopyRow(tObs, L.T("ストリームキー"));
            AddNote(tObs, L.T("出力：NVENC（H.264 推奨）、CBR、キーフレーム 1 秒、B フレーム 0、音声 AAC 320kbps"));
            home.Controls.Add(gObs, 0, 0);

            var gGo = Group(L.T("② 上の「サーバー起動」を押して、OBS で配信を開始する"), out var tGo);
            lblInput = AddValueRow(tGo, L.T("入力（OBS）"), "---");
            home.Controls.Add(gGo, 0, 1);

            var gUrl = Group(L.T("③ VRChat の動画プレイヤーにこの URL を貼る"), out var tUrl);
            txtUrlWan = AddCopyRow(tUrl, "URL");
            AddNote(tUrl, L.T("見る人は VRChat の設定で「Allow Untrusted URLs」を ON。Public インスタンスでは再生できません。"));
            home.Controls.Add(gUrl, 0, 2);

            var gStat = Group(L.T("見ている人"), out var tStat);
            lvViewers = new ListView { View = View.Details, FullRowSelect = true, HeaderStyle = ColumnHeaderStyle.Nonclickable, MinimumSize = new Size(0, 70), Dock = DockStyle.Fill };
            lvViewers.Columns.Add(L.T("視聴者（接続元）"), 175);
            lvViewers.Columns.Add(L.T("地域"), 175);
            lvViewers.Columns.Add(L.T("回線"), 250);
            lvViewers.Columns.Add("Mbps", 100, HorizontalAlignment.Right);
            lvViewers.Columns.Add(L.T("状態"), 200);
            lvViewers.Resize += (s, e) => FitViewerColumns();
            tStat.Controls.Add(lvViewers, 0, tStat.RowCount); tStat.SetColumnSpan(lvViewers, 3); tStat.RowCount++;
            lblTotal = AddValueRow(tStat, L.T("送信合計"), "---");
            lblAdvice = AddValueRow(tStat, L.T("OBS の目安"), "---");
            gStat.Dock = DockStyle.Fill; gStat.AutoSize = false;
            tStat.AutoSize = false;
            tStat.RowStyles.Clear();
            tStat.RowStyles.Add(new RowStyle(SizeType.Percent, 100));   // 一覧が残りの高さを使う
            for (int r = 1; r < tStat.RowCount; r++) tStat.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            home.Controls.Add(gStat, 0, 3);

            // ---- ネットワーク
            var netCol = Column(tabNet);
            var gNet = Group(L.T("ネットワーク"), out var tNet);
            cboNet = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Dock = DockStyle.Fill, Enabled = false };
            cboNet.SelectedIndexChanged += (s, e) => OnNetworkSelected();
            AddControlRow(tNet, L.T("使うネットワーク"), cboNet);
            lblLine = AddValueRow(tNet, L.T("回線"), "---");
            var portPanel = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = Padding.Empty };
            txtPort = new TextBox { Text = "---", ReadOnly = true, Width = 70, BackColor = Th.Box, Font = new Font("Consolas", 10f), Margin = new Padding(3, 4, 3, 3) };
            var btnCopyPort = new Button { Text = L.T("コピー"), AutoSize = true, Margin = new Padding(3, 3, 12, 3) };
            btnCopyPort.Click += (s, e) => { if (int.TryParse(txtPort.Text, out _)) { try { Clipboard.SetText(txtPort.Text); Flash(btnCopyPort); } catch { } } };
            btnPort = new Button { Text = L.T("変更"), AutoSize = true, Enabled = false };
            btnPortList = new Button { Text = L.T("使えるポート一覧"), AutoSize = true, Enabled = false };
            btnPort.Click += (s, e) => ChangePort();
            btnPortList.Click += (s, e) => ShowPortList();
            portPanel.Controls.AddRange(new Control[] { txtPort, btnCopyPort, btnPort, btnPortList });
            AddControlRow(tNet, L.T("ポート（TCP）"), portPanel);
            lblFirewall = AddValueRow(tNet, L.T("ファイアウォール"), L.T("サーバー起動時に設定"));
            lblUpnp = AddValueRow(tNet, L.T("ルーター（UPnP）"), L.T("サーバー起動時に設定"));
            lblReach = AddValueRow(tNet, L.T("外からの接続"), L.T("サーバー起動中に外から接続があると、ここに表示します"));
            lblSpeed = AddValueRow(tNet, L.T("回線の速度"), "---");
            lblWarn = new Label { Text = "", AutoSize = true, ForeColor = Warn, MaximumSize = new Size(700, 0), Margin = new Padding(3, 6, 3, 3) };
            WrapTo(lblWarn); tNet.Controls.Add(lblWarn, 0, tNet.RowCount); tNet.SetColumnSpan(lblWarn, 3); tNet.RowCount++;
            netCol.Controls.Add(gNet);

            var gSelf = Group(L.T("この PC から見る"), out var tSelf);
            chkSelf = new CheckBox { Text = L.T("この PC でもインターネット越しの URL で見る（自動で設定）"), AutoSize = true, Margin = new Padding(3, 6, 3, 0) };
            chkSelf.CheckedChanged += async (s, e) => await OnSelfToggledAsync();
            tSelf.Controls.Add(chkSelf, 0, tSelf.RowCount); tSelf.SetColumnSpan(chkSelf, 3); tSelf.RowCount++;
            lblSelf = new Label { Text = "", AutoSize = true, MaximumSize = new Size(700, 0), Margin = new Padding(22, 2, 3, 6) };
            WrapTo(lblSelf); tSelf.Controls.Add(lblSelf, 0, tSelf.RowCount); tSelf.SetColumnSpan(lblSelf, 3); tSelf.RowCount++;
            btnAddLoopback = new Button { Text = L.T("仮想アダプターを追加する"), AutoSize = true, Visible = false, Margin = new Padding(22, 0, 3, 6) };
            btnAddLoopback.Click += async (s, e) => await AddLoopbackAsync();
            tSelf.Controls.Add(btnAddLoopback, 0, tSelf.RowCount); tSelf.SetColumnSpan(btnAddLoopback, 3); tSelf.RowCount++;
            txtUrlLan = AddCopyRow(tSelf, L.T("同じ LAN 内"));
            netCol.Controls.Add(gSelf);

            // ---- 詳細
            var more = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 3 };
            more.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            more.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            more.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            tabMore.Controls.Add(more);
            var buttons = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Top, WrapContents = true };
            btnRules = new Button { Text = L.T("規則の管理"), AutoSize = true, Enabled = false };   // 設定を読み終わるまで押せない
            btnNewKey = new Button { Text = L.T("キーを作り直す（URL が変わる）"), AutoSize = true, Enabled = false };
            btnFolder = new Button { Text = L.T("フォルダを開く"), AutoSize = true };
            btnRules.Click += (s, e) => ManageRules();
            btnNewKey.Click += (s, e) => NewKey();
            btnFolder.Click += (s, e) => Process.Start(SysExe.Explorer, "\"" + root + "\"");
            buttons.Controls.AddRange(new Control[] { btnRules, btnNewKey, btnFolder });
            more.Controls.Add(buttons, 0, 0);
            more.Controls.Add(new Label { Text = L.F("設定とデータの保存先：{0}", root), AutoSize = true, ForeColor = Th.Dim, Margin = new Padding(3, 4, 3, 6) }, 0, 1);
            txtLog = new TextBox { Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical, Dock = DockStyle.Fill, Font = new Font("Consolas", 9f), BackColor = Th.Box };
            more.Controls.Add(txtLog, 0, 2);

            wrapLabels.RemoveAll(l => l.IsDisposed);
            tabs.SizeChanged += (s, e) => FitWraps();
            tabs.SelectedIndexChanged += (s, e) => { FitWraps(); if (SpeedVisible) ShowSpeedNow(); };
            if (IsHandleCreated) BeginInvoke((Action)FitWraps); else Shown += (s, e) => FitWraps();
            Th.Apply(this);
            Th.Apply(menu);
        }

        bool UpdateUiAlive => !IsDisposed && !Disposing && IsHandleCreated;
        bool UpdateBlocked => preparing || startingServer || restartingServer;

        void RefreshUpdateButton()
        {
            btnUpdate.Text = L.T(updateCancellation != null ? "更新中..." : checkingUpdates ? "確認中..." : "更新を確認");
            btnUpdate.Enabled = !checkingUpdates;
        }

        void OfferReleasePage(string text)
        {
            if (MessageBox.Show(this, text, Text, MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes) return;
            try { Process.Start(new ProcessStartInfo(Updates.ReleasesUrl) { UseShellExecute = true }); }
            catch (System.ComponentModel.Win32Exception) { Log(Updates.ReleasesUrl); }
        }

        async Task CheckUpdatesAsync()
        {
            if (checkingUpdates) return;
            checkingUpdates = true;
            string exe = Updates.ExePath;
            bool staged = false;
            try
            {
                RefreshUpdateButton();
                var latest = await Task.Run(Updates.GetLatest);
                if (!UpdateUiAlive) return;
                var current = Updates.Current;
                if (latest == null)
                {
                    OfferReleasePage(L.T("更新を確認できませんでした。\n配布ページを開いて確かめますか？"));
                    return;
                }
                if (latest.Version <= current)
                {
                    MessageBox.Show(this, L.F("最新の版です（{0}）。", current), Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
                    return;
                }
                bool wasRunning = server != null && !stopping;
                var text = L.F("新しい版 {0} があります（今の版は {1}）。\n更新しますか？\n\nダウンロードして確かめてから入れ替え、アプリを起動し直します。設定は消えません。", latest.Version, current);
                if (wasRunning) text += L.T("\n\n今の配信は切れます。起動し直したあと、「サーバー起動」を押してください。");
                if (MessageBox.Show(this, text, Text, MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes || !UpdateUiAlive) return;

                var cancellation = updateCancellation = new CancellationTokenSource();
                RefreshUpdateButton();
                updateReceived = 0; updateLength = -1;
                RenderProgress();
                long previous = -1;
                IProgress<(long Received, long Length)> progress = new Progress<(long, long)>(p =>
                {
                    if (!UpdateUiAlive || closeAfterUpdate || updateCancellation != cancellation) return;
                    (updateReceived, updateLength) = p;
                    RenderProgress();
                });
                await Task.Run(() => Updates.Download(latest, exe, (received, length) =>
                {
                    long step = length > 0 ? received * 100 / length : received / (512 * 1024);
                    if (step != previous) { previous = step; progress.Report((received, length)); }
                }, cancellation.Token));
                staged = true;
                if (!UpdateUiAlive || cancellation.IsCancellationRequested) return;
                if (!wasRunning && server != null && !stopping && MessageBox.Show(this, L.T("入れ替えると、今の配信は切れます。続けますか？"),
                    Text, MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes) return;
                if (!UpdateUiAlive || cancellation.IsCancellationRequested) return;
                if (UpdateBlocked) throw new InvalidOperationException(L.T("準備またはサーバーの起動が終わってから、もう一度お試しください。"));
                Updates.Install(exe, latest);
                staged = false;
                updateCancellation = null;
                cancellation.Dispose();
                Close();
            }
            catch (OperationCanceledException) when (updateCancellation?.IsCancellationRequested == true) { }
            catch (Updates.SignatureException)
            {
                if (UpdateUiAlive && !closeAfterUpdate)
                    MessageBox.Show(this, L.T("ダウンロードしたファイルの署名が正しくありません。偽物かもしれないので入れませんでした。"), Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
            catch (Exception ex)
            {
                if (UpdateUiAlive && !closeAfterUpdate)
                {
                    var reason = ex.Message.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? ex.GetType().Name;
                    OfferReleasePage(reason + "\n\n" + L.T("更新できませんでした。\n配布ページを開きますか？"));
                }
            }
            finally
            {
                if (staged) Updates.DiscardStaged(exe);
                updateCancellation?.Dispose();
                updateCancellation = null;
                checkingUpdates = false;
                if (UpdateUiAlive)
                {
                    RefreshUpdateButton();
                    RenderProgress();
                    if (closeAfterUpdate) Close();
                }
            }
        }

        // タブの中身を上から順に積む入れ物
        static TableLayoutPanel Column(TabPage page)
        {
            var col = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, AutoScroll = true };
            col.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            col.ControlAdded += (s, e) => { e.Control.Dock = DockStyle.Top; col.RowStyles.Add(new RowStyle(SizeType.AutoSize)); };
            page.Controls.Add(col);
            return col;
        }

        // 言語を切り替える。画面だけ作り直し、サーバー・視聴者の接続・ログはそのまま続ける
        void OnLanguageChanged()
        {
            string code = L.Codes[Math.Max(0, cboLang.SelectedIndex)];
            if (code == L.Lang) return;
            L.Set(code);
            SaveUiChoice(st => st.Lang = code);
            BeginInvoke((Action)RebuildUi);   // 選択中のコンボボックス自身を作り直すので、イベントが終わってから
        }

        void OnThemeChanged()
        {
            string mode = Th.Modes[Math.Max(0, cboTheme.SelectedIndex)];
            if (mode == Th.Mode) return;
            Th.Set(mode);
            SaveUiChoice(st => st.Theme = mode);
            BeginInvoke((Action)RebuildUi);
        }

        // 言語・明るさの選択を保存する。設定の読み込み中（起動直後）なら、ここでは読み書きせず、読み込みが終わったときに反映する。
        // 読み込み中に別の場所で設定ファイルを作ると、キーが 2 組でき、画面の URL と保存された URL が食い違うことがあるため
        readonly object settingsGate = new object();
        readonly List<Action<Settings>> pendingUiChoices = new List<Action<Settings>>();
        void SaveUiChoice(Action<Settings> apply)
        {
            lock (settingsGate)
            {
                if (settings == null) { pendingUiChoices.Add(apply); return; }
                apply(settings);
                try { settings.Save(SettingsPath); } catch (Exception ex) { Log(L.T("設定を保存できませんでした：") + ex.Message); }
            }
        }

        void OnWindowsThemeChanged(object sender, Microsoft.Win32.UserPreferenceChangedEventArgs e)
        {
            if (Th.Mode != "" || e.Category != Microsoft.Win32.UserPreferenceCategory.General) return;
            UI(() =>
            {
                bool was = Th.Dark;
                Th.Set("");
                if (Th.Dark != was) RebuildUi();
            });
        }

        void RebuildUi()
        {
            int tab = tabs.SelectedIndex;
            string log = txtLog.Text;
            bool startOn = btnStart.Enabled, portOn = btnPort.Enabled, keyOn = btnNewKey.Enabled, listOn = btnPortList.Enabled, rulesOn = btnRules.Enabled;
            var size = ClientSize;

            SuspendLayout();
            var old = Controls.Cast<Control>().ToList();
            Controls.Clear();
            foreach (var c in old) c.Dispose();
            Font = new Font(L.FontName, 9.5f);
            BuildUi();
            ClientSize = size;
            tabs.SelectedIndex = tab;
            txtLog.Text = log; txtLog.SelectionStart = log.Length; txtLog.ScrollToCaret();
            btnStart.Enabled = startOn; btnPort.Enabled = portOn; btnNewKey.Enabled = keyOn; btnPortList.Enabled = listOn; btnRules.Enabled = rulesOn;
            btnStart.Text = server != null ? L.T("サーバー停止") : L.T("サーバー起動");
            ResumeLayout(true);
            Th.TitleBar(this);
            Invalidate(true);

            RenderProgress();
            if (!ready) { SetState(L.T("準備中"), Th.Dim); UpdateHealth(); return; }
            mape = MapE.Detect(net?.Ipv6);   // 回線名を新しい言語で作り直す
            GeoLookup.Clear();
            PopulateNetworks();
            RefreshInfo();
            selfInit = true; chkSelf.Checked = settings.SelfGlobal; selfInit = false;
            if (server == null) SetState(L.T("停止中"), Th.Dim);
            else SetState(L.T("配信待ち"), Warn);   // 次の状態取得（2 秒以内）で正しい表示に戻る
            UpdateReachLabels();
            UpdateHealth();
            _ = CheckFirewallAsync(false);
            _ = EnsureSelfAccessAsync(false);
            PollStatus();
        }

        // 上のひとこと：今どうなっているか、何をすればよいか
        void UpdateHealth()
        {
            if (lblHealth == null) return;
            string text; Color color;
            if (!ready) { text = L.T("準備中"); color = Th.Dim; }
            else if (server == null) { text = L.T("「サーバー起動」を押してください"); color = Th.Dim; }
            else if (lblAdvice.ForeColor == Bad) { text = L.T("⚠ パケットロスしている人がいます。OBS のビットレートを下げてください"); color = Bad; }
            else if (lblFirewall.ForeColor == Bad) { text = L.F("⚠ {0}（「ネットワーク」タブを確認してください）", L.T("ファイアウォールが設定されていません")); color = Bad; }
            else if (settings?.SelfGlobal == true && lblSelf.ForeColor == Bad) { text = L.F("⚠ {0}（「ネットワーク」タブを確認してください）", L.T("この PC から見る設定に問題があります")); color = Warn; }
            else if (server != null && videoCodec != null && videoCodec != "H264") { text = L.F("ℹ 映像が {0} です。見る人の PC によっては、音だけ出て黒い画面になります（確実なのは H.264）", videoCodec == "H265" ? "H.265 (HEVC)" : videoCodec); color = Warn; }
            else if (reachAt != null) { text = L.T("✔ 準備OK：URL を VRChat に貼れば見られます"); color = Ok; }
            else if (upnpMode == UpnpMode.Mapped) { text = L.T("✔ 動いています（外から届くかは、外から接続が来ると確認できます）"); color = Ok; }
            else { text = L.F("ℹ 動いています。ルーターでポート開放（TCP {0} → {1}）がまだなら、してください。外から接続が来ると「✔ 準備OK」になります", settings?.RtspPort, net?.LanIp ?? "?"); color = Th.Fore; }
            if (lblHealth.Text != text) { lblHealth.Text = text; FitHealth(); }
            lblHealth.ForeColor = color;
        }

        // 上のひとことは長くなることがあるので、幅に合わせて折り返し、高さを合わせる
        void FitHealth()
        {
            if (lblHealth == null || lblHealth.Width <= 40) return;
            int w = lblHealth.Width - lblHealth.Padding.Horizontal;
            var sz = TextRenderer.MeasureText(lblHealth.Text.Length > 0 ? lblHealth.Text : " ", lblHealth.Font, new Size(w, int.MaxValue), TextFormatFlags.WordBreak);
            int h = Math.Max(34, sz.Height + lblHealth.Padding.Vertical + 4);
            if (lblHealth.Height != h) lblHealth.Height = h;
        }

        GroupBox Group(string title, out TableLayoutPanel t)
        {
            var g = new ThemedGroup { Text = title, Dock = DockStyle.Top, AutoSize = true, Padding = new Padding(8, 6, 8, 8), Margin = new Padding(3, 6, 3, 3) };
            t = new TableLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, ColumnCount = 3 };
            t.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 150));
            t.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            t.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            g.Controls.Add(t);
            return g;
        }

        TextBox AddCopyRow(TableLayoutPanel t, string label)
        {
            var tb = new TextBox { ReadOnly = true, Dock = DockStyle.Fill, BackColor = Th.Box, Font = new Font("Consolas", 10f) };
            var b = new Button { Text = L.T("コピー"), AutoSize = true };
            b.Click += (s, e) =>
            {
                if (string.IsNullOrEmpty(tb.Text)) return;
                try { Clipboard.SetText(tb.Text); Flash(b); } catch { }
            };
            t.Controls.Add(new Label { Text = label, AutoSize = true, Margin = new Padding(3, 7, 3, 3) }, 0, t.RowCount);
            t.Controls.Add(tb, 1, t.RowCount);
            t.Controls.Add(b, 2, t.RowCount);
            t.RowCount++;
            return tb;
        }

        Label AddValueRow(TableLayoutPanel t, string label, string value)
        {
            var v = new Label { Text = value, AutoSize = true, Margin = new Padding(3, 6, 3, 3), MaximumSize = new Size(560, 0) };
            WrapTo(v);
            AddControlRow(t, label, v);
            return v;
        }

        void AddControlRow(TableLayoutPanel t, string label, Control c)
        {
            t.Controls.Add(new Label { Text = label, AutoSize = true, Margin = new Padding(3, 6, 3, 3) }, 0, t.RowCount);
            t.Controls.Add(c, 1, t.RowCount);
            t.SetColumnSpan(c, 2);
            t.RowCount++;
        }

        void AddNote(TableLayoutPanel t, string text)
        {
            var l = new Label { Text = text, AutoSize = true, ForeColor = Th.Dim, MaximumSize = new Size(700, 0), Margin = new Padding(3, 4, 3, 2) };
            WrapTo(l);
            t.Controls.Add(l, 0, t.RowCount); t.SetColumnSpan(l, 3); t.RowCount++;
        }

        // 文を入れ物の幅で折り返す（窓を狭くしても右が切れないように）
        readonly List<Label> wrapLabels = new List<Label>();
        void WrapTo(Label l) => wrapLabels.Add(l);

        void FitWraps()
        {
            foreach (var l in wrapLabels)
            {
                if (l.IsDisposed || l.Parent == null) continue;
                Control page = l.Parent;
                while (page != null && !(page is TabPage)) page = page.Parent;
                if (page == null || page.ClientSize.Width <= 0) continue;
                int x = page.PointToClient(l.Parent.PointToScreen(l.Location)).X;
                int w = Math.Max(120, page.ClientSize.Width - x - 30);
                if (l.MaximumSize.Width != w) l.MaximumSize = new Size(w, 0);
            }
        }

        async void Flash(Button b)
        {
            var old = b.Text; b.Text = L.T("コピー済み"); b.Enabled = false;
            await Task.Delay(1000);
            b.Text = old; b.Enabled = true;
        }

        void UI(Action a) { if (IsDisposed) return; if (InvokeRequired) BeginInvoke(a); else a(); }
        void Progress(string s) => UI(() => { progressText = s; RenderProgress(); });

        void RenderProgress()
        {
            string text = updateCancellation == null ? progressText : updateLength > 0
                ? L.F("更新をダウンロード中... {0}%", updateReceived * 100 / updateLength)
                : L.F("更新をダウンロード中... {0:0.0} MB", updateReceived / (1024.0 * 1024));
            lblProgress.Text = text;
            lblProgress.Visible = text.Length > 0;
        }

        void Log(string line)
        {
            if (settings != null && !string.IsNullOrEmpty(settings.PublishPass)) line = line.Replace(settings.PublishPass, "********");
            UI(() =>
            {
                if (txtLog.TextLength > 200_000) txtLog.Text = txtLog.Text.Substring(100_000);
                txtLog.AppendText(line + Environment.NewLine);
            });
        }

        static T RunSta<T>(Func<T> f)
        {
            T result = default; Exception ex = null;
            var th = new Thread(() => { try { result = f(); } catch (Exception e) { ex = e; } });
            th.SetApartmentState(ApartmentState.STA);
            th.Start(); th.Join();
            if (ex != null) throw ex;
            return result;
        }

        // ================================================================ 準備（起動時）
        async Task PrepareAsync()
        {
            SetState(L.T("準備中"), Th.Dim);
            try
            {
                await Task.Run(() =>
                {
                    Progress(L.T("設定を読み込み中..."));
                    bool created;
                    lock (settingsGate)
                    {
                        var loaded = Settings.LoadOrCreate(SettingsPath, out created);
                        foreach (var apply in pendingUiChoices) apply(loaded);   // 読み込み中に選ばれた言語・明るさ
                        pendingUiChoices.Clear();
                        settings = loaded;
                    }
                    Api.Password = settings.ApiPass;
                    if (created) Log(L.T("新しいキーとパスワードを生成しました"));

                    Progress(L.T("ネットワークを確認中..."));
                    net = NetInfo.Detect(settings.Adapter);
                    mape = MapE.Detect(net.Ipv6);
                    if (mape != null && !mape.Contains(settings.RtspPort))
                    {
                        int old = settings.RtspPort;
                        settings.RtspPort = mape.PickPort();
                        Log(L.F("ポート {0} は {1} で使えない範囲のため {2} に変更しました", old, mape.Name, settings.RtspPort));
                    }
                    lock (settingsGate) settings.Save(SettingsPath);

                    if (!MediaMtx.IsIntact(MtxDir))
                    {
                        // 前回の異常終了で古い mediamtx.exe が動いたままだと、上書きできずに準備が失敗するので先に止める
                        MediaMtx.KillOrphans(MtxExe);
                        if (!MediaMtx.ExtractBundled(MtxDir, Progress)) MediaMtx.Download(MtxDir, Progress);
                    }
                    MediaMtx.WriteConfig(ConfigPath, settings);

                    Progress(L.T("グローバル IP を確認中..."));
                    net.DetectGlobalIp();
                    net.DetectDoubleNat();
                });
                ready = true;
                PopulateNetworks();
                lastNetSignature = NetSignature();
                NetworkChange.NetworkAddressChanged += OnSystemNetworkChanged;
                FormClosed += (s2, e2) => NetworkChange.NetworkAddressChanged -= OnSystemNetworkChanged;
                RefreshInfo();
                SetState(L.T("停止中"), Th.Dim);
                Progress("");
                btnStart.Enabled = btnPort.Enabled = btnNewKey.Enabled = btnRules.Enabled = true;
                btnPortList.Enabled = mape != null;
                _ = RefreshRuleCountAsync(await CheckFirewallAsync(false));
                StartCategoryWatch();
                selfInit = true; chkSelf.Checked = settings.SelfGlobal; selfInit = false;
                await EnsureSelfAccessAsync(false);
                StartGlobalIpWatch();
                // 前回強制終了などで残った UPnP の登録を消す
                if (File.Exists(UpnpRecordPath)) await Task.Run(() => RemoveUpnpMapping());
            }
            catch (Exception ex)
            {
                SetState(L.T("エラー"), Bad);
                btnRules.Enabled = settings != null;   // 設定を読めていれば、準備に失敗しても規則は消せる
                Progress(ex.Message);
                Log(L.T("準備に失敗: ") + ex);
                MessageBox.Show(this, L.T("準備に失敗しました。\n\n") + ex.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
            finally { preparing = false; }
        }

        void RefreshInfo()
        {
            if (settings == null) return;
            string path = "live/" + settings.StreamKey;
            txtObsServer.Text = "rtmp://127.0.0.1/live";
            txtObsKey.Text = $"{settings.StreamKey}?user=obs&pass={settings.PublishPass}";
            txtUrlWan.Text = net?.GlobalIp != null ? $"rtspt://{net.GlobalIp}:{settings.RtspPort}/{path}" : L.T("（グローバル IP を取得できませんでした）");
            txtUrlLan.Text = net?.LanIp != null ? $"rtspt://{net.LanIp}:{settings.RtspPort}/{path}" : "";

            lblLine.Text = mape != null
                ? L.F("{0}（MAP-E：IPv4 を共有。使えるポートは {1} 区間）", mape.Name, mape.Ranges.Count) + (mape.Verified ? "" : L.T("　※ポート計算は未検証"))
                : L.T("MAP-E ではない、または判別できない（通常はどのポートも使えます）");
            txtPort.Text = settings.RtspPort.ToString();
            txtPort.ForeColor = (mape != null && !mape.Contains(settings.RtspPort)) ? Bad : Th.Fore;

            var warns = new List<string>();
            if (net?.Fallback == true)
                warns.Add(L.F("選んだネットワーク（{0}）が見つからないため、{1} を使っています。", settings.Adapter, net.AdapterName ?? L.T("なし")));
            if (net?.LanIp == null)
                warns.Add(L.T("インターネットにつながっているネットワークが見つかりません。"));
            if (mape != null && !mape.Contains(settings.RtspPort))
                warns.Add(L.F("ポート {0} は使えない範囲です。外からつながりません。", settings.RtspPort));
            if (net?.OuterRouter != null)
                warns.Add(L.F("ルーターが 2 段になっている可能性があります（この PC → {0} → {1}）。", net.Gateway, net.OuterRouter) +
                          L.F("外側のルーター（{0}）でも TCP {1} を、内側のルーターの WAN 側 IP へ転送する設定が必要です。", net.OuterRouter, settings.RtspPort) +
                          L.T("内側のルーターがポート開放（UPnP）に対応していない場合は、PC を外側のルーターに直接つないでください。"));
            if (unusedRules > 0)
                warns.Add(L.F("使っていない規則が {0} 件あります。「規則の管理」から削除できます。", unusedRules));
            lblWarn.Text = string.Join(Environment.NewLine + Environment.NewLine, warns);
        }

        void SetState(string text, Color color) => UI(() => { lblState.Text = text; lblState.ForeColor = color; });

        // ================================================================ 使うネットワーク
        bool populating;
        string lastNetSignature = "";
        System.Windows.Forms.Timer netDebounce;

        static string NetSignature() =>
            string.Join("|", NetInfo.Candidates().Select(c => $"{c.Name}={c.Ip}/{c.Gateway}/{c.IsDefault}"));

        void PopulateNetworks()
        {
            populating = true;
            try
            {
                var cands = NetInfo.Candidates();
                cboNet.Items.Clear();
                var auto = cands.FirstOrDefault(c => c.IsDefault);
                cboNet.Items.Add(new NetItem { Name = "", Text = L.T("自動（既定の経路") + (auto != null ? L.F("：{0} {1}", auto.Name, auto.Ip) : "") + L.T("）") });
                foreach (var c in cands) cboNet.Items.Add(new NetItem { Name = c.Name, Text = c.Label });
                if (!string.IsNullOrEmpty(settings.Adapter) && !cands.Any(c => c.Name == settings.Adapter))
                    cboNet.Items.Add(new NetItem { Name = settings.Adapter, Text = L.F("{0}（今はつながっていない）", settings.Adapter) });
                cboNet.SelectedIndex = Math.Max(0, cboNet.Items.Cast<NetItem>().ToList().FindIndex(i => i.Name == (settings.Adapter ?? "")));
                cboNet.Enabled = true;
            }
            finally { populating = false; }
        }

        class NetItem { public string Name, Text; public override string ToString() => Text; }
        class SelfAddr { public string Ip; }

        async void OnNetworkSelected()
        {
            if (populating || !ready) return;
            var item = cboNet.SelectedItem as NetItem;
            if (item == null || item.Name == (settings.Adapter ?? "")) return;
            settings.Adapter = item.Name;
            settings.Save(SettingsPath);
            await ApplyNetworkChangeAsync(L.T("使うネットワークを変更"));
        }

        void OnSystemNetworkChanged(object sender, EventArgs e)
        {
            UI(() =>
            {
                if (netDebounce == null)
                {
                    netDebounce = new System.Windows.Forms.Timer { Interval = 3000 };
                    netDebounce.Tick += async (s, e2) =>
                    {
                        netDebounce.Stop();
                        string sig = await Task.Run(() => NetSignature());
                        if (sig == lastNetSignature) return;
                        lastNetSignature = sig;
                        await ApplyNetworkChangeAsync(L.T("ネットワークの接続が変わりました"));
                    };
                }
                netDebounce.Stop(); netDebounce.Start();   // 連続した変化は最後の 1 回にまとめる
            });
        }

        // 選ばれたネットワークで、LAN の URL・回線・ルーター（UPnP）を作り直す
        async Task ApplyNetworkChangeAsync(string reason)
        {
            if (!ready) return;
            var old = net;
            var fresh = await Task.Run(() =>
            {
                var n = NetInfo.Detect(settings.Adapter);
                n.DetectGlobalIp();
                if (n.GlobalIp == null) n.GlobalIp = old?.GlobalIp;
                n.DetectDoubleNat();
                return n;
            });
            net = fresh;
            mape = MapE.Detect(net.Ipv6) ?? mape;
            btnPortList.Enabled = mape != null;
            lastNetSignature = await Task.Run(() => NetSignature());
            PopulateNetworks();
            RefreshInfo();
            Log(L.F("{0}：{1}（{2}）", reason, net.AdapterName ?? L.T("なし"), net.LanIp ?? "-") + (net.Fallback ? L.T("　※選んだネットワークがないため自動で選択") : ""));

            // 経路が変わったら、外から届くかは確認し直し。ルーター（UPnP）は新しいネットワークに合わせて自動で登録し直す
            // （以前のネットワーク向けの登録は消さない。「規則の管理」で未使用として見える）
            if (old?.LanIp != net.LanIp || old?.AdapterName != net.AdapterName) ResetReach();
            if (server != null) await ApplyUpnpAsync();
            else { upnpMode = UpnpMode.NotYet; UpdateReachLabels(); }
            await RefreshRuleCountAsync(await CheckFirewallAsync(false));
        }

        // ================================================================ 外から届くか（実際に届いた接続で判定）
        enum UpnpMode { NotYet, Mapped, Manual, Failed }
        UpnpMode upnpMode = UpnpMode.NotYet;
        string upnpDetail = "";
        DateTime? reachAt;
        string reachFrom;
        Label lblReach;
        static readonly System.Text.RegularExpressions.Regex ConnOpened =
            new System.Text.RegularExpressions.Regex(@"^\d{4}/\d\d/\d\d \d\d:\d\d:\d\d INF \[RTSP\] \[conn \[?([0-9a-fA-F\.:]+?)\]?:(\d+)\] opened$");

        void ResetReach() { reachAt = null; reachFrom = null; }

        // MediaMTX のログから、外（プライベートでない IP）からの接続を拾う
        void CheckReach(string line)
        {
            var m = ConnOpened.Match(line);
            if (!m.Success || !System.Net.IPAddress.TryParse(m.Groups[1].Value, out var ip)) return;
            if (System.Net.IPAddress.IsLoopback(ip) || NetInfo.IsPrivate(ip)) return;
            if (ip.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork && ip.ToString() == net?.GlobalIp) return;
            UI(() => { reachAt = DateTime.Now; reachFrom = ip.ToString(); UpdateReachLabels(); });
        }

        void UpdateReachLabels()
        {
            if (lblReach == null || settings == null) return;
            int port = settings.RtspPort; string lan = net?.LanIp;
            if (reachAt != null) { lblReach.Text = L.F("届いている（{0:HH:mm:ss} に {1} から接続あり）", reachAt, reachFrom); lblReach.ForeColor = Ok; }
            else if (server == null) { lblReach.Text = L.T("サーバー起動中に外から接続があると、ここに表示します"); lblReach.ForeColor = Th.Fore; }
            else { lblReach.Text = L.T("まだ確認できていない（外から接続があると表示します。ポートチェックのサイトでも確認できます）"); lblReach.ForeColor = Th.Fore; }

            switch (upnpMode)
            {
                case UpnpMode.NotYet:
                    lblUpnp.Text = L.T("サーバー起動時に設定"); lblUpnp.ForeColor = Th.Fore; break;
                case UpnpMode.Mapped:
                    lblUpnp.Text = L.T("成功（") + upnpDetail + L.T("）"); lblUpnp.ForeColor = Ok; break;
                case UpnpMode.Manual:
                    if (reachAt != null) { lblUpnp.Text = L.F("使わない（{0} は既定の経路ではないため）。ルーターでの開放は済んでいます", net?.AdapterName); lblUpnp.ForeColor = Ok; }
                    else { lblUpnp.Text = L.F("使わない（{0} は既定の経路ではないため）。ルーターで TCP {1} → {2}:{3} を開放しておいてください（済んでいればそのままで大丈夫）", net?.AdapterName, port, lan, port); lblUpnp.ForeColor = Th.Fore; }
                    break;
                case UpnpMode.Failed:
                    if (reachAt != null) { lblUpnp.Text = L.F("失敗（{0}）。ただし外から届いているので問題ありません", upnpDetail); lblUpnp.ForeColor = Ok; }
                    else { lblUpnp.Text = L.F("自動ではできませんでした（{0}）。ルーターで TCP {1} → {2}:{3} を手動で開放しておいてください（済んでいればそのままで大丈夫）", upnpDetail, port, lan, port); lblUpnp.ForeColor = Th.Fore; }
                    break;
            }
        }

        // ルーターへのポート開放（UPnP）。既定の経路でないネットワークでは使わない（どのルーターに登録されるか保証できないため）
        (Task Task, int Port, string Lan) upnpMapping;   // 登録中のもの。終わる前に閉じても、登録だけが残らないように
        async Task ApplyUpnpAsync()
        {
            int port = settings.RtspPort;
            string lan = net?.LanIp;
            Progress(L.T("ルーターのポート開放（UPnP）を設定中..."));
            try
            {
                if (lan == null) throw new Exception(L.T("LAN IP が分かりません"));
                if (!net.IsDefault) { upnpMode = UpnpMode.Manual; return; }
                var mapping = Task.Run(() =>
                {
                    var detail = RunSta(() => Upnp.Map(port, lan));
                    try { Upnp.SaveRecord(UpnpRecordPath, port, lan); } catch { }
                    return detail;
                });
                upnpMapping = (mapping, port, lan);
                upnpDetail = await mapping;
                upnpMode = UpnpMode.Mapped;
                Log(L.T("ルーター（UPnP）：") + upnpDetail);
                if (server == null || stopping) RemoveUpnpMapping();   // 登録を待つ間にサーバーが止まっていた
            }
            catch (Exception ex)
            {
                upnpMode = UpnpMode.Failed; upnpDetail = ex.Message;
            }
            finally { UpdateReachLabels(); Progress(""); }
        }

        // ================================================================ 回線の速度（リンク速度と、今の送受信量）
        System.Windows.Forms.Timer speedTimer;
        Dictionary<string, (double Sent, double Received)> prevBytes = new Dictionary<string, (double, double)>();
        DateTime prevBytesAt;
        Dictionary<string, double[]> wifiRates = new Dictionary<string, double[]>();
        int speedTick;
        bool speedBusy;

        void StartSpeedWatch()
        {
            speedTimer = new System.Windows.Forms.Timer { Interval = 2000 };
            speedTimer.Tick += async (s, e) =>
            {
                if (SpeedVisible) await UpdateSpeedAsync();
                else { prevBytesAt = default; speedTick = 0; UpdateHealth(); }   // 見えていない間は測らない。次に見えたら測り直す
            };
            speedTimer.Start();
        }

        bool SpeedVisible => tabs.SelectedTab == tabNet && WindowState != FormWindowState.Minimized;

        // 「ネットワーク」タブを開いたとき、次の 2 秒を待たずに出す
        void ShowSpeedNow()
        {
            if (speedTimer == null) return;
            speedTimer.Stop(); speedTimer.Start();
            _ = UpdateSpeedAsync();
        }

        async Task UpdateSpeedAsync()
        {
            if (speedBusy) return;
            speedBusy = true;
            try
            {
                bool refreshWifi = speedTick++ % 5 == 0;   // Wi-Fi のリンク速度は 10 秒ごと
                var (ads, wr) = await Task.Run(() =>
                {
                    var list = LinkSpeed.Adapters();
                    return (list, refreshWifi && list.Any(a => a.Wireless) ? LinkSpeed.WifiRates() : null);   // 有線だけの PC では netsh を動かさない
                });
                if (wr != null) wifiRates = wr;
                var now = DateTime.UtcNow;
                double sec = prevBytesAt == default ? 0 : (now - prevBytesAt).TotalSeconds;
                var lines = new List<string>();
                foreach (var a in ads)
                {
                    string link = a.Wireless && wifiRates.TryGetValue(a.Name, out var r)
                        ? L.F("リンク 送信 {0:0} / 受信 {1:0} Mbps", r[1], r[0])
                        : L.F("リンク {0:0} Mbps", a.LinkMbps);
                    string now2 = "";
                    if (sec > 0 && prevBytes.TryGetValue(a.Name, out var pb) && a.Sent >= pb.Sent && a.Received >= pb.Received)
                        now2 = L.F("　今の通信 送信 {0:0.0} / 受信 {1:0.0} Mbps", (a.Sent - pb.Sent) * 8 / sec / 1e6, (a.Received - pb.Received) * 8 / sec / 1e6);
                    bool used = a.Name == net?.AdapterName;
                    lines.Add(L.F("{0}{1}：{2}{3}", (used ? "▶ " : "　 "), a.Name, link, now2));
                }
                prevBytes = ads.ToDictionary(a => a.Name, a => (a.Sent, a.Received));
                prevBytesAt = now;
                lblSpeed.Text = lines.Count > 0 ? string.Join(Environment.NewLine, lines) : L.T("つながっているネットワークがありません");
            }
            catch { }
            finally { speedBusy = false; UpdateHealth(); }
        }

        // ================================================================ 視聴者ごとの取りこぼし（MediaMTX のログから判定）
        readonly Dictionary<string, double> rateAvg = new Dictionary<string, double>();
        readonly Dictionary<string, int> behindCount = new Dictionary<string, int>();
        double inAvg;   // OBS からの入力の、ならした速度
        readonly Dictionary<string, DateTime> firstSeen = new Dictionary<string, DateTime>();   // 視聴者がつないだ時刻
        DateTime onlineSince = DateTime.MaxValue;                                                // 配信が始まった時刻
        const double WarmupSec = 10;   // つないだ直後・配信を始めた直後は速度が立ち上がっていないので、この秒数は判定しない

        // 一覧の列の幅を、一覧の幅に合わせて割り振る（横スクロールを出さない）
        static readonly double[] ViewerColShare = { 0.20, 0.19, 0.31, 0.10, 0.20 };
        void FitViewerColumns()
        {
            if (lvViewers == null || lvViewers.Columns.Count < 5) return;
            int total = lvViewers.ClientSize.Width - 4;
            if (total < 200) return;
            int used = 0;
            for (int i = 0; i < 4; i++) { int w = (int)(total * ViewerColShare[i]); lvViewers.Columns[i].Width = w; used += w; }
            lvViewers.Columns[4].Width = total - used;
        }

        // 回線の種類（VPN・データセンター・モバイル）を IP から推定した説明
        static string LineText(IpGeo g)
        {
            if (g == null) return L.T("確認中...");
            if (string.IsNullOrEmpty(g.Isp) && string.IsNullOrEmpty(g.Country)) return L.T("不明");
            var tags = new List<string>();
            if (g.Proxy) tags.Add(L.T("VPN"));
            else if (g.Hosting || LooksLikeRelay(g.Isp)) tags.Add(L.T("VPN・加速器の可能性"));
            if (g.Mobile) tags.Add(L.T("モバイル"));
            return (tags.Count > 0 ? "[" + string.Join("・", tags) + "] " : "") + g.Isp;
        }

        // 加速器・VPN・クラウドでよく使われる回線の会社（情報サービスがデータセンターと判定しないことがあるため）
        static readonly string[] RelayIsps = { "zenlayer", "tencent", "alibaba", "aliyun", "huawei cloud", "ucloud", "baidu", "cloudflare", "amazon",
            "google", "microsoft", "oracle", "akamai", "linode", "digitalocean", "vultr", "choopa", "ovh", "hetzner", "m247", "datacamp", "cdn77",
            "leaseweb", "psychz", "cogent", "gcore", "g-core", "dmit", "bandwagon", "it7", "kaopu", "ctg server", "pccw global" };
        static bool LooksLikeRelay(string isp) => !string.IsNullOrEmpty(isp) && RelayIsps.Any(k => isp.IndexOf(k, StringComparison.OrdinalIgnoreCase) >= 0);

        static string RegionText(IpGeo g)
        {
            if (g == null) return "";
            var parts = new[] { g.Country, g.Region }.Where(x => !string.IsNullOrEmpty(x)).Distinct();
            return string.Join(" ", parts);
        }

        // 接続元がこの PC 自身か（グローバル IP の住所経由、LAN の IP、ループバック）
        bool IsSelfAddr(string addr, HashSet<string> localAddrs)
        {
            int c = addr.LastIndexOf(':');
            string ip = (c > 0 ? addr.Substring(0, c) : addr).Trim('[', ']');
            if (ip == "127.0.0.1" || ip == "::1" || ip == net?.GlobalIp || ip == net?.LanIp) return true;
            return localAddrs.Contains(ip);
        }

        // この PC のすべての住所（状態の更新 1 回につき 1 回だけ調べる。視聴者ごとに調べると、人数が多いとき画面が重くなる）
        static HashSet<string> LocalAddrs()
        {
            try
            {
                return new HashSet<string>(System.Net.NetworkInformation.NetworkInterface.GetAllNetworkInterfaces()
                    .SelectMany(n => n.GetIPProperties().UnicastAddresses).Select(u => u.Address.ToString()));
            }
            catch { return new HashSet<string>(); }
        }

        // ================================================================ この PC からもグローバル IP の URL で見る
        bool selfInit, selfBusy;
        System.Windows.Forms.Timer globalIpTimer;

        async Task OnSelfToggledAsync()
        {
            if (selfInit || settings == null) return;
            settings.SelfGlobal = chkSelf.Checked;
            settings.Save(SettingsPath);
            if (settings.SelfGlobal) await EnsureSelfAccessAsync(true);
            else
            {
                var lb = await Task.Run(() => SelfAccess.Find());
                if (lb != null && lb.Addresses.Count > 0)
                {
                    lblSelf.Text = L.T("仮想アダプターの住所を外しています（UAC が出たら「はい」）...");
                    string err = null;
                    bool ok = await Task.Run(() => SelfAccess.ApplyElevated(null, out err));
                    Log(ok ? L.T("この PC 用の住所を外しました") : L.T("この PC 用の住所を外せませんでした：") + err);
                }
                await EnsureSelfAccessAsync(false);
            }
        }

        // 仮想アダプター（Microsoft KM-TEST Loopback Adapter）を追加し、今のグローバル IP も付ける（UAC 1 回）
        async Task AddLoopbackAsync()
        {
            if (selfBusy) return;
            selfBusy = true; btnAddLoopback.Enabled = false;
            try
            {
                lblSelf.Text = L.T("仮想アダプターを追加しています（UAC が出たら「はい」）..."); lblSelf.ForeColor = Th.Fore;
                string err = null, g = net?.GlobalIp;
                bool ok = await Task.Run(() => SelfAccess.AddAdapterElevated(g, out err));
                Log(ok ? L.T("仮想アダプターを追加しました") : L.T("仮想アダプターを追加できませんでした：") + err);
                if (!ok) { lblSelf.Text = L.T("仮想アダプターを追加できませんでした：") + err; lblSelf.ForeColor = Bad; return; }
            }
            finally { selfBusy = false; btnAddLoopback.Enabled = true; }
            await EnsureSelfAccessAsync(server != null);
        }

        // 仮想アダプターに今のグローバル IP が付いているかを確かめ、allowUac なら足りない分を設定する
        async Task EnsureSelfAccessAsync(bool allowUac)
        {
            if (settings == null) return;
            if (selfBusy)
            {
                // 裏の確認の最中でも、UAC を出して設定する呼び出し（サーバー起動時など）は飛ばさない
                // 待つのは 30 秒まで（前の UAC の画面が開いたままのときなど）。過ぎたら従来どおり飛ばす
                if (!allowUac) return;
                for (int i = 0; selfBusy && i < 150; i++) await Task.Delay(200);
                if (selfBusy) return;
            }
            selfBusy = true;
            try
            {
                var lb = await Task.Run(() => SelfAccess.Find());
                string g = net?.GlobalIp;
                btnAddLoopback.Visible = lb == null && settings.SelfGlobal;
                if (!settings.SelfGlobal)
                {
                    lblSelf.Text = L.T("オフ：この PC では「同じ LAN 内」の URL を使ってください");
                    lblSelf.ForeColor = Th.Fore; return;
                }
                if (lb == null)
                {
                    lblSelf.Text = L.T("この PC から見るには、仮想アダプターが必要です。下の「仮想アダプターを追加する」を押してください（UAC が 1 回出ます）");
                    lblSelf.ForeColor = Warn; return;
                }
                if (g == null) { lblSelf.Text = L.T("グローバル IP が分からないため、まだ設定できません"); lblSelf.ForeColor = Warn; return; }
                bool set = lb.Addresses.Count == 1 && lb.Addresses[0] == g;
                if (!set && allowUac)
                {
                    lblSelf.Text = L.F("仮想アダプター（{0}）に {1} を設定しています（UAC が出たら「はい」）...", lb.Name, g);
                    lblSelf.ForeColor = Th.Fore;
                    string err = null;
                    set = await Task.Run(() => SelfAccess.ApplyElevated(g, out err));
                    Log(set ? L.F("この PC 用の住所：{0} に {1} を設定しました", lb.Name, g) : L.T("この PC 用の住所を設定できませんでした：") + err);
                    if (!set) { lblSelf.Text = L.T("設定できませんでした（") + err + L.T("）"); lblSelf.ForeColor = Bad; return; }
                }
                if (!set) { lblSelf.Text = L.F("未設定：サーバー起動時に、仮想アダプター（{0}）に {1} を設定します（UAC が出ます）", lb.Name, g); lblSelf.ForeColor = Th.Fore; return; }
                if (server != null)
                {
                    int port = settings.RtspPort;
                    // 住所を付けた直後は数秒使えないことがあるので、何回か試す
                    bool ok = false;
                    for (int i = 0; i < 5 && !ok; i++)
                    {
                        if (i > 0) { lblSelf.Text = L.F("この PC からの接続を確認中...（{0}/5）", i + 1); await Task.Delay(1500); }
                        ok = await Task.Run(() => SelfAccess.CanConnect(g, port));
                    }
                    lblSelf.Text = ok ? L.T("有効：この PC からもインターネット越しの URL で見られます（接続を確認済み）")
                                      : L.F("設定済みですが、この PC から {0}:{1} につながりません。ログを確認してください", g, port);
                    lblSelf.ForeColor = ok ? Ok : Bad;
                }
                else { lblSelf.Text = L.F("設定済み（{0} に {1}）。サーバー起動後に接続を確認します", lb.Name, g); lblSelf.ForeColor = Ok; }
            }
            finally { selfBusy = false; }
        }

        // グローバル IP が変わっていないか、5 分ごとに確認する。変わったら URL とこの PC 用の住所を更新する
        void StartGlobalIpWatch()
        {
            globalIpTimer = new System.Windows.Forms.Timer { Interval = 5 * 60 * 1000 };
            globalIpTimer.Tick += async (s, e) =>
            {
                if (net == null) return;
                var probe = new NetInfo();
                await Task.Run(() => probe.DetectGlobalIp());
                if (probe.GlobalIp == null || probe.GlobalIp == net.GlobalIp) return;
                Log(L.F("グローバル IP が変わりました：{0} → {1}（URL が変わります）", net.GlobalIp, probe.GlobalIp));
                net.GlobalIp = probe.GlobalIp;
                ResetReach();
                RefreshInfo();
                UpdateReachLabels();
                await EnsureSelfAccessAsync(true);
            };
            globalIpTimer.Start();
        }

        // ================================================================ ファイアウォール（ネットワークの種類も確認）
        string netCategory;
        bool fwChecking;
        System.Windows.Forms.Timer categoryTimer;

        // 使っているネットワークの種類（パブリック／プライベート）で、受信 TCP ポートが許可されているかを確かめて表示する。
        // fix = true なら、足りないときに UAC で規則を追加する（サーバー起動時）
        // 戻り値は読んだ規則の一覧（読むのに 2 秒ほどかかるので使い回す）。読めなかった・規則を変えたときは null
        async Task<List<FwRule>> CheckFirewallAsync(bool fix)
        {
            if (settings == null) return null;
            if (fwChecking)
            {
                // 裏の確認（15 秒ごと・起動直後）の最中でも、サーバー起動時の追加は飛ばさない。終わるのを待ってからやり直す
                // ただし PowerShell が固まったときに起動ごと止まらないよう、待つのは 30 秒まで（過ぎたら従来どおり飛ばす）
                if (!fix) return null;
                for (int i = 0; fwChecking && i < 150; i++) await Task.Delay(200);
                if (fwChecking) return null;
            }
            fwChecking = true;
            int port = settings.RtspPort;
            string adapter = net?.AdapterName;
            List<FwRule> result = null;
            try
            {
                if (fix) Progress(L.T("ファイアウォールを確認中..."));
                var (rules, cat) = await Task.Run(() => (Firewall.List(), Firewall.Category(adapter)));
                netCategory = cat; result = rules.Count > 0 ? rules : null;   // 読み取りに失敗したときも空になるので、空なら使い回さない
                string where = L.F("このネットワーク（{0}）：{1}", adapter, Firewall.CategoryJa(cat));
                bool ok = Firewall.HasRule(port, rules, cat);
                if (!ok && fix)
                {
                    result = null;
                    if (Firewall.SavedButInactive(port, rules) && rules.Any(r => r.Matches(port) && r.Covers(cat)))
                        throw new Exception(L.T("規則は保存されていますが、Windows に適用されていません。PC を再起動してください"));
                    Progress(L.T("ファイアウォール規則を追加します（UAC が出たら「はい」）"));
                    string err = null;
                    ok = await Task.Run(() => Firewall.ApplyElevated(null, port, out err, MtxExe));   // すべてのネットワークで有効な規則を作る
                    if (!ok) throw new Exception(err);
                    netCategory = cat;
                }
                if (ok) { lblFirewall.Text = L.F("設定済み（受信 TCP {0}、すべてのネットワーク）　{1}", port, where); lblFirewall.ForeColor = Ok; }
                else
                {
                    bool otherOnly = rules.Any(r => r.Matches(port) && r.Active);
                    lblFirewall.Text = (otherOnly
                        ? L.F("TCP {0} の許可規則はありますが、{1} ネットワークでは無効です。", port, Firewall.CategoryJa(cat))
                        : L.F("TCP {0} が許可されていません。", port)) +
                        (server != null ? L.T("「サーバー停止」→「サーバー起動」で追加します") : L.T("サーバー起動時に追加します")) + $"　{where}";
                    lblFirewall.ForeColor = Bad;
                }
            }
            catch (Exception ex)
            {
                lblFirewall.Text = L.T("未設定（") + ex.Message + L.T("）。外からつながりません"); lblFirewall.ForeColor = Bad;
            }
            finally { fwChecking = false; if (fix) Progress(""); }
            return result;
        }

        // ネットワークの種類（パブリック／プライベート）が変わっていないか、15 秒ごとに見る
        void StartCategoryWatch()
        {
            categoryTimer = new System.Windows.Forms.Timer { Interval = 15000 };
            int tick = 0;
            categoryTimer.Tick += async (s, e) =>
            {
                // 1 分ごとに「この PC から見られるか」を確かめ直す（一時的な失敗から自動で戻すため）
                if (++tick % 4 == 0 && server != null && settings?.SelfGlobal == true) await EnsureSelfAccessAsync(false);
                if (fwChecking || net?.AdapterName == null) return;
                string adapter = net.AdapterName;
                string cat = await Task.Run(() => Firewall.Category(adapter));
                if (cat == netCategory) return;
                if (netCategory != null) Log(L.F("ネットワークの種類が変わりました：{0} {1} → {2}", adapter, Firewall.CategoryJa(netCategory), Firewall.CategoryJa(cat)));
                await CheckFirewallAsync(false);
            };
            categoryTimer.Start();
        }

        // ================================================================ サーバー起動・停止
        async Task StartServerAsync()
        {
            if (!ready || startingServer) return;
            startingServer = true;
            try { await StartServerCoreAsync(); }
            finally { startingServer = false; }
        }

        async Task StartServerCoreAsync()
        {
            btnStart.Enabled = btnPort.Enabled = btnNewKey.Enabled = false;
            SetState(L.T("起動中"), Th.Dim);
            int port = settings.RtspPort;
            string lan = net?.LanIp;
            // ファイアウォール
            await CheckFirewallAsync(true);
            await EnsureSelfAccessAsync(true);

            // UPnP
            await ApplyUpnpAsync();

            // MediaMTX
            Progress(L.T("MediaMTX を起動中..."));
            try
            {
                await Task.Run(() =>
                {
                    if (MediaMtx.IsReservedPort(port)) throw new Exception(L.F("ポート {0} はこのアプリが内部で使うため使えません。別のポートにしてください", port));
                    MediaMtx.KillOrphans(MtxExe);
                    // 起動する直前にも、mediamtx.exe が差し替えられていないか確かめる
                    if (!MediaMtx.IsIntact(MtxDir) && !MediaMtx.ExtractBundled(MtxDir, null)) throw new Exception(L.T("MediaMTX が壊れています。アプリを起動し直してください"));
                    MediaMtx.WriteConfig(ConfigPath, settings);
                    foreach (var p in new[] { port, 1935, 9997 })
                        if (MediaMtx.PortInUse(p)) throw new Exception(L.F("ポート {0} を別のアプリが使っています", p));
                });
                var psi = new ProcessStartInfo(MtxExe, "mediamtx.yml")
                {
                    WorkingDirectory = MtxDir, UseShellExecute = false, CreateNoWindow = true,
                    RedirectStandardOutput = true, RedirectStandardError = true,
                    StandardOutputEncoding = System.Text.Encoding.UTF8, StandardErrorEncoding = System.Text.Encoding.UTF8,
                };
                var proc = new Process { StartInfo = psi, EnableRaisingEvents = true };
                // ログの文字は外から細工されうるので、判定に使うのは「外から接続が来た」ことだけ。例外でアプリが落ちないよう囲む
                proc.OutputDataReceived += (s, e) => { try { if (e.Data != null) { Log(e.Data); CheckReach(e.Data); } } catch { } };
                proc.ErrorDataReceived += (s, e) => { if (e.Data != null) Log(e.Data); };
                proc.Exited += (s, e) => UI(() => OnServerExited(proc));
                stopping = false;
                proc.Start();
                proc.BeginOutputReadLine(); proc.BeginErrorReadLine();
                server = proc;
                UpdateReachLabels();
                _ = Task.Delay(1500).ContinueWith(_t => UI(async () => await EnsureSelfAccessAsync(false)));
                prevSnap = null;
                timer.Start();
                SetState(L.T("配信待ち"), Warn);
                btnStart.Text = L.T("サーバー停止");
                btnPort.Enabled = btnNewKey.Enabled = true;
                Progress(L.T("OBS で配信を開始してください"));
                _ = RefreshRuleCountAsync();
            }
            catch (Exception ex)
            {
                SetState(L.T("停止中"), Bad);
                Progress(L.T("起動に失敗: ") + ex.Message);
                Log(L.T("起動に失敗: ") + ex.Message);
                // 起動できなかったのに、ルーターのポート開放（UPnP）だけ残さない
                await Task.Run(() => RemoveUpnpMapping());
                upnpMode = UpnpMode.NotYet; UpdateReachLabels();
                btnPort.Enabled = btnNewKey.Enabled = true;
            }
            btnStart.Enabled = true;
        }

        void StopServer()
        {
            var p = server;
            if (p == null) return;
            stopping = true;
            try { if (!p.HasExited) { p.Kill(); p.WaitForExit(3000); } } catch { }
            RemoveUpnpMapping();
        }

        // このアプリが登録した UPnP のポート開放を消す（UAC は要らない）。サーバー停止・異常終了・アプリ終了・次回起動時に呼ぶ
        void RemoveUpnpMapping()
        {
            var mapping = upnpMapping;
            bool settled = true;
            try { settled = mapping.Task == null || mapping.Task.Wait(4000); } catch { }   // 登録の失敗は、登録した側が知らせる
            if (!settled)
            {
                // まだ登録中。記録だけ残し、次に起動したときに消す（前の登録の記録があれば、そちらを消し忘れないよう上書きしない）
                try { if (!File.Exists(UpnpRecordPath)) Upnp.SaveRecord(UpnpRecordPath, mapping.Port, mapping.Lan); } catch { }
                return;
            }
            if (!Upnp.LoadRecord(UpnpRecordPath, out int port, out string client)) { try { File.Delete(UpnpRecordPath); } catch { } return; }
            var t = Task.Run(() => RunSta(() => { Upnp.Remove(port, client); return true; }));
            bool done = false;
            try { done = t.Wait(4000) && t.Result; } catch { }   // ルーターが応答しないときに、閉じるのを待たせすぎない
            if (done)
            {
                try { File.Delete(UpnpRecordPath); } catch { }
                Log(L.F("ルーター（UPnP）：TCP {0} → {1} の登録を消しました", port, client));
                if (upnpMode == UpnpMode.Mapped) { upnpMode = UpnpMode.NotYet; }
            }
        }

        void OnServerExited(Process p)
        {
            if (p != server) return;
            server = null;
            timer.Stop();
            RemoveUpnpMapping();
            btnStart.Text = L.T("サーバー起動");
            btnStart.Enabled = btnPort.Enabled = btnNewKey.Enabled = true;
            lvViewers.Items.Clear();
            lblInput.Text = lblTotal.Text = lblAdvice.Text = "---";
            lblInput.ForeColor = lblAdvice.ForeColor = Th.Fore;   // 配信中の緑・赤を残さない
            UpdateReachLabels();
            if (stopping) { SetState(L.T("停止中"), Th.Dim); Progress(""); }
            else
            {
                SetState(L.T("停止（異常終了）"), Bad);
                Progress(L.T("MediaMTX が終了しました。ログを確認してください"));
                tabs.SelectedTab = tabMore;
            }
        }

        async Task RestartIfRunningAsync()
        {
            if (server == null || restartingServer) return;
            restartingServer = true;
            try
            {
                var p = server;
                StopServer();
                await Task.Run(() => { try { p.WaitForExit(5000); } catch { } });
                // 終了の後始末をここで済ませる。後から届く終了の知らせが、起動中の新しいサーバーのボタンや状態を書き換えないように
                if (server == p) OnServerExited(p);
                await StartServerAsync();
            }
            finally { restartingServer = false; }
        }

        // ================================================================ 状態表示
        void PollStatus()
        {
            if (fetching || server == null) return;
            fetching = true;
            Task.Run(() =>
            {
                try { var s = Api.Fetch(); UI(() => ShowStatus(s)); }
                catch { }
                finally { fetching = false; }
            });
        }

        void ShowStatus(StatusSnapshot s)
        {
            var now = DateTime.UtcNow;
            double sec = prevSnap != null ? (now - prevTime).TotalSeconds : 0;
            double? Mbps(double cur, double? prev) => (prev == null || sec <= 0 || cur < prev) ? (double?)null : (cur - prev.Value) * 8 / sec / 1e6;
            string Fmt(double? v) => v == null ? "---" : $"{v:0.0}";

            double? inMbps = Mbps(s.InboundBytes, prevSnap?.InboundBytes);
            lblInput.Text = s.Online ? L.F("配信中　{0} Mbps　[{1}]", Fmt(inMbps), s.Codecs) : L.T("OBS からの配信なし");
            lblInput.ForeColor = s.Online ? Ok : Th.Fore;
            videoCodec = s.Online ? s.Codecs.Split(new[] { ", " }, StringSplitOptions.RemoveEmptyEntries).FirstOrDefault(c => c == "H264" || c == "H265" || c == "AV1" || c == "VP9" || c == "VP8" || c == "MPEG-4 Video" || c == "M-JPEG") : null;
            if (server != null)
            {
                SetState(s.Online ? (s.Viewers.Count > 0 ? L.F("配信中（{0} 人）", s.Viewers.Count) : L.T("配信中")) : L.T("配信待ち"), s.Online ? Ok : Warn);
                Progress(s.Online ? "" : L.T("OBS で配信を開始してください"));
            }

            var prevOut = prevSnap?.Viewers.ToDictionary(v => v.Id, v => v.OutBytes) ?? new Dictionary<string, double>();
            if (!s.Online) { inAvg = 0; onlineSince = DateTime.MaxValue; }
            else if (onlineSince == DateTime.MaxValue) onlineSince = now;
            bool inWarming = (now - onlineSince).TotalSeconds < WarmupSec;
            if (inMbps != null) inAvg = inAvg <= 0 || inWarming ? inMbps.Value : inAvg * 0.7 + inMbps.Value * 0.3;
            double total = 0;
            double? limitMbps = null; string limitWho = null;
            var ips = new List<string>();
            int top = lvViewers.Items.Count > 0 ? lvViewers.TopItem?.Index ?? 0 : 0;
            var localAddrs = s.Viewers.Count > 0 ? LocalAddrs() : null;
            lvViewers.BeginUpdate();
            lvViewers.Items.Clear();
            foreach (var v in s.Viewers)
            {
                double? m = Mbps(v.OutBytes, prevOut.TryGetValue(v.Id, out var po) ? po : (double?)null);
                if (!firstSeen.ContainsKey(v.Id)) firstSeen[v.Id] = now;
                bool warming = (now - firstSeen[v.Id]).TotalSeconds < WarmupSec || (now - onlineSince).TotalSeconds < WarmupSec;
                if (m != null)
                {
                    total += m.Value;
                    // ならした速度。立ち上がり中は平均に入れず、最新の値だけ持つ（低い値が後まで残らないように）
                    rateAvg[v.Id] = !warming && rateAvg.TryGetValue(v.Id, out var ra) ? ra * 0.7 + m.Value * 0.3 : m.Value;
                }
                // 配信の速さに追いついていない状態が 2 回続いたら、MediaMTX が捨て始める前でも知らせる
                bool behind = !warming && inAvg > 0.3 && rateAvg.TryGetValue(v.Id, out var av) && av < inAvg * 0.85;
                behindCount[v.Id] = behind ? (behindCount.TryGetValue(v.Id, out var bc) ? bc + 1 : 1) : 0;
                bool self = IsSelfAddr(v.Addr, localAddrs);
                // 前回から増えた「捨てたパケット数」（1 秒あたり）
                double disc = s.Discarded.TryGetValue(v.Id, out var dcur) ? dcur : 0;
                double fps = (sec > 0 && prevSnap != null && prevSnap.Discarded.TryGetValue(v.Id, out var dprev) && disc > dprev) ? (disc - dprev) / sec : 0;
                bool lossy = !warming && (fps > 0 || behindCount[v.Id] >= 2);
                rateAvg.TryGetValue(v.Id, out var vavg);
                int pct = inAvg > 0 ? (int)Math.Min(100, Math.Round(vavg / inAvg * 100)) : 0;
                string state = lossy ? L.F("パケットロス（届いているのは約 {0}%）", pct) : L.T("正常");
                int colon = v.Addr.LastIndexOf(':');
                string ip = (colon > 0 ? v.Addr.Substring(0, colon) : v.Addr).Trim('[', ']');
                var g = self ? null : GeoLookup.Get(ip);
                if (!self && g == null) ips.Add(ip);
                var it = new ListViewItem(new[] { self ? L.F("この PC（自分） {0}", v.Addr) : v.Addr, self ? "" : RegionText(g), self ? "" : LineText(g), Fmt(m), state });
                if (lossy)
                {
                    it.ForeColor = Bad;
                    if (limitMbps == null || vavg < limitMbps) { limitMbps = vavg; limitWho = v.Addr; }
                }
                lvViewers.Items.Add(it);
            }
            lvViewers.EndUpdate();
            if (top > 0 && top < lvViewers.Items.Count) lvViewers.TopItem = lvViewers.Items[top];
            if (ips.Count > 0) GeoLookup.Request(ips, null);
            foreach (var k in rateAvg.Keys.Where(k => !s.Viewers.Any(v => v.Id == k)).ToList()) rateAvg.Remove(k);
            foreach (var k in behindCount.Keys.Where(k => !s.Viewers.Any(v => v.Id == k)).ToList()) behindCount.Remove(k);
            foreach (var k in firstSeen.Keys.Where(k => !s.Viewers.Any(v => v.Id == k)).ToList()) firstSeen.Remove(k);
            lblTotal.Text = L.F("{0} 人　{1:0.0} Mbps", s.Viewers.Count, total);
            if (limitMbps != null)
            {
                int kbps = (int)(Math.Floor(limitMbps.Value * 0.85 * 1000 / 500) * 500);   // 上限の 85% を 500 単位で切り捨て
                lblAdvice.Text = L.F("{0} Kbps 以下にしてください（{1} には約 {2:0.0} Mbps までしか届いていません）", Math.Max(kbps, 500), limitWho, limitMbps);
                lblAdvice.ForeColor = Bad;
            }
            else if (s.Viewers.Count > 0) { lblAdvice.Text = L.T("パケットロスなし（今のビットレートで全員に届いています）"); lblAdvice.ForeColor = Ok; }
            else { lblAdvice.Text = L.T("視聴者が来ると表示します"); lblAdvice.ForeColor = Th.Fore; }

            prevSnap = s; prevTime = now;
        }

        // ================================================================ ポート・キー
        void ShowPortList()
        {
            if (mape == null) return;
            using (var f = new Form { Text = L.F("使えるポート（{0}）", mape.Name), ClientSize = new Size(560, 420), StartPosition = FormStartPosition.CenterParent, Font = Font, MinimizeBox = false, MaximizeBox = false })
            {
                var tb = new TextBox
                {
                    Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical, Dock = DockStyle.Fill, Font = new Font("Consolas", 10f), BackColor = Th.Box,
                    Text = L.F("全 {0} 区間、各 {1} ポート{2}{3}{4}", mape.Ranges.Count, mape.Ranges[0][1] - mape.Ranges[0][0] + 1, Environment.NewLine, Environment.NewLine, mape.RangesText()),
                };
                f.Controls.Add(tb);
                Th.Apply(f);
                f.ShowDialog(this);
            }
        }

        async void ChangePort()
        {
            using (var f = new Form { Text = L.T("ポートの変更"), ClientSize = new Size(380, 150), StartPosition = FormStartPosition.CenterParent, Font = Font, FormBorderStyle = FormBorderStyle.FixedDialog, MinimizeBox = false, MaximizeBox = false })
            {
                var num = new NumericUpDown { Minimum = 1024, Maximum = 65535, Value = settings.RtspPort, Location = new Point(20, 45), Width = 120 };
                var note = new Label { AutoSize = true, Location = new Point(20, 15), Text = mape != null ? L.T("「使えるポート一覧」の範囲から選んでください") : L.T("1024〜65535 の空いているポート") };
                var ok = new Button { Text = "OK", DialogResult = DialogResult.OK, Location = new Point(190, 100), AutoSize = true };
                var cancel = new Button { Text = L.T("キャンセル"), DialogResult = DialogResult.Cancel, Location = new Point(275, 100), AutoSize = true };
                f.Controls.AddRange(new Control[] { note, num, ok, cancel });
                f.AcceptButton = ok; f.CancelButton = cancel;
                Th.Apply(f);
                if (f.ShowDialog(this) != DialogResult.OK) return;
                int port = (int)num.Value;
                if (port == settings.RtspPort) return;
                if (MediaMtx.IsReservedPort(port))
                {
                    MessageBox.Show(this, L.F("ポート {0} はこのアプリが内部で使うため使えません。別のポートにしてください", port), Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    return;
                }
                if (mape != null && !mape.Contains(port) &&
                    MessageBox.Show(this, L.F("ポート {0} は {1} で使えない範囲です。外からつながりません。\nこのまま変更しますか？", port, mape.Name), Text, MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes)
                    return;
                int oldPort = settings.RtspPort;
                settings.RtspPort = port;
                settings.Save(SettingsPath);
                MediaMtx.WriteConfig(ConfigPath, settings);
                lblFirewall.Text = L.T("サーバー起動時に設定");
                lblFirewall.ForeColor = Th.Fore;
                upnpMode = UpnpMode.NotYet; ResetReach(); UpdateReachLabels();
                RefreshInfo();
                await AskRemoveOldRulesAsync(oldPort, port);
                await RestartIfRunningAsync();
                await RefreshRuleCountAsync();
            }
        }

        // 以前のポートの規則が残っていれば、消すかどうかを聞く（消すときは新しいポートの規則も同じ UAC で作る）
        async Task AskRemoveOldRulesAsync(int oldPort, int newPort)
        {
            List<FwRule> fw = new List<FwRule>(); List<UpnpMapping> up = new List<UpnpMapping>();
            try { fw = await Task.Run(() => Firewall.List()); } catch { }
            try { up = await Task.Run(() => RunSta(() => Upnp.List())); } catch { }
            var oldFw = fw.Where(r => r.Port == oldPort.ToString()).ToList();
            var oldUp = up.Where(m => m.Port == oldPort).ToList();
            if (oldFw.Count == 0 && oldUp.Count == 0) return;

            var lines = new List<string>();
            if (oldFw.Count > 0) lines.Add(L.F("・ファイアウォール：受信 TCP {0}（{1} 件）", oldPort, oldFw.Count));
            foreach (var m in oldUp) lines.Add(L.F("・ルーター（UPnP）：TCP {0} → {1}:{2}", m.Port, m.Client, m.Port));
            string msg = L.F("以前のポート {0} の規則が残っています。\n\n{1}\n\n削除しますか？", oldPort, string.Join("\n", lines)) +
                         (oldFw.Count > 0 ? L.T("\n（ファイアウォールの変更で UAC が 1 回出ます。新しいポートの規則も同時に作ります）") : "");
            if (MessageBox.Show(this, msg, Text, MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;

            if (oldFw.Count > 0)
            {
                string err = null;
                bool ok = await Task.Run(() => Firewall.ApplyElevated(oldFw.Select(r => r.Id), newPort, out err, MtxExe));
                if (ok) { lblFirewall.Text = L.F("設定済み（受信 TCP {0}）", newPort); lblFirewall.ForeColor = Ok; Log(L.F("ファイアウォール：TCP {0} の規則を削除し、TCP {1} を追加しました", oldPort, newPort)); }
                else MessageBox.Show(this, L.T("ファイアウォールの規則を変更できませんでした。\n") + err, Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
            foreach (var m in oldUp)
            {
                try { await Task.Run(() => RunSta(() => { Upnp.Remove(m.Port); return 0; })); Log(L.F("ルーター（UPnP）：TCP {0} の登録を削除しました", m.Port)); }
                catch (Exception ex) { MessageBox.Show(this, L.F("ルーター（UPnP）の TCP {0} を削除できませんでした。\n", m.Port) + ex.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Warning); }
            }
        }

        // 使っていない規則の数を数えて、警告欄に出す
        int unusedRules;
        async Task RefreshRuleCountAsync(List<FwRule> fw = null)
        {
            int port = settings.RtspPort; string lan = net?.LanIp;
            int n = 0;
            try { fw = fw ?? await Task.Run(() => Firewall.List()); n += fw.Count - (fw.Any(r => r.Matches(port) && r.Active) ? 1 : 0); } catch { }
            try { var up = await Task.Run(() => RunSta(() => Upnp.List())); n += up.Count(m => !(m.Port == port && m.Client == lan)); } catch { }
            unusedRules = n;
            RefreshInfo();
        }

        // ================================================================ 規則の管理
        void ManageRules()
        {
            using (var f = new Form { Text = L.T("規則の管理"), ClientSize = new Size(700, 420), StartPosition = FormStartPosition.CenterParent, Font = Font, MinimizeBox = false, MinimumSize = new Size(560, 320) })
            {
                var note = new Label
                {
                    Dock = DockStyle.Top, Height = 48, Padding = new Padding(4),
                    Text = L.T("このアプリが作ったファイアウォールの規則と、ルーターへのポート開放（UPnP）の登録です。\n") +
                           L.T("削除したものは、サーバー起動時に必要な分だけ作り直されます。ファイアウォールの削除には UAC が出ます。"),
                };
                var lv = new ListView { Dock = DockStyle.Fill, View = View.Details, CheckBoxes = true, FullRowSelect = true };
                lv.Columns.Add(L.T("種類"), 150); lv.Columns.Add(L.T("内容"), 330); lv.Columns.Add(L.T("状態"), 160);
                var bar = new FlowLayoutPanel { Dock = DockStyle.Bottom, AutoSize = true, FlowDirection = FlowDirection.RightToLeft, Padding = new Padding(4) };
                var btnClose = new Button { Text = L.T("閉じる"), AutoSize = true, DialogResult = DialogResult.Cancel };
                var btnDelete = new Button { Text = L.T("チェックしたものを削除"), AutoSize = true };
                var btnUnused = new Button { Text = L.T("未使用をすべてチェック"), AutoSize = true };
                var btnReload = new Button { Text = L.T("再読み込み"), AutoSize = true };
                var status = new Label { AutoSize = true, Margin = new Padding(3, 8, 12, 3), ForeColor = Th.Dim };
                bar.Controls.AddRange(new Control[] { btnClose, btnDelete, btnUnused, btnReload, status });
                f.Controls.Add(lv); f.Controls.Add(note); f.Controls.Add(bar);
                f.CancelButton = btnClose;

                async Task Reload()
                {
                    status.Text = L.T("読み込み中...");
                    btnDelete.Enabled = btnUnused.Enabled = btnReload.Enabled = false;
                    lv.Items.Clear();
                    int port = settings.RtspPort; string lan = net?.LanIp;
                    string upErr = null;
                    List<FwRule> fw = new List<FwRule>(); List<UpnpMapping> up = new List<UpnpMapping>();
                    try { fw = await Task.Run(() => Firewall.List()); } catch { }
                    try { up = await Task.Run(() => RunSta(() => Upnp.List())); } catch (Exception ex) { upErr = ex.Message; }
                    if (f.IsDisposed) return;
                    bool usedOne = false;
                    foreach (var r in fw.OrderBy(r => r.Port))
                    {
                        string state;
                        if (r.Matches(port) && !r.Active) state = L.T("未適用（PC の再起動が必要）");
                        else if (r.Matches(port) && !usedOne) { state = L.T("使用中"); usedOne = true; }
                        else if (r.Matches(port)) state = L.T("重複（未使用）");
                        else state = L.T("未使用");
                        var it = new ListViewItem(new[] { L.T("ファイアウォール"), L.F("{0}　受信 {1} {2}", r.Name, r.Protocol, r.Port) + (r.Enabled ? "" : L.T("（無効）")), state }) { Tag = r };
                        if (state != L.T("使用中")) it.ForeColor = Warn;
                        lv.Items.Add(it);
                    }
                    foreach (var m in up.OrderBy(m => m.Port))
                    {
                        bool used = m.Port == port && m.Client == lan;
                        var it = new ListViewItem(new[] { L.T("ルーター（UPnP）"), $"TCP {m.Port} → {m.Client}:{m.Port}", used ? L.T("使用中") : L.T("未使用") }) { Tag = m };
                        if (!used) it.ForeColor = Warn;
                        lv.Items.Add(it);
                    }
                    var lb = await Task.Run(() => SelfAccess.Find());
                    if (lb != null)
                        foreach (var a in lb.Addresses)
                        {
                            bool used = settings.SelfGlobal && a == net?.GlobalIp;
                            var it = new ListViewItem(new[] { L.T("この PC 用の住所"), L.F("{0}（仮想アダプター {1}）", a, lb.Name), used ? L.T("使用中") : L.T("未使用") }) { Tag = new SelfAddr { Ip = a } };
                            if (!used) it.ForeColor = Warn;
                            lv.Items.Add(it);
                        }
                    status.Text = L.F("{0} 件", lv.Items.Count) + (upErr != null ? L.F("（ルーター：{0}）", upErr) : "");
                    btnDelete.Enabled = btnUnused.Enabled = btnReload.Enabled = true;
                }

                btnReload.Click += async (s, e) => await Reload();
                btnUnused.Click += (s, e) => { foreach (ListViewItem it in lv.Items) it.Checked = it.SubItems[2].Text != L.T("使用中"); };
                btnDelete.Click += async (s, e) =>
                {
                    var items = lv.CheckedItems.Cast<ListViewItem>().ToList();
                    if (items.Count == 0) return;
                    bool inUse = items.Any(it => it.SubItems[2].Text == L.T("使用中"));
                    string msg = L.F("{0} 件を削除します。", items.Count) + (inUse ? L.T("\n使用中のものが含まれています。削除すると、次にサーバーを起動するまで外からつながりません。") : "") + L.T("\nよろしいですか？");
                    if (MessageBox.Show(f, msg, f.Text, MessageBoxButtons.YesNo, inUse ? MessageBoxIcon.Warning : MessageBoxIcon.Question) != DialogResult.Yes) return;
                    btnDelete.Enabled = false;
                    var fwIds = items.Select(it => it.Tag).OfType<FwRule>().Select(r => r.Id).ToList();
                    var ups = items.Select(it => it.Tag).OfType<UpnpMapping>().ToList();
                    var errors = new List<string>();
                    if (fwIds.Count > 0)
                    {
                        status.Text = L.T("ファイアウォールの規則を削除中（UAC が出たら「はい」）...");
                        string err = null;
                        if (!await Task.Run(() => Firewall.ApplyElevated(fwIds, null, out err))) errors.Add(L.T("ファイアウォール：") + err);
                    }
                    var selfDel = items.Where(it => it.Tag is SelfAddr).ToList();
                    if (selfDel.Count > 0)
                    {
                        // 残すのは「使用中」で、チェックされていないものだけ
                        bool keepUsed = settings.SelfGlobal && net?.GlobalIp != null && !selfDel.Any(it => ((SelfAddr)it.Tag).Ip == net.GlobalIp);
                        string keep = keepUsed ? net.GlobalIp : null;
                        status.Text = L.T("この PC 用の住所を外しています（UAC が出たら「はい」）...");
                        string err = null;
                        if (!await Task.Run(() => SelfAccess.ApplyElevated(keep, out err))) errors.Add(L.T("この PC 用の住所：") + err);
                    }
                    foreach (var m in ups)
                    {
                        try { await Task.Run(() => RunSta(() => { Upnp.Remove(m.Port); return 0; })); }
                        catch (Exception ex) { errors.Add(L.F("ルーター TCP {0}：{1}", m.Port, ex.Message)); }
                    }
                    if (inUse)
                    {
                        lblFirewall.Text = L.T("削除済み（サーバー起動時に設定）");
                        lblFirewall.ForeColor = Th.Fore;
                        upnpMode = UpnpMode.NotYet; UpdateReachLabels();
                    }
                    Log(L.F("規則の管理：{0} 件を削除", items.Count) + (errors.Count > 0 ? L.T("（一部失敗）") : ""));
                    if (errors.Count > 0) MessageBox.Show(f, L.T("削除できなかったものがあります。\n\n") + string.Join("\n", errors), f.Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    await Reload();
                };
                f.Shown += async (s, e) => await Reload();
                Th.Apply(f);
                f.ShowDialog(this);
            }
            _ = RefreshRuleCountAsync();
        }

        async void NewKey()
        {
            if (MessageBox.Show(this, L.T("キーとパスワードを作り直します。\nVRChat の URL と OBS のストリームキーが変わります。よろしいですか？"), Text,
                    MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
            settings.StreamKey = Settings.NewRandom(24);
            settings.PublishPass = Settings.NewRandom(24);
            settings.Save(SettingsPath);
            MediaMtx.WriteConfig(ConfigPath, settings);
            RefreshInfo();
            Log(L.T("キーとパスワードを作り直しました"));
            await RestartIfRunningAsync();
        }
    }
}
