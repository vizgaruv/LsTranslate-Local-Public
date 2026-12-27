LsTranslate-Local v0.2.4 Windows x64 ｜ 公開β版

Windows x64 用です。最初に下記の .NET Desktop Runtime 10 x64 を確認してください。
既に使える場合はインストール不要です。不足時だけ https://dotnet.microsoft.com/ja-jp/download/dotnet/10.0 の「.NET デスクトップ ランタイム」Windows x64 を選び、Microsoft の発行元を確認してご自身で導入します。SDK は不要です。DLL と JSON は EXE と同じ場所に置いてください。
別フォルダーに展開し、Defenderで検査してから LsTranslate-Local.exe を起動してください。最初に「導入ガイド.txt」を開いてください。アプリの表示バージョンは v0.2.4 です。Demo.cmdは、実データやダウンロードを使わないオフラインデモです。

初回にVC x64 v14が足りない場合はMicrosoft公式セットアップを案内します。ダウンロード後にサイズ・SHA256・Microsoft署名を照合し、セットアップはご自身でWindowsの発行元を確認して実行します。インストール後は再検査を押します。準備済みassetsの公式モデルとCPU ZIPを再取得する必要はありません。

ゲーム側で logs アドオンを有効にし、生ログの .log が作成・更新されるフォルダーを選びます。VanaCore の /logs サポートZIPや FancyChat の表示ログは対象外です。準備済みのローカル設定、または保存済みAzure設定では通常起動します。

Replay.exeは性能検証を行う開発者向けで、通常は起動不要です。自分で作成したテストケースとassetsを指定します。
  .\LsTranslate-Local-Replay.exe "C:\...\assets" "C:\private\cases.json" "C:\private\v024-summary.json"
集計の出力先には新しいファイル名を指定します。--private-translations の結果には訳文が含まれます。

既存版へ戻す場合は、終了して以前のフォルダーのEXEから起動します。既存の個人専用版は独立しています。

自作ソースのみMITです。LICENSE-SCOPE.txtと NOTICES/README.txt を参照してください。公開β版は開発者PCで通常動作を確認した版です。別PC、クリーン環境、追加試験は未確認です。運営公認の製品ではなく、利用先の条件に従ってください。
