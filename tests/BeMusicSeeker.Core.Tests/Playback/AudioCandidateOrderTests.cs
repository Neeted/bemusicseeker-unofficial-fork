using Ribbit.BMS;

namespace BeMusicSeeker.Tests;

[TestClass]
public sealed class AudioCandidateOrderTests
{
    /// <summary>
    /// 既定の順序では、拡張子が既知・未知・省略のどれでも、書かれた名前→ogg→wav→flac→mp3の順に一度ずつ試します。
    /// 拡張子はファイル名の最後のピリオド以降だけを置き換えます。既知の拡張子だけの特別扱い、重複、フォルダ名のピリオドでの切断を検出します。
    /// </summary>
    [TestMethod]
    [DataRow("foo.ogg", new[] { "foo.ogg", "foo.wav", "foo.flac", "foo.mp3" })]
    [DataRow("foo.WAV", new[] { "foo.WAV", "foo.ogg", "foo.flac", "foo.mp3" })]
    [DataRow("kick.v2", new[] { "kick.v2", "kick.ogg", "kick.wav", "kick.flac", "kick.mp3" })]
    [DataRow("../se.v2/kick", new[] { "../se.v2/kick", "../se.v2/kick.ogg", "../se.v2/kick.wav", "../se.v2/kick.flac", "../se.v2/kick.mp3" })]
    public void DefaultOrderEnumeratesWrittenNameThenEachExtensionOnce(string name, string[] expected)
        => CollectionAssert.AreEqual(expected, AudioCandidateOrder.Default.EnumerateNames(name).ToArray());
}
