using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using Veyora.Core;
using Veyora.Devices;
using Veyora.Flow;
using Veyora.Halcon;
using Veyora.Platform;
using Veyora.Station6418.Domain;
using Veyora.Wpf.Common.ViewModels;

namespace Veyora.Tests
{
    /// <summary>
    /// 验证 CommunityToolkit.Mvvm 通知基类与各程序集严格单向依赖红线。
    /// </summary>
    [TestClass]
    public sealed class WpfAndBoundarySmokeTests
    {
        private sealed class TestViewModel : ViewModelBase
        {
            public void SetBusyState(bool busy, string message)
            {
                IsBusy = busy;
                StatusMessage = message;
            }
        }

        [TestMethod]
        public void ViewModelBase_RaisesPropertyChanged_ViaCommunityToolkitMvvm()
        {
            TestViewModel viewModel = new TestViewModel();
            List<string> changedProperties = new List<string>();
            viewModel.PropertyChanged += (sender, args) => changedProperties.Add(args.PropertyName);

            viewModel.SetBusyState(true, "执行测试中");

            Assert.IsTrue(viewModel.IsBusy);
            Assert.AreEqual("执行测试中", viewModel.StatusMessage);
            CollectionAssert.Contains(changedProperties, nameof(ViewModelBase.IsBusy));
            CollectionAssert.Contains(changedProperties, nameof(ViewModelBase.StatusMessage));
        }

        [TestMethod]
        public void CoreAndDomainAssemblies_DoNotReferenceForbiddenLegacyAssemblies()
        {
            string[] forbidden =
            {
                "System.Windows.Forms",
                "RexUI",
                "WinFormsUI",
                "HandyControl",
                "VisionCore",
                "RexVision",
                "Veyora.LegacyRvMigrator"
            };

            Assembly[] assemblies =
            {
                typeof(OperationResult).Assembly,
                typeof(HalconRuntimeProbe).Assembly,
                typeof(IFlowNode).Assembly,
                typeof(ICameraDevice).Assembly,
                typeof(PlatformToolRegistry).Assembly,
                typeof(PartRecipe).Assembly,
                typeof(ViewModelBase).Assembly
            };

            foreach (Assembly assembly in assemblies)
            {
                string[] referenced = assembly.GetReferencedAssemblies().Select(a => a.Name).ToArray();
                foreach (string banned in forbidden)
                {
                    bool found = referenced.Any(name => string.Equals(name, banned, StringComparison.OrdinalIgnoreCase));
                    Assert.IsFalse(found, $"程序集 {assembly.GetName().Name} 不得引用受禁程序集 {banned}。");
                }
            }

            string[] coreRefs = typeof(OperationResult).Assembly.GetReferencedAssemblies().Select(a => a.Name).ToArray();
            Assert.IsFalse(
                coreRefs.Any(name => name.IndexOf("visiondotnet", StringComparison.OrdinalIgnoreCase) >= 0),
                "Veyora.Core 不得引用 HALCON 程序集。");
            Assert.IsFalse(
                coreRefs.Any(name => name.IndexOf("Presentation", StringComparison.OrdinalIgnoreCase) >= 0),
                "Veyora.Core 不得引用 WPF 程序集。");

            string[] platformRefs = typeof(PlatformToolRegistry).Assembly.GetReferencedAssemblies().Select(a => a.Name).ToArray();
            Assert.IsFalse(
                platformRefs.Any(name => name.IndexOf("Presentation", StringComparison.OrdinalIgnoreCase) >= 0 || string.Equals(name, "WindowsBase", StringComparison.OrdinalIgnoreCase)),
                "Veyora.Platform 不得引用任何 WPF 程序集。");
            Assert.IsFalse(
                platformRefs.Contains("Veyora.Station6418.Domain"),
                "Veyora.Platform 不得引用 6418 领域程序集。");

            string[] flowRefs = typeof(IFlowNodeHandler).Assembly.GetReferencedAssemblies().Select(a => a.Name).ToArray();
            Assert.IsFalse(flowRefs.Contains("Veyora.Halcon") || flowRefs.Contains("Veyora.Devices"),
                "Veyora.Flow 引擎层不得反向依赖视觉或设备层。");
        }
    }
}
