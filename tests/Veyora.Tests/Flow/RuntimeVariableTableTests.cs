using System;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using Veyora.Flow;

namespace Veyora.Tests.Flow
{
    [TestClass]
    public sealed class RuntimeVariableTableTests
    {
        [TestMethod]
        public void CloneFrom_DeepCopiesAllTypesWithoutPollutingPersistedTable()
        {
            var persisted = new VariableTable();
            persisted.Numbers["offset"] = 1.25;
            persisted.Integers["retry"] = 3L;
            persisted.Flags["enabled"] = true;
            persisted.Text["label"] = "旧标签";

            RuntimeVariableTable runtime = RuntimeVariableTable.CloneFrom(persisted);
            runtime.SetNumber("offset", 9.5);
            runtime.SetInteger("retry", 10L);
            runtime.SetFlag("enabled", false);
            runtime.SetText("label", "新标签");
            runtime.SetNumber("added", 2.5);

            Assert.AreEqual(1.25, persisted.Numbers["offset"]);
            Assert.AreEqual(3L, persisted.Integers["retry"]);
            Assert.IsTrue(persisted.Flags["enabled"]);
            Assert.AreEqual("旧标签", persisted.Text["label"]);
            Assert.IsFalse(persisted.Numbers.ContainsKey("added"));

            Assert.IsTrue(runtime.TryGetNumber("offset", out double number));
            Assert.AreEqual(9.5, number);
            Assert.IsTrue(runtime.TryGetInteger("retry", out long integer));
            Assert.AreEqual(10L, integer);
            Assert.IsTrue(runtime.TryGetFlag("enabled", out bool flag));
            Assert.IsFalse(flag);
            Assert.IsTrue(runtime.TryGetText("label", out string text));
            Assert.AreEqual("新标签", text);
        }

        [TestMethod]
        public void SetAndGet_AllTypedKindsAndTypeSwitching()
        {
            RuntimeVariableTable table = RuntimeVariableTable.CloneFrom(null);
            table.SetNumber("x", 2.5);
            table.SetInteger("n", 7L);
            table.SetFlag("ok", true);
            table.SetText("name", "abc");

            Assert.IsTrue(table.TryGetNumber("x", out double x));
            Assert.AreEqual(2.5, x);
            Assert.IsTrue(table.TryGetInteger("n", out long n));
            Assert.AreEqual(7L, n);
            Assert.IsTrue(table.TryGetFlag("ok", out bool ok));
            Assert.IsTrue(ok);
            Assert.IsTrue(table.TryGetText("name", out string name));
            Assert.AreEqual("abc", name);

            table.SetText("x", "now-text");
            Assert.IsFalse(table.TryGetNumber("x", out double _));
            Assert.IsTrue(table.TryGetText("x", out string switched));
            Assert.AreEqual("now-text", switched);

            table.SetFlag("n", true);
            Assert.IsFalse(table.TryGetInteger("n", out long _));
            Assert.IsTrue(table.TryGetFlag("n", out bool switchedFlag));
            Assert.IsTrue(switchedFlag);
        }

        [TestMethod]
        public void TryGet_ReturnsFalseForMissingOrWrongTypeOrEmptyKey()
        {
            RuntimeVariableTable table = RuntimeVariableTable.CloneFrom(new VariableTable());
            table.SetNumber("x", 1.0);

            Assert.IsFalse(table.TryGetNumber("missing", out double _));
            Assert.IsFalse(table.TryGetInteger("x", out long _));
            Assert.IsFalse(table.TryGetFlag("x", out bool _));
            Assert.IsFalse(table.TryGetText("x", out string _));
            Assert.IsFalse(table.TryGetNumber("", out double _));
            Assert.IsFalse(table.TryGetNumber(null, out double _));
        }

        [TestMethod]
        public void SetNumber_RejectsNaNInfinityAndEmptyKeys()
        {
            RuntimeVariableTable table = RuntimeVariableTable.CloneFrom(new VariableTable());

            Assert.ThrowsException<ArgumentOutOfRangeException>(() => table.SetNumber("x", double.NaN));
            Assert.ThrowsException<ArgumentOutOfRangeException>(() => table.SetNumber("x", double.PositiveInfinity));
            Assert.ThrowsException<ArgumentOutOfRangeException>(() => table.SetNumber("x", double.NegativeInfinity));
            Assert.ThrowsException<ArgumentException>(() => table.SetNumber("  ", 1.0));
            Assert.ThrowsException<ArgumentException>(() => table.SetText(null, "a"));
        }

        [TestMethod]
        public void CloneFrom_NullReturnsEmptyAndMultipleClonesAreIndependent()
        {
            RuntimeVariableTable empty = RuntimeVariableTable.CloneFrom(null);
            Assert.IsFalse(empty.TryGetNumber("x", out double _));

            var persisted = new VariableTable();
            persisted.Numbers["v"] = 1.0;
            RuntimeVariableTable first = RuntimeVariableTable.CloneFrom(persisted);
            RuntimeVariableTable second = RuntimeVariableTable.CloneFrom(persisted);
            first.SetNumber("v", 5.0);

            Assert.IsTrue(second.TryGetNumber("v", out double secondValue));
            Assert.AreEqual(1.0, secondValue);
        }
    }
}
