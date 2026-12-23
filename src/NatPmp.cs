using System;
using System.Collections.Generic;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Threading;

namespace TorrentLite
{
    /// <summary>
    /// Port mapping through PCP (RFC 6887) and NAT-PMP (RFC 6886). It only steps in when UPnP found nothing.
    /// PCP is tried first (it also opens IPv6 firewall pinholes), NAT-PMP is the fallback for IPv4.
    /// </summary>
    public static class NatPmp
    {
        class Gw
        {
            public IPAddress Gateway;
            public IPAddress Client;        // our address on that network (IPv4, or global IPv6)
        }

        const int PcpPort = 5351;
        const int Lifetime = 7200;

        static volatile bool stopFlag;
        static Thread th;
        static readonly byte[] nonce = new byte[12];
        static readonly List<Gw> pcpMapped = new List<Gw>();
        static IPAddress pmpGateway;
        static int mappedPort;

        public static void Start(int port)
        {
            th = new Thread(delegate()
            {
                try { Run(port); }
                catch (Exception) { }
            });
            th.IsBackground = true;
            th.Name = "natpmp";
            th.Start();
        }

        public static void Stop()
        {
            stopFlag = true;
            if (mappedPort == 0) return;
            try
            {
                Gw[] list;
                lock (pcpMapped) { list = pcpMapped.ToArray(); }
                foreach (Gw g in list)
                {
                    foreach (int proto in new int[] { 6, 17 })
                        PcpMap(g, proto, mappedPort, 0, 1, 300);
                }
                if (pmpGateway != null)
                {
                    int life;
                    foreach (int op in new int[] { 1, 2 })
                        PmpMap(pmpGateway, op, mappedPort, 0, 1, 300, out life);
                }
            }
            catch (Exception) { }
        }

        static void Run(int port)
        {
            using (RandomNumberGenerator rng = RandomNumberGenerator.Create())
            {
                rng.GetBytes(nonce);
            }
            // UPnP gets the first chance
            for (int i = 0; i < 100 && !stopFlag && Upnp.State == 0; i++) Thread.Sleep(500);
            if (stopFlag || Upnp.State == 1) return;

            List<Gw> gws = Gateways();
            if (gws.Count == 0) return;

            int life = Lifetime;
            bool any = false;
            bool v4Done = false;
            foreach (Gw g in gws)
            {
                if (stopFlag) return;
                if (g.Gateway.AddressFamily == AddressFamily.InterNetwork && v4Done) continue;
                bool ok = true;
                foreach (int proto in new int[] { 6, 17 })
                {
                    if (!PcpMap(g, proto, port, Lifetime, 3, 250)) { ok = false; break; }
                }
                if (ok)
                {
                    lock (pcpMapped) { pcpMapped.Add(g); }
                    any = true;
                    if (g.Gateway.AddressFamily == AddressFamily.InterNetwork) v4Done = true;
                }
            }
            if (!v4Done)
            {
                foreach (Gw g in gws)
                {
                    if (g.Gateway.AddressFamily != AddressFamily.InterNetwork) continue;
                    if (stopFlag) return;
                    int l1, l2;
                    bool a = PmpMap(g.Gateway, 2, port, Lifetime, 3, 250, out l1);
                    bool b = a && PmpMap(g.Gateway, 1, port, Lifetime, 3, 250, out l2);
                    if (a && b)
                    {
                        pmpGateway = g.Gateway;
                        any = true;
                        life = l1 > 0 && l1 < life ? l1 : life;
                        break;
                    }
                }
            }
            if (!any) return;
            mappedPort = port;

            // renew at half of the lifetime
            int wait = Math.Max(60, life / 2);
            while (!stopFlag)
            {
                for (int i = 0; i < wait && !stopFlag; i++) Thread.Sleep(1000);
                if (stopFlag) break;
                Gw[] list;
                lock (pcpMapped) { list = pcpMapped.ToArray(); }
                foreach (Gw g in list)
                {
                    foreach (int proto in new int[] { 6, 17 })
                        PcpMap(g, proto, port, Lifetime, 2, 250);
                }
                if (pmpGateway != null)
                {
                    int l;
                    foreach (int op in new int[] { 1, 2 })
                        PmpMap(pmpGateway, op, port, Lifetime, 2, 250, out l);
                }
            }
        }

        // ------------------------------------------------------------ network interfaces

        static List<Gw> Gateways()
        {
            List<Gw> list = new List<Gw>();
            try
            {
                foreach (NetworkInterface ni in NetworkInterface.GetAllNetworkInterfaces())
                {
                    if (ni.OperationalStatus != OperationalStatus.Up) continue;
                    if (ni.NetworkInterfaceType == NetworkInterfaceType.Loopback || ni.NetworkInterfaceType == NetworkInterfaceType.Tunnel) continue;
                    IPInterfaceProperties props = ni.GetIPProperties();
                    IPAddress local4 = null;
                    IPAddress global6 = null;
                    foreach (UnicastIPAddressInformation ua in props.UnicastAddresses)
                    {
                        IPAddress a = ua.Address;
                        if (a.AddressFamily == AddressFamily.InterNetwork)
                        {
                            byte[] b = a.GetAddressBytes();
                            if (local4 == null && !(b[0] == 169 && b[1] == 254) && b[0] != 127) local4 = a;
                        }
                        else if (global6 == null && Upnp.IsGlobalV6(a))
                        {
                            global6 = a;
                        }
                    }
                    foreach (GatewayIPAddressInformation g in props.GatewayAddresses)
                    {
                        IPAddress ga = g.Address;
                        if (ga == null) continue;
                        Gw gw = new Gw();
                        gw.Gateway = ga;
                        if (ga.AddressFamily == AddressFamily.InterNetwork && local4 != null && !IPAddress.Any.Equals(ga))
                            gw.Client = local4;
                        else if (ga.AddressFamily == AddressFamily.InterNetworkV6 && global6 != null && !IPAddress.IPv6Any.Equals(ga))
                            gw.Client = global6;
                        else
                            continue;
                        list.Add(gw);
                    }
                }
            }
            catch (Exception) { }
            return list;
        }

        // ------------------------------------------------------------ UDP exchange

        static byte[] Exchange(IPAddress gw, byte[] req, int minLen, Func<byte[], bool> accept, int attempts, int firstWaitMs)
        {
            try
            {
                using (UdpClient c = new UdpClient(gw.AddressFamily))
                {
                    IPEndPoint dest = new IPEndPoint(gw, PcpPort);
                    int wait = firstWaitMs;
                    for (int attempt = 0; attempt < attempts && !stopFlag; attempt++)
                    {
                        c.Client.ReceiveTimeout = wait;
                        c.Send(req, req.Length, dest);
                        long end = Clock.Ms + wait;
                        while (Clock.Ms < end)
                        {
                            try
                            {
                                IPEndPoint from = new IPEndPoint(gw.AddressFamily == AddressFamily.InterNetworkV6 ? IPAddress.IPv6Any : IPAddress.Any, 0);
                                byte[] r = c.Receive(ref from);
                                if (r.Length >= minLen && accept(r)) return r;
                            }
                            catch (SocketException) { break; }
                        }
                        wait *= 2;
                    }
                }
            }
            catch (Exception) { }
            return null;
        }

        // ------------------------------------------------------------ PCP

        static byte[] To16(IPAddress a)
        {
            byte[] b = a.GetAddressBytes();
            if (b.Length == 16) return b;
            byte[] r = new byte[16];
            r[10] = 0xFF;
            r[11] = 0xFF;
            Buffer.BlockCopy(b, 0, r, 12, 4);
            return r;
        }

        /// <summary>One PCP MAP request. lifetime 0 deletes the mapping. True when the router granted it.</summary>
        static bool PcpMap(Gw g, int proto, int port, int lifetime, int attempts, int waitMs)
        {
            byte[] b = new byte[60];
            b[0] = 2;                       // version
            b[1] = 1;                       // opcode MAP
            Util.PutBE32(b, 4, lifetime);
            Buffer.BlockCopy(To16(g.Client), 0, b, 8, 16);
            Buffer.BlockCopy(nonce, 0, b, 24, 12);
            b[36] = (byte)proto;
            b[40] = (byte)(port >> 8);
            b[41] = (byte)port;
            b[42] = (byte)(port >> 8);
            b[43] = (byte)port;
            byte p = (byte)proto;
            byte[] r = Exchange(g.Gateway, b, 60, delegate(byte[] x)
            {
                if (x[0] != 2 || (x[1] & 0x7F) != 1 || x[36] != p) return false;
                for (int i = 0; i < 12; i++)
                    if (x[24 + i] != nonce[i]) return false;
                return true;
            }, attempts, waitMs);
            if (r == null) return false;
            if (r[3] != 0) return false;                // result code
            if (lifetime == 0) return true;
            int ext = (r[42] << 8) | r[43];
            return ext == port;                         // another external port would not help us
        }

        // ------------------------------------------------------------ NAT-PMP

        /// <summary>One NAT-PMP mapping request (op 1 = UDP, 2 = TCP). lifetime 0 deletes the mapping.</summary>
        static bool PmpMap(IPAddress gw, int op, int port, int lifetime, int attempts, int waitMs, out int grantedLife)
        {
            grantedLife = lifetime;
            byte[] b = new byte[12];
            b[0] = 0;
            b[1] = (byte)op;
            b[4] = (byte)(port >> 8);
            b[5] = (byte)port;
            if (lifetime > 0)
            {
                b[6] = (byte)(port >> 8);
                b[7] = (byte)port;
            }
            Util.PutBE32(b, 8, lifetime);
            byte reply = (byte)(128 + op);
            byte[] r = Exchange(gw, b, 16, delegate(byte[] x) { return x[0] == 0 && x[1] == reply; }, attempts, waitMs);
            if (r == null) return false;
            if (((r[2] << 8) | r[3]) != 0) return false;        // result code
            if (lifetime == 0) return true;
            grantedLife = Util.BE32(r, 12);
            int ext = (r[10] << 8) | r[11];
            return ext == port;
        }
    }
}
