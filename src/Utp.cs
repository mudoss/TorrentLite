using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Threading;

namespace TorrentLite
{
    /// <summary>What PeerConnection needs from a transport: a TCP socket or a uTP connection.</summary>
    public interface IPeerStream
    {
        bool IsUtp { get; }
        bool Poll(int microSeconds);
        int Receive(byte[] buf, int off, int count);
        int Send(byte[] buf, int off, int count);
        void Close();
    }

    public class TcpStream : IPeerStream
    {
        readonly Socket s;

        public TcpStream(Socket sock)
        {
            s = sock;
            try { s.NoDelay = true; } catch (Exception) { }
            try { s.SendTimeout = 30000; } catch (Exception) { }
        }

        public bool IsUtp { get { return false; } }
        public bool Poll(int microSeconds) { return s.Poll(microSeconds, SelectMode.SelectRead); }
        public int Receive(byte[] buf, int off, int count) { return s.Receive(buf, off, count, SocketFlags.None); }
        public int Send(byte[] buf, int off, int count) { return s.Send(buf, off, count, SocketFlags.None); }
        public void Close() { try { s.Close(); } catch (Exception) { } }
    }

    /// <summary>
    /// uTP (BEP 29) multiplexer. It shares the UDP socket with the DHT: Engine reads every datagram and hands
    /// the ones that are not bencoded DHT messages (first byte 'd') to OnPacket.
    /// </summary>
    public class Utp
    {
        readonly Socket sock;
        readonly Engine eng;
        readonly Dictionary<long, UtpSocket> conns = new Dictionary<long, UtpSocket>();
        readonly object lk = new object();
        readonly Random rnd = new Random();
        volatile bool stop;
        Thread timer;

        /// <summary>Raised for every incoming connection (after the SYN was answered).</summary>
        public Action<UtpSocket> Accepted;

        public Utp(Socket s, Engine e)
        {
            sock = s;
            eng = e;
        }

        public void Start()
        {
            timer = new Thread(TimerLoop, 256 * 1024);
            timer.IsBackground = true;
            timer.Name = "utp-timer";
            timer.Start();
        }

        public void Stop()
        {
            stop = true;
        }

        internal static long Key(IPEndPoint ep, ushort id)
        {
            byte[] a = ep.Address.GetAddressBytes();
            long ip;
            if (a.Length == 4)
            {
                ip = ((long)a[0] << 24) | ((long)a[1] << 16) | ((long)a[2] << 8) | (long)a[3];
            }
            else if (a.Length == 16)
            {
                // IPv6: 32-bit FNV-1a hash of the address (every Utp manager only holds one address family)
                uint h = 2166136261;
                for (int i = 0; i < a.Length; i++) h = unchecked((h ^ a[i]) * 16777619);
                ip = (long)h;
            }
            else return -1;
            return unchecked((ip << 32) | ((long)ep.Port << 16) | (long)id);
        }

        internal int RandomSeq()
        {
            lock (rnd) { return rnd.Next(1, 65535); }
        }

        internal void Transmit(IPEndPoint ep, byte[] data, int n)
        {
            try { sock.SendTo(data, 0, n, SocketFlags.None, ep); }
            catch (Exception) { }
        }

        internal void Remove(UtpSocket c)
        {
            lock (lk)
            {
                UtpSocket x;
                if (conns.TryGetValue(c.MapKey, out x) && x == c) conns.Remove(c.MapKey);
            }
        }

        /// <summary>Starts an outgoing connection. Returns null when the endpoint is of another address family than this manager's socket.</summary>
        public UtpSocket Connect(IPEndPoint ep)
        {
            if (stop || ep == null || ep.AddressFamily != sock.AddressFamily) return null;
            UtpSocket c = null;
            lock (lk)
            {
                if (conns.Count > 3000) return null;
                for (int tries = 0; tries < 10; tries++)
                {
                    ushort id = (ushort)RandomSeq();
                    long k = Key(ep, id);
                    if (conns.ContainsKey(k)) continue;
                    c = new UtpSocket(this, ep, id, (ushort)(id + 1), true);
                    conns[k] = c;
                    break;
                }
            }
            if (c == null) return null;
            c.StartConnect();
            return c;
        }

        public void OnPacket(byte[] buf, int n, IPEndPoint ep)
        {
            if (n < 20 || stop) return;
            int type = buf[0] >> 4;
            int ver = buf[0] & 15;
            if (ver != 1 || type > 4) return;
            ushort id = (ushort)((buf[2] << 8) | buf[3]);

            if (type == 4)
            {
                // SYN: the connection id in the packet is the id the initiator will receive on;
                // we receive on id + 1 and send with id.
                ushort rid = (ushort)(id + 1);
                long k = Key(ep, rid);
                if (k == -1) return;
                UtpSocket ex = null;
                lock (lk) { conns.TryGetValue(k, out ex); }
                if (ex != null) { ex.OnPacket(buf, n); return; }
                if (eng.ShuttingDown || eng.PeerCount >= Settings.MaxPeersGlobal + 20) return;
                UtpSocket c = new UtpSocket(this, ep, rid, id, false);
                lock (lk)
                {
                    if (conns.Count > 3000 || conns.ContainsKey(k)) return;
                    conns[k] = c;
                }
                c.AcceptSyn(buf, n);
                Action<UtpSocket> a = Accepted;
                if (a != null)
                {
                    try { a(c); } catch (Exception) { c.Close(); }
                }
                return;
            }

            long key = Key(ep, id);
            if (key == -1) return;
            UtpSocket conn = null;
            lock (lk) { conns.TryGetValue(key, out conn); }
            if (conn != null) conn.OnPacket(buf, n);
        }

        void TimerLoop()
        {
            List<UtpSocket> list = new List<UtpSocket>();
            while (!stop && !eng.ShuttingDown)
            {
                Thread.Sleep(10);
                list.Clear();
                lock (lk) { list.AddRange(conns.Values); }
                long now = Clock.Us;
                for (int i = 0; i < list.Count; i++)
                {
                    try { list[i].Tick(now); }
                    catch (Exception) { }
                }
            }
        }
    }

    /// <summary>One uTP connection. Reliable, ordered byte stream over UDP with LEDBAT congestion control.</summary>
    public class UtpSocket : IPeerStream
    {
        const int ST_DATA = 0, ST_FIN = 1, ST_STATE = 2, ST_RESET = 3, ST_SYN = 4;
        const int Mss = 1350;                 // payload bytes per packet
        const int Hdr = 20;
        const int RecvCap = 1024 * 1024;
        const int MaxSendQueue = 256 * 1024;
        const double TargetUs = 100000.0;     // LEDBAT target queuing delay: 100 ms
        const int ReorderWin = 1024;

        class OutPkt
        {
            public ushort Seq;
            public int Type;
            public byte[] Data;
            public int Len;
            public long SentUs;
            public int Xmit;
            public bool Acked;
            public bool InFlight;
            public bool NeedResend;
        }

        class RxPkt
        {
            public int Type;
            public byte[] Data;
        }

        readonly Utp mgr;
        public readonly IPEndPoint Remote;
        readonly ushort recvId;
        readonly ushort sendId;
        readonly bool initiator;
        internal long MapKey;
        readonly object lk = new object();

        volatile int state;                   // 0 connecting, 1 connected, 2 closed
        bool remoteFin;

        ushort seqNr;                         // next sequence number to use
        ushort ackNr;                         // last in-order packet received
        ushort lastAck;
        int dupAcks;
        uint replyMicro;
        uint peerWnd = 65536;
        long lastRecvUs;

        readonly List<OutPkt> outbuf = new List<OutPkt>();
        int curWindow;
        double maxWindow = 3 * Mss;
        double ssthresh = 2 * 1024 * 1024;
        bool slowStart = true;
        long lastLossUs;
        double rtt = -1;
        double rttVar;
        long rto = 1000000;

        readonly Queue<byte[]> sq = new Queue<byte[]>();
        int sqOff;
        int sendQueued;

        readonly Queue<byte[]> rq = new Queue<byte[]>();
        int rqOff;
        int recvBytes;
        readonly Dictionary<ushort, RxPkt> reorder = new Dictionary<ushort, RxPkt>();
        int reorderBytes;
        int unacked;
        bool ackPending;
        long ackDue;

        bool haveBase;
        uint baseCur;
        uint baseOld;
        long baseT;
        readonly uint[] delays = new uint[4];
        int delayIdx;
        int delayCount;
        double curDelay;

        readonly byte[] sbuf = new byte[Hdr + 2 + 64 + Mss + 16];

        internal UtpSocket(Utp m, IPEndPoint ep, ushort recv, ushort send, bool init)
        {
            mgr = m;
            Remote = ep;
            recvId = recv;
            sendId = send;
            initiator = init;
            MapKey = Utp.Key(ep, recv);
            lastRecvUs = Clock.Us;
        }

        public bool IsUtp { get { return true; } }
        public bool Connected { get { return state == 1; } }
        public bool Failed { get { return state == 2; } }

        // ------------------------------------------------------------ helpers

        static bool SeqLess(ushort a, ushort b)
        {
            return (short)(a - b) < 0;
        }

        static ushort U16(byte[] b, int o)
        {
            return (ushort)((b[o] << 8) | b[o + 1]);
        }

        static uint U32(byte[] b, int o)
        {
            return ((uint)b[o] << 24) | ((uint)b[o + 1] << 16) | ((uint)b[o + 2] << 8) | (uint)b[o + 3];
        }

        static void PutU32(byte[] b, int o, uint v)
        {
            b[o] = (byte)(v >> 24);
            b[o + 1] = (byte)(v >> 16);
            b[o + 2] = (byte)(v >> 8);
            b[o + 3] = (byte)v;
        }

        uint AdvWindow()
        {
            int free = RecvCap - recvBytes - reorderBytes;
            return free > 0 ? (uint)free : 0u;
        }

        int Build(byte[] b, int type, ushort seq, byte[] payload, int plen, bool sack)
        {
            long now = Clock.Us;
            b[0] = (byte)((type << 4) | 1);
            b[1] = 0;
            ushort cid = type == ST_SYN ? recvId : sendId;
            b[2] = (byte)(cid >> 8);
            b[3] = (byte)cid;
            PutU32(b, 4, (uint)now);
            PutU32(b, 8, replyMicro);
            PutU32(b, 12, AdvWindow());
            b[16] = (byte)(seq >> 8);
            b[17] = (byte)seq;
            b[18] = (byte)(ackNr >> 8);
            b[19] = (byte)ackNr;
            int pos = Hdr;
            if (sack && reorder.Count > 0)
            {
                int maxIdx = 0;
                foreach (ushort k in reorder.Keys)
                {
                    int idx0 = (ushort)(k - ackNr) - 2;
                    if (idx0 > maxIdx) maxIdx = idx0;
                }
                int len = ((maxIdx >> 5) + 1) * 4;
                if (len > 32) len = 32;
                b[1] = 1;
                b[pos] = 0;
                b[pos + 1] = (byte)len;
                Array.Clear(b, pos + 2, len);
                foreach (ushort k in reorder.Keys)
                {
                    int idx = (ushort)(k - ackNr) - 2;
                    if (idx >= 0 && idx < len * 8) b[pos + 2 + (idx >> 3)] |= (byte)(1 << (idx & 7));
                }
                pos += 2 + len;
            }
            if (plen > 0) Buffer.BlockCopy(payload, 0, b, pos, plen);
            return pos + plen;
        }

        void SendState()
        {
            int n = Build(sbuf, ST_STATE, seqNr, null, 0, true);
            mgr.Transmit(Remote, sbuf, n);
            ackPending = false;
            unacked = 0;
        }

        void SendPkt(OutPkt p, long now)
        {
            int n = Build(sbuf, p.Type, p.Seq, p.Data, p.Len, false);
            mgr.Transmit(Remote, sbuf, n);
            p.SentUs = now;
            p.Xmit++;
            p.NeedResend = false;
            if (!p.InFlight)
            {
                p.InFlight = true;
                curWindow += p.Len + Hdr;
            }
        }

        // ------------------------------------------------------------ connection setup

        internal void StartConnect()
        {
            lock (lk)
            {
                OutPkt p = new OutPkt();
                p.Seq = 1;
                p.Type = ST_SYN;
                p.Data = new byte[0];
                p.Len = 0;
                seqNr = 2;
                outbuf.Add(p);
                SendPkt(p, Clock.Us);
            }
        }

        internal void AcceptSyn(byte[] b, int n)
        {
            lock (lk)
            {
                long now = Clock.Us;
                lastRecvUs = now;
                ackNr = U16(b, 16);
                seqNr = (ushort)mgr.RandomSeq();
                replyMicro = (uint)now - U32(b, 4);
                peerWnd = U32(b, 12);
                state = 1;
                SendState();
            }
        }

        // ------------------------------------------------------------ incoming packets

        internal void OnPacket(byte[] b, int n)
        {
            lock (lk)
            {
                if (state == 2) return;
                long now = Clock.Us;
                int type = b[0] >> 4;
                ushort seq = U16(b, 16);
                ushort ack = U16(b, 18);
                lastRecvUs = now;
                replyMicro = (uint)now - U32(b, 4);
                uint theirDelay = U32(b, 8);
                peerWnd = U32(b, 12);

                if (type == ST_RESET)
                {
                    FailLocked();
                    return;
                }
                if (type == ST_SYN)
                {
                    if (!initiator && state == 1) SendState();   // our answer was lost: repeat it
                    return;
                }
                if (state == 0)
                {
                    if (type != ST_STATE) return;
                    ackNr = (ushort)(seq - 1);
                    lastAck = ack;
                    state = 1;
                }

                int pos = Hdr;
                int ext = b[1];
                int sackOff = -1;
                int sackLen = 0;
                while (ext != 0 && pos + 2 <= n)
                {
                    int next = b[pos];
                    int len = b[pos + 1];
                    if (pos + 2 + len > n) return;
                    if (ext == 1) { sackOff = pos + 2; sackLen = len; }
                    ext = next;
                    pos += 2 + len;
                }
                if (pos > n) return;

                if (theirDelay != 0 && type != ST_SYN) UpdateDelay(theirDelay, now);
                ProcessAck(ack, b, sackOff, sackLen, type == ST_STATE, now);
                if (type == ST_DATA || type == ST_FIN) OnData(seq, type, b, pos, n - pos, now);
                TrySend(now);
                Monitor.PulseAll(lk);
            }
        }

        void OnData(ushort seq, int type, byte[] b, int off, int len, long now)
        {
            ushort expect = (ushort)(ackNr + 1);
            int offs = (ushort)(seq - expect);
            if (offs == 0)
            {
                if (type == ST_FIN) remoteFin = true;
                else if (len > 0)
                {
                    byte[] c = new byte[len];
                    Buffer.BlockCopy(b, off, c, 0, len);
                    rq.Enqueue(c);
                    recvBytes += len;
                }
                ackNr = seq;
                RxPkt rp;
                while (reorder.TryGetValue((ushort)(ackNr + 1), out rp))
                {
                    reorder.Remove((ushort)(ackNr + 1));
                    reorderBytes -= rp.Data.Length;
                    if (rp.Type == ST_FIN) remoteFin = true;
                    else if (rp.Data.Length > 0)
                    {
                        rq.Enqueue(rp.Data);
                        recvBytes += rp.Data.Length;
                    }
                    ackNr = (ushort)(ackNr + 1);
                }
                unacked++;
                if (type == ST_FIN || reorder.Count > 0 || unacked >= 2) SendState();
                else if (!ackPending)
                {
                    ackPending = true;
                    ackDue = now + 20000;
                }
            }
            else if (offs < ReorderWin)
            {
                if (!reorder.ContainsKey(seq) && recvBytes + reorderBytes < RecvCap)
                {
                    RxPkt r = new RxPkt();
                    r.Type = type;
                    r.Data = new byte[len > 0 ? len : 0];
                    if (len > 0) Buffer.BlockCopy(b, off, r.Data, 0, len);
                    reorder[seq] = r;
                    reorderBytes += r.Data.Length;
                }
                SendState();      // tells the sender about the gap right away
            }
            else
            {
                SendState();      // an old duplicate: repeat our acknowledgement
            }
        }

        // ------------------------------------------------------------ acknowledgements and congestion control

        int AckPkt(OutPkt p, long now)
        {
            p.Acked = true;
            int sz = 0;
            if (p.InFlight)
            {
                p.InFlight = false;
                sz = p.Len + Hdr;
                curWindow -= sz;
                if (p.Xmit == 1) UpdateRtt(now - p.SentUs);
            }
            p.NeedResend = false;
            return sz;
        }

        void MarkLost(OutPkt p)
        {
            if (p.InFlight)
            {
                p.InFlight = false;
                curWindow -= p.Len + Hdr;
            }
            p.NeedResend = true;
        }

        bool LossEligible(OutPkt p, long now)
        {
            return p.Xmit == 1 || now - p.SentUs > 2 * (rtt > 0 ? (long)rtt : 250000L);
        }

        void ProcessAck(ushort ack, byte[] b, int sackOff, int sackLen, bool pureState, long now)
        {
            if (SeqLess((ushort)(seqNr - 1), ack)) return;     // acknowledges something we never sent
            int ackedBytes = 0;
            bool loss = false;

            int rm = 0;
            while (rm < outbuf.Count && !SeqLess(ack, outbuf[rm].Seq))
            {
                OutPkt p = outbuf[rm];
                if (!p.Acked) ackedBytes += AckPkt(p, now);
                rm++;
            }
            if (rm > 0) outbuf.RemoveRange(0, rm);

            if (sackOff >= 0 && outbuf.Count > 0)
            {
                for (int i = 0; i < outbuf.Count; i++)
                {
                    OutPkt p = outbuf[i];
                    if (p.Acked) continue;
                    int d = (ushort)(p.Seq - ack);
                    if (d < 2) continue;
                    int idx = d - 2;
                    if (idx >= sackLen * 8) break;
                    if ((b[sackOff + (idx >> 3)] & (1 << (idx & 7))) != 0) ackedBytes += AckPkt(p, now);
                }
                int later = 0;
                for (int i = outbuf.Count - 1; i >= 0; i--)
                {
                    OutPkt p = outbuf[i];
                    if (p.Acked) { later++; continue; }
                    if (later >= 3 && p.InFlight && LossEligible(p, now))
                    {
                        MarkLost(p);
                        loss = true;
                    }
                }
            }
            else if (outbuf.Count > 0 && ack == lastAck && pureState)
            {
                dupAcks++;
                if (dupAcks == 3)
                {
                    OutPkt p = null;
                    for (int i = 0; i < outbuf.Count; i++)
                        if (!outbuf[i].Acked) { p = outbuf[i]; break; }
                    if (p != null && p.InFlight && LossEligible(p, now) && now - p.SentUs > (rtt > 0 ? (long)rtt : 250000L))
                    {
                        MarkLost(p);
                        loss = true;
                    }
                }
            }
            if (ack != lastAck) dupAcks = 0;
            lastAck = ack;

            if (loss) OnLoss(now);
            if (ackedBytes > 0) Grow(ackedBytes);
        }

        void OnLoss(long now)
        {
            if (now - lastLossUs < (rtt > 0 ? (long)rtt : 250000L)) return;
            lastLossUs = now;
            maxWindow = Math.Max(maxWindow * 0.5, 2.0 * Mss);
            ssthresh = maxWindow;
            slowStart = false;
        }

        void Grow(int ackedBytes)
        {
            if (curWindow + ackedBytes < maxWindow * 0.5) return;    // sender is not using the window: do not inflate it
            if (slowStart)
            {
                if (curDelay > TargetUs * 0.9 || maxWindow >= ssthresh) slowStart = false;
                else maxWindow += ackedBytes;
            }
            if (!slowStart)
            {
                double offTarget = TargetUs - curDelay;
                double delayFactor = offTarget / TargetUs;
                double windowFactor = (double)ackedBytes / maxWindow;
                if (windowFactor > 1.0) windowFactor = 1.0;
                maxWindow += 3000.0 * delayFactor * windowFactor;
            }
            if (maxWindow < Mss) maxWindow = Mss;
            if (maxWindow > 4.0 * 1024 * 1024) maxWindow = 4.0 * 1024 * 1024;
        }

        void UpdateRtt(long sampleUs)
        {
            if (sampleUs < 0) return;
            double s = sampleUs;
            if (rtt < 0)
            {
                rtt = s;
                rttVar = s / 2;
            }
            else
            {
                double delta = rtt - s;
                rttVar += (Math.Abs(delta) - rttVar) / 4.0;
                rtt += (s - rtt) / 8.0;
            }
            rto = (long)Math.Max(500000.0, rtt + rttVar * 4.0);
            if (rto > 60000000L) rto = 60000000L;
        }

        /// <summary>The peer tells us how long our packets took to reach it. The lowest value seen is the "empty queue" baseline.</summary>
        void UpdateDelay(uint sample, long now)
        {
            if (!haveBase)
            {
                haveBase = true;
                baseCur = sample;
                baseOld = sample;
                baseT = now;
            }
            else
            {
                if ((int)(sample - baseCur) < 0) baseCur = sample;
                if (now - baseT > 60000000L)
                {
                    baseOld = baseCur;
                    baseCur = sample;
                    baseT = now;
                }
            }
            uint bs = ((int)(baseOld - baseCur) < 0) ? baseOld : baseCur;
            uint d = sample - bs;
            if ((int)d < 0) d = 0;
            if (d > 10000000u) d = 10000000u;
            delays[delayIdx] = d;
            delayIdx = (delayIdx + 1) & 3;
            if (delayCount < 4) delayCount++;
            uint m = uint.MaxValue;
            for (int i = 0; i < delayCount; i++)
                if (delays[i] < m) m = delays[i];
            curDelay = m;
        }

        // ------------------------------------------------------------ sending

        bool WindowAllows(int size)
        {
            if (curWindow <= 0) return true;
            double w = Math.Min(maxWindow, (double)peerWnd);
            return curWindow + size <= w;
        }

        void TrySend(long now)
        {
            if (state == 2) return;
            for (int i = 0; i < outbuf.Count; i++)
            {
                OutPkt p = outbuf[i];
                if (!p.NeedResend || p.Acked) continue;
                if (!WindowAllows(p.Len + Hdr)) return;
                SendPkt(p, now);
            }
            if (state != 1) return;
            while (sendQueued > 0)
            {
                int take = Math.Min(Mss, sendQueued);
                if (!WindowAllows(take + Hdr)) return;
                byte[] pl = new byte[take];
                int got = 0;
                while (got < take)
                {
                    byte[] h = sq.Peek();
                    int avail = h.Length - sqOff;
                    int c = Math.Min(avail, take - got);
                    Buffer.BlockCopy(h, sqOff, pl, got, c);
                    got += c;
                    sqOff += c;
                    if (sqOff >= h.Length)
                    {
                        sq.Dequeue();
                        sqOff = 0;
                    }
                }
                sendQueued -= take;
                OutPkt np = new OutPkt();
                np.Seq = seqNr;
                seqNr = (ushort)(seqNr + 1);
                np.Type = ST_DATA;
                np.Data = pl;
                np.Len = take;
                outbuf.Add(np);
                SendPkt(np, now);
            }
        }

        void OnTimeout(OutPkt first, long now)
        {
            if (first.Xmit >= (first.Type == ST_SYN ? 4 : 7))
            {
                FailLocked();
                return;
            }
            rto = Math.Min(rto * 2, 60000000L);
            ssthresh = Math.Max(maxWindow / 2, 2.0 * Mss);
            maxWindow = Mss;
            slowStart = true;
            lastLossUs = now;
            for (int i = 0; i < outbuf.Count; i++)
                if (!outbuf[i].Acked) MarkLost(outbuf[i]);
        }

        internal void Tick(long now)
        {
            lock (lk)
            {
                if (state == 2) return;
                if (ackPending && now >= ackDue) SendState();
                if (curWindow > 0)
                {
                    OutPkt first = null;
                    for (int i = 0; i < outbuf.Count; i++)
                        if (!outbuf[i].Acked && outbuf[i].InFlight) { first = outbuf[i]; break; }
                    if (first != null && now - first.SentUs > rto) OnTimeout(first, now);
                }
                if (state == 2) return;
                TrySend(now);
                if (now - lastRecvUs > 90000000L && (outbuf.Count > 0 || state == 0))
                {
                    FailLocked();
                    return;
                }
                if (sendQueued < MaxSendQueue) Monitor.PulseAll(lk);
            }
        }

        void FailLocked()
        {
            state = 2;
            Monitor.PulseAll(lk);
            mgr.Remove(this);
        }

        // ------------------------------------------------------------ IPeerStream

        public bool Poll(int microSeconds)
        {
            lock (lk)
            {
                if (recvBytes > 0 || remoteFin || state == 2) return true;
                long deadline = Clock.Ms + microSeconds / 1000;
                while (!(recvBytes > 0 || remoteFin || state == 2))
                {
                    long left = deadline - Clock.Ms;
                    if (left <= 0) return false;
                    Monitor.Wait(lk, (int)left);
                }
                return true;
            }
        }

        public int Receive(byte[] buf, int off, int count)
        {
            lock (lk)
            {
                while (recvBytes == 0 && !remoteFin && state != 2) Monitor.Wait(lk, 500);
                if (recvBytes == 0) return 0;
                int freeBefore = RecvCap - recvBytes - reorderBytes;
                int got = 0;
                while (got < count && rq.Count > 0)
                {
                    byte[] h = rq.Peek();
                    int avail = h.Length - rqOff;
                    int c = Math.Min(avail, count - got);
                    Buffer.BlockCopy(h, rqOff, buf, off + got, c);
                    got += c;
                    rqOff += c;
                    if (rqOff >= h.Length)
                    {
                        rq.Dequeue();
                        rqOff = 0;
                    }
                }
                recvBytes -= got;
                if (state == 1 && freeBefore < 4 * Mss) SendState();   // the receive window was nearly closed: reopen it
                return got;
            }
        }

        public int Send(byte[] buf, int off, int count)
        {
            long start = Clock.Ms;
            int sent = 0;
            lock (lk)
            {
                while (sent < count)
                {
                    if (state != 1) throw new IOException("utp closed");
                    if (sendQueued >= MaxSendQueue)
                    {
                        if (Clock.Ms - start > 30000) throw new IOException("utp send timeout");
                        Monitor.Wait(lk, 200);
                        continue;
                    }
                    int c = Math.Min(count - sent, 32 * 1024);
                    byte[] ch = new byte[c];
                    Buffer.BlockCopy(buf, off + sent, ch, 0, c);
                    sq.Enqueue(ch);
                    sendQueued += c;
                    sent += c;
                    TrySend(Clock.Us);
                }
            }
            return count;
        }

        public void Close()
        {
            lock (lk)
            {
                if (state == 2) return;
                if (state == 1)
                {
                    int n = Build(sbuf, ST_FIN, seqNr, null, 0, false);
                    mgr.Transmit(Remote, sbuf, n);
                }
                state = 2;
                Monitor.PulseAll(lk);
            }
            mgr.Remove(this);
        }
    }
}
