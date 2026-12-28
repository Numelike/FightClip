# FightClip

格闘ゲームの録画・動画整理・コンボ研究を支援する Windows デスクトップアプリです。

**開発者:** puputa  
**バージョン:** 0.1.0 β版  
**著作権:** © 2026 puputa. All Rights Reserved.

## 主な機能

- 指定範囲の画面録画
- 動画のインポート・ライブラリ管理
- ゲーム／キャラクターなどのカテゴリ管理
- お気に入り、検索、並び替え
- 動画の再生速度変更
- コンボレシピ・メモの記録
- 動画の切り出し

## 動作環境

- Windows 10 / 11（64-bit）
- 開発・ビルドには .NET 10 SDK が必要です。
- 録画、動画切り出し、サムネイル生成などには FFmpeg を使用します。

### FFmpegについて

- GitHubのソースリポジトリには FFmpeg 本体を含めていません。
- 一般ユーザー向けの配布ZIPには、Windows x64版 FFmpeg を同梱しています。
- アプリはアプリフォルダ内の `FFmpeg\ffmpeg.exe` を優先して使用します。
- FFmpegのライセンスおよびNOTICEファイルは、配布物に含まれるものを保持してください。

FFmpegの再配布にあたっては、使用するビルドのライセンスと再配布条件を確認しています。

## ビルド方法

リポジトリの `FightClip.csproj` があるディレクトリで実行します。

```powershell
dotnet restore
dotnet build
```

Windows x64向けの自己完結型発行：

```powershell
dotnet publish -c Release -p:PublishProfile=Properties/PublishProfiles/Win-x64.pubxml
```

発行プロファイルは .NET ランタイムを含む自己完結型を指定しています。

ソースから発行した場合、FFmpeg本体は別途用意する必要があります。一般ユーザー向けの配布ZIPを作成する際は、所定の手順でFFmpegを配置して同梱してください。

## データと設定

アプリの設定は `%LOCALAPPDATA%\FightClip` 以下に保存されます。

録画ファイル、サムネイル、ユーザー固有の設定やログはソース管理に