using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using Ribbit.Cryptography;
using Ribbit.Util.Extensions;

namespace Ribbit.BMS;

public class Resources
{
    public const char DirectorySeparatorChar = '/';

    private readonly Dictionary<string, uint> _files = new(StringComparer.OrdinalIgnoreCase);

    public static readonly ReadOnlyCollection<string> AudioFileExtensions = new string[3] { ".wav", ".ogg", ".mp3" }.ToList().AsReadOnly();

    public static readonly ReadOnlyCollection<string> ImageFileExtensions = new string[5] { ".bmp", ".png", ".gif", ".jpg", ".jpeg" }.ToList().AsReadOnly();

    public static readonly ReadOnlyCollection<string> VideoFileExtensions = new string[4] { ".mpg", ".wmv", ".mp4", ".mpeg" }.ToList().AsReadOnly();

    public ImmutableHashSet<string> FilePaths => _files.Keys.ToImmutableHashSet();

    public ImmutableHashSet<uint> FilePathsHashSet => _files.Values.ToImmutableHashSet();

    /// <summary>参照の区切り表記を揃えます。名前の空白は変えません。親参照は基点と結合する読込み側で解決するため保持します。</summary>
    private static string NormalizeFilePath(string filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath))
        {
            return null;
        }
        if (filePath[^1] is '\\' or '/')
        {
            return null;
        }
        filePath = filePath.FastReplace('\\', '/').Replace("//", "/").ReplaceFromStart("./", string.Empty);
        return filePath;
    }

    private static string GeneralizeExtension(string filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath) || filePath.Length < 4)
        {
            return filePath;
        }
        string extension = Path.GetExtension(filePath);
        string text = filePath.Substring(0, filePath.Length - extension.Length);
        var array = new ReadOnlyCollection<string>[3] { AudioFileExtensions, ImageFileExtensions, VideoFileExtensions };
        foreach (ReadOnlyCollection<string> readOnlyCollection in array)
        {
            if (readOnlyCollection.Contains(extension, StringComparer.OrdinalIgnoreCase))
            {
                string text2 = readOnlyCollection[0];
                return text + text2;
            }
        }
        return filePath;
    }

    /// <summary>資源参照の表記と拡張子を共通化して登録し、基点未解決の親参照を保った参照名を返します。</summary>
    public string AddFilePath(string filePath) => Add(GeneralizeExtension(NormalizeFilePath(filePath.ToLowerInvariant())));

    /// <summary>音源参照の表記だけを揃えて登録します。譜面に書かれた名前を最初に試せるよう、拡張子は共通化しません。</summary>
    public string AddAudioFilePath(string filePath) => Add(NormalizeFilePath(filePath.ToLowerInvariant()));

    private string Add(string filePath)
    {
        if (!string.IsNullOrWhiteSpace(filePath))
        {
            _files[filePath] = xxHash32.CalculateHash(filePath);
            return filePath;
        }
        return null;
    }
}
