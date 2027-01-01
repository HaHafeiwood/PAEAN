namespace Paean;

// Work on the sound clip only, before sending it to the capture effect.
// 20 ms gain points, with a centred 400 ms RMS window and a smooth knee.
internal static class VoiceMix
{
    const int Step=960;
    static float Finite(float v)=>float.IsFinite(v)?Math.Clamp(v,-1f,1f):0;
    internal static float[] Prepare(float[] stereo)
    {
        int frames=stereo.Length/2, count=(frames+Step-1)/Step;
        var result=new float[stereo.Length];
        if(frames==0)return result;
        var power=new double[count+1];
        // Remove low-frequency rumble so it doesn't drive the compressor.
        float last=0,hp=0;
        for(int i=0;i<frames;i++){
            float sample=(Finite(stereo[i*2])+Finite(stereo[i*2+1]))*.5f;
            hp=.99088f*(hp+sample-last);
            last=sample;
            power[i/Step+1]+=hp*hp;
            result[i*2]=hp;
        }
        for(int i=1;i<=count;i++)power[i]+=power[i-1];
        // Keep the body of an already loud clip near its original level.
        // Quiet files get a bounded lift rather than peak normalization.
        var loudness=new double[count+1];
        for(int k=0;k<=count;k++){
            int a=Math.Max(0,k-10),b=Math.Min(count,k+10);
            double mean=(power[b]-power[a])/(Math.Min(frames,b*Step)-a*Step);
            loudness[k]=10*Math.Log10(Math.Max(1e-16,mean));
        }
        var active=loudness.Where(x=>x> -45).Order().ToArray();
        double target=active.Length==0?-18:Math.Clamp(active[(active.Length-1)*3/5],-16,-10);
        var gain=new double[count+1];
        for(int k=0;k<=count;k++){
            double db=loudness[k];
            gain[k]=Math.Clamp((target-db)*.78,-12,8)*Math.Clamp((db+55)/20,0,1);
        }
        // Look ahead for louder sections, recover gradually after them.
        for(int k=count-1;k>=0;k--)gain[k]=Math.Min(gain[k],gain[k+1]+.60);
        for(int k=1;k<=count;k++)gain[k]=Math.Min(gain[k],gain[k-1]+.14);
        for(int k=0;k<=count;k++)gain[k]=Math.Pow(10,gain[k]/20);
        for(int i=0;i<frames;i++){
            int k=i/Step;
            double g=gain[k]+(gain[k+1]-gain[k])*(i%Step)/Step;
            double y=result[i*2]*g;
            if(Math.Abs(y)>.64)y=Math.CopySign(.64+.26*Math.Tanh((Math.Abs(y)-.64)/.26),y);
            result[i*2]=result[i*2+1]=(float)y;
        }
        return result;
    }

    internal static double[] Levels(float[] stereo,int step=19200)
    {
        var levels=new List<double>();
        for(int i=0;i+2*step<=stereo.Length;i+=2*step){
            double sum=0;
            for(int j=i;j<i+2*step;j+=2){
                double s=(stereo[j]+stereo[j+1])*.5;
                sum+=s*s;
            }
            levels.Add(10*Math.Log10(Math.Max(1e-12,sum/step)));
        }
        return levels.ToArray();
    }
    internal static double Report(string name,float[] stereo)
    {
        var db=Levels(stereo);
        var active=db.Where(v=>v> -48).Order().ToArray();
        if(active.Length==0){Console.WriteLine($"{name}: silent");return double.PositiveInfinity;}
        double lo=active[(active.Length-1)/10],hi=active[(active.Length-1)*9/10];
        Console.WriteLine($"{name}: {stereo.Length/96000d:F1}s active={active.Length}/{db.Length} P10={lo:F2} P90={hi:F2} spread={hi-lo:F2} dB");
        return hi-lo;
    }
    internal static string Summary(float[] original,float[] processed)
    {
        static double Range(float[] clip){
            var v=Levels(clip).Where(x=>x> -48).Order().ToArray();
            return v.Length<8?double.NaN:v[(v.Length-1)*9/10]-v[(v.Length-1)/10];
        }
        double a=Range(original),b=Range(processed);
        return double.IsFinite(a+b)?$"音檔音量落差：原音 {a:F1} dB → 處理後 {b:F1} dB。":"";
    }
    internal static bool Compare(float[] clip,float[] captured,float gain)
    {
        // Align by 5 ms RMS envelopes. Ignore musical pauses in the
        // reference but count any unexpected gaps in the captured signal.
        var a=Levels(clip,240);
        var b=Levels(captured,240);
        if(a.Length<80||b.Length<a.Length)return false;
        var expected=20*Math.Log10(gain);
        var offsets=Enumerable.Range(0,Math.Min(401,b.Length-a.Length+1));
        int lag=offsets.MinBy(d=>{
            double score=0;
            for(int i=0;i<a.Length;i+=3)
                score+=Math.Min(15,Math.Abs(b[i+d]-a[i]-expected));
            return score;
        });
        var errors=new List<double>();
        for(int i=0;i+80<=a.Length;i+=80){
            double x=0,y=0;
            for(int j=i;j<i+80;j++){
                x+=Math.Pow(10,a[j]/10);
                y+=Math.Pow(10,b[j+lag]/10);
            }
            if(x/80>.0001)errors.Add(10*Math.Log10(y/x)-expected);
        }
        if(errors.Count==0)return false;
        var ordered=errors.Select(Math.Abs).Order().ToArray();
        double p95=ordered[(ordered.Length-1)*95/100];
        int drops=errors.Count(x=>x< -6);
        Console.WriteLine($"offset={5*lag}ms p95Error={p95:F2}dB drops={drops}/{errors.Count}");
        return drops==0 && p95<1;
    }
}
