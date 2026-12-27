from pathlib import Path
def code(n):return next(Path('.').glob('*/'+n)).read_text()
m=code('MainWindow.xaml.cs')
s=code('SettingsWindow.xaml.cs')
checks=[
'--self-contained false' in Path('verify.sh').read_text() and '--self-contained true' not in Path('verify.sh').read_text(),
not list(Path('LsTranslate.Core').glob('terms*.json')),
'if(client==null) Dispose()' not in code('LocalRuntime.cs') and 'deadline.CancelAfter' not in code('LocalReceive.cs').split('public sealed class Loopback')[0],
'ChooseDestination' in code('StartupSetupWindow.xaml.cs'),
'Backup' in code('TermProtector.cs') and 'DictionaryChanged' in m,
'ConfigButton.IsEnabled=false' not in m and 'LogFolderDiscovery.IsUsable' in s,
'Feed.Children.Count > 500' in m.split('Feed.Children.Add(card);')[1].split('cards++;')[0],
'SaveCache' in s and 'SaveCache' in m,
'< Announcer >' in code('Chat.cs'),
'--flex' in Path('LocalReplay/Program.cs').read_text()]
for i,c in enumerate(checks,1):print('PASS' if c else 'FAIL','R%02d'%i)
assert all(checks)
