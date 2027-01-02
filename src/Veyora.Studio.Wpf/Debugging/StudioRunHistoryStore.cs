using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;

namespace Veyora.Studio.Wpf.Debugging
{
    /// <summary>
    /// 有界不可变运行历史存储：仅按新到旧保存 <see cref="StudioRunHistoryEntry"/> 不可变快照，
    /// 与任何界面显示配置完全隔离；每次写入生成新的只读列表，旧快照引用保持不变，支持按工程或清空重置。
    /// 线程安全、零静态可变状态。
    /// </summary>
    public sealed class StudioRunHistoryStore
    {
        /// <summary>默认历史容量上限（条）。</summary>
        public const int DefaultCapacity = 200;

        private static readonly IReadOnlyList<StudioRunHistoryEntry> EmptyEntries =
            new ReadOnlyCollection<StudioRunHistoryEntry>(new StudioRunHistoryEntry[0]);

        private readonly object _sync = new object();
        private readonly int _capacity;
        private IReadOnlyList<StudioRunHistoryEntry> _entries = EmptyEntries;
        private string _projectKey;

        /// <summary>
        /// 创建有界运行历史存储。
        /// </summary>
        /// <param name="capacity">容量上限（正整数），超出后自动淘汰最旧记录。</param>
        public StudioRunHistoryStore(int capacity = DefaultCapacity)
        {
            if (capacity <= 0)
            {
                throw new ArgumentOutOfRangeException(nameof(capacity), "历史容量必须为正整数。");
            }

            _capacity = capacity;
        }

        /// <summary>历史容量上限（条）。</summary>
        public int Capacity
        {
            get { return _capacity; }
        }

        /// <summary>当前历史记录数量。</summary>
        public int Count
        {
            get
            {
                lock (_sync)
                {
                    return _entries.Count;
                }
            }
        }

        /// <summary>
        /// 当前历史记录的只读不可变快照（最新在前，按 <see cref="StudioRunHistoryEntry.SequenceNumber"/> 降序）；
        /// 已返回的快照不会被后续写入或清空修改。
        /// </summary>
        public IReadOnlyList<StudioRunHistoryEntry> Entries
        {
            get
            {
                lock (_sync)
                {
                    return _entries;
                }
            }
        }

        /// <summary>最近一次运行的摘要记录；尚无记录时为 null。</summary>
        public StudioRunHistoryEntry Latest
        {
            get
            {
                lock (_sync)
                {
                    return _entries.Count == 0 ? null : _entries[0];
                }
            }
        }

        /// <summary>当前历史记录归属的工程键（未调用 <see cref="ResetForProject"/> 时为 null）。</summary>
        public string ProjectKey
        {
            get
            {
                lock (_sync)
                {
                    return _projectKey;
                }
            }
        }

        /// <summary>
        /// 追加一条不可变历史记录到最新位置；超过容量上限时自动淘汰最旧记录。返回入参记录本身。
        /// </summary>
        /// <param name="entry">待记录的历史摘要（不得为 null）。</param>
        public StudioRunHistoryEntry Add(StudioRunHistoryEntry entry)
        {
            if (entry == null)
            {
                throw new ArgumentNullException(nameof(entry));
            }

            lock (_sync)
            {
                var updated = new List<StudioRunHistoryEntry>(Math.Min(_entries.Count + 1, _capacity)) { entry };
                int keep = Math.Min(_entries.Count, _capacity - 1);
                for (int i = 0; i < keep; i++)
                {
                    updated.Add(_entries[i]);
                }

                _entries = new ReadOnlyCollection<StudioRunHistoryEntry>(updated);
            }

            return entry;
        }

        /// <summary>清空全部历史记录（保留当前工程键）。</summary>
        public void Clear()
        {
            lock (_sync)
            {
                _entries = EmptyEntries;
            }
        }

        /// <summary>切换工程时重置历史：清空旧工程记录并绑定新的工程键（空白键视为 null）。</summary>
        /// <param name="projectKey">新工程的稳定标识键。</param>
        public void ResetForProject(string projectKey)
        {
            lock (_sync)
            {
                _entries = EmptyEntries;
                _projectKey = string.IsNullOrWhiteSpace(projectKey) ? null : projectKey.Trim();
            }
        }
    }
}
