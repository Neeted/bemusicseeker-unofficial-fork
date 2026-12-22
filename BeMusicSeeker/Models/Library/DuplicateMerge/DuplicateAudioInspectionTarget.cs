#nullable enable
using System.Collections.Generic;

namespace BeMusicSeeker.Models;

/// <summary>詳細窓を開いた時点の一グループ。診断の所属と、仮想整理に使うKEEP・移動元・衝突名を分けて保持します。</summary>
/// <param name="Title">検索時のグループ名。</param>
/// <param name="Folder">統合先のKEEP、または重複音源の対象フォルダ。</param>
/// <param name="SourceFolders">実整理と同じ順の移動元。単一フォルダの整理では空。</param>
/// <param name="Charts">選択できる元譜面。整理後も譜面ファイルが残ることは保証しません。</param>
/// <param name="CollisionNames">検査で確定した全衝突名。素材の同等性によって絞り込みません。</param>
/// <param name="Diagnostics">検査時のペア診断。未検査・診断なしは空。</param>
/// <param name="CanPreview">検査結果上、両形式の仮想整理を比較できる候補か。</param>
internal sealed record DuplicateAudioInspectionTarget(
    string Title, string Folder, IReadOnlyList<string> SourceFolders, IReadOnlyList<ChartFile> Charts,
    IReadOnlyList<string> CollisionNames, IReadOnlyList<DuplicateMergeAudioPairDiagnostic> Diagnostics, bool CanPreview);
