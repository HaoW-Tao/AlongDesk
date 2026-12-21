using System.Diagnostics;
using System.Runtime.InteropServices;

namespace AlongDesk;
static class Clock {
    public static double Now => Stopwatch.GetTimestamp() * (1000.0 / Stopwatch.Frequency);
}

static class Timing{
 [StructLayout(LayoutKind.Sequential,Pack=1)]
 public struct T{
    public uint size,n,d;
    public ulong refreshPeriod;
    public uint cn,cd;
    public ulong vb,refresh;
    public uint dxrefresh;
    public ulong compose,frame;
    public uint present;
    public ulong rf,submitted;
    public uint dxsubmitted;
    public ulong confirmed;
    public uint dxconfirmed;
    public ulong rc;
    public uint dxrc;
    public ulong late;
    public uint outstanding;
    public ulong displayed,qdisplayed, rfd, complete, qcomp, pending, qpending,framesDisplay, framesComp,framesPending,framesAvail,dropped,missed,nextDisplay,nextPres,refDisp,refPres,started,received,drawn,empty;
 }
 [DllImport("dwmapi.dll")] static extern int DwmGetCompositionTimingInfo(IntPtr h,ref T timing);
 [DllImport("gdi32.dll")] static extern int GetDeviceCaps(IntPtr h,int cap);
 public static (T,int) Read(){T t=new(){size=(uint)Marshal.SizeOf<T>()}; int hr=DwmGetCompositionTimingInfo(0,ref t);return (t,hr);}
 public static void WriteInfo(string folder,string name){
    var (t,hr)=Read();using var g=Graphics.FromHwnd(IntPtr.Zero);var dc=g.GetHdc();int hz=GetDeviceCaps(dc,116);g.ReleaseHdc(dc);
    File.WriteAllText(Path.Combine(folder,name+"-timing.txt"),$"VREFRESH={hz} hr={hr:X8} size={t.size} DWMrefresh={t.n}/{t.d} compose={t.cn}/{t.cd} period={t.refreshPeriod} qpcFreq={Stopwatch.Frequency} bounds={Screen.PrimaryScreen!.Bounds} \n");
 }

}
