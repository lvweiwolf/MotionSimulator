namespace MotionSimulator.Core.Alarms
{
    /// <summary>报警登记项。取代遗留工程中由调用现场拼字符串的报警文本。</summary>
    public readonly struct AlarmCode
    {
        public AlarmCode(int value, AlarmCategory category, string text)
        {
            Value = value;
            Category = category;
            Text = text;
        }

        public int Value { get; }

        public AlarmCategory Category { get; }

        public string Text { get; }

        public override string ToString()
        {
            return Value + " " + Text;
        }
    }
}
