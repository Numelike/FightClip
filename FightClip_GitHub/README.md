# FightClip

格闘ゲームの録画・動画整理・コンボ研究を支援する Windows デスクトップアプリです。

**開発者:** puputa  
**バージョン:** 0.2.3 β版  
**著作権:** © 2026 puputa. All Rights Reserved.

## 主な機能

- 指定範囲の画面録画（PC音声録音オプション）
- 動画のインポート・ライブラリ管理
- カテゴリーごとの書き出し・読み込み（動画とレシピなどの情報を1つのZIPにまとめる）
- ゲーム／キャラクターなどのカテゴリ管理
- お気に入り、検索、並び替え
- 動画の再生速度変更・繰り返し再生
- 表示中のソート順／絞り込み順に沿った前後の動画への移動
- コンボレシピ・メモの記録
- 再生画面内のサイドパネルから動画の切り出し

## 動作環境・配布方針

- Windows 10 / 11（64-bit）
- 開発には .NET 10 SDK が必要です。
- 利用者向けビルドは .NET 10 self-contained で発行し、.NET Runtime の別途導入を不要にします。
- 録画・切り出し・サムネイル生成には FFmpeg を使用します。

## 配布用ビルド（Windows x64）

1. `Prepare-FFmpeg.cmd` を実行して、固定した FFmpeg 9.1 LGPL Windows x64 ビルドを取得します。
2. `FFmpeg` フォルダに `ffmpeg.exe` とライセンス通知が用意されたことを確認します。
3. `Publish-Windows.cmd` を実行します。
4. `FightClip_0.2.3_beta_win-x64.zip` がプロジェクト直下に作成されます。
5. ZIPを別のWindows 10/11 x64 PCで展開し、録画・PC音声・サムネイル・切り出し・再生を確認してから公開してください。

PowerShellスクリプトは `.cmd` ラッパー経由で実行できるため、実行ポリシーを恒久変更する必要はありません。

### FFmpegの構成について

配布用FFmpegは `FFmpeg-Builds` の **LGPL static** ビルドに固定しています。GPL専用の `libx264` に依存しないよう、録画と切り出しの動画エンコードはFFmpeg標準の `mpeg4` エンコーダーを使用します。音声エンコードはFFmpeg標準の `aac` を使用します。

- FFmpegライセンス・法的注意: https://ffmpeg.org/legal.html
- FFmpeg 9.1 ソース: https://ffmpeg.org/releases/ffmpeg-9.1.tar.xz
- 使用ビルドとビルドスクリプト: https://github.com/FFmpeg-Builds/FFmpeg-Builds
- 固定したリリース: https://github.com/FFmpeg-Builds/FFmpeg-Builds/releases/tag/autobuild-2026-12-27-12-42

FFmpeg本体はFightClip独自のコードではありません。配布時は `FFmpeg/FFmpeg-NOTICE.txt` と同フォルダ内のライセンス文書を必ず保持してください。第三者ライブラリのライセンス条件は、公開前に配布対象の実ファイルと照合してください。

## ビルド方法（開発者向け）

```powershell
dotnet restore
dotnet build
```

## データと設定

アプリの設定は `%LOCALAPPDATA%\FightClip` 以下に保存されます。録画ファイル、サムネイル、ユーザー固有の設定やログはソース管理に含めないでください。

## ライセンスについて

このリポジトリはソースコード閲覧用です。現時点では第三者による再利用・改変・再配布を許諾するオープンソースライセンスを設定していません。別途明示的な許諾がない限り、FightClipの著作権は開発者に留保されます。第三者コンポーネントは各々のライセンスに従います。

## 注意

本ソースは開発中です。Windows環境での実ビルドと、別PCでの録画・再生・切り出し・削除テストを各リリース前に実施してください。
