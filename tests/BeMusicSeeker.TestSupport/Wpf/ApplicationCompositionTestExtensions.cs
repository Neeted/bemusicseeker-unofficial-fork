using BeMusicSeeker.Models.LR2;
using BeMusicSeeker.ViewModels;

namespace BeMusicSeeker.TestSupport.Wpf;

/// <summary>構成が公開する境界から、テストの準備と観測に使う値を取り出します。</summary>
internal static class ApplicationCompositionTestExtensions
{
    /// <summary>構成が保持する採用済みのLR2設定正本を返します。</summary>
    /// <remarks>新しく読み込む場合の相対登録の基準は、確定設定の実効LR2ルートです。採用済みの所有者はそのまま返します。</remarks>
    internal static Lr2ConfigOwner ResolveLr2Config(this ApplicationComposition composition, string path)
        => composition.Lr2ConfigSession.Resolve(path, Lr2EffectiveRoot.Resolve(composition.SettingsEditSession.Values));
}
