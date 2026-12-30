using System.Collections.Generic;
using System.Runtime.Serialization;

using Newtonsoft.Json;
using Newtonsoft.Json.Converters;

namespace Veyora.Station6418.Domain
{
    /// <summary>工站工程配置，不包含运行态或显示用派生字段。</summary>
    public sealed class StationData
    {
        public ScrewSettings Settings { get; set; }

        public PartRecipe Recipe { get; set; }

        public List<PartRecipe> OtherRecipes { get; set; }
    }

    /// <summary>沿用旧工程的枚举序号和中文文本，缺省目标为银色。</summary>
    [JsonConverter(typeof(StringEnumConverter))]
    public enum ScrewColor
    {
        [EnumMember(Value = "银色")]
        Silver = 0,

        [EnumMember(Value = "黑色")]
        Black = 1
    }

    /// <summary>工程级锁付阈值与测量节点引用，供未覆盖的孔位继承。</summary>
    public sealed class ScrewSettings
    {
        public ScrewColor Color { get; set; }

        public double BlackLimit { get; set; }

        public double RadiusTolerance { get; set; }

        public string Datum { get; set; }

        public string Bore { get; set; }

        public string Head { get; set; }

        public string Geometry { get; set; }

        public string Silver { get; set; }
    }

    /// <summary>主备产品共用的持久化配方，保留旧工程中未填写的产品和版本。</summary>
    public sealed class PartRecipe
    {
        public string Product { get; set; }

        public string Revision { get; set; }

        public RecipeLimits Limits { get; set; }

        [JsonProperty("Enabled")]
        public bool IsEnabled { get; set; }

        public string Manifest { get; set; }

        public List<HolePoint> Points { get; set; }

        /// <summary>显示时为未命名的配方提供默认产品名。</summary>
        [JsonIgnore]
        public string ProductName => string.IsNullOrWhiteSpace(Product) ? "默认产品" : Product;

        /// <summary>显示时回退到 V1，不回填原始版本。</summary>
        [JsonIgnore]
        public string Version => string.IsNullOrWhiteSpace(Revision) ? "V1" : Revision;
    }

    /// <summary>null 继承工程值，零值是显式覆盖。</summary>
    public sealed class RecipeLimits
    {
        public double? Pre { get; set; }

        public double? Post { get; set; }

        public double? Black { get; set; }

        public double? Silver { get; set; }

        public double? Glare { get; set; }

        public double? Tolerance { get; set; }
    }

    /// <summary>面和孔号按字符串联合定位，保留前导零。距离覆盖为空时继承产品设置。</summary>
    public sealed class HolePoint
    {
        public TaughtRim Rim { get; set; }

        public string Face { get; set; }

        public string Hole { get; set; }

        public ScrewColor Color { get; set; }

        public double? PreLimit { get; set; }

        public double? PostLimit { get; set; }
    }

    /// <summary>原图像素坐标及示教图尺寸，X 对应列，Y 对应行。</summary>
    public sealed class TaughtRim
    {
        /// <summary>圆心列坐标，原图向右为正，单位为像素。</summary>
        [JsonProperty("X")]
        public double CenterColumnPx { get; set; }

        /// <summary>圆心行坐标，原图向下为正，单位为像素。</summary>
        [JsonProperty("Y")]
        public double CenterRowPx { get; set; }

        /// <summary>外圈半径，单位为原图像素。</summary>
        [JsonProperty("Radius")]
        public double RadiusPx { get; set; }

        /// <summary>示教原图的列数，用于校验图像尺寸。</summary>
        [JsonProperty("Width")]
        public int ImageWidthPx { get; set; }

        /// <summary>示教原图的行数，用于校验图像尺寸。</summary>
        [JsonProperty("Height")]
        public int ImageHeightPx { get; set; }
    }
}
