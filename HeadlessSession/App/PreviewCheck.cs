namespace AlongDesk;

// Each pass needs a matching first frame AND a clean detach acknowledgement.
// The only receiver on this pipe was verified by Route.Accept before the viewer opened.
internal sealed class PreviewCheck(int session, bool rateMatches)
{
    public static readonly CaptureMode[] Modes=[CaptureMode.Auto,CaptureMode.DXGI,CaptureMode.WGC];
    public int Completed { get; private set; }
    public int Generation { get; private set; }
    public bool Active { get; private set; }
    public bool Complete => Completed==Modes.Length;
    public bool Passed => Complete && rateMatches && !failed;
    public CaptureMode Next => Modes[Completed];
    bool failed;

    public void Begin(int generation)
    {
        if(Active || Complete || generation<=Generation)throw new InvalidOperationException();
        Generation=generation;
        Active=true;
    }

    public string Record(int id,int generation,CaptureMode effective,int presents,int? attempts,string error)
    {
        if(!Active)throw new InvalidOperationException();
        bool ok=id==session && generation==Generation && presents>0 && attempts==0 &&
            effective is CaptureMode.DXGI or CaptureMode.WGC &&
            (Next==CaptureMode.Auto || effective==Next) && error.Length==0;
        string result=$"session={id} generation={generation} requested={Next} effective={effective} "+
            $"presents={presents} inputAttempts={attempts?.ToString()??"no-ack"} modePass={ok} {error}";
        failed|=!ok;
        Active=false;
        Completed++;
        return result;
    }
}
