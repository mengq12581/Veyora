using System;
using System.Collections.Generic;
using System.Globalization;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using Veyora.Flow;

namespace Veyora.Tests.Flow
{
    [TestClass]
    public sealed class TypedDataBusTests
    {
        [TestMethod]
        public void SetAndTryGet_AreStronglyTypedByNodeAndPort()
        {
            using (var bus = new TypedDataBus())
            {
                bus.Set<double>("节点A", "Value", 12.5);
                bus.Set<string>("节点A", "Text", "abc");
                bus.Set<bool>("节点A", "Flag", true);
                bus.Set<double>("节点B", "Value", 99.0);

                Assert.IsTrue(bus.TryGet<double>("节点A", "Value", out double value));
                Assert.AreEqual(12.5, value);
                Assert.IsTrue(bus.TryGet<string>("节点A", "Text", out string text));
                Assert.AreEqual("abc", text);
                Assert.IsTrue(bus.TryGet<bool>("节点A", "Flag", out bool flag));
                Assert.IsTrue(flag);
                Assert.IsTrue(bus.TryGet<double>("节点B", "Value", out double other));
                Assert.AreEqual(99.0, other);

                Assert.IsFalse(bus.TryGet<string>("节点A", "Value", out string _));
                Assert.IsFalse(bus.TryGet<double>("节点A", "Missing", out double _));
                Assert.IsFalse(bus.TryGet<double>("节点A:Value", "Value", out double _));
            }
        }

        [TestMethod]
        public void Set_ReplacingOwnedResourceDisposesPreviousInstance()
        {
            using (var bus = new TypedDataBus())
            {
                var first = new TrackedDisposable("first");
                var second = new TrackedDisposable("second");

                bus.Set("节点", "Port", first, true);
                bus.Set("节点", "Port", second, true);

                Assert.AreEqual(1, first.DisposeCount);
                Assert.AreEqual(0, second.DisposeCount);

                bus.ResetCycle();
                Assert.AreEqual(1, second.DisposeCount);
            }
        }

        [TestMethod]
        public void ClearNode_RemovesOnlyTargetNodeAndDisposesOwnedResources()
        {
            using (var bus = new TypedDataBus())
            {
                var target = new TrackedDisposable("target");
                var other = new TrackedDisposable("other");
                bus.Set("节点A", "A", 1.0);
                bus.Set("节点A", "Resource", target, true);
                bus.Set("节点B", "B", 2.0);
                bus.Set("节点B", "Resource", other, true);

                bus.ClearNode("节点A");

                Assert.IsFalse(bus.TryGet<double>("节点A", "A", out double _));
                Assert.IsFalse(bus.TryGet<object>("节点A", "Resource", out object _));
                Assert.AreEqual(1, target.DisposeCount);
                Assert.AreEqual(0, other.DisposeCount);
                Assert.IsTrue(bus.TryGet<double>("节点B", "B", out double b));
                Assert.AreEqual(2.0, b);

                bus.ResetCycle();
                Assert.AreEqual(1, other.DisposeCount);
                Assert.IsFalse(bus.TryGet<double>("节点B", "B", out double _));
            }
        }

        [TestMethod]
        public void ResetCycle_DisposesOwnedResourcesInLifoOrder()
        {
            var order = new List<string>();
            using (var bus = new TypedDataBus())
            {
                bus.Set("N", "First", new TrackedDisposable("first", order), true);
                bus.Set("N", "Second", new TrackedDisposable("second", order), true);
                bus.Set("N", "Third", new TrackedDisposable("third", order), true);

                bus.ResetCycle();

                CollectionAssert.AreEqual(new[] { "third", "second", "first" }, order);
                Assert.IsFalse(bus.TryGet<object>("N", "First", out object _));

                var again = new TrackedDisposable("again", order);
                bus.Set("N", "Again", again, true);
                bus.ResetCycle();
                Assert.AreEqual(1, again.DisposeCount);
            }
        }

        [TestMethod]
        public void ResetCycle_DoesNotDisposeNonOwnedResources()
        {
            var resource = new TrackedDisposable("not-owned");
            using (var bus = new TypedDataBus())
            {
                bus.Set<TrackedDisposable>("N", "Port", resource, false);
                bus.ResetCycle();
                Assert.AreEqual(0, resource.DisposeCount);
            }

            Assert.AreEqual(0, resource.DisposeCount);
        }

        [TestMethod]
        public void TryResolveLink_ResolvesNodePortAndVariableReferences()
        {
            using (var bus = new TypedDataBus())
            {
                bus.Variables = RuntimeVariableTable.CloneFrom(new VariableTable());
                bus.Variables.SetNumber("offset", 4.25);
                bus.Variables.SetText("label", "hello");
                bus.Variables.SetFlag("enabled", true);
                bus.Variables.SetInteger("retry", 7L);

                bus.Set<double>("测量0", "Distance", 12.5);
                bus.Set<bool>("测量0", "Ok", true);
                bus.Set<long>("测量0", "Count", 3L);

                Assert.IsTrue(bus.TryResolveLink<double>("测量0:Distance", out double distance));
                Assert.AreEqual(12.5, distance);
                Assert.IsTrue(bus.TryResolveLink<string>("测量0:Ok", out string okText));
                Assert.AreEqual("true", okText);
                Assert.IsFalse(bus.TryResolveLink<double>("测量0:Ok", out double _));
                Assert.IsTrue(bus.TryResolveLink<double>("offset", out double variableNumber));
                Assert.AreEqual(4.25, variableNumber);
                Assert.IsTrue(bus.TryResolveLink<double>("$offset", out double dollarNumber));
                Assert.AreEqual(4.25, dollarNumber);
                Assert.IsTrue(bus.TryResolveLink<string>("label", out string variableText));
                Assert.AreEqual("hello", variableText);
                Assert.IsTrue(bus.TryResolveLink<bool>("enabled", out bool variableFlag));
                Assert.IsTrue(variableFlag);
                Assert.IsTrue(bus.TryResolveLink<long>("retry", out long variableInteger));
                Assert.AreEqual(7L, variableInteger);
                Assert.IsFalse(bus.TryResolveLink<double>("不存在:Port", out double _));
                Assert.IsFalse(bus.TryResolveLink<double>((string)null, out double _));
            }
        }

        [TestMethod]
        public void TryResolveNumber_PreservesRawDoublePrecisionAndRejectsNonFinite()
        {
            double one = 1.0;
            double next = BitConverter.Int64BitsToDouble(BitConverter.DoubleToInt64Bits(one) + 1);

            using (var bus = new TypedDataBus())
            {
                bus.Set<double>("源", "Value", next);

                Assert.IsTrue(bus.TryResolveNumber("源:Value", out double resolved));
                Assert.AreEqual(BitConverter.DoubleToInt64Bits(next), BitConverter.DoubleToInt64Bits(resolved));
                Assert.IsTrue(bus.TryResolveNumber("1.0000000000000002", out double literal));
                Assert.AreEqual(BitConverter.DoubleToInt64Bits(next), BitConverter.DoubleToInt64Bits(literal));
                Assert.IsTrue(resolved > 1.0);
                Assert.IsFalse(resolved <= 1.0);

                bus.Set<double>("源", "NaN", double.NaN);
                bus.Set<double>("源", "Inf", double.PositiveInfinity);
                Assert.IsFalse(bus.TryResolveNumber("源:NaN", out double _));
                Assert.IsFalse(bus.TryResolveNumber("源:Inf", out double _));
                Assert.IsFalse(bus.TryResolveNumber("NaN", out double _));
                Assert.IsFalse(bus.TryResolveNumber("Infinity", out double _));
                Assert.IsFalse(bus.TryResolveNumber("-Infinity", out double _));
                Assert.IsFalse(bus.TryResolveNumber("not-a-number", out double _));
            }
        }

        [TestMethod]
        public void TryResolveNumber_ResolvesLiteralsLinksAndVariables()
        {
            using (var bus = new TypedDataBus())
            {
                bus.Variables = RuntimeVariableTable.CloneFrom(new VariableTable());
                bus.Variables.SetNumber("scale", 1.5);
                bus.Variables.SetInteger("count", 4L);
                bus.Set<double>("源", "Value", 2.25);
                bus.Set<string>("源", "TextNumber", " 7.5 ");

                Assert.IsTrue(bus.TryResolveNumber("3.125", out double literal));
                Assert.AreEqual(3.125, literal);
                Assert.IsTrue(bus.TryResolveNumber("源:Value", out double linked));
                Assert.AreEqual(2.25, linked);
                Assert.IsTrue(bus.TryResolveNumber("源:TextNumber", out double parsedText));
                Assert.AreEqual(7.5, parsedText);
                Assert.IsTrue(bus.TryResolveNumber("scale", out double variable));
                Assert.AreEqual(1.5, variable);
                Assert.IsTrue(bus.TryResolveNumber("$count", out double integerVariable));
                Assert.AreEqual(4.0, integerVariable);
                Assert.IsFalse(bus.TryResolveNumber("", out double _));
                Assert.IsFalse(bus.TryResolveNumber(null, out double _));
            }
        }

        [TestMethod]
        public void Dispose_IsIdempotentReleasesOwnedAndBlocksFurtherWrites()
        {
            var resource = new TrackedDisposable("owned");
            var bus = new TypedDataBus();
            bus.Set("N", "Port", resource, true);

            bus.Dispose();
            bus.Dispose();

            Assert.AreEqual(1, resource.DisposeCount);
            Assert.ThrowsException<ObjectDisposedException>(() => bus.Set<double>("N", "Port", 1.0));
            Assert.ThrowsException<ObjectDisposedException>(() => bus.ClearNode("N"));
            Assert.ThrowsException<ObjectDisposedException>(() => bus.ResetCycle());
            Assert.IsFalse(bus.TryGet<double>("N", "Port", out double _));
        }

        [TestMethod]
        public void SharedOwnedResourceDisposedOnceAfterLastReferenceCleared()
        {
            var shared = new TrackedDisposable("shared");
            using (var bus = new TypedDataBus())
            {
                bus.Set("A", "Port", shared, true);
                bus.Set("B", "Port", shared, true);

                bus.ClearNode("A");
                Assert.AreEqual(0, shared.DisposeCount);

                bus.ClearNode("B");
                Assert.AreEqual(1, shared.DisposeCount);
            }
        }

        [TestMethod]
        public void NumberToString_UsesG17RoundTripForVariablesAndPorts()
        {
            double three = 3.0;
            double next = BitConverter.Int64BitsToDouble(BitConverter.DoubleToInt64Bits(three) + 1);
            Assert.AreNotEqual(three, next);

            using (var bus = new TypedDataBus())
            {
                bus.Variables = RuntimeVariableTable.CloneFrom(new VariableTable());
                bus.Variables.SetNumber("v", next);
                bus.Set<double>("源", "Value", next);

                Assert.IsTrue(bus.TryResolveLink<string>("v", out string fromVariable));
                Assert.AreEqual(next.ToString("G17", CultureInfo.InvariantCulture), fromVariable);
                Assert.AreNotEqual("3", fromVariable);
                Assert.IsTrue(double.TryParse(fromVariable, NumberStyles.Float, CultureInfo.InvariantCulture, out double parsed));
                Assert.AreEqual(BitConverter.DoubleToInt64Bits(next), BitConverter.DoubleToInt64Bits(parsed));

                Assert.IsTrue(bus.TryResolveLink<string>("源:Value", out string fromPort));
                Assert.AreEqual(fromVariable, fromPort);
            }
        }

        [TestMethod]
        public void TryResolveLink_RejectsNonFiniteStoredValues()
        {
            using (var bus = new TypedDataBus())
            {
                bus.Set<double>("源", "NaN", double.NaN);
                bus.Set<double>("源", "Inf", double.PositiveInfinity);
                bus.Set<float>("源", "FloatNaN", float.NaN);
                bus.Set<float>("源", "FloatInf", float.NegativeInfinity);

                Assert.IsFalse(bus.TryResolveLink<double>("源:NaN", out double _));
                Assert.IsFalse(bus.TryResolveLink<double>("源:Inf", out double _));
                Assert.IsFalse(bus.TryResolveLink<double>("源:FloatNaN", out double _));
                Assert.IsFalse(bus.TryResolveLink<double>("源:FloatInf", out double _));
                Assert.IsFalse(bus.TryResolveLink<float>("源:FloatNaN", out float _));
                Assert.IsFalse(bus.TryResolveLink<string>("源:NaN", out string _));
                Assert.IsFalse(bus.TryResolveLink<object>("源:NaN", out object _));

                // 严格 TryGet 仍保留原始存取语义，仅链接解析层拦截非有限值。
                Assert.IsTrue(bus.TryGet<double>("源", "NaN", out double raw));
                Assert.IsTrue(double.IsNaN(raw));
            }
        }
    }
}
