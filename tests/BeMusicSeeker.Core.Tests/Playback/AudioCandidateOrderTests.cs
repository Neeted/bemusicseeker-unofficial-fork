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

    /// <summary>
    /// 利用者が並べた順序では、書かれた名前もその位置で一度だけ試します。
    /// 書かれた名前を常に先頭へ置く誤りと、同じ拡張子の候補を後の位置で繰り返す誤りを検出します。
    /// </summary>
    [TestMethod]
    [DataRow("foo.wav", new[] { "foo.mp3", "foo.wav", "foo.ogg", "foo.flac" })]
    [DataRow("kick.v2", new[] { "kick.mp3", "kick.wav", "kick.v2", "kick.ogg", "kick.flac" })]
    public void CustomOrderPlacesWrittenNameAtItsPosition(string name, string[] expected)
        => CollectionAssert.AreEqual(expected, AudioCandidateOrder.Parse("Mp3,Wav,Written,Ogg,Flac").EnumerateNames(name).ToArray());

    /// <summary>有効な保存値は同じ順序として往復し、別々に解釈した値も等しくなります。並びの取り違えと参照比較を検出します。</summary>
    [TestMethod]
    public void ValidSettingRoundTripsAndComparesByValue()
    {
        const string setting = "Flac,Mp3,Written,Wav,Ogg";
        var order = AudioCandidateOrder.Parse(setting);
        Assert.AreEqual(setting, order.ToString());
        Assert.AreEqual(AudioCandidateOrder.Parse(setting), order);
        Assert.AreNotEqual(AudioCandidateOrder.Default, order);
    }

    /// <summary>種類の欠落・重複・未知の名前を含む保存値は、一部だけを使わず、全体を既定の順序として扱います。</summary>
    [TestMethod]
    [DataRow(null)]
    [DataRow("")]
    [DataRow("Mp3,Wav,Written,Ogg")]
    [DataRow("Mp3,Wav,Written,Ogg,Mp3")]
    [DataRow("Mp3,Wav,Written,Ogg,Flac,Mp3")]
    [DataRow("Mp3,Wav,Written,Ogg,Opus")]
    public void InvalidSettingUsesWholeDefaultOrder(string? setting)
        => Assert.AreEqual("Written,Ogg,Wav,Flac,Mp3", AudioCandidateOrder.Parse(setting).ToString());
}
