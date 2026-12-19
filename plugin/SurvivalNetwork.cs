using System;
using System.IO;
using System.Security.Cryptography;

namespace PerfectSlotOnly
{
    // Independent of Unity. Codes are base 9 with the first world edge least significant.
    public sealed class SurvivalNetwork
    {
        const int N = 531441;
        static readonly int[] Power = {1,9,81,729,6561,59049};
        readonly float[] rates = new float[9], table = new float[4*N], w = new float[289];
        public readonly string Id;
        public readonly int Checks;
        public SurvivalNetwork(string path)
        {
            byte[] data = File.ReadAllBytes(path);
            int size = data.Length - 32;
            if(size < 4 || BitConverter.ToInt32(data,0)!=0x36565344)
                throw new InvalidDataException("Invalid Survival header");
            using(var sha = SHA256.Create())
            {
                byte[] hash=sha.ComputeHash(data,0,size);
                for(int i=0;i<32;i++)
                    if(hash[i]!=data[size+i]) throw new InvalidDataException("V6 checksum mismatch");
                Id=BitConverter.ToString(hash,0,5).Replace("-","").ToLowerInvariant();
            }
            using(var r=new BinaryReader(new MemoryStream(data,4,size-4)))
            {
                foreach(var a in new[]{rates,table,w})
                    for(int i=0;i<a.Length;i++)
                    {
                        a[i]=r.ReadSingle();
                        if(float.IsNaN(a[i]) || float.IsInfinity(a[i])) throw new InvalidDataException("Invalid V6 parameter");
                    }
                Checks=r.ReadInt32();
                if(Checks<12 || Checks>64) throw new InvalidDataException("Missing V6 checks");
                var row=new int[43];
                for(int k=0;k<Checks;k++)
                {
                    for(int j=0;j<row.Length;j++) row[j]=r.ReadInt32();
                    float reference=r.ReadSingle();
                    if(!(Math.Abs(Score(row)-reference)<.00015f))
                        throw new InvalidDataException("V6 reference mismatch "+k);
                }
                if(r.BaseStream.Position!=r.BaseStream.Length) throw new InvalidDataException("Trailing data");
            }
        }

        // 0=vacant, 1=grass, 2..4=forest/village/field, 5=river, 6=lake, 7=rail, 8=station.
        static bool Match(int a,int b)
        {
            if(a==0 || a==b) return true;
            if(a==8 || b==8) { int other=a==8?b:a; return other==1 || other>=5; }
            if(a==6 || b==6) { int other=a==6?b:a; return other==1 || other==5; }
            return false;
        }
        static bool Covered(int code,int[] row)
        {
            for(int start=31;start<43;start+=6)
            {
                if(row[start]==0) continue;
                for(int rot=0;rot<6;rot++)
                {
                    int d=0;
                    for(;d<6;d++)
                        if(!Match(code/Power[d]%9,row[start+(d+rot)%6])) break;
                    if(d==6) return true;
                }
            }
            return false;
        }

        double Risk(int index,float rate)
        {
            double q=1.0-((1-rate)*table[index]+rate*table[index+N]);
            return .45*Math.Pow(q,14)+.55*Math.Pow(q,75);
        }

        // [0..12] observable counters, [13..18] slot requirements, [19..24] adjacent
        // slot codes, [25..30] oriented candidate, [31..42] up to two preview tiles.
        public float Score(int[] r)
        {
            float rate=rates[Math.Min(8,r[2])];
            int block=r[0]<2 ? 2*N : 0;
            double loss=0,worst=0;
            int center=0;
            for(int d=0;d<6;d++)
            {
                center+=r[13+d]*Power[d];
                if(r[13+d]!=0 || r[19+d]<0) continue;
                int before=r[19+d], after=before+r[25+d]*Power[(d+3)%6];
                double post=Covered(after,r)?0:Risk(block+after,rate);
                double pre=Covered(before,r)?0:Risk(block+before,rate);
                loss+=post-pre;
                worst=Math.Max(worst,post);
            }
            double used=Risk(block+center,rate);
            loss-=used;
            int damage=r[11]+(r[5]>0?1:0);
            double progress=Math.Log(1.0+r[9]);
            double basis=r[4]+r[5]-3+.4*r[6]+1.5*(1.8*(r[7]+r[8])+.16*progress-.75*r[10])-2*loss-2*damage;
            double[] x={r[4]/6.0,r[5]/3.0,r[6]/3.0,r[7],r[8],progress/4,r[10],damage/2.0,
                        loss,used,worst,r[12]/4.0,Math.Min(2,r[1]/80.0),Math.Min(2,r[0]/500.0),r[2]/8.0,r[3]};
            double value=w[288];
            for(int i=0;i<16;i++)
            {
                double h=w[256+i];
                for(int j=0;j<16;j++) h+=w[16*i+j]*x[j];
                value+=w[272+i]*Math.Tanh(h);
            }
            return (float)(basis+1.5*Math.Tanh(value));
        }
    }
}
