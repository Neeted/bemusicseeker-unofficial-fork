# BeMusicSeeker Unofficial Fork

[![Japanese](https://img.shields.io/badge/lang-Japanese-blue.svg)](README.ja.md)
[![English](https://img.shields.io/badge/lang-English-red.svg)](README.md)
![header](docs/img/header.jpg)

## 概要

本プロジェクトは、`Sayaka / 黒皇帝` 氏の [BeMusicSeeker-installer](https://github.com/SayakaIsBaka/BeMusicSeeker-installer) に同梱されている `BeMusicSeeker.exe` を `ILSpy` でデコンパイルし、改修・再構築を行った非公式版です。

オリジナルバイナリの作者である [`@rib_2_bit`](https://x.com/rib_2_bit) 氏から直接の許諾を得たうえでのフォークではありませんが、元バイナリが MIT License の下で公開されていることに基づき、派生版の作成および公開は問題ないと判断しています。

本リポジトリでは、デコンパイルを起点に改修したアプリのソースコード、テスト、開発履歴とリリースを公開しています。開発は `dev`、正式公開済みのコードと配信データは `main` で管理します。アプリを利用する場合は、[Releases](https://github.com/Neeted/bemusicseeker-unofficial-fork/releases) の配布パッケージを使用してください。

## 導入手順

詳しい初回設定、動作モード、画面ごとの使い方は [ユーザーマニュアル](docs/manual.ja.md) を参照してください。

1. **[Everything 1.5 (x64)](https://www.voidtools.com/everything-1.5/) の導入を推奨**
    - 未導入でも動作しますが、大規模ライブラリでは起動・リロード・インストール推定の速度差が大きくなります。
    - 導入後は、BMS 関連ファイルが存在するディレクトリのインデックス作成が完了し、Everything 上で検索できる状態にしてから BeMusicSeeker を起動してください。
2. **リリース版のダウンロード**
    - [Releases](https://github.com/Neeted/bemusicseeker-unofficial-fork/releases) ページから最新版をダウンロードしてください。
    - 展開前に、ダウンロードした ZIP を右クリックして `プロパティ` を開き、下部に `セキュリティ` の `許可する` チェックボックスが表示されている場合は、チェックを入れて `適用` してください。これにより、Windows がダウンロードファイルに付ける確認情報を解除してから展開できます。
      ![ZIP のプロパティでセキュリティを許可する](docs/img/allow_zoneid3.png)
    - ZIP のまま実行せず、`許可する` を適用した後に、書き込み可能な任意のディレクトリへ展開してください。インストール作業は不要なポータブルアプリとして動作します。
3. **初回起動と設定**
    - 初回起動時は言語選択と設定画面が表示されます。動作モード、BMS ディレクトリ、LR2 連携に必要な `song.db` / `config.xml` などを設定してください。
    - 初回設定の流れは [初期セットアップ](docs/manual.ja.md#初期セットアップ)、設定項目の意味は [設定画面](docs/manual.ja.md#設定画面) を参照してください。
    - 従来版 BeMusicSeeker がインストール済みの環境では、設定を自動的に引き継ぎます。引き継がれた設定は配置先の `.\config\user.config` に保存されるため、元の BeMusicSeeker 本体には影響しません。
    - LR2 連携モードで使う場合は、初回スキャン前に `song.db`、`config.xml`、score DB などのバックアップを取ることをおすすめします。
4. **使い方・ログ**
    - 基本操作は [ユーザーマニュアル](docs/manual.ja.md) を参照してください。
    - 譜面導入や保留パッケージの操作は [インストール / 保留パッケージ](docs/manual.ja.md#インストール--保留パッケージ) を参照してください。
    - キーワード検索の詳しい構文は [キーワード検索構文ガイド](docs/keyword-search-syntax-guide.ja.md) を参照してください。
    - ログは通常起動で `log/` フォルダ内の `application.log` と `install-performance.log` に出力されます。ログの見方は [ログレベル INFO ガイド](docs/log-level-info-guide.md) を参照してください。

## 変更概要

ここでは代表的な改善点だけを紹介します。詳しい使い方と注意点は [ユーザーマニュアル](docs/manual.ja.md) を参照してください。

**※ BMS 関連のデータベースや実ファイルを削除/移動する機能を含みます。導入・利用は自己責任でお願いします。**

### 目玉の改善

- **起動・リロード・譜面導入の高速化**
  - `Everything 1.5 (x64)` を利用した高速ファイル列挙と、初期化・差分確認・DB 更新処理の見直しを行っています。
  - 導入先推定、保留パッケージ処理、重複ファイルチェック、プレイリスト表示など、大規模ライブラリで重くなりやすい処理を中心に改善しています。
  - 一覧表示は独自テーブル表示へ整理し、列設定、ソート、ツールチップ、プレイリストサマリーなどを大規模環境でも扱いやすくしています。
- **bmson 対応**
  - bmson を BMS / PMS と同じく譜面ファイルとしてライブラリ、インストール、重複チェック、プレイリスト表示などで扱えるようにしています。
  - bmson 1.0.0 と旧 0.21 は、内蔵プレイヤーで譜面とBGAを見ながら再生でき、音声ファイルにも変換できます。詳細は [マニュアルの再生・録音](docs/manual.ja.md#再生録音) を参照してください。

### その他の主な改善

- **スタンドアローンモード**
  - LR2 の `song.db` を使わず、アプリ配下の `data/song.db` でライブラリを管理できます。
- **ポータブルアプリ化**
  - 設定は配置先の `config/user.config` に保存され、従来版 BeMusicSeeker の設定は初回起動時に自動コピーされます。
- **インストール / 保留パッケージ機能の強化**
  - 差分導入先推定、手動導入先指定、マージ先推定、スマート上書き、既所持パッケージ整理、ゼロノート譜面の無効拡張子化などを追加・改善しています。
- **プレイリスト機能の強化**
  - プレイリストサマリー、外部同期 STATUS、単体 / 範囲リロード、URL1/URL2 補完まわりを整理しています。
  - beatoraja の `table` フォルダへ全プレイリストの `.bmt` 難易度表キャッシュを出力できます。beatoraja 側の level 集約処理が重い環境で、BeMusicSeeker 側の集約済みデータを使わせるための互換処理です。
- **メンテナンス機能の強化**
  - LR2互換性警告、ゼロノート検索、解析エラー、リソース不足チェック、重複ファイルチェックなど、状態確認用の画面を拡充しています。
  - 導入済みBMSから譜面ビューアの未登録候補を検索し、[表示した譜面を一括登録](docs/manual.ja.md#譜面ビューア未登録)できます。
- **UI・ログ・多言語対応**
  - テーマ対応、設定ダイアログ整理、ステータスバー進捗表示、ログ出力、多言語リソース管理を改善しています。
- **プレイログ機能**
  - LR2 連携では、LR2 のスコア DB にプレイログ用の仕組みを導入することで、導入後のプレイ履歴を BeMusicSeeker 上で確認できます。日付別ツリー、更新内容、判定数、プレイ数、演奏時間、クリア内訳、プレイリスト別の FOLDER 表示などを確認できます。
  - beatoraja 連携では、beatoraja の `scorelog.db` を使ってスコア更新履歴を表示し、`score.db` の player 集計から日別のプレイ数、判定数、演奏時間を表示します。LR2 と同じ粒度の全プレイ履歴ではなく、beatoraja が記録している更新履歴として扱います。
  - LR2 の過去ログはプレイログ導入前には遡れません。設定や注意点は [マニュアルの LR2 プレイログ](docs/manual.ja.md#lr2プレイログ) と [プレイログ画面](docs/manual.ja.md#プレイログ) を参照してください。

## TODO

現状で思いついたアイデアのメモです。思いついた順で、優先度は混在しています。対応済みになったものは随時この一覧から外します。

1. LR2のライバル DB を song.db に取り込んで難易度表毎の WIN/LOSE フォルダを作る機能
2. コース内容の表示、および順番編集機能

<div class="repository-only" markdown="1">

## 開発への参加

不具合報告・改善提案・プルリクエストについては、[開発への参加方針](CONTRIBUTING.md)を参照してください。Windows 11での準備は[開発環境の構築手順](devdocs/setup.md)で案内しています。通常のプルリクエストは `dev` を対象にします。

</div>

## ライセンスの適用範囲

本プロジェクトのファーストパーティのソースコードには、元バイナリに準じて **MIT License** が適用されます。外部コンポーネントやテストに含まれる第三者の譜面データには、それぞれの権利者の条件が適用されます。

- **本プロジェクトのソースコード**: MIT License ([`LICENSE`](LICENSE) を参照)
- **サードパーティ製バイナリ・フォント・SDK等**: 本リリースパッケージに含まれるその他の外部コンポーネントは、それぞれの提供元が定めるライセンスおよび利用規約に従います。
- 条項が競合する場合、そのコンポーネントについては提供元のライセンス・注意情報が優先されます。

**サードパーティ・ノーティス：**

- [`ThirdPartyNotices.ja.txt`](ThirdPartyNotices.ja.txt): 同梱コンポーネントの著作権者、ライセンス、入手元
- [`third_party/licenses/`](third_party/licenses/): 同梱コンポーネントのライセンス本文とノーティスの要約

### FFmpeg

このソフトウェアは、GNU Lesser General Public License バージョン 2.1 以降で提供される FFmpeg のライブラリを使用しています。対応ソース、ライセンス、再ビルド手順は、入手したアプリと同じタグの GitHub リリースにある **Source code (zip)** の `third_party/ffmpeg/` で確認できます。[FFmpeg](https://ffmpeg.org/) · [GNU LGPL 2.1](https://www.gnu.org/licenses/old-licenses/lgpl-2.1.html) · [GitHub リリース一覧](https://github.com/Neeted/bemusicseeker-unofficial-fork/releases)

### BASSに関する重要事項

本プロジェクトのリリースパッケージには、MITライセンスの適用範囲外となる `BASS` 関連のオーディオコンポーネントが含まれています。
これらのネイティブバイナリ群はオープンソースではありません。BASS 本体と公式 add-on、BASSASIO は Un4seen Developments の製品で、上流の条項により非商用の利用は無料です。BASS_FX は JOBnik / Arthur Aminov によるサードパーティ製の add-on です。BeMusicSeeker は無償で配布する非商用のソフトウェアで、これらの条項に基づいて各コンポーネントを同梱しています。ManagedBass のバインディングは MIT ライセンスです。各コンポーネントの条項はサードパーティ・ノーティスを参照してください。
