using System;
using System.Collections.Generic;
using System.Text;
using MotionSimulator.Core.Alarms;
using MotionSimulator.Core.Io;
using MotionSimulator.Core.Scheduling;
using MotionSimulator.Core.Stations;
using MotionSimulator.Core.Workpieces;

namespace MotionSimulator.Simulation
{
    /// <summary>
    /// 一个 tick 的观测快照。数组都是拷贝出来的：调用方通常复用同一批缓冲区填步骤与 IO，
    /// 直接持有原数组会让整份录制指向最后一次写入的内容。
    /// </summary>
    public sealed class TickRecord
    {
        public TickRecord(long tick, TimeSpan now, string state, int[] steps, bool[] inputs, bool[] outputs, string[] alarms,
            string[] workpieces = null)
        {
            Tick = tick;
            Now = now;
            State = state;
            Steps = steps == null ? new int[0] : (int[])steps.Clone();
            Inputs = inputs == null ? new bool[0] : (bool[])inputs.Clone();
            Outputs = outputs == null ? new bool[0] : (bool[])outputs.Clone();
            Alarms = alarms == null ? new string[0] : (string[])alarms.Clone();
            Workpieces = workpieces == null ? new string[0] : (string[])workpieces.Clone();
        }

        public long Tick { get; }

        public TimeSpan Now { get; }

        public string State { get; }

        /// <summary>按工站添加顺序 × 流道展平。工站 id 枚举序是可以与之合法分叉的声明序，不能拿来排序。</summary>
        public int[] Steps { get; }

        public bool[] Inputs { get; }

        public bool[] Outputs { get; }

        /// <summary>遗留报警码（如 "3004"），不是消息文本。</summary>
        public string[] Alarms { get; }

        /// <summary>按工站添加顺序 × 流道展平的在制工件 ID；槽位无工件写空串，顺序与 <see cref="Steps"/> 一致。</summary>
        public string[] Workpieces { get; }
    }

    /// <summary>
    /// 逐 tick 记录器。JSON 手写拼接而不引序列化库：net48 上 System.Text.Json 要额外的 NuGet 包，
    /// 而格式必须逐字节可控——录制文件进版本库、跨机器 diff 比对，任何库的默认行为变化都会污染历史。
    /// <para>
    /// 输入域：只保证本类写出的录制能被本类读回——<see cref="FromJsonLines"/> 按字段键查找、不校验多余键，
    /// 未知字段与行尾多余字符会被忽略；手写或第三方产生的 JSON 不在保证范围内。
    /// </para>
    /// </summary>
    public sealed class TickRecorder
    {
        readonly List<TickRecord> _records = new List<TickRecord>();

        public IReadOnlyList<TickRecord> Records
        {
            get { return _records; }
        }

        public void Capture(long tick, TimeSpan now, string state, int[] steps, bool[] inputs, bool[] outputs, string[] alarms,
            string[] workpieces = null)
        {
            _records.Add(new TickRecord(tick, now, state, steps, inputs, outputs, alarms, workpieces));
        }

        /// <summary>记一拍整机观测：TickResult 给 tick/时间/状态，调用方给工站步骤、IO 镜像与报警。</summary>
        public void Capture(TickResult result, int[] steps, bool[] inputs, bool[] outputs, string[] alarms,
            string[] workpieces = null)
        {
            if (result == null)
                throw new ArgumentNullException(nameof(result));
            Capture(result.Tick, result.Now, result.State.ToString(), steps, inputs, outputs, alarms, workpieces);
        }

        /// <summary>
        /// 推进一拍并记录整机观测：工站步骤按数组顺序 × 流道展平，IO 镜像直接读总线（读取发生在方法内部 tick 之后）。
        /// 报警只取本拍新增的（快照 <paramref name="alarmCountBeforeTick"/> 之后的部分）：报警中心不去重，
        /// 整份 Records 每拍重记一次，一条报警就会在它之后的每一拍里重复出现，比对时噪音比信号多。
        /// 返回本拍 <see cref="TickResult"/>；调用方不得在调用本方法前再自行 tick，否则一次 Step 会推进两拍。
        /// </summary>
        public TickResult Capture(TickScheduler scheduler, IIoBus io, AlarmCenter alarms, int alarmCountBeforeTick)
        {
            if (scheduler == null)
                throw new ArgumentNullException(nameof(scheduler));
            if (io == null)
                throw new ArgumentNullException(nameof(io));
            if (alarms == null)
                throw new ArgumentNullException(nameof(alarms));
            if (alarmCountBeforeTick < 0 || alarmCountBeforeTick > alarms.Records.Count)
                throw new ArgumentOutOfRangeException("alarmCountBeforeTick", alarmCountBeforeTick, "报警快照位置超出已有记录数。");

            var result = scheduler.Tick();
            var stationSteps = new List<int>();
            for (int s = 0; s < scheduler.Stations.Count; s++)
            {
                var lanes = scheduler.Stations[s].Lanes;
                for (int lane = 0; lane < lanes.Length; lane++)
                    stationSteps.Add(lanes[lane].Step);
            }

            // 工件与步骤同序展平：外层工站数组顺序、内层流道号升序，空槽写空串。
            // 这里按 IStation.Lanes.Length 取流道，而 tracker 按构造时注册的 LaneCount 校验；
            // 两者相等是 IStation 的隐式契约（目前只有 StepStationBase，LaneCount 恒等于 Lanes.Length）。
            // 未注入追踪器时传 null，由 TickRecord 转成空数组。
            string[] workpieces = null;
            if (scheduler.Workpieces != null)
            {
                var placed = new List<string>();
                for (int s = 0; s < scheduler.Stations.Count; s++)
                {
                    var station = scheduler.Stations[s];
                    for (int lane = 0; lane < station.Lanes.Length; lane++)
                    {
                        Workpiece wp;
                        placed.Add(scheduler.Workpieces.TryGet(station.Id, lane, out wp) ? wp.Id : string.Empty);
                    }
                }
                workpieces = placed.ToArray();
            }

            var inputPoints = (INPUT[])Enum.GetValues(typeof(INPUT));
            var ioInputs = new bool[inputPoints.Length];
            for (int i = 0; i < inputPoints.Length; i++)
                ioInputs[i] = io.Read(inputPoints[i]);

            var outputPoints = (OUTPUT[])Enum.GetValues(typeof(OUTPUT));
            var ioOutputs = new bool[outputPoints.Length];
            for (int i = 0; i < outputPoints.Length; i++)
                ioOutputs[i] = io.ReadOutput(outputPoints[i]);

            var fresh = new List<string>();
            for (int i = alarmCountBeforeTick; i < alarms.Records.Count; i++)
                fresh.Add(alarms.Records[i].LegacyCode.ToString(System.Globalization.CultureInfo.InvariantCulture));

            Capture(result, stationSteps.ToArray(), ioInputs, ioOutputs, fresh.ToArray(), workpieces);
            return result;
        }

        public string ToJsonLines()
        {
            var sb = new StringBuilder();
            for (int i = 0; i < _records.Count; i++)
            {
                var r = _records[i];
                sb.Append("{\"tick\":").Append(r.Tick);
                // 总毫秒整数：TimeSpan 的 hh 只有 0~23，跑过 24 小时后会静默回绕，两条记录给出同一个 now。
                sb.Append(",\"now\":").Append((long)r.Now.TotalMilliseconds);
                sb.Append(",\"state\":");
                AppendString(sb, r.State);
                sb.Append(",\"steps\":");
                AppendInts(sb, r.Steps);
                sb.Append(",\"wp\":");
                AppendStrings(sb, r.Workpieces);
                sb.Append(",\"inputs\":");
                AppendBools(sb, r.Inputs);
                sb.Append(",\"outputs\":");
                AppendBools(sb, r.Outputs);
                sb.Append(",\"alarms\":");
                AppendStrings(sb, r.Alarms);
                sb.Append('}');
                // 不用 AppendLine：它随平台给 \r\n 或 \n，同一份录制在两台机器上 diff 会全红。
                sb.Append('\n');
            }
            return sb.ToString();
        }

        public static TickRecorder FromJsonLines(string json)
        {
            if (json == null)
                throw new ArgumentNullException(nameof(json));

            var recorder = new TickRecorder();
            var start = -1;
            var inString = false;
            for (int i = 0; i < json.Length; i++)
            {
                var ch = json[i];

                // 字符串字面量里的 { } 属于内容（工件 ID 就可能含 '}'），不参与记录边界判定。
                // ToJsonLines 把换行写成 \n 两个字符，字面量不会跨行，因此这里不需要按行重置状态。
                if (inString)
                {
                    if (ch == '\\')
                        i++;                    // 跳过被转义的字符，别把 \" 当成收尾引号
                    else if (ch == '"')
                        inString = false;
                    continue;
                }

                if (ch == '"')
                {
                    inString = true;
                }
                else if (ch == '{')
                {
                    // 只让行首那个 '{' 起一条记录：行内的 '{' 可能落在字段值里，不能当记录起点。
                    if (start < 0 && IsLineStart(json, i))
                        start = i;
                }
                else if (ch == '}' && start >= 0)
                {
                    recorder._records.Add(ParseLine(json.Substring(start, i - start + 1)));
                    start = -1;
                }
            }

            // 截断的末行（进程写文件写到一半）不能当空记录悄悄吞掉：解析器不猜半个记录。
            if (start >= 0)
                throw new FormatException("回放录制末行不完整：" + json.Substring(start));
            return recorder;
        }

        static bool IsLineStart(string json, int i)
        {
            for (int k = i - 1; k >= 0; k--)
            {
                var ch = json[k];
                if (ch == '\n')
                    return true;
                if (ch != '\r' && ch != ' ' && ch != '\t')
                    return false;
            }
            return true;
        }

        static TickRecord ParseLine(string line)
        {
            long tick = long.Parse(FieldNumber(line, "\"tick\":"), System.Globalization.CultureInfo.InvariantCulture);
            var ms = double.Parse(FieldNumber(line, "\"now\":"), System.Globalization.CultureInfo.InvariantCulture);
            var state = ParseString(Field(line, "\"state\":"));
            var steps = ParseInts(Field(line, "\"steps\":"));
            var inputs = ParseBools(Field(line, "\"inputs\":"));
            var outputs = ParseBools(Field(line, "\"outputs\":"));
            var alarms = ParseStrings(Field(line, "\"alarms\":"));
            // "wp" 是后加字段：旧录制没有它时按 steps 长度补全空槽，不能用 Field——缺键会抛 FormatException。
            // 不能给空数组：wp 与 steps 等长（同一循环按站展平），长度不等会让旧文件与同场景新录制判不匹配。
            var wp = FieldOrDefault(line, "\"wp\":");
            string[] workpieces;
            if (wp == null)
            {
                workpieces = new string[steps.Length];
                for (int i = 0; i < workpieces.Length; i++)
                    workpieces[i] = string.Empty;        // 空槽用空串，不是 null
            }
            else
            {
                workpieces = ParseStrings(wp);
            }
            return new TickRecord(tick, TimeSpan.FromMilliseconds(ms), state, steps, inputs, outputs, alarms, workpieces);
        }

        static string Field(string line, string key)
        {
            var rest = FieldOrDefault(line, key);
            if (rest == null)
                throw new FormatException("回放录制缺少字段 " + key + "：" + line);
            return rest;
        }

        // 后加字段在旧录制里不存在：缺键返回 null 交给调用方走缺省分支，不能抛。
        static string FieldOrDefault(string line, string key)
        {
            var at = line.IndexOf(key, StringComparison.Ordinal);
            return at < 0 ? null : line.Substring(at + key.Length);
        }

        // 数字字段后面紧跟逗号，直接整段解析会连逗号一起吞进去。
        static string FieldNumber(string line, string key)
        {
            var rest = Field(line, key);
            var end = rest.IndexOf(',');
            return (end < 0 ? rest : rest.Substring(0, end)).Trim();
        }

        static string ParseString(string s)
        {
            var body = QuotedBody(s);
            var sb = new StringBuilder(body.Length);
            for (int i = 0; i < body.Length; i++)
            {
                if (body[i] != '\\')
                {
                    sb.Append(body[i]);
                    continue;
                }
                if (++i >= body.Length)
                    throw new FormatException("字符串以孤立的转义符结尾：" + body);
                switch (body[i])
                {
                    case '"': sb.Append('"'); break;
                    case '\\': sb.Append('\\'); break;
                    case 'n': sb.Append('\n'); break;
                    case 'r': sb.Append('\r'); break;
                    case 't': sb.Append('\t'); break;
                    case 'u':
                        if (i + 4 >= body.Length)
                            throw new FormatException("Unicode 转义不完整：" + body);
                        int code;
                        if (!int.TryParse(body.Substring(i + 1, 4), System.Globalization.NumberStyles.HexNumber,
                                          System.Globalization.CultureInfo.InvariantCulture, out code))
                            throw new FormatException("无法识别的 Unicode 转义：" + body.Substring(i, 5));
                        sb.Append((char)code);
                        i += 4;
                        break;
                    default: throw new FormatException("无法识别的转义序列 \\" + body[i]);
                }
            }
            return sb.ToString();
        }

        // 收尾引号必须未被转义：引号前连续反斜杠为奇数说明它是 \" 的一部分，只有偶数个（含 0 个）
        // 才是字符串结束。取「首个引号配首个引号」在工件 ID 含 \" 时会把内容截断。
        static string QuotedBody(string s)
        {
            var start = s.IndexOf('"');
            if (start < 0)
                throw new FormatException("回放录制字段格式错误：" + s);

            for (int i = start + 1; i < s.Length; i++)
            {
                if (s[i] != '"')
                    continue;

                int slashes = 0;
                for (int k = i - 1; k > start && s[k] == '\\'; k--)
                    slashes++;
                if (slashes % 2 == 0)
                    return s.Substring(start + 1, i - start - 1);
            }
            throw new FormatException("字符串缺少收尾引号：" + s);
        }

        static int[] ParseInts(string array)
        {
            var items = SplitItems(Bracketed(array, '[', ']'));
            var result = new int[items.Length];
            for (int i = 0; i < items.Length; i++)
                result[i] = int.Parse(items[i], System.Globalization.CultureInfo.InvariantCulture);
            return result;
        }

        static bool[] ParseBools(string array)
        {
            var items = SplitItems(Bracketed(array, '[', ']'));
            var result = new bool[items.Length];
            for (int i = 0; i < items.Length; i++)
                result[i] = items[i] == "true";
            return result;
        }

        static string[] ParseStrings(string array)
        {
            var open = array.IndexOf('[');
            if (open < 0)
                throw new FormatException("回放录制字段格式错误：" + array);

            var items = new List<string>();
            int i = open + 1;
            while (true)
            {
                if (i >= array.Length)
                    throw new FormatException("回放录制字段格式错误：" + array);
                // 只有落在字符串字面量之外的 ']' 才是数组收尾：工件 ID 里的 ']' 属于内容。
                if (array[i] == ']')
                    return items.ToArray();
                if (array[i] != '"')
                    throw new FormatException("回放录制字段格式错误：" + array);

                int length = StringLiteralLength(array, i);
                items.Add(ParseString(array.Substring(i, length)));
                i += length;
                if (i < array.Length && array[i] == ',')
                    i++;
            }
        }

        // 引号内的逗号属于内容，不能当分隔符。
        static int StringLiteralLength(string body, int start)
        {
            for (int i = start + 1; i < body.Length; i++)
            {
                if (body[i] == '\\')
                {
                    i++;
                    continue;
                }
                if (body[i] == '"')
                    return i - start + 1;
            }
            throw new FormatException("字符串缺少收尾引号：" + body.Substring(start));
        }

        // 始终取第一个开括号配第一个闭括号：字段串后面接着别的字段，"最后一个闭括号"会跨到后面的字段上去。
        static string Bracketed(string s, char open, char close)
        {
            var a = s.IndexOf(open);
            var b = a < 0 ? -1 : s.IndexOf(close, a + 1);
            if (b < 0)
                throw new FormatException("回放录制字段格式错误：" + s);
            return s.Substring(a + 1, b - a - 1);
        }

        static string[] SplitItems(string body)
        {
            return body.Length == 0 ? new string[0] : body.Split(',');
        }

        static void AppendString(StringBuilder sb, string s)
        {
            sb.Append('"');
            if (s != null)
            {
                for (int i = 0; i < s.Length; i++)
                {
                    var ch = s[i];
                    switch (ch)
                    {
                        case '"': sb.Append("\\\""); break;
                        case '\\': sb.Append("\\\\"); break;
                        case '\n': sb.Append("\\n"); break;
                        case '\r': sb.Append("\\r"); break;
                        case '\t': sb.Append("\\t"); break;
                        default:
                            if (ch < ' ')
                                sb.Append("\\u").Append(((int)ch).ToString("x4"));   // 其余控制字符转义，保持 JSON 合法
                            else
                                sb.Append(ch);
                            break;
                    }
                }
            }
            sb.Append('"');
        }

        static void AppendInts(StringBuilder sb, int[] values)
        {
            sb.Append('[');
            for (int i = 0; i < values.Length; i++)
            {
                if (i > 0)
                    sb.Append(',');
                sb.Append(values[i]);
            }
            sb.Append(']');
        }

        static void AppendBools(StringBuilder sb, bool[] values)
        {
            sb.Append('[');
            for (int i = 0; i < values.Length; i++)
            {
                if (i > 0)
                    sb.Append(',');
                sb.Append(values[i] ? "true" : "false");
            }
            sb.Append(']');
        }

        static void AppendStrings(StringBuilder sb, string[] values)
        {
            sb.Append('[');
            for (int i = 0; i < values.Length; i++)
            {
                if (i > 0)
                    sb.Append(',');
                AppendString(sb, values[i]);
            }
            sb.Append(']');
        }
    }
}
