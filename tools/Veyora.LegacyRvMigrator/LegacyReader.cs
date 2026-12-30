using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using Newtonsoft.Json;
using Newtonsoft.Json.Converters;
using Newtonsoft.Json.Linq;
using Veyora.Flow;
using Veyora.Station6418.Domain;

namespace Veyora.LegacyRvMigrator
{
    /// <summary>旧类型仅在此处动态解析，使用原加载器恢复 OptionalField 和模型句柄。</summary>
    internal sealed class LegacyReader
    {
        private readonly Type _solution;
        private readonly JsonSerializer _serializer = new JsonSerializer { Converters = { new StringEnumConverter() } };

        public LegacyReader(Assembly core)
        {
            _solution = core.GetType("VisionCore.Sol", true);
        }

        public ProjectDocument<StationData> Load(Stream copy, string target)
        {
            dynamic legacy = _solution.GetMethod("ReadTrustedProject").Invoke(null, new object[] { copy });
            if (legacy.mCamerasList.Count != 0 || legacy.mEComList.Count != 0)
            {
                throw new InvalidDataException("离线转换不支持实机设备会话");
            }
            var current = _solution.GetField("mSol");
            current.SetValue(null, legacy);
            try
            {
                var document = new ProjectDocument<StationData>();
                foreach (dynamic source in legacy.mProjList)
                {
                    var flow = new ProjectFlow<StationData> { Name = source.mProjInfo.Name };
                    var tree = new TreeBuilder(flow);
                    int index = 0;
                    foreach (dynamic module in source.mObjBase)
                    {
                        string kind = Resolve(module.GetType().FullName);
                        string name = module.ModInfo.Name;
                        var parameters = Fields((object)module, true);
                        if (kind == "VarDefine")
                        {
                            foreach (dynamic cell in module.mVarList)
                            {
                                AddVariable(flow.Variables, cell);
                            }
                        }
                        else
                        {
                            ProjectNode node = tree.Add(kind, name, module.Enable, parameters);
                            if (kind == "Matching")
                            {
                                node.ModelPath = ExportModel(module.mModelImage, target, document.Flows.Count, index);
                            }
                            if (kind == "ScrewResult")
                            {
                                if (flow.Station != null)
                                {
                                    throw new InvalidDataException($"重复的锁付配置 {name}");
                                }
                                flow.Station = ReadStation(module);
                            }
                        }
                        index++;
                    }
                    tree.Finish();
                    document.Flows.Add(flow);
                }
                return document;
            }
            finally
            {
                legacy.CloseProj();
                current.SetValue(null, null);
            }
        }

        private static string Resolve(string type)
        {
            switch (type)
            {
                case "Plugin.Camera.CameraObj": return "Camera";
                case "Plugin.Matching.MatchingObj": return "Matching";
                case "Plugin.PositionCorrection.PositionCorrectionObj": return "PositionCorrection";
                case "Plugin.MeasCircle.MeasCircleObj": return "MeasureCircle";
                case "Plugin.BuildPp.BuildPpObj": return "BuildPp";
                case "Plugin.CreateROI.CreateROIObj": return "CreateROI";
                case "Plugin.LumaCheck.LumaCheckObj": return "LumaCheck";
                case "Plugin.ScrewResult.ScrewResultObj": return "ScrewResult";
                case "Plugin.MeasCalib.MeasCalibObj": return "MeasureCalib";
                case "Plugin.NPointCal.NPointCalObj": return "CalibCoord";
                case "Plugin.IF.IFObj": return "IF";
                case "Plugin.IFElse.IFElseObj": return "IFElse";
                case "Plugin.IFEnd.IFEndObj": return "IFEnd";
                case "Plugin.For.ForObj": return "For";
                case "Plugin.ForEnd.ForEndObj": return "ForEnd";
                case "Plugin.VarDefine.VarDefineObj": return "VarDefine";
                case "Plugin.VarSet.VarSetObj": return "Assign";
                default: throw new InvalidDataException($"未知旧模块 {type}");
            }
        }

        private static void AddVariable(VariableTable table, dynamic cell)
        {
            string key = cell.mModName + ":" + cell.mDataName;
            string initial = cell.GetType().GetField("mDataInit", BindingFlags.NonPublic | BindingFlags.Instance).GetValue(cell);
            switch ((string)cell.mDataMode.ToString())
            {
                case "Double": table.Numbers.Add(key, double.Parse(initial, CultureInfo.InvariantCulture)); break;
                case "Int": table.Integers.Add(key, long.Parse(initial, CultureInfo.InvariantCulture)); break;
                case "Bool": table.Flags.Add(key, bool.Parse(initial)); break;
                case "String": table.Text.Add(key, initial); break;
                default: throw new InvalidDataException($"不支持的旧变量 {key} {cell.mDataMode}");
            }
        }

        private StationData ReadStation(dynamic module)
        {
            var data = new StationData
            {
                Settings = JObject.FromObject((object)module.Settings, _serializer).ToObject<ScrewSettings>(),
                Recipe = ReadRecipe(module.Recipe)
            };
            if (module.OtherRecipes != null)
            {
                data.OtherRecipes = new List<PartRecipe>();
                foreach (var recipe in module.OtherRecipes)
                {
                    data.OtherRecipes.Add(ReadRecipe(recipe));
                }
            }
            return data;
        }

        private PartRecipe ReadRecipe(object value)
        {
            if (value == null)
            {
                return null;
            }
            var recipe = JObject.FromObject(value, _serializer).ToObject<PartRecipe>();
            recipe.Manifest = Portable(recipe.Manifest);
            return recipe;
        }

        private static string Portable(string path)
        {
            string normalized = path?.Replace('\\', '/');
            if (string.IsNullOrEmpty(normalized) || !Path.IsPathRooted(normalized))
            {
                return normalized;
            }
            int start = normalized.IndexOf("/artifacts/", StringComparison.OrdinalIgnoreCase);
            return start >= 0 ? normalized.Substring(start + 1) : Path.GetFileName(normalized);
        }

        private static bool IsScalar(Type type)
        {
            return type.IsPrimitive || type.IsEnum || type == typeof(string);
        }

        private JObject Fields(object source, bool module)
        {
            var result = new JObject();
            var flags = BindingFlags.Public | BindingFlags.Instance;
            if (module)
            {
                flags |= BindingFlags.DeclaredOnly;
            }
            foreach (var field in source.GetType().GetFields(flags).OrderBy(f => f.Name, StringComparer.Ordinal))
            {
                if (field.IsNotSerialized)
                {
                    continue;
                }
                var value = field.GetValue(source);
                switch (field.Name)
                {
                    case "Before": case "After": case "Detail": case "mError": case "NoFit": case "mNowStr":
                        continue;
                    case "mImagePath": case "mFilePath":
                        result[field.Name] = Portable((string)value);
                        break;
                    case "mRoiList":
                        var rois = new JObject();
                        if (value is IDictionary map)
                        {
                            foreach (string key in map.Keys.Cast<string>().OrderBy(k => k, StringComparer.Ordinal))
                            {
                                rois[key] = Fields(map[key], false);
                            }
                        }
                        result[field.Name] = rois;
                        break;
                    case "mIntCircle": case "mMeasInfo": case "mReference": case "mModeCoord": case "mIntRect2":
                        result[field.Name] = value == null ? null : Fields(value, false);
                        break;
                    case "mFileInfo":
                        if (value is IEnumerable<string> files)
                        {
                            result[field.Name] = new JArray(files.Select(Portable));
                        }
                        break;
                    case "mChar_Info":
                        var assignments = new JArray();
                        foreach (dynamic assignment in (IEnumerable)value)
                        {
                            assignments.Add(new JObject
                            {
                                ["Name"] = (string)assignment.Name,
                                ["Link1"] = (string)assignment.Link1,
                                ["CharType"] = (string)assignment.CharType,
                                ["Link2"] = (string)assignment.Link2
                            });
                        }
                        result[field.Name] = assignments;
                        break;
                    case "mNPoint": case "ImageX_S": case "ImageY_S": case "RobotX_S": case "RobotY_S":
                        result[field.Name] = value == null ? JValue.CreateNull() : JToken.FromObject(value, _serializer);
                        break;
                    default:
                        if (IsScalar(field.FieldType))
                        {
                            result[field.Name] = value == null ? JValue.CreateNull() : JToken.FromObject(value, _serializer);
                        }
                        break;
                }
            }
            foreach (var property in source.GetType().GetProperties(flags))
            {
                if (property.CanRead && IsScalar(property.PropertyType) && property.GetIndexParameters().Length == 0 &&
                    (!module || source.GetType().Namespace == "Plugin.MeasCalib"))
                {
                    var value = property.GetValue(source);
                    result[property.Name] = value == null ? JValue.CreateNull() : JToken.FromObject(value, _serializer);
                }
            }
            return result;
        }

        private static string ExportModel(dynamic model, string target, int flow, int index)
        {
            if (model == null || !model.IsInitialized())
            {
                throw new InvalidDataException($"缺少模板 {target} {flow}/{index}");
            }
            string stem = Path.GetFileNameWithoutExtension(Path.GetFileNameWithoutExtension(target));
            string relative = $"models/{stem}-{flow}-{index}";
            string root = Path.GetDirectoryName(target);
            Directory.CreateDirectory(Path.Combine(root, "models"));
            switch ((string)model.GetType().Name)
            {
                case "HShapeModel":
                    model.WriteShapeModel(Path.Combine(root, relative + ".shm"));
                    return relative + ".shm";
                case "HNCCModel":
                    model.WriteNccModel(Path.Combine(root, relative + ".ncm"));
                    return relative + ".ncm";
                default: throw new InvalidDataException($"未知模板 {model.GetType()}");
            }
        }
    }
}
