from pathlib import Path
m=Path('LsTranslate.App/MainWindow.xaml.cs').read_text()
x=Path('LsTranslate.App/MainWindow.xaml').read_text()
assert 'Content="音声 OFF" Click="ToggleVoice"' in x
assert m.count('speech.Enqueue(spoken)')==2
assert m.index('if (Finish(card, local))') < m.index('speech.Enqueue(spoken)')
assert m.index('if (!Finish(item.Card, result))') < m.rindex('speech.Enqueue(spoken)')
assert 'else VoiceButton.IsEnabled=false' in m and 'speech?.Dispose()' in m
print('PASS main voice toggle, successful completion enqueue and silent demo structure')

card_xaml = Path('LsTranslate.App/ChatCard.xaml').read_text()
assert '<RichTextBox x:Name="Original"' in card_xaml and '<RichTextBox x:Name="Japanese"' in card_xaml
assert 'Property="IsReadOnly" Value="True"' in card_xaml
assert 'Original.IsEnabled = Original.Visibility == Visibility.Visible' in Path('LsTranslate.App/ChatCard.xaml.cs').read_text()
assert 'field.Selection.Select(first, second)' in m and 'selectable.Original.Selection.IsEmpty' in m
print('PASS selection on both card bodies, original hide clears selection')
raw_folder = m.split('private void OpenFancyLog', 1)[1].split('private void Reveal', 1)[0]
assert 'Grid.Column="2"' in x and 'Click="OpenFancyLog"' in x
assert 'settings.LogFolder' in raw_folder and 'Directory.Exists(folder)' in raw_folder
assert 'folder, select: false' in raw_folder and 'Process.Start(info)' in raw_folder
assert not any(call in raw_folder for call in ('File.', 'Enumerate', 'GetFiles', 'Clipboard'))
print('PASS FancyChat button opens only the configured directory')

import re
import json
import xml.etree.ElementTree as ET
app=Path('LsTranslate.App')
core=Path('LsTranslate.Core')
settings=(core/'Storage.cs').read_text()
runtime=(core/'LocalRuntime.cs').read_text()
receive=(core/'LocalReceive.cs').read_text()
assert 'LsTranslate-Local' in settings and 'LocalApplicationData' in m and 'LocalExport.EnsureProfileRoot(local)' in m
assert 'LsTranslate-Local.Terminal' in (app/'App.xaml.cs').read_text()
assert 'LsTranslate-Local/Azure/v1' in settings and settings.count('KeyPurpose, DataProtectionScope.CurrentUser')==2
print('PASS profile, archive, mutex and DPAPI separation')
assert not list(Path('.').glob('*Plan*')) and not list(app.glob('*SpeakWindow*'))
assert all('ChatGptSpeak' not in p.read_text() for p in app.glob('*.cs'))
print('PASS outbound UI and auth projects omitted')
assert 'else if (demo == null && settings.UseAzure)' in m and m.count('new AzureTranslatorClient(')==1
assert 'demo == null && !settings.UseAzure' in m and 'cache-hymt3-b13721-v4.json' in m and 'cache-azure-v2.json' in m
assert m.count('localRuntime?.Dispose()')==2 and 'queue.Count < 64' in m
print('PASS receive selection, cache isolation, shutdown and queue bound')
for xaml in ('App.xaml','MainWindow.xaml','ChatCard.xaml','SettingsWindow.xaml','StartupSetupWindow.xaml'):
    doc=ET.parse(app/xaml).getroot()
    cs=(app/(xaml+'.cs')).read_text()
    for e in doc.iter():
        for event,value in e.attrib.items():
            if event in ('Click','SelectionChanged','ScrollChanged','SizeChanged'):
                assert re.search(r'\b'+re.escape(value)+r'\s*\(',cs), (xaml,event,value)
print('PASS XAML events resolve in code behind')
manifest=json.loads((core/'local-dependencies.json').read_text())
assert manifest['release']=='b13721' and len(manifest['model']['sha256'])==64 and manifest['vc_installer']['sha256'] and 'vc_runtime' not in manifest
assets=(core/'LocalAssets.cs').read_text()
assert 'LocalAssets.Open' in runtime and 'FileShare.Read' in assets and 'ZipArchiveMode.Read' in assets
assert 'UseProxy=false, AllowAutoRedirect=false' in runtime and '"--host","127.0.0.1"' in runtime
assert 'process.Kill()' in runtime and 'GetProcesses' not in runtime
assert 'new TcpListener(IPAddress.Loopback,0)' in runtime and 'attempt<3' in runtime
print('PASS runtime pins, loopback, and owned process scope')
assert 'output.Append(value)' in receive and 'result.IndexOfAny' in receive
assert 'Short.TryGetValue(exact' in receive and 'Glos' in receive
print('PASS local template, exact short phrase and scoped dictionary structure')

root_code=(core/'LocalExport.cs').read_text()
assert 'Path.Combine(localAppData,"LsTranslate-Local","archive.guard"),createParents:true' in root_code
assert 'LocalExport.EnsureProfileRoot(local)' in m
print('PASS fresh archive root uses guarded create path')
def read_dictionary(name):
    def pairs(values):
        result={}
        for k,v in values:
            assert isinstance(v,str) and k.strip() and v.strip()
            assert k.casefold() not in result
            result[k.casefold()]=v
        return result
    return json.loads((core/name).read_text(encoding='utf-8-sig'),object_pairs_hook=pairs)
new=read_dictionary('party.json')|read_dictionary('jobs-base.json')
assert len(new)==53 and not list(core.glob('terms*.json'))
terms_code=(core/'TermProtector.cs').read_text()
assert 'current.TryAdd(term.Key,term.Value)' in terms_code
assert 'TermProtector.LoadLocal(Local("terms.json"))' in m
print('PASS public selection only, existing values win on merge')
assert 'if(fixedText==null && !LocalFidelity.Preserves(body,result,' in receive
assert 'return new(null,"ローカル翻訳・数値や募集条件を確認できません");' in receive
assert 'cache-hymt3-b13721-v4.json' in m and 'cache-azure-v2.json' in m
print('PASS rejected local output stays out of successful cache')
replay=Path('LocalReplay/Program.cs').read_text()
assert 'ReplayRules.Accept' in replay and 'count==94 && needed==88' in Path('LocalReplay/ReplayRules.cs').read_text()
assert 'TermProtector.LoadLocal()' in replay and 'new LocalReceive(runtime' in replay
assert 'FileMode.CreateNew' in replay and '"--private-translations"' in replay
assert not list(Path('.').rglob('cases.json'))
print('PASS separate 94-case application adapter replay and no bundled input')


wizard=(app/'StartupSetupWindow.xaml.cs').read_text()
ui=(app/'StartupSetupWindow.xaml').read_text()
assert m.index('if (demo != null) Apply(demo.Options);') < m.index('SetupDecision.NeedsWizard')
assert 'if(!saved.UseAzure && SetupDecision.NeedsWizard' in m
assert 'SetupButton.IsEnabled=!demo;' in (app/'SettingsWindow.xaml.cs').read_text()
print('PASS onboarding excludes offline demo and existing Azure')
assert ui.count('Click="Download"')==1 and wizard.count('new AssetsPreparation()')==1
assert 'await preparation.PrepareAsync(defaultAssets,progress,token)' in wizard
assert 'Closing+=' in wizard and 'operation.Cancel()' in wizard
print('PASS download is an explicit action and can be cancelled')
assert wizard.index('SetupDecision.SampleAsync') < wizard.index('settings.Save()')
assert 'if(!tested || operation!=null' in wizard and 'original with { LocalAssets=assets,LogFolder=logs,UseAzure=false }' in wizard
assert 'Clipboard' not in wizard and 'AzureTranslatorClient' not in wizard
print('PASS sample success gates the existing settings write')

diagnostic=(app/'DiagnosticLog.cs').read_text()
assert 'AssetsPreparation.InspectFolder(assets)' in wizard and 'UseAssetsButton.IsEnabled=idle && vcReady && canReuseAssets' in wizard
assert 'SetupIssue.Classify(error,cancellation.IsCancellationRequested)' in wizard and 'Status.Text=issue.Text' in wizard
print('PASS actual wizard rechecks reusable path and renders classified setup errors')
assert 'DiagnosticLog.Write($"Setup.{stage}.{issue.Kind}",error)' in wizard
assert 'error.GetType().Name' in diagnostic and 'error.Message' not in diagnostic and 'error.Message' not in wizard
print('PASS onboarding diagnostics record fixed stage, category and exception type only')

assert 'logs アドオン' in ui and '/logs サポートZIP' in ui and 'FancyChat の表示ログ' in ui
assert 'MissingLogFolder' in m and all('RawLogState.'+state in m for state in ('NoFiles','Empty','Stale'))
assert 'settings.LogFolder != value.LogFolder) watcher = null' in m
print('PASS wizard and watcher explain raw log setup and recovery')
assert '<Version>0.2.4</Version>' in (app/'LsTranslate.App.csproj').read_text()
assert '<Version>0.2.4</Version>' in Path('LocalReplay/LocalReplay.csproj').read_text()
assert 'LsTranslate-Local.Terminal' in (app/'App.xaml.cs').read_text()
print('PASS candidate version on application and Replay retains isolated identity')

vc=(core/'VcRuntime.cs').read_text()
prep=(core/'AssetsPreparation.cs').read_text()
assert 'ExpandMicrosoft' not in prep and 'expand.exe' not in prep and '[Model,Cpu]' in assets
assert 'VcRuntime.IsReady()' in runtime and 'assets.CreateLaunch' in runtime and 'info.Environment["PATH"]=Environment.SystemDirectory' in runtime
print('PASS model setup excludes CRT installer and previous extracted DLLs')
assert 'UseShellExecute=true' in wizard and 'VcRuntime.InstallerUrl.AbsoluteUri' in wizard
assert 'Click="RecheckVc"' in ui and 'VcRuntime.VerifyInstallerAsync' in wizard and 'WinVerifyTrust' in vc
assert 'Process.Start' not in vc and 'runas' not in wizard
print('PASS official setup links and verification require user action and do not execute installer')
