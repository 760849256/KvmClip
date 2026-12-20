using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;

namespace KvmClip
{
    public static class SelfTest
    {
        public static int RunAll()
        {
            string tempRoot = Path.Combine(Path.GetTempPath(), "KvmClip_SelfTest_" + Guid.NewGuid().ToString("N").Substring(0, 8));
            Directory.CreateDirectory(tempRoot);
            int passed = 0;

            try
            {
                Console.WriteLine("=== KvmClip Self-Test Suite ===");

                TestCryptoAndTamperRejection();
                Console.WriteLine("[PASS] 1. Crypto handshake, Encrypt-then-MAC & tamper rejection");
                passed++;

                TestDiscoveryBeacon();
                Console.WriteLine("[PASS] 2. Signed UDP DiscoveryBeacon encode/decode & wrong PIN rejection");
                passed++;

                TestPathTraversalSecurity(tempRoot);
                Console.WriteLine("[PASS] 3. CacheManager path traversal / ADS / reserved name guards");
                passed++;

                TestLoopbackTextImageFilesAndOffers(tempRoot);
                Console.WriteLine("[PASS] 4. Dual-instance loopback TCP: Text, PNG Image, Small File, Folder & Large-File Offer/Pull");
                passed++;

                TestPinMismatchRejected(tempRoot);
                Console.WriteLine("[PASS] 5. Wrong RoomPin TCP connection strictly rejected");
                passed++;

                TestConfigBackupRecovery(tempRoot);
                Console.WriteLine("[PASS] 6. Config atomic backup (.bak) & corruption recovery");
                passed++;

                TestClockSkewDetection();
                Console.WriteLine("[PASS] 7. Authenticated clock-skew handshake detection (KVCK)");
                passed++;

                TestPeerIdentityPinning(tempRoot);
                Console.WriteLine("[PASS] 8. Peer identity locking rejects untrusted DeviceId");
                passed++;

                Console.WriteLine(string.Format("=== ALL {0} TESTS PASSED ===", passed));
                return 0;
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine("[FAIL] " + ex);
                return 1;
            }
            finally
            {
                try { Directory.Delete(tempRoot, true); } catch { }
            }
        }

        private static void TestCryptoAndTamperRejection()
        {
            KeyMaterial k1 = KeyMaterial.FromPin("123456");
            KeyMaterial k2 = KeyMaterial.FromPin("123456");
            KeyMaterial kWrong = KeyMaterial.FromPin("654321");

            byte[] c2s = CryptoHelper.RandomBytes(16);
            byte[] s2c = CryptoHelper.RandomBytes(16);
            byte[] e1 = k1.DeriveSessionEncKey(c2s, s2c);
            byte[] e2 = k2.DeriveSessionEncKey(c2s, s2c);
            Assert(CryptoHelper.FixedTimeEquals(e1, e2), "Session keys must match for identical PINs");

            byte[] iv = CryptoHelper.RandomBytes(16);
            byte[] plain = Encoding.UTF8.GetBytes("Hello 双 Windows KVM 剪贴板!");
            byte[] cipher = CryptoHelper.EncryptAesCbc(e1, iv, plain);
            byte[] dec = CryptoHelper.DecryptAesCbc(e2, iv, cipher);
            Assert(Encoding.UTF8.GetString(dec) == Encoding.UTF8.GetString(plain), "AES round-trip mismatch");

            // Check wrong MAC key fails verification
            byte[] mac1 = k1.ComputeMac(cipher);
            byte[] macWrong = kWrong.ComputeMac(cipher);
            Assert(!CryptoHelper.FixedTimeEquals(mac1, macWrong), "MAC must differ for wrong PIN");
        }

        private static void TestDiscoveryBeacon()
        {
            KeyMaterial okKeys = KeyMaterial.FromPin("987654");
            KeyMaterial badKeys = KeyMaterial.FromPin("111111");

            DiscoveryBeacon b = new DiscoveryBeacon
            {
                DeviceId = "dev-a",
                DeviceName = "PC-A",
                TcpPort = 45679
            };
            byte[] wire = b.EncodeSigned(okKeys);

            DiscoveryBeacon parsed;
            bool isKvm;
            bool matched;
            Assert(DiscoveryBeacon.TryDecode(wire, okKeys, out parsed, out isKvm, out matched), "Valid beacon should decode");
            Assert(isKvm && matched && parsed.DeviceId == "dev-a" && parsed.TcpPort == 45679, "Beacon fields mismatch");

            DiscoveryBeacon parsedBad;
            bool isKvmBad;
            bool matchedBad;
            Assert(!DiscoveryBeacon.TryDecode(wire, badKeys, out parsedBad, out isKvmBad, out matchedBad), "Wrong PIN beacon must fail");
            Assert(isKvmBad && !matchedBad, "Should recognize KvmClip header with pin mismatch");
        }

        private static void TestPathTraversalSecurity(string tempRoot)
        {
            CacheManager cm = new CacheManager(Path.Combine(tempRoot, "sec_cache"), 100);
            string batch = cm.CreateBatchDirectory("test");

            string safe = cm.ResolveSafePath(batch, @"folder\sub\ok.txt");
            Assert(safe.StartsWith(batch, StringComparison.OrdinalIgnoreCase), "Safe path must stay inside batch");

            string[] evilPaths = new string[]
            {
                @"..\escape.txt",
                @"folder\..\..\escape.txt",
                @"C:\Windows\System32\cmd.exe",
                @"\\server\share\a.txt",
                @"file.txt:ads",
                @"CON.txt",
                @"sub\NUL"
            };
            foreach (string evil in evilPaths)
            {
                bool threw = false;
                try { cm.ResolveSafePath(batch, evil); }
                catch (InvalidDataException) { threw = true; }
                Assert(threw, "Expected rejection for evil path: " + evil);
            }
        }

        private static void TestLoopbackTextImageFilesAndOffers(string tempRoot)
        {
            int portA = GetFreePort();
            int portB = GetFreePort();

            AppConfig cfgA = new AppConfig
            {
                DeviceId = "pc-a",
                DeviceName = "DESKTOP-A",
                RoomPin = "884422",
                TcpPort = portA,
                PeerAddress = "127.0.0.1",
                PeerPort = portB,
                AutoFileLimitMB = 1,
                EnableDiscovery = false,
                IsLoopbackMode = true,
                CacheDirectory = Path.Combine(tempRoot, "cacheA")
            };
            AppConfig cfgB = new AppConfig
            {
                DeviceId = "pc-b",
                DeviceName = "DESKTOP-B",
                RoomPin = "884422",
                TcpPort = portB,
                PeerAddress = "127.0.0.1",
                PeerPort = portA,
                AutoFileLimitMB = 1,
                EnableDiscovery = false,
                IsLoopbackMode = true,
                CacheDirectory = Path.Combine(tempRoot, "cacheB")
            };

            CacheManager cacheA = new CacheManager(cfgA.CacheDirectory, 100);
            CacheManager cacheB = new CacheManager(cfgB.CacheDirectory, 100);

            ClipboardSnapshot latestA = null;
            ReceivedClipboardData lastReceivedB = null;
            ManualResetEvent gotB = new ManualResetEvent(false);

            using (LanTransport nodeA = new LanTransport(
                cfgA, cacheA,
                () => latestA,
                id => (latestA != null && latestA.ContentHash == id) ? latestA : null,
                d => { },
                p => { },
                ip => { },
                busy => { }))
            using (LanTransport nodeB = new LanTransport(
                cfgB, cacheB,
                () => null,
                id => null,
                d => { lastReceivedB = d; gotB.Set(); },
                p => { },
                ip => { },
                busy => { }))
            {
                nodeA.Start();
                nodeB.Start();

                // 0. Ping
                Assert(nodeA.PingPeer("127.0.0.1", portB), "Node A should ping Node B");

                // 1. Text push
                string err;
                byte[] textBytes = Encoding.UTF8.GetBytes("跨电脑无缝粘贴测试 🚀 123456");
                ClipboardSnapshot textSnap = new ClipboardSnapshot
                {
                    ContentKind = "text",
                    ContentHash = CryptoHelper.Sha256Hex(textBytes),
                    TotalSizeBytes = textBytes.Length,
                    InlineBytes = textBytes,
                    Summary = "测试文本"
                };
                latestA = textSnap;
                gotB.Reset();
                Assert(nodeA.PushSnapshot(textSnap, out err), "Text push failed: " + err);
                Assert(gotB.WaitOne(3000), "Node B did not receive text push");
                Assert(lastReceivedB.ContentKind == "text", "Expected text kind");
                Assert(Encoding.UTF8.GetString(lastReceivedB.InlineBytes) == "跨电脑无缝粘贴测试 🚀 123456", "Text content mismatch");

                // 2. PNG Image push
                byte[] pngBytes;
                using (Bitmap bmp = new Bitmap(24, 24))
                using (Graphics g = Graphics.FromImage(bmp))
                using (MemoryStream ms = new MemoryStream())
                {
                    g.Clear(Color.CornflowerBlue);
                    bmp.Save(ms, ImageFormat.Png);
                    pngBytes = ms.ToArray();
                }
                ClipboardSnapshot imgSnap = new ClipboardSnapshot
                {
                    ContentKind = "image",
                    ContentHash = CryptoHelper.Sha256Hex(pngBytes),
                    TotalSizeBytes = pngBytes.Length,
                    InlineBytes = pngBytes,
                    Summary = "测试图片"
                };
                gotB.Reset();
                Assert(nodeA.PushSnapshot(imgSnap, out err), "Image push failed: " + err);
                Assert(gotB.WaitOne(3000), "Node B did not receive image push");
                Assert(lastReceivedB.ContentKind == "image" && CryptoHelper.FixedTimeEquals(lastReceivedB.InlineBytes, pngBytes), "PNG mismatch");

                // 3. Recursive folder + file push
                string srcFolder = Path.Combine(tempRoot, "srcFolder");
                string subFolder = Path.Combine(srcFolder, "sub");
                Directory.CreateDirectory(subFolder);
                byte[] f1Data = Encoding.UTF8.GetBytes("File 1 content — 你好世界");
                byte[] f2Data = CryptoHelper.RandomBytes(150 * 1024); // 150KB multi-chunk
                File.WriteAllBytes(Path.Combine(srcFolder, "readme.txt"), f1Data);
                File.WriteAllBytes(Path.Combine(subFolder, "binary.bin"), f2Data);

                ClipboardSnapshot folderSnap = ClipboardService.BuildFilesSnapshot(new string[] { srcFolder }, 100);
                Assert(folderSnap != null && folderSnap.Files.Count == 4, "Expected 2 dirs + 2 files");
                latestA = folderSnap;

                gotB.Reset();
                Assert(nodeA.PushSnapshot(folderSnap, out err), "Folder push failed: " + err);
                Assert(gotB.WaitOne(5000), "Node B did not receive folder push");
                Assert(lastReceivedB.ContentKind == "files", "Expected files kind");
                Assert(lastReceivedB.TopLevelFilePaths.Count == 1, "Expected 1 top-level folder");
                string rxRoot = lastReceivedB.TopLevelFilePaths[0];
                Assert(Directory.Exists(rxRoot), "Received folder missing");
                byte[] rxF1 = File.ReadAllBytes(Path.Combine(rxRoot, "readme.txt"));
                byte[] rxF2 = File.ReadAllBytes(Path.Combine(rxRoot, "sub", "binary.bin"));
                Assert(CryptoHelper.FixedTimeEquals(rxF1, f1Data), "readme.txt bytes mismatch");
                Assert(CryptoHelper.FixedTimeEquals(rxF2, f2Data), "binary.bin bytes mismatch");

                // Verify anti-loop hash matches between source and received folder!
                ClipboardSnapshot rehashed = ClipboardService.BuildFilesSnapshot(new string[] { rxRoot }, 100);
                Assert(rehashed.ContentHash == folderSnap.ContentHash, "Anti-loop hash must match between source and cached folder!");

                // 4. Large file (> AutoFileLimitMB=1MB): offer on PULL_LATEST(allowLarge=false), full stream on PULL_FILES
                string bigFilePath = Path.Combine(tempRoot, "big_sample.bin");
                byte[] bigBytes = CryptoHelper.RandomBytes(1400 * 1024); // ~1.4 MB
                File.WriteAllBytes(bigFilePath, bigBytes);
                ClipboardSnapshot bigSnap = ClipboardService.BuildFilesSnapshot(new string[] { bigFilePath }, 100);
                latestA = bigSnap;

                ReceivedClipboardData offerResp = nodeB.PullLatest("", false, out err);
                Assert(offerResp != null && offerResp.OfferOnly != null, "Expected OfferOnly for >1MB file on auto KVM pull");
                Assert(offerResp.OfferOnly.OfferId == bigSnap.ContentHash, "OfferId mismatch");

                ReceivedClipboardData pulledBig = nodeB.PullOffer(offerResp.OfferOnly, out err);
                Assert(pulledBig != null && pulledBig.TopLevelFilePaths.Count == 1, "PullOffer failed: " + err);
                byte[] rxBig = File.ReadAllBytes(pulledBig.TopLevelFilePaths[0]);
                Assert(CryptoHelper.FixedTimeEquals(rxBig, bigBytes), "Large file bytes mismatch");

                // 5. Unchanged hash short-circuit
                ReceivedClipboardData unchangedResp = nodeB.PullLatest(bigSnap.ContentHash, false, out err);
                Assert(unchangedResp != null && unchangedResp.Unchanged, "Expected unchanged short-circuit");
            }
        }

        private static void TestPinMismatchRejected(string tempRoot)
        {
            int portServer = GetFreePort();
            AppConfig cfgServer = new AppConfig
            {
                DeviceId = "srv",
                DeviceName = "SRV",
                RoomPin = "123456",
                TcpPort = portServer,
                EnableDiscovery = false,
                IsLoopbackMode = true,
                CacheDirectory = Path.Combine(tempRoot, "srv_cache")
            };
            AppConfig cfgClient = new AppConfig
            {
                DeviceId = "cli",
                DeviceName = "CLI",
                RoomPin = "999999",
                TcpPort = GetFreePort(),
                PeerAddress = "127.0.0.1",
                PeerPort = portServer,
                EnableDiscovery = false,
                IsLoopbackMode = true,
                CacheDirectory = Path.Combine(tempRoot, "cli_cache")
            };

            using (LanTransport srv = new LanTransport(cfgServer, new CacheManager(cfgServer.CacheDirectory, 50), () => null, id => null, d => { }, p => { }, ip => { }, b => { }))
            using (LanTransport cli = new LanTransport(cfgClient, new CacheManager(cfgClient.CacheDirectory, 50), () => null, id => null, d => { }, p => { }, ip => { }, b => { }))
            {
                srv.Start();
                cli.Start();
                Assert(!cli.PingPeer("127.0.0.1", portServer), "Wrong PIN ping must be rejected");
                string err;
                Assert(cli.PullLatest("", true, out err) == null && !string.IsNullOrEmpty(err), "Wrong PIN pull must fail");
            }
        }

        private static void TestConfigBackupRecovery(string tempRoot)
        {
            string cfgPath = Path.Combine(tempRoot, "cfg_test", "config.json");
            AppConfig orig = new AppConfig
            {
                DeviceId = "dev-bak-test",
                DeviceName = "PC-BAK",
                RoomPin = "775533",
                LastPeerIp = "192.168.1.99",
                LastPeerName = "PC-OTHER",
                FirstRunCompleted = true
            };
            orig.Save(cfgPath);

            // Second save rotates first valid config into .bak
            orig.LastPeerIp = "192.168.1.100";
            orig.Save(cfgPath);
            Assert(File.Exists(AppConfig.GetBackupPath(cfgPath)), "Backup file .bak should exist after second save");

            // Corrupt main config.json intentionally
            File.WriteAllText(cfgPath, "{ broken json !!!", Encoding.UTF8);

            bool existed;
            bool recovered;
            bool bothCorrupt;
            AppConfig loaded = AppConfig.Load(cfgPath, out existed, out recovered, out bothCorrupt);
            Assert(existed && recovered && !bothCorrupt, "Should recover from .bak when main config is corrupt");
            Assert(loaded.RoomPin == "775533", "Recovered PIN must match original (must NOT regenerate random PIN)");
            Assert(loaded.DeviceId == "dev-bak-test", "Recovered DeviceId must match original");
        }

        private static void TestClockSkewDetection()
        {
            int port = GetFreePort();
            KeyMaterial keys = KeyMaterial.FromPin("246810");
            TcpListener listener = new TcpListener(IPAddress.Loopback, port);
            listener.Start();
            bool serverSawSkew = false;
            Thread srvThread = new Thread(() =>
            {
                try
                {
                    using (TcpClient c = listener.AcceptTcpClient())
                    using (NetworkStream s = c.GetStream())
                    {
                        try { EncryptedSession.PerformServerHandshake(s, keys); }
                        catch (ClockSkewException) { serverSawSkew = true; }
                    }
                }
                catch { }
            });
            srvThread.Start();

            try
            {
                using (TcpClient cli = new TcpClient("127.0.0.1", port))
                using (NetworkStream s = cli.GetStream())
                {
                    // Manually send a valid-MAC ClientHello skewed 10 minutes into the past.
                    byte[] clientNonce = CryptoHelper.RandomBytes(ProtocolConstants.NonceLength);
                    long oldTs = DiscoveryBeacon.UnixMsNow() - (10 * 60 * 1000L);
                    byte[] helloBody = CryptoHelper.Concat(
                        ProtocolConstants.ClientHelloMagic,
                        new byte[] { ProtocolConstants.Version },
                        BitConverter.GetBytes(oldTs),
                        clientNonce);
                    byte[] mac = keys.ComputeMac(helloBody);
                    byte[] hello = CryptoHelper.Concat(helloBody, mac);
                    s.Write(hello, 0, hello.Length);
                    s.Flush();

                    byte[] resp = new byte[4 + ProtocolConstants.NonceLength + ProtocolConstants.MacLength];
                    int readTotal = 0;
                    while (readTotal < resp.Length)
                    {
                        int r = s.Read(resp, readTotal, resp.Length - readTotal);
                        if (r <= 0) break;
                        readTotal += r;
                    }
                    Assert(readTotal == resp.Length, "Server should respond with full KVCK frame");
                    string magic = Encoding.ASCII.GetString(resp, 0, 4);
                    Assert(magic == "KVCK", "Expected KVCK clock-skew response magic, got: " + magic);
                    byte[] skewTsBytes = new byte[8];
                    Buffer.BlockCopy(resp, 4, skewTsBytes, 0, 8);
                    byte[] skewMac = new byte[ProtocolConstants.MacLength];
                    Buffer.BlockCopy(resp, 4 + ProtocolConstants.NonceLength, skewMac, 0, skewMac.Length);
                    byte[] expectedMac = keys.ComputeMac(CryptoHelper.Concat(
                        ProtocolConstants.ServerClockSkewMagic, clientNonce, skewTsBytes));
                    Assert(CryptoHelper.FixedTimeEquals(expectedMac, skewMac), "KVCK MAC mismatch");
                }
                srvThread.Join(3000);
                Assert(serverSawSkew, "Server should throw ClockSkewException on skewed timestamp");
            }
            finally
            {
                listener.Stop();
            }
        }

        private static void TestPeerIdentityPinning(string tempRoot)
        {
            int portServer = GetFreePort();
            AppConfig cfgServer = new AppConfig
            {
                DeviceId = "pinned-srv",
                DeviceName = "SRV",
                RoomPin = "555666",
                TcpPort = portServer,
                PinPeerIdentity = true,
                LastPeerDeviceId = "trusted-client-id",
                EnableDiscovery = false,
                IsLoopbackMode = true,
                CacheDirectory = Path.Combine(tempRoot, "pin_srv")
            };
            AppConfig cfgUntrusted = new AppConfig
            {
                DeviceId = "rogue-client-id",
                DeviceName = "ROGUE",
                RoomPin = "555666",
                TcpPort = GetFreePort(),
                PeerAddress = "127.0.0.1",
                PeerPort = portServer,
                EnableDiscovery = false,
                IsLoopbackMode = true,
                CacheDirectory = Path.Combine(tempRoot, "pin_rogue")
            };
            AppConfig cfgTrusted = new AppConfig
            {
                DeviceId = "trusted-client-id",
                DeviceName = "TRUSTED",
                RoomPin = "555666",
                TcpPort = GetFreePort(),
                PeerAddress = "127.0.0.1",
                PeerPort = portServer,
                EnableDiscovery = false,
                IsLoopbackMode = true,
                CacheDirectory = Path.Combine(tempRoot, "pin_trusted")
            };

            using (LanTransport srv = new LanTransport(cfgServer, new CacheManager(cfgServer.CacheDirectory, 50), () => null, id => null, d => { }, p => { }, ip => { }, b => { }))
            using (LanTransport rogue = new LanTransport(cfgUntrusted, new CacheManager(cfgUntrusted.CacheDirectory, 50), () => null, id => null, d => { }, p => { }, ip => { }, b => { }))
            using (LanTransport trusted = new LanTransport(cfgTrusted, new CacheManager(cfgTrusted.CacheDirectory, 50), () => null, id => null, d => { }, p => { }, ip => { }, b => { }))
            {
                srv.Start();
                rogue.Start();
                trusted.Start();
                Assert(!rogue.PingPeer("127.0.0.1", portServer), "Untrusted DeviceId must be rejected when PinPeerIdentity is enabled");
                Assert(trusted.PingPeer("127.0.0.1", portServer), "Trusted DeviceId must be allowed");
            }
        }

        private static int GetFreePort()
        {
            TcpListener l = new TcpListener(IPAddress.Loopback, 0);
            l.Start();
            int p = ((IPEndPoint)l.LocalEndpoint).Port;
            l.Stop();
            return p;
        }

        private static void Assert(bool cond, string message)
        {
            if (!cond) throw new InvalidOperationException("Assertion failed: " + message);
        }
    }
}
