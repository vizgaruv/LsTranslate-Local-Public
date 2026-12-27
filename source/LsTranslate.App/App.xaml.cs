using System.IO;
using System.Windows;
using LsTranslate.Core;

namespace LsTranslate.App;

public partial class App : Application
{
    private Mutex? instance;
    private DemoSession? demo;

    public App()
    {
        DispatcherUnhandledException += (_, e) =>
        {
            DiagnosticLog.Write("Dispatcher", e.Exception);
            e.Handled = true;
        };
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
            DiagnosticLog.Write("AppDomain", e.ExceptionObject as Exception ?? new Exception());
    }

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        bool check = e.Args is ["--demo-check"];
        bool offline = check || e.Args is ["--demo"];
        if (!offline && e.Args.Length != 0) { Shutdown(2); return; }
        instance = new Mutex(true, offline ? "LsTranslate-Local.Terminal.Demo" : "LsTranslate-Local.Terminal", out bool created);
        if (!created) { Shutdown(3); return; }
        try
        {
            if (offline) demo = new DemoSession();
            DiagnosticLog.Root = demo == null
                ? Path.GetDirectoryName(CardTexture.LocalPath(Path.Combine(Settings.Folder,"diagnostic.log"),createParents:true))!
                : Directory.CreateDirectory(Path.Combine(demo.Root,"diagnostics")).FullName;
            MainWindow = new MainWindow(demo, check);
            MainWindow.Show();
        }
        catch (Exception error)
        {
            DiagnosticLog.Write("Startup", error);
            MessageBox.Show("LsTranslate v0.2.4 を開始できません。保存先と空き容量を確認してください。");
            Shutdown(1);
        }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        demo?.Dispose();
        instance?.Dispose();
        base.OnExit(e);
    }
}
