using System;
using System.IO;

namespace PerfectSlotOnly
{
    public sealed partial class V3Network
    {
        public readonly bool IsV4;
        readonly Linear rankHidden, rankHead;
        readonly float[] rankInput = new float[77], rankResult = new float[3];
        public readonly bool Is41;
        public string Generation { get { return Is41 ? "V4.1" : IsV4 ? "V4" : "V3"; } }
        readonly float[] tables, rates;
        float rate;
        int early, stack;
        readonly System.Collections.Generic.Dictionary<int,int> holes =
            new System.Collections.Generic.Dictionary<int,int>();
        static int Canonical(int code)
        {
            int best=code;
            for(int i=1;i<6;i++)
            {
                code=code/9+code%9*59049;
                best=Math.Min(best,code);
            }
            return best;
        }
        public void AddHole(int code)
        {
            int key=Canonical(code), n;
            holes.TryGetValue(key,out n);
            holes[key]=n+1;
        }
        float Mix(int code, bool opening)
        {
            int index=code+(opening ? 1062882 : 0);
            return (1-rate)*tables[index]+rate*tables[index+531441];
        }
        float Hit(int code,int n)
        {
            int k=Math.Min(n,early);
            return (float)(1-Math.Pow(1f-Mix(code,true),k)*Math.Pow(1f-Mix(code,false),n-k));
        }
        readonly int[] newCodes=new int[6], newKeys=new int[6];
        void Horizons(float[] a)
        {
            int used=Canonical(centerCode), draws=Math.Max(0,stack-3), size=0;
            changes[28]=1;
            for(int d=0;d<6;d++) if(center[d]==0)
            {
                newCodes[d]=codes[d]+Edge(a,20+8*d)*powers[(d+3)%6];
                newKeys[d]=Canonical(newCodes[d]);
            }
            for(int d=0;d<6;d++) if(center[d]==0)
            {
                size++;
                int key=newKeys[d], code=newCodes[d], rivals;
                holes.TryGetValue(key,out rivals);
                if(key==used) rivals--;
                for(int j=0;j<6;j++) if(center[j]==0)
                {
                    if(degrees[j]>0 && Canonical(codes[j])==key) rivals--;
                    if(j!=d && newKeys[j]==key) rivals++;
                }
                float hit=Hit(code,draws);
                changes[24]+=Hit(code,10);
                changes[25]+=Hit(code,30);
                changes[26]+=Hit(code,100);
                changes[27]+=hit;
                changes[28]=Math.Min(changes[28],hit);
                changes[29]+=Math.Max(0,rivals)*(1-hit);
                if(degrees[d]>0) changes[30]+=Hit(codes[d],draws)-hit;
                else changes[31]+=hit;
            }
            if(size>0)
            {
                for(int j=24;j<=27;j++) changes[j]/=size;
                changes[29]/=size;
            }
        }
        readonly int[,] requirements = new int[6,6];
        readonly int[] center = new int[6], degrees = new int[6], codes = new int[6];
        static readonly int[] powers = {1,9,81,729,6561,59049};
        static readonly int[] dq = {1,1,0,-1,-1,0}, dr = {0,-1,-1,0,1,1};
        static readonly int[,] offsets = BuildOffsets();
        static int[,] BuildOffsets()
        {
            var a = new int[7,7];
            int i = 0;
            for (int ring=1;ring<=3;ring++)
                for (int q=-ring;q<=ring;q++)
                    for (int r=-ring;r<=ring;r++)
                        if (Math.Max(Math.Abs(q+r),Math.Max(Math.Abs(q),Math.Abs(r)))==ring)
                            a[q+3,r+3]=i++;
            return a;
        }
        byte[,] masks;
        int[] counts;
        int totalCount;
        float[] probabilities;
        static bool Match(int t,int e)
        {
            if (t==0 || e==t) return true;
            if (t==8 || e==8) return t+e==9 || t+e==13 || t+e==14 || t+e==15;
            return (t==6 || e==6) && (t+e==7 || t+e==11);
        }

        void ReadHistory(BinaryReader reader)
        {
            int n=reader.ReadInt32();
            if(n<1 || n>50000) throw new InvalidDataException("V4 history size");
            counts=new int[n];
            masks=new byte[n,54];
            probabilities=new float[531441];
            for(int j=0;j<n;j++)
            {
                for(int d=0;d<6;d++)
                {
                    int edge=reader.ReadByte();
                    if(edge<1 || edge>8) throw new InvalidDataException("V4 edge");
                    for(int t=0;t<=8;t++) if(Match(t,edge))
                        for(int k=0;k<6;k++) masks[j,k*9+t] |= (byte)(1<<((d-k+6)%6));
                }
                counts[j]=reader.ReadInt32();
                if(counts[j]<=0) throw new InvalidDataException("V4 frequency");
                totalCount=checked(totalCount+counts[j]);
            }
        }

        float Probability(int code)
        {
            if(Is41) return Mix(code,early>0);
            if (code==0) return 1f;
            float stored=probabilities[code];
            if (stored!=0) return stored<0 ? 0 : stored;
            int n=0;
            for(int j=0;j<counts.Length;j++)
            {
                int bits=63;
                for(int k=0, c=code;c!=0 && bits!=0;k++, c/=9)
                    if(c%9!=0) bits &= masks[j,k*9+c%9];
                if(bits!=0) n+=counts[j];
            }
            float p=(float)((double)n/totalCount);
            probabilities[code]=n==0 ? -1 : p;
            return p;
        }

        static int Edge(float[] v,int pos)
        {
            for(int t=0;t<8;t++) if(v[pos+t]!=0) return t+1;
            return 0;
        }

        int centerCode;
        void Geometry(float[] v)
        {
            centerCode=0;
            for(int d=0;d<6;d++)
            {
                int q=dq[d], r=dr[d];
                center[d]=Edge(v,60*offsets[q+3,r+3]+8*((d+3)%6));
                centerCode+=center[d]*powers[d];
                degrees[d]=codes[d]=0;
                for(int k=0;k<6;k++)
                {
                    int u=q+dq[k], w=r+dr[k];
                    int t=u==0 && w==0 ? 0 : Edge(v,60*offsets[u+3,w+3]+8*((k+3)%6));
                    requirements[d,k]=t;
                    if(t!=0) degrees[d]++;
                    codes[d]+=t*powers[k];
                }
            }
        }

        readonly float[] changes=new float[33];
        void Changes(float[] a)
        {
            Array.Clear(changes,0,changes.Length);
            int created=0, existing=0;
            changes[0]=(10*a[0]+60*a[2]+100*a[3]+50*a[4])/100;
            changes[1]=a[2]+5*(a[3]+a[4])-1;
            changes[2]=Probability(centerCode);
            changes[5]=1;
            for(int d=0;d<6;d++)
            {
                if(center[d]!=0) continue;
                int edge=Edge(a,20+d*8), other=(d+3)%6;
                float before=Probability(codes[d]), after=Probability(codes[d]+edge*powers[other]);
                if(degrees[d]==0)
                {
                    changes[3]+=after;
                    changes[19]=created++==0 ? after : Math.Min(changes[19],after);
                }
                else
                {
                    changes[4]+=after-before;
                    changes[20]=existing++==0 ? after : Math.Min(changes[20],after);
                    changes[21]=Math.Max(changes[21],before-after);
                }
                changes[5]=Math.Min(changes[5],after);
                if(after==0 && before>0) changes[6]++;
                if(after<=.05f && before>.05f) changes[7]++;
                if(edge==5 || edge==7)
                {
                    int f=edge==5 ? 8 : 9;
                    changes[f]++;
                    changes[f+2]+=after;
                }
                bool covered=false;
                for(int i=0;i<2;i++)
                {
                    int start=80+60*i, f=12+i*3;
                    if(Edge(a,start)==0) continue;
                    bool could=false, can=false;
                    for(int turn=0;turn<6 && !can;turn++)
                    {
                        bool ok=true;
                        for(int k=0;k<6 && ok;k++)
                            ok=Match(requirements[d,k],Edge(a,start+8*((k+turn)%6)));
                        if(!ok) continue;
                        could=true;
                        can=Match(edge,Edge(a,start+8*((other+turn)%6)));
                    }
                    if(can)
                    {
                        if(Is41 && stack>i+1) covered=true;
                        changes[f]++;
                        if(degrees[d]==0) changes[22+i]++;
                        changes[f+2]=Math.Max(changes[f+2],degrees[d]+1);
                    }
                    else if(could && degrees[d]>0) changes[f+1]++;
                }
                if(covered) changes[32]++;
            }
            if(Is41) Horizons(a);
            if(created>0) changes[18]=changes[3]/created;
        }
        float Rank(float[] move)
        {
            Changes(move);
            Array.Copy(context,rankInput,32);
            Array.Copy(context,52,rankInput,32,12);
            Array.Copy(changes,0,rankInput,44,changes.Length);
            rankHidden.Run(rankInput,wide);
            Silu(wide);
            rankHead.Run(wide,rankResult);
            return Is41 ? (float)(.5*Math.Tanh(rankResult[0])) : rankResult[0];
        }
    }
}
