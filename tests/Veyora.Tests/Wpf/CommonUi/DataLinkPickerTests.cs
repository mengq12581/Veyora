using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Veyora.Wpf.Common.Controls;
using Veyora.Wpf.Common.Models;
using Veyora.Wpf.Common.Themes;

namespace Veyora.Tests.Wpf.CommonUi
{
    /// <summary>DataLinkPicker 系列控件强类型过滤、搜索、表达式格式与取消零副作用测试。</summary>
    [TestClass]
    public sealed class DataLinkPickerTests
    {
        private static List<DataLinkCandidate> CreateCandidates()
        {
            return new List<DataLinkCandidate>
            {
                DataLinkCandidate.NodePort("Camera0", "Image", DataLinkValueKind.Image, "HImage"),
                DataLinkCandidate.NodePort("Camera0", "ExposureUs", DataLinkValueKind.Number, "Double", "us", "1200"),
                DataLinkCandidate.NodePort("Matching0", "Score", DataLinkValueKind.Number, "Double", null, "0.987"),
                DataLinkCandidate.NodePort("Matching0", "Count", DataLinkValueKind.Integer, "Int32", null, "12"),
                DataLinkCandidate.NodePort("Blob0", "Region", DataLinkValueKind.Region, "HRegion"),
                DataLinkCandidate.Variable("Threshold", DataLinkValueKind.Number, "Double", "px", "3.5"),
                DataLinkCandidate.Variable("CarrierId", DataLinkValueKind.Text, "String", null, "C54-0001")
            };
        }

        [TestMethod]
        public void Candidate_NodePort_UsesColonExpressionFormat()
        {
            DataLinkCandidate candidate = DataLinkCandidate.NodePort("Camera0", "Image", DataLinkValueKind.Image, "HImage");
            Assert.AreEqual("Camera0", candidate.SourceNodeName);
            Assert.AreEqual("Image", candidate.PortName);
            Assert.AreEqual("Camera0:Image", candidate.Expression);
            Assert.AreEqual("HImage", candidate.TypeDisplayName);
            Assert.IsFalse(candidate.IsVariable);
        }

        [TestMethod]
        public void Candidate_Variable_UsesDollarExpressionFormat()
        {
            DataLinkCandidate candidate = DataLinkCandidate.Variable("Threshold", DataLinkValueKind.Number, "Double", "px", "3.5");
            Assert.AreEqual("$Variables", candidate.SourceNodeName);
            Assert.AreEqual("Threshold", candidate.PortName);
            Assert.AreEqual("$Threshold", candidate.Expression);
            Assert.AreEqual("px", candidate.Unit);
            Assert.IsTrue(candidate.IsVariable);
        }

        [TestMethod]
        public void Candidate_InvalidArguments_ThrowArgumentException()
        {
            Assert.ThrowsException<ArgumentException>(() => DataLinkCandidate.NodePort("", "Port", DataLinkValueKind.Number));
            Assert.ThrowsException<ArgumentException>(() => DataLinkCandidate.NodePort("Node", "", DataLinkValueKind.Number));
            Assert.ThrowsException<ArgumentException>(() => DataLinkCandidate.NodePort("Node:Bad", "Port", DataLinkValueKind.Number));
            Assert.ThrowsException<ArgumentException>(() => DataLinkCandidate.NodePort("Node", "Port:Bad", DataLinkValueKind.Number));
            Assert.ThrowsException<ArgumentException>(() => DataLinkCandidate.Variable("$Threshold", DataLinkValueKind.Number));
        }

        [TestMethod]
        public void IsKindCompatible_AppliesExpectedKindsAndAnyWildcard()
        {
            Assert.IsTrue(DataLinkCandidate.IsKindCompatible(null, DataLinkValueKind.Number));
            Assert.IsTrue(DataLinkCandidate.IsKindCompatible(new List<DataLinkValueKind>(), DataLinkValueKind.Image));
            Assert.IsTrue(DataLinkCandidate.IsKindCompatible(new[] { DataLinkValueKind.Any }, DataLinkValueKind.Region));
            Assert.IsTrue(DataLinkCandidate.IsKindCompatible(new[] { DataLinkValueKind.Number, DataLinkValueKind.Text }, DataLinkValueKind.Text));
            Assert.IsFalse(DataLinkCandidate.IsKindCompatible(new[] { DataLinkValueKind.Number }, DataLinkValueKind.Image));
            Assert.IsFalse(DataLinkCandidate.IsKindCompatible(new[] { DataLinkValueKind.Number }, DataLinkValueKind.Integer));
            Assert.IsTrue(DataLinkCandidate.IsKindCompatible(new[] { DataLinkValueKind.Image }, DataLinkValueKind.Any));
        }

        [TestMethod]
        public void TryParseExpression_AlignsWithTypedDataBusRules()
        {
            string node;
            string port;
            bool isVariable;
            Assert.IsTrue(DataLinkCandidate.TryParseExpression("Camera0:Image", out node, out port, out isVariable));
            Assert.AreEqual("Camera0", node);
            Assert.AreEqual("Image", port);
            Assert.IsFalse(isVariable);

            Assert.IsTrue(DataLinkCandidate.TryParseExpression(" $Threshold ", out node, out port, out isVariable));
            Assert.AreEqual("$Variables", node);
            Assert.AreEqual("Threshold", port);
            Assert.IsTrue(isVariable);

            Assert.IsFalse(DataLinkCandidate.TryParseExpression(":Port", out node, out port, out isVariable));
            Assert.IsFalse(DataLinkCandidate.TryParseExpression("Node:", out node, out port, out isVariable));
            Assert.IsFalse(DataLinkCandidate.TryParseExpression("$", out node, out port, out isVariable));
            Assert.IsFalse(DataLinkCandidate.TryParseExpression("plainName", out node, out port, out isVariable));
            Assert.IsFalse(DataLinkCandidate.TryParseExpression("  ", out node, out port, out isVariable));
        }

        [TestMethod]
        public void Control_FiltersByExpectedKinds()
        {
            StaTestHost.Run(() =>
            {
                DataLinkPickerControl picker = new DataLinkPickerControl
                {
                    Candidates = CreateCandidates(),
                    ExpectedKinds = new[] { DataLinkValueKind.Number }
                };

                IReadOnlyList<DataLinkCandidate> filtered = picker.GetFilteredCandidates();
                Assert.AreEqual(3, filtered.Count);
                CollectionAssert.AreEquivalent(
                    new[] { "Camera0:ExposureUs", "Matching0:Score", "$Threshold" },
                    filtered.Select(c => c.Expression).ToList());
            });
        }

        [TestMethod]
        public void Control_ShowIncompatible_IncludesFlaggedEntries()
        {
            StaTestHost.Run(() =>
            {
                DataLinkPickerControl picker = new DataLinkPickerControl
                {
                    Candidates = CreateCandidates(),
                    ExpectedKinds = new[] { DataLinkValueKind.Number },
                    ShowIncompatible = true
                };

                IReadOnlyList<DataLinkCandidateEntry> entries = picker.GetFilteredEntries();
                Assert.AreEqual(7, entries.Count);
                Assert.AreEqual(3, entries.Count(e => e.IsCompatible));
                Assert.AreEqual(4, entries.Count(e => !e.IsCompatible));
            });
        }

        [TestMethod]
        public void Control_Search_FiltersCaseInsensitiveByNodePortAndExpression()
        {
            StaTestHost.Run(() =>
            {
                DataLinkPickerControl picker = new DataLinkPickerControl
                {
                    Candidates = CreateCandidates(),
                    ExpectedKinds = new[] { DataLinkValueKind.Any }
                };

                picker.SearchText = "matching";
                Assert.AreEqual(2, picker.GetFilteredCandidates().Count);

                picker.SearchText = "IMAGE";
                Assert.AreEqual(1, picker.GetFilteredCandidates().Count);
                Assert.AreEqual("Camera0:Image", picker.GetFilteredCandidates()[0].Expression);

                picker.SearchText = "thresh";
                Assert.AreEqual(1, picker.GetFilteredCandidates().Count);
                Assert.AreEqual("$Threshold", picker.GetFilteredCandidates()[0].Expression);

                picker.SearchText = "no-such-port";
                Assert.AreEqual(0, picker.GetFilteredCandidates().Count);
            });
        }

        [TestMethod]
        public void Control_NodeGroups_PutAllFirstAndVariablesLast()
        {
            StaTestHost.Run(() =>
            {
                DataLinkPickerControl picker = new DataLinkPickerControl
                {
                    Candidates = CreateCandidates(),
                    ExpectedKinds = new[] { DataLinkValueKind.Any }
                };

                IReadOnlyList<DataLinkNodeGroup> groups = picker.GetNodeGroups();
                Assert.AreEqual(5, groups.Count);
                Assert.IsTrue(groups[0].IsAllGroup);
                Assert.AreEqual("全部节点", groups[0].DisplayName);
                Assert.AreEqual(7, groups[0].Candidates.Count);
                Assert.AreEqual("Blob0", groups[1].NodeName);
                Assert.AreEqual("Camera0", groups[2].NodeName);
                Assert.AreEqual("Matching0", groups[3].NodeName);
                Assert.AreEqual("$Variables", groups[4].NodeName);
                Assert.AreEqual("流程变量 ($Variables)", groups[4].DisplayName);

                picker.SelectedNodeName = "Matching0";
                Assert.AreEqual(2, picker.GetFilteredCandidates().Count);

                picker.SelectedNodeName = "$Variables";
                Assert.AreEqual(2, picker.GetFilteredCandidates().Count);
                Assert.IsTrue(picker.GetFilteredCandidates().All(c => c.IsVariable));
            });
        }

        [TestMethod]
        public void Control_SelectCandidate_SetsExpressionAndRejectsIncompatible()
        {
            StaTestHost.Run(() =>
            {
                List<DataLinkCandidate> candidates = CreateCandidates();
                DataLinkPickerControl picker = new DataLinkPickerControl
                {
                    Candidates = candidates,
                    ExpectedKinds = new[] { DataLinkValueKind.Number }
                };

                DataLinkCandidate score = candidates[2];
                Assert.IsTrue(picker.SelectCandidate(score));
                Assert.AreEqual("Matching0:Score", picker.SelectedExpression);
                Assert.AreSame(score, picker.SelectedCandidate);

                DataLinkCandidate image = candidates[0];
                Assert.IsFalse(picker.SelectCandidate(image));
                Assert.AreEqual("Matching0:Score", picker.SelectedExpression, "不兼容候选项不得覆盖当前链接。");
                Assert.AreSame(score, picker.SelectedCandidate);
            });
        }

        [TestMethod]
        public void Control_ClearSelection_AndClearCommand_ResetExpression()
        {
            StaTestHost.Run(() =>
            {
                List<DataLinkCandidate> candidates = CreateCandidates();
                DataLinkPickerControl picker = new DataLinkPickerControl
                {
                    Candidates = candidates,
                    ExpectedKinds = new[] { DataLinkValueKind.Number },
                    SelectedExpression = "Camera0:ExposureUs"
                };
                Assert.IsTrue(picker.ClearSelectionCommand.CanExecute(null));

                picker.ClearSelectionCommand.Execute(null);

                Assert.IsNull(picker.SelectedExpression);
                Assert.IsNull(picker.SelectedCandidate);
                Assert.IsFalse(picker.ClearSelectionCommand.CanExecute(null));
            });
        }

        [TestMethod]
        public void Control_SelectedExpressionExternal_ResolvesSelectedCandidate()
        {
            StaTestHost.Run(() =>
            {
                List<DataLinkCandidate> candidates = CreateCandidates();
                DataLinkPickerControl picker = new DataLinkPickerControl
                {
                    Candidates = candidates,
                    ExpectedKinds = new[] { DataLinkValueKind.Number },
                    SelectedExpression = "$Threshold"
                };

                Assert.IsNotNull(picker.SelectedCandidate);
                Assert.AreEqual("$Threshold", picker.SelectedCandidate.Expression);

                picker.SelectedExpression = "Matching0:Score";
                Assert.AreEqual("Matching0:Score", picker.SelectedCandidate.Expression);

                picker.SelectedExpression = null;
                Assert.IsNull(picker.SelectedCandidate);
            });
        }

        [TestMethod]
        public void Control_Template_AppliesAndPopulatesLists()
        {
            StaTestHost.Run(() =>
            {
                ResourceDictionary generic = ThemeTestHelper.Load(ThemeTestHelper.GenericUri);
                DataLinkPickerControl picker = new DataLinkPickerControl
                {
                    Candidates = CreateCandidates(),
                    ExpectedKinds = new[] { DataLinkValueKind.Number },
                    SelectedExpression = "Matching0:Score"
                };
                ThemeTestHelper.ApplyThemeAndStyle(picker, generic, VeyoraThemeMode.Light);
                Assert.IsTrue(picker.ApplyTemplate());

                ListBox nodeList = picker.Template.FindName("PART_NodeList", picker) as ListBox;
                ListBox candidateList = picker.Template.FindName("PART_CandidateList", picker) as ListBox;
                TextBox searchBox = picker.Template.FindName("PART_SearchBox", picker) as TextBox;
                CheckBox showIncompatible = picker.Template.FindName("PART_ShowIncompatibleBox", picker) as CheckBox;
                TextBlock selectedText = picker.Template.FindName("PART_SelectedExpressionText", picker) as TextBlock;
                Assert.IsNotNull(nodeList);
                Assert.IsNotNull(candidateList);
                Assert.IsNotNull(searchBox);
                Assert.IsNotNull(showIncompatible);
                Assert.IsNotNull(selectedText);

                List<DataLinkNodeGroup> groups = nodeList.ItemsSource as List<DataLinkNodeGroup> != null
                    ? new List<DataLinkNodeGroup>((IEnumerable<DataLinkNodeGroup>)nodeList.ItemsSource)
                    : new List<DataLinkNodeGroup>();
                Assert.AreEqual(5, groups.Count);
                Assert.AreEqual(3, candidateList.Items.Count);
                Assert.AreEqual("Matching0:Score", selectedText.Text);
            });
        }

        [TestMethod]
        public void Dialog_Cancel_IsZeroSideEffectAndReturnsNull()
        {
            StaTestHost.Run(() =>
            {
                List<DataLinkCandidate> candidates = CreateCandidates();
                DataLinkPickerDialog dialog = new DataLinkPickerDialog(candidates, new[] { DataLinkValueKind.Number }, "Matching0:Score");
                Assert.AreEqual("Matching0:Score", dialog.Picker.SelectedExpression);
                Assert.AreEqual("Matching0:Score", dialog.InitialExpression);

                dialog.SelectedExpression = "Camera0:ExposureUs";
                dialog.Cancel();

                Assert.IsNull(dialog.ResultExpression);
                Assert.AreEqual("Matching0:Score", dialog.InitialExpression);
                Assert.AreEqual("Camera0:ExposureUs", dialog.SelectedExpression);
            });
        }

        [TestMethod]
        public void Dialog_Confirm_ReturnsSelectedExpression()
        {
            StaTestHost.Run(() =>
            {
                List<DataLinkCandidate> candidates = CreateCandidates();
                DataLinkPickerDialog dialog = new DataLinkPickerDialog(candidates, new[] { DataLinkValueKind.Number }, "Matching0:Score");
                dialog.SelectedExpression = "Camera0:ExposureUs";

                dialog.Confirm();

                Assert.AreEqual("Camera0:ExposureUs", dialog.ResultExpression);
            });
        }

        [TestMethod]
        public void Dialog_ConfirmWithNothingSelected_ReturnsNull()
        {
            StaTestHost.Run(() =>
            {
                List<DataLinkCandidate> candidates = CreateCandidates();
                DataLinkPickerDialog dialog = new DataLinkPickerDialog(candidates, new[] { DataLinkValueKind.Number });
                dialog.Confirm();
                Assert.IsNull(dialog.ResultExpression);
            });
        }

        [TestMethod]
        public void Box_ResolvesTypeLabelAndClearCommand()
        {
            StaTestHost.Run(() =>
            {
                TestPickerBox box = new TestPickerBox
                {
                    Candidates = CreateCandidates(),
                    ExpectedKinds = new[] { DataLinkValueKind.Number },
                    SelectedExpression = "Camera0:ExposureUs"
                };

                Assert.AreEqual("Double (us)", box.SelectedTypeText);
                Assert.IsTrue(box.ClearCommand.CanExecute(null));

                box.ClearCommand.Execute(null);

                Assert.IsNull(box.SelectedExpression);
                Assert.AreEqual("未选择", box.SelectedTypeText);
                Assert.IsFalse(box.ClearCommand.CanExecute(null));
            });
        }

        [TestMethod]
        public void Box_PickCommand_DelegatesToShowPickerDialog()
        {
            StaTestHost.Run(() =>
            {
                TestPickerBox box = new TestPickerBox
                {
                    Candidates = CreateCandidates(),
                    ExpectedKinds = new[] { DataLinkValueKind.Number },
                    NextPickerResult = "$Threshold"
                };

                box.PickCommand.Execute(null);

                Assert.AreEqual(1, box.PickerOpenCount);
                Assert.AreEqual("$Threshold", box.SelectedExpression);
                Assert.AreEqual("Double (px)", box.SelectedTypeText);
            });
        }

        [TestMethod]
        public void Box_UnknownExpression_ShowsUnknownTypeLabel()
        {
            StaTestHost.Run(() =>
            {
                TestPickerBox box = new TestPickerBox
                {
                    Candidates = CreateCandidates(),
                    SelectedExpression = "Ghost:Missing"
                };
                Assert.AreEqual("未知类型", box.SelectedTypeText);
                Assert.IsNull(box.ResolveSelectedCandidate());
            });
        }

        [TestMethod]
        public void Box_Template_AppliesWithNamedExpressionBox()
        {
            StaTestHost.Run(() =>
            {
                ResourceDictionary generic = ThemeTestHelper.Load(ThemeTestHelper.GenericUri);
                TestPickerBox box = new TestPickerBox
                {
                    Candidates = CreateCandidates(),
                    SelectedExpression = "Matching0:Score"
                };
                ThemeTestHelper.ApplyThemeAndStyle(box, generic, VeyoraThemeMode.Light);
                Assert.IsTrue(box.ApplyTemplate());
                TextBox expressionBox = box.Template.FindName("ExpressionBox", box) as TextBox;
                Assert.IsNotNull(expressionBox);
                Assert.IsTrue(expressionBox.IsReadOnly);
                Assert.AreEqual("Matching0:Score", expressionBox.Text);
            });
        }

        [TestMethod]
        public void Control_BackfillIncompatibleExpression_ClearsSelection()
        {
            StaTestHost.Run(() =>
            {
                DataLinkPickerControl picker = new DataLinkPickerControl
                {
                    Candidates = CreateCandidates(),
                    ExpectedKinds = new[] { DataLinkValueKind.Number }
                };

                picker.SelectedExpression = "Camera0:Image";

                Assert.IsNull(picker.SelectedExpression, "不兼容表达式不得回填为有效选择。");
                Assert.IsNull(picker.SelectedCandidate);
                Assert.IsFalse(picker.ClearSelectionCommand.CanExecute(null));
            });
        }

        [TestMethod]
        public void Control_BackfillMissingExpression_ClearsSelection()
        {
            StaTestHost.Run(() =>
            {
                DataLinkPickerControl picker = new DataLinkPickerControl
                {
                    Candidates = CreateCandidates(),
                    ExpectedKinds = new[] { DataLinkValueKind.Number }
                };

                picker.SelectedExpression = "Ghost:Missing";

                Assert.IsNull(picker.SelectedExpression);
                Assert.IsNull(picker.SelectedCandidate);
            });
        }

        [TestMethod]
        public void Control_ExpectedKindsChange_InvalidatesIncompatibleSelection()
        {
            StaTestHost.Run(() =>
            {
                DataLinkPickerControl picker = new DataLinkPickerControl
                {
                    Candidates = CreateCandidates(),
                    ExpectedKinds = new[] { DataLinkValueKind.Number }
                };
                picker.SelectedExpression = "Matching0:Score";
                Assert.AreEqual("Matching0:Score", picker.SelectedExpression);

                picker.ExpectedKinds = new[] { DataLinkValueKind.Image };

                Assert.IsNull(picker.SelectedExpression, "期望类型变化后原选择不再兼容必须清空。");
                Assert.IsNull(picker.SelectedCandidate);
            });
        }

        [TestMethod]
        public void Control_NodeGroupCompatibleCounts_FollowExpectedKinds()
        {
            StaTestHost.Run(() =>
            {
                DataLinkPickerControl picker = new DataLinkPickerControl
                {
                    Candidates = CreateCandidates(),
                    ExpectedKinds = new[] { DataLinkValueKind.Number }
                };

                IReadOnlyList<DataLinkNodeGroup> groups = picker.GetNodeGroups();
                Assert.AreEqual(3, groups[0].CompatibleCount, "全部节点兼容计数应为 3（Number）。");
                Assert.AreEqual(0, groups.Single(g => g.NodeName == "Blob0").CompatibleCount);
                Assert.AreEqual(1, groups.Single(g => g.NodeName == "Camera0").CompatibleCount);
                Assert.AreEqual(1, groups.Single(g => g.NodeName == "Matching0").CompatibleCount);
                Assert.AreEqual(1, groups.Single(g => g.NodeName == "$Variables").CompatibleCount);

                picker.ExpectedKinds = new[] { DataLinkValueKind.Any };
                groups = picker.GetNodeGroups();
                Assert.AreEqual(7, groups[0].CompatibleCount, "Any 期望类型下全部候选项都应兼容。");
                Assert.AreEqual(1, groups.Single(g => g.NodeName == "Blob0").CompatibleCount);
            });
        }

        [TestMethod]
        public void Control_SearchClearsStaleSelectedNode()
        {
            StaTestHost.Run(() =>
            {
                DataLinkPickerControl picker = new DataLinkPickerControl
                {
                    Candidates = CreateCandidates(),
                    ExpectedKinds = new[] { DataLinkValueKind.Any }
                };
                picker.SelectedNodeName = "Matching0";
                Assert.AreEqual(2, picker.GetFilteredCandidates().Count);

                picker.SearchText = "image";

                Assert.IsNull(picker.SelectedNodeName, "搜索过滤掉所选节点后必须清空失效节点选择。");
                Assert.AreEqual(1, picker.GetFilteredCandidates().Count);
                Assert.AreEqual("Camera0:Image", picker.GetFilteredCandidates()[0].Expression);
            });
        }

        [TestMethod]
        public void Control_SelectCandidate_RejectsCandidateNotInList()
        {
            StaTestHost.Run(() =>
            {
                DataLinkPickerControl picker = new DataLinkPickerControl
                {
                    Candidates = CreateCandidates(),
                    ExpectedKinds = new[] { DataLinkValueKind.Number }
                };
                DataLinkCandidate external = DataLinkCandidate.NodePort("Camera0", "ExposureUs", DataLinkValueKind.Number);

                Assert.IsFalse(picker.SelectCandidate(external));
                Assert.IsNull(picker.SelectedExpression);
                Assert.IsNull(picker.SelectedCandidate);
            });
        }

        [TestMethod]
        public void Control_SelectedCandidateExternal_IncompatibleOrMissingRejected()
        {
            StaTestHost.Run(() =>
            {
                List<DataLinkCandidate> candidates = CreateCandidates();
                DataLinkPickerControl picker = new DataLinkPickerControl
                {
                    Candidates = candidates,
                    ExpectedKinds = new[] { DataLinkValueKind.Number }
                };

                picker.SelectedCandidate = candidates[0];
                Assert.IsNull(picker.SelectedCandidate);
                Assert.IsNull(picker.SelectedExpression);

                picker.SelectedCandidate = DataLinkCandidate.NodePort("Matching0", "Score", DataLinkValueKind.Number);
                Assert.IsNull(picker.SelectedCandidate);
                Assert.IsNull(picker.SelectedExpression);

                picker.SelectedCandidate = candidates[2];
                Assert.AreSame(candidates[2], picker.SelectedCandidate);
                Assert.AreEqual("Matching0:Score", picker.SelectedExpression);
            });
        }

        [TestMethod]
        public void Dialog_Confirm_RejectsIncompatibleOrStaleSelection()
        {
            StaTestHost.Run(() =>
            {
                List<DataLinkCandidate> candidates = CreateCandidates();
                DataLinkPickerDialog dialog = new DataLinkPickerDialog(candidates, new[] { DataLinkValueKind.Number });
                dialog.SelectedExpression = "Camera0:Image";
                dialog.Confirm();
                Assert.IsNull(dialog.ResultExpression, "不兼容表达式不得被确认返回。");

                DataLinkPickerDialog staleDialog = new DataLinkPickerDialog(candidates, new[] { DataLinkValueKind.Number }, "Matching0:Score");
                Assert.AreEqual("Matching0:Score", staleDialog.Picker.SelectedExpression);
                staleDialog.Candidates = new List<DataLinkCandidate> { candidates[0], candidates[1] };
                staleDialog.Confirm();
                Assert.IsNull(staleDialog.ResultExpression, "候选项被移除后失效选择不得被确认返回。");
            });
        }

        [TestMethod]
        public void Dialog_Close_UnsubscribesCandidateActivatedEvent()
        {
            StaTestHost.Run(() =>
            {
                FieldInfo field = typeof(DataLinkPickerControl).GetField(
                    "CandidateActivated",
                    BindingFlags.Instance | BindingFlags.NonPublic);
                Assert.IsNotNull(field, "DataLinkPickerControl 缺少 CandidateActivated 事件字段。");

                DataLinkPickerDialog cancelDialog = new DataLinkPickerDialog(CreateCandidates(), new[] { DataLinkValueKind.Number });
                Assert.IsNotNull(field.GetValue(cancelDialog.Picker), "构造后应订阅 CandidateActivated。");
                cancelDialog.Cancel();
                Assert.IsNull(field.GetValue(cancelDialog.Picker), "取消关闭后必须显式退订 CandidateActivated。");

                DataLinkPickerDialog confirmDialog = new DataLinkPickerDialog(CreateCandidates(), new[] { DataLinkValueKind.Number }, "Matching0:Score");
                Assert.IsNotNull(field.GetValue(confirmDialog.Picker));
                confirmDialog.Confirm();
                Assert.IsNull(field.GetValue(confirmDialog.Picker), "确认关闭后必须显式退订 CandidateActivated。");
            });
        }

        private sealed class TestPickerBox : DataLinkPickerBox
        {
            public int PickerOpenCount;
            public string NextPickerResult;

            protected override void ShowPickerDialog()
            {
                PickerOpenCount++;
                if (NextPickerResult != null)
                {
                    SelectedExpression = NextPickerResult;
                }
            }
        }
    }
}
