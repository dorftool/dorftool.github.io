using System;
using System.IO;
using System.Security.Cryptography;

namespace PerfectSlotOnly
{
    // Independent of Unity. Codes are base 9 with the first world edge least significant.
    public sealed class Survival61Network
    {
        const int N = 531441;
        static readonly int[] Power = {1,9,81,729,6561,59049};
        readonly float[] rates = new float[9], table = new float[4*N], w = new float[289];
        public readonly string Id;
        public readonly int Checks;
        public Survival61Network(string path)
        {
            byte[] data = File.ReadAllBytes(path);
            int size = data.Length - 32;
            if(size < 4 || BitConverter.ToInt32(data,0)!=0x37565344)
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
                var row=new int[67];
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
        static bool Fits(int code,int[] row,int start)
        {
            for(int rot=0;rot<6;rot++)
            {
                int d=0;
                for(;d<6;d++)
                    if(!Match(code/Power[d]%9,row[start+(d+rot)%6])) break;
                if(d==6) return true;
            }
            return false;
        }

        double Risk(int index,float rate)
        {
            double q=1.0-((1-rate)*table[index]+rate*table[index+N]);
            return .45*Math.Pow(q,30)+.35*Math.Pow(q,100)+.20*Math.Pow(q,300);
        }

        static bool Empty(int[] r,int d) { return r[13+d]==0 && r[19+d]>=0; }

        static void Cover(double[] risk,int[] row,bool after)
        {
            for(int start=31;start<43;start+=6)
            {
                if(row[start]==0) continue;
                int best=-1;
                for(int d=0;d<6;d++)
                {
                    if(!Empty(row,d) || risk[d]<=0 || (best>=0 && risk[d]<=risk[best])) continue;
                    int code=row[19+d]+(after ? row[25+d]*Power[(d+3)%6] : 0);
                    if(Fits(code,row,start)) best=d;
                }
                if(best>=0) risk[best]=0;
            }
        }

        // V6 header + [43..48] intact neighbors and [49..66] their three far holes.
        public float Score(int[] r)
        {
            float rate=rates[Math.Min(8,r[2])];
            int block=r[0]<2 ? 2*N : 0;
            double[] pre=new double[6], post=new double[6];
            int center=0;
            double own=r[5]==0 && r[4]<6 ? 1 : 0;
            for(int d=0;d<6;d++)
            {
                center+=r[13+d]*Power[d];
                if(r[19+d]<0) own=0;
                if(!Empty(r,d)) continue;
                int code=r[19+d];
                pre[d]=Risk(block+code,rate);
                post[d]=Risk(block+code+r[25+d]*Power[(d+3)%6],rate);
            }
            Cover(pre,r,false);
            Cover(post,r,true);
            double used=Risk(block+center,rate);
            double loss=r[5]==0 ? -used : 0, worst=0, change=0;
            for(int d=0;d<6;d++)
            {
                loss+=post[d]-pre[d];
                worst=Math.Max(worst,post[d]);
                if(Empty(r,d)) own*=.91*(1-post[d]);
                if(r[43+d]==0) continue;
                double prior=.91*(1-used), future=1;
                int remaining=0;
                for(int k=0;k<3;k++)
                {
                    int code=r[49+3*d+k];
                    if(code<0) continue;
                    remaining++;
                    double p=.91*(1-Risk(block+code,rate));
                    prior*=p;
                    future*=p;
                }
                for(int j=1;j<=5;j+=4)
                {
                    int k=(d+j)%6;
                    if(!Empty(r,k)) continue;
                    remaining++;
                    prior*=.91*(1-pre[k]);
                    future*=.91*(1-post[k]);
                }
                if(remaining==0 || !Match(r[13+d],r[25+d])) future=0;
                change+=future-prior;
            }
            change+=own;
            int damage=r[11]+(r[5]>0?1:0);
            double progress=Math.Log(1.0+r[9]);
            double emergency=Math.Max(0,Math.Min(1,(10-r[1])/9.0));
            double basis=r[4]-3+.90*r[6]+.90*change+2.7*(r[7]+r[8])+.24*progress-1.125*r[10]
                         -2.35*loss-(1.4-.7*emergency)*r[5]-(.65-.3*emergency)*damage;
            double[] x={r[4]/6.0,r[5]/3.0,r[6]/3.0,r[7],r[8],progress/4,r[10],damage/2.0,
                        loss,change,own,worst,Math.Min(2,r[1]/80.0),Math.Min(2,r[0]/500.0),r[2]/8.0,r[3]};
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
