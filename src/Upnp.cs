using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;

namespace TorrentLite
{
    /// <summary>
    /// Opens the listening port on the router (UPnP IGD) so other peers can connect to us: a port mapping for IPv4
    /// and, when the router offers WANIPv6FirewallControl, a firewall pinhole for each global IPv6 address.
    /// </summary>
    public static class Upnp
    {
        static volatile int state;          // 0 searching, 1 mapped, 2 failed
        static volatile bool stopFlag;
        static string controlUrl;
        static string serviceType;
        static string fwUrl;                // IPv6 firewall control (pinholes), null when the router has none
        static string fwType;
        static int mappedPort;
        static Thread th;
        static readonly List<string> pinholes = new List<string>();

        /// <summary>0 still searching, 1 mapped, 2 failed (used by NatPmp to know when to step in).</summary>
        internal static int State { get { return state; } }

        /// <summary>True for a global unicast IPv6 address (2000::/3) that a firewall pinhole makes sense for.</summary>
        internal static bool IsGlobalV6(IPAddress a)
        {
            if (a == null || a.AddressFamily != AddressFamily.InterNetworkV6) return false;
            if (a.IsIPv6LinkLocal || a.IsIPv6SiteLocal || a.IsIPv6Multicast || IPAddress.IsLoopback(a)) return false;
            byte[] b = a.GetAddressBytes();
            return (b[0] & 0xE0) == 0x20;
        }

        public static string StateText
        {
            get { return state == 1 ? "OK" : (state == 2 ? "-" : "..."); }
        }

        public static void Start(int port)
        {
            th = new Thread(delegate()
            {
                try { Run(port); }
                catch (Exception) { state = 2; }
            });
            th.IsBackground = true;
            th.Name = "upnp";
            th.Start();
        }

        public static void Stop()
        {
            stopFlag = true;
            if (state != 1) return;
            try
            {
                if (controlUrl != null)
                {
                    foreach (string proto in new string[] { "TCP", "UDP" })
                    {
                        Soap("DeletePortMapping",
                            "<NewRemoteHost></NewRemoteHost><NewExternalPort>" + mappedPort + "</NewExternalPort><NewProtocol>" + proto + "</NewProtocol>", 2500);
                    }
                }
            }
            catch (Exception) { }
            try
            {
                string[] ids;
                lock (pinholes)
                {
                    ids = pinholes.ToArray();
                    pinholes.Clear();
                }
                foreach (string id in ids)
                    SoapCall(fwUrl, fwType, "DeletePinhole", "<UniqueID>" + id + "</UniqueID>", 2500);
            }
            catch (Exception) { }
        }

        static void Run(int port)
        {
            string ip = LocalIp();
            if (ip == null) { state = 2; return; }
            List<string> locations = Discover(ip);
            foreach (string loc in locations)
            {
                if (stopFlag) return;
                if (!ParseDescription(loc)) continue;
                int lease = 0;
                bool ok = AddMapping(port, ip, lease, "TCP");
                if (!ok) { lease = 7200; ok = AddMapping(port, ip, lease, "TCP"); }
                if (!ok) continue;
                AddMapping(port, ip, lease, "UDP");
                mappedPort = port;
                state = 1;
                OpenPinholes(port);
                // some routers only allow leases (and pinholes always do): renew periodically
                while ((lease > 0 || pinholes.Count > 0) && !stopFlag)
                {
                    for (int i = 0; i < 1800 && !stopFlag; i++) Thread.Sleep(1000);
                    if (stopFlag) break;
                    if (lease > 0)
                    {
                        AddMapping(port, ip, lease, "TCP");
                        AddMapping(port, ip, lease, "UDP");
                    }
                    RenewPinholes(port);
                }
                return;
            }
            state = 2;
        }

        static string LocalIp()
        {
            try
            {
                using (Socket s = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp))
                {
                    s.Connect("8.8.8.8", 53);
                    IPEndPoint ep = (IPEndPoint)s.LocalEndPoint;
                    return ep.Address.ToString();
                }
            }
            catch (Exception) { return null; }
        }

        static List<string> Discover(string localIp)
        {
            List<string> found = new List<string>();
            string[] targets = {
                "urn:schemas-upnp-org:device:InternetGatewayDevice:1",
                "urn:schemas-upnp-org:service:WANIPConnection:1",
                "urn:schemas-upnp-org:service:WANPPPConnection:1",
                "upnp:rootdevice" };
            try
            {
                using (UdpClient c = new UdpClient(new IPEndPoint(IPAddress.Parse(localIp), 0)))
                {
                    c.Client.ReceiveTimeout = 700;
                    IPEndPoint dest = new IPEndPoint(IPAddress.Parse("239.255.255.250"), 1900);
                    foreach (string st in targets)
                    {
                        string msg = "M-SEARCH * HTTP/1.1\r\nHOST: 239.255.255.250:1900\r\nMAN: \"ssdp:discover\"\r\nMX: 2\r\nST: " + st + "\r\n\r\n";
                        byte[] b = Encoding.ASCII.GetBytes(msg);
                        c.Send(b, b.Length, dest);
                        long end = Clock.Ms + 2200;
                        while (Clock.Ms < end && !stopFlag)
                        {
                            try
                            {
                                IPEndPoint from = new IPEndPoint(IPAddress.Any, 0);
                                byte[] r = c.Receive(ref from);
                                string resp = Encoding.ASCII.GetString(r);
                                Match m = Regex.Match(resp, @"(?im)^location:\s*(\S+)");
                                if (m.Success && !found.Contains(m.Groups[1].Value)) found.Add(m.Groups[1].Value);
                            }
                            catch (SocketException) { break; }
                        }
                        if (found.Count > 0 && st.StartsWith("urn:schemas-upnp-org:device")) break;
                    }
                }
            }
            catch (Exception) { }
            return found;
        }

        static string HttpGet(string url, int timeout)
        {
            HttpWebRequest req = (HttpWebRequest)WebRequest.Create(url);
            req.Timeout = timeout;
            req.ReadWriteTimeout = timeout;
            req.Proxy = null;
            req.KeepAlive = false;
            using (HttpWebResponse resp = (HttpWebResponse)req.GetResponse())
            using (Stream st = resp.GetResponseStream())
            using (StreamReader sr = new StreamReader(st, Encoding.UTF8))
            {
                return sr.ReadToEnd();
            }
        }

        static bool ParseDescription(string location)
        {
            controlUrl = null;
            serviceType = null;
            fwUrl = null;
            fwType = null;
            try
            {
                string xml = HttpGet(location, 4000);
                MatchCollection services = Regex.Matches(xml, @"<service>(.*?)</service>", RegexOptions.Singleline | RegexOptions.IgnoreCase);
                foreach (Match sv in services)
                {
                    string block = sv.Groups[1].Value;
                    Match t = Regex.Match(block, @"<serviceType>\s*(.*?)\s*</serviceType>", RegexOptions.Singleline | RegexOptions.IgnoreCase);
                    Match cu = Regex.Match(block, @"<controlURL>\s*(.*?)\s*</controlURL>", RegexOptions.Singleline | RegexOptions.IgnoreCase);
                    if (!t.Success || !cu.Success) continue;
                    string type = t.Groups[1].Value;
                    bool isV6Fw = type.IndexOf("WANIPv6FirewallControl", StringComparison.OrdinalIgnoreCase) >= 0;
                    bool isConn = type.IndexOf("WANIPConnection", StringComparison.OrdinalIgnoreCase) >= 0
                        || type.IndexOf("WANPPPConnection", StringComparison.OrdinalIgnoreCase) >= 0;
                    if (!isV6Fw && !isConn) continue;
                    string ctl = cu.Groups[1].Value;
                    Uri abs;
                    if (ctl.StartsWith("http", StringComparison.OrdinalIgnoreCase)) abs = new Uri(ctl);
                    else abs = new Uri(new Uri(location), ctl);
                    if (isV6Fw)
                    {
                        if (fwUrl == null)
                        {
                            fwType = type;
                            fwUrl = abs.ToString();
                        }
                    }
                    else if (controlUrl == null)
                    {
                        serviceType = type;
                        controlUrl = abs.ToString();
                    }
                }
            }
            catch (Exception) { }
            return controlUrl != null;
        }

        static string Envelope(string type, string action, string args)
        {
            return "<?xml version=\"1.0\"?>\r\n<s:Envelope xmlns:s=\"http://schemas.xmlsoap.org/soap/envelope/\" s:encodingStyle=\"http://schemas.xmlsoap.org/soap/encoding/\"><s:Body><u:"
                + action + " xmlns:u=\"" + type + "\">" + args + "</u:" + action + "></s:Body></s:Envelope>";
        }

        /// <summary>Sends one SOAP action; returns the response text, or null when the router refused or did not answer.</summary>
        static string SoapCall(string url, string type, string action, string args, int timeout)
        {
            if (url == null || type == null) return null;
            try
            {
                byte[] data = Encoding.UTF8.GetBytes(Envelope(type, action, args));
                HttpWebRequest req = (HttpWebRequest)WebRequest.Create(url);
                req.Method = "POST";
                req.Timeout = timeout;
                req.ReadWriteTimeout = timeout;
                req.Proxy = null;
                req.KeepAlive = false;
                req.ContentType = "text/xml; charset=\"utf-8\"";
                req.Headers.Add("SOAPACTION", "\"" + type + "#" + action + "\"");
                req.ContentLength = data.Length;
                using (Stream rs = req.GetRequestStream()) rs.Write(data, 0, data.Length);
                using (HttpWebResponse resp = (HttpWebResponse)req.GetResponse())
                using (Stream st = resp.GetResponseStream())
                using (StreamReader sr = new StreamReader(st, Encoding.UTF8))
                {
                    string text = sr.ReadToEnd();
                    if ((int)resp.StatusCode >= 200 && (int)resp.StatusCode < 300) return text;
                    return null;
                }
            }
            catch (Exception) { return null; }
        }

        static bool Soap(string action, string args, int timeout)
        {
            return SoapCall(controlUrl, serviceType, action, args, timeout) != null;
        }

        static bool AddMapping(int port, string ip, int lease, string proto)
        {
            string args = "<NewRemoteHost></NewRemoteHost><NewExternalPort>" + port + "</NewExternalPort><NewProtocol>" + proto + "</NewProtocol>"
                + "<NewInternalPort>" + port + "</NewInternalPort><NewInternalClient>" + ip + "</NewInternalClient>"
                + "<NewEnabled>1</NewEnabled><NewPortMappingDescription>TorrentLite</NewPortMappingDescription>"
                + "<NewLeaseDuration>" + lease + "</NewLeaseDuration>";
            return Soap("AddPortMapping", args, 5000);
        }

        // ------------------------------------------------------------ IPv6 firewall pinholes

        static void OpenPinholes(int port)
        {
            if (fwUrl == null) return;
            try
            {
                foreach (NetworkInterface ni in NetworkInterface.GetAllNetworkInterfaces())
                {
                    if (ni.OperationalStatus != OperationalStatus.Up) continue;
                    if (ni.NetworkInterfaceType == NetworkInterfaceType.Loopback || ni.NetworkInterfaceType == NetworkInterfaceType.Tunnel) continue;
                    foreach (UnicastIPAddressInformation ua in ni.GetIPProperties().UnicastAddresses)
                    {
                        if (!IsGlobalV6(ua.Address)) continue;
                        lock (pinholes) { if (pinholes.Count >= 8) return; }
                        foreach (int proto in new int[] { 6, 17 })
                        {
                            string args = "<RemoteHost></RemoteHost><RemotePort>0</RemotePort><InternalClient>" + ua.Address
                                + "</InternalClient><InternalPort>" + port + "</InternalPort><Protocol>" + proto
                                + "</Protocol><LeaseTime>3600</LeaseTime>";
                            string resp = SoapCall(fwUrl, fwType, "AddPinhole", args, 5000);
                            if (resp == null) continue;
                            Match m = Regex.Match(resp, @"<UniqueID>\s*(\d+)\s*</UniqueID>", RegexOptions.IgnoreCase);
                            if (m.Success)
                            {
                                lock (pinholes) { pinholes.Add(m.Groups[1].Value); }
                            }
                        }
                    }
                }
            }
            catch (Exception) { }
        }

        static void RenewPinholes(int port)
        {
            if (fwUrl == null) return;
            string[] ids;
            lock (pinholes) { ids = pinholes.ToArray(); }
            if (ids.Length == 0) return;
            bool failed = false;
            foreach (string id in ids)
            {
                string r = SoapCall(fwUrl, fwType, "UpdatePinhole", "<UniqueID>" + id + "</UniqueID><NewLeaseTime>3600</NewLeaseTime>", 5000);
                if (r == null) failed = true;
            }
            if (failed)
            {
                lock (pinholes) { pinholes.Clear(); }
                OpenPinholes(port);
            }
        }
    }
}
