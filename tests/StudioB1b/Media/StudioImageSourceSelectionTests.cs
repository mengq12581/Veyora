using System;
using System.Collections.Generic;
using System.Reflection;
using System.Threading;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using Veyora.Core;
using Veyora.Core.Overlay;
using Veyora.Halcon;
using Veyora.Studio.Wpf.Media;

namespace Veyora.StudioB1b.Media
{
    /// <summary>
    /// 右侧独立图像选源、代际过滤与帧所有权隔离（<see cref="StudioRunMediaSnapshot"/> /
    /// <see cref="StudioImageSourceSelectionController"/>）的行为回归：
    /// 覆盖首轮默认选第 1 项、重跑保持用户选源、旧键消失回退第 1 项、空快照清空选中、
    /// 过期代际号自动释放并忽略、显示副本与快照所有权独立、幂等释放与全部源/帧资源归零（ActiveGuards == 0）。
    /// </summary>
    [TestClass]
    public sealed class StudioImageSourceSelectionTests
    {
        [TestMethod]
        public void ImageSourceKey_EqualityIsOrdinalAndKeyTextIsComposite()
        {
            var key = new StudioImageSourceKey("n_cam", "Image");
            var same = new StudioImageSourceKey("n_cam", "Image");
            var otherPort = new StudioImageSourceKey("n_cam", "ROI");
            var otherCase = new StudioImageSourceKey("N_CAM", "Image");

            Assert.AreEqual("n_cam:Image", key.KeyText);
            Assert.AreEqual("n_cam:Image", key.ToString());
            Assert.AreEqual(key, same);
            Assert.IsTrue(key == same);
            Assert.IsTrue(key.Equals((object)same));
            Assert.IsTrue(key != otherPort);
            Assert.IsTrue(key != otherCase);
            Assert.IsFalse(key.Equals(otherCase));
            Assert.IsFalse(key.Equals(null));
            Assert.IsFalse(key == null);
            Assert.IsTrue((StudioImageSourceKey)null == null);
            Assert.AreEqual(key.GetHashCode(), same.GetHashCode());
            Assert.ThrowsException<ArgumentException>(() => new StudioImageSourceKey(string.Empty, "Image"));
            Assert.ThrowsException<ArgumentException>(() => new StudioImageSourceKey("n_cam", " "));
        }

        [TestMethod]
        public void ImageSourceItem_BuildsDisplayLabelAndKeepsMetadata()
        {
            var item = new StudioImageSourceItem(
                new StudioImageSourceKey("n_cam", "Image"),
                "图像采集0",
                "图像",
                640,
                480,
                1,
                false);

            Assert.AreEqual("图像采集0.图像 (640×480)", item.DisplayLabel);
            Assert.AreEqual("图像采集0", item.NodeName);
            Assert.AreEqual("图像", item.PortDisplayName);
            Assert.AreEqual(640, item.WidthPx);
            Assert.AreEqual(480, item.HeightPx);
            Assert.AreEqual(1, item.ChannelCount);
            Assert.IsFalse(item.HasReducedDomain);
            Assert.AreEqual("n_cam:Image", item.Key.KeyText);
        }

        [TestMethod]
        public void ImageSourceEntry_UsesExplicitReducedDomainFlagOrFrameMetadata()
        {
            VisionFrameSnapshot implicitFrame;
            StudioImageSourceEntry implicitEntry = CreateImageEntry(
                "n_cam", "图像采集0", 64, 48, "Image", "图像", out implicitFrame);

            VisionFrameSnapshot explicitFrame = MediaTestFrames.CreateFrame("创建区域0", 32, 24);
            var explicitEntry = new StudioImageSourceEntry(
                "n_roi", "创建区域0", "ROI", "区域图像", explicitFrame, hasReducedDomain: true);

            Assert.IsFalse(implicitEntry.Item.HasReducedDomain);
            Assert.IsTrue(explicitEntry.Item.HasReducedDomain);
            Assert.AreEqual("图像采集0.图像 (64×48)", implicitEntry.Item.DisplayLabel);
            Assert.AreEqual("创建区域0.区域图像 (32×24)", explicitEntry.Item.DisplayLabel);
            Assert.AreSame(implicitFrame, implicitEntry.Frame);
            Assert.AreSame(explicitFrame, explicitEntry.Frame);

            using (new StudioRunMediaSnapshot(1, new[] { implicitEntry, explicitEntry }))
            {
            }

            AssertFrameDisposed(implicitFrame);
            AssertFrameDisposed(explicitFrame);
        }

        [TestMethod]
        public void ApplySnapshot_FirstSnapshot_DefaultsToFirstImageSource()
        {
            using (var controller = new StudioImageSourceSelectionController())
            {
                StudioRunMediaSnapshot snapshot = new StudioRunMediaSnapshot(
                    1,
                    new[]
                    {
                        CreateImageEntry("n_cam", "图像采集0", 64, 48),
                        CreateImageEntry("n_roi", "创建区域0", 32, 24, "ROI", "区域图像")
                    });

                controller.ApplySnapshot(snapshot);

                Assert.AreSame(snapshot, controller.CurrentSnapshot);
                Assert.AreEqual(2, controller.ImageSources.Count);
                Assert.AreEqual("图像采集0.图像 (64×48)", controller.ImageSources[0].DisplayLabel);
                Assert.AreEqual("创建区域0.区域图像 (32×24)", controller.ImageSources[1].DisplayLabel);
                Assert.AreEqual(new StudioImageSourceKey("n_cam", "Image"), controller.SelectedKey);
                Assert.AreSame(controller.ImageSources[0], controller.SelectedItem);
                Assert.IsTrue(controller.HasSelection);
                Assert.AreEqual(1, controller.SelectedItem.ChannelCount);
                Assert.IsFalse(controller.SelectedItem.HasReducedDomain);
            }
        }

        [TestMethod]
        public void ApplySnapshot_NextGeneration_PreservesUserSelection_AndReleasesOldSnapshot()
        {
            using (var controller = new StudioImageSourceSelectionController())
            {
                StudioRunMediaSnapshot gen1 = new StudioRunMediaSnapshot(
                    1,
                    new[]
                    {
                        CreateImageEntry("n_cam", "图像采集0", 64, 48),
                        CreateImageEntry("n_roi", "创建区域0", 32, 24, "ROI", "区域图像")
                    });
                controller.ApplySnapshot(gen1);

                var roiKey = new StudioImageSourceKey("n_roi", "ROI");
                Assert.IsTrue(controller.SelectSource(roiKey));
                Assert.AreEqual(roiKey, controller.SelectedKey);

                VisionFrameSnapshot oldCameraFrame;
                Assert.IsTrue(gen1.TryGetFrame(new StudioImageSourceKey("n_cam", "Image"), out oldCameraFrame));

                StudioRunMediaSnapshot gen2 = new StudioRunMediaSnapshot(
                    2,
                    new[]
                    {
                        CreateImageEntry("n_cam", "图像采集0", 80, 60),
                        CreateImageEntry("n_roi", "创建区域0", 40, 30, "ROI", "区域图像"),
                        CreateImageEntry("n_roi2", "创建区域1", 10, 10, "ROI", "区域图像")
                    });
                controller.ApplySnapshot(gen2);

                Assert.AreSame(gen2, controller.CurrentSnapshot);
                Assert.AreEqual(2, controller.CurrentSnapshot.GenerationId);
                Assert.AreEqual(roiKey, controller.SelectedKey);
                Assert.AreEqual("创建区域0.区域图像 (40×30)", controller.SelectedItem.DisplayLabel);
                Assert.AreEqual(3, controller.ImageSources.Count);

                Assert.IsFalse(gen1.TryGetFrame(new StudioImageSourceKey("n_cam", "Image"), out _));
                AssertFrameDisposed(oldCameraFrame);
                Assert.IsTrue(gen2.TryGetFrame(roiKey, out VisionFrameSnapshot newRoiFrame));
                Assert.AreEqual(40, newRoiFrame.WidthPx);
                Assert.AreEqual(30, newRoiFrame.HeightPx);
            }
        }

        [TestMethod]
        public void ApplySnapshot_SelectedKeyDisappears_FallsBackToFirstItem()
        {
            using (var controller = new StudioImageSourceSelectionController())
            {
                StudioRunMediaSnapshot gen1 = new StudioRunMediaSnapshot(
                    1,
                    new[]
                    {
                        CreateImageEntry("n_cam", "图像采集0", 64, 48),
                        CreateImageEntry("n_roi", "创建区域0", 32, 24, "ROI", "区域图像")
                    });
                controller.ApplySnapshot(gen1);
                var removedKey = new StudioImageSourceKey("n_roi", "ROI");
                Assert.IsTrue(controller.SelectSource(removedKey));
                VisionFrameSnapshot oldRoiFrame;
                Assert.IsTrue(gen1.TryGetFrame(removedKey, out oldRoiFrame));

                StudioRunMediaSnapshot gen2 = new StudioRunMediaSnapshot(
                    2,
                    new[]
                    {
                        CreateImageEntry("n_new", "图像采集新", 48, 36),
                        CreateImageEntry("n_cam", "图像采集0", 64, 48)
                    });
                controller.ApplySnapshot(gen2);

                Assert.AreEqual(new StudioImageSourceKey("n_new", "Image"), controller.SelectedKey);
                Assert.AreEqual("图像采集新.图像 (48×36)", controller.SelectedItem.DisplayLabel);
                AssertFrameDisposed(oldRoiFrame);
            }
        }

        [TestMethod]
        public void ApplySnapshot_EmptySources_ClearsSelectionAndReleasesOldFrames()
        {
            using (var controller = new StudioImageSourceSelectionController())
            {
                StudioRunMediaSnapshot gen1 = new StudioRunMediaSnapshot(
                    1,
                    new[] { CreateImageEntry("n_cam", "图像采集0", 64, 48) });
                controller.ApplySnapshot(gen1);

                VisionFrameSnapshot frame;
                Assert.IsTrue(gen1.TryGetFrame(new StudioImageSourceKey("n_cam", "Image"), out frame));

                StudioRunMediaSnapshot gen2 = new StudioRunMediaSnapshot(2);
                controller.ApplySnapshot(gen2);

                Assert.AreSame(gen2, controller.CurrentSnapshot);
                Assert.AreEqual(0, controller.ImageSources.Count);
                Assert.IsNull(controller.SelectedKey);
                Assert.IsNull(controller.SelectedItem);
                Assert.IsFalse(controller.HasSelection);
                AssertFrameDisposed(frame);

                Assert.IsFalse(controller.CreateOwnedDisplayFrameCopy(out VisionFrameSnapshot displayCopy));
                Assert.IsNull(displayCopy);
                OperationResult<VisionFrameSnapshot> result = controller.CreateOwnedDisplayFrameCopy();
                Assert.IsFalse(result.IsSuccess);
                Assert.AreEqual("IMAGE_SOURCE_NOT_SELECTED", result.ErrorCode);
                Assert.IsNull(result.Value);
            }
        }

        [TestMethod]
        public void ApplySnapshot_StaleGeneration_DisposesIncomingAndIgnores()
        {
            using (var controller = new StudioImageSourceSelectionController())
            {
                StudioRunMediaSnapshot gen5 = new StudioRunMediaSnapshot(
                    5,
                    new[] { CreateImageEntry("n_cam", "图像采集0", 64, 48) });
                controller.ApplySnapshot(gen5);

                VisionFrameSnapshot staleFrame;
                StudioRunMediaSnapshot stale = new StudioRunMediaSnapshot(
                    3,
                    new[]
                    {
                        CreateImageEntry("n_stale", "过期采集", 16, 16, "Image", "图像", out staleFrame)
                    });

                controller.ApplySnapshot(stale);

                Assert.AreSame(gen5, controller.CurrentSnapshot);
                Assert.AreEqual(5, controller.CurrentSnapshot.GenerationId);
                Assert.AreEqual(1, controller.ImageSources.Count);
                Assert.AreEqual("图像采集0.图像 (64×48)", controller.ImageSources[0].DisplayLabel);
                Assert.AreEqual(new StudioImageSourceKey("n_cam", "Image"), controller.SelectedKey);

                Assert.IsFalse(stale.TryGetFrame(new StudioImageSourceKey("n_stale", "Image"), out _));
                AssertFrameDisposed(staleFrame);
                Assert.IsTrue(gen5.TryGetFrame(new StudioImageSourceKey("n_cam", "Image"), out VisionFrameSnapshot liveFrame));
                Assert.AreEqual(64, liveFrame.WidthPx);
                Assert.IsFalse(controller.SelectSource(new StudioImageSourceKey("n_stale", "Image")));
            }
        }

        [TestMethod]
        public void ApplySnapshot_SameGeneration_IsAcceptedAndReplacesOld()
        {
            using (var controller = new StudioImageSourceSelectionController())
            {
                StudioRunMediaSnapshot gen4First = new StudioRunMediaSnapshot(
                    4,
                    new[] { CreateImageEntry("n_a", "采集A", 64, 48) });
                controller.ApplySnapshot(gen4First);
                VisionFrameSnapshot firstFrame;
                Assert.IsTrue(gen4First.TryGetFrame(new StudioImageSourceKey("n_a", "Image"), out firstFrame));

                StudioRunMediaSnapshot gen4Second = new StudioRunMediaSnapshot(
                    4,
                    new[] { CreateImageEntry("n_b", "采集B", 32, 16) });
                controller.ApplySnapshot(gen4Second);

                Assert.AreSame(gen4Second, controller.CurrentSnapshot);
                Assert.AreEqual(new StudioImageSourceKey("n_b", "Image"), controller.SelectedKey);
                AssertFrameDisposed(firstFrame);
            }
        }

        [TestMethod]
        public void ApplySnapshot_Null_ClearsCurrentSnapshot()
        {
            using (var controller = new StudioImageSourceSelectionController())
            {
                StudioRunMediaSnapshot gen1 = new StudioRunMediaSnapshot(
                    1,
                    new[] { CreateImageEntry("n_cam", "图像采集0", 64, 48) });
                controller.ApplySnapshot(gen1);
                VisionFrameSnapshot frame;
                Assert.IsTrue(gen1.TryGetFrame(new StudioImageSourceKey("n_cam", "Image"), out frame));

                controller.ApplySnapshot(null);

                Assert.IsNull(controller.CurrentSnapshot);
                Assert.IsNull(controller.SelectedKey);
                Assert.AreEqual(0, controller.ImageSources.Count);
                AssertFrameDisposed(frame);
            }
        }

        [TestMethod]
        public void ApplySnapshot_SameInstance_DoesNotDisposeItself()
        {
            using (var controller = new StudioImageSourceSelectionController())
            {
                StudioRunMediaSnapshot gen1 = new StudioRunMediaSnapshot(
                    1,
                    new[] { CreateImageEntry("n_cam", "图像采集0", 64, 48) });
                controller.ApplySnapshot(gen1);
                controller.ApplySnapshot(gen1);

                Assert.AreSame(gen1, controller.CurrentSnapshot);
                Assert.IsTrue(gen1.TryGetFrame(new StudioImageSourceKey("n_cam", "Image"), out VisionFrameSnapshot frame));
                Assert.AreEqual(64, frame.WidthPx);
            }
        }

        [TestMethod]
        public void Clear_ReleasesSnapshotAndSelection_ResetsGenerationGate_Idempotently()
        {
            using (var controller = new StudioImageSourceSelectionController())
            {
                StudioRunMediaSnapshot gen5 = new StudioRunMediaSnapshot(
                    5,
                    new[] { CreateImageEntry("n_cam", "图像采集0", 64, 48) });
                controller.ApplySnapshot(gen5);
                VisionFrameSnapshot frame;
                Assert.IsTrue(gen5.TryGetFrame(new StudioImageSourceKey("n_cam", "Image"), out frame));

                controller.Clear();
                controller.Clear();

                Assert.IsNull(controller.CurrentSnapshot);
                Assert.AreEqual(0, controller.ImageSources.Count);
                Assert.IsNull(controller.SelectedKey);
                Assert.IsNull(controller.SelectedItem);
                AssertFrameDisposed(frame);
                Assert.IsFalse(controller.CreateOwnedDisplayFrameCopy(out VisionFrameSnapshot copy));
                Assert.IsNull(copy);

                // Clear 为代际重置：之后较小代际号的新快照仍可正常应用。
                StudioRunMediaSnapshot gen2 = new StudioRunMediaSnapshot(
                    2,
                    new[] { CreateImageEntry("n_new", "新采集", 20, 10) });
                controller.ApplySnapshot(gen2);

                Assert.AreSame(gen2, controller.CurrentSnapshot);
                Assert.AreEqual(new StudioImageSourceKey("n_new", "Image"), controller.SelectedKey);
                Assert.AreEqual("新采集.图像 (20×10)", controller.SelectedItem.DisplayLabel);
            }
        }

        [TestMethod]
        public void SelectSource_UnknownOrNullKey_IsRejectedWithoutChangingSelection()
        {
            using (var controller = new StudioImageSourceSelectionController())
            {
                Assert.IsFalse(controller.SelectSource(new StudioImageSourceKey("n_cam", "Image")));
                Assert.ThrowsException<ArgumentNullException>(() => controller.SelectSource(null));

                controller.ApplySnapshot(new StudioRunMediaSnapshot(
                    1,
                    new[]
                    {
                        CreateImageEntry("n_cam", "图像采集0", 64, 48),
                        CreateImageEntry("n_roi", "创建区域0", 32, 24, "ROI", "区域图像")
                    }));

                Assert.IsFalse(controller.SelectSource(new StudioImageSourceKey("n_unknown", "Image")));
                Assert.AreEqual(new StudioImageSourceKey("n_cam", "Image"), controller.SelectedKey);

                var roiKey = new StudioImageSourceKey("n_roi", "ROI");
                Assert.IsTrue(controller.SelectSource(roiKey));
                Assert.AreEqual(roiKey, controller.SelectedKey);
                Assert.AreEqual("创建区域0.区域图像 (32×24)", controller.SelectedItem.DisplayLabel);

                // 键比较大小写敏感，不得误选。
                Assert.IsFalse(controller.SelectSource(new StudioImageSourceKey("n_roi", "roi")));
                Assert.AreEqual(roiKey, controller.SelectedKey);
            }
        }

        [TestMethod]
        public void DisplayCopyOwnership_IsIsolatedFromSnapshot_AndAllGuardsReturnToZero()
        {
            var sourceBag = new HalconResourceBag();
            VisionFrameSnapshot sourceFrame = null;
            VisionFrameSnapshot frameInSnapshot = null;
            VisionFrameSnapshot displayCopy = null;
            VisionFrameSnapshot secondDisplayCopy = null;
            StudioImageSourceSelectionController controller = new StudioImageSourceSelectionController();
            try
            {
                RawHalconImage rawImage = MediaTestFrames.CreateRawByteImage(64, 48);
                sourceBag.Own(rawImage);
                Assert.AreEqual(1, sourceBag.ActiveGuards);

                sourceFrame = MediaTestFrames.CopyOwned(rawImage, "图像采集0");

                // 源图像守卫全部释放（ActiveGuards == 0）后，帧副本仍独立可用。
                sourceBag.Dispose();
                Assert.AreEqual(0, sourceBag.ActiveGuards);

                StudioRunMediaSnapshot snapshot = new StudioRunMediaSnapshot(
                    1,
                    new[] { new StudioImageSourceEntry("n_cam", "图像采集0", "Image", "图像", sourceFrame) });
                controller.ApplySnapshot(snapshot);
                var key = new StudioImageSourceKey("n_cam", "Image");

                Assert.IsTrue(controller.CreateOwnedDisplayFrameCopy(out displayCopy));
                Assert.IsNotNull(displayCopy);
                Assert.AreNotSame(sourceFrame, displayCopy);
                Assert.AreEqual("图像采集0", displayCopy.SourceNodeName);
                Assert.AreEqual(48, displayCopy.HeightPx);
                Assert.AreEqual(1, displayCopy.ChannelCount);
                MediaTestFrames.AssertFrameAlive(displayCopy, 1);

                // 释放显示副本不影响快照持有的原帧。
                displayCopy.Dispose();
                AssertFrameDisposed(displayCopy);
                displayCopy = null;

                Assert.IsTrue(snapshot.TryGetFrame(key, out frameInSnapshot));
                Assert.AreSame(sourceFrame, frameInSnapshot);
                MediaTestFrames.AssertFrameAlive(frameInSnapshot, 1);

                // 释放快照（控制器 Dispose）不影响已移交画布的显示副本。
                Assert.IsTrue(controller.CreateOwnedDisplayFrameCopy(out secondDisplayCopy));
                controller.Dispose();

                Assert.IsFalse(snapshot.TryGetFrame(key, out _));
                AssertFrameDisposed(frameInSnapshot);
                MediaTestFrames.AssertFrameAlive(secondDisplayCopy, 1);
                Assert.AreEqual(64, secondDisplayCopy.WidthPx);

                secondDisplayCopy.Dispose();
                AssertFrameDisposed(secondDisplayCopy);
                secondDisplayCopy = null;
                Assert.AreEqual(0, sourceBag.ActiveGuards);
            }
            finally
            {
                if (displayCopy != null)
                {
                    displayCopy.Dispose();
                }

                if (secondDisplayCopy != null)
                {
                    secondDisplayCopy.Dispose();
                }

                controller.Dispose();
                sourceBag.Dispose();
            }

            Assert.AreEqual(0, sourceBag.ActiveGuards);
        }

        [TestMethod]
        public void DisplayCopy_WithNoSnapshotOrSelection_ReturnsExplicitFailure()
        {
            using (var controller = new StudioImageSourceSelectionController())
            {
                OperationResult<VisionFrameSnapshot> emptyResult = controller.CreateOwnedDisplayFrameCopy();
                Assert.IsFalse(emptyResult.IsSuccess);
                Assert.AreEqual("IMAGE_SOURCE_NOT_SELECTED", emptyResult.ErrorCode);
                Assert.IsNull(emptyResult.Value);
                Assert.IsFalse(controller.CreateOwnedDisplayFrameCopy(out VisionFrameSnapshot copy));
                Assert.IsNull(copy);
            }
        }

        [TestMethod]
        public void Dispose_IsIdempotent_ReleasesSnapshot_AndRejectsFurtherUse()
        {
            var controller = new StudioImageSourceSelectionController();
            StudioRunMediaSnapshot gen1 = new StudioRunMediaSnapshot(
                1,
                new[] { CreateImageEntry("n_cam", "图像采集0", 64, 48) });
            controller.ApplySnapshot(gen1);
            VisionFrameSnapshot frame;
            Assert.IsTrue(gen1.TryGetFrame(new StudioImageSourceKey("n_cam", "Image"), out frame));

            controller.Dispose();
            controller.Dispose();

            Assert.IsTrue(controller.IsDisposed);
            Assert.IsNull(controller.CurrentSnapshot);
            Assert.IsNull(controller.SelectedKey);
            Assert.IsNull(controller.SelectedItem);
            Assert.AreEqual(0, controller.ImageSources.Count);
            AssertFrameDisposed(frame);
            Assert.IsFalse(controller.CreateOwnedDisplayFrameCopy(out VisionFrameSnapshot copy));
            Assert.IsNull(copy);
            OperationResult<VisionFrameSnapshot> released = controller.CreateOwnedDisplayFrameCopy();
            Assert.IsFalse(released.IsSuccess);
            Assert.AreEqual("IMAGE_SOURCE_CONTROLLER_DISPOSED", released.ErrorCode);
            Assert.ThrowsException<ObjectDisposedException>(
                () => controller.SelectSource(new StudioImageSourceKey("n_cam", "Image")));

            VisionFrameSnapshot rejectedFrame;
            StudioRunMediaSnapshot rejected = new StudioRunMediaSnapshot(
                2,
                new[] { CreateImageEntry("n_next", "下一采集", 16, 16, "Image", "图像", out rejectedFrame) });
            Assert.ThrowsException<ObjectDisposedException>(() => controller.ApplySnapshot(rejected));
            AssertFrameDisposed(rejectedFrame);
        }

        [TestMethod]
        public void RunMediaSnapshot_Dispose_ReleasesAllFrames_Idempotently()
        {
            VisionFrameSnapshot frameA;
            VisionFrameSnapshot frameB;
            StudioRunMediaSnapshot snapshot = new StudioRunMediaSnapshot(
                4,
                new[]
                {
                    CreateImageEntry("n_cam", "图像采集0", 64, 48, "Image", "图像", out frameA),
                    CreateImageEntry("n_roi", "创建区域0", 32, 24, "ROI", "区域图像", out frameB)
                },
                new[] { StudioPortValueSnapshot.Create("n_cam", "Width", 64) });

            Assert.AreEqual(4, snapshot.GenerationId);
            Assert.IsTrue(snapshot.HasImageSources);
            Assert.IsFalse(snapshot.TryGetFrame(null, out _));

            string text;
            Assert.IsTrue(snapshot.TryGetPortValue("n_cam", "Width", out text));
            Assert.AreEqual("64", text);

            snapshot.Dispose();
            snapshot.Dispose();

            AssertFrameDisposed(frameA);
            AssertFrameDisposed(frameB);
            Assert.IsFalse(snapshot.TryGetFrame(new StudioImageSourceKey("n_cam", "Image"), out _));
            Assert.IsFalse(snapshot.TryGetFrame(new StudioImageSourceKey("n_roi", "ROI"), out _));
            Assert.IsFalse(snapshot.TryGetPortValue("n_cam", "Width", out text));
            Assert.IsNull(text);
            Assert.IsFalse(snapshot.TryGetPortValue("n_cam", "Image", out text));
            Assert.IsNull(text);
        }

        [TestMethod]
        public void RunMediaSnapshot_PortValueResolution_PrefersExplicitThenFrameSummary()
        {
            StudioRunMediaSnapshot withExplicit = new StudioRunMediaSnapshot(
                7,
                new[] { CreateImageEntry("n_cam", "图像采集0", 64, 48) },
                new[]
                {
                    StudioPortValueSnapshot.Create("n_cam", "Width", 64),
                    StudioPortValueSnapshot.Create("n_cam", "Empty", null),
                    new StudioPortValueSnapshot("n_cam", "Blank", "ignored", false),
                    StudioPortValueSnapshot.Create("n_cam", "Image", "显式覆盖")
                });
            using (withExplicit)
            {
                string text;
                Assert.IsTrue(withExplicit.TryGetPortValue("n_cam", "Width", out text));
                Assert.AreEqual("64", text);
                Assert.IsTrue(withExplicit.TryGetPortValue("n_cam", "Image", out text));
                Assert.AreEqual("显式覆盖", text);
                Assert.IsFalse(withExplicit.TryGetPortValue("n_cam", "Empty", out text));
                Assert.IsNull(text);
                Assert.IsFalse(withExplicit.TryGetPortValue("n_cam", "Blank", out text));
                Assert.IsFalse(withExplicit.TryGetPortValue("n_cam", "Missing", out text));
                Assert.IsFalse(withExplicit.TryGetPortValue(null, "Width", out text));
                Assert.IsFalse(withExplicit.TryGetPortValue("n_cam", string.Empty, out text));
                Assert.IsFalse(withExplicit.TryGetPortValue("n_other", "Image", out text));
                Assert.IsFalse(withExplicit.TryGetPortValue("n_cam", "IMAGE", out text));

                StudioPortValueSnapshot blankText = StudioPortValueSnapshot.Create("n_cam", "BlankText", "   ");
                Assert.IsFalse(blankText.HasValue);
                Assert.AreEqual("—", blankText.FormattedValue);
            }

            StudioRunMediaSnapshot fallback = new StudioRunMediaSnapshot(
                8,
                new[] { CreateImageEntry("n_cam", "图像采集0", 64, 48) });
            using (fallback)
            {
                string text;
                Assert.IsTrue(fallback.TryGetPortValue("n_cam", "Image", out text));
                Assert.AreEqual("64×48 (1ch)", text);
                Assert.IsFalse(fallback.TryGetPortValue("n_cam", "Width", out text));
            }
        }

        [TestMethod]
        public void RunMediaSnapshot_DuplicateOrInvalidEntries_ThrowWithoutTakingOwnership()
        {
            VisionFrameSnapshot frameA;
            VisionFrameSnapshot frameB;
            StudioImageSourceEntry first = CreateImageEntry(
                "n_cam", "图像采集0", 64, 48, "Image", "图像", out frameA);
            StudioImageSourceEntry duplicate = CreateImageEntry(
                "n_cam", "图像采集0副本", 32, 24, "Image", "图像", out frameB);

            Assert.ThrowsException<ArgumentException>(
                () => new StudioRunMediaSnapshot(1, new[] { first, duplicate }));

            // 构造失败时不接管所有权：两帧仍可由调用方安全释放。
            MediaTestFrames.AssertFrameAlive(frameA, 1);
            MediaTestFrames.AssertFrameAlive(frameB, 1);
            frameA.Dispose();
            frameB.Dispose();
            AssertFrameDisposed(frameA);
            AssertFrameDisposed(frameB);

            Assert.ThrowsException<ArgumentException>(
                () => new StudioRunMediaSnapshot(1, new StudioImageSourceEntry[] { null }));
            Assert.ThrowsException<ArgumentException>(
                () => new StudioRunMediaSnapshot(
                    1,
                    null,
                    new[]
                    {
                        StudioPortValueSnapshot.Create("n", "X", 1.0),
                        StudioPortValueSnapshot.Create("n", "X", 2.0)
                    }));
            Assert.ThrowsException<ArgumentException>(
                () => new StudioRunMediaSnapshot(1, null, new StudioPortValueSnapshot[] { null }));
            Assert.ThrowsException<ArgumentException>(
                () => new StudioPortValueSnapshot(string.Empty, "X", "1", true));
            Assert.ThrowsException<ArgumentException>(
                () => new StudioPortValueSnapshot("n", " ", "1", true));

            StudioPortValueSnapshot nullValue = StudioPortValueSnapshot.Create("n", "X", null);
            Assert.IsFalse(nullValue.HasValue);
            Assert.AreEqual("—", nullValue.FormattedValue);
        }

        private static StudioImageSourceEntry CreateImageEntry(
            string nodeKey,
            string nodeName,
            int widthPx,
            int heightPx,
            string portName = "Image",
            string portDisplayName = "图像")
        {
            VisionFrameSnapshot frame;
            return CreateImageEntry(nodeKey, nodeName, widthPx, heightPx, portName, portDisplayName, out frame);
        }

        private static StudioImageSourceEntry CreateImageEntry(
            string nodeKey,
            string nodeName,
            int widthPx,
            int heightPx,
            string portName,
            string portDisplayName,
            out VisionFrameSnapshot frame)
        {
            frame = CreateFrame(nodeName, widthPx, heightPx);
            return new StudioImageSourceEntry(nodeKey, nodeName, portName, portDisplayName, frame);
        }

        private static VisionFrameSnapshot CreateFrame(string sourceNodeName, int widthPx, int heightPx)
        {
            return MediaTestFrames.CreateFrame(sourceNodeName, widthPx, heightPx);
        }

        private static void AssertFrameDisposed(VisionFrameSnapshot frame)
        {
            MediaTestFrames.AssertFrameDisposed(frame);
        }
    }

    /// <summary>
    /// 测试专用原始 HALCON 图像句柄包装：因 <c>StudioB1b.Tests</c> 不直接引用 <c>visiondotnet.dll</c>，
    /// 以反射创建真实 <c>HImage</c> 并交 <see cref="HalconResourceBag"/> 托管，模拟“源图像资源”。
    /// </summary>
    internal sealed class RawHalconImage : IDisposable
    {
        private object _image;
        private int _disposed;

        internal RawHalconImage(object image)
        {
            _image = image ?? throw new ArgumentNullException(nameof(image));
        }

        internal object ImageValue
        {
            get
            {
                if (Volatile.Read(ref _disposed) != 0)
                {
                    throw new ObjectDisposedException(nameof(RawHalconImage));
                }

                return Volatile.Read(ref _image);
            }
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0)
            {
                return;
            }

            IDisposable owned = Interlocked.Exchange(ref _image, null) as IDisposable;
            if (owned != null)
            {
                owned.Dispose();
            }
        }
    }

    /// <summary>
    /// 测试帧工厂：经反射调用真实 <c>HImage</c> 构造与 <see cref="VisionFrameSnapshot.CreateOwnedCopy"/>，
    /// 在不向测试工程新增 <c>visiondotnet</c> 程序集引用的前提下产出真实 HALCON 帧副本并校验释放状态。
    /// </summary>
    internal static class MediaTestFrames
    {
        private static readonly PropertyInfo ImageProperty = typeof(VisionFrameSnapshot).GetProperty(
            "Image",
            BindingFlags.Public | BindingFlags.Instance);

        private static readonly Type HImageType = ImageProperty.PropertyType;

        private static readonly ConstructorInfo HImageByteConstructor = HImageType.GetConstructor(
            BindingFlags.Public | BindingFlags.Instance,
            null,
            new[] { typeof(string), typeof(int), typeof(int) },
            null);

        private static readonly MethodInfo CreateOwnedCopyMethod = typeof(VisionFrameSnapshot).GetMethod(
            "CreateOwnedCopy",
            BindingFlags.Public | BindingFlags.Static,
            null,
            new[]
            {
                HImageType,
                typeof(string),
                typeof(IReadOnlyList<OverlayShapeDescriptor>),
                typeof(IReadOnlyList<OverlayTextDescriptor>),
                typeof(bool),
                typeof(double),
                typeof(double)
            },
            null);

        private static readonly MethodInfo GetImageSizeMethod = HImageType.GetMethod(
            "GetImageSize",
            BindingFlags.Public | BindingFlags.Instance,
            null,
            new[] { typeof(int).MakeByRefType(), typeof(int).MakeByRefType() },
            null);

        internal static RawHalconImage CreateRawByteImage(int widthPx, int heightPx)
        {
            Assert.IsNotNull(ImageProperty, "未找到 VisionFrameSnapshot.Image 属性。");
            Assert.IsNotNull(HImageByteConstructor, "未找到 HImage(string, int, int) 构造函数。");
            HalconRuntime.EnsureInitialized();
            object image = HImageByteConstructor.Invoke(new object[] { "byte", widthPx, heightPx });
            return new RawHalconImage(image);
        }

        internal static VisionFrameSnapshot CopyOwned(RawHalconImage raw, string sourceNodeName)
        {
            Assert.IsNotNull(CreateOwnedCopyMethod, "未找到 VisionFrameSnapshot.CreateOwnedCopy 方法。");
            object result = CreateOwnedCopyMethod.Invoke(
                null,
                new object[] { raw.ImageValue, sourceNodeName, null, null, true, 1.0, 1.0 });
            OperationResult<VisionFrameSnapshot> copy = result as OperationResult<VisionFrameSnapshot>;
            Assert.IsNotNull(copy, "CreateOwnedCopy 返回了非预期结果。");
            Assert.IsTrue(copy.IsSuccess, copy.Message);
            return copy.Value;
        }

        internal static VisionFrameSnapshot CreateFrame(string sourceNodeName, int widthPx, int heightPx)
        {
            using (RawHalconImage raw = CreateRawByteImage(widthPx, heightPx))
            {
                return CopyOwned(raw, sourceNodeName);
            }
        }

        internal static void AssertFrameDisposed(VisionFrameSnapshot frame)
        {
            Assert.IsNotNull(frame);
            TargetInvocationException ex = Assert.ThrowsException<TargetInvocationException>(
                () => ImageProperty.GetValue(frame, null));
            Assert.IsInstanceOfType(ex.InnerException, typeof(ObjectDisposedException));
        }

        internal static void AssertFrameAlive(VisionFrameSnapshot frame, int expectedChannelCount)
        {
            Assert.IsNotNull(frame);
            object image = ImageProperty.GetValue(frame, null);
            Assert.IsNotNull(image);
            Assert.AreEqual(expectedChannelCount, frame.ChannelCount);
            Assert.IsNotNull(GetImageSizeMethod, "未找到 HImage.GetImageSize 方法。");
            object[] sizeArguments = { 0, 0 };
            GetImageSizeMethod.Invoke(image, sizeArguments);
            Assert.AreEqual(frame.WidthPx, (int)sizeArguments[0]);
            Assert.AreEqual(frame.HeightPx, (int)sizeArguments[1]);
        }
    }
}
