using System;
using System.Globalization;
using System.IO;
using System.Numerics;
using System.Security.Cryptography;
using System.Text;

namespace TorrentLite
{
    /// <summary>RC4 stream cipher (the first 1024 key stream bytes are discarded, as MSE requires).</summary>
    public class Rc4
    {
        readonly byte[] s = new byte[256];
        int i;
        int j;

        public Rc4(byte[] key)
        {
            for (int k = 0; k < 256; k++) s[k] = (byte)k;
            int jj = 0;
            for (int k = 0; k < 256; k++)
            {
                jj = (jj + s[k] + key[k % key.Length]) & 255;
                byte t = s[k];
                s[k] = s[jj];
                s[jj] = t;
            }
            byte[] junk = new byte[1024];
            Process(junk, 0, junk.Length);
        }

        /// <summary>XORs the key stream into b[off .. off+n) (encrypts and decrypts alike).</summary>
        public void Process(byte[] b, int off, int n)
        {
            for (int k = 0; k < n; k++)
            {
                i = (i + 1) & 255;
                j = (j + s[i]) & 255;
                byte t = s[i];
                s[i] = s[j];
                s[j] = t;
                b[off + k] ^= s[(s[i] + s[j]) & 255];
            }
        }
    }

    /// <summary>
    /// BitTorrent Message Stream Encryption (a.k.a. protocol encryption, "MSE/PE"). The wrapper sits on top of a
    /// TCP or uTP stream; after the handshake everything that goes through it is RC4 encrypted.
    /// </summary>
    public class MseStream : IPeerStream
    {
        static readonly BigInteger P = BigInteger.Parse(
            "0FFFFFFFFFFFFFFFFC90FDAA22168C234C4C6628B80DC1CD129024E088A67CC74020BBEA63B139B22514A08798E3404DDEF9519B3CD3A431B302B0A6DF25F14374FE1356D6D51C245E485B576625E7EC6F44C42E9A63A36210000000000090563",
            NumberStyles.HexNumber, CultureInfo.InvariantCulture);

        static readonly RNGCryptoServiceProvider rng = new RNGCryptoServiceProvider();

        readonly IPeerStream inner;
        Rc4 enc;
        Rc4 dec;
        bool plainRest;                       // the peer picked "no encryption" for the data after the handshake
        byte[] raw = new byte[0];             // bytes already read from the socket but not consumed yet
        int rawPos;
        byte[] pre = new byte[0];             // decrypted initial payload, handed out first
        int prePos;
        readonly object sendLock = new object();

        MseStream(IPeerStream s)
        {
            inner = s;
        }

        // ------------------------------------------------------------ IPeerStream

        public bool IsUtp { get { return inner.IsUtp; } }

        public bool Poll(int microSeconds)
        {
            if (prePos < pre.Length || rawPos < raw.Length) return true;
            return inner.Poll(microSeconds);
        }

        public int Receive(byte[] buf, int off, int count)
        {
            if (prePos < pre.Length)
            {
                int c0 = Math.Min(count, pre.Length - prePos);
                Buffer.BlockCopy(pre, prePos, buf, off, c0);
                prePos += c0;
                return c0;
            }
            int r;
            if (rawPos < raw.Length)
            {
                r = Math.Min(count, raw.Length - rawPos);
                Buffer.BlockCopy(raw, rawPos, buf, off, r);
                rawPos += r;
            }
            else
            {
                r = inner.Receive(buf, off, count);
                if (r <= 0) return r;
            }
            if (!plainRest) dec.Process(buf, off, r);
            return r;
        }

        public int Send(byte[] buf, int off, int count)
        {
            if (count <= 0) return 0;
            if (plainRest) return inner.Send(buf, off, count);
            byte[] tmp = new byte[count];
            Buffer.BlockCopy(buf, off, tmp, 0, count);
            lock (sendLock)
            {
                enc.Process(tmp, 0, count);
                RawSend(tmp, 0, count);
            }
            return count;
        }

        public void Close()
        {
            inner.Close();
        }

        // ------------------------------------------------------------ helpers

        static byte[] RandBytes(int n)
        {
            byte[] b = new byte[n];
            rng.GetBytes(b);
            return b;
        }

        static int RandomInt(int max)
        {
            byte[] b = new byte[4];
            rng.GetBytes(b);
            return (int)((uint)BitConverter.ToInt32(b, 0) % (uint)max);
        }

        static BigInteger ToBig(byte[] be)
        {
            byte[] le = new byte[be.Length + 1];          // extra zero byte keeps the number positive
            for (int k = 0; k < be.Length; k++) le[k] = be[be.Length - 1 - k];
            return new BigInteger(le);
        }

        static byte[] To96(BigInteger v)
        {
            byte[] le = v.ToByteArray();
            byte[] be = new byte[96];
            for (int k = 0; k < le.Length && k < 96; k++) be[95 - k] = le[k];
            return be;
        }

        static byte[] Hash(string prefix, byte[] a, byte[] b)
        {
            byte[] p = Encoding.ASCII.GetBytes(prefix);
            int n = p.Length + a.Length + (b != null ? b.Length : 0);
            byte[] buf = new byte[n];
            Buffer.BlockCopy(p, 0, buf, 0, p.Length);
            Buffer.BlockCopy(a, 0, buf, p.Length, a.Length);
            if (b != null) Buffer.BlockCopy(b, 0, buf, p.Length + a.Length, b.Length);
            return Util.Sha1(buf, 0, buf.Length);
        }

        static byte[] Xor20(byte[] a, byte[] b)
        {
            byte[] r = new byte[20];
            for (int k = 0; k < 20; k++) r[k] = (byte)(a[k] ^ b[k]);
            return r;
        }

        static bool Same(byte[] a, int ao, byte[] b, int n)
        {
            for (int k = 0; k < n; k++)
                if (a[ao + k] != b[k]) return false;
            return true;
        }

        int RawRead(byte[] b, int off, int count, long deadline)
        {
            if (rawPos < raw.Length)
            {
                int c = Math.Min(count, raw.Length - rawPos);
                Buffer.BlockCopy(raw, rawPos, b, off, c);
                rawPos += c;
                return c;
            }
            while (!inner.Poll(200000))
            {
                if (Clock.Ms > deadline) throw new IOException("encryption handshake timeout");
            }
            int r = inner.Receive(b, off, count);
            if (r <= 0) throw new IOException("closed");
            return r;
        }

        void RawReadFully(byte[] b, int off, int n, long deadline)
        {
            int got = 0;
            while (got < n) got += RawRead(b, off + got, n - got, deadline);
        }

        void RawSend(byte[] b, int off, int n)
        {
            int sent = 0;
            while (sent < n)
            {
                int r = inner.Send(b, off + sent, n - sent);
                if (r <= 0) throw new IOException("send failed");
                sent += r;
            }
        }

        void ReadDecrypted(byte[] b, int n, long deadline)
        {
            RawReadFully(b, 0, n, deadline);
            dec.Process(b, 0, n);
        }

        // ------------------------------------------------------------ outgoing connection

        /// <summary>Starts the encrypted handshake as the connecting side. Throws when the peer does not answer properly.</summary>
        public static MseStream Initiate(IPeerStream inner, byte[] skey, int timeoutMs)
        {
            MseStream m = new MseStream(inner);
            long deadline = Clock.Ms + timeoutMs;

            BigInteger xa = ToBig(RandBytes(20));
            byte[] ya = To96(BigInteger.ModPow(2, xa, P));
            byte[] padA = RandBytes(RandomInt(513));
            byte[] first = new byte[96 + padA.Length];
            Buffer.BlockCopy(ya, 0, first, 0, 96);
            Buffer.BlockCopy(padA, 0, first, 96, padA.Length);
            m.RawSend(first, 0, first.Length);

            byte[] yb = new byte[96];
            m.RawReadFully(yb, 0, 96, deadline);
            byte[] s = To96(BigInteger.ModPow(ToBig(yb), xa, P));

            m.enc = new Rc4(Hash("keyA", s, skey));
            m.dec = new Rc4(Hash("keyB", s, skey));

            // HASH('req1', S), HASH('req2', SKEY) xor HASH('req3', S), ENCRYPT(VC, crypto_provide, len(PadC), PadC, len(IA))
            byte[] req1 = Hash("req1", s, null);
            byte[] req23 = Xor20(Hash("req2", skey, null), Hash("req3", s, null));
            byte[] tail = new byte[8 + 4 + 2 + 2];
            tail[11] = 2;                                  // crypto_provide: RC4 only
            m.enc.Process(tail, 0, tail.Length);
            byte[] hello = new byte[40 + tail.Length];
            Buffer.BlockCopy(req1, 0, hello, 0, 20);
            Buffer.BlockCopy(req23, 0, hello, 20, 20);
            Buffer.BlockCopy(tail, 0, hello, 40, tail.Length);
            m.RawSend(hello, 0, hello.Length);

            // The answer starts with PadB (0..512 random bytes), then ENCRYPT(VC = 8 zero bytes, ...).
            // The encrypted VC equals the next 8 key stream bytes, so look for exactly those.
            byte[] vc = new byte[8];
            m.dec.Process(vc, 0, 8);
            byte[] win = new byte[8];
            int have = 0;
            int scanned = 0;
            byte[] one = new byte[1];
            while (true)
            {
                m.RawReadFully(one, 0, 1, deadline);
                scanned++;
                if (have < 8) win[have++] = one[0];
                else
                {
                    Buffer.BlockCopy(win, 1, win, 0, 7);
                    win[7] = one[0];
                }
                if (have == 8 && Same(win, 0, vc, 8)) break;
                if (scanned > 512 + 8) throw new IOException("encryption handshake: no VC");
            }

            byte[] head = new byte[6];
            m.ReadDecrypted(head, 6, deadline);
            int select = Util.BE32(head, 0);
            int padD = Util.BE16(head, 4);
            if (padD > 512) throw new IOException("encryption handshake: bad padding");
            if (padD > 0) m.ReadDecrypted(new byte[padD], padD, deadline);
            if (select == 2) m.plainRest = false;
            else if (select == 1) m.plainRest = true;
            else throw new IOException("encryption handshake: unsupported method");
            return m;
        }

        // ------------------------------------------------------------ incoming connection

        /// <summary>
        /// Answers an encrypted handshake started by the remote side. first / leftover are the bytes that were
        /// already read from the socket. skeys are the info hashes of our torrents; the one the peer asked for
        /// is returned in found.
        /// </summary>
        public static MseStream Accept(IPeerStream inner, byte[] first, byte[] leftover, byte[][] skeys,
            bool allowPlain, int timeoutMs, out byte[] found)
        {
            found = null;
            MseStream m = new MseStream(inner);
            long deadline = Clock.Ms + timeoutMs;
            byte[] pre0 = new byte[first.Length + leftover.Length];
            Buffer.BlockCopy(first, 0, pre0, 0, first.Length);
            Buffer.BlockCopy(leftover, 0, pre0, first.Length, leftover.Length);
            m.raw = pre0;
            m.rawPos = 0;

            byte[] ya = new byte[96];
            m.RawReadFully(ya, 0, 96, deadline);
            BigInteger xb = ToBig(RandBytes(20));
            byte[] yb = To96(BigInteger.ModPow(2, xb, P));
            byte[] s = To96(BigInteger.ModPow(ToBig(ya), xb, P));
            byte[] padB = RandBytes(RandomInt(513));
            byte[] reply = new byte[96 + padB.Length];
            Buffer.BlockCopy(yb, 0, reply, 0, 96);
            Buffer.BlockCopy(padB, 0, reply, 96, padB.Length);
            m.RawSend(reply, 0, reply.Length);

            // skip PadA until HASH('req1', S) shows up
            byte[] req1 = Hash("req1", s, null);
            byte[] win = new byte[20];
            int have = 0;
            int scanned = 0;
            byte[] one = new byte[1];
            while (true)
            {
                m.RawReadFully(one, 0, 1, deadline);
                scanned++;
                if (have < 20) win[have++] = one[0];
                else
                {
                    Buffer.BlockCopy(win, 1, win, 0, 19);
                    win[19] = one[0];
                }
                if (have == 20 && Same(win, 0, req1, 20)) break;
                if (scanned > 512 + 20) throw new IOException("encryption handshake: no req1");
            }

            byte[] x23 = new byte[20];
            m.RawReadFully(x23, 0, 20, deadline);
            byte[] req3 = Hash("req3", s, null);
            byte[] skey = null;
            for (int k = 0; k < skeys.Length; k++)
            {
                byte[] cand = skeys[k];
                if (cand == null) continue;
                byte[] x = Xor20(Hash("req2", cand, null), req3);
                if (Same(x, 0, x23, 20)) { skey = cand; break; }
            }
            if (skey == null) throw new IOException("encryption handshake: unknown torrent");
            found = skey;

            m.dec = new Rc4(Hash("keyA", s, skey));
            m.enc = new Rc4(Hash("keyB", s, skey));

            byte[] head = new byte[8 + 4 + 2];
            m.ReadDecrypted(head, head.Length, deadline);
            for (int k = 0; k < 8; k++)
                if (head[k] != 0) throw new IOException("encryption handshake: bad VC");
            int provide = Util.BE32(head, 8);
            int padC = Util.BE16(head, 12);
            if (padC > 512) throw new IOException("encryption handshake: bad padding");
            if (padC > 0) m.ReadDecrypted(new byte[padC], padC, deadline);
            byte[] lenIa = new byte[2];
            m.ReadDecrypted(lenIa, 2, deadline);
            int ia = Util.BE16(lenIa, 0);
            if (ia > 4096) throw new IOException("encryption handshake: bad initial payload");
            byte[] iaData = new byte[ia];
            if (ia > 0) m.ReadDecrypted(iaData, ia, deadline);

            int select;
            if ((provide & 2) != 0) select = 2;
            else if ((provide & 1) != 0 && allowPlain) select = 1;
            else throw new IOException("encryption handshake: no usable method");

            // ENCRYPT(VC, crypto_select, len(PadD)) with no padding
            byte[] ans = new byte[8 + 4 + 2];
            ans[11] = (byte)select;
            m.enc.Process(ans, 0, ans.Length);
            m.RawSend(ans, 0, ans.Length);

            m.plainRest = select == 1;
            m.pre = iaData;
            m.prePos = 0;
            return m;
        }
    }
}
