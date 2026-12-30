using System;
using System.Globalization;
using System.Windows;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Veyora.Wpf.Common.Converters;

namespace Veyora.Tests.Wpf.CommonUi
{
    /// <summary>通用值转换器测试。</summary>
    [TestClass]
    public sealed class ConverterTests
    {
        [TestMethod]
        public void BoolToVisibilityConverter_ConvertsAndInverts()
        {
            BoolToVisibilityConverter converter = new BoolToVisibilityConverter();
            Assert.AreEqual(Visibility.Visible, converter.Convert(true, typeof(Visibility), null, CultureInfo.InvariantCulture));
            Assert.AreEqual(Visibility.Collapsed, converter.Convert(false, typeof(Visibility), null, CultureInfo.InvariantCulture));
            Assert.AreEqual(Visibility.Collapsed, converter.Convert(true, typeof(Visibility), "Invert", CultureInfo.InvariantCulture));
            Assert.AreEqual(true, converter.ConvertBack(Visibility.Visible, typeof(bool), null, CultureInfo.InvariantCulture));

            BoolToVisibilityConverter inverted = new BoolToVisibilityConverter { Invert = true };
            Assert.AreEqual(Visibility.Collapsed, inverted.Convert(true, typeof(Visibility), null, CultureInfo.InvariantCulture));
            Assert.AreEqual(Visibility.Visible, inverted.Convert(false, typeof(Visibility), null, CultureInfo.InvariantCulture));
        }

        [TestMethod]
        public void NullToVisibilityConverter_CollapsesNullAndEmptyString()
        {
            NullToVisibilityConverter converter = new NullToVisibilityConverter();
            Assert.AreEqual(Visibility.Collapsed, converter.Convert(null, typeof(Visibility), null, CultureInfo.InvariantCulture));
            Assert.AreEqual(Visibility.Collapsed, converter.Convert(string.Empty, typeof(Visibility), null, CultureInfo.InvariantCulture));
            Assert.AreEqual(Visibility.Visible, converter.Convert("x", typeof(Visibility), null, CultureInfo.InvariantCulture));

            NullToVisibilityConverter inverted = new NullToVisibilityConverter { Invert = true };
            Assert.AreEqual(Visibility.Visible, inverted.Convert(null, typeof(Visibility), null, CultureInfo.InvariantCulture));
            Assert.AreEqual(Visibility.Collapsed, inverted.Convert("x", typeof(Visibility), null, CultureInfo.InvariantCulture));
        }
    }
}
