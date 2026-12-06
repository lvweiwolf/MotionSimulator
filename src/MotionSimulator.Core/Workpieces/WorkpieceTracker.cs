using System;
using System.Collections.Generic;
using MotionSimulator.Core.Stations;

namespace MotionSimulator.Core.Workpieces
{
    /// <summary>
    /// 维护「(工站, 流道) → 工件」的位置表，是「工件在哪」的唯一事实源。
    /// 位置表只存工件引用，用 <see cref="Workpiece.Id"/> 做追溯索引，不复制工件内容。
    /// 字典只做查找：<see cref="Active"/> 显式按 (StationId, lane) 排序，不依赖枚举顺序。
    /// </summary>
    public sealed class WorkpieceTracker
    {
        readonly Dictionary<(StationId, int), Workpiece> _slots;      // 位置 → 工件
        readonly Dictionary<Workpiece, (StationId, int)> _placement;  // 工件 → 位置（引用相等）
        readonly Dictionary<string, Workpiece> _byId;                 // ID → 工件（Clear() 之前只增不减）
        readonly Dictionary<StationId, int> _laneCounts;              // 已注册工站；为空时不校验站与流道

        /// <summary>不注册任何工站，因而不校验站与流道，供独立单元测试使用。</summary>
        public WorkpieceTracker()
        {
            _slots = new Dictionary<(StationId, int), Workpiece>();
            _placement = new Dictionary<Workpiece, (StationId, int)>();
            _byId = new Dictionary<string, Workpiece>(StringComparer.Ordinal);
            _laneCounts = new Dictionary<StationId, int>();
        }

        /// <summary>构造即注册；注册后 <see cref="TryGet"/> / <see cref="TryPlace"/> / <see cref="TryRemove"/>
        /// 会拒绝未注册工站与越界流道。</summary>
        public WorkpieceTracker((StationId id, int laneCount)[] stations) : this()
        {
            if (stations == null)
                throw new ArgumentNullException(nameof(stations));

            for (int i = 0; i < stations.Length; i++)
                RegisterStation(stations[i].id, stations[i].laneCount);
        }

        public void RegisterStation(StationId id, int laneCount)
        {
            if (laneCount < 1)
                throw new ArgumentOutOfRangeException(nameof(laneCount), laneCount, "流道数必须大于 0。");
            if (_laneCounts.ContainsKey(id))
                throw new ArgumentException("工站重复注册：" + id, nameof(id));

            _laneCounts.Add(id, laneCount);
        }

        public Workpiece Create(string id, long createdTick)
        {
            if (string.IsNullOrEmpty(id))
                throw new ArgumentException("工件 ID 不能为 null 或空。", nameof(id));
            if (_byId.ContainsKey(id))
                throw new ArgumentException("工件 ID 重复：" + id, nameof(id));

            var wp = new Workpiece(id, createdTick);
            _byId.Add(id, wp);
            return wp;
        }

        public bool TryGet(StationId station, int lane, out Workpiece wp)
        {
            ValidateSlot(station, lane);
            return _slots.TryGetValue((station, lane), out wp);
        }

        /// <summary>槽位已占用或该工件已在别处上机时返回 false，两种情形都不覆盖、不重复放置。</summary>
        public bool TryPlace(StationId station, int lane, Workpiece wp)
        {
            if (wp == null)
                throw new ArgumentNullException(nameof(wp));
            ValidateSlot(station, lane);

            var slot = (station, lane);
            if (_slots.ContainsKey(slot))
                return false;
            if (_placement.ContainsKey(wp))
                return false;

            // 只接受本 tracker 创建的实例：外部 new 出来的工件（哪怕 ID 相同）
            // 若允许上机，同一 ID 会有两个实例在线，ID 唯一性与位置事实源都会失效。
            Workpiece known;
            if (!_byId.TryGetValue(wp.Id, out known) || !ReferenceEquals(known, wp))
                throw new ArgumentException("工件不是本 tracker 创建的实例：请先调用 Create 取得实例再上机。", nameof(wp));

            _slots.Add(slot, wp);
            _placement.Add(wp, slot);
            return true;
        }

        public bool TryRemove(StationId station, int lane, out Workpiece wp)
        {
            ValidateSlot(station, lane);

            var slot = (station, lane);
            if (!_slots.TryGetValue(slot, out wp))
                return false;

            _slots.Remove(slot);
            _placement.Remove(wp);
            return true;
        }

        public bool TryLocate(string id, out StationId station, out int lane)
        {
            station = default(StationId);
            lane = 0;

            Workpiece wp;
            if (id == null || !_byId.TryGetValue(id, out wp))
                return false;

            (StationId, int) placement;
            if (!_placement.TryGetValue(wp, out placement))
                return false;

            station = placement.Item1;
            lane = placement.Item2;
            return true;
        }

        /// <summary>未找到返回 null。工件下线后仍可通过 ID 追溯。</summary>
        public Workpiece Find(string id)
        {
            if (id == null)
                return null;

            Workpiece wp;
            return _byId.TryGetValue(id, out wp) ? wp : null;
        }

        /// <summary>在制工件快照，按 (StationId, lane) 升序；返回新的列表，不暴露内部字典。</summary>
        public IReadOnlyList<Workpiece> Active
        {
            get
            {
                var entries = new List<KeyValuePair<(StationId, int), Workpiece>>(_slots);
                entries.Sort(CompareSlots);

                var active = new List<Workpiece>(entries.Count);
                for (int i = 0; i < entries.Count; i++)
                    active.Add(entries[i].Value);
                return active;
            }
        }

        /// <summary>清空位置表与 ID 索引，用于回原；工站注册信息保留。</summary>
        public void Clear()
        {
            _slots.Clear();
            _placement.Clear();
            _byId.Clear();
        }

        void ValidateSlot(StationId station, int lane)
        {
            if (_laneCounts.Count == 0)
                return;     // 未注册任何工站时不校验，便于独立测试

            int laneCount;
            if (!_laneCounts.TryGetValue(station, out laneCount))
                throw new ArgumentException("工站未注册：" + station, nameof(station));
            if (lane < 0 || lane >= laneCount)
                throw new ArgumentOutOfRangeException(nameof(lane), lane, "流道号必须落在 [0, " + laneCount + ")。");
        }

        static int CompareSlots(KeyValuePair<(StationId, int), Workpiece> x,
                                KeyValuePair<(StationId, int), Workpiece> y)
        {
            int byStation = x.Key.Item1.CompareTo(y.Key.Item1);
            return byStation != 0 ? byStation : x.Key.Item2.CompareTo(y.Key.Item2);
        }
    }
}
