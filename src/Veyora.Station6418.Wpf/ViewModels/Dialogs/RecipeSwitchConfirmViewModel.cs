using System;
using System.Globalization;

namespace Veyora.Station6418.Wpf.ViewModels.Dialogs
{
    /// <summary>
    /// 换型二次确认弹窗视图模型：只读展示当前生效配方与目标配方对照、孔位总数变化与换型警告。
    /// 不执行任何切换副作用，确认/取消由弹窗本身以模态结果返回给调用方。
    /// </summary>
    public sealed class RecipeSwitchConfirmViewModel
    {
        /// <summary>换型风险警告固定文案。</summary>
        public const string DefaultWarningText = "换型将清空当前画面与未归档预览缓存，请确认产线已切换对应型号载具与料号";

        /// <summary>创建换型确认内容快照。</summary>
        public RecipeSwitchConfirmViewModel(
            string currentRecipe,
            string targetRecipe,
            int currentHoleCount,
            int targetHoleCount)
        {
            CurrentRecipe = NormalizeRecipe(currentRecipe);
            TargetRecipe = NormalizeRecipe(targetRecipe);
            CurrentHoleCount = currentHoleCount < 0 ? 0 : currentHoleCount;
            TargetHoleCount = targetHoleCount < 0 ? 0 : targetHoleCount;
            int delta = TargetHoleCount - CurrentHoleCount;
            string deltaText;
            if (delta == 0)
            {
                deltaText = "孔数不变";
            }
            else if (delta > 0)
            {
                deltaText = "增加 " + delta.ToString(CultureInfo.InvariantCulture) + " 孔";
            }
            else
            {
                deltaText = "减少 " + (-delta).ToString(CultureInfo.InvariantCulture) + " 孔";
            }

            HoleCountText = string.Format(
                CultureInfo.InvariantCulture,
                "当前 {0} 孔 → 目标 {1} 孔（{2}）",
                CurrentHoleCount,
                TargetHoleCount,
                deltaText);
            WarningText = DefaultWarningText;
        }

        /// <summary>弹窗标题。</summary>
        public string Title
        {
            get { return "换型确认"; }
        }

        /// <summary>当前生效配方名称。</summary>
        public string CurrentRecipe { get; }

        /// <summary>目标配方名称。</summary>
        public string TargetRecipe { get; }

        /// <summary>当前配方孔位数。</summary>
        public int CurrentHoleCount { get; }

        /// <summary>目标配方孔位数。</summary>
        public int TargetHoleCount { get; }

        /// <summary>当前配方孔数展示文本。</summary>
        public string CurrentHoleCountText
        {
            get { return "共 " + CurrentHoleCount.ToString(CultureInfo.InvariantCulture) + " 孔"; }
        }

        /// <summary>目标配方孔数展示文本。</summary>
        public string TargetHoleCountText
        {
            get { return "共 " + TargetHoleCount.ToString(CultureInfo.InvariantCulture) + " 孔"; }
        }

        /// <summary>当前孔数 → 目标孔数变化展示文本。</summary>
        public string HoleCountText { get; }

        /// <summary>醒目警告条文本。</summary>
        public string WarningText { get; }

        private static string NormalizeRecipe(string recipe)
        {
            return string.IsNullOrWhiteSpace(recipe) ? "（未选择）" : recipe.Trim();
        }
    }
}
