using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Veyora.Wpf.Common.Controls;
using Veyora.Wpf.Common.Themes;

namespace Veyora.Tests.Wpf.CommonUi
{
    /// <summary>SectionCard 信息卡片与 VerdictBanner 判定横幅测试。</summary>
    [TestClass]
    public sealed class SectionCardAndVerdictBannerTests
    {
        [TestMethod]
        public void SectionCard_Defaults_Have16PaddingAndNoAccent()
        {
            StaTestHost.Run(() =>
            {
                SectionCard card = new SectionCard();
                Assert.AreEqual(new Thickness(16), card.CardPadding);
                Assert.IsNull(card.AccentSeverity);
                Assert.IsNull(card.HeaderActionContent);
                Assert.AreEqual(string.Empty, card.Subtitle);
            });
        }

        [TestMethod]
        public void SectionCard_TemplateBindsHeaderSubtitleAndContent()
        {
            StaTestHost.Run(() =>
            {
                ResourceDictionary generic = ThemeTestHelper.Load(ThemeTestHelper.GenericUri);
                SectionCard card = new SectionCard
                {
                    Header = "孔位汇总",
                    Subtitle = "A/B 面 27 孔",
                    Content = new TextBlock { Text = "内容区" }
                };
                ThemeTestHelper.ApplyThemeAndStyle(card, generic, VeyoraThemeMode.Light);
                Assert.IsTrue(card.ApplyTemplate());

                TextBlock header = card.Template.FindName("HeaderText", card) as TextBlock;
                TextBlock subtitle = card.Template.FindName("SubtitleText", card) as TextBlock;
                ContentPresenter content = card.Template.FindName("PART_Content", card) as ContentPresenter;
                Assert.AreEqual("孔位汇总", header.Text);
                Assert.AreEqual("A/B 面 27 孔", subtitle.Text);
                Assert.IsNotNull(content);
                Assert.IsNotNull(content.Content);
            });
        }

        [TestMethod]
        public void SectionCard_AccentSeverity_ShowsAccentBarWithSemanticBrush()
        {
            StaTestHost.Run(() =>
            {
                ResourceDictionary generic = ThemeTestHelper.Load(ThemeTestHelper.GenericUri);
                ResourceDictionary light = ThemeTestHelper.Load(ThemeTestHelper.ThemeLightUri);
                SectionCard card = new SectionCard { Header = "告警", AccentSeverity = StatusSeverity.Warning };
                ThemeTestHelper.ApplyThemeAndStyle(card, generic, VeyoraThemeMode.Light);
                Assert.IsTrue(card.ApplyTemplate());

                Border accent = card.Template.FindName("AccentBar", card) as Border;
                Assert.AreEqual(Visibility.Visible, accent.Visibility);
                Assert.AreEqual(3.0, accent.Width);
                Assert.AreEqual(((SolidColorBrush)light["Brush.Status.Warning.Solid"]).Color, ((SolidColorBrush)accent.Background).Color);

                card.AccentSeverity = null;
                Assert.AreEqual(Visibility.Collapsed, accent.Visibility);
            });
        }

        [TestMethod]
        public void SectionCard_HeaderActionContent_IsPresented()
        {
            StaTestHost.Run(() =>
            {
                ResourceDictionary generic = ThemeTestHelper.Load(ThemeTestHelper.GenericUri);
                StatusPill action = new StatusPill { Text = "27/27", Severity = StatusSeverity.Ok };
                SectionCard card = new SectionCard { Header = "汇总", HeaderActionContent = action };
                ThemeTestHelper.ApplyThemeAndStyle(card, generic, VeyoraThemeMode.Light);
                Assert.IsTrue(card.ApplyTemplate());

                ContentPresenter presenter = card.Template.FindName("PART_HeaderAction", card) as ContentPresenter;
                Assert.IsNotNull(presenter);
                Assert.AreSame(action, presenter.Content);
            });
        }

        [TestMethod]
        public void SectionCard_CardPadding_AppliedToBodyGrid()
        {
            StaTestHost.Run(() =>
            {
                ResourceDictionary generic = ThemeTestHelper.Load(ThemeTestHelper.GenericUri);
                SectionCard card = new SectionCard { Header = "汇总", CardPadding = new Thickness(8, 4, 8, 4) };
                ThemeTestHelper.ApplyThemeAndStyle(card, generic, VeyoraThemeMode.Light);
                Assert.IsTrue(card.ApplyTemplate());
                ContentPresenter content = card.Template.FindName("PART_Content", card) as ContentPresenter;
                Grid body = content.Parent as Grid;
                Assert.IsNotNull(body);
                Assert.AreEqual(new Thickness(8, 4, 8, 4), body.Margin);
            });
        }

        [TestMethod]
        public void VerdictBanner_Defaults_AreIdleWithEmptyTexts()
        {
            StaTestHost.Run(() =>
            {
                VerdictBanner banner = new VerdictBanner();
                Assert.AreEqual(VerdictBannerState.Idle, banner.Verdict);
                Assert.AreEqual(string.Empty, banner.PrimaryText);
                Assert.AreEqual(string.Empty, banner.SecondaryText);
                Assert.AreEqual(string.Empty, banner.MetaText);
                Assert.IsNull(banner.ActionContent);
            });
        }

        [TestMethod]
        public void VerdictBanner_TemplateDisplaysPrimarySecondaryMeta()
        {
            StaTestHost.Run(() =>
            {
                ResourceDictionary generic = ThemeTestHelper.Load(ThemeTestHelper.GenericUri);
                VerdictBanner banner = new VerdictBanner
                {
                    Verdict = VerdictBannerState.Pass,
                    PrimaryText = "OK",
                    SecondaryText = "27/27 孔全部合格",
                    MetaText = "载具 C54-0001 · 耗时 282.67 ms"
                };
                ThemeTestHelper.ApplyThemeAndStyle(banner, generic, VeyoraThemeMode.Light);
                Assert.IsTrue(banner.ApplyTemplate());

                TextBlock primary = banner.Template.FindName("PrimaryText", banner) as TextBlock;
                TextBlock secondary = banner.Template.FindName("SecondaryText", banner) as TextBlock;
                TextBlock meta = banner.Template.FindName("MetaText", banner) as TextBlock;
                Assert.AreEqual("OK", primary.Text);
                Assert.AreEqual("27/27 孔全部合格", secondary.Text);
                Assert.AreEqual("载具 C54-0001 · 耗时 282.67 ms", meta.Text);
                Assert.AreEqual(36.0, primary.FontSize);
                Assert.AreEqual(FontWeights.Bold, primary.FontWeight);
            });
        }

        [TestMethod]
        public void VerdictBanner_VerdictTriggers_ChangeRootBackground()
        {
            StaTestHost.Run(() =>
            {
                ResourceDictionary generic = ThemeTestHelper.Load(ThemeTestHelper.GenericUri);
                ResourceDictionary light = ThemeTestHelper.Load(ThemeTestHelper.ThemeLightUri);
                VerdictBanner banner = new VerdictBanner { Verdict = VerdictBannerState.Pass, PrimaryText = "OK" };
                ThemeTestHelper.ApplyThemeAndStyle(banner, generic, VeyoraThemeMode.Light);
                Assert.IsTrue(banner.ApplyTemplate());
                Border root = banner.Template.FindName("Root", banner) as Border;

                Assert.AreEqual(((SolidColorBrush)light["Brush.Status.Ok.Solid"]).Color, ((SolidColorBrush)root.Background).Color);

                banner.Verdict = VerdictBannerState.Fail;
                Assert.AreEqual(((SolidColorBrush)light["Brush.Status.Ng.Solid"]).Color, ((SolidColorBrush)root.Background).Color);

                banner.Verdict = VerdictBannerState.Running;
                Assert.AreEqual(((SolidColorBrush)light["Brush.Status.Info.Solid"]).Color, ((SolidColorBrush)root.Background).Color);

                banner.Verdict = VerdictBannerState.Fault;
                Assert.AreEqual(((SolidColorBrush)light["Brush.Status.Warning.Solid"]).Color, ((SolidColorBrush)root.Background).Color);

                banner.Verdict = VerdictBannerState.Idle;
                Assert.AreEqual(((SolidColorBrush)light["Brush.Bg.Subtle"]).Color, ((SolidColorBrush)root.Background).Color);
            });
        }

        [TestMethod]
        public void VerdictBanner_ActionContent_IsPresented()
        {
            StaTestHost.Run(() =>
            {
                ResourceDictionary generic = ThemeTestHelper.Load(ThemeTestHelper.GenericUri);
                TextBlock action = new TextBlock { Text = "A/03 锁偏 · B/12 错钉" };
                VerdictBanner banner = new VerdictBanner { Verdict = VerdictBannerState.Fail, ActionContent = action };
                ThemeTestHelper.ApplyThemeAndStyle(banner, generic, VeyoraThemeMode.Light);
                Assert.IsTrue(banner.ApplyTemplate());

                ContentPresenter presenter = banner.Template.FindName("PART_Action", banner) as ContentPresenter;
                Assert.IsNotNull(presenter);
                Assert.AreSame(action, presenter.Content);
            });
        }
    }
}
