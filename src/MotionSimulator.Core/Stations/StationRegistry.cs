using System;
using System.Collections.Generic;

namespace MotionSimulator.Core.Stations
{
    /// <summary>
    /// 工站注册表的顺序就是执行顺序：遗留软件靠反射顺序偶然决定先后，
    /// 这里把它固化成显式列表，避免重命名或重新编译悄悄改变整机节拍。
    /// </summary>
    public static class StationRegistry
    {
        static readonly StationDescriptor[] _all =
        {
            new StationDescriptor(StationId.Pick, "取料移栽", 1),
            new StationDescriptor(StationId.NgBelt, "NG皮带", 1),
            new StationDescriptor(StationId.InBelt, "进料皮带", 2),
            new StationDescriptor(StationId.CodeBelt, "扫码皮带", 2),
            new StationDescriptor(StationId.LcdBelt1, "LCD测试皮带1", 2),
            new StationDescriptor(StationId.LcdBelt2, "LCD测试皮带2", 2),
            new StationDescriptor(StationId.BlackBelt, "黑卡测试皮带", 2),
            new StationDescriptor(StationId.BlackBuf, "黑卡测试皮带缓存", 2),
            new StationDescriptor(StationId.CamBelt, "Cam测试皮带", 2),
            new StationDescriptor(StationId.CamBuf, "Cam测试皮带缓存", 2),
            new StationDescriptor(StationId.LightBelt, "白卡测试皮带", 2),
            new StationDescriptor(StationId.LightBuf, "白卡测试皮带缓存", 2),
            new StationDescriptor(StationId.OutBelt, "出料皮带", 2),
            new StationDescriptor(StationId.AdbInit, "ADB初始化", 2),
        };

        public static IReadOnlyList<StationDescriptor> All
        {
            get { return _all; }
        }

        public static int TotalInstances
        {
            get
            {
                int n = 0;
                for (int i = 0; i < _all.Length; i++)
                    n += _all[i].Lanes;
                return n;
            }
        }

        public static string ModuleName(StationId id, int lane)
        {
            var d = Find(id);
            if (lane < 0 || lane >= d.Lanes)
                throw new ArgumentOutOfRangeException("lane", lane, "流道号超出范围。");
            return d.Lanes == 1 ? d.DisplayName : (lane + 1) + "轨道" + d.DisplayName;
        }

        static StationDescriptor Find(StationId id)
        {
            for (int i = 0; i < _all.Length; i++)
            {
                if (_all[i].Id == id)
                    return _all[i];
            }
            throw new ArgumentOutOfRangeException("id", id, "工站未在注册表中登记。");
        }
    }
}
