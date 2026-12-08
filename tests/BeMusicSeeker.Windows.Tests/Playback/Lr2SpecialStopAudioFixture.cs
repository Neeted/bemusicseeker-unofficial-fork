using System.IO;
using System.Text;
using BeMusicSeeker.TestSupport.Components;

namespace BeMusicSeeker.Tests;

internal static class Lr2SpecialStopAudioFixture
{
    /// <summary>特殊STOPと四つの独立した音源を、実再生と標準Writerの両方へ渡します。</summary>
    internal static void Write(string chart)
    {
        string directory = Path.GetDirectoryName(chart) ?? throw new ArgumentException("譜面には親ディレクトリが必要です。", nameof(chart));
        // BPM25の1/8小節は1.2秒。48分割の一枠は25msで、a.wavと同じ950msの位置にSTOPを置きます。
        File.WriteAllText(chart,
            "#TITLE Special stop\n#ARTIST test\n#BPM 25\n#STOP01 -1\n#00002:0.125\n"
            + "#WAV01 a.wav\n#WAV02 b.wav\n#WAV03 c.wav\n#WAV04 d.wav\n"
            + "#00009:" + new string('0', 76) + "01" + new string('0', 18) + "\n"
            + "#00001:" + new string('0', 76) + "01020304" + new string('0', 12) + "\n",
            Encoding.ASCII);
        WriteShortWave("a.wav", 0.0625f);
        WriteShortWave("b.wav", 0.125f);
        WriteShortWave("c.wav", 0.1875f);

        float[] longWave = new float[9600 * 2];
        Array.Fill(longWave, 0.25f);
        longWave[1200 * 2] = longWave[1200 * 2 + 1] = 0.375f;
        longWave[3600 * 2] = longWave[3600 * 2 + 1] = -0.375f;
        File.WriteAllBytes(Path.Combine(directory, "d.wav"), ScheduledAudioFixture.BuildFloatWave(48000, longWave));
        void WriteShortWave(string name, float sample)
        {
            float[] pcm = new float[240 * 2];
            Array.Fill(pcm, sample);
            File.WriteAllBytes(Path.Combine(directory, name), ScheduledAudioFixture.BuildFloatWave(48000, pcm));
        }
    }
}
