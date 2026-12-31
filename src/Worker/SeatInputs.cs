namespace AlongDesk;

// Each owner releases only its own holds. A shared physical key stays down until the last owner releases it.
internal sealed class SeatInputs
{
    internal SessionInput Manual { get; }
    private readonly SessionInput worker;

    internal SeatInputs(Func<SessionInput.Native, bool> inject, int width, int height)
    {
        Manual = new(inject, width, height);
        worker = new(inject, width, height, InputOrigin.Automation) { Other = Manual };
        Manual.Other = worker;
    }

    internal SeatReceipt Execute(int sequence, SeatEvent[] events)
    {
        if (events.Length > 20) throw new IOException("Invalid Seat batch.");
        int before = worker.Failed, executed = 0;
        if (events.Length == 0) worker.Release();
        foreach (var e in events)
        {
            switch (e.Kind)
            {
                case SeatCommand.Key: worker.Key(e.A, e.B, 0); break;
                case SeatCommand.Relative: worker.Relative(e.A, e.B); break;
                case SeatCommand.Move: worker.Move(e.A, e.B); break;
                case SeatCommand.Button:
                    if ((e.A & 65535) is 2 or 8 or 32 or 128) worker.Move(e.X, e.Y);
                    if (worker.Failed == before) worker.Button(e.A);
                    break;
                case SeatCommand.Wheel: worker.Wheel(e.A, e.B != 0); break;
                default: throw new IOException("Invalid Seat event.");
            }
            if (worker.Failed != before) break;
            executed++;
        }
        return new(sequence, executed, worker.HeldKeys, worker.HeldButtons,
            worker.Failed == before ? null : "input_failed");
    }

    internal void Resize(int width, int height)
    {
        Manual.Resize(width,height);
        worker.Resize(width,height);
    }

    internal void Close() { Manual.Release(); worker.Release(); }
}
