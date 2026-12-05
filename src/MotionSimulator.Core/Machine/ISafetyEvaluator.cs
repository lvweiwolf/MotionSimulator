namespace MotionSimulator.Core.Machine
{
    /// <summary>
    /// 每 tick 安全评估。由调度器在 IO 快照建立之后、判断急停之前调用，
    /// 评估期间可改状态机、可写安全输出；抛出的异常由调度器原样冒出不吞掉。
    /// </summary>
    public interface ISafetyEvaluator
    {
        SafetyResult Evaluate();
    }
}
