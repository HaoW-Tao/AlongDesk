using System.Runtime.InteropServices;
namespace AlongDesk;

sealed class SessionInput(Func<SessionInput.Native,bool> inject, int width, int height) {
    [StructLayout(LayoutKind.Explicit,Size=40)]
    internal struct Native {
        [FieldOffset(0)]public int type;
        [FieldOffset(8)]public int x;
        [FieldOffset(12)]public int y;
        [FieldOffset(16)]public int data;
        [FieldOffset(20)]public int flags;
        [FieldOffset(8)]public ushort vk;
        [FieldOffset(10)]public ushort scan;
        [FieldOffset(12)]public int keyFlags;
    }
    readonly HashSet<(int scan,int ext,int vk)> down=new();
    readonly HashSet<int> buttons=new();
    internal SessionInput? Other { get; set; }
    internal int[] HeldKeys => down.Select(k => k.scan | (k.ext << 8)).ToArray();
    internal int[] HeldButtons => buttons.ToArray();
    public int Events,Failed;
    bool Input(Native e){
        if(!inject(e)){Failed++;return false;}
        Events++;return true;
    }
    public void Key(int scan,int f,int vk){
        var token=(scan,f&1,scan==0?vk:0);
        if((f&2)!=0&&!down.Contains(token))return;
        if(((f&2)!=0 && Other?.down.Contains(token)==true) || Input(new Native{type=1,keyFlags=(scan==0?0:8)|(f&3),scan=(ushort)scan,vk=(ushort)(scan==0?vk:0)})){
            if((f&2)!=0)down.Remove(token);else down.Add(token);
        }
    }
    public void Button(int f){
        int code=f&65535,extra=(int)((uint)f>>16);
        if(code is not (2 or 4 or 8 or 16 or 32 or 64 or 128 or 256))return;
        bool up=code is 4 or 16 or 64 or 256;
        int pair=(up?code/2:code)|(extra<<16);
        if(up&&!buttons.Contains(pair))return;
        if((up && Other?.buttons.Contains(pair)==true) || Input(new Native{flags=code,data=extra})){if(up)buttons.Remove(pair);else buttons.Add(pair);}
    }
    public void Release(){
        foreach(var k in down.ToArray())Key(k.scan,k.ext|2,k.vk);
        foreach(var m in buttons.ToArray())Button((m&65535)*2|(m&~65535));
    }

    public void Resize(int w,int h) { width=w; height=h; }
    public void Relative(int dx,int dy) => Input(new Native {flags=1,x=dx,y=dy});
    public void Move(int x,int y) => Input(new Native {flags=0x8001,
        x=(int)((Math.Clamp(x,0,width-1)+.5)*65536/width),y=(int)((Math.Clamp(y,0,height-1)+.5)*65536/height)});
    public void Wheel(int delta,bool horizontal) => Input(new Native {flags=horizontal?4096:2048,data=delta});
    public string Summary => $"injected={Events} failed={Failed} heldKeys={down.Count} heldButtons={buttons.Count}";
}
