# v0.2.4 ビルド・検証

Linux x64、Python 3、bash。空の作業ディレクトリに本ソースを展開し、ルートから下記を実行。SDK と2パックは別途公式から準備する。署名検証と取得にはネット接続が必要。テストはローカルフィードと模擬データだけを使う。既存のユーザープロファイル上で Probe を直接起動しない。

```bash
set -e
mkdir sdk feed
curl -fsSL https://builds.dotnet.microsoft.com/dotnet/Sdk/10.0.405/dotnet-sdk-10.0.405-linux-x64.tar.gz -o sdk.tgz
sha512sum -c records/sdk.sha512
tar xzf sdk.tgz -C sdk
export PATH="$PWD/sdk:$PATH" DOTNET_ROOT="$PWD/sdk" DOTNET_CLI_HOME="$PWD/home" DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_CLI_WORKLOAD_UPDATE_NOTIFY_DISABLE=1
while read hash f; do
  name=${f#feed/}
  curl -fsSL "https://api.nuget.org/v3-flatcontainer/${name%.10.0.16.nupkg}/10.0.16/$name" -o "$f"
done <records/packages.sha512
sha512sum -c records/packages.sha512
dotnet nuget verify --all feed/*.nupkg
(cd source && bash verify.sh)
cp -r package/. dist/
(cd dist && sha256sum -c manifest.sha256)
```
実行用の手順、復旧、制約は package/README.txt、導入ガイド、FAQ、配布チェックリストを参照。実行ZIPにはpackageの内容と発行した9ファイルが入る。設定変更の前にはアプリを終了し、必要なプロファイルを手元で保全する。

## Replay
固定入力は94行・翻訳対象88行のJSON配列。--flex を付けると重複なしの任意の正件数（入力上限512KiB）。例は [{"id":1,"needs":true,"source":"test"},{"id":2,"needs":false,"source":"こんにちは"}]。各入力は別の新規出力名を指定する。--private-translations を明示した結果はローカル限定。通常はIDと状態、時間のみ記録。ウォームアップと対象外を除いた成功分p95を返す。実機で両版を同じassets・同順の固定入力で実行し、訳文は本人の手元だけで用語、募集条件、否定、数、定型文を評価する。Replayは各版の同梱辞書を使い、利用者辞書を読み込まない。失敗率と遅延を併記する。


公開βは実行9ファイルが本人確認用v0.2.4と同一。文書と配布ZIPの構成のみ公開向けに整備。
