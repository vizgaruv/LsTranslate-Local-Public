LsTranslate-Local v0.2.4 ｜ Windows x64 依存型
本体・Replayの起動EXEは Microsoft.NETCore.App.Host.win-x64 10.0.16 のapphostを使用します。パックのMIT本文と通知を同梱しました。本体・Replayの管理DLLと共有するLsTranslate.Core.dllは自作部分のMIT対象です。背景と辞書は除外します。LICENSE-SCOPE.txt 参照。
Microsoft.NETCore.App、Microsoft.WindowsDesktop.App は利用者PCから解決。ProtectedDataはWindowsDesktop参照にあり、音声再生はOSのwinmm.dllを呼びます。.NETランタイム本体、Windows SDKのD3DCompiler、WPFネイティブDLLは同梱しません。MicrosoftのWindows用区分と配布物を照合した技術判断です。法的な許諾判断を代行しません。
https://github.com/dotnet/core/blob/main/license-information-windows.md
https://learn.microsoft.com/ja-jp/dotnet/core/install/windows
【利用者端末で別途取得する依存物】
Tencent Hy-MT3-1.8B-GGUF。コミット 02969629feae5b30a9c084179517a5de188f8862、Apache-2.0。ファイル Hy-MT3-1.8B-Q4_K_M.gguf、1,348,432,160バイト、SHA256 bae6e591103654ff43ef0de7d1492f6e6df1f955505f6bb2cc52e86fc399a942。固定コミットの公式 LFS メタデータとピンを照合し、同コミットの LICENSE.txt を収録。モデル本体は同梱していません。
https://huggingface.co/tencent/Hy-MT3-1.8B-GGUF/tree/02969629feae5b30a9c084179517a5de188f8862

llama.cpp b13721 CPU x64、MIT。固定タグから LICENSE を収録。CPU ZIP SHA256 70a96c31253011ed1950834ecb530e59a69054539a57d09ac87f83ca1ceea9a4。ランタイム本体・GPUファイルは同梱していません。
https://github.com/ggml-org/llama.cpp/releases/tag/b13721

llama.cpp用の Microsoft VC x64 v14 はWindowsにインストールされたものを使用します。固定CPU ZIPのPEインポート検査では MSVCP140.dll、VCRUNTIME140.dll、VCRUNTIME140_1.dll を確認。本人環境で前版が使用した 14.44.35211 を互換基準とし、同版以降の登録と System32 にある3 DLLのx64形式・版を確認します。最低動作版を実測したものではありません。
不足時だけMicrosoft公式セットアップをユーザー自身が保存し実行します。照合する固定版は 14.44.35211 x64、25,635,768バイト、SHA256 cc0ff0eb1dc3f5188ae6300faef32bf5beeba4bdd6e8e445a9184072096b713b。署名信頼と Microsoft Corporation の発行元も照合します。セットアップEXE、llama.cpp用のVC DLL、旧CAB抽出は同梱・実行しません。
https://download.visualstudio.microsoft.com/download/pr/ced55bd0-7b56-4221-832d-ba87f2f40e8c/CC0FF0EB1DC3F5188AE6300FAEF32BF5BEEBA4BDD6E8E445A9184072096B713B/VC_redist.x64.exe
https://learn.microsoft.com/ja-jp/cpp/windows/redistributing-visual-cpp-files
https://learn.microsoft.com/en-us/cpp/windows/choosing-a-deployment-method
https://learn.microsoft.com/cpp/windows/latest-supported-vc-redist

VOICEVOX エンジンと音声は同梱していません。利用者が任意で導入し、該当する音声キャラクターの利用規約にも従ってください。指定クレジット例は「VOICEVOX:キャラクター名」です。Azure Translatorは任意のBYOK機能です。
https://voicevox.hiroshiba.jp/term/
https://voicevox.hiroshiba.jp/qa/

