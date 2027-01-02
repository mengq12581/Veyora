using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Veyora.Tests.Wpf.CommonUi;
using Veyora.Wpf.Common.Controls;
using Veyora.Wpf.Common.Models;
using Veyora.Wpf.Common.Themes;

namespace Veyora.Tests
{
    /// <summary>
    /// B-2.0 公共编辑控件测试：DataLinkModels 双阶段 @ID:端口 扩展、可达性徽章与不可达禁选、
    /// DataLinkPickerBox 友好标签与悬空标红、ParameterValueEditorControl 双态切换保缓存与取消零副作用、
    /// ParameterFieldRow 错误态与按 FieldKey 定位聚焦。
    /// </summary>
    [TestClass]
    public sealed class B20CommonControlsTests
    {
        private static List<DataLinkCandidate> CreateB20Candidates()
        {
            return new List<DataLinkCandidate>
            {
                DataLinkCandidate.NodePortById("n_0001", "图像采集0", "Image", DataLinkValueKind.Image, "图像", null, "图像"),
                DataLinkCandidate.NodePortById("n_0001", "图像采集0", "ExposureUs", DataLinkValueKind.Number, "曝光时间", "us", "采集"),
                DataLinkCandidate.NodePortById("n_0002", "匹配1", "Score", DataLinkValueKind.Number, "分数", null, null, DataLinkReachability.Conditional, false, "位于条件分支内，可能不执行"),
                DataLinkCandidate.NodePortById("n_0002", "匹配1", "Offset", DataLinkValueKind.Number, "偏移", "px", "偏移", DataLinkReachability.Conditional, false, "条件分支输出"),
                DataLinkCandidate.NodePortById("n_0003", "圆查找2", "Center", DataLinkValueKind.Point, "圆心", null, null, DataLinkReachability.SelfOutput, false, "引用当前节点自身输出"),
                DataLinkCandidate.NodePortById("n_0004", "下游3", "Result", DataLinkValueKind.Number, "结果", null, null, DataLinkReachability.Unreachable, false, "位于目标节点之后，不可达"),
                DataLinkCandidate.Variable("Threshold", DataLinkValueKind.Number, "Double", "px", "3.5"),
                DataLinkCandidate.NodePort("Camera0", "Image", DataLinkValueKind.Image, "HImage")
            };
        }

        // ============================ DataLinkModels ============================

        [TestMethod]
        public void NodePortById_GeneratesIdExpressionAndFullMetadata()
        {
            DataLinkCandidate candidate = DataLinkCandidate.NodePortById(
                "n_0001", "图像采集0", "Image", DataLinkValueKind.Image,
                "图像", "px", "图像", DataLinkReachability.Conditional, true, "条件输出端口");

            Assert.AreEqual("@n_0001:Image", candidate.Expression);
            Assert.AreEqual("n_0001", candidate.SourceNodeId);
            Assert.AreEqual("图像采集0", candidate.SourceNodeName);
            Assert.AreEqual("Image", candidate.PortName);
            Assert.AreEqual("图像", candidate.PortDisplayName);
            Assert.AreEqual("图像采集0.图像", candidate.DisplayLabel);
            Assert.AreEqual(DataLinkValueKind.Image, candidate.ValueKind);
            Assert.AreEqual("Image", candidate.TypeDisplayName);
            Assert.AreEqual("px", candidate.Unit);
            Assert.AreEqual("图像", candidate.GroupName);
            Assert.AreEqual(DataLinkReachability.Conditional, candidate.Reachability);
            Assert.IsTrue(candidate.IsConditionalOutput);
            Assert.AreEqual("条件输出端口", candidate.ReachabilityNote);
            Assert.IsTrue(candidate.IsIdReference);
            Assert.IsFalse(candidate.IsVariable);
        }

        [TestMethod]
        public void NodePortById_Defaults_UseIdAndPortNameWhenDisplayMissing()
        {
            DataLinkCandidate candidate = DataLinkCandidate.NodePortById("n_0001", " ", "Image", DataLinkValueKind.Image);

            Assert.AreEqual("@n_0001:Image", candidate.Expression);
            Assert.AreEqual("n_0001", candidate.SourceNodeName);
            Assert.AreEqual("Image", candidate.PortDisplayName);
            Assert.AreEqual("n_0001.Image", candidate.DisplayLabel);
            Assert.AreEqual(DataLinkReachability.Guaranteed, candidate.Reachability);
            Assert.IsFalse(candidate.IsConditionalOutput);
            Assert.AreEqual(string.Empty, candidate.GroupName);
            Assert.AreEqual(string.Empty, candidate.ReachabilityNote);
        }

        [TestMethod]
        public void NodePortById_InvalidArguments_ThrowArgumentException()
        {
            Assert.ThrowsException<ArgumentException>(() => DataLinkCandidate.NodePortById("", "节点", "Image", DataLinkValueKind.Image));
            Assert.ThrowsException<ArgumentException>(() => DataLinkCandidate.NodePortById("1abc", "节点", "Image", DataLinkValueKind.Image));
            Assert.ThrowsException<ArgumentException>(() => DataLinkCandidate.NodePortById("n-0001", "节点", "Image", DataLinkValueKind.Image));
            Assert.ThrowsException<ArgumentException>(() => DataLinkCandidate.NodePortById("n_0001", "节点", "", DataLinkValueKind.Image));
            Assert.ThrowsException<ArgumentException>(() => DataLinkCandidate.NodePortById("n_0001", "节点", "Bad:Port", DataLinkValueKind.Image));
        }

        [TestMethod]
        public void LegacyConstructors_StayBackwardCompatible()
        {
            DataLinkCandidate legacy = DataLinkCandidate.NodePort("Camera0", "Image", DataLinkValueKind.Image, "HImage");
            Assert.AreEqual("Camera0:Image", legacy.Expression);
            Assert.AreEqual("Camera0", legacy.SourceNodeName);
            Assert.AreEqual(string.Empty, legacy.SourceNodeId);
            Assert.AreEqual("Image", legacy.PortDisplayName);
            Assert.AreEqual("Camera0.Image", legacy.DisplayLabel);
            Assert.AreEqual(DataLinkReachability.Guaranteed, legacy.Reachability);
            Assert.IsFalse(legacy.IsConditionalOutput);
            Assert.IsFalse(legacy.IsIdReference);
            Assert.AreEqual(string.Empty, legacy.GroupName);
            Assert.AreEqual(string.Empty, legacy.ReachabilityNote);

            DataLinkCandidate variable = DataLinkCandidate.Variable("Threshold", DataLinkValueKind.Number, "Double", "px", "3.5");
            Assert.AreEqual("$Threshold", variable.Expression);
            Assert.AreEqual("$Variables", variable.SourceNodeId);
            Assert.AreEqual("$Threshold", variable.DisplayLabel);
            Assert.IsTrue(variable.IsVariable);
            Assert.IsFalse(variable.IsIdReference);
            Assert.AreEqual(DataLinkReachability.Guaranteed, variable.Reachability);
        }

        [TestMethod]
        public void TryParseExpression_SupportsIdNameAndVariableForms()
        {
            string node;
            string port;
            bool isVariable;

            Assert.IsTrue(DataLinkCandidate.TryParseExpression(" @n_0001:Image ", out node, out port, out isVariable));
            Assert.AreEqual("@n_0001", node);
            Assert.AreEqual("Image", port);
            Assert.IsFalse(isVariable);

            Assert.IsTrue(DataLinkCandidate.TryParseExpression("Camera0:Image", out node, out port, out isVariable));
            Assert.AreEqual("Camera0", node);
            Assert.AreEqual("Image", port);
            Assert.IsFalse(isVariable);

            Assert.IsTrue(DataLinkCandidate.TryParseExpression("$Threshold", out node, out port, out isVariable));
            Assert.AreEqual("$Variables", node);
            Assert.AreEqual("Threshold", port);
            Assert.IsTrue(isVariable);

            Assert.IsFalse(DataLinkCandidate.TryParseExpression("@:Image", out node, out port, out isVariable));
            Assert.IsFalse(DataLinkCandidate.TryParseExpression("@1bad:Image", out node, out port, out isVariable));
            Assert.IsFalse(DataLinkCandidate.TryParseExpression("@n_0001:", out node, out port, out isVariable));
            Assert.IsFalse(DataLinkCandidate.TryParseExpression("plainName", out node, out port, out isVariable));
            Assert.IsFalse(DataLinkCandidate.TryParseExpression("   ", out node, out port, out isVariable));
        }

        [TestMethod]
        public void TryParseIdReference_DistinguishesIdFormFromLegacyAndVariable()
        {
            string id;
            string port;

            Assert.IsTrue(DataLinkCandidate.TryParseIdReference("@n_0001:Image", out id, out port));
            Assert.AreEqual("n_0001", id);
            Assert.AreEqual("Image", port);
            Assert.IsTrue(DataLinkCandidate.IsIdReferenceExpression("@n_0001:Image"));

            Assert.IsFalse(DataLinkCandidate.TryParseIdReference("Camera0:Image", out id, out port));
            Assert.IsNull(id);
            Assert.IsFalse(DataLinkCandidate.TryParseIdReference("$Threshold", out id, out port));
            Assert.IsFalse(DataLinkCandidate.IsIdReferenceExpression("Camera0:Image"));
        }

        [TestMethod]
        public void ResolveByExpression_MatchesIdLegacyAndVariable()
        {
            List<DataLinkCandidate> candidates = CreateB20Candidates();

            DataLinkCandidate image = DataLinkCandidate.ResolveByExpression(candidates, "@n_0001:Image");
            Assert.IsNotNull(image);
            Assert.AreEqual("@n_0001:Image", image.Expression);

            DataLinkCandidate legacy = DataLinkCandidate.ResolveByExpression(candidates, "Camera0:Image");
            Assert.IsNotNull(legacy);
            Assert.AreEqual("Camera0:Image", legacy.Expression);

            DataLinkCandidate variable = DataLinkCandidate.ResolveByExpression(candidates, "$Threshold");
            Assert.IsNotNull(variable);
            Assert.IsTrue(variable.IsVariable);

            Assert.IsNull(DataLinkCandidate.ResolveByExpression(candidates, "@n_9999:Image"));
            Assert.IsNull(DataLinkCandidate.ResolveByExpression(candidates, "Ghost:Missing"));
            Assert.IsNull(DataLinkCandidate.ResolveByExpression(null, "@n_0001:Image"));
        }

        [TestMethod]
        public void FormatDisplayText_ShowsFriendlyLabelOnlyForIdReferenceCandidates()
        {
            List<DataLinkCandidate> candidates = CreateB20Candidates();
            DataLinkCandidate image = candidates[0];
            DataLinkCandidate legacy = candidates[7];

            Assert.AreEqual("图像采集0.图像 (@n_0001:Image)", DataLinkCandidate.FormatDisplayText("@n_0001:Image", image));
            Assert.AreEqual("Camera0:Image", DataLinkCandidate.FormatDisplayText("Camera0:Image", legacy));
            Assert.AreEqual("@n_9999:Image", DataLinkCandidate.FormatDisplayText(" @n_9999:Image ", null));
            Assert.AreEqual(string.Empty, DataLinkCandidate.FormatDisplayText(null, null));
        }

        // ============================ DataLinkPickerControl 可达性 ============================

        [TestMethod]
        public void Entry_ExposesReachabilityBadgeAndSelectability()
        {
            StaTestHost.Run(() =>
            {
                DataLinkPickerControl picker = new DataLinkPickerControl
                {
                    Candidates = CreateB20Candidates(),
                    ExpectedKinds = new[] { DataLinkValueKind.Any }
                };

                IReadOnlyList<DataLinkCandidateEntry> entries = picker.GetFilteredEntries();
                DataLinkCandidateEntry conditional = entries.Single(e => e.Expression == "@n_0002:Score");
                Assert.AreEqual(DataLinkReachability.Conditional, conditional.Reachability);
                Assert.AreEqual("条件分支", conditional.ReachabilityBadgeText);
                Assert.IsTrue(conditional.HasReachabilityBadge);
                Assert.IsTrue(conditional.IsCompatible);
                Assert.IsTrue(conditional.IsSelectable);
                Assert.AreEqual("位于条件分支内，可能不执行", conditional.ReachabilityNote);

                DataLinkCandidateEntry selfOutput = entries.Single(e => e.Expression == "@n_0003:Center");
                Assert.AreEqual(DataLinkReachability.SelfOutput, selfOutput.Reachability);
                Assert.AreEqual("自身输出", selfOutput.ReachabilityBadgeText);
                Assert.IsTrue(selfOutput.IsSelectable);

                DataLinkCandidateEntry unreachable = entries.Single(e => e.Expression == "@n_0004:Result");
                Assert.AreEqual(DataLinkReachability.Unreachable, unreachable.Reachability);
                Assert.AreEqual("不可达", unreachable.ReachabilityBadgeText);
                Assert.IsTrue(unreachable.IsCompatible);
                Assert.IsFalse(unreachable.IsSelectable, "不可达项即使类型兼容也必须禁止选中。");

                DataLinkCandidateEntry guaranteed = entries.Single(e => e.Expression == "@n_0001:ExposureUs");
                Assert.AreEqual(DataLinkReachability.Guaranteed, guaranteed.Reachability);
                Assert.AreEqual(string.Empty, guaranteed.ReachabilityBadgeText);
                Assert.IsFalse(guaranteed.HasReachabilityBadge);
                Assert.IsTrue(guaranteed.IsSelectable);
                Assert.AreEqual("曝光时间", guaranteed.PortDisplay);
            });
        }

        [TestMethod]
        public void Control_SelectCandidate_RejectsUnreachableAndAllowsConditionalAndSelfOutput()
        {
            StaTestHost.Run(() =>
            {
                List<DataLinkCandidate> candidates = CreateB20Candidates();
                DataLinkPickerControl picker = new DataLinkPickerControl
                {
                    Candidates = candidates,
                    ExpectedKinds = new[] { DataLinkValueKind.Any }
                };

                DataLinkCandidate unreachable = candidates.Single(c => c.Expression == "@n_0004:Result");
                Assert.IsFalse(picker.IsSelectableCandidate(unreachable));
                Assert.IsFalse(picker.SelectCandidate(unreachable));
                Assert.IsNull(picker.SelectedExpression);
                Assert.IsNull(picker.SelectedCandidate);

                DataLinkCandidate conditional = candidates.Single(c => c.Expression == "@n_0002:Score");
                Assert.IsTrue(picker.SelectCandidate(conditional));
                Assert.AreEqual("@n_0002:Score", picker.SelectedExpression);
                Assert.AreSame(conditional, picker.SelectedCandidate);

                DataLinkCandidate selfOutput = candidates.Single(c => c.Expression == "@n_0003:Center");
                Assert.IsTrue(picker.SelectCandidate(selfOutput));
                Assert.AreEqual("@n_0003:Center", picker.SelectedExpression);
            });
        }

        [TestMethod]
        public void Control_BackfillExpression_AcceptsReachableAndClearsUnreachable()
        {
            StaTestHost.Run(() =>
            {
                DataLinkPickerControl picker = new DataLinkPickerControl
                {
                    Candidates = CreateB20Candidates(),
                    ExpectedKinds = new[] { DataLinkValueKind.Number }
                };

                picker.SelectedExpression = "@n_0002:Score";
                Assert.AreEqual("@n_0002:Score", picker.SelectedExpression);
                Assert.AreEqual("@n_0002:Score", picker.SelectedCandidate.Expression);

                picker.SelectedExpression = "@n_0004:Result";
                Assert.IsNull(picker.SelectedExpression, "不可达表达式不得回填为有效选择。");
                Assert.IsNull(picker.SelectedCandidate);

                picker.SelectedExpression = "@n_0001:ExposureUs";
                Assert.AreEqual("@n_0001:ExposureUs", picker.SelectedExpression);
            });
        }

        [TestMethod]
        public void Control_ShowIncompatibleFalse_StillListsUnreachableAsUnselectable()
        {
            StaTestHost.Run(() =>
            {
                DataLinkPickerControl picker = new DataLinkPickerControl
                {
                    Candidates = CreateB20Candidates(),
                    ExpectedKinds = new[] { DataLinkValueKind.Number }
                };

                IReadOnlyList<DataLinkCandidateEntry> entries = picker.GetFilteredEntries();
                Assert.AreEqual(5, entries.Count);
                DataLinkCandidateEntry unreachable = entries.Single(e => e.Expression == "@n_0004:Result");
                Assert.IsTrue(unreachable.IsCompatible);
                Assert.IsFalse(unreachable.IsSelectable);
                Assert.AreEqual(4, entries.Count(e => e.IsSelectable));
            });
        }

        [TestMethod]
        public void Control_Search_MatchesDisplayLabelAndNodeId()
        {
            StaTestHost.Run(() =>
            {
                DataLinkPickerControl picker = new DataLinkPickerControl
                {
                    Candidates = CreateB20Candidates(),
                    ExpectedKinds = new[] { DataLinkValueKind.Any }
                };

                picker.SearchText = "曝光";
                Assert.AreEqual(1, picker.GetFilteredCandidates().Count);
                Assert.AreEqual("@n_0001:ExposureUs", picker.GetFilteredCandidates()[0].Expression);

                picker.SearchText = "n_0003";
                Assert.AreEqual(1, picker.GetFilteredCandidates().Count);
                Assert.AreEqual("@n_0003:Center", picker.GetFilteredCandidates()[0].Expression);

                picker.SearchText = "圆心";
                Assert.AreEqual(1, picker.GetFilteredCandidates().Count);
                Assert.AreEqual("@n_0003:Center", picker.GetFilteredCandidates()[0].Expression);

                picker.SearchText = "no-such-port";
                Assert.AreEqual(0, picker.GetFilteredCandidates().Count);
            });
        }

        [TestMethod]
        public void Control_Template_DisablesUnreachableItemAndShowsFriendlySelectedSummary()
        {
            StaTestHost.Run(() =>
            {
                ResourceDictionary generic = ThemeTestHelper.Load(ThemeTestHelper.GenericUri);
                DataLinkPickerControl picker = new DataLinkPickerControl
                {
                    Candidates = CreateB20Candidates(),
                    ExpectedKinds = new[] { DataLinkValueKind.Any },
                    SelectedExpression = "@n_0001:Image"
                };
                ThemeTestHelper.ApplyThemeAndStyle(picker, generic, VeyoraThemeMode.Dark);
                Assert.IsTrue(picker.ApplyTemplate());
                ThemeTestHelper.Arrange(picker, 900.0, 560.0);

                TextBlock selectedText = picker.Template.FindName("PART_SelectedExpressionText", picker) as TextBlock;
                Assert.IsNotNull(selectedText);
                Assert.AreEqual("图像采集0.图像 (@n_0001:Image)", selectedText.Text);

                ListBox candidateList = picker.Template.FindName("PART_CandidateList", picker) as ListBox;
                Assert.IsNotNull(candidateList);
                Assert.AreEqual(8, candidateList.Items.Count);
                IReadOnlyList<DataLinkCandidateEntry> entries = picker.GetFilteredEntries();
                int unreachableIndex = -1;
                int conditionalIndex = -1;
                for (int i = 0; i < entries.Count; i++)
                {
                    if (entries[i].Expression == "@n_0004:Result")
                    {
                        unreachableIndex = i;
                    }
                    else if (entries[i].Expression == "@n_0002:Score")
                    {
                        conditionalIndex = i;
                    }
                }

                Assert.IsTrue(unreachableIndex >= 0);
                Assert.IsTrue(conditionalIndex >= 0);
                ListBoxItem unreachableItem = candidateList.ItemContainerGenerator.ContainerFromIndex(unreachableIndex) as ListBoxItem;
                ListBoxItem conditionalItem = candidateList.ItemContainerGenerator.ContainerFromIndex(conditionalIndex) as ListBoxItem;
                Assert.IsNotNull(unreachableItem, "未生成不可达候选的列表容器。");
                Assert.IsNotNull(conditionalItem, "未生成条件分支候选的列表容器。");
                Assert.IsFalse(unreachableItem.IsEnabled, "不可达候选项必须灰显禁用。");
                Assert.IsTrue(conditionalItem.IsEnabled, "条件分支候选项必须可选。");
            });
        }

        // ============================ DataLinkPickerDialog ============================

        [TestMethod]
        public void Dialog_Confirm_AcceptsReachableIdExpressionAndRejectsUnreachable()
        {
            StaTestHost.Run(() =>
            {
                List<DataLinkCandidate> candidates = CreateB20Candidates();

                DataLinkPickerDialog conditionalDialog = new DataLinkPickerDialog(candidates, new[] { DataLinkValueKind.Any }, "@n_0002:Score");
                Assert.AreEqual("@n_0002:Score", conditionalDialog.Picker.SelectedExpression);
                conditionalDialog.Confirm();
                Assert.AreEqual("@n_0002:Score", conditionalDialog.ResultExpression);

                DataLinkPickerDialog unreachableDialog = new DataLinkPickerDialog(candidates, new[] { DataLinkValueKind.Any }, "@n_0004:Result");
                Assert.IsNull(unreachableDialog.Picker.SelectedExpression, "不可达的初始表达式不得成为有效选择。");
                unreachableDialog.SelectedExpression = "@n_0004:Result";
                unreachableDialog.Confirm();
                Assert.IsNull(unreachableDialog.ResultExpression, "不可达表达式不得被确认返回。");
            });
        }

        [TestMethod]
        public void Dialog_Cancel_WithIdExpression_IsZeroSideEffect()
        {
            StaTestHost.Run(() =>
            {
                DataLinkPickerDialog dialog = new DataLinkPickerDialog(CreateB20Candidates(), new[] { DataLinkValueKind.Any }, "@n_0001:Image");
                Assert.AreEqual("@n_0001:Image", dialog.Picker.SelectedExpression);
                dialog.SelectedExpression = "@n_0002:Score";
                dialog.Cancel();

                Assert.IsNull(dialog.ResultExpression);
                Assert.AreEqual("@n_0001:Image", dialog.InitialExpression);
                Assert.AreEqual("@n_0002:Score", dialog.SelectedExpression);
            });
        }

        // ============================ DataLinkPickerBox ============================

        [TestMethod]
        public void Box_IdExpression_ShowsFriendlyLabelFromMatchingCandidate()
        {
            StaTestHost.Run(() =>
            {
                TestPickerBox box = new TestPickerBox
                {
                    Candidates = CreateB20Candidates(),
                    SelectedExpression = "@n_0001:Image"
                };

                Assert.IsFalse(box.IsDanglingReference);
                Assert.AreEqual("图像采集0.图像 (@n_0001:Image)", box.DisplayText);
                Assert.AreEqual("Image", box.SelectedTypeText);
                Assert.IsNotNull(box.ResolveSelectedCandidate());
                Assert.AreEqual("@n_0001:Image", box.ResolveSelectedCandidate().Expression);
            });
        }

        [TestMethod]
        public void Box_MissingIdCandidate_MarksDanglingReferenceAndRendersRed()
        {
            StaTestHost.Run(() =>
            {
                ResourceDictionary generic = ThemeTestHelper.Load(ThemeTestHelper.GenericUri);
                ResourceDictionary light = ThemeTestHelper.Load(ThemeTestHelper.ThemeLightUri);
                TestPickerBox box = new TestPickerBox
                {
                    Candidates = CreateB20Candidates(),
                    SelectedExpression = "@n_9999:Image"
                };
                ThemeTestHelper.ApplyThemeAndStyle(box, generic, VeyoraThemeMode.Light);
                Assert.IsTrue(box.ApplyTemplate());

                Assert.IsTrue(box.IsDanglingReference);
                Assert.AreEqual("@n_9999:Image", box.DisplayText);
                Assert.AreEqual("未知类型", box.SelectedTypeText);
                Assert.IsNull(box.ResolveSelectedCandidate());

                TextBox expressionBox = box.Template.FindName("ExpressionBox", box) as TextBox;
                TextBlock danglingBadge = box.Template.FindName("DanglingBadge", box) as TextBlock;
                Assert.IsNotNull(expressionBox);
                Assert.IsNotNull(danglingBadge);
                Assert.AreEqual("@n_9999:Image", expressionBox.Text);
                Assert.AreEqual(Visibility.Visible, danglingBadge.Visibility);
                Assert.AreEqual("悬空引用", danglingBadge.Text);
                Assert.AreEqual(
                    ((SolidColorBrush)light["Brush.Status.Ng.Text"]).Color,
                    ((SolidColorBrush)expressionBox.Foreground).Color,
                    "悬空引用文本必须标红。");
                Assert.AreEqual(
                    ((SolidColorBrush)light["Brush.Status.Ng.Solid"]).Color,
                    ((SolidColorBrush)expressionBox.BorderBrush).Color,
                    "悬空引用输入框边框必须标红。");
            });
        }

        [TestMethod]
        public void Box_ResolvedIdExpression_TemplateShowsFriendlyLabelWithoutDanglingBadge()
        {
            StaTestHost.Run(() =>
            {
                ResourceDictionary generic = ThemeTestHelper.Load(ThemeTestHelper.GenericUri);
                ResourceDictionary light = ThemeTestHelper.Load(ThemeTestHelper.ThemeLightUri);
                TestPickerBox box = new TestPickerBox
                {
                    Candidates = CreateB20Candidates(),
                    SelectedExpression = "@n_0001:Image"
                };
                ThemeTestHelper.ApplyThemeAndStyle(box, generic, VeyoraThemeMode.Light);
                Assert.IsTrue(box.ApplyTemplate());

                TextBox expressionBox = box.Template.FindName("ExpressionBox", box) as TextBox;
                TextBlock danglingBadge = box.Template.FindName("DanglingBadge", box) as TextBlock;
                Assert.AreEqual("图像采集0.图像 (@n_0001:Image)", expressionBox.Text);
                Assert.AreEqual(Visibility.Collapsed, danglingBadge.Visibility);
                Assert.AreEqual(
                    ((SolidColorBrush)light["Brush.Text.Primary"]).Color,
                    ((SolidColorBrush)expressionBox.Foreground).Color);
            });
        }

        [TestMethod]
        public void Box_LegacyExpression_KeepsRawDisplayText()
        {
            StaTestHost.Run(() =>
            {
                TestPickerBox box = new TestPickerBox
                {
                    Candidates = CreateB20Candidates(),
                    SelectedExpression = "Camera0:Image"
                };

                Assert.IsFalse(box.IsDanglingReference);
                Assert.AreEqual("Camera0:Image", box.DisplayText);
                Assert.AreEqual("HImage", box.SelectedTypeText);
            });
        }

        [TestMethod]
        public void Box_IsReadOnly_DisablesPickAndClearCommands()
        {
            StaTestHost.Run(() =>
            {
                TestPickerBox box = new TestPickerBox
                {
                    Candidates = CreateB20Candidates(),
                    SelectedExpression = "@n_0001:Image"
                };

                Assert.IsTrue(box.PickCommand.CanExecute(null));
                Assert.IsTrue(box.ClearCommand.CanExecute(null));

                box.IsReadOnly = true;

                Assert.IsFalse(box.PickCommand.CanExecute(null));
                Assert.IsFalse(box.ClearCommand.CanExecute(null));

                box.IsReadOnly = false;
                Assert.IsTrue(box.PickCommand.CanExecute(null));
                Assert.IsTrue(box.ClearCommand.CanExecute(null));
            });
        }

        // ============================ ParameterValueEditorControl ============================

        [TestMethod]
        public void ParameterValueEditor_DefaultsAndModeMetadata()
        {
            StaTestHost.Run(() =>
            {
                ParameterValueEditorControl editor = new ParameterValueEditorControl();

                Assert.AreEqual(ParameterValueMode.Literal, editor.Mode);
                Assert.AreEqual(string.Empty, editor.LiteralText);
                Assert.IsNull(editor.LinkExpression);
                Assert.AreEqual(string.Empty, editor.UnitText);
                Assert.IsFalse(editor.IsReadOnly);
                Assert.AreEqual(string.Empty, editor.ValidationMessage);
                Assert.IsFalse(editor.HasValidationError);
                Assert.AreEqual(string.Empty, editor.LinkDisplayText);
                Assert.AreEqual(ParameterValueEditorControl.NoSelectionTypeText, editor.LinkTypeText);
                Assert.IsFalse(editor.IsDanglingLink);
                Assert.AreEqual(ParameterValueEditorControl.LiteralModeToggleToolTip, editor.ToggleToolTip);
                Assert.IsFalse(editor.ClearLinkCommand.CanExecute(null));
            });
        }

        [TestMethod]
        public void ParameterValueEditor_ToggleSwitch_PreservesBothSlotCaches()
        {
            StaTestHost.Run(() =>
            {
                ParameterValueEditorControl editor = new ParameterValueEditorControl
                {
                    Candidates = CreateB20Candidates(),
                    ExpectedKinds = new[] { DataLinkValueKind.Number },
                    LiteralText = "1.25",
                    LinkExpression = "@n_0001:ExposureUs"
                };

                Assert.IsTrue(editor.ToggleModeCommand.CanExecute(null));
                Assert.AreEqual("图像采集0.曝光时间 (@n_0001:ExposureUs)", editor.LinkDisplayText);
                Assert.AreEqual("Number (us)", editor.LinkTypeText);
                Assert.IsFalse(editor.IsDanglingLink);

                editor.ToggleModeCommand.Execute(null);
                Assert.AreEqual(ParameterValueMode.Link, editor.Mode);
                Assert.AreEqual(ParameterValueEditorControl.LinkModeToggleToolTip, editor.ToggleToolTip);
                Assert.AreEqual("1.25", editor.LiteralText, "切到链接模式不得清空直接值槽位缓存。");
                Assert.AreEqual("@n_0001:ExposureUs", editor.LinkExpression);

                editor.ToggleModeCommand.Execute(null);
                Assert.AreEqual(ParameterValueMode.Literal, editor.Mode);
                Assert.AreEqual(ParameterValueEditorControl.LiteralModeToggleToolTip, editor.ToggleToolTip);
                Assert.AreEqual("1.25", editor.LiteralText);
                Assert.AreEqual("@n_0001:ExposureUs", editor.LinkExpression, "切回直接值不得丢失链接槽位缓存。");

                editor.ToggleModeCommand.Execute(null);
                editor.ToggleModeCommand.Execute(null);
                Assert.AreEqual("1.25", editor.LiteralText);
                Assert.AreEqual("@n_0001:ExposureUs", editor.LinkExpression);
            });
        }

        [TestMethod]
        public void ParameterValueEditor_PickConfirm_UpdatesLinkAndSwitchesToLinkMode()
        {
            StaTestHost.Run(() =>
            {
                TestParameterValueEditor editor = new TestParameterValueEditor
                {
                    Candidates = CreateB20Candidates(),
                    ExpectedKinds = new[] { DataLinkValueKind.Number },
                    LiteralText = "2.5",
                    NextPickerResult = "@n_0002:Score"
                };

                Assert.AreEqual(ParameterValueMode.Literal, editor.Mode);
                Assert.IsTrue(editor.PickLinkCommand.CanExecute(null));

                editor.PickLinkCommand.Execute(null);

                Assert.AreEqual(1, editor.PickerOpenCount);
                Assert.AreEqual(ParameterValueMode.Link, editor.Mode);
                Assert.AreEqual("@n_0002:Score", editor.LinkExpression);
                Assert.AreEqual("匹配1.分数 (@n_0002:Score)", editor.LinkDisplayText);
                Assert.AreEqual("Number", editor.LinkTypeText);
                Assert.AreEqual("2.5", editor.LiteralText);
                Assert.IsTrue(editor.ClearLinkCommand.CanExecute(null));
            });
        }

        [TestMethod]
        public void ParameterValueEditor_PickCancel_KeepsOriginalModeAndExpression()
        {
            StaTestHost.Run(() =>
            {
                TestParameterValueEditor linkEditor = new TestParameterValueEditor
                {
                    Candidates = CreateB20Candidates(),
                    ExpectedKinds = new[] { DataLinkValueKind.Number },
                    Mode = ParameterValueMode.Link,
                    LiteralText = "1.25",
                    LinkExpression = "@n_0001:ExposureUs",
                    NextPickerResult = null
                };

                linkEditor.PickLinkCommand.Execute(null);

                Assert.AreEqual(1, linkEditor.PickerOpenCount);
                Assert.AreEqual(ParameterValueMode.Link, linkEditor.Mode, "取消不得改变原模式。");
                Assert.AreEqual("@n_0001:ExposureUs", linkEditor.LinkExpression, "取消不得改变原链接表达式。");
                Assert.AreEqual("1.25", linkEditor.LiteralText);
                Assert.AreEqual("图像采集0.曝光时间 (@n_0001:ExposureUs)", linkEditor.LinkDisplayText);

                TestParameterValueEditor literalEditor = new TestParameterValueEditor
                {
                    Candidates = CreateB20Candidates(),
                    ExpectedKinds = new[] { DataLinkValueKind.Number },
                    Mode = ParameterValueMode.Literal,
                    LiteralText = "3.5",
                    LinkExpression = "@n_0002:Score",
                    NextPickerResult = null
                };

                literalEditor.PickLinkCommand.Execute(null);

                Assert.AreEqual(1, literalEditor.PickerOpenCount);
                Assert.AreEqual(ParameterValueMode.Literal, literalEditor.Mode, "直接值模式下取消选源必须保持原模式。");
                Assert.AreEqual("@n_0002:Score", literalEditor.LinkExpression);
                Assert.AreEqual("3.5", literalEditor.LiteralText);
            });
        }

        [TestMethod]
        public void ParameterValueEditor_ClearLink_AndReadOnly_DisablesEditingAndSwitching()
        {
            StaTestHost.Run(() =>
            {
                TestParameterValueEditor editor = new TestParameterValueEditor
                {
                    Candidates = CreateB20Candidates(),
                    Mode = ParameterValueMode.Link,
                    LinkExpression = "@n_0001:ExposureUs",
                    LiteralText = "1.25"
                };

                Assert.IsTrue(editor.ClearLinkCommand.CanExecute(null));
                editor.ClearLinkCommand.Execute(null);

                Assert.IsNull(editor.LinkExpression);
                Assert.AreEqual(string.Empty, editor.LinkDisplayText);
                Assert.AreEqual(ParameterValueEditorControl.NoSelectionTypeText, editor.LinkTypeText);
                Assert.IsFalse(editor.IsDanglingLink, "空链接不是悬空引用。");
                Assert.IsFalse(editor.ClearLinkCommand.CanExecute(null));
                Assert.AreEqual(ParameterValueMode.Link, editor.Mode, "清除链接不得擅自切换模式。");

                editor.LinkExpression = "@n_0001:ExposureUs";
                editor.IsReadOnly = true;

                Assert.IsFalse(editor.ToggleModeCommand.CanExecute(null));
                Assert.IsFalse(editor.PickLinkCommand.CanExecute(null));
                Assert.IsFalse(editor.ClearLinkCommand.CanExecute(null));

                editor.ToggleModeCommand.Execute(null);
                editor.PickLinkCommand.Execute(null);
                editor.ClearLinkCommand.Execute(null);

                Assert.AreEqual(ParameterValueMode.Link, editor.Mode, "只读模式必须禁止切换。");
                Assert.AreEqual(0, editor.PickerOpenCount, "只读模式不得打开链接选择器。");
                Assert.AreEqual("@n_0001:ExposureUs", editor.LinkExpression, "只读模式必须禁止清除。");
            });
        }

        [TestMethod]
        public void ParameterValueEditor_Template_SwitchesPanelsAndSyncsLiteralInput()
        {
            StaTestHost.Run(() =>
            {
                ResourceDictionary generic = ThemeTestHelper.Load(ThemeTestHelper.GenericUri);
                ParameterValueEditorControl editor = new ParameterValueEditorControl
                {
                    Candidates = CreateB20Candidates(),
                    LiteralText = "2.5",
                    LinkExpression = "@n_0001:ExposureUs",
                    UnitText = "px"
                };
                ThemeTestHelper.ApplyThemeAndStyle(editor, generic, VeyoraThemeMode.Light);
                Assert.IsTrue(editor.ApplyTemplate());
                ThemeTestHelper.Arrange(editor, 560.0, 120.0);

                TextBox literalBox = editor.Template.FindName("PART_LiteralBox", editor) as TextBox;
                Grid linkPanel = editor.Template.FindName("PART_LinkPanel", editor) as Grid;
                TextBox linkDisplay = editor.Template.FindName("PART_LinkDisplay", editor) as TextBox;
                TextBlock unitText = editor.Template.FindName("PART_UnitText", editor) as TextBlock;
                Assert.IsNotNull(literalBox);
                Assert.IsNotNull(linkPanel);
                Assert.IsNotNull(linkDisplay);
                Assert.IsNotNull(unitText);

                Assert.AreEqual(Visibility.Visible, literalBox.Visibility);
                Assert.AreEqual(Visibility.Collapsed, linkPanel.Visibility);
                Assert.AreEqual("2.5", literalBox.Text);
                Assert.AreEqual("px", unitText.Text);

                literalBox.Text = "3.75";
                Assert.AreEqual("3.75", editor.LiteralText, "直接值输入必须双向回写 LiteralText。");

                editor.ToggleModeCommand.Execute(null);
                Assert.AreEqual(Visibility.Collapsed, literalBox.Visibility);
                Assert.AreEqual(Visibility.Visible, linkPanel.Visibility);
                Assert.AreEqual("图像采集0.曝光时间 (@n_0001:ExposureUs)", linkDisplay.Text);
                Assert.AreEqual("3.75", editor.LiteralText);
                Assert.AreEqual("3.75", literalBox.Text, "隐藏的直接值槽位必须保留手填数值。");

                editor.ToggleModeCommand.Execute(null);
                Assert.AreEqual(Visibility.Visible, literalBox.Visibility);
                Assert.AreEqual(Visibility.Collapsed, linkPanel.Visibility);
                Assert.AreEqual("3.75", literalBox.Text);
            });
        }

        [TestMethod]
        public void ParameterValueEditor_Template_DanglingLinkAndValidationErrorRenderClearly()
        {
            StaTestHost.Run(() =>
            {
                ResourceDictionary generic = ThemeTestHelper.Load(ThemeTestHelper.GenericUri);
                ResourceDictionary light = ThemeTestHelper.Load(ThemeTestHelper.ThemeLightUri);
                TestParameterValueEditor editor = new TestParameterValueEditor
                {
                    Candidates = CreateB20Candidates(),
                    Mode = ParameterValueMode.Link,
                    LinkExpression = "@n_9999:Missing",
                    ValidationMessage = "数值必须在 0~100 之间",
                    HasValidationError = true
                };
                ThemeTestHelper.ApplyThemeAndStyle(editor, generic, VeyoraThemeMode.Light);
                Assert.IsTrue(editor.ApplyTemplate());
                ThemeTestHelper.Arrange(editor, 560.0, 120.0);

                Assert.IsTrue(editor.IsDanglingLink);
                Assert.AreEqual("@n_9999:Missing", editor.LinkDisplayText);
                Assert.AreEqual(ParameterValueEditorControl.UnknownTypeText, editor.LinkTypeText);

                TextBox linkDisplay = editor.Template.FindName("PART_LinkDisplay", editor) as TextBox;
                TextBlock danglingBadge = editor.Template.FindName("PART_DanglingBadge", editor) as TextBlock;
                TextBlock validationText = editor.Template.FindName("PART_ValidationText", editor) as TextBlock;
                Assert.AreEqual("@n_9999:Missing", linkDisplay.Text);
                Assert.AreEqual(Visibility.Visible, danglingBadge.Visibility);
                Assert.AreEqual(ParameterValueEditorControl.DanglingReferenceText, danglingBadge.Text);
                Assert.AreEqual(
                    ((SolidColorBrush)light["Brush.Status.Ng.Text"]).Color,
                    ((SolidColorBrush)linkDisplay.Foreground).Color);
                Assert.AreEqual(Visibility.Visible, validationText.Visibility);
                Assert.AreEqual("数值必须在 0~100 之间", validationText.Text);
                Assert.AreEqual(
                    ((SolidColorBrush)light["Brush.Status.Ng.Text"]).Color,
                    ((SolidColorBrush)validationText.Foreground).Color);

                editor.HasValidationError = false;
                Assert.AreEqual(Visibility.Collapsed, validationText.Visibility);
            });
        }

        // ============================ ParameterFieldRow ============================

        [TestMethod]
        public void FieldRow_ErrorState_ShowsRedFrameAndMessage()
        {
            StaTestHost.Run(() =>
            {
                ResourceDictionary generic = ThemeTestHelper.Load(ThemeTestHelper.GenericUri);
                ResourceDictionary light = ThemeTestHelper.Load(ThemeTestHelper.ThemeLightUri);
                TextBox input = new TextBox();
                ParameterFieldRow row = new ParameterFieldRow
                {
                    Label = "最小分数",
                    FieldKey = "mMinScore",
                    IsRequired = true,
                    UnitText = "分数",
                    ValidationMessage = "必须大于 0.5",
                    HasError = false,
                    Content = input
                };
                ThemeTestHelper.ApplyThemeAndStyle(row, generic, VeyoraThemeMode.Light);
                Assert.IsTrue(row.ApplyTemplate());
                ThemeTestHelper.Arrange(row, 520.0, 80.0);

                TextBlock labelText = row.Template.FindName("LabelText", row) as TextBlock;
                TextBlock requiredMark = row.Template.FindName("RequiredMark", row) as TextBlock;
                TextBlock unitLabel = row.Template.FindName("UnitLabel", row) as TextBlock;
                TextBlock errorText = row.Template.FindName("ErrorText", row) as TextBlock;
                Border contentFrame = row.Template.FindName("ContentFrame", row) as Border;
                ContentPresenter contentPresenter = row.Template.FindName("PART_Content", row) as ContentPresenter;
                Assert.IsNotNull(labelText);
                Assert.IsNotNull(requiredMark);
                Assert.IsNotNull(unitLabel);
                Assert.IsNotNull(errorText);
                Assert.IsNotNull(contentFrame);
                Assert.IsNotNull(contentPresenter);

                Assert.AreEqual("最小分数", labelText.Text);
                Assert.AreEqual(Visibility.Visible, requiredMark.Visibility);
                Assert.AreEqual("分数", unitLabel.Text);
                Assert.IsTrue(ReferenceEquals(input, row.Content));
                Assert.AreEqual(Visibility.Collapsed, errorText.Visibility);
                Assert.AreEqual(0, ((SolidColorBrush)contentFrame.BorderBrush).Color.A, "无错误时外框应为透明。");

                row.HasError = true;

                Assert.AreEqual(Visibility.Visible, errorText.Visibility);
                Assert.AreEqual("必须大于 0.5", errorText.Text);
                Assert.AreEqual(
                    ((SolidColorBrush)light["Brush.Status.Ng.Solid"]).Color,
                    ((SolidColorBrush)contentFrame.BorderBrush).Color,
                    "出错时必须显示红色外框。");
                Assert.AreEqual(
                    ((SolidColorBrush)light["Brush.Status.Ng.Text"]).Color,
                    ((SolidColorBrush)errorText.Foreground).Color,
                    "错误文案必须标红。");
                Assert.AreEqual(
                    ((SolidColorBrush)light["Brush.Status.Ng.Text"]).Color,
                    ((SolidColorBrush)labelText.Foreground).Color);

                row.HasError = false;
                Assert.AreEqual(Visibility.Collapsed, errorText.Visibility);
                Assert.AreEqual(0, ((SolidColorBrush)contentFrame.BorderBrush).Color.A);
            });
        }

        [TestMethod]
        public void FieldRow_FindByFieldKey_FocusesContentIncludingNestedEditor()
        {
            StaTestHost.Run(() =>
            {
                ResourceDictionary generic = ThemeTestHelper.Load(ThemeTestHelper.GenericUri);

                StackPanel root = new StackPanel();
                ParameterFieldRow scoreRow = new ParameterFieldRow
                {
                    Label = "最小分数",
                    FieldKey = "mMinScore",
                    Content = new TextBox()
                };
                ParameterValueEditorControl editor = new ParameterValueEditorControl
                {
                    Candidates = CreateB20Candidates(),
                    LiteralText = "3.75"
                };
                ThemeTestHelper.ApplyThemeAndStyle(editor, generic, VeyoraThemeMode.Light);
                ParameterFieldRow thresholdRow = new ParameterFieldRow
                {
                    Label = "阈值",
                    FieldKey = "mThreshold",
                    Content = editor
                };
                root.Children.Add(scoreRow);
                root.Children.Add(thresholdRow);

                ThemeTestHelper.ApplyThemeAndStyle(scoreRow, generic, VeyoraThemeMode.Light);
                ThemeTestHelper.ApplyThemeAndStyle(thresholdRow, generic, VeyoraThemeMode.Light);
                Assert.IsTrue(scoreRow.ApplyTemplate());
                Assert.IsTrue(thresholdRow.ApplyTemplate());
                ThemeTestHelper.Arrange(root, 640.0, 200.0);

                Assert.AreSame(thresholdRow, ParameterFieldRow.FindByFieldKey(root, "mThreshold"));
                Assert.AreSame(scoreRow, ParameterFieldRow.FindByFieldKey(root, "mMinScore"));
                Assert.IsNull(ParameterFieldRow.FindByFieldKey(root, "missing"));
                Assert.IsNull(ParameterFieldRow.FindByFieldKey(null, "mMinScore"));

                Assert.IsTrue(ParameterFieldRow.TryFocusField(root, "mMinScore"));
                DependencyObject scoreScope = scoreRow.Template.FindName("PART_Root", scoreRow) as DependencyObject;
                Assert.IsNotNull(scoreScope);
                Assert.AreSame(scoreRow.Content, FocusManager.GetFocusedElement(scoreScope), "按 FieldKey 定位后逻辑焦点必须落在内容输入框。");

                Assert.IsTrue(ParameterFieldRow.TryFocusField(root, "mThreshold"));
                DependencyObject thresholdScope = thresholdRow.Template.FindName("PART_Root", thresholdRow) as DependencyObject;
                TextBox literalBox = editor.Template.FindName("PART_LiteralBox", editor) as TextBox;
                Assert.AreSame(literalBox, FocusManager.GetFocusedElement(thresholdScope), "嵌套双态编辑控件应聚焦到其直接值输入框。");

                Assert.IsFalse(ParameterFieldRow.TryFocusField(root, "missing"));
            });
        }

        [TestMethod]
        public void FieldRow_FocusContent_ReturnsFalseWhenContentNotFocusable()
        {
            StaTestHost.Run(() =>
            {
                ResourceDictionary generic = ThemeTestHelper.Load(ThemeTestHelper.GenericUri);
                ParameterFieldRow row = new ParameterFieldRow
                {
                    Label = "只读说明",
                    FieldKey = "mNote",
                    Content = new TextBlock { Text = "无输入" }
                };
                ThemeTestHelper.ApplyThemeAndStyle(row, generic, VeyoraThemeMode.Light);
                Assert.IsTrue(row.ApplyTemplate());

                Assert.IsFalse(row.FocusContent());
                Assert.IsFalse(ParameterFieldRow.TryFocusField(row, "mNote"));
            });
        }

        private sealed class TestPickerBox : DataLinkPickerBox
        {
            public int PickerOpenCount;

            protected override void ShowPickerDialog()
            {
                PickerOpenCount++;
            }
        }

        private sealed class TestParameterValueEditor : ParameterValueEditorControl
        {
            public int PickerOpenCount;
            public string NextPickerResult;

            protected override string ShowLinkPickerDialog()
            {
                PickerOpenCount++;
                return NextPickerResult;
            }
        }
    }
}
