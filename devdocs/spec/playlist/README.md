# プレイリスト

表の取込み・保存、外部出力、譜面の取得と履歴・ランプ表示を扱います。

| 仕様 | 対象 |
| --- | --- |
| [プレイリストのインポート](import.md) | 外部表・内蔵表・URIの選択、入力検証と重複判定、一括受付と結果。 |
| [内蔵の難度推定表とリコメンド](local-recommendations.md) | 同梱モデルと選択スコアによる計算、三つの推薦方針、URI互換と更新通知。 |
| [プレイリストの保存と更新](storage-and-export.md) | 正本、外部同期の変更判定、手動編集、バックアップと復元。 |
| [プレイリストのLR2カスタムフォルダ出力](lr2-custom-folders.md) | `.lr2folder` とLR2のフォルダ行の生成。 |
| [beatoraja向けBMT出力](bmt-export.md) | BMTファイル、管理台帳、Table URL登録。 |
| [beatorajaのTable URL取込み](table-url-import.md) | 登録済み難易度表URLの取込み、BMTキャッシュからの復元。 |
| [未所持行の本体候補](base-candidates.md) | 題名・作者による本体フォルダの推定、`BASE` 列・右クリックメニューの表示、並べ替えと絞込み。 |
| [URL・外部APIからの取得と導入引渡し](downloads.md) | 本体・差分URLや譜面MD5からの取得、導入要求への引渡し。 |
| [プレイ履歴と更新履歴の表示](play-history.md) | LR2の導入後の履歴、BMZの単曲履歴、beatorajaの更新履歴とライブラリ・プレイリストの関連付け。 |
| [LR2プレイ履歴スキーマ](lr2-history-schema.md) | プレイヤー別スコアDBの表・索引・トリガー、導入・修復・削除。 |
| [プレイリストのランプ集計](lamp-viewer.md) | 表別の所持数、クリア状況、DJレベルの集計と別ウィンドウでの表示。 |

[仕様の入口](../README.md)・[共通用語集](../glossary.md)・[設計判断](../../decisions/README.md)へ進みます。
