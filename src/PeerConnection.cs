using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;

namespace TorrentLite
{
    /// <summary>One BitTorrent peer. A dedicated thread owns the socket: all sends and receives happen on it.</summary>
    public class PeerConnection
    {
        int depth = 32;
        int remoteReqq = 250;
        volatile bool hasPending;
        readonly byte[] ibuf = new byte[65536];
        int ipos;
        int ilen;
        byte[] pb;              // bytes handed back to ReadFully (the first bytes of a plain incoming handshake)
        int pbPos;
        bool noMse;             // outgoing: this peer did not understand the encrypted handshake, use plain

        readonly Engine eng;
        public Torrent T;
        public IPEndPoint Remote;
        IPeerStream sock;
        Thread th;
        public readonly bool Incoming;
        volatile bool dead;
        volatile bool established;

        public byte[] PeerId;
        public string Client = "";
        public bool PeerChoking = true;
        public bool PeerInterested;
        public bool AmChoking = true;
        public bool AmInterested;
        public bool[] PeerHave;
        public int PeerHaveCount;
        byte[] rawBits;
        readonly List<int> earlyHave = new List<int>();
        readonly HashSet<long> outstanding = new HashSet<long>();

        public long Downloaded;
        public long Uploaded;
        long lastDl;
        long lastUl;
        public double DownRate;
        public double UpRate;

        long lastRecv, lastSend, lastBlock, lastTick, lastInterest;
        long lastPex;
        bool bitfieldSent;      // the bitfield goes out once the torrent is ready, even when it was not at the handshake
        long lastServed;        // last time we uploaded to this peer (or unchoked it)
        long chokedUntil;       // after a rotation the peer has to wait a bit before it is unchoked again
        int remotePexId;
        readonly Dictionary<string, IPEndPoint> pexSent = new Dictionary<string, IPEndPoint>();
        bool remoteExt;
        int remoteMetaId;
        int remoteMetaSize;
        readonly List<int> pendingHave = new List<int>();
        readonly object phl = new object();
        readonly byte[] rbuf = new byte[16384 + 64];

        public PeerConnection(Torrent t, IPEndPoint ep)
        {
            T = t;
            eng = t.Eng;
            Remote = ep;
            Incoming = false;
        }

        public PeerConnection(Engine e, Socket s)
        {
            eng = e;
            sock = new TcpStream(s);
            Incoming = true;
            try { Remote = (IPEndPoint)s.RemoteEndPoint; } catch (Exception) { }
        }

        public PeerConnection(Engine e, UtpSocket u)
        {
            eng = e;
            sock = u;
            Incoming = true;
            Remote = u.Remote;
        }

        public void Start()
        {
            th = new Thread(Run, 256 * 1024);
            th.IsBackground = true;
            th.Name = "peer";
            th.Start();
        }

        public void Disconnect()
        {
            dead = true;
            IPeerStream s = sock;
            if (s != null)
            {
                try { s.Close(); } catch (Exception) { }
            }
        }

        // ------------------------------------------------------------ UI helpers

        public double Progress
        {
            get
            {
                Torrent t = T;
                bool[] h = PeerHave;
                if (t == null || t.Meta == null || h == null) return 0;
                return Math.Min(1.0, (double)PeerHaveCount / t.Meta.PieceCount);
            }
        }

        /// <summary>True once a TCP or uTP connection exists (outgoing peers are listed while they are still connecting).</summary>
        public bool Connected
        {
            get { return sock != null; }
        }

        /// <summary>True for a uTP (UDP) connection, false for plain TCP.</summary>
        public bool IsUtp
        {
            get
            {
                IPeerStream st = sock;
                return st != null && st.IsUtp;
            }
        }

        public string Flags
        {
            get
            {
                StringBuilder sb = new StringBuilder();
                if (AmInterested) sb.Append(PeerChoking ? "d" : "D");
                if (PeerInterested) sb.Append(AmChoking ? "u" : "U");
                sb.Append(Incoming ? "I" : "O");
                IPeerStream st = sock;
                if (st != null && st.IsUtp) sb.Append("P");
                if (st is MseStream) sb.Append("E");
                return sb.ToString();
            }
        }

        public void UpdateRates(double dt)
        {
            if (dt <= 0) return;
            long d = Downloaded;
            long u = Uploaded;
            DownRate = (d - lastDl) / dt;
            UpRate = (u - lastUl) / dt;
            lastDl = d;
            lastUl = u;
        }

        // ------------------------------------------------------------ bookkeeping used by Torrent

        static long Key(int piece, int block)
        {
            return (long)piece * 4096 + block;
        }

        public bool HasOutstanding(int piece, int block)
        {
            return outstanding.Contains(Key(piece, block));
        }

        public void AddOutstanding(int piece, int block)
        {
            outstanding.Add(Key(piece, block));
        }

        public void QueueHave(int idx)
        {
            lock (phl)
            {
                if (pendingHave.Count < 4096) pendingHave.Add(idx);
            }
            hasPending = true;
        }

        // ------------------------------------------------------------ thread

        void Run()
        {
            try
            {
                if (!Incoming)
                {
                    Connect();
                    if (Settings.Encryption != 0) TryEncrypt();
                }
                lastRecv = lastSend = lastBlock = Clock.Ms;
                if (Incoming) SniffIncoming();
                Handshake();
                MainLoop();
            }
            catch (Exception)
            {
            }
            finally
            {
                Cleanup();
            }
        }

        /// <summary>
        /// Tries TCP first. When it does not connect quickly (peers behind NAT usually only accept uTP) uTP is
        /// started in parallel and whichever connects first is used.
        /// </summary>
        void Connect()
        {
            Socket s = new Socket(Remote.AddressFamily, SocketType.Stream, ProtocolType.Tcp);
            IAsyncResult ar = s.BeginConnect(Remote, null, null);
            bool tcpDone = false;
            bool tcpOk = false;
            if (ar.AsyncWaitHandle.WaitOne(1500, false))
            {
                tcpDone = true;
                try { s.EndConnect(ar); tcpOk = true; } catch (Exception) { }
            }
            if (!tcpOk)
            {
                Utp utpMgr = eng.UtpFor(Remote);
                UtpSocket u = utpMgr != null ? utpMgr.Connect(Remote) : null;
                long t0 = Clock.Ms;
                while (!tcpOk && Clock.Ms - t0 < 7000 && !dead && !T.StopRequested)
                {
                    if (!tcpDone && ar.IsCompleted)
                    {
                        tcpDone = true;
                        try { s.EndConnect(ar); tcpOk = true; } catch (Exception) { }
                        if (tcpOk) break;
                    }
                    if (u != null)
                    {
                        if (u.Connected)
                        {
                            try { s.Close(); } catch (Exception) { }
                            sock = u;
                            return;
                        }
                        if (u.Failed) u = null;
                    }
                    if (tcpDone && u == null) break;
                    Thread.Sleep(20);
                }
                if (u != null) u.Close();
            }
            if (!tcpOk)
            {
                try { s.Close(); } catch (Exception) { }
                throw new IOException("connect failed");
            }
            sock = new TcpStream(s);
            if (dead || T.StopRequested) throw new IOException("stopped");
        }

        /// <summary>Outgoing: wraps the new connection in protocol encryption; falls back to plain when allowed.</summary>
        void TryEncrypt()
        {
            if (noMse) return;
            IPeerStream plain = sock;
            try
            {
                sock = MseStream.Initiate(plain, T.InfoHash, 5000);
                return;
            }
            catch (Exception)
            {
                try { plain.Close(); } catch (Exception) { }
            }
            if (Settings.Encryption >= 2 || dead || T.StopRequested) throw new IOException("encryption failed");
            noMse = true;           // the peer does not speak it: connect again without encryption
            Connect();
        }

        /// <summary>Incoming: tells a plain BitTorrent handshake from an encrypted one and answers the latter.</summary>
        void SniffIncoming()
        {
            byte[] first = new byte[20];
            ReadFully(first, 20, 15000);
            bool plain = first[0] == 19;
            if (plain)
            {
                byte[] proto = Encoding.ASCII.GetBytes("BitTorrent protocol");
                for (int i = 0; i < 19; i++)
                    if (first[1 + i] != proto[i]) { plain = false; break; }
            }
            if (plain)
            {
                if (Settings.Encryption >= 2) throw new IOException("plain connection refused");
                pb = first;
                pbPos = 0;
                return;
            }
            if (Settings.Encryption == 0) throw new IOException("encryption disabled");
            byte[] left = new byte[ilen - ipos];
            Buffer.BlockCopy(ibuf, ipos, left, 0, left.Length);
            ipos = 0;
            ilen = 0;
            Torrent[] ts = eng.Snapshot();
            byte[][] keys = new byte[ts.Length][];
            for (int i = 0; i < ts.Length; i++) keys[i] = ts[i].InfoHash;
            byte[] found;
            sock = MseStream.Accept(sock, first, left, keys, Settings.Encryption < 2, 10000, out found);
        }

        void Cleanup()
        {
            dead = true;
            established = false;
            try { if (sock != null) sock.Close(); } catch (Exception) { }
            Torrent t = T;
            if (t == null) return;
            try
            {
                if (outstanding.Count > 0)
                {
                    t.Release(new List<long>(outstanding));
                    outstanding.Clear();
                }
                if (PeerHave != null) t.RemoveAvail(PeerHave);
                if (!AmChoking)
                {
                    AmChoking = true;
                    t.ReleaseUnchoke();
                }
            }
            catch (Exception) { }
            t.RemovePeer(this);
        }

        bool ShouldStop()
        {
            if (dead || eng.ShuttingDown) return true;
            Torrent t = T;
            return t != null && t.StopRequested;
        }

        void ReadFully(byte[] b, int n, int idleLimitMs)
        {
            int got = 0;
            while (got < n)
            {
                if (pb != null && pbPos < pb.Length)
                {
                    int pc = Math.Min(n - got, pb.Length - pbPos);
                    Buffer.BlockCopy(pb, pbPos, b, got, pc);
                    pbPos += pc;
                    got += pc;
                    continue;
                }
                if (ipos < ilen)
                {
                    int c = Math.Min(n - got, ilen - ipos);
                    Buffer.BlockCopy(ibuf, ipos, b, got, c);
                    ipos += c;
                    got += c;
                    continue;
                }
                if (ShouldStop()) throw new IOException("stopped");
                if (!sock.Poll(500000))
                {
                    if (Clock.Ms - lastRecv > idleLimitMs) throw new IOException("timeout");
                    if (established) MaybeTick();
                    continue;
                }
                int r;
                if (n - got >= ibuf.Length)
                {
                    r = sock.Receive(b, got, n - got);
                    if (r <= 0) throw new IOException("closed");
                    got += r;
                }
                else
                {
                    r = sock.Receive(ibuf, 0, ibuf.Length);
                    if (r <= 0) throw new IOException("closed");
                    ipos = 0;
                    ilen = r;
                }
                lastRecv = Clock.Ms;
                eng.DownLimit.Take(r);
            }
        }

        void SendRaw(byte[] data, int n)
        {
            int sent = 0;
            while (sent < n)
            {
                int r = sock.Send(data, sent, n - sent);
                if (r <= 0) throw new IOException("send failed");
                sent += r;
            }
            lastSend = Clock.Ms;
        }

        void SendSimple(byte id)
        {
            byte[] b = new byte[5];
            Util.PutBE32(b, 0, 1);
            b[4] = id;
            SendRaw(b, 5);
        }

        void SendExt(int extId, byte[] payload)
        {
            byte[] buf = new byte[6 + payload.Length];
            Util.PutBE32(buf, 0, 2 + payload.Length);
            buf[4] = 20;
            buf[5] = (byte)extId;
            Buffer.BlockCopy(payload, 0, buf, 6, payload.Length);
            SendRaw(buf, buf.Length);
        }

        // ------------------------------------------------------------ handshake

        void SendHandshake()
        {
            byte[] h = new byte[68];
            h[0] = 19;
            byte[] proto = Encoding.ASCII.GetBytes("BitTorrent protocol");
            Buffer.BlockCopy(proto, 0, h, 1, 19);
            h[25] = 0x10;
            Buffer.BlockCopy(T.InfoHash, 0, h, 28, 20);
            Buffer.BlockCopy(eng.PeerId, 0, h, 48, 20);
            SendRaw(h, 68);
        }

        static bool ProtoOk(byte[] hs)
        {
            if (hs[0] != 19) return false;
            byte[] proto = Encoding.ASCII.GetBytes("BitTorrent protocol");
            for (int i = 0; i < 19; i++)
                if (hs[1 + i] != proto[i]) return false;
            return true;
        }

        void Handshake()
        {
            byte[] hs = new byte[68];
            if (!Incoming)
            {
                SendHandshake();
                ReadFully(hs, 68, 15000);
                if (!ProtoOk(hs)) throw new IOException("bad handshake");
                for (int i = 0; i < 20; i++)
                    if (hs[28 + i] != T.InfoHash[i]) throw new IOException("info hash mismatch");
            }
            else
            {
                ReadFully(hs, 68, 15000);
                if (!ProtoOk(hs)) throw new IOException("bad handshake");
                byte[] hash = new byte[20];
                Buffer.BlockCopy(hs, 28, hash, 0, 20);
                Torrent found = eng.Find(hash);
                if (found == null || !found.Running) throw new IOException("unknown torrent");
                T = found;
                if (!T.AddPeer(this)) throw new IOException("no slot");
                SendHandshake();
            }
            byte[] pid = new byte[20];
            Buffer.BlockCopy(hs, 48, pid, 0, 20);
            bool self = true;
            for (int i = 0; i < 20; i++)
                if (pid[i] != eng.PeerId[i]) { self = false; break; }
            if (self) throw new IOException("connected to self");
            if (!T.ClaimPeerId(this, pid)) throw new IOException("duplicate peer");
            Client = Util.ClientName(PeerId);
            remoteExt = (hs[25] & 0x10) != 0;
            lastPex = Clock.Ms - 45000;      // first peer-exchange message about 15 seconds after connecting

            if (remoteExt) SendExtHandshake();
            SendBitfield();
            established = true;
            lastTick = Clock.Ms;
        }

        void SendExtHandshake()
        {
            Dictionary<string, object> d = new Dictionary<string, object>();
            Dictionary<string, object> m = new Dictionary<string, object>();
            m["ut_metadata"] = 1L;
            TorrentMeta pm = T.Meta;
            if (Settings.PexEnabled && (pm == null || !pm.Private)) m["ut_pex"] = 2L;
            d["m"] = m;
            d["v"] = "TorrentLite 1.0";
            d["reqq"] = 250L;
            TorrentMeta tm = T.Meta;
            if (tm != null) d["metadata_size"] = (long)tm.InfoRaw.Length;
            SendExt(0, B.Encode(d));
        }

        void SendBitfield()
        {
            if (!T.Ready) return;
            byte[] bits = T.GetBitfield();
            if (bits == null) return;
            byte[] buf = new byte[5 + bits.Length];
            Util.PutBE32(buf, 0, 1 + bits.Length);
            buf[4] = 5;
            Buffer.BlockCopy(bits, 0, buf, 5, bits.Length);
            SendRaw(buf, buf.Length);
            bitfieldSent = true;
        }

        // ------------------------------------------------------------ message loop

        void MainLoop()
        {
            byte[] hdr = new byte[4];
            while (!ShouldStop())
            {
                int idle = (Settings.ConstantSeed && T.Complete) ? 900000 : 300000;   // peers send keep-alives about every 2 minutes
                ReadFully(hdr, 4, idle);
                int len = Util.BE32(hdr, 0);
                if (len == 0) { MaybeTick(); continue; }
                if (len < 0 || len > (1 << 20)) throw new IOException("bad message length");
                byte[] msg = len <= rbuf.Length ? rbuf : new byte[len];
                ReadFully(msg, len, idle);
                Handle(msg, len);
                if (hasPending && T.Ready) FlushHaves();
                MaybeTick();
            }
        }

        void Handle(byte[] m, int len)
        {
            switch (m[0])
            {
                case 0:
                    PeerChoking = true;
                    ReleaseOutstanding();
                    break;
                case 1:
                    PeerChoking = false;
                    if (T.Ready && AmInterested) FillRequests();
                    break;
                case 2:
                    PeerInterested = true;
                    if (AmChoking && T.Ready && Clock.Ms >= chokedUntil && T.TryUnchoke())
                    {
                        AmChoking = false;
                        lastServed = Clock.Ms;
                        SendSimple(1);
                    }
                    break;
                case 3:
                    PeerInterested = false;
                    if (!AmChoking)
                    {
                        AmChoking = true;
                        T.ReleaseUnchoke();
                        SendSimple(0);
                    }
                    break;
                case 4:
                    if (len >= 5) OnHave(Util.BE32(m, 1));
                    break;
                case 5:
                    OnBitfield(m, len);
                    break;
                case 6:
                    if (len >= 13) OnRequest(Util.BE32(m, 1), Util.BE32(m, 5), Util.BE32(m, 9));
                    break;
                case 7:
                    if (len >= 9) OnPiece(m, len);
                    break;
                case 20:
                    if (len >= 2) OnExtended(m, len);
                    break;
            }
        }

        void ReleaseOutstanding()
        {
            if (outstanding.Count == 0) return;
            List<long> keys = new List<long>(outstanding);
            outstanding.Clear();
            T.Release(keys);
        }

        bool EnsureHave()
        {
            if (PeerHave != null) return true;
            if (!T.Ready || T.Have == null || T.Meta == null) return false;
            int n = T.Meta.PieceCount;
            bool[] h = new bool[n];
            int cnt = 0;
            if (rawBits != null)
            {
                for (int i = 0; i < n; i++)
                {
                    int bi = i >> 3;
                    if (bi < rawBits.Length && (rawBits[bi] & (0x80 >> (i & 7))) != 0)
                    {
                        h[i] = true;
                        cnt++;
                        T.AddAvail(i);
                    }
                }
            }
            for (int k = 0; k < earlyHave.Count; k++)
            {
                int e = earlyHave[k];
                if (e >= 0 && e < n && !h[e])
                {
                    h[e] = true;
                    cnt++;
                    T.AddAvail(e);
                }
            }
            earlyHave.Clear();
            rawBits = null;
            PeerHaveCount = cnt;
            PeerHave = h;
            return true;
        }

        bool PeerHasNeeded()
        {
            bool[] h = PeerHave;
            bool[] mine = T.Have;
            if (h == null || mine == null || h.Length != mine.Length) return false;
            for (int i = 0; i < h.Length; i++)
                if (h[i] && !mine[i] && T.WantsPiece(i)) return true;
            return false;
        }

        void SetInterested(bool v)
        {
            if (v == AmInterested) return;
            AmInterested = v;
            SendSimple((byte)(v ? 2 : 3));
        }

        void OnHave(int idx)
        {
            if (!EnsureHave())
            {
                if (earlyHave.Count < 100000) earlyHave.Add(idx);
                return;
            }
            if (idx < 0 || idx >= PeerHave.Length) return;
            if (!PeerHave[idx])
            {
                PeerHave[idx] = true;
                PeerHaveCount++;
                T.AddAvail(idx);
                if (!AmInterested && !T.Have[idx] && T.WantsPiece(idx)) SetInterested(true);
            }
        }

        void OnBitfield(byte[] m, int len)
        {
            int bl = len - 1;
            byte[] raw = new byte[bl];
            Buffer.BlockCopy(m, 1, raw, 0, bl);
            if (PeerHave != null)
            {
                T.RemoveAvail(PeerHave);
                PeerHave = null;
                PeerHaveCount = 0;
            }
            rawBits = raw;
            earlyHave.Clear();
            if (EnsureHave()) SetInterested(!T.Complete && PeerHasNeeded());
        }

        void OnRequest(int piece, int begin, int length)
        {
            if (AmChoking || !T.Ready || T.Meta == null || T.Have == null) return;
            if (piece < 0 || piece >= T.Meta.PieceCount || begin < 0 || length <= 0 || length > 131072) return;
            if (!T.Have[piece]) return;
            lastServed = Clock.Ms;
            if ((long)begin + length > T.Meta.PieceSize(piece)) return;
            byte[] buf = new byte[13 + length];
            Util.PutBE32(buf, 0, 9 + length);
            buf[4] = 7;
            Util.PutBE32(buf, 5, piece);
            Util.PutBE32(buf, 9, begin);
            if (!T.ReadBlock(piece, begin, buf, 13, length)) return;
            eng.UpLimit.Take(length);
            SendRaw(buf, buf.Length);
            Uploaded += length;
            T.AddUploaded(length);
        }

        void OnPiece(byte[] m, int len)
        {
            int piece = Util.BE32(m, 1);
            int begin = Util.BE32(m, 5);
            int dlen = len - 9;
            if (begin < 0 || begin % Torrent.BlockSize != 0 || piece < 0) return;
            if (!outstanding.Remove(Key(piece, begin / Torrent.BlockSize))) return;
            lastBlock = Clock.Ms;
            Downloaded += dlen;
            T.OnBlock(piece, begin, m, 9, dlen);
            if (!PeerChoking && AmInterested && !T.Complete && outstanding.Count <= depth * 2 / 3) FillRequests();
        }

        /// <summary>Keep roughly three seconds of data in flight, so fast peers are never starved.</summary>
        void UpdateDepth()
        {
            int d = 8 + (int)(DownRate * 3.0 / 16384.0);
            if (d < 32) d = 32;
            int cap = Math.Min(250, remoteReqq);
            if (cap < 16) cap = 16;
            if (d > cap) d = cap;
            if (T.Yielding) d = Math.Max(4, d / 4);   // a higher-priority torrent is downloading: give way
            depth = d;
        }

        void FillRequests()
        {
            int want = depth - outstanding.Count;
            if (want <= 0) return;
            if (outstanding.Count == 0) lastBlock = Clock.Ms;
            List<BlockReq> reqs = T.GetRequests(this, want);
            if (reqs.Count == 0) return;
            byte[] buf = new byte[17 * reqs.Count];
            for (int i = 0; i < reqs.Count; i++)
            {
                int o = i * 17;
                Util.PutBE32(buf, o, 13);
                buf[o + 4] = 6;
                Util.PutBE32(buf, o + 5, reqs[i].Piece);
                Util.PutBE32(buf, o + 9, reqs[i].Begin);
                Util.PutBE32(buf, o + 13, reqs[i].Length);
            }
            SendRaw(buf, buf.Length);
        }

        // ------------------------------------------------------------ extension protocol

        void OnExtended(byte[] m, int len)
        {
            int eid = m[1];
            if (eid == 0)
            {
                Dictionary<string, object> d = B.Dict(new BDecoder(m, 2, len).Read());
                if (d == null) return;
                Dictionary<string, object> mm = B.Dict(B.Get(d, "m"));
                long id = B.Int(B.Get(mm, "ut_metadata"), 0);
                remoteMetaId = (id > 0 && id < 256) ? (int)id : 0;
                long pxId = B.Int(B.Get(mm, "ut_pex"), 0);
                remotePexId = (pxId > 0 && pxId < 256) ? (int)pxId : 0;
                long rq = B.Int(B.Get(d, "reqq"), 250);
                remoteReqq = (int)Math.Max(16, Math.Min(2000, rq));
                long ms = B.Int(B.Get(d, "metadata_size"), 0);
                remoteMetaSize = (ms > 0 && ms < int.MaxValue) ? (int)ms : 0;
                if (T.Meta == null && remoteMetaId > 0 && remoteMetaSize > 0) T.SetMetaSize(remoteMetaSize);
                return;
            }
            if (eid == 2)
            {
                // ut_pex: peers the remote side knows about
                TorrentMeta tm0 = T.Meta;
                if (tm0 != null && tm0.Private) return;
                if (!Settings.PexEnabled) return;
                Dictionary<string, object> d3 = B.Dict(new BDecoder(m, 2, len).Read());
                if (d3 == null) return;
                List<IPEndPoint> found = new List<IPEndPoint>();
                byte[] a4 = B.Bytes(B.Get(d3, "added"));
                if (a4 != null)
                {
                    for (int i = 0; i + 6 <= a4.Length; i += 6)
                    {
                        int pt = Util.BE16(a4, i + 4);
                        if (pt > 0) found.Add(new IPEndPoint(new IPAddress(new byte[] { a4[i], a4[i + 1], a4[i + 2], a4[i + 3] }), pt));
                    }
                }
                byte[] a6 = B.Bytes(B.Get(d3, "added6"));
                if (a6 != null)
                {
                    for (int i = 0; i + 18 <= a6.Length; i += 18)
                    {
                        byte[] ab = new byte[16];
                        Buffer.BlockCopy(a6, i, ab, 0, 16);
                        int pt = Util.BE16(a6, i + 16);
                        if (pt > 0) found.Add(new IPEndPoint(new IPAddress(ab), pt));
                    }
                }
                if (found.Count > 0) T.AddPeers(found);
                return;
            }
            if (eid == 1)
            {
                BDecoder dec = new BDecoder(m, 2, len);
                Dictionary<string, object> d2 = B.Dict(dec.Read());
                if (d2 == null) return;
                long type = B.Int(B.Get(d2, "msg_type"), -1);
                long piece = B.Int(B.Get(d2, "piece"), -1);
                int dataOff = dec.Pos;
                if (type == 1)
                {
                    if (piece >= 0 && piece < 100000) T.OnMetaPiece((int)piece, m, dataOff, len - dataOff);
                }
                else if (type == 0)
                {
                    ServeMetaPiece(piece);
                }
            }
        }

        void ServeMetaPiece(long piece)
        {
            TorrentMeta tm = T.Meta;
            if (tm == null || remoteMetaId <= 0 || tm.InfoRaw == null) return;
            int size = tm.InfoRaw.Length;
            int pcount = (size + 16383) / 16384;
            if (piece < 0 || piece >= pcount) return;
            int off = (int)piece * 16384;
            int plen = Math.Min(16384, size - off);
            Dictionary<string, object> rd = new Dictionary<string, object>();
            rd["msg_type"] = 1L;
            rd["piece"] = piece;
            rd["total_size"] = (long)size;
            byte[] head = B.Encode(rd);
            byte[] payload = new byte[head.Length + plen];
            Buffer.BlockCopy(head, 0, payload, 0, head.Length);
            Buffer.BlockCopy(tm.InfoRaw, off, payload, head.Length, plen);
            SendExt(remoteMetaId, payload);
        }

        void RequestMeta()
        {
            if (remoteMetaId <= 0 || T.Meta != null) return;
            for (int k = 0; k < 3; k++)
            {
                int pi = T.NextMetaPiece();
                if (pi < 0) break;
                Dictionary<string, object> d = new Dictionary<string, object>();
                d["msg_type"] = 0L;
                d["piece"] = (long)pi;
                SendExt(remoteMetaId, B.Encode(d));
            }
        }

        // ------------------------------------------------------------ periodic work

        void MaybeTick()
        {
            long now = Clock.Ms;
            if (now - lastTick < 500) return;
            lastTick = now;
            Tick(now);
        }

        void FlushHaves()
        {
            hasPending = false;
            if (!bitfieldSent)
            {
                // the torrent was still checking at the handshake: without a bitfield the peer thinks we have nothing
                SendBitfield();
                if (!bitfieldSent)
                {
                    hasPending = true;
                    return;
                }
            }
            int[] arr = null;
            lock (phl)
            {
                if (pendingHave.Count > 0)
                {
                    arr = pendingHave.ToArray();
                    pendingHave.Clear();
                }
            }
            if (arr == null) return;
            byte[] buf = new byte[9 * arr.Length];
            for (int i = 0; i < arr.Length; i++)
            {
                int o = i * 9;
                Util.PutBE32(buf, o, 5);
                buf[o + 4] = 4;
                Util.PutBE32(buf, o + 5, arr[i]);
            }
            SendRaw(buf, buf.Length);
        }

        static void AppendCompact(IPEndPoint ep, List<byte> v4, List<byte> v6)
        {
            byte[] a = ep.Address.GetAddressBytes();
            List<byte> dst = a.Length == 4 ? v4 : v6;
            dst.AddRange(a);
            dst.Add((byte)(ep.Port >> 8));
            dst.Add((byte)ep.Port);
        }

        /// <summary>Peer exchange (BEP 11): tells the remote side about the peers we reached ourselves (added / dropped since last time).</summary>
        void SendPex()
        {
            TorrentMeta tm = T.Meta;
            if (tm != null && tm.Private) return;
            Dictionary<string, IPEndPoint> cur = new Dictionary<string, IPEndPoint>();
            foreach (PeerConnection p in T.PeersSnapshot())
            {
                if (p == this || p.Incoming || !p.Connected || p.dead) continue;
                IPEndPoint ep = p.Remote;
                if (ep == null || ep.Port <= 0 || Util.IsLanAddress(ep.Address)) continue;
                cur[ep.ToString()] = ep;
            }
            List<byte> a4 = new List<byte>(), a6 = new List<byte>(), d4 = new List<byte>(), d6 = new List<byte>();
            int added = 0;
            foreach (KeyValuePair<string, IPEndPoint> kv in cur)
            {
                if (added >= 50) break;
                if (pexSent.ContainsKey(kv.Key)) continue;
                AppendCompact(kv.Value, a4, a6);
                pexSent[kv.Key] = kv.Value;
                added++;
            }
            List<string> gone = new List<string>();
            foreach (KeyValuePair<string, IPEndPoint> kv in pexSent)
                if (!cur.ContainsKey(kv.Key)) gone.Add(kv.Key);
            int dropped = 0;
            foreach (string k in gone)
            {
                if (dropped < 50) AppendCompact(pexSent[k], d4, d6);
                pexSent.Remove(k);
                dropped++;
            }
            if (a4.Count == 0 && a6.Count == 0 && d4.Count == 0 && d6.Count == 0) return;
            Dictionary<string, object> d = new Dictionary<string, object>();
            if (a4.Count > 0) { d["added"] = a4.ToArray(); d["added.f"] = new byte[a4.Count / 6]; }
            if (a6.Count > 0) { d["added6"] = a6.ToArray(); d["added6.f"] = new byte[a6.Count / 18]; }
            if (d4.Count > 0) d["dropped"] = d4.ToArray();
            if (d6.Count > 0) d["dropped6"] = d6.ToArray();
            SendExt(remotePexId, B.Encode(d));
        }

        void Tick(long now)
        {
            if (remotePexId > 0 && Settings.PexEnabled && now - lastPex > 60000)
            {
                lastPex = now;
                SendPex();
            }
            if (!T.Ready)
            {
                if (T.Meta == null) RequestMeta();
                if (now - lastSend > KeepAliveMs) SendRaw(new byte[4], 4);
                return;
            }
            if (!EnsureHave()) return;
            FlushHaves();      // sends the bitfield first when it has not gone out yet

            if (now - lastInterest > 3000)
            {
                lastInterest = now;
                SetInterested(!T.Complete && PeerHasNeeded());
            }
            // seeding: an unchoked peer that never asks for anything gives its upload slot to somebody else
            if (T.Complete && !AmChoking && now - lastServed > 120000)
            {
                AmChoking = true;
                T.ReleaseUnchoke();
                SendSimple(0);
                chokedUntil = now + 60000;
            }
            if (PeerInterested && AmChoking && now >= chokedUntil && T.TryUnchoke())
            {
                AmChoking = false;
                lastServed = now;
                SendSimple(1);
            }
            if (T.Complete && T.Meta != null && PeerHaveCount >= T.Meta.PieceCount)
                throw new IOException("both seeds");
            UpdateDepth();
            if (AmInterested && !PeerChoking && !T.Complete) FillRequests();
            if (outstanding.Count > 0 && now - lastBlock > 60000) throw new IOException("snubbed");
            if (now - lastSend > KeepAliveMs) SendRaw(new byte[4], 4);
        }

        static int KeepAliveMs { get { return Settings.ConstantSeed ? 30000 : 60000; } }
    }
}
