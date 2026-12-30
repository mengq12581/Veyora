using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Veyora.Wpf.Common.Controls;
using Veyora.Wpf.Common.Themes;

namespace Veyora.Tests.Wpf.CommonUi
{
    /// <summary>MetricLimitBar 缺失值显示、舍入分离、比例映射、预警与反向限值测试。</summary>
    [TestClass]
    public sealed class MetricLimitBarTests
    {
        [TestMethod]
        public void Defaults_ShowEmDashForMissingActualAndLimit()
        {
            StaTestHost.Run(() =>
            {
                MetricLimitBar bar = new MetricLimitBar();
                Assert.IsNull(bar.ActualValue);
                Assert.IsNull(bar.LimitValue);
                Assert.AreEqual("—", bar.ActualText);
                Assert.AreEqual("—", bar.LimitText);
                Assert.AreEqual(MetricLimitState.Unknown, bar.State);
                Assert.IsFalse(bar.HasLimit);
                Assert.AreEqual(0.8, bar.WarningRatio);
                Assert.AreEqual("F2", bar.ValueFormat);
                Assert.IsFalse(bar.IsInvertedLimit);
            });
        }

        [TestMethod]
        public void MissingActual_DisplaysEmDash_NeverFabricatesZero()
        {
            StaTestHost.Run(() =>
            {
                MetricLimitBar bar = new MetricLimitBar { LimitValue = 3.5, Unit = "px" };
                Assert.AreEqual("—", bar.ActualText);
                Assert.AreEqual("3.50", bar.LimitText);
                Assert.AreEqual(MetricLimitState.Unknown, bar.State);
                Assert.AreEqual(string.Empty, bar.BadgeText);
            });
        }

        [TestMethod]
        public void NaNActual_IsTreatedAsMissing()
        {
            StaTestHost.Run(() =>
            {
                MetricLimitBar bar = new MetricLimitBar { ActualValue = double.NaN, LimitValue = 3.5 };
                Assert.AreEqual("—", bar.ActualText);
                Assert.AreEqual(MetricLimitState.Unknown, bar.State);
            });
        }

        [TestMethod]
        public void DisplayRounding_UsesValueFormat_WithoutMutatingRawValue()
        {
            StaTestHost.Run(() =>
            {
                MetricLimitBar bar = new MetricLimitBar { ActualValue = 1.826789, LimitValue = 3.5, ValueFormat = "F2" };
                Assert.AreEqual("1.83", bar.ActualText);
                Assert.AreEqual(1.826789, bar.ActualValue.Value, 1e-12);

                bar.ValueFormat = "F3";
                Assert.AreEqual("1.827", bar.ActualText);
                Assert.AreEqual("3.500", bar.LimitText);
                Assert.AreEqual(1.826789, bar.ActualValue.Value, 1e-12);
            });
        }

        [TestMethod]
        public void Ratio_MapsActualOverLimitTimes1_25_AndClampsToUnitRange()
        {
            StaTestHost.Run(() =>
            {
                Assert.AreEqual(0.5, MetricLimitBar.ComputeRatio(1.25, 2.0), 1e-9);
                Assert.AreEqual(1.0, MetricLimitBar.ComputeRatio(2.5, 2.0), 1e-9);
                Assert.AreEqual(1.0, MetricLimitBar.ComputeRatio(100.0, 2.0), 1e-9);
                Assert.AreEqual(0.0, MetricLimitBar.ComputeRatio(-5.0, 2.0), 1e-9);
                Assert.AreEqual(0.0, MetricLimitBar.ComputeRatio(null, 2.0), 1e-9);
                Assert.AreEqual(0.0, MetricLimitBar.ComputeRatio(1.0, null), 1e-9);
                Assert.AreEqual(0.0, MetricLimitBar.ComputeRatio(1.0, 0.0), 1e-9);

                MetricLimitBar bar = new MetricLimitBar { ActualValue = 1.25, LimitValue = 2.0 };
                Assert.AreEqual(0.5, bar.Ratio, 1e-9);
            });
        }

        [TestMethod]
        public void State_IsNormalWarningExceeded_ByWarningRatio()
        {
            StaTestHost.Run(() =>
            {
                MetricLimitBar bar = new MetricLimitBar { LimitValue = 3.5, WarningRatio = 0.8 };
                bar.ActualValue = 1.0;
                Assert.AreEqual(MetricLimitState.Normal, bar.State);
                Assert.AreEqual(string.Empty, bar.BadgeText);

                bar.ActualValue = 2.8;
                Assert.AreEqual(MetricLimitState.Warning, bar.State);
                Assert.AreEqual("预警", bar.BadgeText);

                bar.ActualValue = 3.5;
                Assert.AreEqual(MetricLimitState.Warning, bar.State);

                bar.ActualValue = 3.51;
                Assert.AreEqual(MetricLimitState.Exceeded, bar.State);
                Assert.AreEqual("超差", bar.BadgeText);
            });
        }

        [TestMethod]
        public void State_InvertedLimit_TreatsLowerBoundAsPassCondition()
        {
            StaTestHost.Run(() =>
            {
                MetricLimitBar bar = new MetricLimitBar
                {
                    LimitValue = 10.0,
                    WarningRatio = 0.8,
                    IsInvertedLimit = true
                };

                bar.ActualValue = 9.9;
                Assert.AreEqual(MetricLimitState.Exceeded, bar.State);
                Assert.AreEqual("超差", bar.BadgeText);

                bar.ActualValue = 10.0;
                Assert.AreEqual(MetricLimitState.Warning, bar.State);

                bar.ActualValue = 12.0;
                Assert.AreEqual(MetricLimitState.Warning, bar.State);

                bar.ActualValue = 12.1;
                Assert.AreEqual(MetricLimitState.Normal, bar.State);
                Assert.AreEqual(string.Empty, bar.BadgeText);
            });
        }

        [TestMethod]
        public void LimitMissing_StateIsNormal_AndHasLimitFalse()
        {
            StaTestHost.Run(() =>
            {
                MetricLimitBar bar = new MetricLimitBar { ActualValue = 1.2 };
                Assert.AreEqual(MetricLimitState.Normal, bar.State);
                Assert.IsFalse(bar.HasLimit);
                Assert.AreEqual("1.20", bar.ActualText);
                Assert.AreEqual("—", bar.LimitText);
            });
        }

        [TestMethod]
        public void Template_DisplaysEmDashAndExceededBadge()
        {
            StaTestHost.Run(() =>
            {
                ResourceDictionary generic = ThemeTestHelper.Load(ThemeTestHelper.GenericUri);
                ResourceDictionary light = ThemeTestHelper.Load(ThemeTestHelper.ThemeLightUri);
                MetricLimitBar bar = new MetricLimitBar { Label = "锁后偏距", Unit = "px", LimitValue = 3.5 };
                ThemeTestHelper.ApplyThemeAndStyle(bar, generic, VeyoraThemeMode.Light);
                Assert.IsTrue(bar.ApplyTemplate());

                TextBlock actual = bar.Template.FindName("ActualText", bar) as TextBlock;
                TextBlock limit = bar.Template.FindName("LimitText", bar) as TextBlock;
                Border badge = bar.Template.FindName("Badge", bar) as Border;
                Assert.AreEqual("—", actual.Text);
                Assert.AreEqual("3.50", limit.Text);
                Assert.AreEqual(Visibility.Collapsed, badge.Visibility);

                bar.ActualValue = 4.2;
                Assert.AreEqual("4.20", actual.Text);
                Assert.AreEqual(Visibility.Visible, badge.Visibility);
                ProgressBar progress = bar.Template.FindName("Bar", bar) as ProgressBar;
                Assert.IsNotNull(progress);
                Assert.AreEqual(((SolidColorBrush)light["Brush.Status.Ng.Solid"]).Color, ((SolidColorBrush)progress.Foreground).Color);
            });
        }

        [TestMethod]
        public void Template_HidesThresholdWhenNoLimit_AndShowsItOtherwise()
        {
            StaTestHost.Run(() =>
            {
                ResourceDictionary generic = ThemeTestHelper.Load(ThemeTestHelper.GenericUri);
                MetricLimitBar bar = new MetricLimitBar { ActualValue = 1.0 };
                ThemeTestHelper.ApplyThemeAndStyle(bar, generic, VeyoraThemeMode.Light);
                Assert.IsTrue(bar.ApplyTemplate());
                Grid threshold = bar.Template.FindName("ThresholdLayer", bar) as Grid;
                Assert.AreEqual(Visibility.Collapsed, threshold.Visibility);

                bar.LimitValue = 2.0;
                Assert.AreEqual(Visibility.Visible, threshold.Visibility);
            });
        }
    }
}
