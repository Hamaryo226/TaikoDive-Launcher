# TaikoDive Launcher

TaikoDive のユーザーデータと起動構成を管理する、Windows ネイティブの WinUI 3 ランチャーです。

## 主な機能

- `build/Info/User.ini` の最大9ユーザーを閲覧・編集
- 名前、称号、キャラクター種別、ネームプレート種別の管理
- 選択キャラクターの `Common_NormalLoop` アニメーション表示
- `Anime.aup2` 対応ネームプレートのアニメーションプレビュー
- ユーザーごとの保存済みスコア／ベストリプレイ件数の表示
- ホームで1Pの保存済みどんちゃん・ネームプレートと、最近遊んだ楽曲（`Info/ScoreData` の `Score.dat` 更新日時順）を表示
- `build/Setting.json` の画面、音量、サウンド、メモリ関連設定の編集
- 1P／2Pのキーボードキー、USBコントローラーのボタン／方向入力の割り当て
- `build/Songs` のジャンル自動読込、楽曲ZIPのドラッグ＆ドロップ追加、ジャンル内のゲーム表示順変更
- 任意のSongsフォルダーへの切替、TaikoNauts自動検索、TaikoDive標準Songsへの復元
- `build` を作業ディレクトリにした正しい TaikoDive 起動
- ゲーム起動後にランチャーを終了して常駐RAMを削減
- ウィンドウ位置・サイズ・最大化状態の保存と安全な復元
- 起動時のバックグラウンド更新確認と、mainブランチ最新版へのアプリ内アップデート
- AES-256暗号化パッケージからのTaikoDive本体／アセット更新（ユーザーデータ保護・失敗時ロールバック）

保存時は未知の設定項目や `User.ini` のコメントを残し、直前のファイルを `*.launcher.bak` にバックアップします。TaikoDive の実行中は競合を避けるため保存しません。

Songsの切替はTaikoDive側へディレクトリリンクを作成し、元のSongsを `build/Info/TaikoDiveLauncher/Songs.original` に保持します。切替先には選曲画面に必要な `box.def`、`CenterText.apt`、`Image` 内の不足ファイルだけを補完し、既存ファイルや楽曲は上書きしません。リンク作成後に「最近遊んだ曲」などのTaikoDive用ジャンルが追加された場合も、楽曲ページを開くと不足アセットを再補完します。TaikoNauts検索はデスクトップ、ドキュメント、ダウンロード、Program Filesを対象にし、複数見つかった場合は使用先を選択できます。

楽曲ページでジャンルを選ぶと、そのジャンル内のTJA譜面をドラッグまたは上下ボタンで並べ替えられます。順序はジャンル直下の `.taikodive-order` へ保存し、既存ファイルを更新する場合は `.taikodive-order.launcher.bak` を残します。譜面や楽曲フォルダーの名前は変更しません。

## 追加機能

コーデ保存／共有、更新プレビューの操作は[追加機能ガイド](docs/launcher-toolkit.md)を参照してください。

「プレイ記録」では、対応するTaikoDive本体が保存した演奏履歴を日別・週別・累計で表示します。マスにポインターを合わせると日付とプレイ曲数が表示され、選択すると、その日またはその週の演奏を確認できます。自己ベストの更新日時から過去のプレイ回数を推定することはありません。

## キーボードの割り当て

入力設定では選択中のプレイヤーの割り当てだけを表示します。図のキーを選ぶと、その場で「縁(左)／面(左)／面(右)／縁(右)／割り当てを解除」を選べます。

- 図はTabで入り、矢印で移動、Enter／Spaceで編集します。メニューはEscで閉じられます。
- ゲームパッド・太鼓型コントローラーも、図のボタンをクリックして同じメニューから割り当て・解除できます。接続機器を選ぶと、その機器のボタン番号・方向入力を表示します。未接続の保存済み機器も編集できます。
- コントローラーのボタン名は Windows の `RawGameController.GetButtonLabel` で取得します。名前を取得できないボタンは入力番号を模式図に表示します。
- 他のプレイヤーが使っているキーは上書きせず、プレイヤーを切り替えて編集します。
- メニューを閉じるだけでは変更しません。変更は「保存」で反映し、「保存済みに戻す」で破棄できます。

## 今後の作業

ホームバナー・ランチャー外観の拡張は [次回の開発内容](docs/next-steps.md) に記録しています。

## 技術構成

- C# / .NET 10
- WinUI 3 / Windows App SDK 2.4
- x64 / アンパッケージ・自己完結型の単一EXE発行
- 追加のUI・MVVM依存なし
- ダーク／ホワイトテーマとレスポンシブレイアウト
- Mica背景とダーク系のホーム、各ページ上部のページ移動ボタン、ホバーで浮くショートカット、ページ切替スライド（Windowsのアニメーション効果設定に追従）

## 開発

前提: Windows 10 1809 以降、.NET 10 SDK、Developer Mode。

```powershell
dotnet restore TaikoDiveLauncher.csproj
dotnet build TaikoDiveLauncher.csproj -c Debug -p:Platform=x64
$env:TAIKODIVE_LAUNCHER_DEV_DIRECTORY = "C:\path\to\TaikoDive\build"
dotnet run --project TaikoDiveLauncher.csproj -c Debug -p:Platform=x64
dotnet build TaikoDiveLauncher.csproj -c Release -p:Platform=x64
```

Releaseビルド後、`bin/x64/Release/net10.0-windows10.0.26100.0/win-x64` には配布用の `TaikoDive.Launcher.exe` だけが生成されます。このEXEを `TaikoDive.exe` と同じフォルダーへ配置してください。通常ビルドに必要な展開済みDLL群は `obj/release-bin` 側へ分離され、配布フォルダーには含まれません。ランチャーは自分自身の配置先だけをゲームフォルダーとして使用し、フォルダー選択は行いません。自己完結型なので実行環境へ .NET 10 Desktop Runtime や Windows App Runtimeを別途導入する必要はありません。開発時だけ `TAIKODIVE_LAUNCHER_DEV_DIRECTORY` でゲームフォルダーを指定できます。ランチャー固有設定は `%LOCALAPPDATA%/TaikoDiveLauncher/launcher.json` に保存されます。

2027年1月1日午前0時（日本時間）以降、ランチャー、TaikoDive本体、アセットの自動・手動の更新確認、ダウンロード、適用は停止します。バックアップからの復元は引き続き利用できます。

このリポジトリは旧ランチャーの移行経路を保つため、現在はpublicです。現行版の配布先はCloudflare R2（`https://dl.hamaryo.dev`）で、旧ランチャーの自己更新用にGitHub Releasesの`launcher-main`にもミラーします。旧版の移行を確認するまではprivate化しません。`main`へpushされるとGitHub Actionsが`launcher/`へ単一EXEとSHA-256付きマニフェストを更新します。ランチャーは認証情報を使わずこのURLを確認し、ダウンロードしたEXEのサイズとSHA-256が一致した場合だけ自己更新します。

ゲーム本体の更新は、privateのTaikoDiveリポジトリでビルドした`TaikoDive_Update_v{major}.{minor}.{patch}_win-x64_{commit7}.zip`をR2の`game/`へ配置します。ランチャーは外側のAES-256 ZIP、外部・内部マニフェスト、全ファイルのサイズとSHA-256、保護対象パスを検証してから適用します。構築方法と必要なGitHub Secretsは[ゲーム更新の配布手順](docs/game-update-distribution.md)を参照してください。

Asset更新は、privateの`TaikoDive-Assets`にある`src/`の中身を同じ方式で暗号化し、R2の`assets/`へ配置します。`src`相対パスをゲームの`build`相対パスとして適用し、`Texture`と`Sound`はリポジトリにないファイルを削除します。`Songs`と`Info`は比較・削除せず、`Info/User.ini`などのユーザーデータを保持します。詳細は[Asset更新の配布手順](docs/assets-update-distribution.md)を参照してください。R2の初期設定は[Cloudflare R2の設定手順](docs/cloudflare-r2-setup.md)にまとめています。
