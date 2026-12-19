using System;
using System.IO;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using System.Threading;
using UnityEngine;
using Process = System.Diagnostics.Process;

namespace PerfectSlotOnly
{
    public partial class PerfectSlotOnlyBase
    {
        private static Process worker5;
        private static readonly AutoResetEvent reply5 = new AutoResetEvent(false);
        private static volatile string result5, id5;
        private static bool used5;
        private static bool using7,used7;
        private static readonly string[] Modes91={"baseline","expert","hybrid","balanced","segments"};
        private static readonly string[] Labels91={"原版 8.1","固定规则","混合策略","平衡实验","区域任务"};
        private static int Mode91;
        private static bool SegmentMode => using7 && Modes91[Mode91]=="segments";
        private static bool ModeHeld91;
        private static string ModelName => used7 ? (SegmentMode?"V9.3":Mode91==0?"V8.1":"V9.1 "+Modes91[Mode91]) : used6 ? (survival61!=null ? "V6.1 Refund" : "V6 Survival") : used5 ? "V5" : V3?.Generation ?? "legacy";
        private static string ModelId => used7 ? id5 : used6 ? (survival61?.Id ?? survival.Id) : used5 ? id5 : V3?.Id ?? "";
        private static void Stop5()
        {
            sent971.Clear();
            reserve971=null;
            var p = worker5;
            worker5 = null;
            using7=used7=false;
            id5=null;
            used5 = false;
            if (p == null) return;
            try { p.StandardInput.Close(); } catch {}
            try { if(!p.HasExited) p.Kill(); } catch {}
            p.Dispose();
        }

        private static void Start5(string directory,bool v8=false)
        {
            string root = Path.Combine(directory,v8?"v91":"v5");
            if(v8 && File.Exists(Path.Combine(directory,"panel971","selected.json")))
                root=Path.Combine(directory,"panel971");
            else if(v8 && File.Exists(Path.Combine(directory,"v94","selected.json")))
                root=Path.Combine(directory,"v94");
            string script = Path.Combine(root,v8?"worker91.py":"v5_worker.py");
            if(worker5 != null || !File.Exists(script)) return;
            Mode91=0;
            if(v8 && File.Exists(Path.Combine(root,"worker93.py")) && File.Exists(Path.Combine(root,"selected.json")))
            {
                script=Path.Combine(root,"worker93.py");
                Mode91=4;
            }
            try
            {
                string portable = Path.Combine(directory, "runtime", "python.exe");
                string python = File.Exists(portable) ? portable :
                    Path.Combine(directory,".venv","Scripts","python.exe");
                var info = new System.Diagnostics.ProcessStartInfo(
                    python,
                    "-I -B -u \"" + script + "\"");
                info.UseShellExecute = false;
                info.CreateNoWindow = true;
                info.RedirectStandardInput = info.RedirectStandardOutput = true;
                info.WorkingDirectory = root;
                info.EnvironmentVariables["OPENBLAS_NUM_THREADS"] = "1";
                var p = new Process { StartInfo = info };
                p.OutputDataReceived += (sender,e) => {
                    if (sender != worker5) return;
                    if (e.Data != null && e.Data.StartsWith("READY ")) id5 = e.Data.Substring(6);
                    else { result5 = e.Data; reply5.Set(); }
                };
                worker5 = p;
                using7=v8;
                p.Start();
                p.BeginOutputReadLine();
            }
            catch(Exception e)
            {
                Stop5();
                Instance?.Logger.LogWarning((v8?"V8.1":"V5")+" unavailable: "+e.Message);
            }
        }

        private static void Write5(StringBuilder sb,float[] v)
        {
            for(int d=0;d<6;d++)
                for(int j=0;j<8;j++)
                    if(v[d*8+j]>0) { sb.Append(j); break; }
            int terrain=0;
            for(int j=1;j<=6;j++) if(v[53+j]>0) terrain=j;
            sb.Append(',').Append(terrain).Append(',').Append((int)Math.Round(Math.Exp(v[51]*6)-1))
              .Append(',').Append((int)(v[49]+2*v[50]+4*v[52]+8*v[53]));
        }

        private static void Score5(List<RecommendationCandidate> candidates,
                Dictionary<Vector2Int,float[]> board, float[] state, float[] tile, float[] action, int depth,
                string observation=null)
        {
            used5 = false;
            if(worker5 == null) return;
            try
            {
                if(worker5.HasExited) throw new Exception("Worker exited");
                if(id5 == null || (!using7 && depth != 2)) return;
                int placed = SegmentMode ? GetCurrentPlacedTileCount() : (int)Math.Round(state[1]*200);
                var sb = new StringBuilder();
                if(!SegmentMode)
                {
                int[] scale = {40,200,10000,20,Math.Max(1,placed),5,10};
                for(int i=0;i<7;i++)
                {
                    if(i>0) sb.Append(',');
                    sb.Append((int)Math.Round(state[i]*scale[i]));
                }
                Write5(sb.Append(';'),tile);
                var v = new float[60];
                for(int i=0;i<2;i++)
                {
                    if(i>=depth) { sb.Append(";000000,0,0,0"); continue; }
                    Array.Copy(action,80+i*60,v,0,60);
                    Write5(sb.Append(';'),v);
                }
                foreach(var pair in board)
                {
                    var p = pair.Key;
                    sb.Append(';').Append(p.y+(p.x>>1)).Append(',').Append(-p.x).Append(',');
                    Write5(sb,pair.Value);
                }
                }
                if(using7)
                {
                    if(SegmentMode)
                    {
                        if(observation==null) return;
                        sb.Append(observation);
                    }
                    sb.Insert(0,Modes91[Mode91]+"|");
                    char separator='#';
                    foreach(var c in candidates)
                    {
                        var pos=c.Slot.GridPos;
                        sb.Append(separator).Append(pos.y+(pos.x>>1)).Append(',').Append(-pos.x)
                          .Append(',').Append((6+c.AdditionalRotation)%6).Append(',').Append(c.MismatchingEdges)
                          .Append(',').Append(c.NewlySpoiledNeighbors).Append(',').Append(c.ProjectedTileYield);
                        separator=';';
                    }
                }
                if(SegmentMode && placed<64)
                {
                    string request=sb.ToString();
                    WriteSessionEvent("v93_native","\"placed\":"+placed+
                        ",\"rows\":"+JsonString(request.Substring(request.IndexOf('#')+1)));
                }
                reply5.Reset();
                worker5.StandardInput.WriteLine(sb.ToString());
                worker5.StandardInput.Flush();
                if(!reply5.WaitOne(500)) throw new TimeoutException("Scoring timeout");
                if(result5==null || result5.StartsWith("ERROR")) throw new Exception(result5);
                if(using7)
                {
                    if(result5=="FALLBACK") return;
                    // A worker suggestion must match a legal in-game action.
                    var message=result5.Split('|');
                    reserve971=null;
                    if(SegmentMode && message.Length==2)
                    {
                        var bonus=message[1].Split(',');
                        reserve971=new float[]{float.Parse(bonus[0],CultureInfo.InvariantCulture),
                            float.Parse(bonus[1],CultureInfo.InvariantCulture)};
                    }
                    string[] parts=message[0].Split(',');
                    if(parts.Length!=3) throw new InvalidDataException("V8 response");
                    int q=int.Parse(parts[0]),r=int.Parse(parts[1]),turn=int.Parse(parts[2]);
                    if(turn<0 || turn>5) throw new InvalidDataException("V8 turn");
                    float peak=float.MinValue;
                    int cleanCount=0, cleanYield=-1;
                    RecommendationCandidate chosen=null;
                    foreach(var c in candidates)
                    {
                        if(c.MismatchingEdges==0)
                        {
                            cleanCount++;
                            cleanYield=Math.Max(cleanYield,c.ProjectedTileYield);
                        }
                        peak=Math.Max(peak,c.V3Score);
                        var pos=c.Slot.GridPos;
                        if(pos.y+(pos.x>>1)!=q || -pos.x!=r) continue;
                        int rot=(c.AdditionalRotation+6)%6;
                        if(rot==turn) chosen=c;
                    }
                    if(chosen==null) return;
                    chosen.CleanAlternatives=cleanCount;
                    chosen.BestCleanYield=cleanYield;
                    chosen.V3Score=peak+1;
                    chosen.Score=chosen.ImmediateScore=(int)Math.Round(chosen.V3Score*1000d);
                    used7=true;
                    return;
                }
                var map = new Dictionary<string,float>();
                foreach(string row in result5.Split(';'))
                {
                    int k=row.LastIndexOf(',');
                    float val=float.Parse(row.Substring(k+1),CultureInfo.InvariantCulture);
                    if(float.IsNaN(val)||float.IsInfinity(val)) throw new InvalidDataException();
                    map[row.Substring(0,k)]=val;
                }
                int[] rotations=new int[6];
                for(int r=0;r<6;r++)
                {
                    rotations[r]=r;
                    for(int j=0;j<r;j++)
                    {
                        bool same=true;
                        for(int k=0;k<48;k++)
                            if(tile[(k+48-r*8)%48]!=tile[(k+48-j*8)%48]) { same=false; break; }
                        if(same) { rotations[r]=j; break; }
                    }
                }
                var scores = new float[candidates.Count];
                for(int i=0;i<candidates.Count;i++)
                {
                    var c=candidates[i];
                    var p=c.Slot.GridPos;
                    string key=(p.y+(p.x>>1))+","+(-p.x)+","+rotations[(6+c.AdditionalRotation)%6];
                    if(!map.TryGetValue(key,out scores[i])) return;
                }
                for(int i=0;i<candidates.Count;i++) candidates[i].V3Score=scores[i];
                used5=true;
            }
            catch(Exception e)
            {
                Instance?.Logger.LogWarning((using7?"V8.1":"V5")+" fallback: "+e.Message);
                Stop5();
            }
        }
    }
}
