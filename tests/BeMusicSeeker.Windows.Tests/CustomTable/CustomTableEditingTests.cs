using System.ComponentModel;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using BeMusicSeeker.Models;
using BeMusicSeeker.TestSupport.Components;
using BeMusicSeeker.TestSupport.Wpf;
using BeMusicSeeker.ViewModels;
using BeMusicSeeker.Views;

namespace BeMusicSeeker.Tests;


/// <remarks>実表の編集TextBoxと候補Popupから確定・取消イベントまでの接続をWPFで確認します。候補装飾と実パスの分離は列生成の下位ケースが担います。</remarks>
[TestClass]
// 共通Dispatcherの文化圏を表示待機中も所有し、他の画面テストとの再入を避けます。
[DoNotParallelize]
public sealed class CustomTableEditingTests
{
    /// <summary>直接打鍵前の原文を一回捕捉し、未変更・元に戻した入力・Enter/Tab/離脱・取消の各終端と次編集を分離します。他列の同値イベントも配送します。</summary>
    /// <remarks>非active実WindowでTabの消費・終端・選択を確認します。実keyboard focus到達は保証せず、確定後のMoveFocus(Next)呼出し維持は静的確認へ分担します。</remarks>
    [TestMethod]
    public void FolderEdit_CapturesOriginalBeforeTypingAndCompletesEachSessionOnce()
    {
        TestUiDispatcherHost.RunWindowTest(scope =>
        {
            string value = "Pack😀";
            CustomTableColumn MakeColumn(string name) => new(name, name,
                new CustomTableColumnSettings.ColumnLayout { Width = 160, Visibility = Visibility.Visible },
                fallbackOrder: 0, sortMemberPath: null, alignment: TextAlignment.Left, textSelector: _ => value, editPropertyName: name);
            CustomTableColumn folder = MakeColumn("Folder"), memo = MakeColumn("memo");
            var table = new CustomTableView
            {
                Width = 340,
                Height = 100,
                HeaderHeight = 0,
                RowHeight = 60,
                Columns = [folder, memo],
                ItemsSource = new[] { new object() }
            };
            var ended = new List<CustomTableCellEditEndedEventArgs>();
            table.CellEditEnded += (_, args) => ended.Add(args);
            scope.ShowAndWaitForContentRendered(new Window { Width = 380, Height = 160, Content = table });
            table.HandleKeyDown(Key.Down, ModifierKeys.None);
            Assert.IsTrue(table.HandleKeyDown(Key.F2, ModifierKeys.None));
            Assert.IsTrue(table.HandleKeyDown(Key.Return, ModifierKeys.None));
            Assert.AreEqual(1, ended.Count); Assert.AreEqual("Pack😀", ended[0].OriginalText); Assert.AreEqual("Pack😀", ended[0].Text);
            var typing = new TextCompositionEventArgs(Keyboard.PrimaryDevice, new TextComposition(InputManager.Current, table, "changed"))
            { RoutedEvent = TextCompositionManager.PreviewTextInputEvent, Source = table };
            table.RaiseEvent(typing); Assert.IsTrue(typing.Handled);
            TextBox editor = EditBox(table) ?? throw new AssertFailedException("editorがありません。");
            Assert.AreEqual("changed", editor.Text);
            value = "later row value";
            editor.Text = "Pack😀";
            Assert.IsTrue(table.HandleKeyDown(Key.Tab, ModifierKeys.None));
            Assert.AreEqual(2, ended.Count); Assert.AreEqual("Pack😀", ended[1].OriginalText); Assert.AreEqual("Pack😀", ended[1].Text);
            Assert.IsTrue(table.IsCurrentCell(0, folder));
            Assert.IsNull(EditBox(table));
            Assert.AreEqual(0, table.SelectedIndex);
            Assert.IsTrue(table.HandleKeyDown(Key.Right, ModifierKeys.None));
            Assert.IsTrue(table.IsCurrentCell(0, memo));
            Assert.IsTrue(table.HandleKeyDown(Key.F2, ModifierKeys.None));
            table.HandleEditFocusDeparture(false);
            Assert.AreEqual(3, ended.Count); Assert.AreEqual("memo", ended[2].EditPropertyName);
            Assert.AreEqual(value, ended[2].OriginalText); Assert.AreEqual(value, ended[2].Text);
            table.HandleEditFocusDeparture(false); Assert.AreEqual(3, ended.Count);
            Assert.IsTrue(table.HandleKeyDown(Key.F2, ModifierKeys.None));
            Assert.IsTrue(table.HandleKeyDown(Key.Escape, ModifierKeys.None));
            Assert.AreEqual(4, ended.Count); Assert.IsFalse(ended[3].Commit);
            value = "next";
            Assert.IsTrue(table.HandleKeyDown(Key.F2, ModifierKeys.None));
            Assert.IsTrue(table.HandleKeyDown(Key.Return, ModifierKeys.None));
            Assert.AreEqual(5, ended.Count); Assert.AreEqual("next", ended[4].OriginalText); Assert.IsTrue(ended[4].Commit);
        });
    }

    /// <summary>実URL列の40 DIPは通常/反復クリックで取得し、広幅は初回選択と再クリック編集を使います。両幅のF2/文字入力は元URLと開始判定を通し、外部同期の拒否を幅で回避しません。</summary>
    [TestMethod]
    [DataRow("Url1", true, false)]
    [DataRow("Url2", true, false)]
    [DataRow("Url1", false, false)]
    [DataRow("Url2", false, false)]
    [DataRow("Url1", true, true)]
    [DataRow("Url2", true, true)]
    public void UrlWidth_RealClicksAndExplicitEditingKeepRawTargetAndPermission(string columnId, bool hasUrl, bool externalSync)
    {
        TestUiDispatcherHost.RunWindowTest(scope =>
        {
            var entry = new BMSTableEntry { Url = hasUrl ? new Uri("https://example.test/main") : null, Url_diff = hasUrl ? new Uri("https://example.test/diff") : null };
            var playlist = new BMSTable { is_external_sync = externalSync, entries = [entry] };
            PlaylistDetailRow row = new PlaylistDetailSourceRow(entry, null).CreateViewRow();
            var settings = new CustomTableColumnSettings();
            settings.Url1.Visibility = settings.Url2.Visibility = Visibility.Visible;
            CustomTableColumn column = CustomTableColumnFactory.CreateMainColumns(settings).Single(item => item.Id == columnId);
            var table = new CustomTableView { Width = 320, Height = 100, HeaderHeight = 20, RowHeight = 40, ColumnsSettings = settings, Columns = [column], ItemsSource = new[] { row } };
            TrackEditPopup(scope, table);
            var actions = new List<CustomTableCellActionRequestedEventArgs>();
            var completed = new List<CustomTableCellEditEndedEventArgs>();
            int beginnings = 0;
            EventHandler<CustomTableCellEditBeginningEventArgs> onBeginning = (_, args) =>
            {
                beginnings++;
                args.Cancel = !GridRowResolver.CanEditPlaylistCell(args.Row, args.EditPropertyName);
            };
            EventHandler<CustomTableCellEditEndedEventArgs> onEnded = (_, args) => completed.Add(args);
            EventHandler<CustomTableCellActionRequestedEventArgs> onAction = (_, args) => actions.Add(args);
            table.CellEditBeginning += onBeginning; table.CellEditEnded += onEnded; table.CellActionRequested += onAction;
            try
            {
                scope.ShowAndWaitForContentRendered(new Window { Width = 360, Height = 150, Content = table });
                string raw = hasUrl ? columnId == "Url1" ? "https://example.test/main" : "https://example.test/diff" : string.Empty;
                foreach (int width in new[] { 40, 260, 40 })
                {
                    column.Layout.Width = width;
                    Assert.AreSame(column, table.Columns.Single());
                    table.SelectedIndex = -1;
                    int actionStart = actions.Count;
                    var point = new Point(15, 35);
                    CustomTableHitTestResult hit = table.HitTestTable(point);
                    Assert.AreEqual(CustomTableHitKind.Cell, hit.Kind); Assert.AreSame(row, hit.Row); Assert.AreSame(column, hit.Column);
                    Assert.IsTrue(table.HandleCellMouseDown(hit, MouseButton.Left, ModifierKeys.None, 1, point));
                    Assert.IsNull(EditBox(table), "初回クリックは選択または取得だけです。");
                    Assert.IsTrue(table.HandleCellMouseDown(table.HitTestTable(point), MouseButton.Left, ModifierKeys.None, 1, point));
                    Assert.AreEqual(width == 40 && hasUrl ? 2 : 0, actions.Count - actionStart);
                    if (width > 40 && !externalSync)
                    {
                        Assert.AreEqual(raw, (EditBox(table) ?? throw new AssertFailedException("広幅の再クリックeditorがありません。")).Text);
                        Assert.IsTrue(table.HandleKeyDown(Key.Return, ModifierKeys.None));
                    }
                    else { Assert.IsNull(EditBox(table)); }
                    foreach (bool typeToEdit in new[] { false, true })
                    {
                        int beforeBeginning = beginnings;
                        int beforeCompleted = completed.Count;
                        if (typeToEdit)
                        {
                            var args = new TextCompositionEventArgs(Keyboard.PrimaryDevice, new TextComposition(InputManager.Current, table, "input"))
                            { RoutedEvent = TextCompositionManager.PreviewTextInputEvent, Source = table };
                            table.RaiseEvent(args); Assert.AreEqual(!externalSync, args.Handled);
                        }
                        else { Assert.AreEqual(!externalSync, table.HandleKeyDown(Key.F2, ModifierKeys.None)); }
                        Assert.AreEqual(beforeBeginning + 1, beginnings);
                        if (externalSync) { Assert.IsNull(EditBox(table)); }
                        else
                        {
                            Assert.AreEqual(typeToEdit ? "input" : raw, (EditBox(table) ?? throw new AssertFailedException("明示editorがありません。")).Text);
                            Assert.IsTrue(table.HandleKeyDown(Key.Return, ModifierKeys.None));
                            CustomTableCellEditEndedEventArgs ended = completed.Last();
                            Assert.IsTrue(ended.Commit); Assert.AreSame(row, ended.Row); Assert.AreSame(column, ended.Column);
                            Assert.AreEqual(columnId == "Url1" ? "Url" : "Url_diff", ended.EditPropertyName);
                            Assert.AreEqual(typeToEdit ? "input" : raw, ended.Text);
                            Assert.AreEqual(raw, ended.OriginalText, "直接打鍵でも置換前の原文を保持します。");
                        }
                        Assert.AreEqual(beforeCompleted + (externalSync ? 0 : 1), completed.Count);
                    }
                    Assert.AreEqual(width == 40 && hasUrl ? 2 : 0, actions.Count - actionStart, "編集開始で取得を追加しません。");
                }
                Assert.IsTrue(actions.All(action => ReferenceEquals(action.Hit.Row, row) && ReferenceEquals(action.Hit.Column, column)));
                Assert.AreSame(playlist, entry.parent);
            }
            finally
            {
                table.HandleKeyDown(Key.Escape, ModifierKeys.None);
                table.CellEditBeginning -= onBeginning; table.CellEditEnded -= onEnded; table.CellActionRequested -= onAction;
                table.ItemsSource = null;
            }
        });
    }

    /// <summary>URLまたは候補付き導入先の編集中に列幅を変えると、旧行・属性・手入力を一回確定し、editorと候補Popupを閉じます。モデルの候補を保ち、旧候補を後から確定しません。</summary>
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void UrlWidth_ChangeCommitsExistingUrlOrDestinationEditorOnce(bool editDestination)
    {
        TestUiDispatcherHost.RunWindowTest(scope =>
        {
            ChartFile chart = ChartFileProjection.WithPackageState(ChartTestValues.Empty(), CandidateA, string.Empty, string.Empty, [CandidateA, CandidateB], []);
            PlaylistDetailRow row = new PlaylistDetailSourceRow(new BMSTableEntry { Url = new Uri("https://example.test/main") }, chart).CreateViewRow();
            var settings = new CustomTableColumnSettings();
            settings.Url1.Visibility = settings.InstallDst.Visibility = Visibility.Visible;
            CustomTableColumn[] columns = [.. CustomTableColumnFactory.CreateMainColumns(settings).Where(column => column.Id is "Url1" or "InstallDst")];
            var table = new CustomTableView { Width = 480, Height = 110, HeaderHeight = 20, RowHeight = 40, ColumnsSettings = settings, Columns = columns, ItemsSource = new[] { row } };
            var popup = (Popup)(typeof(CustomTableView).GetField("editSuggestionPopup", BindingFlags.Instance | BindingFlags.NonPublic)?.GetValue(table)
                ?? throw new InvalidOperationException("候補Popupが見つかりません。"));
            scope.TrackPopup(popup);
            var completed = new List<CustomTableCellEditEndedEventArgs>();
            table.CellEditEnded += (_, args) => completed.Add(args);
            try
            {
                scope.ShowAndWaitForContentRendered(new Window { Width = 520, Height = 160, Content = table });
                CustomTableColumn target = columns.Single(column => column.Id == (editDestination ? "InstallDst" : "Url1"));
                double x = columns.TakeWhile(column => !ReferenceEquals(column, target)).Sum(column => column.Width) + 15;
                var point = new Point(x, 35);
                Assert.IsTrue(table.HandleCellMouseDown(table.HitTestTable(point), MouseButton.Left, ModifierKeys.None, 1, point));
                Assert.IsTrue(table.HandleKeyDown(Key.F2, ModifierKeys.None));
                TextBox editor = EditBox(table) ?? throw new AssertFailedException("変更前editorがありません。");
                string input = editDestination ? @"C:\BMS\Manual" : "https://example.test/changed";
                editor.Text = input;
                if (editDestination) { Assert.IsTrue(table.HandleKeyDown(Key.Down, ModifierKeys.None)); Assert.IsTrue(popup.IsOpen); }
                settings.Url1.Width = 200;
                Assert.AreEqual(1, completed.Count);
                Assert.IsTrue(completed[0].Commit); Assert.AreSame(row, completed[0].Row); Assert.AreSame(target, completed[0].Column);
                Assert.AreEqual(target.EditPropertyName, completed[0].EditPropertyName); Assert.AreEqual(input, completed[0].Text);
                Assert.IsNull(EditBox(table)); Assert.IsFalse(popup.IsOpen);
                Assert.IsFalse(table.HandleEditSuggestionClick(CandidateB)); Assert.AreEqual(1, completed.Count);
                CollectionAssert.AreEqual(new[] { CandidateA, CandidateB }, row.Chart.InstallDestinationSuggestions.ToArray());
                settings.Url1.Width = 40; Assert.AreEqual(1, completed.Count);
            }
            finally { table.HandleKeyDown(Key.Escape, ModifierKeys.None); table.ItemsSource = null; }
        });
    }

    /// <summary>候補が一件または二件あっても空入力のEnterは空の導入先を一回確定することを確認し、未選択候補を自動採用する誤りを検出します。</summary>
    [TestMethod]
    [DataRow(1)]
    [DataRow(2)]
    public void InstallDestination_EmptyEnterCommitsEmptyWithoutSelectingCandidate(int candidateCount)
    {
        WithEditor(candidateCount, string.Empty, (table, editor, completed) =>
        {
            Assert.AreEqual(string.Empty, editor.Text);
            Assert.IsTrue(table.HandleKeyDown(Key.Return, ModifierKeys.None));
            AssertCommitted(completed, string.Empty);
        });
    }

    /// <summary>下キーで二件目を選び、上へ戻す場合も含め表示更新後も同editorと候補を保ってEnterで明示選択の実パスを確定し、表示更新による候補破棄や表示用文字の保存を検出します。</summary>
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void InstallDestination_ExplicitArrowSelectionCommitsRawCandidate(bool moveBackUp)
    {
        WithEditor([CandidateA, LongCandidate], string.Empty, (_, _, table, editor, completed) =>
        {
            Assert.IsTrue(table.HandleKeyDown(Key.Down, ModifierKeys.None));
            Assert.IsTrue(table.HandleKeyDown(Key.Down, ModifierKeys.None));
            if (moveBackUp)
            {
                Assert.IsTrue(table.HandleKeyDown(Key.Up, ModifierKeys.None));
            }
            table.RefreshDisplay();
            Assert.AreSame(editor, EditBox(table)); Assert.AreEqual(0, completed.Count);
            Assert.IsTrue(table.HandleKeyDown(Key.Return, ModifierKeys.None));
            AssertCommitted(completed, moveBackUp ? CandidateA : LongCandidate);
        });
    }

    /// <summary>候補選択後に手入力パスまたは空へ書き換えるとEnterは現在入力を確定することを確認し、古い選択候補が手入力を上書きする誤りを検出します。</summary>
    [TestMethod]
    [DataRow(@"C:\BMS\Manual")]
    [DataRow("")]
    public void InstallDestination_TextChangeAfterSelectionCommitsInput(string input)
    {
        WithEditor(2, CandidateA, (table, editor, completed) =>
        {
            Assert.IsTrue(table.HandleKeyDown(Key.Down, ModifierKeys.None));
            Assert.IsTrue(table.HandleKeyDown(Key.Down, ModifierKeys.None));
            editor.Text = input;
            Assert.IsTrue(table.HandleKeyDown(Key.Return, ModifierKeys.None));
            AssertCommitted(completed, input);
        });
    }

    /// <summary>外部主行変更では旧Aの属性と入力を一回渡してからBの同列へ移し、自動editorを作らず、次の明示F2/文字入力だけがBを編集します。同値入力と表示更新は旧候補を保ちます。</summary>
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void ExternalSelection_CommitsOldCellBeforeMovingAndAcceptsExplicitEdit(bool typeToEdit)
    {
        TestUiDispatcherHost.RunWindowTest(scope =>
        {
            object[] rows = [new(), new()];
            var first = new CustomTableColumn("memo", "memo", new CustomTableColumnSettings.ColumnLayout { Width = 100 }, 0,
                string.Empty, TextAlignment.Left, row => ReferenceEquals(row, rows[0]) ? "A memo" : "B memo", editPropertyName: "memo");
            var target = new CustomTableColumn("comment", "comment", new CustomTableColumnSettings.ColumnLayout { Width = 100 }, 1,
                string.Empty, TextAlignment.Left, row => ReferenceEquals(row, rows[0]) ? "A comment" : "B comment", editPropertyName: "comment");
            var table = new CustomTableView { Width = 220, Height = 110, HeaderHeight = 20, RowHeight = 30, Columns = [first, target], ItemsSource = rows };
            TrackEditPopup(scope, table);
            var completed = new List<CustomTableCellEditEndedEventArgs>();
            var beginnings = new List<CustomTableCellEditBeginningEventArgs>();
            EventHandler<CustomTableCellEditBeginningEventArgs> onBeginning = (_, args) => beginnings.Add(args);
            EventHandler<CustomTableCellEditEndedEventArgs> onEnded = (_, args) =>
            {
                Assert.AreSame(rows[0], args.Row);
                Assert.AreSame(target, table.GetCurrentCellColumn(0), "旧セルの入力を渡してから現在セルを移します。");
                completed.Add(args);
            };
            table.CellEditEnded += onEnded;
            table.CellEditBeginning += onBeginning;
            try
            {
                scope.ShowAndWaitForContentRendered(new Window { Width = 260, Height = 160, Content = table });
                var point = new Point(150, 35);
                Assert.IsTrue(table.HandleCellMouseDown(table.HitTestTable(point), MouseButton.Left, ModifierKeys.None, 1, point));
                Assert.IsTrue(table.HandleKeyDown(Key.F2, ModifierKeys.None));
                TextBox editor = EditBox(table) ?? throw new AssertFailedException("Aのeditorがありません。");
                Assert.AreEqual("A comment", editor.Text);
                editor.Text = "A changed";
                table.SelectedIndex = 0;
                table.RefreshDisplay();
                Assert.AreSame(editor, EditBox(table)); Assert.AreEqual("A changed", editor.Text);
                Assert.AreEqual(0, completed.Count);

                table.SelectedIndex = 1;
                Assert.AreEqual(1, completed.Count); Assert.IsTrue(completed[0].Commit);
                Assert.AreEqual("comment", completed[0].EditPropertyName); Assert.AreEqual("A changed", completed[0].Text);
                Assert.IsTrue(table.IsCurrentCell(1, target)); Assert.IsNull(EditBox(table));
                if (typeToEdit)
                {
                    var args = new TextCompositionEventArgs(Keyboard.PrimaryDevice, new TextComposition(InputManager.Current, table, "B input"))
                    { RoutedEvent = TextCompositionManager.PreviewTextInputEvent, Source = table };
                    table.RaiseEvent(args); Assert.IsTrue(args.Handled);
                }
                else { Assert.IsTrue(table.HandleKeyDown(Key.F2, ModifierKeys.None)); }
                TextBox next = EditBox(table) ?? throw new AssertFailedException("明示入力後のB editorがありません。");
                Assert.AreEqual(typeToEdit ? "B input" : "B comment", next.Text);
                Assert.AreEqual(2, beginnings.Count); Assert.AreSame(rows[1], beginnings[1].Row);
                Assert.AreSame(target, beginnings[1].Column); Assert.AreEqual("comment", beginnings[1].EditPropertyName);
                Assert.IsTrue(table.IsCurrentCell(1, target));
                Assert.AreEqual(1, completed.Count);
            }
            finally
            {
                // Bの取消は旧A確定の観測から分けます。
                table.CellEditEnded -= onEnded;
                table.CellEditBeginning -= onBeginning;
                table.HandleKeyDown(Key.Escape, ModifierKeys.None);
                table.ItemsSource = null;
            }
        });
    }

    /// <summary>旧A編集の同期cleanupが実詳細viewを整列してBを1→0へ移しても、旧添字を再適用せず非先頭Level列を引き継ぎます。通知でhitが破棄される本番経路を使います。</summary>
    [TestMethod]
    public void ExternalSelection_SynchronousDetailSortKeepsLatestPrimaryAndEditedColumn()
    {
        TestUiDispatcherHost.RunWindowTest(scope =>
        {
            var playlist = new BMSTable();
            PlaylistDetailSourceRow[] input = [.. new[] { 1d, 5d, 9d }.Select((level, index) => new PlaylistDetailSourceRow(
                new BMSTableEntry { parent = playlist, title = "row" + index, level = level, md5 = index.ToString("x32") }, null, entryOrder: index))];
            PlaylistRequestIdentity identity = PlaylistRequestFactory.CreateIdentity(playlist, PlaylistDetailSelectionScope.OrdinaryRoot, null,
                PlaylistDetailFilter.PlaylistFilter, string.Empty, ChartModeFilter.All,
                new ChartListSortParameters { ColumnsName = nameof(PlaylistDetailRow.Level), Direction = ListSortDirection.Ascending }, 0, 0, 0, 0, true);
            var rows = new PlaylistDetailVirtualView(input, identity: identity);
            var a = (PlaylistDetailRow)rows[0]; var b = (PlaylistDetailRow)rows[1];
            var title = new CustomTableColumn("title", "title", new CustomTableColumnSettings.ColumnLayout { Width = 100 }, 0,
                string.Empty, TextAlignment.Left, row => ((PlaylistDetailRow)row).Title);
            var level = new CustomTableColumn("level", "level", new CustomTableColumnSettings.ColumnLayout { Width = 100 }, 1,
                string.Empty, TextAlignment.Left, row => ((PlaylistDetailRow)row).Level, editPropertyName: nameof(PlaylistDetailRow.Level));
            var table = new CustomTableView { Width = 220, Height = 140, HeaderHeight = 20, RowHeight = 30, Columns = [title, level], ItemsSource = rows };
            TrackEditPopup(scope, table);
            int ended = 0;
            EventHandler<CustomTableCellEditEndedEventArgs> onEnded = (_, args) =>
            {
                ended++;
                Assert.AreSame(a, args.Row); Assert.AreEqual(nameof(PlaylistDetailRow.Level), args.EditPropertyName);
                Assert.AreEqual("12.5", args.Text); Assert.IsTrue(args.Commit);
                a.EndDraft();
                rows.PreserveSelection(() => { rows.FlushDeferred(identity); rows.PublishChanges(); return true; });
            };
            table.CellEditEnded += onEnded;
            try
            {
                scope.ShowAndWaitForContentRendered(new Window { Width = 260, Height = 190, Content = table });
                var point = new Point(150, 35);
                Assert.IsTrue(table.HandleCellMouseDown(table.HitTestTable(point), MouseButton.Left, ModifierKeys.None, 1, point));
                Assert.IsTrue(table.HandleKeyDown(Key.F2, ModifierKeys.None));
                TextBox editor = EditBox(table) ?? throw new AssertFailedException("A Level editorがありません。");
                editor.Text = "12.5";
                var changed = new PlaylistDetailSourceRow(input[0].Entry, null, entryOrder: 0, entryValue: input[0].EntryValue with { Level = 12.5 });
                rows.PreserveSelection(() => { rows.ApplyChange(input[0], changed, identity, deferPosition: true); rows.PublishChanges(); return true; });
                Assert.AreSame(a, rows[0]); Assert.AreSame(editor, EditBox(table));
                table.SelectedIndex = 1;
                Assert.AreEqual(1, ended); Assert.AreSame(b, rows[0]); Assert.AreEqual(0, table.SelectedIndex);
                Assert.AreSame(b, table.GetSelectedRowsSnapshot().Single());
                Assert.IsTrue(table.IsCurrentCell(0, level)); Assert.IsNull(EditBox(table));
                Assert.AreEqual("12.5", a.Level); Assert.AreEqual("5", b.Level);
            }
            finally { table.CellEditEnded -= onEnded; table.ItemsSource = null; rows.DisposeRealizedRows(); }
        });
    }

    /// <summary>F2で開いた編集中に、一刻みに満たないホイールを送ると、未確定の編集を開始時の行・列と入力で一回だけ確定し、スクロール位置は変わらないことを確認します。縦バーがない表でも同じです。</summary>
    /// <remarks>刻み未満の通知で編集を確定しない誤り、確定を二重に行う誤り、確定した編集を別の行へ付け替える誤り、刻み未満でも位置を動かす誤りを検出します。</remarks>
    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public void MouseWheel_SubNotchCommitsActiveEditOnceWithoutScrolling(bool hasVerticalBar)
    {
        TestUiDispatcherHost.RunWindowTest(scope =>
        {
            CustomTableColumn folder = new("Folder", "Folder",
                new CustomTableColumnSettings.ColumnLayout { Width = 160, Visibility = Visibility.Visible },
                fallbackOrder: 0, sortMemberPath: null, alignment: TextAlignment.Left, textSelector: _ => "value", editPropertyName: "Folder");
            object[] rows = [.. Enumerable.Range(0, hasVerticalBar ? 100 : 1).Select(_ => new object())];
            var table = new CustomTableView { Width = 200, Height = 100, HeaderHeight = 20, RowHeight = 20, Columns = [folder], ItemsSource = rows };
            var ended = new List<CustomTableCellEditEndedEventArgs>();
            EventHandler<CustomTableCellEditEndedEventArgs> onEnded = (_, args) => ended.Add(args);
            table.CellEditEnded += onEnded;
            try
            {
                scope.ShowAndWaitForContentRendered(new Window { Width = 240, Height = 160, Content = table });
                ScrollBar vertical = table.Children.OfType<ScrollBar>().Single(bar => bar.Orientation == Orientation.Vertical);
                Assert.AreEqual(hasVerticalBar, vertical.Visibility == Visibility.Visible);
                if (hasVerticalBar) { vertical.Value = 10; }
                table.SelectedIndex = 10 % rows.Length;
                Assert.IsTrue(table.HandleKeyDown(Key.F2, ModifierKeys.None));
                TextBox editor = EditBox(table) ?? throw new AssertFailedException("editorがありません。");
                editor.Text = "typed";
                double position = vertical.Value;

                var wheel = new MouseWheelEventArgs(Mouse.PrimaryDevice, Environment.TickCount, 40)
                { RoutedEvent = Mouse.PreviewMouseWheelEvent, Source = table };
                table.RaiseEvent(wheel);

                Assert.AreEqual(hasVerticalBar, wheel.Handled);
                Assert.AreEqual(1, ended.Count, "刻み未満でも未確定の編集を一回確定する。");
                Assert.IsTrue(ended[0].Commit);
                Assert.AreEqual(table.SelectedIndex, ended[0].RowIndex, "開始時の行で確定する。");
                Assert.AreSame(rows[table.SelectedIndex], ended[0].Row);
                Assert.AreSame(folder, ended[0].Column);
                Assert.AreEqual("typed", ended[0].Text);
                Assert.AreEqual("value", ended[0].OriginalText);
                Assert.IsNull(EditBox(table));
                Assert.AreEqual(position, vertical.Value, "刻み未満では位置を動かさない。");
            }
            finally { table.CellEditEnded -= onEnded; table.ItemsSource = null; }
        });
    }

    private static TextBox? EditBox(CustomTableView table)
        => table.Children.OfType<Canvas>().SelectMany(canvas => canvas.Children.OfType<TextBox>()).SingleOrDefault();

    private static Popup TrackEditPopup(TestWindowPresentationScope scope, CustomTableView table)
    {
        var popup = (Popup)(typeof(CustomTableView).GetField("editSuggestionPopup", BindingFlags.Instance | BindingFlags.NonPublic)?.GetValue(table)
            ?? throw new InvalidOperationException("候補Popupが見つかりません。"));
        scope.TrackPopup(popup);
        return popup;
    }

    /// <summary>候補の自然幅と編集欄幅の両方を確保し、長くても収まるパスを固定幅で省略する誤りを検出します。</summary>
    [TestMethod]
    [DataRow(0)]
    [DataRow(8)]
    [DataRow(160)]
    public void InstallDestination_SizesSuggestionsToEditorAndPath(int directoryCount)
    {
        string path = CandidateWithLineBreaks + string.Concat(Enumerable.Repeat(@"\WWWWWWWW", directoryCount));
        WithEditor([CandidateA, path], string.Empty, (scope, popup, table, editor, _) =>
        {
            var border = (Border)popup.Child;
            var list = (ListBox)border.Child;
            var first = (ListBoxItem)list.ItemContainerGenerator.ContainerFromIndex(0);
            var row = (ListBoxItem)list.ItemContainerGenerator.ContainerFromIndex(1);
            TextBlock label = WPFUtil.FindVisualChild<TextBlock>(row);
            Assert.AreEqual(first.ActualHeight, row.ActualHeight, 1d, "パスに行区切りが含まれても候補は一行。");
            StringAssert.Contains(label.Text, "末尾");
            double popupWidth = ((FrameworkElement)PresentationSource.FromVisual(border).RootVisual).ActualWidth;
            double visibleWidth = label.ActualWidth;
            double naturalWidth = NaturalWidth(label);
            Assert.IsGreaterThanOrEqualTo(editor.Width, popupWidth);
            if (directoryCount == 0) { Assert.IsLessThan(editor.Width, naturalWidth); }
            else { Assert.IsGreaterThan(600d, naturalWidth); }

            // 同じ編集セルに標準Popupを開いて画面の制約だけを測る。候補Popupの実配置には手を加えない。
            double chrome = border.BorderThickness.Left + border.BorderThickness.Right
                + row.BorderThickness.Left + row.BorderThickness.Right + row.Padding.Left + row.Padding.Right;
            double desiredWidth = Math.Max(editor.Width, naturalWidth + chrome);
            var reference = new Popup
            {
                PlacementTarget = editor,
                Placement = popup.Placement,
                Child = new Border { Width = desiredWidth, Height = 1 }
            };
            scope.TrackPopup(reference);
            reference.IsOpen = true;
            try
            {
                TestUiDispatcherHost.ProcessQueuedPresentation();
                var root = (FrameworkElement)PresentationSource.FromVisual(reference.Child).RootVisual;
                // 画面を超える場合は、末尾の一文字を省略した後の幅で再配置され得る。
                double tolerance = desiredWidth > root.ActualWidth + 1 ? label.FontSize * 2 : 1;
                Assert.AreEqual(root.ActualWidth, popupWidth, tolerance);
                Assert.IsGreaterThanOrEqualTo(Math.Min(naturalWidth, root.ActualWidth - chrome) - tolerance, visibleWidth);
            }
            finally { reference.IsOpen = false; }
            Assert.IsTrue(table.HandleKeyDown(Key.Escape, ModifierKeys.None));
            Assert.IsTrue(table.HandleKeyDown(Key.Escape, ModifierKeys.None));
        });
    }

    /// <summary>画面幅を超える候補は一行で末尾を省略し、スクロールバーを表示しないことを確認します。ツールチップでは元のパスがそのままテキストに渡り、折り返しが有効であることを確認します。</summary>
    [TestMethod]
    public void InstallDestination_TrimsLongSuggestionAndShowsFullPathOnHover()
    {
        WithEditor([CandidateA, LongCandidate], string.Empty, (scope, popup, table, _, _) =>
        {
            ListBox list = WPFUtil.FindVisualChild<ListBox>(popup.Child);
            var row = (ListBoxItem)list.ItemContainerGenerator.ContainerFromIndex(1);
            TextBlock label = WPFUtil.FindVisualChild<TextBlock>(row);
            ScrollViewer viewer = WPFUtil.FindVisualChild<ScrollViewer>(list);
            Assert.IsGreaterThan(label.ActualWidth, NaturalWidth(label));
            Assert.AreEqual(TextWrapping.NoWrap, label.TextWrapping);
            Assert.AreEqual(TextTrimming.CharacterEllipsis, label.TextTrimming);
            Assert.AreNotEqual(Visibility.Visible, viewer.ComputedHorizontalScrollBarVisibility);
            Assert.AreNotEqual(Visibility.Visible, viewer.ComputedVerticalScrollBarVisibility);

            var tip = (ToolTip)label.ToolTip;
            scope.TrackToolTip(tip);
            tip.PlacementTarget = label;
            tip.IsOpen = true;
            try
            {
                TestUiDispatcherHost.ProcessQueuedPresentation();
                TextBlock fullPath = WPFUtil.FindVisualChild<TextBlock>(tip);
                Assert.AreEqual(LongCandidate, fullPath.Text);
                Assert.AreEqual(TextWrapping.Wrap, fullPath.TextWrapping);
            }
            finally { tip.IsOpen = false; }
            Assert.IsTrue(table.HandleKeyDown(Key.Escape, ModifierKeys.None));
            Assert.IsTrue(table.HandleKeyDown(Key.Escape, ModifierKeys.None));
        });
    }

    /// <summary>候補一行分の高さでも縦バーを表示せず、上下キーで選んだ行を表示してそのパスを確定します。</summary>
    [TestMethod]
    public void InstallDestination_ArrowKeysRevealSuggestionsWithoutVerticalBar()
    {
        string[] paths = [CandidateA, CandidateB, @"C:\BMS\C"];
        WithEditor(paths, string.Empty, (_, popup, table, _, completed) =>
        {
            ListBox list = WPFUtil.FindVisualChild<ListBox>(popup.Child);
            list.MaxHeight = ((ListBoxItem)list.ItemContainerGenerator.ContainerFromIndex(0)).ActualHeight;
            TestUiDispatcherHost.ProcessQueuedPresentation();
            ScrollViewer viewer = WPFUtil.FindVisualChild<ScrollViewer>(list);
            Assert.IsGreaterThan(0d, viewer.ScrollableHeight);
            Assert.AreNotEqual(Visibility.Visible, viewer.ComputedVerticalScrollBarVisibility);
            foreach (string path in paths)
            {
                Assert.IsTrue(table.HandleKeyDown(Key.Down, ModifierKeys.None));
                AssertVisiblePath(path);
            }
            Assert.IsTrue(table.HandleKeyDown(Key.Up, ModifierKeys.None));
            AssertVisiblePath(CandidateB);
            Assert.IsTrue(table.HandleKeyDown(Key.Return, ModifierKeys.None));
            AssertCommitted(completed, CandidateB);
            Assert.IsFalse(popup.IsOpen);

            void AssertVisiblePath(string path)
            {
                TestUiDispatcherHost.ProcessQueuedPresentation();
                var hit = (DependencyObject)list.InputHitTest(new Point(list.ActualWidth / 2, list.ActualHeight / 2));
                var visible = (ListBoxItem)ItemsControl.ContainerFromElement(list, hit);
                Assert.AreEqual(path, visible.Content);
            }
        });
    }

    /// <summary>横スクロールバーが重なっていた最終候補の右下を一覧全体からクリックし、元のパスを一回確定して一覧が閉じることを確認します。</summary>
    [TestMethod]
    public void InstallDestination_ClickCommitsTargetCandidate()
    {
        WithEditor([CandidateA, LongCandidate], string.Empty, (_, popup, _, _, completed) =>
        {
            ListBox list = WPFUtil.FindVisualChild<ListBox>(popup.Child);
            var lastRow = (ListBoxItem)list.ItemContainerGenerator.ContainerFromIndex(list.Items.Count - 1);
            Point bottom = lastRow.TranslatePoint(new Point(0, lastRow.ActualHeight), list);
            var hit = list.InputHitTest(new Point(list.ActualWidth - 2, bottom.Y - 2)) as UIElement;
            Assert.IsNotNull(hit);
            ScrollBar? bar = hit as ScrollBar ?? WPFUtil.FindVisualParent<ScrollBar>(hit);
            hit.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Left)
            { RoutedEvent = Mouse.PreviewMouseDownEvent });
            Assert.IsFalse(popup.IsOpen, $"最終行をクリックした後も一覧が開いています。入力先={hit.GetType().Name}, スクロールバー={bar?.Orientation}, 確定通知={completed.Count}件");
            AssertCommitted(completed, LongCandidate);
        });
    }

    private static double NaturalWidth(TextBlock label)
    {
        // 同じ表示要素を使い、配置先のフォント・DPI・文字の丸めを含めて比較する。
        Size allocated = label.RenderSize;
        label.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        double width = label.DesiredSize.Width;
        label.Measure(allocated);
        return width;
    }

    /// <summary>編集可能な候補セルだけが、修飾なしの最初のクリックで押した行だけを選び候補一覧を開きます。修飾クリック・候補なし・別列・編集不可では従来の選択と再クリック編集を保ちます。</summary>
    /// <remarks>実ヒット・選択・編集欄・Popupの接続が対象のため、実Windowで確認します。</remarks>
    [TestMethod]
    public void InstallDestination_FirstPlainClickOpensCandidatesOnlyForCandidateCells()
    {
        TestUiDispatcherHost.RunWindowTest(scope =>
        {
            using IDisposable culture = TestCultureScope.UseJapaneseCulture();
            LibraryChartRow Row(string destination, params string[] candidates) => LibraryChartRow.FromChartFile(
                ChartFileProjection.WithPackageState(ChartTestValues.Empty(), destination, string.Empty, string.Empty, candidates, []));
            var rows = new List<object> { Row(string.Empty, CandidateA, CandidateB), Row(CandidateB, CandidateA, CandidateB), Row(string.Empty) };
            var settings = new CustomTableColumnSettings();
            settings.InstallDst.Visibility = Visibility.Visible;
            settings.InstallDst.Width = 200;
            bool editable = true;
            CustomTableColumn destination = CustomTableColumnFactory.CreateMainColumns(settings, _ => editable).Single(column => column.Id == "InstallDst");
            var other = new CustomTableColumn("Other", "Other", new CustomTableColumnSettings.ColumnLayout { Width = 100, Visibility = Visibility.Visible },
                fallbackOrder: 99, sortMemberPath: null, alignment: TextAlignment.Left, textSelector: _ => "value", editPropertyName: "Other");
            var table = new CustomTableView { Width = 340d, Height = 130d, HeaderHeight = 0d, RowHeight = 40d, Columns = [destination, other], ItemsSource = rows };
            Popup popup = TrackEditPopup(scope, table);
            scope.ShowAndWaitForContentRendered(new Window { Width = 360d, Height = 170d, Content = table });
            var ended = new List<CustomTableCellEditEndedEventArgs>();
            EventHandler<CustomTableCellEditEndedEventArgs> onEnded = (_, args) => ended.Add(args);
            table.CellEditEnded += onEnded;
            try
            {
                Assert.AreEqual(0, table.GetSelectedRowsSnapshot().Count);
                Click(0, destination);
                Assert.AreEqual(string.Empty, EditBox(table)?.Text);
                Assert.IsTrue(popup.IsOpen);
                CollectionAssert.AreEqual(new[] { CandidateA, CandidateB }, ((ListBox)((Border)popup.Child).Child).Items.Cast<string>().ToArray());

                table.HandleEditFocusDeparture(focusWithinEditControls: false);
                Assert.AreEqual(1, ended.Count);
                Click(1, destination);
                Assert.AreEqual(CandidateB, EditBox(table)?.Text);
                Assert.IsTrue(popup.IsOpen);

                Close();
                table.SelectRowsByPredicate(_ => true);
                Assert.AreEqual(3, table.GetSelectedRowsSnapshot().Count);
                Click(0, destination);
                Assert.IsNotNull(EditBox(table));
                Assert.AreSame(rows[0], table.GetSelectedRowsSnapshot().Cast<object>().Single());

                foreach (ModifierKeys modifier in new[] { ModifierKeys.Control, ModifierKeys.Shift, ModifierKeys.Alt })
                {
                    Close();
                    table.SelectRowsByPredicate(row => ReferenceEquals(row, rows[1]));
                    Click(0, destination, modifier);
                    Assert.IsNull(EditBox(table), modifier.ToString());
                    if (modifier != ModifierKeys.Alt) { Assert.AreEqual(2, table.GetSelectedRowsSnapshot().Count, modifier.ToString()); }
                }

                foreach ((int row, CustomTableColumn column) in new[] { (2, destination), (0, other) })
                {
                    Close();
                    Click(row, column);
                    Assert.IsNull(EditBox(table), column.Id);
                    Click(row, column);
                    Assert.IsNotNull(EditBox(table), column.Id);
                    Assert.IsFalse(popup.IsOpen);
                }

                Close();
                editable = false;
                Click(1, destination);
                Assert.IsNull(EditBox(table));
            }
            finally
            {
                Close();
                table.CellEditEnded -= onEnded;
                table.ItemsSource = null;
            }

            void Click(int row, CustomTableColumn column, ModifierKeys modifiers = ModifierKeys.None)
            {
                Assert.IsNull(EditBox(table), "操作前に編集欄はありません。");
                Assert.IsFalse(popup.IsOpen);
                var point = new Point(column == destination ? 50d : 250d, (row * 40d) + 20d);
                CustomTableHitTestResult hit = table.HitTestTable(point);
                Assert.AreSame(rows[row], hit.Row);
                Assert.AreSame(column, hit.Column);
                table.HandleCellMouseDown(hit, MouseButton.Left, modifiers, 1, point);
                TestUiDispatcherHost.ProcessQueuedPresentation();
            }

            void Close()
            {
                while (EditBox(table) != null) { Assert.IsTrue(table.HandleKeyDown(Key.Escape, ModifierKeys.None)); }
            }
        });
    }

    /// <summary>候補数と空/手入力の各条件で編集内部のフォーカス移動は確定せず、外へ出た場合だけ現在入力を確定することを確認し、候補への移動で意図せず保存する誤りを検出します。</summary>
    [TestMethod]
    [DataRow(1, "")]
    [DataRow(2, "")]
    [DataRow(2, @"C:\BMS\Manual")]
    public void InstallDestination_LeavingEditCommitsCurrentInput(int candidateCount, string input)
    {
        WithEditor(candidateCount, input, (table, _, completed) =>
        {
            table.HandleEditFocusDeparture(focusWithinEditControls: true);
            Assert.AreEqual(0, completed.Count);
            table.HandleEditFocusDeparture(focusWithinEditControls: false);
            AssertCommitted(completed, input);
        });
    }

    /// <summary>入力変更後の最初のEscapeは候補だけ閉じ、次のEscapeは一回の取消で編集を閉じることを確認し、候補を閉じる操作で入力を保存する誤りを検出します。</summary>
    [TestMethod]
    public void InstallDestination_EscapeClosesCandidatesThenCancelsEdit()
    {
        WithEditor(2, CandidateA, (table, editor, completed) =>
        {
            editor.Text = @"C:\BMS\Manual";
            Assert.IsTrue(table.HandleKeyDown(Key.Escape, ModifierKeys.None));
            Assert.AreEqual(0, completed.Count);
            Assert.IsTrue(table.HandleKeyDown(Key.Escape, ModifierKeys.None));
            Assert.AreEqual(1, completed.Count);
            Assert.IsFalse(completed[0].Commit);
            Assert.AreEqual(@"C:\BMS\Manual", completed[0].Text);
        });
    }

    /// <summary>候補を選択していてもTabは手入力の実パスを一回確定することを確認し、フォーカス移動で未確定の候補選択を採用する誤りを検出します。</summary>
    [TestMethod]
    public void InstallDestination_TabCommitsInputEvenWhenCandidateIsSelected()
    {
        WithEditor(2, @"C:\BMS\Manual", (table, _, completed) =>
        {
            Assert.IsTrue(table.HandleKeyDown(Key.Down, ModifierKeys.None));
            Assert.IsTrue(table.HandleKeyDown(Key.Tab, ModifierKeys.None));
            AssertCommitted(completed, @"C:\BMS\Manual");
        });
    }

    /// <summary>左右移動先へのF2/文字入力がそのセルを編集し、編集中の左右が状態を変えず、確定通知後に最新の表示値を使うことを確認します。</summary>
    /// <remarks>文字入力のルーティング、実TextBoxの生成と編集終端の接続を既存のWindow寿命で確認し、スクロール条件の組合せはNavigationTestsへ分担します。</remarks>
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void HorizontalNavigation_EditStartsAtDestinationAndEditingKeepsArrowKeys(bool typeToEdit)
    {
        TestUiDispatcherHost.RunWindowTest(scope =>
        {
            string displayedText = "original";
            var target = new CustomTableColumn("target", "target", new CustomTableColumnSettings.ColumnLayout { Width = 320 }, 2,
                string.Empty, TextAlignment.Left, _ => displayedText, editPropertyName: "target");
            var table = new CustomTableView
            {
                Width = 200d,
                Height = 90d,
                Columns =
                [
                    new CustomTableColumn("first", "first", new CustomTableColumnSettings.ColumnLayout { Width = 100 }, 0,
                        string.Empty, TextAlignment.Left, _ => "first"),
                    new CustomTableColumn("middle", "middle", new CustomTableColumnSettings.ColumnLayout { Width = 120 }, 1,
                        string.Empty, TextAlignment.Left, _ => "middle"),
                    target
                ],
                ItemsSource = new object[] { new() },
                SelectedIndex = 0
            };
            var popup = (Popup)(typeof(CustomTableView).GetField("editSuggestionPopup", BindingFlags.Instance | BindingFlags.NonPublic)?.GetValue(table)
                ?? throw new InvalidOperationException("候補Popupが見つかりません。"));
            scope.TrackPopup(popup);
            scope.ShowAndWaitForContentRendered(new Window { Width = 240d, Height = 140d, Content = table });
            var completed = new List<CustomTableCellEditEndedEventArgs>();
            table.CellEditEnded += (_, args) =>
            {
                completed.Add(args);
                if (args.Commit) { displayedText = args.Text; }
            };
            for (int i = 0; i < 3; i++)
            {
                Assert.IsTrue(table.HandleKeyDown(Key.Right, ModifierKeys.None));
            }
            Assert.IsTrue(table.IsCurrentCell(0, target));
            Assert.AreEqual(220d, table.HorizontalOffset);
            Assert.AreEqual("original", table.GetCellValue(table.ItemsSource[0], target, out _).Text);
            try
            {
                if (typeToEdit)
                {
                    var composition = new TextComposition(InputManager.Current, table, "入力");
                    var args = new TextCompositionEventArgs(Keyboard.PrimaryDevice, composition)
                    {
                        RoutedEvent = TextCompositionManager.PreviewTextInputEvent,
                        Source = table
                    };
                    table.RaiseEvent(args);
                    Assert.IsTrue(args.Handled);
                }
                else
                {
                    Assert.IsTrue(table.HandleKeyDown(Key.F2, ModifierKeys.None));
                }
                TestUiDispatcherHost.ProcessQueuedPresentation();
                TextBox editor = table.Children.OfType<Canvas>().SelectMany(canvas => canvas.Children.OfType<TextBox>()).Single();
                string expectedText = typeToEdit ? "入力" : "original";
                Assert.AreEqual(expectedText, editor.Text);
                foreach (Key key in new[] { Key.Left, Key.Right })
                {
                    Assert.IsFalse(table.HandleKeyDown(key, ModifierKeys.None));
                    Assert.IsTrue(table.IsCurrentCell(0, target));
                    Assert.AreEqual(expectedText, editor.Text);
                    Assert.AreEqual(220d, table.HorizontalOffset);
                    Assert.AreEqual(0, completed.Count);
                }
                Assert.IsTrue(table.HandleKeyDown(Key.Return, ModifierKeys.None));
                Assert.AreEqual(1, completed.Count);
                Assert.IsTrue(completed[0].Commit);
                Assert.AreEqual("target", completed[0].EditPropertyName);
                Assert.AreSame(target, completed[0].Hit.Column);
                Assert.AreEqual(expectedText, completed[0].Text);
                Assert.AreEqual(expectedText, table.GetCellValue(table.ItemsSource[0], target, out _).Text,
                    "編集完了通知で更新した値を同じ表へ反映し、編集前のセル値を使いません。");
            }
            finally
            {
                table.HandleKeyDown(Key.Escape, ModifierKeys.None);
                table.ItemsSource = null;
            }
        });
    }

    /// <summary>左A→右Bの通常セル入力後にF2または文字入力でBの操作列を編集し、開始/確定イベントと実TextBoxが同じ対象を使うことを確認し、編集時だけの行補正や旧列編集を検出します。</summary>
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void RightClick_EditStartsAtClickedRowAndColumn(bool typeToEdit)
    {
        TestUiDispatcherHost.RunWindowTest(scope =>
        {
            object[] rows = [new(), new()];
            var first = new CustomTableColumn("first", "first", new CustomTableColumnSettings.ColumnLayout { Width = 100 }, 0,
                string.Empty, TextAlignment.Left, _ => "A-first", editPropertyName: "first");
            var target = new CustomTableColumn("target", "target", new CustomTableColumnSettings.ColumnLayout { Width = 100 }, 1,
                string.Empty, TextAlignment.Left, row => ReferenceEquals(row, rows[1]) ? "B-target" : "A-target", editPropertyName: "target");
            var table = new CustomTableView
            {
                Width = 220d,
                Height = 110d,
                HeaderHeight = 20d,
                RowHeight = 30d,
                Columns = [first, target],
                ItemsSource = rows
            };
            // 候補Popupの所有登録に限って既存の参照取得を使い、入力到達や現在セルを反射で作りません。
            var popup = (Popup)(typeof(CustomTableView).GetField("editSuggestionPopup", BindingFlags.Instance | BindingFlags.NonPublic)?.GetValue(table)
                ?? throw new InvalidOperationException("候補Popupが見つかりません。"));
            scope.TrackPopup(popup);
            var beginning = new List<CustomTableCellEditBeginningEventArgs>();
            var completed = new List<CustomTableCellEditEndedEventArgs>();
            EventHandler<CustomTableCellEditBeginningEventArgs> onBeginning = (_, args) => beginning.Add(args);
            EventHandler<CustomTableCellEditEndedEventArgs> onEnded = (_, args) => completed.Add(args);
            table.CellEditBeginning += onBeginning;
            table.CellEditEnded += onEnded;
            try
            {
                scope.ShowAndWaitForContentRendered(new Window { Width = 260d, Height = 160d, Content = table });
                var leftPoint = new Point(50d, 35d);
                var rightPoint = new Point(150d, 65d);
                CustomTableHitTestResult left = table.HitTestTable(leftPoint);
                CustomTableHitTestResult right = table.HitTestTable(rightPoint);
                Assert.AreSame(rows[0], left.Row);
                Assert.AreSame(first, left.Column);
                Assert.AreSame(rows[1], right.Row);
                Assert.AreSame(target, right.Column);
                Assert.IsTrue(table.HandleCellMouseDown(left, MouseButton.Left, ModifierKeys.None, 1, leftPoint));
                Assert.IsTrue(table.HandleCellMouseDown(right, MouseButton.Right, ModifierKeys.None, 1, rightPoint));
                if (typeToEdit)
                {
                    var composition = new TextComposition(InputManager.Current, table, "入力");
                    var args = new TextCompositionEventArgs(Keyboard.PrimaryDevice, composition)
                    {
                        RoutedEvent = TextCompositionManager.PreviewTextInputEvent,
                        Source = table
                    };
                    table.RaiseEvent(args);
                    Assert.IsTrue(args.Handled);
                }
                else { Assert.IsTrue(table.HandleKeyDown(Key.F2, ModifierKeys.None)); }
                TestUiDispatcherHost.ProcessQueuedPresentation();
                TextBox editor = table.Children.OfType<Canvas>().SelectMany(canvas => canvas.Children.OfType<TextBox>()).Single();
                string expectedText = typeToEdit ? "入力" : "B-target";
                Assert.AreEqual(expectedText, editor.Text);
                Assert.AreEqual(1, beginning.Count);
                Assert.AreSame(rows[1], beginning[0].Row);
                Assert.AreEqual(1, beginning[0].RowIndex);
                Assert.AreSame(target, beginning[0].Column);
                Assert.AreEqual("target", beginning[0].EditPropertyName);
                Assert.AreEqual(0, completed.Count);
                Assert.IsTrue(table.HandleKeyDown(Key.Return, ModifierKeys.None));
                Assert.AreEqual(1, completed.Count);
                Assert.IsTrue(completed[0].Commit);
                Assert.AreSame(rows[1], completed[0].Row);
                Assert.AreEqual(1, completed[0].RowIndex);
                Assert.AreSame(target, completed[0].Column);
                Assert.AreEqual("target", completed[0].EditPropertyName);
                Assert.AreEqual(expectedText, completed[0].Text);
            }
            finally
            {
                table.HandleKeyDown(Key.Escape, ModifierKeys.None);
                table.CellEditBeginning -= onBeginning;
                table.CellEditEnded -= onEnded;
                table.ItemsSource = null;
            }
        });
    }

    private const string CandidateA = @"C:\BMS\A";
    private const string CandidateB = @"C:\BMS\B";
    private const string CandidateWithLineBreaks = "C:\\BMS\\A\u0085B\u2028C\u2029末尾";
    private static readonly string LongCandidate = CandidateWithLineBreaks + string.Concat(Enumerable.Repeat(@"\Long_directory_name", 120));

    private static void WithEditor(int candidateCount, string initial, Action<CustomTableView, TextBox, List<CustomTableCellEditEndedEventArgs>> action)
        => WithEditor(new[] { CandidateA, CandidateB }.Take(candidateCount).ToArray(), initial,
            (_, _, table, editor, completed) => action(table, editor, completed));

    private static void WithEditor(string[] suggestions, string initial,
        Action<TestWindowPresentationScope, Popup, CustomTableView, TextBox, List<CustomTableCellEditEndedEventArgs>> action)
    {
        TestUiDispatcherHost.RunWindowTest(scope =>
        {
            using IDisposable culture = TestCultureScope.UseJapaneseCulture();
            ChartFile chart = ChartFileProjection.WithPackageState(
                (ChartTestValues.Empty()), initial, string.Empty, string.Empty, suggestions, []);
            var row = LibraryChartRow.FromChartFile(chart);
            var settings = new CustomTableColumnSettings();
            settings.InstallDst.Visibility = Visibility.Visible;
            settings.InstallDst.Width = 250;
            CustomTableColumn column = CustomTableColumnFactory.CreateMainColumns(settings).Single(item => item.Id == "InstallDst");
            var table = new CustomTableView
            {
                Width = 300d,
                Height = 90d,
                HeaderHeight = 0d,
                RowHeight = 60d,
                Columns = [column],
                ItemsSource = new List<object> { row }
            };
            Popup popup = TrackEditPopup(scope, table);
            ((FrameworkElement)popup.Child).Resources.MergedDictionaries.Add(new ResourceDictionary
            {
                Source = new Uri("/BeMusicSeeker;component/Themes/Simple Styles.xaml", UriKind.Relative)
            });
            scope.ShowAndWaitForContentRendered(new Window { Width = 320d, Height = 130d, Content = table });
            var completed = new List<CustomTableCellEditEndedEventArgs>();
            table.CellEditEnded += (_, args) => completed.Add(args);
            Assert.IsTrue(table.HandleKeyDown(Key.Down, ModifierKeys.None));
            Assert.IsTrue(table.HandleKeyDown(Key.F2, ModifierKeys.None));
            TextBox editor = table.Children.OfType<Canvas>().SelectMany(canvas => canvas.Children.OfType<TextBox>()).Single();
            TestUiDispatcherHost.ProcessQueuedPresentation();
            action(scope, popup, table, editor, completed);
            Assert.AreEqual(0, table.Children.OfType<Canvas>().SelectMany(canvas => canvas.Children.OfType<TextBox>()).Count());
            CollectionAssert.AreEqual(suggestions, row.Chart.InstallDestinationSuggestions.ToArray());
        });
    }

    private static void AssertCommitted(List<CustomTableCellEditEndedEventArgs> completed, string input)
    {
        Assert.AreEqual(1, completed.Count);
        Assert.IsTrue(completed[0].Commit);
        Assert.AreEqual("instl_dst", completed[0].EditPropertyName);
        Assert.AreEqual(input, completed[0].Text);
    }

}
