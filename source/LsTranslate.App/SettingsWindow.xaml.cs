using System.Windows.Controls;
using System.Globalization;
using System.Diagnostics;
using System.IO;
using System.Windows;
using Microsoft.Win32;
using LsTranslate.Core;

namespace LsTranslate.App;

public partial class SettingsWindow : Window
{
    public Settings Result { get; private set; }

    private readonly bool demo;

    private readonly string root;
    private readonly List<(ComboBox Font, TextBox Size)> rows = [];
    private string? initialKey;
    private readonly double initialAlpha;
    private byte[]? pickedTexture;
    private readonly VoicevoxEngine? voiceEngine;
    private readonly SpeechQueue? speech;
    private readonly CancellationTokenSource voicePage=new();
    private bool voiceBusy,voiceClosed;

    public SettingsWindow(Settings settings, string? demoRoot,VoicevoxEngine? voiceEngine=null,SpeechQueue? speech=null)
    {
        InitializeComponent();
        Result = settings;
        this.voiceEngine=voiceEngine;
        this.speech=speech;
        var voice=settings.Voice.Bounded();
        VoiceEnabled.IsChecked=voice.Enabled;
        VoiceSpeed.Value=voice.Speed;
        VoiceVolume.Value=voice.Volume;
        VoiceReadSpeaker.IsChecked=voice.ReadSpeaker;
        SavedVoice.Text=voice.Style==null ? "既定候補は、利用可能なら「ちび式じい」です。" :
            "保存済みの音声があります。一覧を取得すると音声名を確認できます。";
        VoiceControls.IsEnabled=voiceEngine!=null && speech!=null;
        VoiceStatus.Text=VoiceControls.IsEnabled ? speech!.Status : "デモでは音声を再生しません。";
        Closed+=(_,_)=> { voiceClosed=true; voicePage.Cancel(); if(!voiceBusy) voicePage.Dispose(); };
        demo = demoRoot != null;
        SetupButton.IsEnabled=!demo;
        root = demoRoot ?? Settings.Folder;
        MaxHeight = Math.Max(200, Math.Min(650,SystemParameters.WorkArea.Height-22));
        Width = Math.Min(476, SystemParameters.WorkArea.Width-12);
        var themes = new Themes(root);
        var look = settings.Look ?? new();
        ThemeBox.ItemsSource = themes.Items;
        ThemeBox.SelectedItem = themes.Choose(look.Theme);
        Warnings.Text = themes.Warning;
        if (themes.Choose(look.Theme).Id != look.Theme) Warnings.Text += " 選択テーマが見つからず C を使用。";
        var names = Visuals.Installed.Order().Prepend("標準").ToArray();
        var faces = look.Rows();
        for (int i=0;i<faces.Length;i++)
        {
            var block=Appearance.Blocks[i];
            var face=faces[i];
            var family=Appearance.Resolve(face?.Family,Visuals.Installed);
            if (family==null && face?.Family!=null) Warnings.Text += $" {block.Label}のフォントなし。標準で代替。";
            var line=new DockPanel { Margin=new Thickness(0,2,0,2) };
            var label=new TextBlock { Width=82, Text=block.Label, VerticalAlignment=VerticalAlignment.Center };
            var range=new TextBlock { Width=54, Text=$" {block.Min}–{block.Max}", FontSize=12, VerticalAlignment=VerticalAlignment.Center };
            var font=new ComboBox { ItemsSource=names, SelectedItem=family ?? names[0], Padding=new Thickness(4), IsTextSearchEnabled=true };
            var n=face?.Size;
            if(n.HasValue && !Appearance.Valid(i,n.Value)) { n=null; Warnings.Text+=$" {block.Label}サイズ範囲外。標準で代替。"; }
            if(i==5) n ??= Appearance.Legacy(settings.FontSize);
            var size=new TextBox { Width=52, Margin=new Thickness(5,0,0,0), Text=n?.ToString(CultureInfo.InvariantCulture) ?? "" };
            font.SetValue(System.Windows.Automation.AutomationProperties.NameProperty,block.Label+" フォント");
            size.SetValue(System.Windows.Automation.AutomationProperties.NameProperty,block.Label+" サイズ");
            DockPanel.SetDock(range,Dock.Right);
            DockPanel.SetDock(size,Dock.Right);
            line.Children.Add(label); line.Children.Add(range); line.Children.Add(size); line.Children.Add(font);
            FontRows.Children.Add(line);
            rows.Add((font,size));
        }
        if (demo)
        {
            Title = "v0.2.4 DEMO ・ 外観のみ変更可";
            ResetTerms.IsEnabled=ClearCache.IsEnabled=SaveCache.IsEnabled=MergeTermsButton.IsEnabled = ImportTermsButton.IsEnabled = SaveHistory.IsEnabled = KeyBox.IsEnabled = BrowseButton.IsEnabled = SaveButton.IsEnabled = false;
            Folder.IsReadOnly = true;
            Error.Text = "デモ専用 ・ 保存と通信は無効です。";
        }
        Engine.SelectedIndex = !demo && settings.UseAzure ? 1 : 0;
        AssetsFolder.Text = demo ? "" : settings.LocalAssets;
        Engine.IsEnabled = !demo;
        UpdateEngineFields();
        Region.Text = settings.Region;
        Names.Text = settings.Names;
        Folder.Text = demo ? "DEMO / 合成ログ専用" : settings.LogFolder;
        One.IsChecked = settings.Ls1;
        Two.IsChecked = settings.Ls2;
        Pin.IsChecked = settings.Topmost;
        Original.IsChecked = settings.ShowOriginal;
        SaveHistory.IsChecked = settings.SaveDailyLogs;
        SaveCache.IsChecked=settings.SaveCache;
        Alpha.Value = settings.Opacity * 100;

        initialAlpha=Alpha.Value;
        SelfName.Text = settings.SelfName;
        TextureMode.SelectedIndex = TextureIndex(settings.Texture);
        TextureStrength.Value = Math.Clamp(settings.Texture?.Strength ?? 12,0,CardTexture.MaxStrength);
        TextureMode.SelectionChanged += (_, _) =>
        {
            if (TextureMode.SelectedIndex == 1 && TextureStrength.Value <= 18)
                TextureStrength.Value = 42;
        };
        if (TextureMode.SelectedIndex == 2)
            TextureStatus.Text = "取り込み済み画像。適用後にカードで確認できます。";
        Limit.Text = settings.DailyLimit.ToString();
    }

    private void OpenThemes(object sender, RoutedEventArgs e)
    {
        try
        {
            var path=Themes.Folder(root,true);
            using var process=Process.Start(LocalExport.Explorer(Environment.GetFolderPath(Environment.SpecialFolder.Windows),path,select:false));
            if(process==null) throw new IOException();
            Error.Text="JSON を追加したら設定を開き直してください。" + (demo ? " デモ終了時に一時フォルダーは消えます。" : "");
        }
        catch(Exception){ Error.Text="テーマフォルダーを開けません。権限やリンクを確認してください。"; }
    }

    private static int TextureIndex(CardTexture? texture) => texture?.Mode switch
        { "grunge" => 1, "local" => 2, "obsidian" => 3, "amber" => 4, "red" => 5, _ => 0 };

    private static string TextureModeAt(int index) => index switch
        { 1 => "grunge", 2 => "local", 3 => "obsidian", 4 => "amber", 5 => "red", _ => "off" };

    private void BrowseTexture(object sender, RoutedEventArgs e)
    {
        var mode = TextureMode;
        var status = TextureStatus;
        var picker = new OpenFileDialog
        {
            Filter = "画像 (*.png;*.jpg;*.jpeg)|*.png;*.jpg;*.jpeg",
            CheckFileExists = true,
            DereferenceLinks = false,
            RestoreDirectory = true
        };
        if (picker.ShowDialog(this) != true) return;
        try
        {
            var chosen = CardTextures.Pick(picker.FileName);
            pickedTexture = chosen;
            mode.SelectedIndex = 2;
            status.Text = "画像を確認しました。「外観だけ適用」で反映します。";
        }
        catch (Exception)
        {
            status.Text = "画像を読み込めません。ローカルの PNG / JPEG、8 MiB 以下、各辺 4096 以下、800 万画素以下をご確認ください。";
        }
    }

    internal Settings? ReadAppearance()
    {
        if (ThemeBox.SelectedItem is not Palette selected) return null;
        Face[] f=new Face[6];
        for(int i=0;i<f.Length;i++)
        {
            var row=rows[i];
            if(!Appearance.Parse(i,row.Size.Text,out var n))
            {
                var b=Appearance.Blocks[i];
                Error.Text=$"{b.Label}は {b.Min}～{b.Max} の半角数値で指定してください。";
                row.Size.Focus();
                row.Size.BringIntoView();
                return null;
            }
            f[i]=new(row.Font.SelectedIndex>0 ? (string)row.Font.SelectedItem : null,n);
        }
        var mode = TextureModeAt(TextureMode.SelectedIndex);
        string? file = Result.Texture?.File;
        if (mode == "local" && file == null && pickedTexture == null)
        {
            Error.Text = "PNG / JPEG を選択してください。";
            return null;
        }
        return Result with
        {
            Voice = ReadVoice(),
            SelfName = SelfName.Text.Trim(),
            Texture = new(mode,(int)TextureStrength.Value,file),
            Look = new(selected.Id,f[0],f[1],f[2],f[3],f[4],f[5]),
            FontSize = f[5].Size ?? 21
        };
    }

    private VoiceOptions ReadVoice() => (new VoiceOptions(VoiceEnabled.IsChecked==true,
        (VoiceStyles.SelectedItem as VoiceStyle)?.Id ?? Result.Voice.Style,VoiceSpeed.Value,VoiceVolume.Value,VoiceReadSpeaker.IsChecked==true)).Bounded();

    private async void ReadStyles(object sender,RoutedEventArgs e)
    {
        await RunVoice("音声一覧を取得中…",async token=>
        {
            var selected=ReadVoice().Style;
            var list=await voiceEngine!.StylesAsync(token);
            if(voiceClosed) return;
            VoiceStyles.ItemsSource=list;
            VoiceStyles.SelectedItem=VoicevoxEngine.Select(list,selected);
            VoiceStatus.Text=VoiceStyles.SelectedItem!=null ? "VOICEVOX に接続しました。" :
                "保存済みの音声がありません。別のスタイルを選択してください。";
        });
    }

    private async void PreviewVoice(object sender,RoutedEventArgs e)
    {
        await RunVoice("試聴中…",async token=>
        {
            await speech!.Preview(ReadVoice(),token);
            if(!voiceClosed) VoiceStatus.Text=speech.Status;
        });
    }

    private async Task RunVoice(string status,Func<CancellationToken,Task> action)
    {
        if(voiceBusy || voiceEngine==null || speech==null) return;
        voiceBusy=true;
        VoiceRefresh.IsEnabled=VoicePreview.IsEnabled=false;
        VoiceStatus.Text=status;
        try { await action(voicePage.Token); }
        catch(Exception ex)
        {
            if(!voiceClosed) VoiceStatus.Text=ex switch
            {
                System.Net.Http.HttpRequestException or OperationCanceledException => "接続できません。VOICEVOX を起動してからお試しください。",
                InvalidDataException or System.Text.Json.JsonException or KeyNotFoundException or InvalidOperationException => "VOICEVOX の応答を読み取れないか、利用可能な音声がありません。",
                _ => "音声処理に失敗しました。設定をご確認ください。"
            };
        }
        finally
        {
            voiceBusy=false;
            if(voiceClosed) voicePage.Dispose();
            else VoiceRefresh.IsEnabled=VoicePreview.IsEnabled=true;
        }
    }

    private void LookOnly(object sender,RoutedEventArgs e)
    {
        if(ReadAppearance() is Settings next) Commit(next);
    }

    private void Commit(Settings next)
    {
        try
        {
            if (next.Texture?.Mode == "local" && pickedTexture != null)
                next = next with { Texture = next.Texture with { File = CardTextures.Import(root,pickedTexture) } };
            if(!demo) { Directory.CreateDirectory(Settings.Folder); next.Save(); }
            Result=next;
            DialogResult=true;
        }
        catch(Exception ex){ DiagnosticLog.Write("Settings.Save",ex); Error.Text="保存できません。保存先を確認してください。"; }
    }

    private void EngineChanged(object sender,SelectionChangedEventArgs e) => UpdateEngineFields();

    private void UpdateEngineFields()
    {
        if (KeyBox==null || Region==null || AssetsBrowse==null || Engine==null) return;
        bool cloud=!demo && Engine.SelectedIndex==1;
        AssetsBrowse.IsEnabled=!demo && !cloud;
        KeyBox.IsEnabled=Region.IsEnabled=cloud;
        if(cloud && initialKey==null)
        {
            try { KeyBox.Password=initialKey=Result.ReadKey(); }
            catch(Exception) { keyInvalid=true; initialKey=""; Error.Text="Azure キーを再入力してください。"; }
        }
    }

    public bool DictionaryChanged {get;private set;}
    public bool ClearRequested {get;private set;}
    private bool keyInvalid;
    private void ClearSaved(object sender,RoutedEventArgs e)
    {
        if(demo || MessageBox.Show(this,"画面を閉じると両エンジンの現在のキャッシュを .bak に退避します。保存停止はチェックを外して保存してください。","キャッシュ",MessageBoxButton.YesNo)!=MessageBoxResult.Yes) return;
        ClearRequested=true;
        Error.Text="画面を閉じて退避を実行してください。";
    }
    private void ResetDictionary(object sender,RoutedEventArgs e)
    {
        if(demo || MessageBox.Show(this,"terms.json を .bak に退避して既定辞書に戻しますか？","辞書",MessageBoxButton.YesNo)!=MessageBoxResult.Yes) return;
        try { Settings.Retire(Path.Combine(root,"terms.json")); DictionaryChanged=true; Error.Text="画面を閉じると反映されます。"; }
        catch(Exception) { Error.Text="辞書を退避できません。"; }
    }

    private void MergeTerms(object sender,RoutedEventArgs e)
    {
        if(demo) return;
        if(MessageBox.Show(this,"既定53語の不足分を追加します。現在の訳語は優先されます。",
            "受信用辞書の更新",MessageBoxButton.YesNo)!=MessageBoxResult.Yes) return;
        try
        {
            int added = TermProtector.MergeLocalDefaults(Path.Combine(root,"terms.json"));
            DictionaryChanged=true; Error.Text=$"{added}語を追加しました。設定画面を閉じると反映されます。";
        }
        catch(Exception) { Error.Text="辞書を更新できません。設定フォルダーと JSON を確認してください。"; }
    }

    private void ImportTerms(object sender,RoutedEventArgs e)
    {
        if(demo) return;
        var picker=new OpenFileDialog { Filter="用語辞書 (*.json)|*.json", CheckFileExists=true,
            DereferenceLinks=false, RestoreDirectory=true };
        if(picker.ShowDialog(this)!=true) return;
        if(MessageBox.Show(this,"現在の辞書を退避し、既存語優先で JSON の不足語を追加しますか？",
            "辞書の取り込み",MessageBoxButton.YesNo)!=MessageBoxResult.Yes) return;
        try
        {
            TermProtector.Import(picker.FileName,Path.Combine(root,"terms.json"));
            DictionaryChanged=true; Error.Text="辞書を保存しました。設定画面を閉じると反映されます。";
        }
        catch(Exception) { Error.Text="辞書を読み込めません。UTF-8 JSON の形式とサイズを確認してください。"; }
    }

    private void OpenSetup(object sender,RoutedEventArgs e)
    {
        if(demo) return;
        var setup=new StartupSetupWindow(Result) { Owner=this };
        if(setup.ShowDialog()!=true) return;
        Result=setup.Result;
        DialogResult=true;
    }

    private void BrowseAssets(object sender,RoutedEventArgs e)
    {
        if(demo) return;
        var picker=new OpenFolderDialog();
        if(picker.ShowDialog(this)==true) AssetsFolder.Text=picker.FolderName;
    }

    private void Browse(object sender, RoutedEventArgs e)
    {
        if (demo) return;
        var picker = new OpenFolderDialog();
        if (picker.ShowDialog(this) == true) Folder.Text = picker.FolderName;
    }

    private void Save(object sender, RoutedEventArgs e)
    {
        if (demo) return;
        if (!LogFolderDiscovery.IsUsable(Folder.Text.Trim()))
        {
            Error.Text = "参照から実在するログフォルダーを選んでください。キーは空欄でも保存できます。";
            return;
        }
        if(Engine.SelectedIndex==0 && (!AssetsPreparation.IsPresent(AssetsFolder.Text) || !VcRuntime.IsReady()))
        {
            Error.Text="ローカル翻訳のセットアップで VC と assets を確認してください。";
            return;
        }
        int limit=Result.DailyLimit;
        if (Engine.SelectedIndex==1 && (!int.TryParse(Limit.Text,out limit) || limit < 0 || string.IsNullOrWhiteSpace(Region.Text)))
        {
            Error.Text = "リージョンと上限（0以上の整数）を確認してください。";
            return;
        }
        try
        {
            if(ReadAppearance() is not Settings next) return;
            if(Engine.SelectedIndex==1 && (keyInvalid || KeyBox.Password != (initialKey ?? "")))
            {
                if(keyInvalid && KeyBox.Password.Trim().Length==0)
                {
                    Error.Text="復号できないキーを保持しています。キーを再入力するかローカルを選んでください。";
                    return;
                }
                next=next.WithKey(KeyBox.Password.Trim());
            }
            Commit(next with
            {
                UseAzure = Engine.SelectedIndex==1,
                LocalAssets = AssetsFolder.Text,
                Region = Engine.SelectedIndex!=1 || Region.Text == Result.Region ? Result.Region : Region.Text.Trim(),
                Names = Names.Text == Result.Names ? Result.Names : Names.Text.Trim(),
                LogFolder = Folder.Text == Result.LogFolder ? Result.LogFolder : Folder.Text.Trim(),
                Ls1 = One.IsChecked == true, Ls2 = Two.IsChecked == true, Topmost = Pin.IsChecked == true,
                SaveDailyLogs = SaveHistory.IsChecked == true, SaveCache=SaveCache.IsChecked==true,
                ShowOriginal = Original.IsChecked == true, DailyLimit = limit,
                Opacity = Alpha.Value == initialAlpha ? Result.Opacity : Alpha.Value / 100
            });
        }
        catch (Exception ex) { DiagnosticLog.Write("Settings.Save", ex); Error.Text = "保存できません。設定と保存先を確認してください。"; }
    }
}
