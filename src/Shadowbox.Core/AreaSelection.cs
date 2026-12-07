namespace Shadowbox.Core;

public sealed record HeightRange(int Min, int Max);
public sealed record Corner(int X, int Z);
public sealed record AreaSelection(string Dimension, Corner[] Corners, bool FullHeight, int MinY, int MaxY)
{
    public HeightRange Height => FullHeight ? Dimension == "overworld" ? new(-64, 319) : new(0, 255) : new(MinY, MaxY);
    public int MinX => Corners.Min(p => p.X);
    public int MaxX => Corners.Max(p => p.X);
    public int MinZ => Corners.Min(p => p.Z);
    public int MaxZ => Corners.Max(p => p.Z);
    public static int Chunk(int block) => (int)Math.Floor(block / 16d);
    private static long Cross(Corner a, Corner b, Corner c) => ((long)b.X-a.X)*(c.Z-a.Z)-((long)b.Z-a.Z)*(c.X-a.X);
    private static bool On(Corner a, Corner b, Corner p) => Cross(a,b,p)==0 && p.X>=Math.Min(a.X,b.X) && p.X<=Math.Max(a.X,b.X) && p.Z>=Math.Min(a.Z,b.Z) && p.Z<=Math.Max(a.Z,b.Z);
    private static bool Intersects(Corner a, Corner b, Corner c, Corner d) => On(a,b,c)||On(a,b,d)||On(c,d,a)||On(c,d,b)||(Math.Sign(Cross(a,b,c))!=Math.Sign(Cross(a,b,d)) && Math.Sign(Cross(c,d,a))!=Math.Sign(Cross(c,d,b)));
    public void Validate()
    {
        if (Dimension is not ("overworld" or "nether" or "end")) throw new ArgumentException("請選擇主世界、地獄或終界。");
        if (Corners.Length != 4 || Corners.Distinct().Count()!=4) throw new ArgumentException("需要四個不同的角點。");
        if (Corners.Any(p=>Math.Abs((long)p.X)>30000000 || Math.Abs((long)p.Z)>30000000)) throw new ArgumentException("X、Z 必須在 ±30,000,000 內。");
        if (Intersects(Corners[0],Corners[1],Corners[2],Corners[3]) || Intersects(Corners[1],Corners[2],Corners[3],Corners[0])) throw new ArgumentException("四角連線不可交叉，請依順時針或逆時針輸入。");
        long area=0;
        for(var i=0;i<4;i++) { var a=Corners[i]; var b=Corners[(i+1)%4]; area+=(long)a.X*b.Z-(long)b.X*a.Z; }
        if(area==0) throw new ArgumentException("四角不能形成零面積選區。");
        var (lo,hi)=Height;
        if(lo>hi || lo < -2048 || hi>2047) throw new ArgumentException("Y 下限必須不大於上限，且須在 -2048～2047 內。");
    }
    public bool Contains(int x,int z)
    {
        var p=new Corner(x,z); bool inside=false;
        for(int i=0,j=3;i<4;j=i++)
        {
            var a=Corners[j]; var b=Corners[i];
            if(On(a,b,p)) return true;
            if((a.Z>z)!=(b.Z>z) && x < (double)(b.X-a.X)*(z-a.Z)/(b.Z-a.Z)+a.X) inside=!inside;
        }
        return inside;
    }
}
