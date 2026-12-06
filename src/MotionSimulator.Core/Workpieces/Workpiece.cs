using System;
using System.Collections.Generic;

namespace MotionSimulator.Core.Workpieces
{
    public enum WorkpieceState
    {
        Pending,
        Pass,
        Ng,
        Scrapped
    }

    public readonly struct TestRecord
    {
        public TestRecord(string station, string item, bool pass, string detail, long atTick)
        {
            Station = station;
            Item = item;
            Pass = pass;
            Detail = detail;
            AtTick = atTick;
        }

        public readonly string Station;
        public readonly string Item;
        public readonly bool Pass;
        public readonly string Detail;
        public readonly long AtTick;
    }

    public sealed class Workpiece
    {
        readonly List<TestRecord> _tests = new List<TestRecord>();

        public Workpiece(string id, long createdTick)
        {
            if (string.IsNullOrEmpty(id))
                throw new ArgumentException("工件 ID 不能为 null 或空。", nameof(id));
            Id = id;
            CreatedTick = createdTick;
            State = WorkpieceState.Pending;
        }

        public string Id { get; private set; }
        public string Code { get; private set; }
        public string ProCode { get; private set; }
        public WorkpieceState State { get; private set; }
        public string NgReason { get; private set; }

        /// <summary>报废原因；<see cref="Scrap"/> 写入，与 <see cref="NgReason"/> 分开保存。</summary>
        public string ScrapReason { get; private set; }
        public long CreatedTick { get; private set; }
        public IReadOnlyList<TestRecord> Tests { get { return _tests.AsReadOnly(); } }

        public void SetCode(string code)
        {
            Code = code;
        }

        public void SetProCode(string proCode)
        {
            ProCode = proCode;
        }

        public void RecordTest(string station, string item, bool pass, string detail, long atTick)
        {
            _tests.Add(new TestRecord(station, item, pass, detail, atTick));
        }

        public void Judge(bool pass, string reason)
        {
            if (State == WorkpieceState.Scrapped)
                return;

            if (pass)
            {
                if (State == WorkpieceState.Pending)
                    State = WorkpieceState.Pass;
                return;
            }

            State = WorkpieceState.Ng;
            if (NgReason == null)
                NgReason = reason;
        }

        public void Scrap(string reason)
        {
            // reason 不写入 NgReason：NgReason 只表示首次判 Ng 的原因（spec §5.1.1）。
            // 报废原因单独保存，供追溯查询；重复报废以最后一次原因为准。
            ScrapReason = reason;
            State = WorkpieceState.Scrapped;
        }
    }
}
