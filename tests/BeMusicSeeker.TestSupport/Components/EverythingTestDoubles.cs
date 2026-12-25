using System.Buffers.Binary;
using System.Text;
using BeMusicSeeker.Models.Utils;

namespace BeMusicSeeker.TestSupport.Components;

/// <summary>実際のEverythingへ接続しない、テスト用のクライアントを提供します。</summary>
internal static class TestEverythingClients
{
    /// <summary>
    /// 接続を即座に拒否するクライアントです。Everythingの有無に関係なく管理側の走査へ進めます。
    /// 不在ではなく拒否を返すため、起動直後の不在に対する待機は入りません。
    /// </summary>
    internal static EverythingClient Unavailable { get; } = new(new RejectingTransport(), TimeProvider.System);

    private sealed class RejectingTransport : IEverythingPipeTransport
    {
        public EverythingPipeOpenStatus TryOpen(string pipeName, out Stream stream)
            => throw new EverythingQueryException("everything_rejected_by_test");

        public void WaitForAvailability(string pipeName, TimeSpan timeout, CancellationToken cancellationToken)
            => throw new NotSupportedException();

        public void Delay(TimeSpan delay, CancellationToken cancellationToken) => throw new NotSupportedException();
    }
}

/// <summary>要求名と待機を記録し、名前ごとの応答を返す接続です。実時間では待ちません。</summary>
internal sealed class ScriptedEverythingTransport(Func<string, Stream?> open) : TimeProvider, IEverythingPipeTransport
{
    private readonly Lock sync = new();

    private readonly List<string> openedNames = [];

    private TimeSpan elapsed;

    /// <summary>使用中として扱う名前の判定。既定では使用中はありません。</summary>
    internal Func<string, bool> IsBusy { get; init; } = _ => false;

    /// <summary>使用中の待機一回で進める時間。要求された期限を超えては進めません。</summary>
    internal TimeSpan BusyStep { get; init; } = TimeSpan.FromSeconds(7);

    internal List<TimeSpan> Delays { get; } = [];

    internal IReadOnlyList<string> OpenedNames
    {
        get
        {
            lock (sync)
            {
                return [.. openedNames];
            }
        }
    }

    internal TimeSpan Elapsed => elapsed;

    public override long TimestampFrequency => TimeSpan.TicksPerSecond;

    public override long GetTimestamp() => elapsed.Ticks;

    public EverythingPipeOpenStatus TryOpen(string pipeName, out Stream stream)
    {
        lock (sync)
        {
            openedNames.Add(pipeName);
        }
        stream = null!;
        if (IsBusy(pipeName))
        {
            return EverythingPipeOpenStatus.Busy;
        }
        if (open(pipeName) is not Stream opened)
        {
            return EverythingPipeOpenStatus.NotFound;
        }
        stream = opened;
        return EverythingPipeOpenStatus.Opened;
    }

    public void WaitForAvailability(string pipeName, TimeSpan timeout, CancellationToken cancellationToken)
        => elapsed += timeout < BusyStep ? timeout : BusyStep;

    public void Delay(TimeSpan delay, CancellationToken cancellationToken) => Delays.Add(delay);

    internal EverythingClient CreateClient() => new(this, this);

    /// <summary>
    /// 最初は従来名だけがあり、従来名へ一度つながると優先順位の高い名前も現れる接続を作ります。
    /// 一つの操作の途中で接続先を選び直すと、<see cref="OpenedNames"/> の二件目以降に従来名以外が残ります。
    /// </summary>
    internal static ScriptedEverythingTransport CreateWithLateSessionPipe(Func<string, byte[]> respond)
    {
        bool legacyOpened = false;
        return new ScriptedEverythingTransport(name =>
        {
            if (name == LegacyPipeName)
            {
                legacyOpened = true;
            }
            return legacyOpened ? new ScriptedEverythingStream(respond) : null;
        });
    }

    internal const string LegacyPipeName = "Everything IPC";
}

/// <summary>
/// 要求を記録し、要求の検索式に応じた応答を返す接続です。応答は指定した大きさ以下に分けて届きます。
/// </summary>
/// <param name="respond">検索式から応答の全バイト列を作る処理。</param>
/// <param name="maximumReadLength">一回の受信で返す最大のバイト数。</param>
internal sealed class ScriptedEverythingStream(Func<string, byte[]> respond, int maximumReadLength = int.MaxValue) : Stream
{
    private byte[] response = [];

    private int position;

    private Task gate = Task.CompletedTask;

    /// <summary>応答を返す前に待つTaskを、検索式から選ぶ処理。待機は受信の取消でも終わります。既定では待ちません。</summary>
    internal Func<string, Task> ResponseGate { get; init; } = _ => Task.CompletedTask;

    /// <summary>応答の最後の部分を渡すときの通知。空の応答では呼びません。</summary>
    internal Action? ResponseRead { get; init; }

    /// <summary>応答の後も相手が接続を保つか。保つ場合、応答の先の受信は終わらないため、その受信を始めた時点で失敗させます。既定では切断します。</summary>
    internal bool StaysConnected { get; init; }

    /// <summary>受け取った要求。先頭のヘッダーを含みます。</summary>
    internal byte[] Request { get; private set; } = [];

    /// <summary>要求の送信で受け取った取消トークン。応答を作る処理の時点で参照できます。</summary>
    internal CancellationToken RequestCancellationToken { get; private set; }

    internal int DisposeCount { get; private set; }

    public override bool CanRead => true;

    public override bool CanSeek => false;

    public override bool CanWrite => true;

    public override long Length => throw new NotSupportedException();

    public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        if (StaysConnected && position == response.Length)
        {
            throw new InvalidOperationException("応答の後も、終わらない受信を始めました。");
        }
        int length = Math.Min(Math.Min(buffer.Length, maximumReadLength), response.Length - position);
        response.AsMemory(position, length).CopyTo(buffer);
        position += length;
        if (length > 0 && position == response.Length)
        {
            ResponseRead?.Invoke();
        }
        return length;
    }

    public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
    {
        Request = buffer.ToArray();
        RequestCancellationToken = cancellationToken;
        string searchText = ReadSearchText(Request);
        response = respond(searchText);
        gate = ResponseGate(searchText);
        return ValueTask.CompletedTask;
    }

    /// <summary>要求から検索式を取り出します。製品の符号化処理は使いません。</summary>
    internal static string ReadSearchText(ReadOnlySpan<byte> request)
    {
        int offset = 12;
        int length = request[offset++];
        if (length == 0xFF)
        {
            length += BinaryPrimitives.ReadUInt16LittleEndian(request[offset..]);
            offset += 2;
        }
        return Encoding.UTF8.GetString(request.Slice(offset, length));
    }

    public override void Flush()
    {
    }

    public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

    public override void SetLength(long value) => throw new NotSupportedException();

    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    protected override void Dispose(bool disposing)
    {
        DisposeCount++;
        base.Dispose(disposing);
    }
}

/// <summary>
/// 並列に届く検索の一つを、他の検索の応答がすべて末尾まで読まれた後に、エラー応答で失敗させる接続です。
/// 先に成功した結果がある状態での失敗を、検索の実行順によらずに作ります。
/// 利用側は <see cref="OthersWereRead"/> と、結果に残る理由が <see cref="FailureReason"/> であることを表明します。
/// 他の検索が先に失敗した場合は、その失敗に伴う取消で待機が終わり、<see cref="OthersWereRead"/> は成立しません。
/// </summary>
/// <param name="otherQueryCount">失敗させる検索を除いた、同時に行う検索の数。</param>
/// <param name="fails">失敗させる検索かを、検索式から判定する処理。</param>
/// <param name="respond">他の検索の検索式から、空ではない応答の全バイト列を作る処理。</param>
internal sealed class LateFailureEverythingScript(int otherQueryCount, Func<string, bool> fails, Func<string, byte[]> respond)
{
    private readonly TaskCompletionSource othersRead = new(TaskCreationOptions.RunContinuationsAsynchronously);

    private int remaining = otherQueryCount;

    /// <summary>指定した検索のエラー応答から生じる失敗の理由。</summary>
    internal const string FailureReason = "everything_response_code:500";

    /// <summary>他の検索の応答がすべて末尾まで読まれ、指定した検索を失敗させられる状態になったか。</summary>
    internal bool OthersWereRead => othersRead.Task.IsCompleted;

    internal EverythingClient CreateClient()
        => new ScriptedEverythingTransport(_ => new ScriptedEverythingStream(query => fails(query) ? EverythingResponseBuilder.Frame(500u, []) : respond(query))
        {
            ResponseGate = query => fails(query) ? othersRead.Task : Task.CompletedTask,
            ResponseRead = () =>
            {
                if (Interlocked.Decrement(ref remaining) == 0)
                {
                    othersRead.TrySetResult();
                }
            }
        }).CreateClient();
}

/// <summary>
/// 公開されている形式から検索応答を組み立てます。製品の符号化・復号は使いません。
/// 既定値は、要求どおりの正しい応答です。各項目を変えて不正な応答も作れます。
/// </summary>
internal sealed class EverythingResponseBuilder
{
    internal sealed record Property(uint Id, uint Flags, byte Type);

    /// <param name="Path">UTF-8のパス。</param>
    /// <param name="FileTime">更新日時。応答の属性に日時がなければ使いません。</param>
    /// <param name="ItemFlags">項目の種類。省略時は応答の種類に合わせます。</param>
    internal sealed record Item(byte[] Path, ulong FileTime = 0uL, byte? ItemFlags = null);

    internal const ulong DefaultFileTime = 132000000000000000uL;

    internal bool Folders { get; init; }

    internal bool Use64BitSizes { get; init; } = true;

    internal bool IncludeTotalSize { get; init; }

    internal ulong Offset { get; init; }

    internal ulong? FolderCount { get; init; }

    internal ulong? FileCount { get; init; }

    internal ulong? ViewportCount { get; init; }

    internal int SortCount { get; init; }

    internal IReadOnlyList<Property> Properties { get; init; } = [new(240u, 0u, 8)];

    internal IReadOnlyList<Item> Items { get; init; } = [];

    /// <summary>項目の後ろに付ける余剰。</summary>
    internal byte[] Trailing { get; init; } = [];

    internal static IReadOnlyList<Property> PathAndTime { get; } = [new(240u, 0u, 8), new(5u, 0u, 5)];

    internal static byte[] ForFiles(bool withTimes, params string[] paths)
        => new EverythingResponseBuilder
        {
            Properties = withTimes ? PathAndTime : [new(240u, 0u, 8)],
            Items = [.. paths.Select(path => new Item(Encoding.UTF8.GetBytes(path), DefaultFileTime))]
        }.ToResponse();

    internal static byte[] ForFolders(bool withTimes, params string[] paths)
        => new EverythingResponseBuilder
        {
            Folders = true,
            Properties = withTimes ? PathAndTime : [new(240u, 0u, 8)],
            Items = [.. paths.Select(path => new Item(Encoding.UTF8.GetBytes(path), DefaultFileTime))]
        }.ToResponse();

    /// <summary>本文を一つの最終区切りに入れた応答を返します。</summary>
    internal byte[] ToResponse() => Frame(200u, ToBody());

    internal byte[] ToBody()
    {
        var body = new MemoryStream();
        var writer = new BinaryWriter(body);
        void WriteSize(ulong value)
        {
            if (Use64BitSizes)
            {
                writer.Write(value);
            }
            else
            {
                writer.Write((uint)value);
            }
        }

        ulong count = (ulong)Items.Count;
        writer.Write((Use64BitSizes ? 0x4000u : 0u) | (IncludeTotalSize ? 0x800u : 0u));
        WriteSize(FolderCount ?? (Folders ? count : 0uL));
        WriteSize(FileCount ?? (Folders ? 0uL : count));
        if (IncludeTotalSize)
        {
            writer.Write(123456789uL);
        }
        WriteSize(Offset);
        WriteSize(ViewportCount ?? count);
        writer.Write(EncodeLength((ulong)SortCount));
        for (int i = 0; i < SortCount; i++)
        {
            writer.Write(1u);
            writer.Write(0u);
        }
        writer.Write(EncodeLength((ulong)Properties.Count));
        foreach (Property property in Properties)
        {
            writer.Write(property.Id);
            writer.Write(property.Flags);
            writer.Write(property.Type);
        }
        foreach (Item item in Items)
        {
            writer.Write(item.ItemFlags ?? (Folders ? (byte)1 : (byte)0));
            foreach (Property property in Properties)
            {
                if (property.Id == 240u)
                {
                    writer.Write(EncodeLength((ulong)item.Path.Length));
                    writer.Write(item.Path);
                }
                else
                {
                    writer.Write(item.FileTime);
                }
            }
        }
        writer.Write(Trailing);
        return body.ToArray();
    }

    internal static byte[] Frame(uint code, ReadOnlySpan<byte> body, uint? declaredLength = null)
    {
        byte[] frame = new byte[8 + body.Length];
        BinaryPrimitives.WriteUInt32LittleEndian(frame, code);
        BinaryPrimitives.WriteUInt32LittleEndian(frame.AsSpan(4), declaredLength ?? (uint)body.Length);
        body.CopyTo(frame.AsSpan(8));
        return frame;
    }

    /// <summary>本文を指定した長さごとの継続区切りへ分け、空の継続区切りと空の最終区切りを付けます。</summary>
    internal static byte[] FrameInParts(ReadOnlySpan<byte> body, int partLength)
    {
        var response = new List<byte>();
        for (int offset = 0; offset < body.Length; offset += partLength)
        {
            response.AddRange(Frame(100u, body.Slice(offset, Math.Min(partLength, body.Length - offset))));
            response.AddRange(Frame(100u, []));
        }
        response.AddRange(Frame(200u, []));
        return [.. response];
    }

    private static byte[] EncodeLength(ulong value)
    {
        if (value < 0xFF)
        {
            return [(byte)value];
        }
        value -= 0xFF;
        if (value < 0xFFFF)
        {
            return [0xFF, (byte)value, (byte)(value >> 8)];
        }
        byte[] encoded = [0xFF, 0xFF, 0xFF, 0, 0, 0, 0];
        BinaryPrimitives.WriteUInt32LittleEndian(encoded.AsSpan(3), checked((uint)(value - 0xFFFF)));
        return encoded;
    }
}
