using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;

using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

using Veyora.Core;

namespace Veyora.Flow
{
    /// <summary>
    /// 只读参数绑定器：把 <see cref="ProjectNode.Parameters"/> 解析为强类型不可变 DTO，
    /// 同时兼容旧工程导出的历史参数键与新标准 camelCase 键，绝不修改节点原始参数对象。
    /// </summary>
    public static class NodeParameterBinder
    {
        private const string ConditionLinkSentinel = "数据链接";

        /// <summary>
        /// 按节点类型分派绑定并校验参数；仅验证可绑定性，不返回具体 DTO。
        /// </summary>
        public static OperationResult Bind(ProjectNode node, FlowRunOverrides overrides = null)
        {
            if (node == null)
            {
                return OperationResult.Fail(OperationFailureKind.ValidationError, "PARAM_NODE_NULL", "待绑定节点不能为空。");
            }

            switch (node.ToolTypeId)
            {
                case ToolTypeIds.Camera:
                    return BindCamera(node, overrides);
                case ToolTypeIds.Matching:
                    return BindMatching(node, overrides);
                case ToolTypeIds.PositionCorrection:
                    return BindPositionCorrection(node, overrides);
                case ToolTypeIds.MeasureCircle:
                    return BindMeasureCircle(node, overrides);
                case ToolTypeIds.BuildPp:
                    return BindBuildPp(node, overrides);
                case ToolTypeIds.CreateROI:
                    return BindCreateRoi(node, overrides);
                case ToolTypeIds.LumaCheck:
                    return BindLumaCheck(node, overrides);
                case ToolTypeIds.Condition:
                    return BindCondition(node, overrides);
                case ToolTypeIds.Loop:
                    return BindLoop(node, overrides);
                case ToolTypeIds.Assign:
                    return BindAssign(node, overrides);
                case ToolTypeIds.DataCompute:
                    return BindDataCompute(node, overrides);
                case ToolTypeIds.Delay:
                    return BindDelay(node, overrides);
                case ToolTypeIds.MeasureCalib:
                    return BindMeasureCalib(node, overrides);
                case ToolTypeIds.CalibCoord:
                    return BindCalibCoord(node, overrides);
                case ToolTypeIds.AffineTransform:
                    return BindAffineTransform(node, overrides);
                default:
                    return OperationResult.Fail(OperationFailureKind.ValidationError, "PARAM_UNKNOWN_TOOL",
                        "节点 " + node.Name + " 的工具类型 " + (node.ToolTypeId ?? "(空)") + " 未注册参数绑定器（需要加载对应工具扩展包）。");
            }
        }

        /// <summary>
        /// 按目标 DTO 类型绑定节点参数，便于上层按强类型泛型读取。
        /// </summary>
        public static OperationResult<TParams> Bind<TParams>(ProjectNode node, FlowRunOverrides overrides = null)
            where TParams : class
        {
            Type target = typeof(TParams);
            if (target == typeof(CameraNodeParams))
            {
                return (OperationResult<TParams>)(object)BindCamera(node, overrides);
            }

            if (target == typeof(MatchingNodeParams))
            {
                return (OperationResult<TParams>)(object)BindMatching(node, overrides);
            }

            if (target == typeof(PositionCorrectionNodeParams))
            {
                return (OperationResult<TParams>)(object)BindPositionCorrection(node, overrides);
            }

            if (target == typeof(MeasureCircleNodeParams))
            {
                return (OperationResult<TParams>)(object)BindMeasureCircle(node, overrides);
            }

            if (target == typeof(BuildPpNodeParams))
            {
                return (OperationResult<TParams>)(object)BindBuildPp(node, overrides);
            }

            if (target == typeof(CreateRoiNodeParams))
            {
                return (OperationResult<TParams>)(object)BindCreateRoi(node, overrides);
            }

            if (target == typeof(LumaCheckNodeParams))
            {
                return (OperationResult<TParams>)(object)BindLumaCheck(node, overrides);
            }

            if (target == typeof(ConditionNodeParams))
            {
                return (OperationResult<TParams>)(object)BindCondition(node, overrides);
            }

            if (target == typeof(LoopNodeParams))
            {
                return (OperationResult<TParams>)(object)BindLoop(node, overrides);
            }

            if (target == typeof(AssignNodeParams))
            {
                return (OperationResult<TParams>)(object)BindAssign(node, overrides);
            }

            if (target == typeof(DataComputeNodeParams))
            {
                return (OperationResult<TParams>)(object)BindDataCompute(node, overrides);
            }

            if (target == typeof(DelayNodeParams))
            {
                return (OperationResult<TParams>)(object)BindDelay(node, overrides);
            }

            if (target == typeof(MeasureCalibNodeParams))
            {
                return (OperationResult<TParams>)(object)BindMeasureCalib(node, overrides);
            }

            if (target == typeof(CalibCoordNodeParams))
            {
                return (OperationResult<TParams>)(object)BindCalibCoord(node, overrides);
            }

            if (target == typeof(AffineTransformNodeParams))
            {
                return (OperationResult<TParams>)(object)BindAffineTransform(node, overrides);
            }

            return OperationResult<TParams>.Fail(OperationFailureKind.ValidationError, "PARAM_UNSUPPORTED_TYPE",
                "不支持的参数 DTO 类型 " + target.Name + "。");
        }

        /// <summary>绑定相机节点参数。</summary>
        public static OperationResult<CameraNodeParams> BindCamera(ProjectNode node, FlowRunOverrides overrides = null)
        {
            OperationResult failure;
            if (!TryValidate(node, ToolTypeIds.Camera, out failure))
            {
                return ToFailure<CameraNodeParams>(failure);
            }

            try
            {
                var reader = new ParameterReader(node, overrides);
                var result = new CameraNodeParams(
                    reader.ReadString(new[] { "mImageSource", "source", "imageSource" }, string.Empty),
                    reader.ReadString(new[] { "mImagePath", "imagePath" }, string.Empty),
                    reader.ReadString(new[] { "mFilePath", "filePath", "directory" }, string.Empty),
                    reader.ReadString(new[] { "mCameraNo", "cameraNo" }, string.Empty),
                    reader.ReadBool(new[] { "mForRead", "forRead" }, false),
                    reader.ReadInt(new[] { "index", "cameraIndex" }, 0),
                    reader.ReadInt(new[] { "mScreen", "screen" }, 0),
                    reader.ReadBool(new[] { "mShowHText", "showText", "showHText" }, false),
                    reader.ReadString(new[] { "mLikeDistCal", "distCalLink", "likeDistCal" }, string.Empty),
                    reader.ReadString(new[] { "mLikeMeasCal", "measCalLink", "likeMeasCal" }, string.Empty));
                return OperationResult<CameraNodeParams>.Ok(result);
            }
            catch (Exception ex)
            {
                return BindingFailure<CameraNodeParams>(node, ex);
            }
        }

        /// <summary>绑定模板匹配节点参数。</summary>
        public static OperationResult<MatchingNodeParams> BindMatching(ProjectNode node, FlowRunOverrides overrides = null)
        {
            OperationResult failure;
            if (!TryValidate(node, ToolTypeIds.Matching, out failure))
            {
                return ToFailure<MatchingNodeParams>(failure);
            }

            try
            {
                var reader = new ParameterReader(node, overrides);
                CoordValueParams originCoord = null;
                JToken coordToken;
                if (reader.TryGetToken(new[] { "mModeCoord", "originCoord", "modeCoord" }, out coordToken))
                {
                    JObject coordObject = ParameterReader.AsObject(coordToken, "mModeCoord");
                    if (coordObject != null)
                    {
                        originCoord = ParseCoord(coordObject);
                    }
                }

                IReadOnlyList<MatchingRoiParams> rois = new ReadOnlyCollection<MatchingRoiParams>(new List<MatchingRoiParams>());
                JToken roiToken;
                if (reader.TryGetToken(new[] { "mRoiList", "rois" }, out roiToken))
                {
                    JArray roiArray = roiToken as JArray;
                    JObject roiObject = roiToken as JObject;
                    if (roiObject != null)
                    {
                        rois = ParseRoiDictionary(roiObject);
                    }
                    else if (roiArray != null)
                    {
                        rois = ParseRoiArray(roiArray);
                    }
                    else if (roiToken != null && roiToken.Type != JTokenType.Null && roiToken.Type != JTokenType.Undefined)
                    {
                        throw new ParameterBindingException("参数 mRoiList 必须为对象或数组。");
                    }
                }

                var result = new MatchingNodeParams(
                    reader.ReadString(new[] { "mImages", "image", "source", "imageLink" }, string.Empty),
                    reader.ReadString(new[] { "mModelType", "modelType" }, string.Empty),
                    originCoord,
                    reader.ReadDouble(new[] { "mMinScore", "minScore" }, 0.0),
                    reader.ReadDouble(new[] { "mMaxOverl", "maxOverlap", "maxOverlaps" }, 0.0),
                    reader.ReadDouble(new[] { "mMinScale", "minScale" }, 1.0),
                    reader.ReadDouble(new[] { "mMaxScale", "maxScale" }, 1.0),
                    reader.ReadDouble(new[] { "mGreedDeg", "greedDeg", "greedinessDeg" }, 0.0),
                    reader.ReadDouble(new[] { "mMinLenght", "minLength" }, 0.0),
                    reader.ReadInt(new[] { "mMathNumb", "matchCount", "mathNumb" }, 1),
                    reader.ReadInt(new[] { "mThreshold", "threshold" }, 0),
                    reader.ReadString(new[] { "mSubPixel", "subPixel" }, string.Empty),
                    reader.ReadDouble(new[] { "mStarPhi", "startPhiDeg", "starPhi" }, 0.0),
                    reader.ReadDouble(new[] { "mOverPhi", "endPhiDeg", "overPhi" }, 0.0),
                    reader.ReadInt(new[] { "mStarLevels", "startLevels", "starLevels" }, 0),
                    reader.ReadInt(new[] { "mOverLevels", "endLevels", "overLevels" }, 0),
                    reader.ReadString(new[] { "mSortType", "sortType" }, string.Empty),
                    reader.ReadString(new[] { "mCompType", "compType" }, string.Empty),
                    reader.ReadString(new[] { "mEditType", "editType" }, string.Empty),
                    reader.ReadString(new[] { "mStarX", "startX", "starX" }, string.Empty),
                    reader.ReadString(new[] { "mStarY", "startY", "starY" }, string.Empty),
                    reader.ReadString(new[] { "mEndX", "endX" }, string.Empty),
                    reader.ReadString(new[] { "mEndY", "endY" }, string.Empty),
                    reader.ReadString(new[] { "mLinkRoi", "linkRoi" }, string.Empty),
                    reader.ReadString(new[] { "mLinkType", "linkType" }, string.Empty),
                    rois);
                return OperationResult<MatchingNodeParams>.Ok(result);
            }
            catch (Exception ex)
            {
                return BindingFailure<MatchingNodeParams>(node, ex);
            }
        }

        /// <summary>绑定位置修正节点参数。</summary>
        public static OperationResult<PositionCorrectionNodeParams> BindPositionCorrection(ProjectNode node, FlowRunOverrides overrides = null)
        {
            OperationResult failure;
            if (!TryValidate(node, ToolTypeIds.PositionCorrection, out failure))
            {
                return ToFailure<PositionCorrectionNodeParams>(failure);
            }

            try
            {
                var reader = new ParameterReader(node, overrides);
                CoordValueParams reference = null;
                JToken referenceToken;
                if (reader.TryGetToken(new[] { "mReference", "reference", "referenceCoord" }, out referenceToken))
                {
                    JObject referenceObject = ParameterReader.AsObject(referenceToken, "mReference");
                    if (referenceObject != null)
                    {
                        reference = ParseCoord(referenceObject);
                    }
                }

                var result = new PositionCorrectionNodeParams(
                    reader.ReadString(new[] { "mImages", "image", "source" }, string.Empty),
                    reader.ReadString(new[] { "mCoordName", "coord", "coordName" }, string.Empty),
                    reference,
                    reader.ReadBool(new[] { "mAngleInDegrees", "angleInDegrees" }, true),
                    reader.ReadBool(new[] { "mCorrectImage", "correctImage" }, true),
                    reader.ReadBool(new[] { "mUseCoord", "useCoord" }, true),
                    reader.ReadDouble(new[] { "mMaxOffsetX", "maxOffsetX" }, 0.0),
                    reader.ReadDouble(new[] { "mMaxOffsetY", "maxOffsetY" }, 0.0),
                    reader.ReadDouble(new[] { "mMaxOffsetPhi", "maxOffsetPhi" }, 0.0),
                    reader.ReadString(new[] { "mPositionX", "positionX" }, string.Empty),
                    reader.ReadString(new[] { "mPositionY", "positionY" }, string.Empty),
                    reader.ReadString(new[] { "mPositionPhi", "positionPhi" }, string.Empty));
                return OperationResult<PositionCorrectionNodeParams>.Ok(result);
            }
            catch (Exception ex)
            {
                return BindingFailure<PositionCorrectionNodeParams>(node, ex);
            }
        }

        /// <summary>绑定测圆节点参数。</summary>
        public static OperationResult<MeasureCircleNodeParams> BindMeasureCircle(ProjectNode node, FlowRunOverrides overrides = null)
        {
            OperationResult failure;
            if (!TryValidate(node, ToolTypeIds.MeasureCircle, out failure))
            {
                return ToFailure<MeasureCircleNodeParams>(failure);
            }

            try
            {
                var reader = new ParameterReader(node, overrides);
                CircleSearchParams circle = null;
                JToken circleToken;
                if (reader.TryGetToken(new[] { "mIntCircle", "circle", "intCircle" }, out circleToken))
                {
                    JObject circleObject = ParameterReader.AsObject(circleToken, "mIntCircle");
                    if (circleObject != null)
                    {
                        circle = ParseCircle(circleObject);
                    }
                }

                CircleMeasureInfoParams measureInfo = null;
                JToken measureToken;
                if (reader.TryGetToken(new[] { "mMeasInfo", "measureInfo", "measInfo" }, out measureToken))
                {
                    JObject measureObject = ParameterReader.AsObject(measureToken, "mMeasInfo");
                    if (measureObject != null)
                    {
                        measureInfo = ParseMeasureInfo(measureObject);
                    }
                }

                var result = new MeasureCircleNodeParams(
                    reader.ReadString(new[] { "mImages", "image", "source" }, string.Empty),
                    reader.ReadString(new[] { "mCoordName", "coord", "coordName" }, string.Empty),
                    circle,
                    measureInfo,
                    reader.ReadBool(new[] { "m_IsCorrect", "isCorrect" }, false));
                return OperationResult<MeasureCircleNodeParams>.Ok(result);
            }
            catch (Exception ex)
            {
                return BindingFailure<MeasureCircleNodeParams>(node, ex);
            }
        }

        /// <summary>绑定点点构建节点参数。</summary>
        public static OperationResult<BuildPpNodeParams> BindBuildPp(ProjectNode node, FlowRunOverrides overrides = null)
        {
            OperationResult failure;
            if (!TryValidate(node, ToolTypeIds.BuildPp, out failure))
            {
                return ToFailure<BuildPpNodeParams>(failure);
            }

            try
            {
                var reader = new ParameterReader(node, overrides);
                var result = new BuildPpNodeParams(
                    reader.ReadString(new[] { "mImages", "image", "source" }, string.Empty),
                    reader.ReadString(new[] { "mPointX1", "pointX1", "x1" }, string.Empty),
                    reader.ReadString(new[] { "mPointY1", "pointY1", "y1" }, string.Empty),
                    reader.ReadString(new[] { "mPointX2", "pointX2", "x2" }, string.Empty),
                    reader.ReadString(new[] { "mPointY2", "pointY2", "y2" }, string.Empty));
                return OperationResult<BuildPpNodeParams>.Ok(result);
            }
            catch (Exception ex)
            {
                return BindingFailure<BuildPpNodeParams>(node, ex);
            }
        }

        /// <summary>绑定创建区域节点参数。</summary>
        public static OperationResult<CreateRoiNodeParams> BindCreateRoi(ProjectNode node, FlowRunOverrides overrides = null)
        {
            OperationResult failure;
            if (!TryValidate(node, ToolTypeIds.CreateROI, out failure))
            {
                return ToFailure<CreateRoiNodeParams>(failure);
            }

            try
            {
                var reader = new ParameterReader(node, overrides);
                CircleSearchParams circle = null;
                JToken circleToken;
                if (reader.TryGetToken(new[] { "mIntCircle", "circle", "intCircle" }, out circleToken))
                {
                    JObject circleObject = ParameterReader.AsObject(circleToken, "mIntCircle");
                    if (circleObject != null)
                    {
                        circle = ParseCircle(circleObject);
                    }
                }

                RotatedRectParams rectangle2 = null;
                JToken rectToken;
                if (reader.TryGetToken(new[] { "mIntRect2", "rectangle2", "rect2" }, out rectToken))
                {
                    JObject rectObject = ParameterReader.AsObject(rectToken, "mIntRect2");
                    if (rectObject != null)
                    {
                        rectangle2 = ParseRotatedRect(rectObject);
                    }
                }

                AxisAlignedRectParams rectangle1 = null;
                JToken rect1Token;
                if (reader.TryGetToken(new[] { "mIntRect1", "rectangle1", "rect1" }, out rect1Token))
                {
                    JObject rect1Object = ParameterReader.AsObject(rect1Token, "mIntRect1");
                    if (rect1Object != null)
                    {
                        rectangle1 = ParseAxisAlignedRect(rect1Object);
                    }
                }

                AnnulusRoiParams annulus = null;
                JToken annulusToken;
                if (reader.TryGetToken(new[] { "mIntAnnulus", "annulus" }, out annulusToken))
                {
                    JObject annulusObject = ParameterReader.AsObject(annulusToken, "mIntAnnulus");
                    if (annulusObject != null)
                    {
                        annulus = ParseAnnulus(annulusObject);
                    }
                }

                LineRoiParams line = null;
                JToken lineToken;
                if (reader.TryGetToken(new[] { "mIntLine", "line" }, out lineToken))
                {
                    JObject lineObject = ParameterReader.AsObject(lineToken, "mIntLine");
                    if (lineObject != null)
                    {
                        line = ParseLineRoi(lineObject);
                    }
                }

                PointRoiParams point = null;
                JToken pointToken;
                if (reader.TryGetToken(new[] { "mIntPoint", "point" }, out pointToken))
                {
                    JObject pointObject = ParameterReader.AsObject(pointToken, "mIntPoint");
                    if (pointObject != null)
                    {
                        point = ParsePointRoi(pointObject);
                    }
                }

                var result = new CreateRoiNodeParams(
                    reader.ReadString(new[] { "mImages", "image", "source" }, string.Empty),
                    reader.ReadString(new[] { "mCoordName", "coord", "coordName" }, string.Empty),
                    circle,
                    rectangle2,
                    reader.ReadInt(new[] { "mROIType", "roiType" }, 0),
                    reader.ReadBool(new[] { "mCropImage", "cropImage" }, false),
                    reader.ReadString(new[] { "mCentreX", "centerX", "centreX" }, string.Empty),
                    reader.ReadString(new[] { "mCentreY", "centerY", "centreY" }, string.Empty),
                    rectangle1,
                    annulus,
                    line,
                    point);
                return OperationResult<CreateRoiNodeParams>.Ok(result);
            }
            catch (Exception ex)
            {
                return BindingFailure<CreateRoiNodeParams>(node, ex);
            }
        }

        /// <summary>绑定亮度检查节点参数。</summary>
        public static OperationResult<LumaCheckNodeParams> BindLumaCheck(ProjectNode node, FlowRunOverrides overrides = null)
        {
            OperationResult failure;
            if (!TryValidate(node, ToolTypeIds.LumaCheck, out failure))
            {
                return ToFailure<LumaCheckNodeParams>(failure);
            }

            try
            {
                var reader = new ParameterReader(node, overrides);
                var result = new LumaCheckNodeParams(
                    reader.ReadString(new[] { "mImages", "image", "source" }, string.Empty),
                    reader.ReadString(new[] { "mRoi", "roi" }, string.Empty),
                    reader.ReadDouble(new[] { "mMinThreshod", "minThreshold", "minThreshod" }, 0.0),
                    reader.ReadDouble(new[] { "mMaxThreshod", "maxThreshold", "maxThreshod" }, 255.0));
                return OperationResult<LumaCheckNodeParams>.Ok(result);
            }
            catch (Exception ex)
            {
                return BindingFailure<LumaCheckNodeParams>(node, ex);
            }
        }

        /// <summary>绑定条件块参数，支持单条件与双条件 AND。</summary>
        public static OperationResult<ConditionNodeParams> BindCondition(ProjectNode node, FlowRunOverrides overrides = null)
        {
            OperationResult failure;
            if (!TryValidate(node, ToolTypeIds.Condition, out failure))
            {
                return ToFailure<ConditionNodeParams>(failure);
            }

            try
            {
                var reader = new ParameterReader(node, overrides);
                object raw;

                string left1 = string.Empty;
                double? leftLiteral1 = null;
                ConditionComparison comparison1 = ConditionComparison.Equals;
                string right1 = string.Empty;
                double? rightLiteral1 = null;
                if (reader.TryGetRaw(new[] { "mFuncStr1", "left", "left1", "operand1", "source1" }, out raw))
                {
                    left1 = ParameterReader.ParseString(raw, "mFuncStr1", string.Empty);
                    leftLiteral1 = TryGetNumberLiteral(raw);
                }

                if (reader.TryGetRaw(new[] { "mFuncType1", "operator", "operator1", "comparison", "comparison1", "type1" }, out raw))
                {
                    comparison1 = ParameterReader.ParseComparison(raw, "mFuncType1");
                }

                if (reader.TryGetRaw(new[] { "mFuncData1", "right", "right1", "value", "value1" }, out raw))
                {
                    right1 = ParameterReader.ParseString(raw, "mFuncData1", string.Empty);
                    rightLiteral1 = TryGetNumberLiteral(raw);
                }

                string left2 = string.Empty;
                double? leftLiteral2 = null;
                ConditionComparison comparison2 = ConditionComparison.Equals;
                string right2 = string.Empty;
                double? rightLiteral2 = null;
                bool left2Present = reader.TryGetRaw(new[] { "mFuncStr2", "left2", "operand2", "source2" }, out raw);
                if (left2Present)
                {
                    left2 = ParameterReader.ParseString(raw, "mFuncStr2", string.Empty);
                    leftLiteral2 = TryGetNumberLiteral(raw);
                }

                bool comparison2Present = reader.TryGetRaw(new[] { "mFuncType2", "operator2", "comparison2", "type2" }, out raw);
                if (comparison2Present)
                {
                    comparison2 = ParameterReader.ParseComparison(raw, "mFuncType2");
                }

                bool right2Present = reader.TryGetRaw(new[] { "mFuncData2", "right2", "value2" }, out raw);
                if (right2Present)
                {
                    right2 = ParameterReader.ParseString(raw, "mFuncData2", string.Empty);
                    rightLiteral2 = TryGetNumberLiteral(raw);
                }

                bool secondConfigured = (left2Present || comparison2Present || right2Present)
                    && !string.IsNullOrWhiteSpace(left2)
                    && !string.Equals(left2.Trim(), ConditionLinkSentinel, StringComparison.Ordinal);

                var first = new ConditionClauseParams(left1, comparison1, right1, leftLiteral1, rightLiteral1);
                var second = secondConfigured ? new ConditionClauseParams(left2, comparison2, right2, leftLiteral2, rightLiteral2) : null;
                return OperationResult<ConditionNodeParams>.Ok(new ConditionNodeParams(first, second));
            }
            catch (Exception ex)
            {
                return BindingFailure<ConditionNodeParams>(node, ex);
            }
        }

        /// <summary>绑定循环块参数。</summary>
        public static OperationResult<LoopNodeParams> BindLoop(ProjectNode node, FlowRunOverrides overrides = null)
        {
            OperationResult failure;
            if (!TryValidate(node, ToolTypeIds.Loop, out failure))
            {
                return ToFailure<LoopNodeParams>(failure);
            }

            try
            {
                var reader = new ParameterReader(node, overrides);
                LoopMode mode = LoopMode.Increment;
                object raw;
                if (reader.TryGetRaw(new[] { "mForMode", "mode", "loopMode" }, out raw))
                {
                    mode = ParameterReader.ParseLoopMode(raw, "mForMode");
                }

                int maxIterations = reader.ReadInt(new[] { "maxIterations", "maxIteration", "limit" }, 0);
                if (maxIterations < 0)
                {
                    throw new ParameterBindingException("参数 maxIterations 不能为负数。");
                }

                var result = new LoopNodeParams(
                    mode,
                    reader.ReadString(new[] { "mStarStr", "start", "startExpression", "from" }, string.Empty),
                    reader.ReadString(new[] { "mOverStr", "end", "endExpression", "to" }, string.Empty),
                    maxIterations);
                return OperationResult<LoopNodeParams>.Ok(result);
            }
            catch (Exception ex)
            {
                return BindingFailure<LoopNodeParams>(node, ex);
            }
        }

        /// <summary>绑定变量赋值节点参数。</summary>
        public static OperationResult<AssignNodeParams> BindAssign(ProjectNode node, FlowRunOverrides overrides = null)
        {
            OperationResult failure;
            if (!TryValidate(node, ToolTypeIds.Assign, out failure))
            {
                return ToFailure<AssignNodeParams>(failure);
            }

            try
            {
                var reader = new ParameterReader(node, overrides);
                string target = reader.ReadString(new[] { "target", "variable", "varName" }, string.Empty);

                object raw;
                bool hasValue = reader.TryGetRaw(new[] { "value", "expression", "source" }, out raw);
                string valueExpression = hasValue ? ParameterReader.ParseString(raw, "value", string.Empty) : string.Empty;
                AssignValueKind literalKind = hasValue ? InferLiteralKind(raw) : AssignValueKind.Auto;
                object literalValue = hasValue ? raw : null;

                AssignValueKind declaredKind = AssignValueKind.Auto;
                if (reader.TryGetRaw(new[] { "valueType", "kind", "type" }, out raw))
                {
                    declaredKind = ParameterReader.ParseAssignKind(raw, "valueType");
                }

                IReadOnlyList<DataComputeLegacyOperation> legacyOperations = ReadLegacyOperations(reader);

                var result = new AssignNodeParams(target, valueExpression, hasValue, declaredKind, literalKind, literalValue, legacyOperations);
                return OperationResult<AssignNodeParams>.Ok(result);
            }
            catch (Exception ex)
            {
                return BindingFailure<AssignNodeParams>(node, ex);
            }
        }

        /// <summary>绑定数据计算节点参数。</summary>
        public static OperationResult<DataComputeNodeParams> BindDataCompute(ProjectNode node, FlowRunOverrides overrides = null)
        {
            OperationResult failure;
            if (!TryValidate(node, ToolTypeIds.DataCompute, out failure))
            {
                return ToFailure<DataComputeNodeParams>(failure);
            }

            try
            {
                var reader = new ParameterReader(node, overrides);
                IReadOnlyList<DataComputeLegacyOperation> legacyOperations = ReadLegacyOperations(reader);
                var result = new DataComputeNodeParams(
                    reader.ReadString(new[] { "expression", "formula", "expr" }, string.Empty),
                    reader.ReadString(new[] { "output", "outputVariable", "target" }, string.Empty),
                    legacyOperations);
                return OperationResult<DataComputeNodeParams>.Ok(result);
            }
            catch (Exception ex)
            {
                return BindingFailure<DataComputeNodeParams>(node, ex);
            }
        }

        /// <summary>绑定延时节点参数。</summary>
        public static OperationResult<DelayNodeParams> BindDelay(ProjectNode node, FlowRunOverrides overrides = null)
        {
            OperationResult failure;
            if (!TryValidate(node, ToolTypeIds.Delay, out failure))
            {
                return ToFailure<DelayNodeParams>(failure);
            }

            try
            {
                var reader = new ParameterReader(node, overrides);
                int durationMs = reader.ReadInt(new[] { "mDelayTime", "durationMs", "delayMs", "duration" }, 0);
                return OperationResult<DelayNodeParams>.Ok(new DelayNodeParams(durationMs));
            }
            catch (Exception ex)
            {
                return BindingFailure<DelayNodeParams>(node, ex);
            }
        }

        /// <summary>绑定测量标定节点参数。</summary>
        public static OperationResult<MeasureCalibNodeParams> BindMeasureCalib(ProjectNode node, FlowRunOverrides overrides = null)
        {
            OperationResult failure;
            if (!TryValidate(node, ToolTypeIds.MeasureCalib, out failure))
            {
                return ToFailure<MeasureCalibNodeParams>(failure);
            }

            try
            {
                var reader = new ParameterReader(node, overrides);
                var result = new MeasureCalibNodeParams(
                    reader.ReadString(new[] { "mImages", "image", "source" }, string.Empty),
                    reader.ReadInt(new[] { "BoardType", "boardType" }, 0),
                    reader.ReadDouble(new[] { "Threshold", "threshold" }, 60.0),
                    reader.ReadDouble(new[] { "Distance", "distance" }, 1.0));
                return OperationResult<MeasureCalibNodeParams>.Ok(result);
            }
            catch (Exception ex)
            {
                return BindingFailure<MeasureCalibNodeParams>(node, ex);
            }
        }

        /// <summary>绑定九点标定节点参数。</summary>
        public static OperationResult<CalibCoordNodeParams> BindCalibCoord(ProjectNode node, FlowRunOverrides overrides = null)
        {
            OperationResult failure;
            if (!TryValidate(node, ToolTypeIds.CalibCoord, out failure))
            {
                return ToFailure<CalibCoordNodeParams>(failure);
            }

            try
            {
                var reader = new ParameterReader(node, overrides);
                var result = new CalibCoordNodeParams(
                    reader.ReadString(new[] { "mPointType", "pointType" }, string.Empty),
                    reader.ReadString(new[] { "mCalType", "calType" }, string.Empty),
                    reader.ReadString(new[] { "mCamerType", "cameraType", "camerType" }, string.Empty),
                    reader.ReadString(new[] { "mAngleType", "angleType" }, string.Empty),
                    reader.ReadString(new[] { "mInputX", "inputX" }, string.Empty),
                    reader.ReadString(new[] { "mInputY", "inputY" }, string.Empty),
                    reader.ReadString(new[] { "mDeviceID", "deviceId" }, string.Empty),
                    reader.ReadString(new[] { "mLikeQueue", "likeQueue" }, string.Empty),
                    reader.ReadDouble(new[] { "mSpaceX", "spaceX" }, 0.0),
                    reader.ReadDouble(new[] { "mSpaceY", "spaceY" }, 0.0),
                    reader.ReadDouble(new[] { "mBaseX", "baseX" }, 0.0),
                    reader.ReadDouble(new[] { "mBaseY", "baseY" }, 0.0),
                    reader.ReadDouble(new[] { "mBaseAngle", "baseAngle" }, 0.0),
                    reader.ReadBool(new[] { "mAngleNot", "angleNot" }, false),
                    reader.ReadBool(new[] { "mRotateCentre", "rotateCentre" }, true),
                    reader.ReadDouble(new[] { "mMarkX", "markX" }, 0.0),
                    reader.ReadDouble(new[] { "mMarkY", "markY" }, 0.0),
                    reader.ReadDouble(new[] { "mRotateAngle", "rotateAngle" }, 0.0),
                    reader.ReadBool(new[] { "mAutoClear", "autoClear", "mAutoCleare" }, false),
                    reader.ReadBool(new[] { "mCheckCalResult", "checkCalResult" }, false),
                    reader.ReadDouble(new[] { "mRotateCenterX", "rotateCenterX" }, 0.0),
                    reader.ReadDouble(new[] { "mRotateCenterY", "rotateCenterY" }, 0.0),
                    reader.ReadDouble(new[] { "mPhiSingle", "phiSingle" }, 0.0));
                return OperationResult<CalibCoordNodeParams>.Ok(result);
            }
            catch (Exception ex)
            {
                return BindingFailure<CalibCoordNodeParams>(node, ex);
            }
        }

        /// <summary>绑定仿射变换节点参数。</summary>
        public static OperationResult<AffineTransformNodeParams> BindAffineTransform(ProjectNode node, FlowRunOverrides overrides = null)
        {
            OperationResult failure;
            if (!TryValidate(node, ToolTypeIds.AffineTransform, out failure))
            {
                return ToFailure<AffineTransformNodeParams>(failure);
            }

            try
            {
                var reader = new ParameterReader(node, overrides);
                double[] matrix = null;
                JToken matrixToken;
                if (reader.TryGetToken(new[] { "matrix", "mMatrix" }, out matrixToken))
                {
                    JArray matrixArray = ParameterReader.AsArray(matrixToken, "matrix");
                    if (matrixArray != null)
                    {
                        if (matrixArray.Count != 6)
                        {
                            throw new ParameterBindingException("参数 matrix 必须包含 6 个有限数值。");
                        }

                        matrix = new double[6];
                        for (int i = 0; i < 6; i++)
                        {
                            matrix[i] = ParameterReader.ParseDouble(matrixArray[i], "matrix[" + i + "]", 0.0);
                        }
                    }
                }

                var result = new AffineTransformNodeParams(
                    reader.ReadString(new[] { "mImages", "image", "source" }, string.Empty),
                    matrix,
                    reader.ReadString(new[] { "mFormX", "fromX" }, string.Empty),
                    reader.ReadString(new[] { "mFormY", "fromY" }, string.Empty),
                    reader.ReadString(new[] { "mFormR", "fromR" }, string.Empty),
                    reader.ReadString(new[] { "mToX", "toX" }, string.Empty),
                    reader.ReadString(new[] { "mToY", "toY" }, string.Empty),
                    reader.ReadString(new[] { "mToR", "toR" }, string.Empty),
                    reader.ReadString(new[] { "mMapPointX", "mapPointX" }, string.Empty),
                    reader.ReadString(new[] { "mMapPointY", "mapPointY" }, string.Empty));
                return OperationResult<AffineTransformNodeParams>.Ok(result);
            }
            catch (Exception ex)
            {
                return BindingFailure<AffineTransformNodeParams>(node, ex);
            }
        }

        private static IReadOnlyList<DataComputeLegacyOperation> ReadLegacyOperations(ParameterReader reader)
        {
            JToken token;
            if (!reader.TryGetToken(new[] { "mChar_Info", "operations" }, out token))
            {
                return new ReadOnlyCollection<DataComputeLegacyOperation>(new List<DataComputeLegacyOperation>());
            }

            JArray array = ParameterReader.AsArray(token, "mChar_Info");
            if (array == null)
            {
                return new ReadOnlyCollection<DataComputeLegacyOperation>(new List<DataComputeLegacyOperation>());
            }

            var list = new List<DataComputeLegacyOperation>(array.Count);
            foreach (JToken item in array)
            {
                JObject entry = item as JObject;
                if (entry == null)
                {
                    throw new ParameterBindingException("参数 mChar_Info 的每一项必须为对象。");
                }

                string link1 = ParameterReader.NestedString(entry, new[] { "Link1", "link1", "left" }, string.Empty);
                string link2 = ParameterReader.NestedString(entry, new[] { "Link2", "link2", "right" }, string.Empty);
                object operationRaw;
                if (!ParameterReader.TryNestedRaw(entry, new[] { "CharType", "charType", "operator", "op" }, out operationRaw))
                {
                    throw new ParameterBindingException("参数 mChar_Info 缺少运算类型 CharType。");
                }

                DataComputeOperationKind operation = ParameterReader.ParseOperationKind(operationRaw, "CharType");
                list.Add(new DataComputeLegacyOperation(link1, link2, operation));
            }

            return new ReadOnlyCollection<DataComputeLegacyOperation>(list);
        }

        private static double? TryGetNumberLiteral(object raw)
        {
            if (raw == null)
            {
                return null;
            }

            double value;
            if (FlowValueConversion.TryConvertNumber(raw, out value))
            {
                return value;
            }

            return null;
        }

        private static AssignValueKind InferLiteralKind(object raw)
        {
            if (raw is long || raw is int || raw is short || raw is byte || raw is sbyte || raw is uint || raw is ushort || raw is ulong)
            {
                return AssignValueKind.Integer;
            }

            if (raw is double || raw is float || raw is decimal)
            {
                return AssignValueKind.Number;
            }

            if (raw is bool)
            {
                return AssignValueKind.Flag;
            }

            if (raw is string)
            {
                return AssignValueKind.Text;
            }

            return AssignValueKind.Auto;
        }

        private static CoordValueParams ParseCoord(JObject obj)
        {
            return new CoordValueParams(
                ParameterReader.NestedDouble(obj, new[] { "X", "x" }, 0.0),
                ParameterReader.NestedDouble(obj, new[] { "Y", "y" }, 0.0),
                ParameterReader.NestedDouble(obj, new[] { "Phi", "phi" }, 0.0),
                ParameterReader.NestedBool(obj, new[] { "Status", "status", "IsValid", "isValid" }, false));
        }

        private static CircleSearchParams ParseCircle(JObject obj)
        {
            double endPhi = ParameterReader.NestedDouble(obj, new[] { "EndPhi", "endPhi" }, Math.PI * 2.0);
            return new CircleSearchParams(
                ParameterReader.NestedDouble(obj, new[] { "CenterX", "centerX" }, 0.0),
                ParameterReader.NestedDouble(obj, new[] { "CenterY", "centerY" }, 0.0),
                ParameterReader.NestedDouble(obj, new[] { "Radius", "radius" }, 0.0),
                ParameterReader.NestedDouble(obj, new[] { "StartPhi", "startPhi" }, 0.0),
                endPhi,
                ParameterReader.NestedString(obj, new[] { "PointOrder", "pointOrder" }, "positive"),
                ParameterReader.NestedBool(obj, new[] { "Status", "status", "IsValid", "isValid" }, false),
                ParameterReader.NestedString(obj, new[] { "Type", "type", "roiType" }, string.Empty),
                ParameterReader.NestedString(obj, new[] { "Color", "color" }, string.Empty));
        }

        private static CircleMeasureInfoParams ParseMeasureInfo(JObject obj)
        {
            return new CircleMeasureInfoParams(
                ParameterReader.NestedDouble(obj, new[] { "Length1", "length1" }, 0.0),
                ParameterReader.NestedDouble(obj, new[] { "Length2", "length2" }, 0.0),
                ParameterReader.NestedDouble(obj, new[] { "MeasDis", "measDis" }, 0.0),
                ParameterReader.NestedInt(obj, new[] { "PointsOrder", "pointsOrder" }, 0),
                ParameterReader.NestedDouble(obj, new[] { "Threshold", "threshold" }, 0.0));
        }

        private static RotatedRectParams ParseRotatedRect(JObject obj)
        {
            return new RotatedRectParams(
                ParameterReader.NestedDouble(obj, new[] { "CenterX", "centerX", "MidC", "midC" }, 0.0),
                ParameterReader.NestedDouble(obj, new[] { "CenterY", "centerY", "MidR", "midR" }, 0.0),
                ParameterReader.NestedDouble(obj, new[] { "Phi", "phi" }, 0.0),
                ParameterReader.NestedDouble(obj, new[] { "Length1", "length1" }, 0.0),
                ParameterReader.NestedDouble(obj, new[] { "Length2", "length2" }, 0.0),
                ParameterReader.NestedBool(obj, new[] { "Status", "status" }, false));
        }

        private static AxisAlignedRectParams ParseAxisAlignedRect(JObject obj)
        {
            return new AxisAlignedRectParams(
                ParameterReader.NestedDouble(obj, new[] { "Row1", "row1" }, 0.0),
                ParameterReader.NestedDouble(obj, new[] { "Col1", "col1", "Column1", "column1" }, 0.0),
                ParameterReader.NestedDouble(obj, new[] { "Row2", "row2" }, 0.0),
                ParameterReader.NestedDouble(obj, new[] { "Col2", "col2", "Column2", "column2" }, 0.0));
        }

        private static AnnulusRoiParams ParseAnnulus(JObject obj)
        {
            return new AnnulusRoiParams(
                ParameterReader.NestedDouble(obj, new[] { "CenterX", "centerX" }, 0.0),
                ParameterReader.NestedDouble(obj, new[] { "CenterY", "centerY" }, 0.0),
                ParameterReader.NestedDouble(obj, new[] { "InnerRadius", "innerRadius" }, 0.0),
                ParameterReader.NestedDouble(obj, new[] { "OuterRadius", "outerRadius" }, 0.0));
        }

        private static LineRoiParams ParseLineRoi(JObject obj)
        {
            return new LineRoiParams(
                ParameterReader.NestedDouble(obj, new[] { "StartRow", "startRow" }, 0.0),
                ParameterReader.NestedDouble(obj, new[] { "StartCol", "startCol", "StartColumn", "startColumn" }, 0.0),
                ParameterReader.NestedDouble(obj, new[] { "EndRow", "endRow" }, 0.0),
                ParameterReader.NestedDouble(obj, new[] { "EndCol", "endCol", "EndColumn", "endColumn" }, 0.0));
        }

        private static PointRoiParams ParsePointRoi(JObject obj)
        {
            return new PointRoiParams(
                ParameterReader.NestedDouble(obj, new[] { "Row", "row" }, 0.0),
                ParameterReader.NestedDouble(obj, new[] { "Col", "col", "Column", "column" }, 0.0));
        }

        private static IReadOnlyList<MatchingRoiParams> ParseRoiDictionary(JObject roiObject)
        {
            var list = new List<MatchingRoiParams>();
            foreach (JProperty property in roiObject.Properties())
            {
                JObject entry = property.Value as JObject;
                if (entry == null)
                {
                    if (property.Value == null || property.Value.Type == JTokenType.Null)
                    {
                        continue;
                    }

                    throw new ParameterBindingException("参数 mRoiList." + property.Name + " 必须为对象。");
                }

                list.Add(ParseMatchingRoi(property.Name, entry));
            }

            return new ReadOnlyCollection<MatchingRoiParams>(list);
        }

        private static IReadOnlyList<MatchingRoiParams> ParseRoiArray(JArray array)
        {
            var list = new List<MatchingRoiParams>(array.Count);
            foreach (JToken item in array)
            {
                JObject entry = item as JObject;
                if (entry == null)
                {
                    throw new ParameterBindingException("参数 mRoiList 数组元素必须为对象。");
                }

                string name = ParameterReader.NestedString(entry, new[] { "Name", "name" }, string.Empty);
                list.Add(ParseMatchingRoi(name, entry));
            }

            return new ReadOnlyCollection<MatchingRoiParams>(list);
        }

        private static MatchingRoiParams ParseMatchingRoi(string name, JObject entry)
        {
            return new MatchingRoiParams(
                name,
                ParameterReader.NestedString(entry, new[] { "Type", "type", "roiType" }, string.Empty),
                ParameterReader.NestedDouble(entry, new[] { "row1", "Row1" }, 0.0),
                ParameterReader.NestedDouble(entry, new[] { "col1", "Col1" }, 0.0),
                ParameterReader.NestedDouble(entry, new[] { "row2", "Row2" }, 0.0),
                ParameterReader.NestedDouble(entry, new[] { "col2", "Col2" }, 0.0),
                ParameterReader.NestedDouble(entry, new[] { "midR", "MidR" }, 0.0),
                ParameterReader.NestedDouble(entry, new[] { "midC", "MidC" }, 0.0),
                ParameterReader.NestedString(entry, new[] { "Color", "color" }, string.Empty));
        }

        private static bool TryValidate(ProjectNode node, string expectedToolTypeId, out OperationResult failure)
        {
            failure = null;
            if (node == null)
            {
                failure = OperationResult.Fail(OperationFailureKind.ValidationError, "PARAM_NODE_NULL", "待绑定节点不能为空。");
                return false;
            }

            if (!string.Equals(node.ToolTypeId, expectedToolTypeId, StringComparison.Ordinal))
            {
                failure = OperationResult.Fail(OperationFailureKind.ValidationError, "PARAM_KIND_MISMATCH",
                    "节点 " + node.Name + " 类型为 " + node.ToolTypeId + "，无法按 " + expectedToolTypeId + " 绑定参数。");
                return false;
            }

            return true;
        }

        private static OperationResult<T> ToFailure<T>(OperationResult failure)
        {
            return OperationResult<T>.Fail(failure.FailureKind, failure.ErrorCode, failure.Message);
        }

        private static OperationResult<T> BindingFailure<T>(ProjectNode node, Exception ex)
        {
            string nodeName = node == null ? string.Empty : node.Name;
            ParameterBindingException bindingError = ex as ParameterBindingException;
            string errorCode = bindingError != null ? bindingError.ErrorCode : "PARAM_BINDING_FAILED";
            string detail = bindingError != null ? ex.Message : ex.GetType().Name + ": " + ex.Message;
            return OperationResult<T>.Fail(OperationFailureKind.ValidationError, errorCode,
                "节点 " + nodeName + " 参数绑定失败: " + detail);
        }

        /// <summary>节点参数只读访问器：先查运行期覆盖，再读取原始 JObject（均不修改源对象）。</summary>
        private sealed class ParameterReader
        {
            private readonly string _nodeName;
            private readonly JObject _parameters;
            private readonly FlowRunOverrides _overrides;

            public ParameterReader(ProjectNode node, FlowRunOverrides overrides)
            {
                _nodeName = node.Name ?? string.Empty;
                _parameters = node.Parameters;
                _overrides = overrides ?? FlowRunOverrides.Empty;
                NodeReferenceSchema.ValidateNodeReferences(node, _overrides);
            }

            /// <summary>读取标量原始值（覆盖优先），JSON null 与缺失均视为未提供。</summary>
            public bool TryGetRaw(string[] keys, out object value)
            {
                value = null;
                for (int i = 0; i < keys.Length; i++)
                {
                    object overrideValue;
                    if (_overrides.TryGetNodeOverrideRaw(_nodeName, keys[i], out overrideValue))
                    {
                        value = overrideValue;
                        return overrideValue != null;
                    }
                }

                if (_parameters != null)
                {
                    for (int i = 0; i < keys.Length; i++)
                    {
                        JToken token;
                        if (_parameters.TryGetValue(keys[i], out token))
                        {
                            if (token == null || token.Type == JTokenType.Null || token.Type == JTokenType.Undefined)
                            {
                                return false;
                            }

                            value = UnwrapScalar(token, keys[i]);
                            return true;
                        }
                    }
                }

                return false;
            }

            /// <summary>读取嵌套对象/数组的 JToken（覆盖优先），缺失返回 false。</summary>
            public bool TryGetToken(string[] keys, out JToken token)
            {
                token = null;
                for (int i = 0; i < keys.Length; i++)
                {
                    object overrideValue;
                    if (_overrides.TryGetNodeOverrideRaw(_nodeName, keys[i], out overrideValue))
                    {
                        if (overrideValue == null)
                        {
                            return false;
                        }

                        token = ToToken(overrideValue);
                        return true;
                    }
                }

                if (_parameters != null)
                {
                    for (int i = 0; i < keys.Length; i++)
                    {
                        if (_parameters.TryGetValue(keys[i], out token))
                        {
                            if (token == null || token.Type == JTokenType.Undefined)
                            {
                                return false;
                            }

                            return true;
                        }
                    }
                }

                return false;
            }

            public string ReadString(string[] keys, string defaultValue)
            {
                object raw;
                if (!TryGetRaw(keys, out raw))
                {
                    return defaultValue;
                }

                return ParseString(raw, keys[0], defaultValue);
            }

            public bool ReadBool(string[] keys, bool defaultValue)
            {
                object raw;
                if (!TryGetRaw(keys, out raw))
                {
                    return defaultValue;
                }

                return ParseBool(raw, keys[0], defaultValue);
            }

            public double ReadDouble(string[] keys, double defaultValue)
            {
                object raw;
                if (!TryGetRaw(keys, out raw))
                {
                    return defaultValue;
                }

                return ParseDouble(raw, keys[0], defaultValue);
            }

            public int ReadInt(string[] keys, int defaultValue)
            {
                object raw;
                if (!TryGetRaw(keys, out raw))
                {
                    return defaultValue;
                }

                return ParseInt(raw, keys[0], defaultValue);
            }

            public static JObject AsObject(JToken token, string key)
            {
                if (token == null || token.Type == JTokenType.Null || token.Type == JTokenType.Undefined)
                {
                    return null;
                }

                JObject obj = token as JObject;
                if (obj == null)
                {
                    throw new ParameterBindingException("参数 " + key + " 必须为对象。");
                }

                return obj;
            }

            public static JArray AsArray(JToken token, string key)
            {
                if (token == null || token.Type == JTokenType.Null || token.Type == JTokenType.Undefined)
                {
                    return null;
                }

                JArray array = token as JArray;
                if (array == null)
                {
                    throw new ParameterBindingException("参数 " + key + " 必须为数组。");
                }

                return array;
            }

            public static bool TryNestedRaw(JObject obj, string[] keys, out object value)
            {
                value = null;
                if (obj == null)
                {
                    return false;
                }

                for (int i = 0; i < keys.Length; i++)
                {
                    JToken token;
                    if (obj.TryGetValue(keys[i], out token))
                    {
                        if (token == null || token.Type == JTokenType.Null || token.Type == JTokenType.Undefined)
                        {
                            return false;
                        }

                        value = UnwrapScalar(token, keys[i]);
                        return true;
                    }
                }

                return false;
            }

            public static string NestedString(JObject obj, string[] keys, string defaultValue)
            {
                object raw;
                if (!TryNestedRaw(obj, keys, out raw))
                {
                    return defaultValue;
                }

                return ParseString(raw, keys[0], defaultValue);
            }

            public static bool NestedBool(JObject obj, string[] keys, bool defaultValue)
            {
                object raw;
                if (!TryNestedRaw(obj, keys, out raw))
                {
                    return defaultValue;
                }

                return ParseBool(raw, keys[0], defaultValue);
            }

            public static double NestedDouble(JObject obj, string[] keys, double defaultValue)
            {
                object raw;
                if (!TryNestedRaw(obj, keys, out raw))
                {
                    return defaultValue;
                }

                return ParseDouble(raw, keys[0], defaultValue);
            }

            public static int NestedInt(JObject obj, string[] keys, int defaultValue)
            {
                object raw;
                if (!TryNestedRaw(obj, keys, out raw))
                {
                    return defaultValue;
                }

                return ParseInt(raw, keys[0], defaultValue);
            }

            public static string ParseString(object raw, string key, string defaultValue)
            {
                if (raw == null)
                {
                    return defaultValue;
                }

                string text;
                if (!FlowValueConversion.TryConvertString(raw, out text))
                {
                    throw new ParameterBindingException("参数 " + key + " 必须为文本或标量值。");
                }

                return text;
            }

            public static bool ParseBool(object raw, string key, bool defaultValue)
            {
                if (raw == null)
                {
                    return defaultValue;
                }

                bool value;
                if (!FlowValueConversion.TryConvertBool(raw, out value))
                {
                    throw new ParameterBindingException("参数 " + key + " 必须为布尔值。");
                }

                return value;
            }

            public static double ParseDouble(object raw, string key, double defaultValue)
            {
                if (raw == null)
                {
                    return defaultValue;
                }

                double value;
                if (!FlowValueConversion.TryConvertNumber(raw, out value))
                {
                    throw new ParameterBindingException("参数 " + key + " 必须为有限数值。");
                }

                return value;
            }

            public static int ParseInt(object raw, string key, int defaultValue)
            {
                if (raw == null)
                {
                    return defaultValue;
                }

                long value;
                if (!FlowValueConversion.TryConvertInteger(raw, out value) || value < int.MinValue || value > int.MaxValue)
                {
                    throw new ParameterBindingException("参数 " + key + " 必须为 32 位整数。");
                }

                return (int)value;
            }

            public static ConditionComparison ParseComparison(object raw, string key)
            {
                if (raw is ConditionComparison)
                {
                    return (ConditionComparison)raw;
                }

                string rawText = raw as string;
                if (rawText == null)
                {
                    long numeric;
                    if (FlowValueConversion.TryConvertInteger(raw, out numeric))
                    {
                        if (numeric >= 0 && numeric <= 7)
                        {
                            return (ConditionComparison)(int)numeric;
                        }

                        throw new ParameterBindingException("参数 " + key + " 的比较类型 " + numeric + " 超出范围 0..7。");
                    }
                }

                string text;
                if (!FlowValueConversion.TryConvertString(raw, out text))
                {
                    throw new ParameterBindingException("参数 " + key + " 的比较类型无法识别。");
                }

                string normalized = text.Trim().ToLowerInvariant();
                long parsedInteger;
                if (long.TryParse(normalized, NumberStyles.Integer, CultureInfo.InvariantCulture, out parsedInteger) && parsedInteger >= 0 && parsedInteger <= 7)
                {
                    return (ConditionComparison)(int)parsedInteger;
                }

                switch (normalized)
                {
                    case "等于":
                    case "=":
                    case "==":
                    case "equals":
                    case "equal":
                    case "eq":
                        return ConditionComparison.Equals;
                    case "不等于":
                    case "!=":
                    case "≠":
                    case "notequals":
                    case "notequal":
                    case "ne":
                        return ConditionComparison.NotEquals;
                    case "大于":
                    case ">":
                    case "greaterthan":
                    case "gt":
                        return ConditionComparison.GreaterThan;
                    case "大于等于":
                    case ">=":
                    case "≥":
                    case "greaterthanorequal":
                    case "greaterthanorequalto":
                    case "ge":
                    case "gte":
                        return ConditionComparison.GreaterThanOrEqual;
                    case "小于":
                    case "<":
                    case "lessthan":
                    case "lt":
                        return ConditionComparison.LessThan;
                    case "小于等于":
                    case "<=":
                    case "≤":
                    case "lessthanorequal":
                    case "lessthanorequalto":
                    case "le":
                    case "lte":
                        return ConditionComparison.LessThanOrEqual;
                    case "包含":
                    case "contains":
                        return ConditionComparison.Contains;
                    case "不包含":
                    case "notcontains":
                        return ConditionComparison.NotContains;
                    default:
                        throw new ParameterBindingException("参数 " + key + " 的比较类型无法识别: " + text);
                }
            }

            public static LoopMode ParseLoopMode(object raw, string key)
            {
                if (raw is LoopMode)
                {
                    return (LoopMode)raw;
                }

                if (!(raw is string))
                {
                    long numeric;
                    if (FlowValueConversion.TryConvertInteger(raw, out numeric))
                    {
                        if (numeric == 0)
                        {
                            return LoopMode.Increment;
                        }

                        if (numeric == 1)
                        {
                            return LoopMode.Decrement;
                        }

                        if (numeric == 2)
                        {
                            return LoopMode.Infinite;
                        }

                        throw new ParameterBindingException("参数 " + key + " 的循环模式 " + numeric + " 超出范围 0..2。");
                    }
                }

                string text;
                if (!FlowValueConversion.TryConvertString(raw, out text))
                {
                    throw new ParameterBindingException("参数 " + key + " 的循环模式无法识别。");
                }

                string normalized = text.Trim().ToLowerInvariant();
                switch (normalized)
                {
                    case "0":
                    case "递增":
                    case "increment":
                    case "inc":
                        return LoopMode.Increment;
                    case "1":
                    case "递减":
                    case "decrement":
                    case "dec":
                        return LoopMode.Decrement;
                    case "2":
                    case "无限":
                    case "infinite":
                    case "inf":
                        return LoopMode.Infinite;
                    default:
                        throw new ParameterBindingException("参数 " + key + " 的循环模式无法识别: " + text);
                }
            }

            public static AssignValueKind ParseAssignKind(object raw, string key)
            {
                if (raw is AssignValueKind)
                {
                    return (AssignValueKind)raw;
                }

                string text;
                if (!FlowValueConversion.TryConvertString(raw, out text))
                {
                    throw new ParameterBindingException("参数 " + key + " 的赋值类型无法识别。");
                }

                switch (text.Trim().ToLowerInvariant())
                {
                    case "auto":
                    case "自动":
                    case "":
                        return AssignValueKind.Auto;
                    case "number":
                    case "double":
                    case "float":
                    case "数值":
                        return AssignValueKind.Number;
                    case "integer":
                    case "int":
                    case "long":
                    case "整数":
                        return AssignValueKind.Integer;
                    case "flag":
                    case "bool":
                    case "boolean":
                    case "布尔":
                        return AssignValueKind.Flag;
                    case "text":
                    case "string":
                    case "文本":
                        return AssignValueKind.Text;
                    default:
                        throw new ParameterBindingException("参数 " + key + " 的赋值类型无法识别: " + text);
                }
            }

            public static DataComputeOperationKind ParseOperationKind(object raw, string key)
            {
                if (raw is DataComputeOperationKind)
                {
                    return (DataComputeOperationKind)raw;
                }

                string text;
                if (!FlowValueConversion.TryConvertString(raw, out text))
                {
                    throw new ParameterBindingException("参数 " + key + " 的运算类型无法识别。");
                }

                switch (text.Trim().ToLowerInvariant())
                {
                    case "加":
                    case "add":
                    case "+":
                    case "plus":
                        return DataComputeOperationKind.Add;
                    case "减":
                    case "sub":
                    case "subtract":
                    case "-":
                    case "minus":
                        return DataComputeOperationKind.Subtract;
                    case "乘":
                    case "mul":
                    case "multiply":
                    case "*":
                    case "×":
                        return DataComputeOperationKind.Multiply;
                    case "除":
                    case "div":
                    case "divide":
                    case "/":
                    case "÷":
                        return DataComputeOperationKind.Divide;
                    default:
                        throw new ParameterBindingException("参数 " + key + " 的运算类型无法识别: " + text);
                }
            }

            private static object UnwrapScalar(JToken token, string key)
            {
                JValue jValue = token as JValue;
                if (jValue == null)
                {
                    throw new ParameterBindingException("参数 " + key + " 必须为标量值。");
                }

                return jValue.Value;
            }

            private static JToken ToToken(object raw)
            {
                JToken existing = raw as JToken;
                if (existing != null)
                {
                    return existing;
                }

                try
                {
                    return JToken.FromObject(raw);
                }
                catch (JsonException ex)
                {
                    throw new ParameterBindingException("覆盖参数无法转换为 JSON 值: " + ex.Message);
                }
                catch (ArgumentException ex)
                {
                    throw new ParameterBindingException("覆盖参数无法转换为 JSON 值: " + ex.Message);
                }
            }
        }
    }

    /// <summary>参数绑定过程中的可预期输入错误（统一转为 ValidationError 失败结果）。</summary>
    internal sealed class ParameterBindingException : Exception
    {
        public ParameterBindingException(string message)
            : this("PARAM_BINDING_FAILED", message)
        {
        }

        public ParameterBindingException(string errorCode, string message)
            : base(message)
        {
            ErrorCode = string.IsNullOrWhiteSpace(errorCode) ? "PARAM_BINDING_FAILED" : errorCode;
        }

        public string ErrorCode { get; }
    }
}
