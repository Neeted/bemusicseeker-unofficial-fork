using System.Windows;
using BeMusicSeeker.Models;
using BeMusicSeeker.Properties;
using BeMusicSeeker.TestSupport.Components;
using BeMusicSeeker.TestSupport.Wpf;
using BeMusicSeeker.ViewModels;
using BeMusicSeeker.Views.Dialogs;

namespace BeMusicSeeker.Windows.Tests.Infrastructure;

/// <summary>
/// 未宣言のダイアログ要求を共有ホストの観測記録の項目 <c>D</c> に残して失敗結果を返す窓口と、画面テストの構成の既定の接続を検証します。
/// </summary>
/// <remarks>
/// 自分の記録だけを <see cref="HostObservationLog.TakeCurrentCase"/> で消費します。他の由来の <c>D</c> は境界へ残し、ケースの失敗にさせます。
/// 記録はケースの直列実行による帰属を前提にするため、全ケースを <see cref="DoNotParallelizeAttribute"/> にします。
/// 型名の契約は FullName です。照合は単純名（ジェネリックの arity 記号を除く）を含むかで行い、表記の差を許容します。
/// </remarks>
[TestClass]
public sealed class UndeclaredUiDialogServiceTests
{
    /// <summary>
    /// 条件：共有ホスト上で作った未表示のWindowを、七つの窓口それぞれの要求のOwnerに指定します。
    /// 期待結果：呼出し直後（Taskの待機・次のDispatcher処理の前）で、自分の <c>D</c> が一件あり、要求の種類・題名・本文と指定したOwnerの型を持ちます。
    /// 結果はFailedで原因の例外を持ち、Window生成・結果生成・進捗の処理は呼ばれず、後片付けでWindowとMainWindowの状態を戻します。
    /// 検出する誤り：記録の欠落・重複・遅延、題名や本文の取り違え、要求のOwnerではなく既定の所有者を記録する、表示失敗以外の結果を返す、処理を実行する。
    /// </summary>
    [TestMethod]
    [DoNotParallelize]
    [DataRow(nameof(IUiDialogService.ShowMessageAsync))]
    [DataRow(nameof(IUiDialogService.ConfirmAsync))]
    [DataRow(nameof(IUiDialogService.ShowWindowAsync))]
    [DataRow(nameof(IUiDialogService.PickFileAsync))]
    [DataRow(nameof(IUiDialogService.PickFolderAsync))]
    [DataRow(nameof(IUiDialogService.PickSaveFileAsync))]
    [DataRow(nameof(IUiDialogService.RunWithProgressAsync))]
    public async Task EachMember_RecordsOneDLineAtCallAndReturnsFailedWithoutRunningCallbacks(string member)
    {
        var service = new UndeclaredUiDialogService();
        var callbacks = new CallbackFlags();
        string tag = "t1-" + member;

        Invocation? invocation = null;
        IReadOnlyList<HostObservation> records = [];
        TestUiDispatcherHost.Invoke(() =>
        {
            Application application = Application.Current ?? throw new InvalidOperationException("The shared host application is unavailable.");
            Window? previousMain = application.MainWindow;
            var owner = new DialogOwnerProbeWindow();
            try
            {
                // 明示OwnerとApplicationの既定の所有者を区別できる状態で呼び出す。
                if (!ReferenceEquals(application.MainWindow, previousMain)) { application.MainWindow = previousMain; }
                invocation = Call(member, service, owner, tag, callbacks);
                records = HostObservationLog.TakeCurrentCase("D", invocation.IsMine);
            }
            finally
            {
                try { owner.Close(); }
                finally
                {
                    if (!ReferenceEquals(application.MainWindow, previousMain)) { application.MainWindow = previousMain; }
                }
            }
            Assert.IsFalse(application.Windows.Cast<Window>().Contains(owner), "未表示のWindowはCloseで Application.Windows から外れます。");
            Assert.AreSame(previousMain, application.MainWindow, "MainWindowを呼出し前の状態に戻します。");
        });

        Assert.IsNotNull(invocation);
        (UiDialogStatus status, Exception? error) = await invocation.ReadResult();

        Assert.HasCount(1, records, "呼出しが戻った時点で、自分のDがちょうど一件あります。");
        var fields = Fields.Parse(records[0].Detail);
        Assert.AreEqual(member, fields.Get("method"));
        StringAssert.Contains(fields.Get("request"), invocation.RequestTypeSimpleName);
        Assert.AreEqual(invocation.ExpectedTitle, fields.Get("title"));
        Assert.AreEqual(invocation.ExpectedText, fields.Get("text"));
        StringAssert.Contains(fields.Get("owner"), nameof(DialogOwnerProbeWindow), records[0].Detail);
        if (member == nameof(IUiDialogService.ShowWindowAsync)) { StringAssert.Contains(fields.Get("result"), nameof(WindowResultProbe)); }
        Assert.AreEqual(UiDialogStatus.Failed, status);
        Assert.IsNotNull(error, "表示に失敗した原因の例外を持ちます。");
        Assert.IsFalse(callbacks.Any, "Window生成・結果生成・進捗の処理は呼びません。");
    }

    /// <summary>
    /// 条件：<c>ShowMessageAsync</c> の題名と本文へ同じ入力（複数種の改行、長さ200/201、CRLFをまたぐ切詰め、サロゲートペア）を渡し、nullは題名とOwnerを省略したピッカーで確かめます。
    /// 期待結果：改行はそれぞれ空白一つ（連続は畳まない）、200文字ちょうどはそのまま、201文字は先頭200文字と <c>…</c>、
    /// 置換が切詰めより先、サロゲートペアは分断せず199文字と <c>…</c>、題名・本文がnullなら <c>-</c>、Owner省略時は <c>owner=null</c> です。
    /// 検出する誤り：改行を置換しない・<c> / </c> にする、CRLFを二つに数える、連続を畳む、199/201文字で切る、<c>...</c> を付ける・付けない、
    /// 置換より前に切る、サロゲートペアを分断する、題名だけ・本文だけに適用する、nullを <c>-</c> にしない。
    /// </summary>
    [TestMethod]
    [DoNotParallelize]
    [DataRow("LineBreaks")]
    [DataRow("Len200")]
    [DataRow("Len201")]
    [DataRow("CrlfCut")]
    [DataRow("Surrogate")]
    [DataRow("Null")]
    public async Task Summary_ReplacesLineBreaksAndTruncatesAt200Characters(string row)
    {
        string marker = "S-" + row + ":";
        (string input, string? expected) = row switch
        {
            "LineBreaks" => (marker + "a\nb\rc\r\n\nd", marker + "a b c  d"),
            "Len200" => (Fill(marker, 200), Fill(marker, 200)),
            "Len201" => (Fill(marker, 201), Fill(marker, 200) + "…"),
            "CrlfCut" => (Fill(marker, 198) + "\r\nb", Fill(marker, 198) + " b"),
            "Surrogate" => (Fill(marker, 199) + "😀", Fill(marker, 199) + "…"),
            _ => (string.Empty, (string?)null),
        };
        var service = new UndeclaredUiDialogService();
        Func<HostObservation, bool> isMine = row == "Null"
            ? record =>
            {
                var fields = Fields.Parse(record.Detail);
                return fields.Get("method") == nameof(IUiDialogService.PickFileAsync)
                    && fields.Get("title") == "-" && fields.Get("text") == "-";
            }
        : record => Fields.Parse(record.Detail).Get("title").StartsWith(marker, StringComparison.Ordinal);

        Task task = row == "Null"
            ? service.PickFileAsync(new UiFilePickerRequest(title: null))
            : service.ShowMessageAsync(new UiMessageRequest(input, input, MessageBoxButton.OK, MessageBoxImage.Information));
        IReadOnlyList<HostObservation> records = HostObservationLog.TakeCurrentCase("D", isMine);
        await task;

        Assert.HasCount(1, records);
        var fields = Fields.Parse(records[0].Detail);
        Assert.AreEqual(expected ?? "-", fields.Get("title"));
        Assert.AreEqual(expected ?? "-", fields.Get("text"));
        if (row == "Null")
        {
            Assert.AreEqual("null", fields.Get("owner"));
        }
    }

    /// <summary>
    /// 条件：記録用の窓口を渡さず <c>MainWindowViewModelTestFactory.Create()</c> で作った画面で、再検査の開始（確認）を要求します。
    /// 期待結果：構成の共通の窓口へ届いた確認が <c>D</c>（<c>method=ConfirmAsync</c>、題名は確認、本文は再検査の確認文の先頭行）として一件記録され、
    /// 開始結果はFailedで再検査は始まりません。
    /// 検出する誤り：Createが共通の窓口を渡さず構成の既定の窓口が使われる（記録がなく、OwnerUnavailableか実表示になる）、専用の枠にだけ渡す。
    /// </summary>
    [TestMethod]
    [DoNotParallelize]
    public async Task FactoryCreate_WithoutDialogArguments_RecordsCommonConfirmationAsD()
    {
        MainWindowViewModel vm = MainWindowViewModelTestFactory.Create();
        using SettingsDialogViewModel settingsLifetime = vm.SettingDialog;
        string firstLine = Resources.Msg_rescan_all_charts_confirm.Split('\r', '\n')[0];
        string expectedPrefix = firstLine.Length > 200 ? firstLine[..200] : firstLine;

        MaintenanceRescanStartResult result = await vm.MaintenanceRescanWorkflow.RequestStartAsync();

        IReadOnlyList<HostObservation> records = HostObservationLog.TakeCurrentCase("D", record =>
        {
            var fields = Fields.Parse(record.Detail);
            return fields.Get("method") == nameof(IUiDialogService.ConfirmAsync) && fields.Get("title") == Resources.Confirm;
        });
        Assert.HasCount(1, records);
        StringAssert.StartsWith(Fields.Parse(records[0].Detail).Get("text"), expectedPrefix);
        Assert.AreEqual(MaintenanceRescanStartStatus.Failed, result.Status);
        Assert.IsFalse(vm.MaintenanceRescanWorkflow.IsActive);
    }

    private static string Fill(string marker, int length) => marker + new string('x', length - marker.Length);

    /// <summary>
    /// 条件：窓口を明示しないライブラリの既定の窓口（<see cref="UnexpectedBmsLibraryDialogService"/>）へ、待たない投函を依頼します。
    /// 期待結果：例外を送出せず、呼出しが戻った時点で自分の <c>D</c> がちょうど一件あり、行に method=Post・要求の型・件数・先頭の見出しと本文を含みます。
    /// 検出する誤り：投函の呼出し元が窓口の例外を診断だけにして、予期しない投函が見えなくなること。記録を残さないこと。
    /// </summary>
    [TestMethod]
    [DoNotParallelize]
    public void UnexpectedBmsLibraryDialogService_PostRecordsUndeclaredDialogAndDoesNotThrow()
    {
        var service = new UnexpectedBmsLibraryDialogService();
        var notice = new BMSLibrary.OperationDialogMessage("t8-unexpected-post-text", "t8-unexpected-post-caption", UiDialogButton.OK, UiDialogIcon.Exclamation, UiDialogDefaultResult.OK);

        service.Post([notice], () => false);

        IReadOnlyList<HostObservation> records = HostObservationLog.TakeCurrentCase("D", record => record.Detail.Contains("t8-unexpected-post-text", StringComparison.Ordinal));
        Assert.HasCount(1, records, "予期しない投函を、呼出しが戻った時点でDへ一件記録します。");
        StringAssert.Contains(records[0].Detail, "method=Post");
        StringAssert.Contains(records[0].Detail, nameof(BMSLibrary.OperationDialogMessage));
        StringAssert.Contains(records[0].Detail, "title=t8-unexpected-post-caption");
        StringAssert.Contains(records[0].Detail, "caller=");
    }

    private static Invocation Call(string member, UndeclaredUiDialogService service, Window owner, string tag, CallbackFlags callbacks)
    {
        string title = tag + "-title";
        string text = tag + "-text";
        Func<HostObservation, bool> byTitle = record => Fields.Parse(record.Detail).Get("title") == title;
        switch (member)
        {
            case nameof(IUiDialogService.ShowMessageAsync):
                return new(Map(service.ShowMessageAsync(new UiMessageRequest(text, title, UiDialogButton.OK, UiDialogIcon.Information, owner: owner)), r => (r.Status, r.Exception)),
                    byTitle, nameof(UiMessageRequest), title, text);
            case nameof(IUiDialogService.ConfirmAsync):
                return new(Map(service.ConfirmAsync(new UiConfirmationRequest(text, title, UiDialogButton.OKCancel, UiDialogIcon.Question, owner: owner)), r => (r.Status, r.Exception)),
                    byTitle, nameof(UiConfirmationRequest), title, text);
            case nameof(IUiDialogService.ShowWindowAsync):
                return new(Map(service.ShowWindowAsync(new UiWindowDialogRequest<Window, WindowResultProbe>(
                        () => { callbacks.WindowCreated = true; throw new InvalidOperationException("createWindow must not run."); },
                        _ => { callbacks.ResultCreated = true; throw new InvalidOperationException("createResult must not run."); },
                        owner)), r => (r.Status, r.Error)),
                    record => Fields.Parse(record.Detail).Get("method") == member && Fields.Parse(record.Detail).Get("result").Contains(nameof(WindowResultProbe), StringComparison.Ordinal),
                    nameof(UiWindowDialogRequest<Window, WindowResultProbe>), "-", "-");
            case nameof(IUiDialogService.PickFileAsync):
                return new(Map(service.PickFileAsync(new UiFilePickerRequest(title: title, owner: owner)), r => (r.Status, r.Error)),
                    byTitle, nameof(UiFilePickerRequest), title, "-");
            case nameof(IUiDialogService.PickFolderAsync):
                return new(Map(service.PickFolderAsync(new UiFolderPickerRequest(title: title, owner: owner)), r => (r.Status, r.Error)),
                    byTitle, nameof(UiFolderPickerRequest), title, "-");
            case nameof(IUiDialogService.PickSaveFileAsync):
                return new(Map(service.PickSaveFileAsync(new UiSaveFilePickerRequest(title: title, owner: owner)), r => (r.Status, r.Error)),
                    byTitle, nameof(UiSaveFilePickerRequest), title, "-");
            case nameof(IUiDialogService.RunWithProgressAsync):
                return new(Map(service.RunWithProgressAsync(new UiProgressRequest(title, text, owner: owner),
                        _ => { callbacks.OperationRan = true; return Task.CompletedTask; }), r => (r.Status, r.Error)),
                    byTitle, nameof(UiProgressRequest), title, text);
            default:
                throw new ArgumentOutOfRangeException(nameof(member), member, null);
        }
    }

    private static Func<Task<(UiDialogStatus Status, Exception? Error)>> Map<T>(Task<T> task, Func<T, (UiDialogStatus, Exception?)> select)
        => async () => select(await task);

    private sealed record Invocation(
        Func<Task<(UiDialogStatus Status, Exception? Error)>> ReadResult,
        Func<HostObservation, bool> IsMine,
        string RequestTypeSimpleName,
        string ExpectedTitle,
        string ExpectedText);

    private sealed class CallbackFlags
    {
        internal bool WindowCreated { get; set; }

        internal bool ResultCreated { get; set; }

        internal bool OperationRan { get; set; }

        internal bool Any => WindowCreated || ResultCreated || OperationRan;
    }

    /// <summary>記録の内容（<c>key=value</c> を <c> | </c> で並べた一行）から名前で読みます。値は最初の <c>=</c> より後です。</summary>
    private sealed class Fields
    {
        private readonly List<KeyValuePair<string, string>> pairs = [];

        internal static Fields Parse(string detail)
        {
            var fields = new Fields();
            foreach (string part in detail.Split(" | "))
            {
                int separator = part.IndexOf('=');
                fields.pairs.Add(separator < 0 ? new(part, string.Empty) : new(part[..separator], part[(separator + 1)..]));
            }
            return fields;
        }

        internal string Get(string key) => pairs.FirstOrDefault(pair => pair.Key == key).Value ?? string.Empty;
    }

    private sealed class WindowResultProbe;

    private sealed class DialogOwnerProbeWindow : Window;
}
