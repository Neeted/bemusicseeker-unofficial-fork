# ライブラリ

譜面の読取り、所持状態、ファイル変更、導入先の推定、重複・警告の仕様です。各仕様の「実装とテストの対応」からコードと確認方法を辿れます。

| 仕様 | 対象 |
| --- | --- |
| [BMS・BMSONの共通モデル](chart-model.md) | 共通の表示・操作と形式別の保存・解析 |
| [譜面ファイルの読取り](chart-file-reading.md) | 差分・導入・再走査・LR2同期・補完解析でのバイト列の共有と寿命 |
| [譜面解析の互換性](parser-compatibility.md) | `ChartInfoParser` の解釈と保存値の比較条件 |
| [bmsonの内蔵再生と音声書出し](bmson-playback.md) | 新旧入力の正規化、全曲pulse、固定刻み時刻、音切り、終端音と共通再生経路 |
| [RibbitのBMS時刻計算](ribbit-timing.md) | 内蔵再生・音声書出しの有限数、小節境界、制御順と診断 |
| [譜面情報の保存と最新性](chart-info.md) | `chart_info` の識別、読込み、補完解析、保存と公開 |
| [ライブラリの変更](mutations.md) | 確認・受付から物理処理、カタログ反映、通知までの順序 |
| [ファイルとDBの整合](file-db-consistency.md) | ファイルとSQLiteの変更時の保全、失敗報告と保証の範囲 |
| [導入先の推定](install-estimation.md) | 保留パッケージ・選択譜面の入力、候補の選定、順位と自動設定 |
| [ドロップ入力からの導入](drop-install.md) | 非同期導入の入力確保、所有権の移転と回収 |
| [重複譜面の確認と整理](duplicate-files.md) | 主ハッシュによる重複検索、グループ表示、削除とフォルダ統合 |
| [分裂配置の確認と整理](split-placement.md) | 主ハッシュは異なるが音源の配置名を多く共有するフォルダの探索、グループ表示と統合 |
| [重複音源の確認と整理](audio-duplicates.md) | 同一フォルダ内の同名WAV・OGGの探索、一覧表示、同等性の確認と片方の削除 |
| [WAV・OGG検査結果の詳細と仮想試聴](duplicate-audio-details.md) | 素材のA/B・波形と、整理後を仮定した曲の比較 |
| [譜面の警告](warnings.md) | 警告の種類、保持場所と一覧での要約・詳細・強調 |

[仕様の入口](../README.md)・[共通用語集](../glossary.md)・[設計判断](../../decisions/README.md)へ進みます。
