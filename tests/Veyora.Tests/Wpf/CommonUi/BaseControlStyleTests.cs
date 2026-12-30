using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Veyora.Wpf.Common.Controls;
using Veyora.Wpf.Common.Themes;

namespace Veyora.Tests.Wpf.CommonUi
{
    /// <summary>纯原生基础控件样式与 VeyoraDialogWindow 弹窗基座测试。</summary>
    [TestClass]
    public sealed class BaseControlStyleTests
    {
        private static readonly string[] RequiredStyleKeys =
        {
            "VeyoraPrimaryButtonStyle",
            "VeyoraSecondaryButtonStyle",
            "VeyoraDangerButtonStyle",
            "VeyoraGhostButtonStyle",
            "VeyoraTogglePillStyle",
            "VeyoraIconToggleButtonStyle",
            "VeyoraTextBoxStyle",
            "VeyoraPasswordBoxStyle",
            "VeyoraComboBoxStyle",
            "VeyoraComboBoxItemStyle",
            "VeyoraCheckBoxStyle",
            "VeyoraRadioButtonStyle",
            "VeyoraDataGridStyle",
            "VeyoraTabControlStyle",
            "VeyoraTabItemStyle",
            "VeyoraScrollBarStyle",
            "VeyoraListBoxStyle"
        };

        [TestMethod]
        public void BaseControls_AllExpectedStyleKeysExist()
        {
            StaTestHost.Run(() =>
            {
                ResourceDictionary baseControls = ThemeTestHelper.Load(ThemeTestHelper.BaseControlsUri);
                foreach (string key in RequiredStyleKeys)
                {
                    Style style = baseControls[key] as Style;
                    Assert.IsNotNull(style, "缺少基础控件样式：" + key);
                    Assert.IsTrue(style.Setters.Count > 0 || style.BasedOn != null, key + " 样式既无 Setter 也无 BasedOn。");
                }
            });
        }

        [TestMethod]
        public void ButtonVariants_CanBeTemplated()
        {
            StaTestHost.Run(() =>
            {
                ResourceDictionary baseControls = ThemeTestHelper.Load(ThemeTestHelper.BaseControlsUri);
                string[] keys =
                {
                    "VeyoraPrimaryButtonStyle", "VeyoraSecondaryButtonStyle",
                    "VeyoraDangerButtonStyle", "VeyoraGhostButtonStyle"
                };
                foreach (string key in keys)
                {
                    Button button = new Button { Content = "测试" };
                    button.Style = (Style)baseControls[key];
                    ThemeTestHelper.ApplyThemeResources(button, VeyoraThemeMode.Light);
                    Assert.IsTrue(button.ApplyTemplate(), key + " 模板应用失败。");
                    Assert.IsNotNull(button.Template);
                }
            });
        }

        [TestMethod]
        public void ToggleButtonStyles_CanBeTemplated()
        {
            StaTestHost.Run(() =>
            {
                ResourceDictionary baseControls = ThemeTestHelper.Load(ThemeTestHelper.BaseControlsUri);
                foreach (string key in new[] { "VeyoraTogglePillStyle", "VeyoraIconToggleButtonStyle" })
                {
                    ToggleButton toggle = new ToggleButton { Content = "十字" };
                    toggle.Style = (Style)baseControls[key];
                    ThemeTestHelper.ApplyThemeResources(toggle, VeyoraThemeMode.Dark);
                    Assert.IsTrue(toggle.ApplyTemplate(), key + " 模板应用失败。");
                    Assert.IsNotNull(toggle.Template);
                }
            });
        }

        [TestMethod]
        public void TextBoxAndPasswordBox_CanBeTemplated()
        {
            StaTestHost.Run(() =>
            {
                ResourceDictionary baseControls = ThemeTestHelper.Load(ThemeTestHelper.BaseControlsUri);
                TextBox textBox = new TextBox { Text = "abc" };
                textBox.Style = (Style)baseControls["VeyoraTextBoxStyle"];
                ThemeTestHelper.ApplyThemeResources(textBox, VeyoraThemeMode.Light);
                Assert.IsTrue(textBox.ApplyTemplate());
                Assert.IsNotNull(textBox.Template.FindName("PART_ContentHost", textBox));

                PasswordBox passwordBox = new PasswordBox();
                passwordBox.Style = (Style)baseControls["VeyoraPasswordBoxStyle"];
                ThemeTestHelper.ApplyThemeResources(passwordBox, VeyoraThemeMode.Dark);
                Assert.IsTrue(passwordBox.ApplyTemplate());
                Assert.IsNotNull(passwordBox.Template.FindName("PART_ContentHost", passwordBox));
            });
        }

        [TestMethod]
        public void ComboBox_CanBeTemplatedWithPopupParts()
        {
            StaTestHost.Run(() =>
            {
                ResourceDictionary baseControls = ThemeTestHelper.Load(ThemeTestHelper.BaseControlsUri);
                ComboBox comboBox = new ComboBox();
                comboBox.Items.Add("A");
                comboBox.Items.Add("B");
                comboBox.SelectedIndex = 0;
                comboBox.Style = (Style)baseControls["VeyoraComboBoxStyle"];
                ThemeTestHelper.ApplyThemeResources(comboBox, VeyoraThemeMode.Light);
                Assert.IsTrue(comboBox.ApplyTemplate());
                Assert.IsNotNull(comboBox.Template.FindName("PART_Popup", comboBox));
                Assert.IsNotNull(comboBox.Template.FindName("DropDownToggle", comboBox));
                Assert.IsNotNull(comboBox.ItemContainerStyle);
            });
        }

        [TestMethod]
        public void CheckBoxAndRadioButton_CanBeTemplated()
        {
            StaTestHost.Run(() =>
            {
                ResourceDictionary baseControls = ThemeTestHelper.Load(ThemeTestHelper.BaseControlsUri);
                CheckBox checkBox = new CheckBox { Content = "显示不兼容端口" };
                checkBox.Style = (Style)baseControls["VeyoraCheckBoxStyle"];
                ThemeTestHelper.ApplyThemeResources(checkBox, VeyoraThemeMode.Light);
                Assert.IsTrue(checkBox.ApplyTemplate());
                Assert.IsTrue(checkBox.MinHeight >= 26.0);

                RadioButton radio = new RadioButton { Content = "选项" };
                radio.Style = (Style)baseControls["VeyoraRadioButtonStyle"];
                ThemeTestHelper.ApplyThemeResources(radio, VeyoraThemeMode.Light);
                Assert.IsTrue(radio.ApplyTemplate());
                Assert.IsTrue(radio.MinHeight >= 26.0);
            });
        }

        [TestMethod]
        public void DataGrid_EnablesVirtualizationRecyclingAndNoVerticalGridLines()
        {
            StaTestHost.Run(() =>
            {
                ResourceDictionary baseControls = ThemeTestHelper.Load(ThemeTestHelper.BaseControlsUri);
                DataGrid grid = new DataGrid();
                grid.Style = (Style)baseControls["VeyoraDataGridStyle"];
                ThemeTestHelper.ApplyThemeResources(grid, VeyoraThemeMode.Light);

                Assert.IsTrue(grid.EnableRowVirtualization);
                Assert.IsTrue(grid.EnableColumnVirtualization);
                Assert.IsTrue(VirtualizingPanel.GetIsVirtualizing(grid));
                Assert.AreEqual(VirtualizationMode.Recycling, VirtualizingPanel.GetVirtualizationMode(grid));
                Assert.AreEqual(DataGridGridLinesVisibility.Horizontal, grid.GridLinesVisibility);
                Assert.AreEqual(DataGridSelectionUnit.FullRow, grid.SelectionUnit);
                Assert.IsNotNull(grid.ColumnHeaderStyle);
                Assert.IsNotNull(grid.RowStyle);
                Assert.IsNotNull(grid.CellStyle);
                Assert.AreEqual(2, grid.AlternationCount);
            });
        }

        [TestMethod]
        public void TabControl_UsesBottomIndicatorTemplateAndTabItemStyle()
        {
            StaTestHost.Run(() =>
            {
                ResourceDictionary baseControls = ThemeTestHelper.Load(ThemeTestHelper.BaseControlsUri);
                TabControl tabControl = new TabControl();
                tabControl.Items.Add(new TabItem { Header = "孔位" });
                tabControl.Items.Add(new TabItem { Header = "明细" });
                tabControl.Style = (Style)baseControls["VeyoraTabControlStyle"];
                ThemeTestHelper.ApplyThemeResources(tabControl, VeyoraThemeMode.Light);
                Assert.IsTrue(tabControl.ApplyTemplate());
                Assert.IsNotNull(tabControl.Template.FindName("HeaderPanel", tabControl));
                Assert.IsNotNull(tabControl.Template.FindName("PART_SelectedContentHost", tabControl));
                Assert.IsNotNull(tabControl.ItemContainerStyle);

                TabItem tabItem = new TabItem { Header = "孔位" };
                tabItem.Style = (Style)baseControls["VeyoraTabItemStyle"];
                ThemeTestHelper.ApplyThemeResources(tabItem, VeyoraThemeMode.Light);
                Assert.IsTrue(tabItem.ApplyTemplate());
                Assert.IsNotNull(tabItem.Template.FindName("Indicator", tabItem));
            });
        }

        [TestMethod]
        public void ScrollBar_IsThinEightDipWithCustomTemplate()
        {
            StaTestHost.Run(() =>
            {
                ResourceDictionary baseControls = ThemeTestHelper.Load(ThemeTestHelper.BaseControlsUri);
                ScrollBar bar = new ScrollBar { Orientation = Orientation.Vertical };
                bar.Style = (Style)baseControls["VeyoraScrollBarStyle"];
                ThemeTestHelper.ApplyThemeResources(bar, VeyoraThemeMode.Dark);
                Assert.AreEqual(8.0, bar.Width);
                Assert.IsTrue(bar.ApplyTemplate());
                Assert.IsNotNull(bar.Template.FindName("PART_Track", bar));
            });
        }

        [TestMethod]
        public void ImplicitStyles_ApplyWithinVeyoraThemeScope()
        {
            StaTestHost.Run(() =>
            {
                ResourceDictionary theme = ThemeTestHelper.Load(ThemeTestHelper.ThemeUri);
                Grid host = new Grid();
                host.Resources = theme;
                Button button = new Button { Content = "隐式按钮" };
                host.Children.Add(button);
                host.Measure(new Size(200, 100));
                host.Arrange(new Rect(0, 0, 200, 100));
                host.UpdateLayout();

                Style implicitStyle = theme[typeof(Button)] as Style;
                Assert.IsNotNull(implicitStyle, "VeyoraTheme 作用域内必须存在 Button 隐式样式。");
                Assert.AreSame(implicitStyle, button.Style);
            });
        }

        [TestMethod]
        public void VeyoraDialogWindow_DefaultPropertiesAreDialogFriendly()
        {
            StaTestHost.Run(() =>
            {
                VeyoraDialogWindow dialog = new VeyoraDialogWindow();
                Assert.AreEqual(WindowStartupLocation.CenterOwner, dialog.WindowStartupLocation);
                Assert.IsFalse(dialog.ShowInTaskbar);
                Assert.AreEqual(ResizeMode.NoResize, dialog.ResizeMode);
                Assert.AreEqual(WindowStyle.None, dialog.WindowStyle);
                Assert.IsTrue(dialog.AllowsTransparency);
                Assert.IsTrue(dialog.ShowHeader);
                Assert.IsTrue(dialog.ShowFooter);
                Assert.IsTrue(dialog.ShowCancelButton);
                Assert.IsTrue(dialog.ConfirmOnEnter);
                Assert.IsTrue(dialog.CancelOnEscape);
                Assert.AreEqual("确定", dialog.ConfirmText);
                Assert.AreEqual("取消", dialog.CancelText);
            });
        }

        [TestMethod]
        public void VeyoraDialogWindow_ConfirmRaisesConfirmedAndCancelRaisesCancelled()
        {
            StaTestHost.Run(() =>
            {
                VeyoraDialogWindow confirmDialog = new VeyoraDialogWindow();
                int confirmed = 0;
                int cancelled = 0;
                confirmDialog.Confirmed += (sender, e) => confirmed++;
                confirmDialog.Cancelled += (sender, e) => cancelled++;
                confirmDialog.Confirm();
                Assert.AreEqual(1, confirmed);
                Assert.AreEqual(0, cancelled);

                VeyoraDialogWindow cancelDialog = new VeyoraDialogWindow();
                int cancelConfirmed = 0;
                int cancelCancelled = 0;
                cancelDialog.Confirmed += (sender, e) => cancelConfirmed++;
                cancelDialog.Cancelled += (sender, e) => cancelCancelled++;
                cancelDialog.Cancel();
                Assert.AreEqual(0, cancelConfirmed);
                Assert.AreEqual(1, cancelCancelled);
            });
        }

        [TestMethod]
        public void VeyoraDialogWindow_TemplateRegisteredInGenericAndThemeDictionaries()
        {
            StaTestHost.Run(() =>
            {
                ResourceDictionary generic = ThemeTestHelper.Load(ThemeTestHelper.GenericUri);
                Style style = ThemeTestHelper.LoadTypeStyle(generic, typeof(VeyoraDialogWindow));
                Assert.AreEqual(typeof(VeyoraDialogWindow), style.TargetType);

                bool hasTemplate = false;
                foreach (SetterBase setterBase in style.Setters)
                {
                    Setter setter = setterBase as Setter;
                    if (setter != null && setter.Property == Control.TemplateProperty && setter.Value is ControlTemplate)
                    {
                        hasTemplate = true;
                    }
                }

                Assert.IsTrue(hasTemplate, "VeyoraDialogWindow 样式必须提供自定义 ControlTemplate。");

                ResourceDictionary theme = ThemeTestHelper.Load(ThemeTestHelper.ThemeUri);
                Assert.IsNotNull(theme[typeof(VeyoraDialogWindow)] as Style);
                Assert.IsNotNull(theme["VeyoraPrimaryButtonStyle"] as Style);
            });
        }
    }
}
