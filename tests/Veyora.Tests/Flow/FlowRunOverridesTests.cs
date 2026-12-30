using System;
using System.Collections.Generic;
using System.Globalization;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using Veyora.Flow;

namespace Veyora.Tests.Flow
{
    [TestClass]
    public sealed class FlowRunOverridesTests
    {
        [TestMethod]
        public void Empty_HasNoOverridesOrAmbientValues()
        {
            Assert.AreEqual(0, FlowRunOverrides.Empty.NodeParameterOverrides.Count);
            Assert.AreEqual(0, FlowRunOverrides.Empty.AmbientValues.Count);
            Assert.IsFalse(FlowRunOverrides.Empty.TryGetNodeOverride<double>("任意节点", "key", out double _));
            Assert.IsFalse(FlowRunOverrides.Empty.TryGetAmbientValue<string>("任意键", out string _));
        }

        [TestMethod]
        public void TryGetNodeOverride_ConvertsValuesAndReturnsFalseWhenMissing()
        {
            var nodeOverrides = new Dictionary<string, IReadOnlyDictionary<string, object>>
            {
                ["条件0"] = new Dictionary<string, object>
                {
                    ["mFuncData1"] = 1.5,
                    ["flag"] = "true",
                    ["text"] = 42,
                    ["count"] = 7.0,
                    ["raw"] = null
                }
            };
            var overrides = new FlowRunOverrides(nodeOverrides, null);

            Assert.IsTrue(overrides.TryGetNodeOverride<double>("条件0", "mFuncData1", out double number));
            Assert.AreEqual(1.5, number);
            Assert.IsTrue(overrides.TryGetNodeOverride<bool>("条件0", "flag", out bool flag));
            Assert.IsTrue(flag);
            Assert.IsTrue(overrides.TryGetNodeOverride<string>("条件0", "text", out string text));
            Assert.AreEqual("42", text);
            Assert.IsTrue(overrides.TryGetNodeOverride<long>("条件0", "count", out long count));
            Assert.AreEqual(7L, count);
            Assert.IsFalse(overrides.TryGetNodeOverride<double>("条件0", "missing", out double _));
            Assert.IsFalse(overrides.TryGetNodeOverride<double>("条件0", "raw", out double _));
            Assert.IsFalse(overrides.TryGetNodeOverride<double>("其他节点", "mFuncData1", out double _));
            Assert.IsFalse(overrides.TryGetNodeOverride<double>(null, "mFuncData1", out double _));
        }

        [TestMethod]
        public void Constructor_DeepCopiesInputDictionaries()
        {
            var inner = new Dictionary<string, object> { ["value"] = 1.0 };
            var nodeOverrides = new Dictionary<string, IReadOnlyDictionary<string, object>> { ["节点"] = inner };
            var ambient = new Dictionary<string, object> { ["color"] = "silver" };
            var overrides = new FlowRunOverrides(nodeOverrides, ambient);

            inner["value"] = 99.0;
            nodeOverrides["节点"] = new Dictionary<string, object>();
            ambient["color"] = "black";

            Assert.IsTrue(overrides.TryGetNodeOverride<double>("节点", "value", out double value));
            Assert.AreEqual(1.0, value);
            Assert.IsTrue(overrides.TryGetAmbientValue<string>("color", out string color));
            Assert.AreEqual("silver", color);
            Assert.AreEqual(1, overrides.NodeParameterOverrides.Count);
            Assert.AreEqual(1, overrides.AmbientValues.Count);
        }

        [TestMethod]
        public void AmbientValues_AreReadableThroughTypedAccessor()
        {
            var ambient = new Dictionary<string, object>
            {
                ["targetColor"] = "Silver",
                ["threshold"] = 1.25,
                ["enabled"] = 1
            };
            var overrides = new FlowRunOverrides(null, ambient);

            Assert.IsTrue(overrides.TryGetAmbientValue<string>("targetColor", out string color));
            Assert.AreEqual("Silver", color);
            Assert.IsTrue(overrides.TryGetAmbientValue<double>("threshold", out double threshold));
            Assert.AreEqual(1.25, threshold);
            Assert.IsTrue(overrides.TryGetAmbientValue<bool>("enabled", out bool enabled));
            Assert.IsTrue(enabled);
            Assert.IsFalse(overrides.TryGetAmbientValue<double>("missing", out double _));
            Assert.IsFalse(overrides.TryGetAmbientValue<double>("", out double _));
        }

        [TestMethod]
        public void TryGetNodeOverride_IsNodeNameAndKeyCaseSensitive()
        {
            var nodeOverrides = new Dictionary<string, IReadOnlyDictionary<string, object>>
            {
                ["NodeA"] = new Dictionary<string, object> { ["Key"] = 1.0 }
            };
            var overrides = new FlowRunOverrides(nodeOverrides, null);

            Assert.IsTrue(overrides.TryGetNodeOverride<double>("NodeA", "Key", out double value));
            Assert.AreEqual(1.0, value);
            Assert.IsFalse(overrides.TryGetNodeOverride<double>("nodea", "Key", out double _));
            Assert.IsFalse(overrides.TryGetNodeOverride<double>("NodeA", "key", out double _));
        }

        [TestMethod]
        public void TryGetNodeOverride_PreservesOneUlpDoublePrecisionInNet48()
        {
            double three = 3.0;
            double next = BitConverter.Int64BitsToDouble(BitConverter.DoubleToInt64Bits(three) + 1);
            Assert.AreNotEqual(three, next);

            var overrides = new FlowRunOverrides(new Dictionary<string, IReadOnlyDictionary<string, object>>
            {
                ["条件0"] = new Dictionary<string, object> { ["right"] = next }
            }, null);

            Assert.IsTrue(overrides.TryGetNodeOverride<double>("条件0", "right", out double resolved));
            Assert.AreEqual(BitConverter.DoubleToInt64Bits(next), BitConverter.DoubleToInt64Bits(resolved));

            Assert.IsTrue(overrides.TryGetNodeOverride<string>("条件0", "right", out string text));
            Assert.AreEqual(next.ToString("G17", CultureInfo.InvariantCulture), text);
            Assert.AreNotEqual("3", text);
            Assert.IsTrue(double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double roundTripped));
            Assert.AreEqual(BitConverter.DoubleToInt64Bits(next), BitConverter.DoubleToInt64Bits(roundTripped));
        }

        [TestMethod]
        public void TryGetNodeOverride_RejectsNonFiniteDoubleAndFloat()
        {
            var overrides = new FlowRunOverrides(new Dictionary<string, IReadOnlyDictionary<string, object>>
            {
                ["节点"] = new Dictionary<string, object>
                {
                    ["nan"] = double.NaN,
                    ["posInf"] = double.PositiveInfinity,
                    ["negInf"] = double.NegativeInfinity,
                    ["floatNan"] = float.NaN,
                    ["floatInf"] = float.PositiveInfinity,
                    ["ok"] = 1.5
                }
            }, null);

            Assert.IsFalse(overrides.TryGetNodeOverride<double>("节点", "nan", out double _));
            Assert.IsFalse(overrides.TryGetNodeOverride<double>("节点", "posInf", out double _));
            Assert.IsFalse(overrides.TryGetNodeOverride<double>("节点", "negInf", out double _));
            Assert.IsFalse(overrides.TryGetNodeOverride<double>("节点", "floatNan", out double _));
            Assert.IsFalse(overrides.TryGetNodeOverride<double>("节点", "floatInf", out double _));
            Assert.IsFalse(overrides.TryGetNodeOverride<float>("节点", "floatNan", out float _));
            Assert.IsFalse(overrides.TryGetNodeOverride<object>("节点", "nan", out object _));
            Assert.IsTrue(overrides.TryGetNodeOverride<double>("节点", "ok", out double ok));
            Assert.AreEqual(1.5, ok);
        }
    }
}
