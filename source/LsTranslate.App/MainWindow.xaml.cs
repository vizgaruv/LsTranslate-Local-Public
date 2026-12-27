using System.Windows.Documents;
using System.IO;
using System.Diagnostics;
using System.Net.Http;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using LsTranslate.Core;

namespace LsTranslate.App;

public partial class MainWindow : Window
{
    private readonly HttpClient? http;
    private readonly DemoSession? demo;
    private readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromMilliseconds(400) };
    private readonly Queue<(Message Message, ChatCard Card)> queue = new();
    private CancellationTokenSource session = new();
    private System.Windows.Media.Brush? cardTexture;
    private CardTexture? loadedTexture;
    private bool textureLoaded, textureFailed;
    private Settings settings = new();
    private LogWatcher? watcher;
    private UsageLedger? ledger;
    private LocalRuntime? localRuntime;
    private TranslationPipeline? pipeline;
    private bool busy, following = true, ready, closed;
    private int unread, generation, appended, selected, cards, completed, originalOnly, failed;
    private readonly DisplayHistory history;
    private readonly DailyArchive archive;
    private bool dictionaryFailed, checkDuringTranslation, switchedDuringTranslation;
    private string notice = "";
    private TermProtector? activeTerms;
    private bool recovery;
    private SentenceCache? cache;
    private string issue = "";

    private readonly HttpClient? voiceHttp;
    private readonly VoicevoxEngine? voiceEngine;
    private readonly SpeechQueue? speech;

    public MainWindow(DemoSession? demo, bool check)
    {
        this.demo = demo;
        checkDuringTranslation = check && demo != null;
        archive = new DailyArchive(ArchiveRoot);
        history = new DisplayHistory(archive);
        Visuals.Set(Themes.Builtins[2]);
        InitializeComponent();
        Title += demo == null ? "  v0.2.4" : "  v0.2.4  DEMO ・ オフライン専用";
        if (demo == null)
        {
            http = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false });
            voiceHttp = VoicevoxEngine.CreateHttpClient();
            voiceEngine = new VoicevoxEngine(voiceHttp);
            speech = new SpeechQueue(voiceEngine,new WindowsSpeechPlayer());
        }
        else VoiceButton.IsEnabled=false;
        timer.Tick += (_, _) => Poll();
        Closed += (_, _) => { closed = true; localRuntime?.Dispose(); generation++; timer.Stop(); archive.CancelPending(); session.Cancel(); speech?.Dispose(); voiceHttp?.Dispose(); http?.Dispose(); };
        if (check && demo != null) Loaded += async (_, _) => await CheckLayout();
        try
        {
            if (demo != null) Apply(demo.Options);
            else
            {
                Directory.CreateDirectory(Settings.Folder);
                var saved=Settings.Load();
                if(!saved.UseAzure && SetupDecision.NeedsWizard(saved,AssetsPreparation.IsPresent(saved.LocalAssets) && VcRuntime.IsReady(),
                    LogFolderDiscovery.IsUsable(saved.LogFolder)))
                {
                    settings=saved;
                    ApplyLook();
                    Loaded+=FirstSetup;
                }
                else Apply(saved);
            }
        }
        catch (Exception ex)
        {
            recovery=true;
            VoiceButton.IsEnabled=false;
            DiagnosticLog.Write("Settings.Load", ex);
            Status.Text = "設定を読めません。設定ボタンから退避して再設定できます。";
        }
    }

    private void FirstSetup(object sender,RoutedEventArgs e)
    {
        Loaded-=FirstSetup;
        var dialog=new StartupSetupWindow(settings) { Owner=this };
        bool completed=dialog.ShowDialog()==true;
        if(closed) return;
        if(completed) Apply(dialog.Result);
        else Status.Text="設定から初回セットアップを開けます。Azure を利用する場合も設定から選択してください。";
    }

    private string ArchiveRoot()
    {
        if (demo != null) return demo.Root;
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (!Path.IsPathFullyQualified(local)) throw new IOException();
        return LocalExport.EnsureProfileRoot(local);
    }

    private void ArchiveStatus()
    {
        var mode = demo != null ? "デモ一時保存" : archive.Enabled ? "自動保存" : "自動保存OFF";
        var failures = archive.Failures == 0 ? "" : $" ・ 書込失敗 {archive.Failures}";
        var problem = dictionaryFailed ? " ・ 辞書コピー更新失敗" : "";
        ExportStatus.Text = $"{mode} {archive.Saved}件{failures}{problem} ・ 共有前に本文の個人情報をご確認ください。{notice}";
        ExportStatus.Foreground = (System.Windows.Media.Brush)FindResource(
            archive.Failures != 0 || dictionaryFailed ? "Yellow" : "Muted");
    }

    private string? SyncDictionary()
    {
        try
        {
            string path = LocalExport.Dictionary(ArchiveRoot(), activeTerms);
            dictionaryFailed = false;
            return path;
        }
        catch (Exception ex)
        {
            dictionaryFailed = true;
            DiagnosticLog.Write("Archive.Dictionary", ex);
            return null;
        }
    }

    private void OpenTerms(object sender, RoutedEventArgs e) => Reveal(true);
    private void OpenLog(object sender, RoutedEventArgs e) => Reveal(false);

    private void OpenFancyLog(object sender, RoutedEventArgs e)
    {
        try
        {
            var folder = settings.LogFolder;
            if (string.IsNullOrWhiteSpace(folder))
                notice = " 生ログ未設定。設定 → ログフォルダーで選択してください。";
            else if (!System.IO.Path.IsPathFullyQualified(folder) || !Directory.Exists(folder))
                notice = " " + MissingLogFolder;
            else
            {
                var info = LocalExport.Explorer(Environment.GetFolderPath(Environment.SpecialFolder.Windows), folder, select: false);
                using var process = Process.Start(info) ?? throw new InvalidOperationException();
                notice = " 生ログフォルダーを表示。";
            }
        }
        catch (Exception)
        {
            notice = " 生ログフォルダーを開けません。";
        }
        ArchiveStatus();
    }

    private void Reveal(bool dictionary)
    {
        if (dictionary && (!ready || !timer.IsEnabled || activeTerms == null))
        {
            notice = " 辞書は未確認です。監視状態をご確認ください。";
            ArchiveStatus();
            return;
        }
        string? path = null;
        try
        {
            path = dictionary ? SyncDictionary() : LocalExport.Logs(ArchiveRoot());
            if (path == null) { notice = " 古いコピーは開きません。"; return; }
            var info = LocalExport.Explorer(Environment.GetFolderPath(Environment.SpecialFolder.Windows), path, select: dictionary);
            using var process = Process.Start(info) ?? throw new InvalidOperationException();
            notice = dictionary ? " 辞書を選択表示。" : " 日別ログのフォルダーを表示。";
        }
        catch (Exception ex)
        {
            DiagnosticLog.Write("Archive.Reveal", ex);
            notice = " フォルダーを開けません。権限をご確認ください。";
        }
        finally { ArchiveStatus(); }
    }

    private bool ExportButtonsFit()
    {
        var buttons = new[] { TermsButton, LogButton, FancyLogButton };
        double right = 0;
        foreach (var button in buttons)
        {
            if (!button.IsVisible || button.ActualWidth < 100 || button.ActualHeight < 28) return false;
            double left = button.TranslatePoint(new Point(0, 0), ExportBar).X;
            if (left < right) return false;
            right = left + button.ActualWidth;
        }
        return right <= ExportBar.ActualWidth + 0.5;
    }

    private void Configure(object sender, RoutedEventArgs e)
    {
        if(recovery)
        {
            if(MessageBox.Show(this,"設定を .bak に退避して新しい設定を開きますか？ 辞書・ログは残ります。","設定の復旧",MessageBoxButton.YesNo)!=MessageBoxResult.Yes) return;
            try { Settings.RetireSettings(); settings=new(); recovery=false; }
            catch(Exception) { Status.Text="退避できません。保存先の権限を確認してください。"; return; }
        }
        var dialog = new SettingsWindow(settings, demo?.Root,voiceEngine,speech) { Owner = this };
        bool saved=dialog.ShowDialog()==true;
        if(closed) return;
        var next=saved ? dialog.Result : settings;
        if(demo==null && (dialog.DictionaryChanged || dialog.ClearRequested || (saved &&
            (!ready || localRuntime?.NeedsRetry==true))))
        {
            if(dialog.ClearRequested)
            {
                timer.Stop();
                session.Cancel();
                try
                {
                    foreach(var file in new[]{"cache-hymt3-b13721-v4.json","cache-azure-v2.json"})
                        Settings.Retire(Path.Combine(Settings.Folder,file));
                }
                catch(Exception) { MessageBox.Show(this,"一部の退避に失敗しました。ファイルの権限を確認してください。"); }
            }
            Apply(next);
        }
        else if(saved) Change(next);
    }

    private void ToggleVoice(object sender,RoutedEventArgs e)
    {
        if(demo!=null) return;
        var next=settings with { Voice=settings.Voice with { Enabled=!settings.Voice.Enabled } };
        settings=next;
        ApplyVoice();
        try { next.Save(); }
        catch(Exception)
        {
            VoiceButton.ToolTip="音声設定を保存できません。今回の起動中のみ適用します。";
        }
    }

    private void ApplyVoice()
    {
        speech?.Configure(settings.Voice);
        VoiceButton.Content=settings.Voice.Enabled && demo==null ? "音声 ON" : "音声 OFF";
        VoiceButton.ToolTip=demo==null ? "VOICEVOX 読み上げの開始・停止" : "デモでは音声を再生しません。";
    }

    private void Change(Settings value)
    {
        if(settings.OnlyAppearance(value))
        {
            settings=value;
            ApplyVoice();
            ApplyLook();
            return;
        }
        if(demo==null) Apply(value);
    }

    private void ApplyLook()
    {
        var look=settings.Look ?? new();
        var themes=new Themes(demo?.Root ?? Settings.Folder);
        var palette=themes.Choose(look.Theme);
        Visuals.Set(palette);
        if (!textureLoaded || textureFailed || loadedTexture != settings.Texture)
        {
            cardTexture = null;
            loadedTexture = settings.Texture;
            textureLoaded = true;
            textureFailed = false;
            try { cardTexture = CardTextures.Load(loadedTexture,demo?.Root ?? Settings.Folder); }
            catch (Exception ex) { textureFailed = true; DiagnosticLog.Write("Appearance.CardTexture",ex); }
        }
        var warning=palette.Id!=look.Theme ? "テーマなし ・ C で表示" : themes.Warning;
        if (textureFailed) warning += " カード背景を読み込めず、無地で表示中。";
        ConfigButton.Content=warning=="" ? "設定" : "設定 !";
        ConfigButton.ToolTip=warning=="" ? palette.Name : warning;
        Wordmark.FontFamily=Visuals.Family(look.Title,"Consolas");
        Wordmark.FontSize=Appearance.Size(0,look.Title,16);
        foreach(var button in new[]{ ConfigButton,TermsButton,LogButton,FancyLogButton,Pill,VoiceButton })
        {
            button.FontFamily=Visuals.Family(look.Controls,"Consolas, Yu Gothic UI");
            button.FontSize=Appearance.Size(1,look.Controls,button==Pill ? 14 : button==ConfigButton ? 12 : 13);
        }
        Channel.FontFamily=UsageText.FontFamily=Visuals.Family(look.Controls,"Consolas");
        Channel.FontSize=Appearance.Size(1,look.Controls,11);
        UsageText.FontSize=Appearance.Size(1,look.Controls,12.5);
        Status.FontFamily=ExportStatus.FontFamily=Visuals.Family(look.Controls);
        Status.FontSize=Appearance.Size(1,look.Controls,12);
        ExportStatus.FontSize=Appearance.Size(1,look.Controls,11.5);
        ArchiveStatus();
        foreach (ChatCard card in Feed.Children)
        {
            card.Apply(settings);
            card.SetTexture(cardTexture);
        }
        if(following) Scroll.ScrollToEnd();
    }

    private void Apply(Settings value)
    {
        timer.Stop();
        archive.CancelPending(changingSettings: true);
        archive.Enabled = value.SaveDailyLogs;
        activeTerms = null;
        dictionaryFailed = false;
        notice = "";
        ArchiveStatus();
        generation++;
        session.Cancel();
        localRuntime?.Dispose();
        localRuntime=null;
        pipeline=null;
        session.Dispose();
        session = new();
        while (queue.TryDequeue(out var item)) Finish(item.Card, new(null, "設定変更・中止"));
        if (settings.LogFolder != value.LogFolder) watcher = null;
        settings = value;
        VoiceButton.IsEnabled=demo==null;
        ApplyVoice();
        ready = false;
        appended = selected = cards = completed = originalOnly = failed = 0;
        issue = "";
        try
        {
            Topmost = settings.Topmost;
            Opacity = Math.Clamp(settings.Opacity, .35, 1);
            ApplyLook();
            var channels = (settings.Ls1, settings.Ls2) switch
            {
                (true, true) => "1+2", (true, false) => "1", (false, true) => "2", _ => "OFF"
            };
            Channel.Text = $"LINKSHELL CH.{channels}";
            string Local(string name) => CardTexture.LocalPath(Path.Combine(demo?.Root ?? Settings.Folder, name));
            try { ledger = new(Local("usage-azure.json")); }
            catch(Exception)
            {
                if(settings.UseAzure) { Status.Text="Azure 使用量を読めないため送信停止。台帳を復旧するかローカルを選択してください。"; return; }
                ledger=new(null);
            }
            Count.Text = ledger.Used.ToString("N0");
            if (!LogFolderDiscovery.IsUsable(settings.LogFolder))
            {
                Status.Text = string.IsNullOrWhiteSpace(settings.LogFolder)
                    ? "生ログ未設定。logs を有効にし、設定 → ログフォルダーで生ログの出力先を選んでください。"
                    : MissingLogFolder;
                return;
            }
            TermProtector dictionary;
            try { dictionary = TermProtector.LoadLocal(Local("terms.json")); }
            catch(Exception) { Status.Text="辞書を読めません。設定 → 辞書・ログから退避して復旧できます。"; return; }
            bool local = demo == null && !settings.UseAzure;
            ITranslator? translator = demo;
            if (local)
            {
                if (!string.IsNullOrWhiteSpace(settings.LocalAssets))
                    localRuntime = new LocalRuntime(settings.LocalAssets);
                translator = new LocalReceive((ILocalModel?)localRuntime ?? new MissingLocalModel(), dictionary);
            }
            else if (demo == null && settings.UseAzure)
            {
                string key;
                try { key=settings.ReadKey(); }
                catch(Exception) { Status.Text="Azure キーを復号できません。設定で再入力するかローカルを選択してください。"; return; }
                if (key.Length!=0) translator=new AzureTranslatorClient(http!,key,settings.Region);
            }
            var cacheName=demo!=null ? "cache-demo.json" : local ? "cache-hymt3-b13721-v4.json" : "cache-azure-v2.json";
            try { cache=new(Local(cacheName),persist:settings.SaveCache); }
            catch(Exception)
            {
                cache=new("",persist:false);
                notice=" キャッシュ読込不可。保存停止中。設定から退避できます。";
            }
            pipeline = new(translator, dictionary, cache, ledger,local:local);
            watcher ??= new(settings.LogFolder);
            activeTerms = dictionary;
            SyncDictionary();
            ArchiveStatus();
            Poll();
            timer.Start();
        }
        catch (Exception ex)
        {
            DiagnosticLog.Write("Settings.Apply", ex);
            Status.Text = "監視停止 ・ 設定、キー、辞書、使用量ファイルを確認してください。";
        }
    }

    private const string MissingLogFolder="生ログフォルダーが見つかりません。設定 → ログフォルダーで選び直してください。";

    private void Report()
    {
        if (closed) return;
        ArchiveStatus();
        if (!ready) return;
        Count.Text = ledger!.Used.ToString("N0");
        var mode = demo != null ? "DEMO 模擬訳" : !settings.UseAzure ? "ローカル CPU" : settings.EncryptedKey.Length == 0 ? "Azure キー未設定" : "Azure BYOK";
        var state = !settings.Ls1 && !settings.Ls2 ? "LS無効" : watcher!.State(DateTime.UtcNow) switch
        {
            RawLogState.NoFiles => "生ログなし。logs が .log を生成するか、設定の監視先を確認",
            RawLogState.Empty => "最新の生ログは空。logs が新着を書き込むか、設定の監視先を確認",
            RawLogState.Stale => "生ログは30分以上更新なし。logs と設定の監視先を確認",
            _ => appended == 0 ? "設定した生ログの末尾から新着待ち" : selected == 0 ? "対象外のみ" : "追記待ち"
        };
        if(cache?.Failed==true) issue="キャッシュ保存失敗（メモリのみ）";
        if(watcher!.Oversize>0) state+=$"・長大行除外 {watcher.Oversize}";
        if(localRuntime?.NeedsRetry==true) state+="・設定で保存して再試行";
        Status.Text = $"{mode} {localRuntime?.State} ・ {state} ・ 追記 {appended} / 対象 {selected} / 表示 {cards} / 訳 {completed} / 翻訳不要 {originalOnly} / エラー {failed} {issue}";
    }

    private void Poll()
    {
        try
        {
            if (ready && demo != null) demo.AppendNext();
            var lines = watcher!.Poll();
            ready = true;
            appended += lines.Count;
            foreach (var raw in lines)
            {
                string stage = "Poll.Classify";
                try
                {
                    if (Preprocessor.Prepare(raw, settings) is not Message message) continue;
                    selected++;
                    stage = "Poll.Card";
                    var card = new ChatCard(message, settings);
                    card.SetTexture(cardTexture);
                    Feed.Children.Add(card);
                    if (Feed.Children.Count > 500) Feed.Children.RemoveAt(0);
                    card.ExportEntry = history.Add(message.Line);
                    cards++;
                    if (message.NeedsTranslation)
                    {
                        if (queue.Count < 64) queue.Enqueue((message, card));
                        else { Finish(card,new(null,"翻訳待ち上限")); failed++; }
                    }
                    else
                    {
                        var local=message.LocalResult();
                        if (Finish(card, local))
                        {
                            originalOnly++;
                            if (speech!=null && settings.Voice.Enabled && SpeechText.For(message,local,settings) is string spoken)
                                speech.Enqueue(spoken);
                        }
                        else { failed++; issue = "表示失敗"; }
                    }
                    if (!following)
                    {
                        Pill.Content = $"▼ NEW {++unread}";
                        Pill.Visibility = Visibility.Visible;
                    }
                }
                catch (Exception ex)
                {
                    DiagnosticLog.Write(stage, ex);
                    failed++;
                    issue = stage == "Poll.Card" ? "カード生成失敗" : "分類失敗";
                }
            }
            Report();
            if (!busy && queue.Count > 0) Drain();
        }
        catch (Exception ex)
        {
            var status = ex is DirectoryNotFoundException ? MissingLogFolder
                : "生ログを読めません。設定の監視先と読み取り権限を確認してください。";
            if (ready || Status.Text != status) DiagnosticLog.Write("Poll.Read", ex);
            ready = false;
            Status.Text = status;
        }
    }

    private bool Finish(ChatCard card, Translation result)
    {
        try
        {
            card.Finish(result, settings);
            card.ExportEntry?.Complete(result);
            return true;
        }
        catch (Exception ex)
        {
            DiagnosticLog.Write("Drain.Finish", ex);
            card.ExportEntry?.Complete(new(null, "表示エラー"));
            try { card.MarkFailed(); }
            catch (Exception recovery) { DiagnosticLog.Write("Drain.Recovery", recovery); }
            return false;
        }
    }

    private async void Drain()
    {
        busy = true;
        try
        {
            while (!closed && queue.TryDequeue(out var item))
            {
                var start = generation;
                Translation result;
                try
                {
                    var work = pipeline!.TranslateAsync(item.Message, settings.DailyLimit, session.Token);
                    if(checkDuringTranslation && !work.IsCompleted)
                    {
                        checkDuringTranslation=false;
                        var old=settings;
                        var snapshot=(watcher,pipeline,ledger,ledger?.Used,session,generation,queue.Count,history.Count,archive.Saved);
                        Change(old with { Look=new("night",Speaker:new(null,22)), Texture=new("grunge",42) });
                        switchedDuringTranslation=item.Card.TextureLayer.Fill==cardTexture && cardTexture!=null && item.Card.Speaker.FontSize==22 && !session.IsCancellationRequested &&
                            snapshot==(watcher,pipeline,ledger,ledger?.Used,session,generation,queue.Count,history.Count,archive.Saved);
                        Change(old);
                    }
                    result=await work;
                }
                catch (Exception error)
                {
                    DiagnosticLog.Write("Drain.Translate", error);
                    result = new(null, "翻訳エラー");
                }
                if (closed) return;
                if (start != generation)
                {
                    Finish(item.Card, new(null, "設定変更・中止"));
                    continue;
                }
                if (!Finish(item.Card, result)) { failed++; issue = "表示失敗"; }
                else
                {
                    if (result.Text != null) completed++;
                    if (speech!=null && settings.Voice.Enabled && SpeechText.For(item.Message,result,settings) is string spoken)
                        speech.Enqueue(spoken);
                    if (result.Error != null && result.Error != "キー未設定") { failed++; issue = "訳の詳細はカードへ"; }
                }
                Report();
            }
        }
        catch (Exception error) { DiagnosticLog.Write("Drain", error); }
        finally { busy = false; }
    }

    private async Task CheckLayout()
    {
        try
        {
            await Task.Delay(500);
            if (closed) return;
            var dialog = new SettingsWindow(settings, demo!.Root) { Owner = this };
            dialog.Show();
            dialog.UpdateLayout();
            double folder = dialog.Folder.ActualWidth;
            bool safe = !dialog.SaveButton.IsEnabled && !dialog.KeyBox.IsEnabled && !dialog.BrowseButton.IsEnabled && !dialog.VoiceControls.IsEnabled && !VoiceButton.IsEnabled;
            safe &= dialog.FontRows.Children.Count==6 && dialog.ApplyButton.IsEnabled &&
                dialog.ReadAppearance()?.Look?.Theme=="hud";
            for (int index = 0; index < dialog.SettingsTabs.Items.Count; index++)
            {
                dialog.SettingsTabs.SelectedIndex = index;
                dialog.UpdateLayout();
                if (dialog.SettingsTabs.SelectedItem is TabItem tab)
                {
                    safe &= tab.ActualWidth > 0 && tab.Foreground == dialog.FindResource("Heading") &&
                        tab.Background == dialog.FindResource("PanelFill") &&
                        dialog.SettingsTabs.Items.OfType<TabItem>().Where(x=>x!=tab)
                            .All(x=>x.Foreground == dialog.FindResource("Muted") && x.Background == dialog.FindResource("Ground"));
                }
                else safe = false;
            }
            dialog.ThemeBox.SelectedIndex=1;
            safe &= dialog.ReadAppearance()?.Look?.Theme=="night";
            dialog.Close();
            for (int i = 0; i < 100 && completed < 11 && !closed; i++) await Task.Delay(100);
            if (closed) return;
            await Task.Delay(300);
            UpdateLayout();
            bool ok = switchedDuringTranslation && activeTerms != null && history.Count == 14 &&
                history.Snapshot().Count(row => row.Status == "翻訳済み" && row.Japanese != null) == 11 &&
                history.Snapshot().Count(row => row.Status == "翻訳不要" && row.Japanese == null) == 3 &&
                archive.Saved == 14 && archive.Finished == 14 && archive.Pending == 0 && archive.Failures == 0 &&
                !dictionaryFailed && File.Exists(Path.Combine(demo!.Root, "exports", "effective-terms.json")) &&
                Directory.GetFiles(LocalExport.Logs(demo.Root), "*.jsonl").Sum(f => File.ReadLines(f).Count()) == 28 &&
                safe && folder > 100 && cards == 14 && completed == 11 && originalOnly == 3 && appended == 15 && failed == 0 &&
                Feed.Children.OfType<ChatCard>().Count(c => c.Japanese.IsVisible && c.Original.IsVisible && !c.CursorBlock.IsVisible) == 11 &&
                Feed.Children.OfType<ChatCard>().Last().MentionTag.IsVisible &&
                Scroll.ScrollableHeight - Scroll.VerticalOffset < 2;
            var visibleCards = Feed.Children.OfType<ChatCard>().ToArray();
            var selectable = visibleCards.FirstOrDefault(c => c.Original.IsVisible && c.Japanese.IsVisible);
            if (selectable == null) ok = false;
            else
            {
                foreach (var field in new[] { selectable.Original, selectable.Japanese })
                {
                    var first = field.Document.ContentStart.GetNextInsertionPosition(LogicalDirection.Forward);
                    var second = first?.GetNextInsertionPosition(LogicalDirection.Forward);
                    if (first == null || second == null) { ok = false; continue; }
                    field.Selection.Select(first, second);
                    ok &= field.IsReadOnly && field.Selection.Text.Length == 1;
                }
            }
            foreach (var card in visibleCards) card.Apply(settings with { ShowOriginal = false });
            if (selectable != null)
                ok &= !selectable.Original.IsEnabled && selectable.Original.Selection.IsEmpty;
            UpdateLayout();
            ok &= visibleCards.Count(c => !c.Japanese.IsVisible && c.Original.IsVisible &&
                !c.CursorBlock.IsVisible && !c.Pending.IsVisible) == 3 &&
                visibleCards.Count(c => c.Japanese.IsVisible && !c.Original.IsVisible) == 11 &&
                visibleCards.Any(c => new TextRange(c.Original.Document.ContentStart,c.Original.Document.ContentEnd).Text.Contains("{Level Sync}") && c.Original.IsVisible) &&
                visibleCards.Any(c => new TextRange(c.Japanese.Document.ContentStart,c.Japanese.Document.ContentEnd).Text.Contains("{戦闘中なんです。}"));
            foreach (var card in visibleCards) card.Apply(settings);
            UpdateLayout();
            string info = $"Folder {folder:F0} DIP ・ Cards {cards} ・ JP {completed} ・ Saved {archive.Saved}";
            foreach (var size in new[] { (680,720), (420,300) })
            {
                Width = size.Item1;
                Height = size.Item2;
                await Task.Delay(250);
                UpdateLayout();
                ok &= ExportButtonsFit();
                ok &= ConfigButton.ActualWidth is > 10 and < 150 && Header.ActualHeight is > 10 and < 100 &&
                    Scroll.ViewportHeight > 30 && Channel.ActualWidth > 10 && Status.ActualHeight > 0;
                info += $"\n{size.Item1}×{size.Item2}  Button {ConfigButton.ActualWidth:F0}  Header {Header.ActualHeight:F0}  Feed {Scroll.ViewportHeight:F0}  Export {TermsButton.ActualWidth:F0}/{LogButton.ActualWidth:F0}";
            }
            var saved=settings;
            var before=(watcher,pipeline,ledger,ledger?.Used,session,generation,queue.Count,activeTerms);
            foreach(var theme in Themes.Builtins)
            {
                foreach(bool large in new[]{false,true})
                {
                    Face Pick(int i)=>new("Consolas",large ? Appearance.Blocks[i].Max : Appearance.Blocks[i].Min);
                    Change(saved with { Look=new(theme.Id,Pick(0),Pick(1),Pick(2),Pick(3),Pick(4),Pick(5)), FontSize=Pick(5).Size!.Value });
                    await Task.Delay(90);
                    UpdateLayout();
                    ok &= Wordmark.FontSize==Pick(0).Size && Wordmark.OpacityMask!=null && Wordmark.ActualWidth>0 &&
                        Status.FontSize==Pick(1).Size && ConfigButton.FontSize==Pick(1).Size && UsageText.FontSize==Pick(1).Size &&
                        Header.ActualHeight<100 && Scroll.ViewportHeight>30 && Channel.ActualWidth>10 &&
                        ExportButtonsFit() &&
                        Wordmark.Foreground.ToString()=="#FF"+theme.Colors["Heading"][1..] &&
                        visibleCards.All(c=>c.Speaker.FontSize==Pick(2).Size && c.Time.FontSize==Pick(3).Size &&
                          c.Original.FontSize==Pick(4).Size && c.Japanese.FontSize==Pick(5).Size &&
                          c.Speaker.Foreground.ToString()=="#FF"+theme.Colors["SpeakerInk"][1..]) &&
                        before==(watcher,pipeline,ledger,ledger?.Used,session,generation,queue.Count,activeTerms) &&
                        archive.Saved==14 && archive.Finished==14 && cards==14 && completed==11 && originalOnly==3 && failed==0 &&
                        history.Count==14 && timer.IsEnabled;
                }
            }
            var snapshot=(watcher,pipeline,ledger,ledger?.Used,session,generation,history.Count,archive.Saved);
            Change(saved with { Texture = new("grunge",18) });
            UpdateLayout();
            ok &= cardTexture is System.Windows.Media.ImageBrush { IsFrozen:true, Opacity:.18 } &&
                visibleCards.All(c=>c.TextureLayer.Fill == cardTexture && c.TextureLayer.Data == c.Frame.Data) &&
                visibleCards.Last().MentionTag.IsVisible;
            foreach (var texture in new[] { "obsidian", "amber", "red" })
            {
                Change(saved with { Texture = new(texture,100) });
                UpdateLayout();
                ok &= cardTexture is System.Windows.Media.ImageBrush { IsFrozen:true, Opacity:1 } &&
                    visibleCards.All(c => c.TextureLayer.Fill == cardTexture && c.TextureLayer.Data == c.Frame.Data);
            }
            Change(saved with { Texture = new("local",18,new string('0',64)+".png") });
            ok &= textureFailed && visibleCards.All(c=>c.TextureLayer.Fill == null);
            Change(saved);
            ok &= !textureFailed && visibleCards.All(c=>c.TextureLayer.Fill == null) &&
                snapshot==(watcher,pipeline,ledger,ledger?.Used,session,generation,history.Count,archive.Saved);
            info+="\nCard background ・ grunge / missing / off";
            info+="\n4 themes × 6 blocks (min/max) ・ 420 DIP";
            Width = 680; Height = 720;
            ok &= visibleCards.Any(c=>c.Speaker.Text.StartsWith("自分 / SELF") && c.Frame.StrokeThickness==2.5);
            MessageBox.Show(this, info, ok ? "DEMO CHECK PASS" : "DEMO CHECK FAIL");
        }
        catch (Exception ex) { if (!closed) MessageBox.Show(ex.GetType().Name, "DEMO CHECK FAIL"); }
    }

    private void Scrolled(object sender, ScrollChangedEventArgs e)
    {
        if (e.OriginalSource != Scroll) return;
        bool bottom = Scroll.ScrollableHeight - Scroll.VerticalOffset < 1;
        if (e.ExtentHeightChange == 0 && e.ViewportHeightChange == 0 && e.VerticalChange != 0)
            following = bottom;
        if (bottom)
        {
            following = true;
            unread = 0;
            Pill.Visibility = Visibility.Collapsed;
            if (Feed.Children.Count > 500) Feed.Children.RemoveRange(0, Feed.Children.Count - 500);
        }
        else if (following) Scroll.ScrollToEnd();
    }

    private void Jump(object sender, RoutedEventArgs e)
    {
        following = true;
        Scroll.ScrollToEnd();
    }
}
