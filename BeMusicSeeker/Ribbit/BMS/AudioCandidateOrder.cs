#nullable enable
using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.IO;
using System.Linq;

namespace Ribbit.BMS;

/// <summary>音源を探すときに試す名前の種類です。</summary>
internal enum AudioCandidateKind
{
    /// <summary>譜面に書かれた名前です。拡張子を省略した名前では、拡張子のない実体を指します。</summary>
    Written,
    /// <summary>拡張子を .ogg にした名前です。</summary>
    Ogg,
    /// <summary>拡張子を .wav にした名前です。</summary>
    Wav,
    /// <summary>拡張子を .flac にした名前です。</summary>
    Flac,
    /// <summary>拡張子を .mp3 にした名前です。</summary>
    Mp3
}

/// <summary>譜面の音源参照から実ファイルを探す順序です。すべての種類を一度ずつ含み、値で比較します。</summary>
internal sealed class AudioCandidateOrder : IEquatable<AudioCandidateOrder>
{
    /// <summary>既定の順序の保存値です。保存値は、種類の名前を試す順にカンマで区切ります。</summary>
    internal const string DefaultSetting = "Written,Ogg,Wav,Flac,Mp3";

    private AudioCandidateOrder(ImmutableArray<AudioCandidateKind> kinds) => Kinds = kinds;

    /// <summary>書かれた名前を優先し、続いて採用の多い形式から試す既定の順序です。</summary>
    internal static AudioCandidateOrder Default { get; } = new([AudioCandidateKind.Written, AudioCandidateKind.Ogg,
        AudioCandidateKind.Wav, AudioCandidateKind.Flac, AudioCandidateKind.Mp3]);

    /// <summary>試す順に並べた候補の種類です。</summary>
    internal ImmutableArray<AudioCandidateKind> Kinds { get; }

    /// <summary>保存値を順序へ変換します。すべての種類を一度ずつ含まない値は、全体を既定の順序として扱います。</summary>
    internal static AudioCandidateOrder Parse(string? setting)
    {
        string[] names = Enum.GetNames<AudioCandidateKind>();
        string[] tokens = (setting ?? string.Empty).Split(',');
        if (tokens.Length != names.Length || names.Except(tokens, StringComparer.Ordinal).Any()) { return Default; }
        return new([.. tokens.Select(static token => Enum.Parse<AudioCandidateKind>(token))]);
    }

    /// <summary>保存値を返します。</summary>
    public override string ToString() => string.Join(',', Kinds);

    /// <inheritdoc />
    public bool Equals(AudioCandidateOrder? other) => other != null && Kinds.SequenceEqual(other.Kinds);

    /// <inheritdoc />
    public override bool Equals(object? obj) => Equals(obj as AudioCandidateOrder);

    /// <inheritdoc />
    public override int GetHashCode() => StringComparer.Ordinal.GetHashCode(ToString());

    /// <summary>
    /// 一つの参照名から試す名前を順に返します。拡張子は、既知・未知を区別せずに最後のピリオド以降を置き換え、省略名には付け足します。
    /// 大小文字だけが違う名前は、先に現れた一つだけを返します。
    /// </summary>
    internal IEnumerable<string> EnumerateNames(string name)
    {
        string stem = name[..^Path.GetExtension(name).Length];
        var returned = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (AudioCandidateKind kind in Kinds)
        {
            string candidate = kind switch
            {
                AudioCandidateKind.Written => name,
                AudioCandidateKind.Ogg => stem + ".ogg",
                AudioCandidateKind.Wav => stem + ".wav",
                AudioCandidateKind.Flac => stem + ".flac",
                AudioCandidateKind.Mp3 => stem + ".mp3",
                _ => throw new InvalidOperationException("Unknown audio candidate kind: " + kind)
            };
            if (returned.Add(candidate)) { yield return candidate; }
        }
    }
}
