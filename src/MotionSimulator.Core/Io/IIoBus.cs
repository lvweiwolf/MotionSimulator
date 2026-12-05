namespace MotionSimulator.Core.Io
{
    public interface IIoBus
    {
        void BeginSnapshot();

        bool Read(INPUT p);

        void Write(OUTPUT p, bool v);

        void Commit();

        bool ReadOutput(OUTPUT p);
    }
}
