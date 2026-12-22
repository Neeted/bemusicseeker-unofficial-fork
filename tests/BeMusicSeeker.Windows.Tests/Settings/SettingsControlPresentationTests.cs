using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using BeMusicSeeker.Models;
using BeMusicSeeker.TestSupport.Wpf;
using BeMusicSeeker.ViewModels;
using BeMusicSeeker.Views;
using BeMusicSeeker.Views.Settings;
using BeMusicSeeker.Views.Settings.Pages;

namespace BeMusicSeeker.Tests;

/// <remarks>実 hit-test、Automation、template の表示と共有テーマ切替は native Window が必要です。共有 Application の辞書を退避・復元するため非並列です。</remarks>
[TestClass]
[TestCategory("Windows.Settings")]
[DoNotParallelize]
public sealed class SettingsControlPresentationTests
{
    /// <summary>実 navigation を Automation と named 項目で選択し、単一選択・ページと見出しの配送・カテゴリ切替でのスクロール復帰と本文末尾到達・固定見出し/操作の不動を確認します。</summary>
    /// <remarks>
    /// 実際に選んだ縦タブ一つで、共通のキーボードフォーカス枠が表示できることも確認します。
    /// 見出しは、ウィンドウの peer の木でちょうど一つのコントロール要素として公開され、Name が選択中のタブ項目の Name に追随することも確認します。
    /// テンプレート内の素の TextBlock のようにコントロールビューから消える見出しや、Name が最初のタブ名のまま変わらない見出しを検出します。
    /// 外部の UI Automation クライアントからのコントロールビュー検索は Desktop E2E の [SC-16] が分担します。
    /// </remarks>
    [TestMethod]
    public void SettingsWindow_NavigationAutomationSelectionSynchronizesPageAndResetsScroll()
    {
        TestUiDispatcherHost.RunWindowTest(windowTest =>
        {
            MainWindowViewModel viewModel = MainWindowViewModelTestFactory.Create();
            using BeMusicSeeker.ViewModels.SettingsDialogViewModel settingsLifetime = viewModel.SettingDialog;
            var window = new SettingsWindow(UndeclaredDialogs.Create())
            {
                DataContext = viewModel.SettingDialog,
                Width = 820,
                Height = 600
            };
            try
            {
                windowTest.ShowAndWaitForContentRendered(window);
                TabControl navigation = SettingsTabs.Navigation(window);
                ScrollViewer scroller = SettingsTabs.Body(window);
                TextBlock header = SettingsTabs.Header(window);
                SettingsPageHost pageHost = SettingsTabs.PageHost(window);
                Assert.IsInstanceOfType<GeneralSettingsPage>(pageHost.Content);

                foreach (TabItem item in navigation.Items)
                {
                    Assert.IsFalse(
                        string.IsNullOrWhiteSpace(AutomationProperties.GetName(item)),
                        "Every settings category must expose a localized automation name.");
                }

                AutomationPeer navigationPeer = UIElementAutomationPeer.CreatePeerForElement(navigation);
                AssertHeaderNamesSelectedCategory(window, navigation, "初期選択");
                TabNavigationAssert.AssertSingleRequiredSelection(navigation, () => [navigation.SelectedItem, header.Text, pageHost.Content, scroller.VerticalOffset]);
                AutomationPeer playbackPeer = navigationPeer.GetChildren()
                    .Single(peer => peer.GetAutomationId() == "SettingsCategoryPlayback");
                var playbackSelection = (ISelectionItemProvider)playbackPeer.GetPattern(PatternInterface.SelectionItem);
                Assert.IsNotNull(playbackSelection);
                playbackSelection.Select();
                TestUiDispatcherHost.ProcessQueuedPresentation();
                Assert.AreSame(window.FindName("navigationPlayback"), navigation.SelectedItem);
                Assert.IsInstanceOfType<PlaybackSettingsPage>(pageHost.Content);
                Assert.AreEqual(((TabItem)navigation.SelectedItem).Header, header.Text);
                Assert.IsTrue(playbackSelection.IsSelected);
                FocusVisualAssert.AssertKeyboardFocusRing((TabItem)navigation.SelectedItem);
                AssertHeaderNamesSelectedCategory(window, navigation, "Automation の Select の後");

                navigation.SelectedItem = window.FindName("navigationAppearance");
                TestUiDispatcherHost.ProcessQueuedPresentation();
                Assert.IsInstanceOfType<AppearanceSettingsPage>(pageHost.Content);
                Assert.AreEqual(((TabItem)navigation.SelectedItem).Header, header.Text);
                AssertHeaderNamesSelectedCategory(window, navigation, "名前付きの選択の後");

                navigation.SelectedItem = window.FindName("navigationGeneral");
                var selectedPage = (FrameworkElement)pageHost.Content;
                selectedPage.Height = 1200;
                window.UpdateLayout();
                Assert.IsTrue(scroller.ScrollableHeight > 0, "The shell body must expose overflow through its shared scroller.");
                var footer = (FrameworkElement)window.FindName("settingsFooter");
                Rect headerBeforeScroll = header.TransformToAncestor(window).TransformBounds(new Rect(header.RenderSize));
                Rect footerBeforeScroll = footer.TransformToAncestor(window).TransformBounds(new Rect(footer.RenderSize));
                scroller.ScrollToEnd();
                TestUiDispatcherHost.ProcessQueuedPresentation();
                Assert.IsTrue(scroller.VerticalOffset > 0, "The body scroller must accept a non-zero page offset.");
                Assert.AreEqual(headerBeforeScroll, header.TransformToAncestor(window).TransformBounds(new Rect(header.RenderSize)), "本文scrollで見出しを動かさない。");
                Assert.AreEqual(footerBeforeScroll, footer.TransformToAncestor(window).TransformBounds(new Rect(footer.RenderSize)), "本文scrollで操作を動かさない。");
                var presenter = (ScrollContentPresenter)scroller.Template.FindName("PART_ScrollContentPresenter", scroller);
                Rect pageEnd = selectedPage.TransformToAncestor(presenter).TransformBounds(new Rect(selectedPage.RenderSize));
                Assert.AreEqual(presenter.ActualHeight, pageEnd.Bottom, 0.25d, "本文末尾まで到達する。");

                // 選択中のタブを選択から外す要求を送っても、選択・見出し・ページ・本文の位置は変わらない。
                double offsetBeforeRemove = scroller.VerticalOffset;
                TabNavigationAssert.AssertSingleRequiredSelection(navigation, () => [navigation.SelectedItem, header.Text, pageHost.Content, scroller.VerticalOffset]);
                Assert.AreEqual(offsetBeforeRemove, scroller.VerticalOffset, "選択を外す要求で本文の位置を戻さない。");

                // ページ内の一覧の選択が上がってきても、タブの処理（ページの切替・本文を先頭へ戻す）は起きない。
                var innerList = new ListBox { ItemsSource = new[] { "first", "second" }, Height = 60 };
                FindDescendants<Panel>(selectedPage).First().Children.Add(innerList);
                window.UpdateLayout();
                scroller.ScrollToEnd();
                TestUiDispatcherHost.ProcessQueuedPresentation();
                double offsetBeforeInner = scroller.VerticalOffset;
                Assert.IsTrue(offsetBeforeInner > 0);
                object tabBeforeInner = navigation.SelectedItem;
                innerList.SelectedIndex = 1;
                TestUiDispatcherHost.ProcessQueuedPresentation();
                Assert.AreEqual(offsetBeforeInner, scroller.VerticalOffset, "ページ内の選択で本文を先頭へ戻さない。");
                Assert.AreSame(tabBeforeInner, navigation.SelectedItem);
                Assert.AreSame(selectedPage, pageHost.Content);

                // 各カテゴリの本文は、同じ一つの ScrollViewer に入る。
                foreach (TabItem item in navigation.Items)
                {
                    bool changed = !ReferenceEquals(navigation.SelectedItem, item);
                    navigation.SelectedItem = item;
                    TestUiDispatcherHost.ProcessQueuedPresentation();
                    Assert.AreSame(scroller, SettingsTabs.FindVisualAncestor<ScrollViewer>((DependencyObject)pageHost.Content), item.Name);
                    if (changed)
                    {
                        Assert.AreEqual(0d, scroller.VerticalOffset, "Changing categories must reset the shared body scroller.");
                    }

                    scroller.ScrollToEnd();
                    TestUiDispatcherHost.ProcessQueuedPresentation();
                }
            }
            finally
            {
                if (window.IsVisible)
                {
                    window.CloseForOwnerShutdown();
                }
            }
        });
    }

    /// <summary>通常版と省スペース版の非編集の全幅と編集型の入力部・矢印を hit-test し、文字編集と幅変更を跨いで入力先・popup 幅追従が失われる誤りを検出します。</summary>
    /// <remarks>
    /// 開閉矢印の寸法も両方の幅で確認します。省スペース版は枠の内側と文字の間、文字と矢印の間、矢印と枠の内側の間がいずれも6 DIP、
    /// 通常版は従来どおり右端30 DIPの欄の中央に矢印を置きます。矢印の中心も開閉の入力先に届くことを確認します。
    /// </remarks>
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void SettingsComboBox_HitTestingPreservesWholeSurfaceAndEditableTextRoutes(bool compact)
    {
        TestUiDispatcherHost.RunWindowTest(windowTest =>
        {
            Window? window = null;
            try
            {
                Grid host = CreateSettingsControlHost();
                var panel = new StackPanel { Width = 300 };
                var selectionCombo = new ComboBox
                {
                    ItemsSource = new[] { "First", "Second" },
                    SelectedIndex = 0,
                    Width = 300
                };
                var editableCombo = new ComboBox
                {
                    ItemsSource = new[] { "First", "Second" },
                    IsEditable = true,
                    Text = "First",
                    Width = 300,
                    Margin = new Thickness(0, 8, 0, 0)
                };
                if (compact)
                {
                    selectionCombo.Style = (Style)host.FindResource("App.Canonical.CompactComboBoxStyle");
                    editableCombo.Style = selectionCombo.Style;
                }
                panel.Children.Add(selectionCombo);
                panel.Children.Add(editableCombo);
                host.Children.Add(panel);
                window = new Window
                {
                    Content = host,
                    Width = 360,
                    Height = 160
                };
                windowTest.ShowAndWaitForContentRendered(window);

                selectionCombo.ApplyTemplate();
                editableCombo.ApplyTemplate();
                var selectionToggle = (ToggleButton)selectionCombo.Template.FindName("DropDownToggle", selectionCombo);
                var editableToggle = (ToggleButton)editableCombo.Template.FindName("DropDownToggle", editableCombo);
                var editor = (TextBox)editableCombo.Template.FindName("PART_EditableTextBox", editableCombo);
                AssertDropDownArrowSpacing(selectionCombo, compact);
                AssertDropDownArrowSpacing(editableCombo, compact);
                AssertArrowCenterRoutesToToggle(selectionCombo, selectionToggle);
                AssertArrowCenterRoutesToToggle(editableCombo, editableToggle);

                foreach (double x in new[] { 6d, selectionCombo.ActualWidth / 2d, selectionCombo.ActualWidth - 6d })
                {
                    IInputElement hit = selectionCombo.InputHitTest(new Point(x, selectionCombo.ActualHeight / 2d));
                    Assert.IsTrue(IsVisualDescendantOf(hit as DependencyObject, selectionToggle),
                        $"The noneditable ComboBox hit at x={x} did not route to the full-span dropdown toggle.");
                }

                IInputElement editableTextHit = editableCombo.InputHitTest(new Point(12, editableCombo.ActualHeight / 2d));
                IInputElement editableArrowHit = editableCombo.InputHitTest(new Point(editableCombo.ActualWidth - 6d, editableCombo.ActualHeight / 2d));
                Assert.IsTrue(IsVisualDescendantOf(editableTextHit as DependencyObject, editor));
                Assert.IsTrue(IsVisualDescendantOf(editableArrowHit as DependencyObject, editableToggle));

                editableCombo.Text = "FirstZ";
                TestUiDispatcherHost.ProcessQueuedPresentation();
                Assert.AreEqual("FirstZ", editor.Text);

                selectionCombo.Width = 240;
                editableCombo.Width = 268;
                TestUiDispatcherHost.ProcessQueuedPresentation();
                Assert.AreEqual("FirstZ", editableCombo.Text);
                Assert.AreEqual("FirstZ", editor.Text);
                AssertDropDownArrowSpacing(selectionCombo, compact);
                AssertDropDownArrowSpacing(editableCombo, compact);
                AssertArrowCenterRoutesToToggle(selectionCombo, selectionToggle);
                AssertArrowCenterRoutesToToggle(editableCombo, editableToggle);
            }
            finally
            {
                window?.Close();
            }
        });
    }

    /// <summary>通常／省スペースのButtonと縦横Sliderで寸法と意味色・一回の命令・目盛・標準変更コマンドを確認し、共通のフォーカス枠の欠落、フォーカス条件の描画の再導入、同じ部品のテーマ追従漏れを検出します。</summary>
    /// <remarks>実テンプレート、寸法と動的資源の接続を観測するためWPFを使い、OSのフォーカス取得自体は合否にしません。テーマ辞書は非並列の表示scopeで復元します。</remarks>
    [TestMethod]
    public void CanonicalControls_CompactVariantsSharePresentationAndPreserveSliderInput()
    {
        TestUiDispatcherHost.RunWindowTest(scope =>
        {
            Application application = Application.Current;
            ResourceDictionary[] previous = application.Resources.MergedDictionaries.ToArray();
            Window? window = null;
            try
            {
                AppThemeService.ApplyTheme(AppThemeService.Light);
                Grid host = CreateSettingsControlHost(useApplicationTheme: true);
                var controls = new WrapPanel();
                var button = new Button { Content = "通常", VerticalAlignment = VerticalAlignment.Center, Style = (Style)host.FindResource("App.Canonical.ButtonStyle") };
                var compactButton = new Button { Content = "省スペース", VerticalAlignment = VerticalAlignment.Center, Style = (Style)host.FindResource("App.Canonical.CompactButtonStyle") };
                int invocationCount = 0;
                var invoked = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                var command = new RoutedCommand();
                compactButton.CommandBindings.Add(new CommandBinding(command,
                    (_, _) => { invocationCount++; invoked.SetResult(); }, (_, args) => args.CanExecute = true));
                compactButton.Command = command;
                controls.Children.Add(button);
                controls.Children.Add(compactButton);
                var textBox = new TextBox { Text = "Ag", Width = 80, VerticalAlignment = VerticalAlignment.Center, Style = (Style)host.FindResource("App.Canonical.TextBoxStyle") };
                var compactTextBox = new TextBox { Text = "Ag", Width = 80, VerticalAlignment = VerticalAlignment.Center, Style = (Style)host.FindResource("App.Canonical.CompactTextBoxStyle") };
                var compactComboBox = new ComboBox
                {
                    ItemsSource = new[] { "Ag" },
                    SelectedIndex = 0,
                    Width = 80,
                    VerticalAlignment = VerticalAlignment.Center,
                    Style = (Style)host.FindResource("App.Canonical.CompactComboBoxStyle")
                };
                controls.Children.Add(textBox);
                controls.Children.Add(compactTextBox);
                var comboBox = new ComboBox
                {
                    ItemsSource = new[] { "Ag" },
                    SelectedIndex = 0,
                    Width = 80,
                    VerticalAlignment = VerticalAlignment.Center,
                    Style = (Style)host.FindResource("App.Canonical.ComboBoxStyle")
                };
                controls.Children.Add(compactComboBox);
                controls.Children.Add(comboBox);
                var sliders = new List<Slider>();
                foreach (bool compact in new[] { false, true })
                {
                    foreach (Orientation orientation in new[] { Orientation.Horizontal, Orientation.Vertical })
                    {
                        var slider = new Slider
                        {
                            Style = (Style)host.FindResource(compact ? "App.Canonical.CompactSliderStyle" : "App.Canonical.SliderStyle"),
                            Orientation = orientation,
                            Width = orientation == Orientation.Horizontal ? 180 : 40,
                            Height = orientation == Orientation.Horizontal ? 40 : 180,
                            Minimum = 0,
                            Maximum = 10,
                            Value = 5,
                            SmallChange = 1,
                            LargeChange = 3,
                            TickFrequency = 1,
                            IsSnapToTickEnabled = true
                        };
                        controls.Children.Add(slider);
                        sliders.Add(slider);
                    }
                }
                host.Children.Add(controls);
                window = new Window { Content = host, Width = 500, Height = 300 };
                scope.ShowAndWaitForContentRendered(window);
                Assert.AreSame(button.Template, compactButton.Template);
                Assert.AreEqual(button.FontSize, compactButton.FontSize);
                Assert.IsTrue(compactButton.ActualHeight < button.ActualHeight);
                // B1: 省スペースTextBoxは通常版とテンプレート・文字サイズ・意味色・入力状態の枠を共有し、高さだけが低い。
                Assert.AreSame(textBox.Template, compactTextBox.Template);
                Assert.AreEqual(textBox.FontSize, compactTextBox.FontSize);
                Assert.IsNull(compactTextBox.FocusVisualStyle);
                Assert.IsNull(textBox.FocusVisualStyle);
                Assert.IsTrue(compactTextBox.ActualHeight < textBox.ActualHeight, $"{compactTextBox.ActualHeight} vs {textBox.ActualHeight}; min {compactTextBox.MinHeight} vs {textBox.MinHeight}");
                // B2: 同じ文字条件で省スペースComboBoxと同じ高さ（1物理画素以内）。
                double pixel = VisualTreeHelper.GetDpi(compactTextBox).DpiScaleY;
                Assert.AreEqual(compactComboBox.ActualHeight, compactTextBox.ActualHeight, 1d / pixel);
                // 省スペースComboBoxは矢印まわりの余白を添付プロパティで変え、テンプレートと文字サイズは通常版と共有する。
                Assert.AreSame(comboBox.Template, compactComboBox.Template);
                Assert.AreEqual(comboBox.FontSize, compactComboBox.FontSize);
                var buttonPeer = new ButtonAutomationPeer(compactButton);
                ((IInvokeProvider)buttonPeer.GetPattern(PatternInterface.Invoke)).Invoke();
                TestUiDispatcherHost.AwaitTaskOnDispatcher(invoked.Task, "compact-button-invoke");
                Assert.AreEqual(1, invocationCount);
                foreach (Orientation orientation in new[] { Orientation.Horizontal, Orientation.Vertical })
                {
                    Slider normal = sliders.First(slider => slider.Orientation == orientation);
                    Slider compact = sliders.Last(slider => slider.Orientation == orientation);
                    var normalTrack = (Track)normal.Template.FindName("PART_Track", normal);
                    var compactTrack = (Track)compact.Template.FindName("PART_Track", compact);
                    Ellipse? normalThumb = FindDescendant<System.Windows.Shapes.Ellipse>(normalTrack.Thumb);
                    Ellipse? compactThumb = FindDescendant<System.Windows.Shapes.Ellipse>(compactTrack.Thumb);
                    Assert.IsNotNull(normalThumb);
                    Assert.IsNotNull(compactThumb);
                    Assert.IsTrue(compactThumb.ActualWidth < normalThumb.ActualWidth);
                    Assert.AreSame(normalTrack.Thumb.Template, compactTrack.Thumb.Template);
                }
                foreach (Slider slider in sliders)
                {
                    FocusVisualAssert.AssertKeyboardFocusRing(slider);
                    Assert.IsTrue(slider.Focusable && slider.IsTabStop);
                    // focusを条件とする専用描画が両方向のテンプレートへ戻っていないことを確認します。
                    FocusVisualAssert.AssertNoFocusConditionedTriggers(slider);
                    foreach (bool reversed in new[] { false, true })
                    {
                        slider.IsDirectionReversed = reversed;
                        var track = (Track)slider.Template.FindName("PART_Track", slider);
                        Assert.AreEqual(reversed, track.IsDirectionReversed);
                        Assert.AreEqual(slider.Orientation, track.Orientation);
                    }
                    foreach (TickPlacement placement in Enum.GetValues<TickPlacement>())
                    {
                        slider.TickPlacement = placement;
                        int expected = placement == TickPlacement.None ? 0 : placement == TickPlacement.Both ? 2 : 1;
                        Assert.AreEqual(expected, FindDescendants<TickBar>(slider).Count(tick => tick.Visibility == Visibility.Visible));
                    }
                    Slider.IncreaseSmall.Execute(null, slider);
                    Assert.AreEqual(6d, slider.Value);
                    Slider.DecreaseSmall.Execute(null, slider);
                    Assert.AreEqual(5d, slider.Value);
                    Slider.IncreaseLarge.Execute(null, slider);
                    Assert.AreEqual(8d, slider.Value);
                    Slider.DecreaseLarge.Execute(null, slider);
                    Assert.AreEqual(5d, slider.Value);
                    Slider.MinimizeValue.Execute(null, slider);
                    Assert.AreEqual(0d, slider.Value);
                    Slider.MaximizeValue.Execute(null, slider);
                    Assert.AreEqual(10d, slider.Value);
                }
                foreach (string theme in new[] { AppThemeService.Light, AppThemeService.Dark, AppThemeService.Light })
                {
                    AppThemeService.ApplyTheme(theme);
                    TestUiDispatcherHost.ProcessQueuedPresentation();
                    AssertBrushColor(host, "App.ControlBackgroundBrush", compactButton.Background);
                    AssertBrushColor(host, "App.BorderBrush", compactButton.BorderBrush);
                    AssertBrushColor(host, "App.ControlBackgroundBrush", compactTextBox.Background);
                    AssertBrushColor(host, "App.TextBrush", compactTextBox.Foreground);
                    foreach (Slider slider in sliders)
                    {
                        var track = (Track)slider.Template.FindName("PART_Track", slider);
                        Ellipse? thumb = FindDescendant<System.Windows.Shapes.Ellipse>(track.Thumb);
                        Assert.IsNotNull(thumb);
                        AssertBrushColor(host, "App.AccentBrush", thumb.Fill);
                        AssertBrushColor(host, "App.AccentBrush", (Brush)track.DecreaseRepeatButton.Tag);
                        AssertBrushColor(host, "App.BorderBrush", (Brush)track.IncreaseRepeatButton.Tag);
                        foreach (TickBar tick in FindDescendants<TickBar>(slider))
                        {
                            AssertBrushColor(host, "App.SliderTickBrush", tick.Fill);
                        }
                    }
                }
                foreach (Slider slider in sliders)
                {
                    slider.IsEnabled = false;
                    Assert.IsTrue(slider.Opacity < 1);
                    var track = (Track)slider.Template.FindName("PART_Track", slider);
                    Ellipse? thumb = FindDescendant<System.Windows.Shapes.Ellipse>(track.Thumb);
                    Assert.IsNotNull(thumb);
                    AssertBrushColor(host, "App.DisabledTextBrush", thumb.Fill);
                }
            }
            finally
            {
                window?.Close();
                application.Resources.MergedDictionaries.Clear();
                foreach (ResourceDictionary dictionary in previous) { application.Resources.MergedDictionaries.Add(dictionary); }
            }
        });
    }

    /// <summary>共通スタイルの実部品で、キーボード用のフォーカス枠が明・暗・明のテーマで直角の二重線として内側に描かれ、入力欄は入力状態の枠だけを保つことを確認します。</summary>
    /// <remarks>
    /// OSのフォーカス取得や最後の入力機器は合否にせず、実効のFocusVisualStyleの描画と、スタイル・テンプレートのトリガーを観測するためWPFを使います。
    /// 枠を一律に無効化する実装、フォーカスを条件とする専用描画、入力欄の入力状態の枠の欠落を検出します。
    /// </remarks>
    [TestMethod]
    public void CanonicalFocusVisuals_DrawSquareInsetRingForKeyboardTargetsAndKeepInputBorders()
    {
        TestUiDispatcherHost.RunWindowTest(scope =>
        {
            Application application = Application.Current;
            ResourceDictionary[] previous = application.Resources.MergedDictionaries.ToArray();
            Window? window = null;
            try
            {
                AppThemeService.ApplyTheme(AppThemeService.Light);
                Grid host = CreateSettingsControlHost(useApplicationTheme: true);
                Style Find(string key) => (Style)host.FindResource(key);
                var panel = new StackPanel { Margin = new Thickness(8) };
                var ringTargets = new List<Control>();
                foreach (string key in new[]
                {
                    "App.Canonical.ButtonStyle", "App.Canonical.PrimaryButtonStyle", "App.Canonical.CompactButtonStyle",
                    "App.Canonical.QuietButtonStyle", "App.Canonical.DangerButtonStyle", "App.Canonical.IconButtonStyle"
                })
                {
                    ringTargets.Add(new Button { Content = key, Style = Find(key), Margin = new Thickness(2), Width = 200 });
                }

                ringTargets.Add(new CheckBox { Content = "check", Style = Find("App.Canonical.CheckBoxStyle"), Width = 200 });
                ringTargets.Add(new RadioButton { Content = "radio", Style = Find("App.Canonical.RadioButtonStyle"), Width = 200 });
                ringTargets.Add(new ComboBox
                {
                    ItemsSource = new[] { "A", "B" },
                    SelectedIndex = 0,
                    Width = 200,
                    Style = Find("App.Canonical.ComboBoxStyle")
                });
                var listBox = new ListBox
                {
                    ItemsSource = new[] { "one", "two" },
                    Width = 200,
                    Height = 80,
                    Style = Find("App.Canonical.ListBoxStyle")
                };
                ringTargets.Add(new ToggleButton { Content = "header", Style = Find("App.Canonical.ExpanderHeaderToggleStyle"), Width = 200 });
                foreach (bool compact in new[] { false, true })
                {
                    foreach (Orientation orientation in new[] { Orientation.Horizontal, Orientation.Vertical })
                    {
                        ringTargets.Add(new Slider
                        {
                            Style = Find(compact ? "App.Canonical.CompactSliderStyle" : "App.Canonical.SliderStyle"),
                            Orientation = orientation,
                            Width = orientation == Orientation.Horizontal ? 180 : 40,
                            Height = orientation == Orientation.Horizontal ? 40 : 100
                        });
                    }
                }

                var textBox = new TextBox { Text = "text", Width = 200, Style = Find("App.Canonical.TextBoxStyle") };
                var compactTextBox = new TextBox { Text = "text", Width = 200, Style = Find("App.Canonical.CompactTextBoxStyle") };
                var datePicker = new DatePicker { Width = 200, Style = Find("App.Canonical.DatePickerStyle") };
                var editableCombo = new ComboBox
                {
                    ItemsSource = new[] { "A", "B" },
                    IsEditable = true,
                    Width = 200,
                    Style = Find("App.Canonical.ComboBoxStyle")
                };
                var comboBoxItem = new ComboBoxItem { Content = "item", Style = Find("App.Canonical.ComboBoxItemStyle"), Width = 200 };
                foreach (Control control in ringTargets) { panel.Children.Add(control); }
                panel.Children.Add(listBox);
                panel.Children.Add(textBox);
                panel.Children.Add(compactTextBox);
                panel.Children.Add(datePicker);
                panel.Children.Add(editableCombo);
                panel.Children.Add(comboBoxItem);
                host.Children.Add(panel);
                window = new Window { Content = host, Width = 360, Height = 900, ShowInTaskbar = false };
                scope.ShowAndWaitForContentRendered(window);
                window.UpdateLayout();
                ListBoxItem? listBoxItem = FindDescendant<ListBoxItem>(listBox);
                Assert.IsNotNull(listBoxItem);
                ringTargets.Add(listBoxItem);

                foreach (string theme in new[] { AppThemeService.Light, AppThemeService.Dark, AppThemeService.Light })
                {
                    AppThemeService.ApplyTheme(theme);
                    TestUiDispatcherHost.ProcessQueuedPresentation();
                    window.UpdateLayout();
                    foreach (Control control in ringTargets)
                    {
                        FocusVisualAssert.AssertKeyboardFocusRing(control);
                        FocusVisualAssert.AssertNoFocusConditionedTriggers(control);
                    }

                    foreach (Control input in new Control[] { textBox, compactTextBox, datePicker, editableCombo })
                    {
                        FocusVisualAssert.AssertInputFocusBorderRoute(input);
                        FocusVisualAssert.AssertNoFocusConditionedTriggers(input, allowInputFocusWithin: true);
                    }

                    // 候補と一覧本体は枠を持たず、強調表示と選択項目の枠で示す。
                    FocusVisualAssert.AssertNoFocusConditionedTriggers(comboBoxItem);
                    FocusVisualAssert.AssertNoFocusConditionedTriggers(listBox);
                }
            }
            finally
            {
                window?.Close();
                application.Resources.MergedDictionaries.Clear();
                foreach (ResourceDictionary dictionary in previous) { application.Resources.MergedDictionaries.Add(dictionary); }
            }
        });
    }

    private static readonly string[] WheelSliderStyleKeys =
        ["App.Canonical.SliderStyle", "App.Canonical.CompactSliderStyle", "SettingsSliderStyle"];

    private static Slider CreateWheelSlider(Grid host, string styleKey, Orientation orientation, bool reversed)
        => new()
        {
            Style = (Style)host.FindResource(styleKey),
            Orientation = orientation,
            IsDirectionReversed = reversed,
            Width = orientation == Orientation.Horizontal ? 180 : 40,
            Height = orientation == Orientation.Horizontal ? 40 : 180,
            Minimum = 0,
            Maximum = 10,
            Value = 5,
            // SmallChangeが目盛間隔の倍数でない場合も、目盛への吸着を含め方向キーと同じ結果になることを見る。
            SmallChange = 0.7,
            LargeChange = 3,
            TickFrequency = 0.5,
            IsSnapToTickEnabled = true
        };

    private static void RaiseArrowKey(Slider slider, Key key)
        => slider.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(slider)!, 0, key)
        { RoutedEvent = Keyboard.KeyDownEvent });

    /// <summary>
    /// 通常・省スペース・設定の暗黙スタイルの縦横・反転Sliderで、フォーカス中のホイール1回が同条件の別Sliderへの↑/↓キーと同じ値になることを確認します（A1/A2）。
    /// ホイールの大きさによる段数の変化、反転での向きの取り違え、目盛吸着の無視を検出します。
    /// </summary>
    /// <remarks>OSのフォーカス取得は合否にせず、入口へ「フォーカスあり」を明示して渡します。</remarks>
    [TestMethod]
    public void SliderWheel_FocusedStepEqualsArrowKeyForEverySharedStyle()
    {
        TestUiDispatcherHost.RunWindowTest(scope =>
        {
            Application application = Application.Current;
            ResourceDictionary[] previous = application.Resources.MergedDictionaries.ToArray();
            Window? window = null;
            try
            {
                AppThemeService.ApplyTheme(AppThemeService.Light);
                Grid host = CreateSettingsControlHost(useApplicationTheme: true);
                var panel = new WrapPanel();
                var cases = new List<(Slider Wheel, Slider Key, int Delta, bool Up)>();
                foreach (string styleKey in WheelSliderStyleKeys)
                {
                    foreach (Orientation orientation in new[] { Orientation.Horizontal, Orientation.Vertical })
                    {
                        foreach (bool reversed in new[] { false, true })
                        {
                            foreach (int delta in new[] { 40, 120, 240 })
                            {
                                foreach (bool up in new[] { true, false })
                                {
                                    Slider wheel = CreateWheelSlider(host, styleKey, orientation, reversed);
                                    Slider key = CreateWheelSlider(host, styleKey, orientation, reversed);
                                    panel.Children.Add(wheel);
                                    panel.Children.Add(key);
                                    cases.Add((wheel, key, up ? delta : -delta, up));
                                }
                            }
                        }
                    }
                }

                host.Children.Add(panel);
                window = new Window { Content = host, Width = 500, Height = 300, ShowInTaskbar = false };
                scope.ShowAndWaitForContentRendered(window);
                foreach ((Slider wheel, Slider key, int delta, bool up) in cases)
                {
                    // 各スタイルから添付ビヘイビアが実際に有効化されていること（Setterの削除や継承の切断を検出する）。
                    Assert.IsTrue(SliderWheelBehavior.GetIsEnabled(wheel), "共通スタイルがホイール動作を有効にしていません。");
                    bool handled = SliderWheelBehavior.Step(wheel, delta, hasKeyboardFocus: true);
                    RaiseArrowKey(key, up ? Key.Up : Key.Down);
                    Assert.IsTrue(handled);
                    Assert.AreNotEqual(5d, key.Value, "比較元のキー操作が値を動かしていません。");
                    Assert.AreEqual(key.Value, wheel.Value, $"{wheel.Orientation} reversed={wheel.IsDirectionReversed} delta={delta}");
                }
            }
            finally
            {
                window?.Close();
                application.Resources.MergedDictionaries.Clear();
                foreach (ResourceDictionary dictionary in previous) { application.Resources.MergedDictionaries.Add(dictionary); }
            }
        });
    }

    /// <summary>
    /// フォーカス中は端で値が動かなくても処理済みにし（A3）、無効なSliderは値を変えず（A5）、フォーカスがないSliderは値を変えず処理済みにしないことを確認します。
    /// </summary>
    [TestMethod]
    public void SliderWheel_ConsumesAtEdgeAndLeavesDisabledOrUnfocusedAlone()
    {
        TestUiDispatcherHost.RunWindowTest(scope =>
        {
            Application application = Application.Current;
            ResourceDictionary[] previous = application.Resources.MergedDictionaries.ToArray();
            Window? window = null;
            try
            {
                AppThemeService.ApplyTheme(AppThemeService.Light);
                Grid host = CreateSettingsControlHost(useApplicationTheme: true);
                Slider edge = CreateWheelSlider(host, "App.Canonical.SliderStyle", Orientation.Horizontal, false);
                Slider disabled = CreateWheelSlider(host, "App.Canonical.SliderStyle", Orientation.Horizontal, false);
                disabled.IsEnabled = false;
                Slider unfocused = CreateWheelSlider(host, "App.Canonical.SliderStyle", Orientation.Horizontal, false);
                var panel = new StackPanel();
                panel.Children.Add(edge);
                panel.Children.Add(disabled);
                panel.Children.Add(unfocused);
                host.Children.Add(panel);
                window = new Window { Content = host, Width = 500, Height = 300, ShowInTaskbar = false };
                scope.ShowAndWaitForContentRendered(window);

                int completed = 0;
                edge.AddHandler(SliderWheelBehavior.StepCompletedEvent, new RoutedEventHandler((_, _) => completed++));
                edge.Value = edge.Maximum;
                Assert.IsTrue(SliderWheelBehavior.Step(edge, 120, hasKeyboardFocus: true));
                Assert.AreEqual(edge.Maximum, edge.Value);
                edge.Value = edge.Minimum;
                Assert.IsTrue(SliderWheelBehavior.Step(edge, -120, hasKeyboardFocus: true));
                Assert.AreEqual(edge.Minimum, edge.Value);
                Assert.AreEqual(0, completed, "値が動かない端では確定を通知しません。");
                Assert.IsTrue(SliderWheelBehavior.Step(edge, 120, hasKeyboardFocus: true));
                Assert.AreEqual(1, completed);

                Assert.IsFalse(SliderWheelBehavior.Step(disabled, 120, hasKeyboardFocus: true));
                Assert.AreEqual(5d, disabled.Value);
                Assert.IsFalse(SliderWheelBehavior.Step(unfocused, 120, hasKeyboardFocus: false));
                Assert.AreEqual(5d, unfocused.Value);
            }
            finally
            {
                window?.Close();
                application.Resources.MergedDictionaries.Clear();
                foreach (ResourceDictionary dictionary in previous) { application.Resources.MergedDictionaries.Add(dictionary); }
            }
        });
    }

    /// <summary>
    /// フォーカスがないSliderへの実ホイールイベントが、値を変えず処理済みにもならず、親のScrollViewerをスクロールさせることを確認します（A4）。
    /// 共通スタイルが添付する実ハンドラーの経路（Previewと通常段）で、無条件に処理済みにして親のスクロールを奪う誤りを検出します。
    /// </summary>
    [TestMethod]
    public void SliderWheel_WithoutFocusPassesWheelToParentScroll()
    {
        TestUiDispatcherHost.RunWindowTest(scope =>
        {
            Application application = Application.Current;
            ResourceDictionary[] previous = application.Resources.MergedDictionaries.ToArray();
            Window? window = null;
            try
            {
                AppThemeService.ApplyTheme(AppThemeService.Light);
                Grid host = CreateSettingsControlHost(useApplicationTheme: true);
                Slider slider = CreateWheelSlider(host, "App.Canonical.SliderStyle", Orientation.Horizontal, false);
                var content = new StackPanel();
                content.Children.Add(slider);
                content.Children.Add(new Border { Height = 600 });
                var scroll = new ScrollViewer { Content = content, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
                host.Children.Add(scroll);
                window = new Window { Content = host, Width = 400, Height = 200, ShowInTaskbar = false };
                scope.ShowAndWaitForContentRendered(window);
                Assert.IsTrue(scroll.ScrollableHeight > 0);
                Assert.IsFalse(slider.IsKeyboardFocused);

                var preview = new MouseWheelEventArgs(Mouse.PrimaryDevice, Environment.TickCount, -120)
                { RoutedEvent = Mouse.PreviewMouseWheelEvent, Source = slider };
                slider.RaiseEvent(preview);
                Assert.IsFalse(preview.Handled);
                var bubble = new MouseWheelEventArgs(Mouse.PrimaryDevice, Environment.TickCount, -120)
                { RoutedEvent = Mouse.MouseWheelEvent, Source = slider };
                slider.RaiseEvent(bubble);
                Assert.AreEqual(5d, slider.Value);
                scroll.UpdateLayout();
                Assert.IsTrue(scroll.VerticalOffset > 0, "親のスクロールへ渡ります。");
            }
            finally
            {
                window?.Close();
                application.Resources.MergedDictionaries.Clear();
                foreach (ResourceDictionary dictionary in previous) { application.Resources.MergedDictionaries.Add(dictionary); }
            }
        });
    }

    /// <summary>外側の暗黙 style を置いた実 control で共通 template を採用し、縦横の行・ページ scroll、選択、無効拒否、Expander 開閉とテーマ表示、有限高さの配分を確認します。</summary>
    [TestMethod]
    public void SettingsControlDictionary_OverridesOuterImplicitStylesAndMaterializesClosedRoutes()
    {
        TestUiDispatcherHost.RunWindowTest(windowTest =>
        {
            const string sentinel = "OuterImplicitStyleSentinel";
            Application application = Application.Current;
            Assert.IsNotNull(application);
            ResourceDictionary[] previousDictionaries = application.Resources.MergedDictionaries.ToArray();
            Type[] sentinelTypes =
            [
                typeof(ScrollViewer),
                typeof(ScrollBar),
                typeof(ComboBoxItem),
                typeof(ListBox),
                typeof(ListBoxItem),
                typeof(Expander)
            ];
            var previousResources = new Dictionary<Type, object>();
            foreach (Type type in sentinelTypes)
            {
                if (application.Resources.Contains(type))
                {
                    previousResources[type] = application.Resources[type];
                }

                var sentinelStyle = new Style(type);
                sentinelStyle.Setters.Add(new Setter(FrameworkElement.TagProperty, sentinel));
                application.Resources[type] = sentinelStyle;
            }

            Window? window = null;
            Window? sectionWindow = null;
            try
            {
                AppThemeService.ApplyTheme(AppThemeService.Light);
                Grid host = CreateSettingsControlHost(useApplicationTheme: true);
                var comboBoxItemStyle = (Style)host.Resources["SettingsComboBoxItemStyle"];
                var listBoxStyle = (Style)host.Resources["SettingsListBoxStyle"];
                var listBoxItemStyle = (Style)host.Resources["SettingsListBoxItemStyle"];
                var expanderStyle = (Style)host.Resources["SettingsExpanderStyle"];
                var canonicalComboBoxItemStyle = (Style)host.FindResource("App.Canonical.ComboBoxItemStyle");
                var canonicalListBoxStyle = (Style)host.FindResource("App.Canonical.ListBoxStyle");
                var canonicalListBoxItemStyle = (Style)host.FindResource("App.Canonical.ListBoxItemStyle");
                var canonicalExpanderStyle = (Style)host.FindResource("App.Canonical.ExpanderStyle");
                AssertEffectiveTemplateRole(comboBoxItemStyle, canonicalComboBoxItemStyle, nameof(ComboBoxItem));
                AssertEffectiveTemplateRole(listBoxStyle, canonicalListBoxStyle, nameof(ListBox));
                AssertEffectiveTemplateRole(listBoxItemStyle, canonicalListBoxItemStyle, nameof(ListBoxItem));
                AssertEffectiveTemplateRole(expanderStyle, canonicalExpanderStyle, nameof(Expander));

                Grid sectionHost = CreateSettingsControlHost();
                var constrainedContent = new Border
                {
                    MinHeight = 32,
                    Child = new TextBlock { Text = "Constrained section content" }
                };
                var constrainedSection = new SettingsSection
                {
                    Header = "Constrained section",
                    Description = "Its content must receive the finite host's remaining height.",
                    Content = constrainedContent
                };
                var constrainedContainer = new Grid { Height = 220 };
                constrainedContainer.Children.Add(constrainedSection);

                var naturalContent = new Border
                {
                    MinHeight = 32,
                    Child = new TextBlock { Text = "Natural section content" }
                };
                var naturalSection = new SettingsSection
                {
                    Header = "Natural section",
                    Description = "An auto-sized host must retain natural desired height.",
                    Content = naturalContent
                };
                var sectionPanel = new StackPanel();
                sectionPanel.Children.Add(constrainedContainer);
                sectionPanel.Children.Add(naturalSection);
                sectionHost.Children.Add(sectionPanel);
                sectionWindow = new Window
                {
                    Content = sectionHost,
                    Width = 420,
                    Height = 420
                };
                windowTest.ShowAndWaitForContentRendered(sectionWindow);
                sectionWindow.UpdateLayout();

                Assert.IsTrue(
                    constrainedContent.ActualHeight > naturalContent.ActualHeight + 50d,
                    "A SettingsSection in a finite-height host must allocate its remaining height to content.");
                Assert.IsTrue(
                    naturalContent.ActualHeight <= naturalContent.DesiredSize.Height + 0.5d,
                    "An auto-sized SettingsSection must leave content at its natural desired height.");
                Assert.IsTrue(
                    naturalSection.ActualHeight < constrainedSection.ActualHeight - 50d,
                    "An auto-sized SettingsSection must not inherit artificial blank height from constrained hosts.");

                var pageScroller = new ScrollViewer
                {
                    Content = new Border { Width = 800, Height = 800 },
                    Width = 180,
                    Height = 100,
                    HorizontalScrollBarVisibility = ScrollBarVisibility.Visible,
                    VerticalScrollBarVisibility = ScrollBarVisibility.Visible
                };
                var textBox = new TextBox
                {
                    Text = new string('x', 240),
                    Width = 140,
                    Height = 48,
                    TextWrapping = TextWrapping.NoWrap,
                    HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
                    VerticalScrollBarVisibility = ScrollBarVisibility.Auto
                };
                var comboBox = new ComboBox
                {
                    ItemsSource = new[] { "First", "Second" }
                        .Concat(Enumerable.Range(2, 10).Select(index => $"Combo item {index}"))
                        .ToArray(),
                    SelectedIndex = 0,
                    MaxDropDownHeight = 64
                };
                var listBox = new ListBox
                {
                    ItemsSource = new[] { "First", "Second" }
                        .Concat(Enumerable.Range(2, 10).Select(index => $"List item {index}"))
                        .ToArray(),
                    SelectedIndex = 1,
                    Height = 64
                };
                var expander = new Expander { Header = "Details", Content = new TextBlock { Text = "Content" } };
                var slider = new Slider { Minimum = 0, Maximum = 10, TickFrequency = 1, TickPlacement = TickPlacement.TopLeft, Width = 180 };
                var panel = new StackPanel();
                panel.Children.Add(pageScroller);
                panel.Children.Add(textBox);
                panel.Children.Add(comboBox);
                panel.Children.Add(listBox);
                panel.Children.Add(expander);
                panel.Children.Add(slider);
                host.Children.Add(panel);

                window = new Window
                {
                    Content = host,
                    Width = 420,
                    Height = 520
                };
                windowTest.ShowAndWaitForContentRendered(window);

                AssertEffectiveTemplateRole(listBox.Style, canonicalListBoxStyle, nameof(ListBox));
                AssertEffectiveTemplateRole(listBox.ItemContainerStyle, canonicalListBoxItemStyle, nameof(ListBoxItem));
                AssertEffectiveTemplateRole(comboBox.ItemContainerStyle, canonicalComboBoxItemStyle, nameof(ComboBoxItem));
                AssertEffectiveTemplateRole(expander.Style, canonicalExpanderStyle, nameof(Expander));
                foreach (FrameworkElement element in new FrameworkElement[] { pageScroller, comboBox, listBox, expander })
                {
                    Assert.AreNotEqual(sentinel, element.Tag, element.GetType().Name);
                }

                pageScroller.ApplyTemplate();
                var verticalScrollBar = (ScrollBar)pageScroller.Template.FindName("PART_VerticalScrollBar", pageScroller);
                Assert.IsNotNull(verticalScrollBar);
                Assert.IsNotNull(pageScroller.Template.FindName("PART_ScrollContentPresenter", pageScroller));
                Assert.AreNotEqual(sentinel, verticalScrollBar.Tag);
                verticalScrollBar.ApplyTemplate();
                Assert.IsNotNull(verticalScrollBar.Template.FindName("PART_Track", verticalScrollBar));
                var horizontalScrollBar = (ScrollBar)pageScroller.Template.FindName("PART_HorizontalScrollBar", pageScroller);
                Assert.IsNotNull(horizontalScrollBar);
                Assert.AreEqual(Orientation.Vertical, verticalScrollBar.Orientation);
                Assert.AreEqual(Orientation.Horizontal, horizontalScrollBar.Orientation);
                Assert.AreEqual(pageScroller.ViewportHeight, verticalScrollBar.ViewportSize, 0.01d);
                Assert.AreEqual(pageScroller.ViewportWidth, horizontalScrollBar.ViewportSize, 0.01d);
                Assert.AreEqual(pageScroller.ScrollableHeight, verticalScrollBar.Maximum, 0.01d);
                Assert.AreEqual(pageScroller.ScrollableWidth, horizontalScrollBar.Maximum, 0.01d);
                horizontalScrollBar.ApplyTemplate();
                var horizontalTrack = (Track)horizontalScrollBar.Template.FindName("PART_Track", horizontalScrollBar);
                Assert.IsNotNull(horizontalTrack);
                Assert.AreEqual(Orientation.Horizontal, horizontalTrack.Orientation);
                var scrollPeer = new ScrollViewerAutomationPeer(pageScroller);
                var scrollProvider = (IScrollProvider)scrollPeer.GetPattern(PatternInterface.Scroll);
                Assert.IsNotNull(scrollProvider);
                Assert.IsTrue(scrollProvider.VerticallyScrollable);
                Assert.IsTrue(scrollProvider.HorizontallyScrollable);
                Assert.IsFalse(pageScroller.CanContentScroll);
                double initialOffset = pageScroller.VerticalOffset;
                double initialHorizontalOffset = pageScroller.HorizontalOffset;
                scrollProvider.Scroll(ScrollAmount.NoAmount, ScrollAmount.SmallIncrement);
                TestUiDispatcherHost.ProcessQueuedPresentation();
                Assert.IsTrue(pageScroller.VerticalOffset > initialOffset);
                Assert.AreEqual(pageScroller.VerticalOffset, verticalScrollBar.Value, 0.01d);
                scrollProvider.Scroll(ScrollAmount.SmallIncrement, ScrollAmount.NoAmount);
                TestUiDispatcherHost.ProcessQueuedPresentation();
                Assert.IsTrue(pageScroller.HorizontalOffset > initialHorizontalOffset);
                Assert.AreEqual(pageScroller.HorizontalOffset, horizontalScrollBar.Value, 0.01d);
                AssertMaterializedScrollViewerConsumer(
                    pageScroller,
                    Orientation.Horizontal,
                    "Representative ScrollViewer horizontal content");
                verticalScrollBar.IsEnabled = false;
                TestUiDispatcherHost.ProcessQueuedPresentation();
                verticalScrollBar.ApplyTemplate();
                Assert.IsTrue(((FrameworkElement)verticalScrollBar.Template.FindName("ScrollBarRoot", verticalScrollBar)).Opacity < 1d);

                textBox.ApplyTemplate();
                var textContentHost = (ScrollViewer)textBox.Template.FindName("PART_ContentHost", textBox);
                Assert.IsNotNull(textContentHost);
                Assert.AreNotEqual(sentinel, textContentHost.Tag);
                AssertMaterializedScrollViewerConsumer(textContentHost, Orientation.Horizontal, "TextBox content host");

                comboBox.ApplyTemplate();
                Assert.IsInstanceOfType<Popup>(comboBox.Template.FindName("PART_Popup", comboBox));

                listBox.ApplyTemplate();
                ScrollViewer? listScroller = FindDescendant<ScrollViewer>(listBox);
                Assert.IsNotNull(listScroller);
                Assert.AreNotEqual(sentinel, listScroller!.Tag);
                AssertMaterializedScrollViewerConsumer(listScroller!, Orientation.Vertical, "ListBox content");
                Assert.AreEqual(1, listBox.SelectedIndex);
                var firstListItem = (ListBoxItem)listBox.ItemContainerGenerator.ContainerFromIndex(0);
                var secondListItem = (ListBoxItem)listBox.ItemContainerGenerator.ContainerFromIndex(1);
                Assert.IsNotNull(firstListItem);
                Assert.IsNotNull(secondListItem);
                AssertEffectiveTemplateRole(firstListItem.Style, canonicalListBoxItemStyle, nameof(ListBoxItem));
                AssertEffectiveTemplateRole(secondListItem.Style, canonicalListBoxItemStyle, nameof(ListBoxItem));
                Assert.AreNotEqual(sentinel, secondListItem.Tag);
                Assert.IsTrue(secondListItem.IsSelected);
                secondListItem.ApplyTemplate();
                var selectedListChrome = (Border)secondListItem.Template.FindName("ItemChrome", secondListItem);
                AssertBrushColor(host, "App.ControlSelectedBrush", selectedListChrome.Background);

                var listPeer = new ListBoxAutomationPeer(listBox);
                var selectionProvider = (ISelectionProvider)listPeer.GetPattern(PatternInterface.Selection);
                Assert.IsNotNull(selectionProvider);
                Assert.IsFalse(selectionProvider.CanSelectMultiple);
                Assert.AreEqual(1, selectionProvider.GetSelection().Length);
                AutomationPeer firstListItemPeer = listPeer.GetChildren().Single(peer => peer.GetName() == "First");
                var selectionItemProvider = (ISelectionItemProvider)firstListItemPeer.GetPattern(PatternInterface.SelectionItem);
                Assert.IsNotNull(selectionItemProvider);
                Assert.IsFalse(selectionItemProvider.IsSelected);
                selectionItemProvider.Select();
                TestUiDispatcherHost.ProcessQueuedPresentation();
                Assert.AreEqual(0, listBox.SelectedIndex);
                Assert.IsTrue(firstListItem.IsSelected);
                Assert.IsFalse(secondListItem.IsSelected);
                Assert.IsTrue(selectionItemProvider.IsSelected);

                expander.ApplyTemplate();
                var headerSite = (ToggleButton)expander.Template.FindName("HeaderSite", expander);
                Assert.IsNotNull(headerSite);
                headerSite.IsChecked = true;
                window.Dispatcher.Invoke(DispatcherPriority.DataBind, new Action(() => { }));
                Assert.IsTrue(expander.IsExpanded);
                var expanderPeer = new ExpanderAutomationPeer(expander);
                var expanderProvider = (IExpandCollapseProvider)expanderPeer.GetPattern(PatternInterface.ExpandCollapse);
                Assert.IsNotNull(expanderProvider);
                Assert.AreEqual(ExpandCollapseState.Expanded, expanderProvider.ExpandCollapseState);
                expanderProvider.Collapse();
                TestUiDispatcherHost.ProcessQueuedPresentation();
                Assert.IsFalse(expander.IsExpanded);
                Assert.IsFalse(headerSite.IsChecked);
                Assert.IsFalse(((UIElement)expander.Content).IsVisible);
                Assert.AreEqual(ExpandCollapseState.Collapsed, expanderProvider.ExpandCollapseState);
                expanderProvider.Expand();
                TestUiDispatcherHost.ProcessQueuedPresentation();
                Assert.IsTrue(expander.IsExpanded);
                Assert.IsTrue(headerSite.IsChecked);
                Assert.IsTrue(((UIElement)expander.Content).IsVisible);

                foreach (string theme in new[] { AppThemeService.Light, AppThemeService.Dark, AppThemeService.Light })
                {
                    AppThemeService.ApplyTheme(theme);
                    TestUiDispatcherHost.ProcessQueuedPresentation();
                    foreach (bool expanded in new[] { false, true })
                    {
                        expander.IsExpanded = expanded;
                        TestUiDispatcherHost.ProcessQueuedPresentation();
                        window.UpdateLayout();
                        Assert.AreEqual(expanded, headerSite.IsChecked);
                        Assert.AreEqual(expanded, ((UIElement)expander.Content).IsVisible);
                        AssertExpanderHeaderPalette(headerSite, "App.TextBrush");

                        expander.IsEnabled = false;
                        TestUiDispatcherHost.ProcessQueuedPresentation();
                        window.UpdateLayout();
                        AssertExpanderHeaderPalette(headerSite, "App.DisabledTextBrush");
                        expander.IsEnabled = true;
                        TestUiDispatcherHost.ProcessQueuedPresentation();
                        window.UpdateLayout();
                        AssertExpanderHeaderPalette(headerSite, "App.TextBrush");
                    }
                }

                slider.ApplyTemplate();
                var topTickBar = (TickBar)slider.Template.FindName("TopTickBar", slider);
                var bottomTickBar = (TickBar)slider.Template.FindName("BottomTickBar", slider);
                Assert.AreEqual(Visibility.Visible, topTickBar.Visibility);
                Assert.AreEqual(Visibility.Collapsed, bottomTickBar.Visibility);
                Assert.IsNotNull(slider.Template.FindName("PART_Track", slider));
                AssertBrushColor(host, "App.SliderTickBrush", topTickBar.Fill);
                slider.TickPlacement = TickPlacement.Both;
                window.Dispatcher.Invoke(DispatcherPriority.DataBind, new Action(() => { }));
                Assert.AreEqual(Visibility.Visible, topTickBar.Visibility);
                Assert.AreEqual(Visibility.Visible, bottomTickBar.Visibility);

                object focusBrush = host.TryFindResource("App.AccentFocusRingBrush");
                Assert.IsInstanceOfType<SolidColorBrush>(focusBrush);
                Color focusColor = ((SolidColorBrush)focusBrush).Color;
                foreach (string accentState in new[] { "App.AccentBrush", "App.AccentHoverBrush", "App.AccentPressedBrush" })
                {
                    Color stateColor = ((SolidColorBrush)host.TryFindResource(accentState)).Color;
                    Assert.IsTrue(ContrastRatio(focusColor, stateColor) >= 3d, accentState);
                }

            }
            finally
            {
                try
                {
                    sectionWindow?.Close();
                    window?.Close();
                }
                finally
                {
                    application.Resources.MergedDictionaries.Clear();
                    foreach (ResourceDictionary dictionary in previousDictionaries)
                    {
                        application.Resources.MergedDictionaries.Add(dictionary);
                    }

                    foreach (Type type in sentinelTypes)
                    {
                        application.Resources.Remove(type);
                        if (previousResources.TryGetValue(type, out object? previous))
                        {
                            application.Resources[type] = previous;
                        }
                    }
                }
            }
        });
    }

    private static IEnumerable<T> FindDescendants<T>(DependencyObject root)
        where T : DependencyObject
    {
        var pending = new Stack<DependencyObject>();
        var visited = new HashSet<DependencyObject>();
        pending.Push(root);
        while (pending.Count > 0)
        {
            DependencyObject current = pending.Pop();
            if (!visited.Add(current))
            {
                continue;
            }
            if (current is T typedCurrent)
            {
                yield return typedCurrent;
            }

            if (current is Visual || current is System.Windows.Media.Media3D.Visual3D)
            {
                for (int index = 0; index < VisualTreeHelper.GetChildrenCount(current); index++)
                {
                    pending.Push(VisualTreeHelper.GetChild(current, index));
                }
            }
            foreach (object logicalChild in LogicalTreeHelper.GetChildren(current))
            {
                if (logicalChild is DependencyObject dependencyObject)
                {
                    pending.Push(dependencyObject);
                }
            }
        }
    }

    private static Grid CreateSettingsControlHost(bool useApplicationTheme = false)
    {
        var host = new Grid();
        if (!useApplicationTheme)
        {
            host.Resources.MergedDictionaries.Add(new ResourceDictionary
            {
                Source = new Uri("/BeMusicSeeker;component/Themes/Light.xaml", UriKind.RelativeOrAbsolute)
            });
        }
        host.Resources.MergedDictionaries.Add(new ResourceDictionary
        {
            Source = new Uri("/BeMusicSeeker;component/Views/Settings/SettingsControls.xaml", UriKind.RelativeOrAbsolute)
        });
        return host;
    }

    private static T? FindDescendant<T>(DependencyObject? root) where T : DependencyObject
    {
        if (root == null)
        {
            return null;
        }

        var pending = new Stack<DependencyObject>();
        var visited = new HashSet<DependencyObject>();
        pending.Push(root);
        while (pending.Count > 0)
        {
            DependencyObject current = pending.Pop();
            if (!visited.Add(current))
            {
                continue;
            }

            if (current is T match)
            {
                return match;
            }

            if (current is Visual or System.Windows.Media.Media3D.Visual3D)
            {
                for (int index = 0; index < VisualTreeHelper.GetChildrenCount(current); index++)
                {
                    pending.Push(VisualTreeHelper.GetChild(current, index));
                }
            }

            foreach (object child in LogicalTreeHelper.GetChildren(current))
            {
                if (child is DependencyObject dependencyObject)
                {
                    pending.Push(dependencyObject);
                }
            }
        }

        return null;
    }

    private static bool IsVisualDescendantOf(DependencyObject? candidate, DependencyObject? ancestor)
    {
        for (DependencyObject? current = candidate; current != null; current = VisualTreeHelper.GetParent(current))
        {
            if (ReferenceEquals(current, ancestor))
            {
                return true;
            }
        }

        return false;
    }


    /// <summary>
    /// 開閉矢印の幅と、枠の内側・選択内容（編集型は入力欄）との間隔を、配置済みの実部品から表明します。
    /// 選択内容の領域は配置枠から余白を除いた矩形で測り、左寄せの文字の実幅には依存しません。
    /// </summary>
    private static void AssertDropDownArrowSpacing(ComboBox comboBox, bool compact)
    {
        var arrow = (FrameworkElement)comboBox.Template.FindName("DropDownArrow", comboBox);
        var content = (FrameworkElement)comboBox.Template.FindName(comboBox.IsEditable ? "PART_EditableTextBox" : "SelectionContent", comboBox);
        var chrome = (Border)comboBox.Template.FindName("ComboChrome", comboBox);
        var surface = (FrameworkElement)VisualTreeHelper.GetParent(arrow);
        double pixel = 1d / VisualTreeHelper.GetDpi(comboBox).DpiScaleX;
        string condition = $"{(compact ? "省スペース" : "通常")}・{(comboBox.IsEditable ? "編集型" : "非編集")}・幅{comboBox.ActualWidth}";

        // 矢印と内容の親は枠線の内側に置かれるため、親の座標がそのまま枠の内側からの距離になります。
        Assert.AreSame(surface, VisualTreeHelper.GetParent(content), condition);
        Assert.AreEqual(comboBox.ActualWidth - chrome.BorderThickness.Left - chrome.BorderThickness.Right, surface.ActualWidth, pixel, condition + " の内側の幅");
        Rect arrowBounds = arrow.TransformToAncestor(surface).TransformBounds(new Rect(arrow.RenderSize));
        Rect slot = LayoutInformation.GetLayoutSlot(content);
        double contentLeft = slot.Left + content.Margin.Left;
        double contentRight = slot.Right - content.Margin.Right;

        Assert.AreEqual(8d, arrowBounds.Width, pixel, condition + " の矢印の幅");
        if (compact)
        {
            Assert.AreEqual(6d, contentLeft, pixel, condition + " の枠と内容の間");
            Assert.AreEqual(6d, arrowBounds.Left - contentRight, pixel, condition + " の内容と矢印の間");
            Assert.AreEqual(6d, surface.ActualWidth - arrowBounds.Right, pixel, condition + " の矢印と枠の間");
            Assert.AreEqual(contentLeft, arrowBounds.Left - contentRight, pixel, condition + " の左余白と矢印前の余白");
        }
        else
        {
            Assert.AreEqual(11d, arrowBounds.Left - slot.Right, pixel, condition + " の内容の列と矢印の間");
            Assert.AreEqual(11d, surface.ActualWidth - arrowBounds.Right, pixel, condition + " の矢印と枠の間");
        }
    }

    /// <summary>
    /// 共通テンプレートのComboBoxを開くと、候補一覧の外側の幅は選択欄の実測幅を下限にし、候補が広ければ候補の幅まで広げて横スクロールを出しません。
    /// 画面を超える長さの候補でも、選択欄のある画面の作業領域の幅を超えません。閉じて選択欄の幅を変えた後に開き直すと、新しい幅に追随します。
    /// 通常版・省スペース版と、非編集型・編集型のすべてで確認します。
    /// </summary>
    /// <remarks>
    /// 一覧の幅を選択欄の幅に固定して長い候補に横スクロールを出す誤り、候補が狭いときに選択欄より狭くする誤り、
    /// 作業領域の上限を外枠へ渡さず標準Popupの全画面幅に任せる誤り、開き直した幅に追随しない誤りを検出します。
    /// </remarks>
    [TestMethod]
    [DataRow(false, false)]
    [DataRow(false, true)]
    [DataRow(true, false)]
    [DataRow(true, true)]
    public void CanonicalComboBox_DropDownWidthUsesControlWidthAsMinimumAndWidensWithinWorkArea(bool compact, bool editable)
    {
        TestUiDispatcherHost.RunWindowTest(windowTest =>
        {
            Window? window = null;
            try
            {
                Grid host = CreateSettingsControlHost();
                var combo = new ComboBox
                {
                    ItemsSource = new[] { "A", "B" },
                    SelectedIndex = 0,
                    IsEditable = editable,
                    Width = 200,
                    HorizontalAlignment = HorizontalAlignment.Left,
                    VerticalAlignment = VerticalAlignment.Top,
                };
                if (compact)
                {
                    combo.Style = (Style)host.FindResource("App.Canonical.CompactComboBoxStyle");
                }
                host.Children.Add(combo);
                window = new Window { Content = host, Width = 360, Height = 160 };
                windowTest.ShowAndWaitForContentRendered(window);
                // 作業幅に対して十分狭い選択欄を作り、広がる候補と上限に達する候補を区別する。
                DpiScale anchorDpi = VisualTreeHelper.GetDpi(combo);
                Rect anchorWorkArea = MonitorGeometry.WorkAreaAt(
                    combo.PointToScreen(new Point(combo.ActualWidth / 2, combo.ActualHeight / 2)));
                combo.Width = Math.Min(combo.Width, anchorWorkArea.Width / anchorDpi.DpiScaleX / 3d);
                TestUiDispatcherHost.ProcessQueuedPresentation();
                combo.ApplyTemplate();
                var popup = (Popup)combo.Template.FindName("PART_Popup", combo);
                windowTest.TrackPopup(popup);
                var border = (Border)popup.Child;

                double Pixel() => 1d / VisualTreeHelper.GetDpi(border).DpiScaleX;
                double AnchorWidth()
                {
                    Point left = combo.PointToScreen(new Point());
                    Point right = combo.PointToScreen(new Point(combo.ActualWidth, 0));
                    return Math.Abs(right.X - left.X) * Pixel();
                }
                double WorkWidth() => MonitorGeometry.WorkAreaAt(
                    combo.PointToScreen(new Point(combo.ActualWidth / 2, combo.ActualHeight / 2))).Width * Pixel();

                (double Width, ScrollViewer List) Open(string context)
                {
                    combo.IsDropDownOpen = true;
                    TestUiDispatcherHost.ProcessQueuedPresentation();
                    Assert.IsTrue(popup.IsOpen, context);
                    ScrollViewer? list = FindDescendant<ScrollViewer>(border);
                    Assert.IsNotNull(list, context);
                    Assert.AreNotEqual(Visibility.Visible, list.ComputedHorizontalScrollBarVisibility, context + ": 横スクロールバー");
                    return (border.ActualWidth, list!);
                }

                void Close()
                {
                    combo.IsDropDownOpen = false;
                    TestUiDispatcherHost.ProcessQueuedPresentation();
                }

                (double narrow, ScrollViewer narrowList) = Open("短い候補");
                double pixel = Pixel();
                Assert.AreEqual(AnchorWidth(), narrow, pixel, "候補が狭い間は、一覧の外側の幅は選択欄の実測幅です。");
                Assert.AreEqual(0d, narrowList.ScrollableWidth, pixel);
                double workWidth = WorkWidth();
                Close();

                var probe = new TextBlock
                {
                    FontFamily = combo.FontFamily,
                    FontSize = combo.FontSize,
                    FontStretch = combo.FontStretch,
                    FontStyle = combo.FontStyle,
                    FontWeight = combo.FontWeight,
                };
                double TextWidth(string text)
                {
                    probe.Text = text;
                    probe.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
                    return probe.DesiredSize.Width;
                }

                double glyphWidth = TextWidth("W");
                string wideText = new('W', (int)Math.Ceiling((narrow + workWidth) / (2 * glyphWidth)));
                double wideTextWidth = TextWidth(wideText);
                combo.ItemsSource = new[] { "A", wideText };
                TestUiDispatcherHost.ProcessQueuedPresentation();
                (double wide, ScrollViewer wideList) = Open("作業領域に収まる広い候補");
                Assert.IsGreaterThan(AnchorWidth() + pixel, wide, "候補が広ければ、選択欄より広げます。");
                Assert.IsLessThan(workWidth, wide, "収まる候補に作業領域の全幅は使いません。");
                Assert.AreEqual(0d, wideList.ScrollableWidth, pixel, "広げた一覧に横スクロールは出ません。");
                var item = (ComboBoxItem)combo.ItemContainerGenerator.ContainerFromIndex(1);
                TextBlock caption = FindDescendant<TextBlock>(item) ?? throw new AssertFailedException("候補の文字がありません。");
                var viewport = (ScrollContentPresenter)wideList.Template.FindName("PART_ScrollContentPresenter", wideList);
                double visibleLeft = caption.TranslatePoint(new Point(), viewport).X;
                Assert.AreEqual(wideText, caption.Text);
                Assert.IsTrue(visibleLeft >= -pixel && wideTextWidth <= caption.ActualWidth + pixel
                    && visibleLeft + wideTextWidth <= viewport.ActualWidth + pixel, "候補の末尾まで表示します。");
                Close();

                string hugeText = new('W', (int)Math.Ceiling(2 * workWidth / glyphWidth));
                combo.ItemsSource = new[] { "A", hugeText };
                TestUiDispatcherHost.ProcessQueuedPresentation();
                (double huge, _) = Open("作業領域を超える候補");
                Assert.AreEqual(WorkWidth(), huge, Pixel(), "一覧は作業領域の幅まで広げます。");
                Assert.IsGreaterThan(wide, huge);
                // 外側のPopupに幅を制限させず、実際の一覧枠が作業幅で計測されることを確認する。
                border.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
                Assert.AreEqual(WorkWidth(), border.DesiredSize.Width, Pixel(), "作業領域の上限は候補一覧自体に適用します。");
                Close();

                combo.ItemsSource = new[] { "A", "B" };
                combo.Width *= 0.75d;
                TestUiDispatcherHost.ProcessQueuedPresentation();
                (double reopened, _) = Open("幅の変更後");
                Assert.AreEqual(AnchorWidth(), reopened, Pixel(), "閉じて幅を変えた後は、新しい実測幅に追随します。");
                Close();
            }
            finally
            {
                window?.Close();
            }
        });
    }

    /// <summary>左右のモニターの全幅と作業幅が異なり、選択欄が画面をまたぐ場合に、中心側の作業幅と一覧のDPIで上下限を決めます。</summary>
    /// <remarks>主画面・選択欄の左端・画面の全幅を使う誤りと、選択欄自体が作業幅を超えるときに下限を優先する誤りを、実際のOSの配置によらず検出します。</remarks>
    [TestMethod]
    public void CanonicalComboBox_DropDownBoundsUseAnchorMonitorsWorkAreaAndPopupDpi()
    {
        var leftMonitor = new Rect(-1600, 0, 1600, 900);
        var rightMonitor = new Rect(0, 0, 1920, 1080);
        Rect WorkAreaAt(Point point)
        {
            if (leftMonitor.Contains(point)) { return new Rect(-1500, 0, 1500, 900); }
            if (rightMonitor.Contains(point)) { return new Rect(0, 0, 1800, 1080); }
            throw new AssertFailedException($"選択欄の中心があるモニターを特定できません: {point}");
        }

        Assert.AreEqual((120d, 1000d), ComboBoxChrome.GetDropDownWidthBounds(new Rect(-100, 40, 180, 30), 1.5, WorkAreaAt));
        Assert.AreEqual((144d, 1440d), ComboBoxChrome.GetDropDownWidthBounds(new Rect(-80, 40, 180, 30), 1.25, WorkAreaAt));
        Assert.AreEqual((1440d, 1440d), ComboBoxChrome.GetDropDownWidthBounds(new Rect(-20, 40, 1860, 30), 1.25, WorkAreaAt));
    }

    /// <summary>描画された矢印の中心を hit-test し、矢印自体ではなく開閉のトグルへ届くことを表明します。</summary>
    private static void AssertArrowCenterRoutesToToggle(ComboBox comboBox, ToggleButton toggle)
    {
        var arrow = (FrameworkElement)comboBox.Template.FindName("DropDownArrow", comboBox);
        Point center = arrow.TranslatePoint(new Point(arrow.ActualWidth / 2d, arrow.ActualHeight / 2d), comboBox);
        IInputElement hit = comboBox.InputHitTest(center);
        Assert.IsTrue(IsVisualDescendantOf(hit as DependencyObject, toggle),
            $"The ComboBox arrow center at {center} did not route to the dropdown toggle (editable={comboBox.IsEditable}).");
    }

    private static void AssertEffectiveTemplateRole(Style? actualStyle, Style? canonicalStyle, string controlName)
    {
        Assert.IsNotNull(actualStyle, controlName + " must resolve a style.");
        Assert.IsNotNull(canonicalStyle, controlName + " must resolve its canonical style in the same host.");

        object? actualTemplate = ResolveEffectiveStyleValue(actualStyle!, Control.TemplateProperty);
        object? canonicalTemplate = ResolveEffectiveStyleValue(canonicalStyle!, Control.TemplateProperty);
        Assert.IsNotNull(actualTemplate, controlName + " must resolve an effective control template.");
        Assert.IsNotNull(canonicalTemplate, controlName + " canonical style must resolve an effective control template.");
        Assert.AreSame(
            canonicalTemplate,
            actualTemplate,
            controlName + " must resolve the host-local canonical template role through its style chain.");
    }

    private static void AssertMaterializedScrollViewerConsumer(
        ScrollViewer viewer,
        Orientation expectedOrientation,
        string consumerName)
    {
        viewer.ApplyTemplate();
        viewer.UpdateLayout();
        Assert.IsTrue(
            expectedOrientation == Orientation.Vertical
                ? viewer.ScrollableHeight > 0d
                : viewer.ScrollableWidth > 0d,
            consumerName + " must expose overflow for scrollbar adoption coverage.");

        string partName = expectedOrientation == Orientation.Vertical
            ? "PART_VerticalScrollBar"
            : "PART_HorizontalScrollBar";
        ScrollBar scrollbar = viewer.Template.FindName(partName, viewer) as ScrollBar
            ?? throw new AssertFailedException(consumerName + " must materialize its expected scrollbar part.");
        Assert.AreEqual(Visibility.Visible, scrollbar.Visibility, consumerName + " scrollbar must be visible for overflow.");
        Assert.IsTrue(scrollbar.ActualWidth > 0d && scrollbar.ActualHeight > 0d, consumerName + " scrollbar must render.");
        Assert.AreEqual(expectedOrientation, scrollbar.Orientation, consumerName + " scrollbar orientation.");

        scrollbar.ApplyTemplate();
        Track track = scrollbar.Template.FindName("PART_Track", scrollbar) as Track
            ?? throw new AssertFailedException(consumerName + " scrollbar must materialize PART_Track.");
        Assert.AreEqual(expectedOrientation, track.Orientation, consumerName + " scrollbar track orientation.");

        RoutedCommand lineStartCommand;
        RoutedCommand lineEndCommand;
        RoutedCommand pageStartCommand;
        RoutedCommand pageEndCommand;
        if (expectedOrientation == Orientation.Vertical)
        {
            lineStartCommand = ScrollBar.LineUpCommand;
            lineEndCommand = ScrollBar.LineDownCommand;
            pageStartCommand = ScrollBar.PageUpCommand;
            pageEndCommand = ScrollBar.PageDownCommand;
        }
        else
        {
            lineStartCommand = ScrollBar.LineLeftCommand;
            lineEndCommand = ScrollBar.LineRightCommand;
            pageStartCommand = ScrollBar.PageLeftCommand;
            pageEndCommand = ScrollBar.PageRightCommand;
        }

        FrameworkElement pageStart = FindScrollCommandAffordance(track, pageStartCommand, consumerName + " page-start");
        FrameworkElement pageEnd = FindScrollCommandAffordance(track, pageEndCommand, consumerName + " page-end");

        IScrollProvider scrollProvider = (new ScrollViewerAutomationPeer(viewer).GetPattern(PatternInterface.Scroll) as IScrollProvider)
            ?? throw new AssertFailedException(consumerName + " must expose Scroll automation.");
        Assert.IsTrue(
            expectedOrientation == Orientation.Vertical
                ? scrollProvider.VerticallyScrollable
                : scrollProvider.HorizontallyScrollable,
            consumerName + " must expose the expected scroll Automation direction.");
        double initialOffset = expectedOrientation == Orientation.Vertical
            ? viewer.VerticalOffset
            : viewer.HorizontalOffset;
        scrollProvider.Scroll(
            expectedOrientation == Orientation.Vertical ? ScrollAmount.NoAmount : ScrollAmount.SmallIncrement,
            expectedOrientation == Orientation.Vertical ? ScrollAmount.SmallIncrement : ScrollAmount.NoAmount);
        TestUiDispatcherHost.ProcessQueuedPresentation();
        viewer.UpdateLayout();
        double transitionedOffset = expectedOrientation == Orientation.Vertical
            ? viewer.VerticalOffset
            : viewer.HorizontalOffset;
        Assert.IsTrue(transitionedOffset > initialOffset, consumerName + " must perform an actual scroll transition.");
        Assert.AreEqual(transitionedOffset, scrollbar.Value, 0.01d, consumerName + " scrollbar value must follow its viewer offset.");
        Assert.AreEqual(
            expectedOrientation == Orientation.Vertical ? viewer.ViewportHeight : viewer.ViewportWidth,
            scrollbar.ViewportSize,
            0.01d,
            consumerName + " scrollbar viewport must follow its viewer viewport.");
        Assert.AreEqual(
            expectedOrientation == Orientation.Vertical ? viewer.ScrollableHeight : viewer.ScrollableWidth,
            scrollbar.Maximum,
            0.01d,
            consumerName + " scrollbar maximum must follow its viewer extent.");

        double lineStartOffset = SetScrollOffsetToInterior(viewer, expectedOrientation, consumerName);
        lineStartCommand.Execute(null, scrollbar);
        TestUiDispatcherHost.ProcessQueuedPresentation();
        viewer.UpdateLayout();
        Assert.IsTrue(
            GetScrollOffset(viewer, expectedOrientation) < lineStartOffset,
            consumerName + " line-start command must decrease the viewer offset.");

        double lineEndOffset = SetScrollOffsetToInterior(viewer, expectedOrientation, consumerName);
        lineEndCommand.Execute(null, scrollbar);
        TestUiDispatcherHost.ProcessQueuedPresentation();
        viewer.UpdateLayout();
        Assert.IsTrue(
            GetScrollOffset(viewer, expectedOrientation) > lineEndOffset,
            consumerName + " line-end command must increase the viewer offset.");

        double pageStartOffset = SetScrollOffsetToInterior(viewer, expectedOrientation, consumerName);
        InvokeScrollButton(pageStart, consumerName + " page-start");
        TestUiDispatcherHost.ProcessQueuedPresentation();
        viewer.UpdateLayout();
        Assert.IsTrue(
            GetScrollOffset(viewer, expectedOrientation) < pageStartOffset,
            consumerName + " page-start command must decrease the viewer offset.");

        double pageEndOffset = SetScrollOffsetToInterior(viewer, expectedOrientation, consumerName);
        InvokeScrollButton(pageEnd, consumerName + " page-end");
        TestUiDispatcherHost.ProcessQueuedPresentation();
        viewer.UpdateLayout();
        Assert.IsTrue(
            GetScrollOffset(viewer, expectedOrientation) > pageEndOffset,
            consumerName + " page-end command must increase the viewer offset.");
    }

    private static FrameworkElement FindScrollCommandAffordance(
        DependencyObject root,
        RoutedCommand command,
        string description)
    {
        FrameworkElement[] candidates = FindDescendants<FrameworkElement>(root)
            .Where(element => element is ICommandSource source && ReferenceEquals(source.Command, command))
            .ToArray();
        Assert.AreEqual(
            1,
            candidates.Length,
            description + " must expose exactly one materialized command affordance.");
        FrameworkElement affordance = candidates[0];
        AutomationPeer peer = UIElementAutomationPeer.CreatePeerForElement(affordance)
            ?? throw new AssertFailedException(description + " command affordance must expose an Automation peer.");
        Assert.IsNotNull(
            peer.GetPattern(PatternInterface.Invoke),
            description + " command affordance must expose Invoke automation.");
        return affordance;
    }

    private static double SetScrollOffsetToInterior(
        ScrollViewer viewer,
        Orientation orientation,
        string consumerName)
    {
        double maximum = orientation == Orientation.Vertical
            ? viewer.ScrollableHeight
            : viewer.ScrollableWidth;
        Assert.IsTrue(maximum > 0d, consumerName + " must expose a positive scroll extent.");
        double target = maximum / 2d;
        if (orientation == Orientation.Vertical)
        {
            viewer.ScrollToVerticalOffset(target);
        }
        else
        {
            viewer.ScrollToHorizontalOffset(target);
        }

        TestUiDispatcherHost.ProcessQueuedPresentation();
        viewer.UpdateLayout();
        double offset = GetScrollOffset(viewer, orientation);
        Assert.IsTrue(
            offset > 0d && offset < maximum,
            consumerName + " must invoke affordances from a proven non-boundary offset.");
        return offset;
    }

    private static double GetScrollOffset(ScrollViewer viewer, Orientation orientation)
        => orientation == Orientation.Vertical ? viewer.VerticalOffset : viewer.HorizontalOffset;

    private static void InvokeScrollButton(FrameworkElement button, string description)
    {
        Assert.IsTrue(button.IsEnabled, description + " command affordance must be enabled at the interior offset.");
        AutomationPeer peer = UIElementAutomationPeer.CreatePeerForElement(button)
            ?? throw new AssertFailedException(description + " button must expose an Automation peer.");
        IInvokeProvider invokeProvider = peer.GetPattern(PatternInterface.Invoke) as IInvokeProvider
            ?? throw new AssertFailedException(description + " button must expose Invoke automation.");
        invokeProvider.Invoke();
    }

    private static object? ResolveEffectiveStyleValue(Style style, DependencyProperty property)
    {
        for (Style? current = style; current != null; current = current.BasedOn)
        {
            Setter? setter = current.Setters
                .OfType<Setter>()
                .LastOrDefault(candidate => candidate.Property == property);
            if (setter != null)
            {
                return setter.Value;
            }
        }

        return null;
    }

    private static void AssertExpanderHeaderPalette(ToggleButton header, string textResourceKey)
    {
        Assert.IsTrue(header.IsVisible && header.ActualWidth > 0d && header.ActualHeight > 0d);
        Border surface = FindDescendants<Border>(header)
            .Single(border => border.IsVisible
                && border.ActualWidth >= header.ActualWidth - 0.5d
                && border.ActualHeight >= header.ActualHeight - 0.5d);
        AssertBrushColor(header, "App.ControlBackgroundBrush", surface.Background);
        AssertBrushColor(header, "App.BorderBrush", surface.BorderBrush);

        TextBlock text = FindDescendants<TextBlock>(header)
            .Single(candidate => candidate.IsVisible && candidate.Text == (string)header.Content);
        System.Windows.Shapes.Path glyph = FindDescendants<System.Windows.Shapes.Path>(header)
            .Single(candidate => candidate.IsVisible && candidate.ActualWidth > 0d && candidate.ActualHeight > 0d);
        AssertBrushColor(header, textResourceKey, header.Foreground);
        AssertBrushColor(header, textResourceKey, text.Foreground);
        AssertBrushColor(header, textResourceKey, glyph.Fill);
    }

    private static void AssertBrushColor(FrameworkElement resourceOwner, string resourceKey, Brush actual)
    {
        var expected = (SolidColorBrush)resourceOwner.TryFindResource(resourceKey);
        Assert.IsInstanceOfType<SolidColorBrush>(actual, resourceKey);
        Assert.AreEqual(expected.Color, ((SolidColorBrush)actual).Color, resourceKey);
    }

    // 見出しはコントロール要素として一つだけ公開され、UI Automation の Name が選択中のタブ項目の Name と一致する。
    private static void AssertHeaderNamesSelectedCategory(Window window, TabControl navigation, string phase)
    {
        AutomationPeer header = TabNavigationAssert.FindControlElementByAutomation(window, "SettingsSelectedPageHeader");
        AutomationPeer selected = UIElementAutomationPeer.CreatePeerForElement((TabItem)navigation.SelectedItem);
        Assert.IsFalse(string.IsNullOrWhiteSpace(selected.GetName()), phase + ": 選択中のタブ項目には名前がある。");
        Assert.AreEqual(selected.GetName(), header.GetName(), phase + ": 見出しの名前は選択中のタブ項目の名前と一致する。");
    }

    private static double ContrastRatio(Color first, Color second)
    {
        static double Channel(byte value)
        {
            double normalized = value / 255d;
            return normalized <= 0.04045d
                ? normalized / 12.92d
                : Math.Pow((normalized + 0.055d) / 1.055d, 2.4d);
        }

        static double Luminance(Color color)
        {
            return 0.2126d * Channel(color.R)
                + 0.7152d * Channel(color.G)
                + 0.0722d * Channel(color.B);
        }

        double firstLuminance = Luminance(first);
        double secondLuminance = Luminance(second);
        double lighter = Math.Max(firstLuminance, secondLuminance);
        double darker = Math.Min(firstLuminance, secondLuminance);
        return (lighter + 0.05d) / (darker + 0.05d);
    }
}
