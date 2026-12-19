using System;
using System.IO;
using System.Security.Cryptography;

namespace PerfectSlotOnly
{
    // One instance, used on Unity's main thread. Matrices are stored input-major
    // so that sparse tile one-hots do not cost a full 2160 x 32 multiply.
    public sealed partial class V3Network
    {
        public readonly string Id;
        public readonly int Checks;
        public readonly float MaxError;
        private sealed class Linear
        {
            readonly int inputs, outputs;
            readonly float[] weights, bias;
            public Linear(BinaryReader reader, int n, int m, bool hasBias = true)
            {
                inputs = n;
                outputs = m;
                if (reader.ReadInt32() != m || reader.ReadInt32() != n ||
                    reader.ReadInt32() != (hasBias ? 1 : 0))
                    throw new InvalidDataException("V3 layer mismatch");
                weights = ReadValues(reader, n * m);
                bias = hasBias ? ReadValues(reader, m) : new float[m];
            }
            public void Run(float[] input, float[] result, float[] residual = null)
            {
                Array.Copy(bias, result, outputs);
                for (int j = 0; j < inputs; j++)
                {
                    float v = input[j];
                    if (v == 0) continue;
                    int offset = j * outputs;
                    for (int i = 0; i < outputs; i++)
                        result[i] += v * weights[offset + i];
                }
                if (residual != null)
                    for (int i = 0; i < outputs; i++) result[i] += residual[i];
            }
        }

        readonly Linear priorLocal, priorAction, priorHidden, priorHead, priorSkip;
        readonly Linear local, action, policy, direct, critic1, critic2, critic3, advantage1, advantage2;
        readonly float[] priorSlot = new float[32], slot = new float[32], latent = new float[32];
        readonly float[] hidden = new float[16], scalar = new float[1], context = new float[66];
        readonly float[] wide = new float[48], estimate = new float[2];

        static float[] ReadValues(BinaryReader reader, int n)
        {
            float[] values = new float[n];
            for (int i = 0; i < n; i++)
            {
                float v = reader.ReadSingle();
                if (float.IsNaN(v) || float.IsInfinity(v))
                    throw new InvalidDataException("V3 non-finite value");
                values[i] = v;
            }
            return values;
        }

        public V3Network(string path)
        {
            if (new FileInfo(path).Length > 10 * 1024 * 1024)
                throw new InvalidDataException("V3 file too large");
            byte[] data = File.ReadAllBytes(path);
            int length = data.Length - 32;
            Is41 = length >= 36 && BitConverter.ToInt32(data, 0) == 0x31345344;
            IsV4 = Is41 || (length >= 36 && BitConverter.ToInt32(data, 0) == 0x34565344);
            if (length < 36 || (!IsV4 && BitConverter.ToInt32(data, 0) != 0x33565344))
                throw new InvalidDataException("V3 file header");
            using (var sha = SHA256.Create())
            {
                var hash = sha.ComputeHash(data, 0, length);
                for (int i = 0; i < hash.Length; i++)
                    if (hash[i] != data[length + i])
                        throw new InvalidDataException("V3 checksum");
            }
            Id = BitConverter.ToString(data, 4, 5).Replace("-", "").ToLowerInvariant();
            using (var r = new BinaryReader(new MemoryStream(data, 0, length, false)))
            {
                r.BaseStream.Position = 36;
                priorLocal = new Linear(r, 2160, 32);
                priorAction = new Linear(r, 200, 32);
                priorHidden = new Linear(r, 32, 16);
                priorHead = new Linear(r, 16, 1);
                priorSkip = new Linear(r, 20, 1, false);
                local = new Linear(r, 2160, 32);
                action = new Linear(r, 200, 32);
                policy = new Linear(r, 32, 1);
                direct = new Linear(r, 20, 1, false);
                critic1 = new Linear(r, 12, 48);
                critic2 = new Linear(r, 48, 32);
                critic3 = new Linear(r, 32, 2);
                advantage1 = new Linear(r, 66, 48);
                advantage2 = new Linear(r, 48, 1);
                int extraWidth = 0;
                if(IsV4)
                {
                    r.BaseStream.Position += 4;
                    int width = r.ReadInt32();
                    r.BaseStream.Position -= 8;
                    if(Is41 ? width!=77 : (width!=62 && width!=68))
                        throw new InvalidDataException("V4 feature width");
                    extraWidth = width-44;
                    rankHidden = new Linear(r,width,48);
                    rankHead = new Linear(r,48,Is41 ? 1 : 3);
                    if(Is41)
                    {
                        tables = new float[4*531441];
                        var buf = r.ReadBytes(tables.Length*4);
                        if(buf.Length!=tables.Length*4) throw new InvalidDataException("V4.1 table");
                        Buffer.BlockCopy(buf,0,tables,0,buf.Length);
                        rates=ReadValues(r,64);
                    }
                    else ReadHistory(r);
                }
                Checks = r.ReadInt32();
                if (Checks < 2 || Checks > 16) throw new InvalidDataException("V3 reference count");
                for (int i = 0; i < Checks; i++)
                {
                    SetState(ReadValues(r, 12));
                    if(Is41)
                    {
                        int n = r.ReadInt32();
                        if(n<1 || n>10000) throw new InvalidDataException("V4.1 frontier");
                        for(int j=0;j<n;j++) AddHole(r.ReadInt32());
                    }
                    SetSlot(ReadValues(r, 2160));
                    float actual = Score(ReadValues(r, 200));
                    if(IsV4)
                    {
                        float[] reference = ReadValues(r,extraWidth);
                        for(int j=0;j<extraWidth;j++)
                            if(Math.Abs(reference[j]-changes[j])>1e-5f)
                                throw new InvalidDataException("V4 feature mismatch: "+j);
                    }
                    float expected = ReadValues(r, 1)[0];
                    MaxError = Math.Max(MaxError, Math.Abs(actual - expected));
                    if (MaxError > 0.001f) throw new InvalidDataException("V3 reference score mismatch");
                }
                if (r.BaseStream.Position != length) throw new InvalidDataException("V3 trailing data");
            }
        }

        static void Silu(float[] x)
        {
            for (int i = 0; i < x.Length; i++) x[i] = (float)(x[i] / (1 + Math.Exp(-x[i])));
        }
        static void Relu(float[] x)
        {
            for (int i = 0; i < x.Length; i++) if (x[i] < 0) x[i] = 0;
        }
        public void SetState(float[] state)
        {
            if(Is41)
            {
                early = Math.Max(0,2-(int)Math.Round(state[1]*200));
                stack = (int)Math.Round(state[0]*40);
                rate = rates[Math.Min(63,Math.Max(0,(int)Math.Round(state[7]*10)))];
                holes.Clear();
            }
            critic1.Run(state, wide);
            Silu(wide);
            critic2.Run(wide, latent);
            Silu(latent);
            critic3.Run(latent, estimate);
            Array.Copy(state, 0, context, 52, 12);
            for (int i = 0; i < 2; i++)
                context[64 + i] = estimate[i] > 20 ? estimate[i] : (float)Math.Log(1 + Math.Exp(estimate[i]));
        }

        public void SetSlot(float[] geometry)
        {
            if(IsV4) Geometry(geometry);
            priorLocal.Run(geometry, priorSlot);
            local.Run(geometry, slot);
        }

        public float Score(float[] move)
        {
            priorAction.Run(move, latent, priorSlot);
            Relu(latent);
            priorHidden.Run(latent, hidden);
            Relu(hidden);
            priorHead.Run(hidden, scalar);
            float prior = scalar[0];
            priorSkip.Run(move, scalar);
            prior += scalar[0];
            action.Run(move, latent, slot);
            Array.Copy(latent, context, 32);
            Array.Copy(move, 0, context, 32, 20);
            Silu(latent);
            policy.Run(latent, scalar);
            float imitation = scalar[0];
            direct.Run(move, scalar);
            imitation += scalar[0];
            advantage1.Run(context, wide);
            Silu(wide);
            advantage2.Run(wide, scalar);
            float total = prior + imitation + scalar[0];
            if(IsV4) total += Rank(move);
            if (float.IsNaN(total) || float.IsInfinity(total))
                throw new InvalidDataException("V3 invalid score");
            return total;
        }
    }
}
