# 設計判断

現行設計を支える理由と、採用しない代替案を置きます。実行契約・実装とテストの対応は[仕様](../spec/README.md)を正本とし、作業の経緯や完了報告は残しません。

| 判断 | 適用範囲 |
| --- | --- |
| [自動収集で外部の配布先をたどる条件](playlist-distribution-services.md) | 公開配布物で確かめた共有 URL の変換、フォルダの列挙、作品情報と一般ページの探索範囲。 |
| [ライブラリ変更の操作単位化](library-mutation-session.md) | 成功依存、DB反映の粒度、限定補償。 |
| [導入先推定のメタデータ照合](install-estimation-metadata-matching.md) | 正規化、Strong/Relatedと実在ペア、持込み使用音源90%での条件切り替え、関連性優先・同梱補完・各譜面音源閾値、逆引き集計を採用する理由と事前実験の限界。 |
| [保留パッケージの分け方](pending-package-grouping.md) | 同梱資源・子作品・正規化した `(タイトル, アーティスト)` による単位の決定、共通率・類似度・推定後の再統合を採らない理由と割り切り。 |
| [WAVとOGGの同等性判定](wav-ogg-equivalence.md) | 128kbps相当のVorbis変換で保存される情報だけを根拠にする理由、低域の波形・合算の相関・帯域別の音量・区間の条件、似た音を同等にする割り切り、長さとレートの扱い、採らなかった案と限界。 |
| [LR2楽曲DBの一括再生成](lr2-song-db-one-shot-reconciliation.md) | 完全な入力、保存済み途中位置を再開に使わない理由。 |
| [Everythingの問い合わせと索引の範囲](everything-query-boundary.md) | 外部検索の候補生成を暗黙の前提にしない理由と、索引の範囲を完全な走査とみなして索引外を保証しない割り切り。 |
| [Everythingの直接IPCとリソースキーの大文字変換](everything-direct-ipc.md) | C#で検索結果を逐次処理する理由、索引と譜面参照の大文字変換を揃える理由、移行時に許容する差。 |
| [ManagedBassの採用](managedbass-adoption.md) | ラッパーとネイティブDLLの責務、配布条件。 |
| [音声処理の設計判断](audio-library-boundaries.md) | ライブラリとの責務分担、音源ロードの並列化、音質・発音時刻・終了判定の採用理由と制約。 |
| [詳細解析の座標索引と出力](chart-info-position-index.md) | 要求順の遅延時刻生成、現存ノートと完成LN被覆の分離、Java数値互換、UTF-8一括hash。 |
| [bmson再生の時刻と音声区間を分ける判断](bmson-playback-boundaries.md) | 整数pulseと全曲時刻の分離、実譜面の分母肥大化、固定刻みの誤差と音声区間の独立性。 |
| [厳密な有理数によるBMS時刻計算の採用](ribbit-exact-timing-adoption.md) | 実譜面の受理互換性・性能・最大7.2µsの時刻差を根拠とする本番採用、分数復元より入力の厳密値を選ぶ理由、局所退行の受容。 |
| [更新プログラムへのNative AOT採用](updater-distribution-size.md) | 配布サイズと実行時の依存。 |
| [旧更新プログラムの受入範囲](legacy-updater-acceptance.md) | 旧GUIの検査を廃止し、配布構成の移行をC#で確認する理由と退役条件。 |
| [一覧をDirect2Dで描く理由](table-direct2d-rendering.md) | 一覧の表示面の描画方式とGPU合成、WPFの保持描画・専用ウィンドウ・簡易な字形配置を採らない理由、デバイスを共有する理由。 |
| [右クリックメニューを開くたびに新しく作る理由](context-menu-fresh-instance.md) | PerMonitorV2でメニューがモニターの左上に出るWPFの不具合を避ける理由、測定結果、待機・再配置・宣言の撤回を採らない理由、見直す条件。 |

[開発資料の入口](../README.md)へ戻ります。
