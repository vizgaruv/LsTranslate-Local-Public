from pathlib import Path
import xml.etree.ElementTree as ET
app=Path("LsTranslate.App")
def read(name):return (app/name).read_text()
checks={}
for f in ['App.xaml','MainWindow.xaml','ChatCard.xaml']:
    paths=[(p,c) for p in ET.parse(app/f).iter() for c in p if c.tag.endswith('}Path') and c.get('Stretch')=='Fill']
    checks[f]=bool(paths) and all(p.tag.endswith('}Canvas') and 'ActualWidth' in c.get('Width','') and 'ActualHeight' in c.get('Height','') for p,c in paths)
main=read('MainWindow.xaml.cs')
settings=read('SettingsWindow.xaml.cs')
checks['offline startup']='--demo' in read('App.xaml.cs') and 'StartupUri' not in read('App.xaml')
checks['safe diagnostics']=all(s not in read('DiagnosticLog.cs') for s in ['StackTrace','Message','Settings.Folder'])
checks['folder validation']='LogFolderDiscovery.IsUsable' in settings and 'Folder.Text.Trim()' in settings
checks['demo guard']='if (demo) return;' in settings and 'if (demo == null)' in main and 'new HttpClient' not in main.split('public MainWindow')[0]
checks['session isolation']='generation' in main and 'Drain.Finish' in main
checks['windows harness']='CheckLayout' in main
tree=ET.parse(app/'MainWindow.xaml')
def named(name):
    return next((e for e in tree.iter() if e.get('{http://schemas.microsoft.com/winfx/2006/xaml}Name')==name),None)
bar=named('ExportBar')
checks['independent export row']=bar is not None and bar.get('DockPanel.Dock')=='Top' and len([c for c in bar.iter() if c.tag.endswith('}ColumnDefinition') and c.get('Width')=='*'])==3
checks['two accessible buttons']=all(named(k) is not None and named(k) in list(bar) and named(k).get('Grid.Column')==str(i) and named(k).get('Click')==handler for i,(k,handler) in enumerate([('TermsButton','OpenTerms'),('LogButton','OpenLog')]))
checks['exports tied to display and finish']='Feed.Children.Add(card);' in main and 'card.ExportEntry = history.Add(message.Line)' in main and 'card.ExportEntry?.Complete(result)' in main
checks['inactive terms guarded']='activeTerms = null;' in main and '!timer.IsEnabled || activeTerms == null' in main and 'activeTerms = dictionary;' in main
checks['local demo export isolation']='if (demo != null) return demo.Root;' in main and 'SpecialFolder.LocalApplicationData' in main
checks['windows check button widths']='ExportButtonsFit()' in main and 'TermsButton, LogButton, FancyLogButton' in main
card=read('ChatCard.xaml.cs')
checks['language-independent display']=main.index('Feed.Children.Add(card)') < main.index('if (message.NeedsTranslation)') and 'Finish(card, local)' in main
checks['viewer fallback']='outcome.ShowOriginal(settings.ShowOriginal)' in card and 'primary ? Japanese.FontSize' in card
checks['templates on both layers']='SetBody(Original, message.Line.Body)' in card and 'SetBody(Japanese, result.Text' in card and 'new Run(token.Value)' in card
checks['viewer demo-check']='ShowOriginal = false' in main and 'originalOnly == 3' in main and 'history.Count == 14' in main
checks['dictionary sync after activation']='activeTerms = dictionary;' in main and main.index('activeTerms = dictionary;') < main.index('SyncDictionary();',main.index('activeTerms = dictionary;')) < main.index('timer.Start();')
checks['folder reveal only']='LocalExport.Logs(ArchiveRoot())' in main and 'select: dictionary' in main and 'LocalExport.Log(' not in main
checks['automatic recording wired']='history = new DisplayHistory(archive)' in main and 'archive.Saved' in main and 'archive.Failures' in main and 'archive.CancelPending(' in main
checks['automatic recording toggle']='SaveHistory.IsChecked = settings.SaveDailyLogs;' in settings and 'SaveDailyLogs = SaveHistory.IsChecked == true' in settings and 'archive.Enabled = value.SaveDailyLogs' in main
checks['demo archive validation']='archive.Saved == 14' in main and 'archive.Finished == 14' in main and 'File.ReadLines(f).Count()) == 28' in main
checks['isolated title wear']=len([e for e in tree.iter() if e.tag.endswith('.OpacityMask')])==1 and 'OpacityMask' not in read('ChatCard.xaml') and any(e.tag.endswith('.OpacityMask') for e in named('Wordmark'))
checks['scale down header']=named('Header') is not None and read('MainWindow.xaml').count('StretchDirection="DownOnly"')>=3 and 'MaxHeight="40"' in read('MainWindow.xaml')
checks['safe buttons']='Background="Transparent"' in read('App.xaml') and 'StretchDirection="DownOnly"' in read('App.xaml')
checks['theme demo isolation']='demo?.Root ?? Settings.Folder' in main and 'demoRoot ?? Settings.Folder' in settings and 'if(!demo)' in settings
checks['installed fonts only']='Fonts.SystemFontFamilies' in read('Visuals.cs') and 'Yu Gothic UI, Meiryo' in read('Visuals.cs')
checks['six rows and scroll']='FontRows.Children.Add' in settings and 'ScrollViewer' in read('SettingsWindow.xaml') and 'ReadAppearance' in settings
look=main.split('private void ApplyLook()')[1].split('private void Apply(Settings')[0]
checks['existing cards refreshed']='foreach (ChatCard card in Feed.Children)' in look and 'card.Apply(settings);' in look and 'Visuals.Set' in look and 'SetResourceReference' in card
checks['watcher preserved']='settings.OnlyAppearance(value)' in main and all(x not in look for x in ['timer.Stop','Cancel(','queue.','new HttpClient','Settings.Load','archive.CancelPending'])
checks['four theme Windows checks']='foreach(var theme in Themes.Builtins)' in main and 'Pick(5)' in main and 'before==(watcher,pipeline,ledger' in main
checks['pending demo change']='checkDuringTranslation && !work.IsCompleted' in main and 'bool ok = switchedDuringTranslation' in main and 'snapshot==(watcher,pipeline,ledger' in main
checks['card texture fit']='FrameBase.Data = TextureLayer.Data = Frame.Data' in card and 'Stretch.UniformToFill' in read('CardTextures.cs') and 'TextureLayer' not in read('MainWindow.xaml')
checks['one shared texture']='card.SetTexture(cardTexture)' in main and 'loadedTexture != settings.Texture' in look and 'brush.Freeze()' in read('CardTextures.cs') and 'Read(' not in card
checks['isolated texture apply']='CardTextures.Import(root,pickedTexture)' in settings and 'CardTextures.Load(loadedTexture,demo?.Root ?? Settings.Folder)' in main
checks['asset bundled']='Assets/*.png' in read('LsTranslate.App.csproj') and (app/'Assets/grunge.png').is_file()
checks['demo checks fallback']='Card background ・ grunge / missing / off' in main and 'snapshot==(watcher,pipeline,ledger' in main
setup = read('SettingsWindow.xaml')
checks['settings groups and fixed actions'] = setup.count('<TabItem Header=')==4 and setup.index('x:Name="SaveButton"') < setup.index('<TabControl')
checks['self card uses label and border'] = 'settings.IsSelf(line)' in card and '自分 / SELF' in card and 'self ? 2.5 : 1' in card
settings_xml = ET.parse(app/'SettingsWindow.xaml').getroot()
named_style = lambda tree, target: [e for e in tree.iter() if e.tag.endswith('}Style') and e.get('TargetType')==target]
checks['settings label foreground'] = any(
    any(e.get('Property')=='Foreground' and e.get('Value')=='White' for e in style)
    for style in named_style(settings_xml,'TextBlock'))
checks['settings theme and focus tabs'] = all(named_style(settings_xml,t) for t in ('TabControl','TabItem')) and all(
    f'Property="{state}"' in setup for state in ('IsSelected','IsKeyboardFocusWithin','IsMouseOver'))
for k,v in checks.items():print('PASS' if v else 'FAIL',k)
assert all(checks.values())
