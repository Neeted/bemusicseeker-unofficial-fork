using System;
using System.Net;
using System.Threading;
using System.Threading.Tasks;

namespace Ribbit.Net;

/// <summary>一つの作業から順に送る収集GETを操作の送信受付へ結びます。</summary>
/// <remarks>枠を得た各送信は、送信見送り・転送・本文と応答の解放を含めて必ず一度終了します。</remarks>
internal abstract class CollectionHttpRequestContext
{
    /// <summary>実宛先の枠を取り、停止済みのときは偽を返します。待機中は作業枠を返します。</summary>
    /// <remarks>
    /// 待機は、文脈が所有する操作の取消と、待っているホストの停止でだけ終わります。通信の期限では終わりません。
    /// 操作の取消では <see cref="OperationCanceledException"/> を投げ、送信していない待機は通信失敗に数えません。
    /// </remarks>
    internal abstract ValueTask<bool> AcquireAsync(Uri destination);

    /// <summary>取消や停止を送信直前に確認し、実送信を開始します。</summary>
    internal abstract bool TryStart(CancellationToken cancellationToken);

    /// <summary>本文を読まない非成功応答の結果を、応答解放前に確定します。</summary>
    internal abstract void RecordResult(HttpStatusCode status);

    /// <summary>未確定の実通信結果を確定し、送信枠を解放します。見送りと利用者取消は結果を指定しません。</summary>
    internal abstract void CompleteAndRelease(HttpStatusCode? status, bool transportFailure);
}
