using System;
using System.Windows;
using System.Windows.Controls;

namespace Veyora.Studio.Wpf.Editors.Matching
{
    /// <summary>
    /// 模板匹配参数编辑器分页视图：同一视图按 <see cref="EditorTabKey"/> 仅渲染 basic / run / display 之一，
    /// 三个页签实例共享同一个 <see cref="MatchingOperatorEditorViewModel"/>；同时提供字段定位聚焦映射。
    /// </summary>
    public partial class MatchingOperatorEditorView : UserControl
    {
        private string _editorTabKey = MatchingParameterKeys.TabBasic;

        /// <summary>初始化视图并按默认 basic 页签刷新分区可见性。</summary>
        public MatchingOperatorEditorView()
        {
            InitializeComponent();
            UpdateSectionVisibility();
        }

        /// <summary>当前视图承载的页签键（basic / run / display）。</summary>
        public string EditorTabKey
        {
            get { return _editorTabKey; }
            set
            {
                string normalized = string.IsNullOrWhiteSpace(value) ? MatchingParameterKeys.TabBasic : value.Trim();
                if (string.Equals(_editorTabKey, normalized, StringComparison.Ordinal))
                {
                    return;
                }

                _editorTabKey = normalized;
                UpdateSectionVisibility();
            }
        }

        /// <summary>最近一次成功定位聚焦的字段定位键。</summary>
        public string LastFocusedFieldKey { get; private set; }

        /// <summary>按字段定位键聚焦并滚动到对应输入控件；字段不属于当前页签或不存在时返回 false。</summary>
        public bool FocusField(string fieldKey)
        {
            if (string.IsNullOrWhiteSpace(fieldKey))
            {
                return false;
            }

            string trimmed = fieldKey.Trim();
            if (!string.Equals(GetFieldOwnerTab(trimmed), _editorTabKey, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            FrameworkElement target = ResolveFocusTarget(trimmed);
            if (target == null)
            {
                return false;
            }

            LastFocusedFieldKey = trimmed;
            target.BringIntoView();
            target.Focus();
            return true;
        }

        private static string GetFieldOwnerTab(string fieldKey)
        {
            switch (fieldKey)
            {
                case MatchingParameterKeys.KeyImages:
                case MatchingParameterKeys.KeyModelType:
                case MatchingParameterKeys.KeyRoiList:
                case MatchingParameterKeys.KeyThreshold:
                case MatchingParameterKeys.KeyModeCoord:
                    return MatchingParameterKeys.TabBasic;
                case MatchingParameterKeys.KeyMinScore:
                case MatchingParameterKeys.KeyMathNumb:
                case MatchingParameterKeys.KeyMaxOverl:
                case MatchingParameterKeys.KeyGreedDeg:
                case MatchingParameterKeys.KeyStarPhi:
                case MatchingParameterKeys.KeyOverPhi:
                case MatchingParameterKeys.KeyMinScale:
                case MatchingParameterKeys.KeyMaxScale:
                case MatchingParameterKeys.KeyStarLevels:
                case MatchingParameterKeys.KeyOverLevels:
                case MatchingParameterKeys.KeyMinLenght:
                case MatchingParameterKeys.KeySubPixel:
                    return MatchingParameterKeys.TabRun;
                case MatchingParameterKeys.KeyDisplayOverlay:
                case "OkColorHex":
                case "NgColorHex":
                case "LineWidthPx":
                case "FontSizePt":
                    return MatchingParameterKeys.TabDisplay;
                default:
                    return string.Empty;
            }
        }

        private FrameworkElement ResolveFocusTarget(string fieldKey)
        {
            switch (fieldKey)
            {
                case MatchingParameterKeys.KeyImages:
                    return ImageLinkBox;
                case MatchingParameterKeys.KeyModelType:
                    return ModelTypeBox;
                case MatchingParameterKeys.KeyRoiList:
                    return SearchRoiRow1Box;
                case MatchingParameterKeys.KeyThreshold:
                    return OpenTemplateDraftButton;
                case MatchingParameterKeys.KeyModeCoord:
                    return ReferenceCenterPanel;
                case MatchingParameterKeys.KeyMinScore:
                    return MinScoreBox;
                case MatchingParameterKeys.KeyMathNumb:
                    return MatchCountBox;
                case MatchingParameterKeys.KeyMaxOverl:
                    return MaxOverlBox;
                case MatchingParameterKeys.KeyGreedDeg:
                    return GreedDegBox;
                case MatchingParameterKeys.KeyStarPhi:
                    return StartPhiBox;
                case MatchingParameterKeys.KeyOverPhi:
                    return EndPhiBox;
                case MatchingParameterKeys.KeyMinScale:
                    return MinScaleBox;
                case MatchingParameterKeys.KeyMaxScale:
                    return MaxScaleBox;
                case MatchingParameterKeys.KeyStarLevels:
                    return StartLevelsBox;
                case MatchingParameterKeys.KeyOverLevels:
                    return EndLevelsBox;
                case MatchingParameterKeys.KeyMinLenght:
                    return MinLengthBox;
                case MatchingParameterKeys.KeySubPixel:
                    return SubPixelBox;
                case MatchingParameterKeys.KeyDisplayOverlay:
                    return ShowSearchRoiCheckBox;
                case "OkColorHex":
                    return OkColorBox;
                case "NgColorHex":
                    return NgColorBox;
                case "LineWidthPx":
                    return LineWidthBox;
                case "FontSizePt":
                    return FontSizeBox;
                default:
                    return null;
            }
        }

        private void UpdateSectionVisibility()
        {
            if (BasicPanel == null || RunPanel == null || DisplayPanel == null)
            {
                return;
            }

            BasicPanel.Visibility = string.Equals(_editorTabKey, MatchingParameterKeys.TabBasic, StringComparison.OrdinalIgnoreCase)
                ? Visibility.Visible
                : Visibility.Collapsed;
            RunPanel.Visibility = string.Equals(_editorTabKey, MatchingParameterKeys.TabRun, StringComparison.OrdinalIgnoreCase)
                ? Visibility.Visible
                : Visibility.Collapsed;
            DisplayPanel.Visibility = string.Equals(_editorTabKey, MatchingParameterKeys.TabDisplay, StringComparison.OrdinalIgnoreCase)
                ? Visibility.Visible
                : Visibility.Collapsed;
        }

        private void OnOpenTemplateDraftClick(object sender, RoutedEventArgs e)
        {
            var viewModel = DataContext as MatchingOperatorEditorViewModel;
            if (viewModel == null)
            {
                return;
            }

            MatchingTemplateDraftViewModel draftViewModel = viewModel.CreateTemplateDraft();
            if (draftViewModel == null)
            {
                return;
            }

            var window = new MatchingTemplateDraftWindow(draftViewModel);
            Window owner = Window.GetWindow(this);
            if (owner != null && owner.IsVisible)
            {
                window.Owner = owner;
            }

            window.ShowDialog();
        }
    }
}
