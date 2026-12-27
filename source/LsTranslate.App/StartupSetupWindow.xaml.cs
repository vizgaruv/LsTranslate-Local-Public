using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Windows;
using System.Windows.Controls;
using LsTranslate.Core;
using Microsoft.Win32;

namespace LsTranslate.App;

public partial class StartupSetupWindow : Window
{
    private readonly Settings original;
    private string defaultAssets=Path.Combine(Environment.GetFolderPath(
        Environment.SpecialFolder.LocalApplicationData),"LsTranslate-Local","assets");
    private CancellationTokenSource? operation;
    private bool closeWhenDone, tested, canReuseAssets, vcReady;
    private string assets, logs;
    private int page;
    public Settings Result { get; private set; }

    public StartupSetupWindow(Settings original)
    {
        InitializeComponent();
        this.original=Result=original;
        assets=original.LocalAssets;
        logs=original.LogFolder;
        SampleInput.Text=SetupDecision.SampleText;
        Width=Math.Max(MinWidth,Math.Min(Width,SystemParameters.WorkArea.Width-12));
        Height=Math.Max(MinHeight,Math.Min(Height,SystemParameters.WorkArea.Height-20));
        Closing+=(_,e)=>
        {
            if(operation==null) return;
            e.Cancel=true;
            closeWhenDone=true;
            operation.Cancel();
        };
        ShowPage(0);
    }

    private void ShowPage(int step)
    {
        page=step;
        Heading.Text=step switch
        {
            0=>"1 / 4  ようこそ", 1=>"2 / 4  翻訳の準備",
            2=>"3 / 4  ゲーム接続", _=>"4 / 4  翻訳テスト"
        };
        var panels=new[]{Welcome,PreparePage,LogsPage,SamplePage};
        for(int i=0;i<panels.Length;i++) panels[i].Visibility=i==step?Visibility.Visible:Visibility.Collapsed;
        Status.Text="";
        if(step==1)
        {
            ReadVc();
            AssetsLabel.Text=assets;
            var issue=assets.Length>0 ? AssetsPreparation.InspectFolder(assets) : null;
            canReuseAssets=assets.Length>0 && issue==null;
            UseAssetsButton.Visibility=canReuseAssets ? Visibility.Visible : Visibility.Collapsed;
            if(issue is { } invalid) Status.Text=invalid.Text;
        }
        if(step==3) { tested=false; SampleResult.Text=""; }
        Refresh();
    }

    private void Refresh()
    {
        bool idle=operation==null;
        BackButton.IsEnabled=idle && page>0;
        CloseButton.Content=idle ? "閉じる" : "中止";
        Destination.IsEnabled=DownloadButton.IsEnabled=ChooseAssetsButton.IsEnabled=idle && vcReady;
        UseAssetsButton.IsEnabled=idle && vcReady && canReuseAssets;
        VcActions.IsEnabled=idle;
        LogsPage.IsEnabled=idle;
        ToSampleButton.IsEnabled=LogFolderDiscovery.IsUsable(logs);
        SampleButton.IsEnabled=idle;
        FinishButton.IsEnabled=idle && tested;
    }

    private void Begin(object sender,RoutedEventArgs e) => ShowPage(1);
    private void Back(object sender,RoutedEventArgs e) => ShowPage(page-1);
    private void Dismiss(object sender,RoutedEventArgs e)
    {
        if(operation==null) Close();
        else
        {
            Status.Text="中止しています。再度開始すると途中から続けられます。";
            operation.Cancel();
        }
    }

    private async Task Run(string stage,Func<CancellationToken,Task> work)
    {
        if(operation!=null) return;
        using var cancellation=new CancellationTokenSource();
        operation=cancellation;
        Refresh();
        try { await work(cancellation.Token); }
        catch(Exception error) when(error is IOException or UnauthorizedAccessException or InvalidDataException
            or HttpRequestException or OperationCanceledException or ArgumentException or NotSupportedException)
        {
            var issue=SetupIssue.Classify(error,cancellation.IsCancellationRequested);
            ReportFailure(stage,issue,error);
        }
        finally
        {
            operation=null;
            if(closeWhenDone) Close();
            else Refresh();
        }
    }

    private void ReadVc()
    {
        vcReady=VcRuntime.IsReady();
        VcActions.Visibility=vcReady?Visibility.Collapsed:Visibility.Visible;
        VcStatus.Text=vcReady ? "Microsoft Visual C++ x64 ランタイムを確認済み。"
            : "CPU翻訳には Microsoft Visual C++ x64 ランタイムが必要です。公式のファイルを保存し、照合後にご自身で実行してください。完了したら再検査します。";
    }

    private void RecheckVc(object sender,RoutedEventArgs e)
    {
        ReadVc();
        Refresh();
        Status.Text=vcReady ? "準備を続けられます。" : "対応した Microsoft Visual C++ x64 をまだ確認できません。";
    }

    private void OpenVcInstaller(object sender,RoutedEventArgs e)
    {
        try
        {
            using var opened=Process.Start(new ProcessStartInfo(VcRuntime.InstallerUrl.AbsoluteUri) { UseShellExecute=true });
            Status.Text="ブラウザーで公式ファイルを保存し、保存したセットアップを照合してください。";
        }
        catch(System.ComponentModel.Win32Exception error)
        {
            DiagnosticLog.Write("Setup.Vc.Open",error);
            Status.Text="ブラウザーを開けません。導入ガイドの公式リンクを使ってください。";
        }
    }

    private async void CheckVcInstaller(object sender,RoutedEventArgs e)
    {
        var picker=new OpenFileDialog { Title="保存したMicrosoft公式セットアップを選ぶ",Filter="セットアップ (*.exe)|*.exe" };
        if(picker.ShowDialog(this)!=true) return;
        await Run("VcInstaller",async token=>
        {
            Status.Text="SHA256 と Microsoft 署名を確認しています。";
            Status.Text=(await VcRuntime.VerifyInstallerAsync(picker.FileName,token)) switch
            {
                InstallerCheck.Verified=>"SHA256 と Microsoft 署名を確認しました。ご自身でそのファイルを開き、Windows の発行元表示を確認してください。",
                InstallerCheck.WrongFile=>"固定版のサイズまたは SHA256 と一致しません。公式の固定版を取得し直してください。",
                InstallerCheck.SignatureUnverified=>"Microsoft 署名を確認できませんでした。ファイルを実行せず、ネット接続とWindowsの証明書の状態を確認してください。",
                _=>"選んだセットアップを読み取れません。固定ドライブ上のファイルを選んでください。"
            };
        });
    }

    private void ReportFailure(string stage,SetupIssue issue,Exception error)
    {
        DiagnosticLog.Write($"Setup.{stage}.{issue.Kind}",error);
        Status.Text=issue.Text;
        if(stage=="ExistingAssets" && issue.Kind is SetupFailure.MissingFolder or SetupFailure.UnsafePath)
        {
            canReuseAssets=false;
            UseAssetsButton.Visibility=Visibility.Collapsed;
        }
        if(issue.Kind==SetupFailure.Integrity && page==1)
            Status.Text+=" 既存ファイルは保持しました。「別の保存先で準備」で新しい親フォルダーを選べます。";
    }

    private void ChooseDestination(object sender,RoutedEventArgs e)
    {
        if(operation!=null || !vcReady) return;
        var pick=new OpenFolderDialog { Title="固定ドライブの親フォルダーを選択（中断後は同じ親を選択）" };
        if(pick.ShowDialog(this)!=true) return;
        if(!LogFolderDiscovery.IsUsable(pick.FolderName))
        {
            Status.Text="読み取り可能なローカルの固定ドライブを選んでください。";
            return;
        }
        defaultAssets=Path.Combine(pick.FolderName,"LsTranslate-Local-assets");
        Status.Text="保存先 "+defaultAssets+"。ダウンロード開始・再開を押してください。";
    }

    private async void Download(object sender,RoutedEventArgs e)
    {
        if(!vcReady || operation!=null) return;
        if(MessageBox.Show(this,"公式モデル等の準備先を確認してください。\n"+defaultAssets+
            "\n使用可能な一式がなければ約1.4 GB取得します。","準備先",MessageBoxButton.OKCancel)!=MessageBoxResult.OK) return;
        await Run("Download",async token=>
        {
            using var preparation=new AssetsPreparation();
            Status.Text="公式配布ファイルを準備しています。";
            var progress=new Progress<AssetProgress>(p=>
            {
                if(page!=1 || operation?.IsCancellationRequested!=false) return;
                DownloadProgress.Value=100.0*p.Received/p.Total;
                Status.Text=$"{p.Stage} ・ 残り {Math.Max(0,(p.Total-p.Received)/1_000_000.0):N1} MB";
            });
            await preparation.PrepareAsync(defaultAssets,progress,token);
            token.ThrowIfCancellationRequested();
            assets=defaultAssets;
            await OpenLogs(token);
        });
    }

    private async void ChooseAssets(object sender,RoutedEventArgs e)
    {
        var picker=new OpenFolderDialog { Title="準備済みの assets フォルダーを選ぶ" };
        if(picker.ShowDialog(this)!=true) return;
        assets=picker.FolderName;
        ShowPage(1);
        if(vcReady && canReuseAssets) await VerifySelected();
    }

    private async void VerifyAssets(object sender,RoutedEventArgs e) => await VerifySelected();

    private Task VerifySelected() => Run("ExistingAssets",async token=>
    {
        Status.Text="準備済みファイルのサイズと SHA256 を照合しています。";
        await AssetsPreparation.VerifyAsync(assets,token);
        token.ThrowIfCancellationRequested();
        await OpenLogs(token);
    });

    private async Task OpenLogs(CancellationToken token)
    {
        var candidates=await Task.Run(()=>LogFolderDiscovery.Discover(logs),token);
        token.ThrowIfCancellationRequested();
        LogsBox.ItemsSource=candidates;
        LogsBox.SelectedIndex=candidates.Count>0?0:-1;
        ShowPage(2);
        Status.Text=candidates.Count==0 ? "候補がありません。logs が .log を出力する実際のフォルダーを参照から選んでください。"
            : "空でも設定できます。開始後、logs が .log を作成・更新するか確認してください。";
    }

    private void LogsChanged(object sender,SelectionChangedEventArgs e)
    {
        if(LogsBox.SelectedItem is not string folder) return;
        logs=folder;
        LogsLabel.Text=folder;
        ToSampleButton.IsEnabled=true;
    }

    private void ChooseLogs(object sender,RoutedEventArgs e)
    {
        var picker=new OpenFolderDialog { Title="logs アドオンの生ログ出力フォルダーを選ぶ" };
        if(picker.ShowDialog(this)!=true) return;
        if(!LogFolderDiscovery.IsUsable(picker.FolderName))
        {
            Status.Text="読み取れるローカルのフォルダーを選んでください。";
            return;
        }
        var choices=(LogsBox.ItemsSource as IEnumerable<string>) ?? [];
        LogsBox.ItemsSource=LogFolderDiscovery.Candidates(picker.FolderName,choices);
        LogsBox.SelectedIndex=0;
        Status.Text="空でも設定できます。開始後、logs が .log を作成・更新するか確認してください。";
    }

    private void ToSample(object sender,RoutedEventArgs e)
    {
        if(LogFolderDiscovery.IsUsable(logs)) ShowPage(3);
        else Status.Text="ログフォルダーを選び直してください。";
    }

    private async void RunSample(object sender,RoutedEventArgs e)
    {
        tested=false;
        SampleResult.Text="";
        await Run("Sample",async token=>
        {
            Status.Text="モデルを起動し、固定文を翻訳しています。";
            using var runtime=new LocalRuntime(assets);
            var result=await Task.Run(async ()=>
            {
                var dictionary=TermProtector.LoadLocal(CardTexture.LocalPath(Path.Combine(Settings.Folder,"terms.json")));
                return await SetupDecision.SampleAsync(runtime,dictionary,token);
            },token);
            token.ThrowIfCancellationRequested();
            tested=result is {Text:{Length:>0},Error:null};
            SampleResult.Text=tested ? result.Text : "";
            Status.Text=tested ? "試訳が完了しました。" : result.Error ?? "試訳を確認できませんでした。";
        });
    }

    private void Finish(object sender,RoutedEventArgs e)
    {
        if(!tested || operation!=null || !VcRuntime.IsReady() || !LogFolderDiscovery.IsUsable(logs) || !AssetsPreparation.IsPresent(assets))
        {
            Status.Text="フォルダーを確認して、もう一度試訳してください。";
            return;
        }
        var settings=original with { LocalAssets=assets,LogFolder=logs,UseAzure=false };
        try
        {
            Directory.CreateDirectory(Settings.Folder);
            settings.Save();
            Result=settings;
            DialogResult=true;
        }
        catch(Exception error) when(error is IOException or UnauthorizedAccessException)
        {
            Status.Text="設定を保存できません。保存先を確認してください。";
        }
    }
}
