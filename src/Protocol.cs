using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Web.Script.Serialization;

namespace KvmClip
{
    public static class ProtocolConstants
    {
        public static readonly byte[] ClientHelloMagic = Encoding.ASCII.GetBytes("KVC1");
        public static readonly byte[] ServerHelloMagic = Encoding.ASCII.GetBytes("KVS1");
        public static readonly byte[] ServerClockSkewMagic = Encoding.ASCII.GetBytes("KVCK");
        public const byte Version = 1;
        public const int NonceLength = 16;
        public const int IvLength = 16;
        public const int MacLength = 32;
        public const int ChunkSize = 64 * 1024;
        public const int MaxFrameCipherLength = 4 * 1024 * 1024;
        public const long MaxClockSkewMs = 5 * 60 * 1000L;
        public const string DiscoveryPrefix = "KVMCLIP1|";
    }

    public static class FrameKind
    {
        public const byte JsonCommand = 1;
        public const byte DataChunk = 2;
        public const byte DataEnd = 3;
    }

    public sealed class ProtocolMessage
    {
        public string Type { get; set; }
        public string Status { get; set; }
        public string Message { get; set; }
        public string DeviceId { get; set; }
        public string DeviceName { get; set; }
        public string ContentKind { get; set; } // "text", "image", "files", "none"
        public string ContentHash { get; set; }
        public string OfferId { get; set; }
        public long Sequence { get; set; }
        public long TimestampUtcMs { get; set; }
        public long PayloadSize { get; set; }
        public bool IsOfferOnly { get; set; }
        public bool AllowLargeFiles { get; set; }
        public string LastKnownHash { get; set; }
        public string Summary { get; set; }
        public List<FileEntryInfo> Files { get; set; }

        public ProtocolMessage()
        {
            Files = new List<FileEntryInfo>();
        }

        public static string Serialize(ProtocolMessage msg)
        {
            JavaScriptSerializer ser = new JavaScriptSerializer();
            ser.MaxJsonLength = 16 * 1024 * 1024;
            return ser.Serialize(msg);
        }

        public static ProtocolMessage Deserialize(string json)
        {
            JavaScriptSerializer ser = new JavaScriptSerializer();
            ser.MaxJsonLength = 16 * 1024 * 1024;
            ProtocolMessage msg = ser.Deserialize<ProtocolMessage>(json);
            if (msg != null && msg.Files == null)
                msg.Files = new List<FileEntryInfo>();
            return msg;
        }
    }

    public sealed class FileEntryInfo
    {
        public string RelPath { get; set; }
        public long Size { get; set; }
        public bool IsDir { get; set; }
        public long LastWriteUtcTicks { get; set; }
        public string TopLevelName { get; set; }
    }

    public sealed class DiscoveryBeacon
    {
        public string DeviceId { get; set; }
        public string DeviceName { get; set; }
        public int TcpPort { get; set; }
        public long TimestampUtcMs { get; set; }
        public string Nonce { get; set; }
        public string Mac { get; set; }

        public byte[] EncodeSigned(KeyMaterial keys)
        {
            TimestampUtcMs = UnixMsNow();
            Nonce = CryptoHelper.ToHex(CryptoHelper.RandomBytes(8));
            string body = string.Format("{0}|{1}|{2}|{3}|{4}",
                DeviceId ?? "", SanitizeName(DeviceName), TcpPort, TimestampUtcMs, Nonce);
            Mac = CryptoHelper.ToHex(keys.ComputeMac(Encoding.UTF8.GetBytes(ProtocolConstants.DiscoveryPrefix + body)));
            return Encoding.UTF8.GetBytes(ProtocolConstants.DiscoveryPrefix + body + "|" + Mac);
        }

        public static bool TryDecode(byte[] data, KeyMaterial keys, out DiscoveryBeacon beacon, out bool isKvmClipPacket, out bool pinMatched)
        {
            beacon = null;
            isKvmClipPacket = false;
            pinMatched = false;

            if (data == null || data.Length == 0 || data.Length > 1024)
                return false;

            string text = Encoding.UTF8.GetString(data);
            if (!text.StartsWith(ProtocolConstants.DiscoveryPrefix, StringComparison.Ordinal))
                return false;

            isKvmClipPacket = true;
            string payload = text.Substring(ProtocolConstants.DiscoveryPrefix.Length);
            string[] parts = payload.Split('|');
            if (parts.Length != 6)
                return false;

            int port;
            long ts;
            if (!int.TryParse(parts[2], out port) || port < 1 || port > 65535)
                return false;
            if (!long.TryParse(parts[3], out ts))
                return false;

            string body = string.Format("{0}|{1}|{2}|{3}|{4}", parts[0], parts[1], parts[2], parts[3], parts[4]);
            byte[] expectedMac = keys.ComputeMac(Encoding.UTF8.GetBytes(ProtocolConstants.DiscoveryPrefix + body));
            byte[] actualMac;
            if (!TryFromHex(parts[5], out actualMac))
                return false;

            if (!CryptoHelper.FixedTimeEquals(expectedMac, actualMac))
                return false;

            pinMatched = true;
            if (Math.Abs(UnixMsNow() - ts) > ProtocolConstants.MaxClockSkewMs)
                return false;

            beacon = new DiscoveryBeacon
            {
                DeviceId = parts[0],
                DeviceName = parts[1],
                TcpPort = port,
                TimestampUtcMs = ts,
                Nonce = parts[4],
                Mac = parts[5]
            };
            return true;
        }

        public static long UnixMsNow()
        {
            DateTime epoch = new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc);
            return (long)(DateTime.UtcNow - epoch).TotalMilliseconds;
        }

        private static string SanitizeName(string name)
        {
            if (string.IsNullOrEmpty(name)) return "WindowsPC";
            return name.Replace("|", "_").Replace("\r", "").Replace("\n", "");
        }

        private static bool TryFromHex(string hex, out byte[] bytes)
        {
            bytes = null;
            if (string.IsNullOrEmpty(hex) || hex.Length % 2 != 0)
                return false;
            bytes = new byte[hex.Length / 2];
            for (int i = 0; i < bytes.Length; i++)
            {
                int hi = HexVal(hex[i * 2]);
                int lo = HexVal(hex[i * 2 + 1]);
                if (hi < 0 || lo < 0) return false;
                bytes[i] = (byte)((hi << 4) | lo);
            }
            return true;
        }

        private static int HexVal(char c)
        {
            if (c >= '0' && c <= '9') return c - '0';
            if (c >= 'a' && c <= 'f') return c - 'a' + 10;
            if (c >= 'A' && c <= 'F') return c - 'A' + 10;
            return -1;
        }
    }

    public sealed class EncryptedSession
    {
        private readonly Stream _stream;
        private readonly byte[] _encKey;
        private readonly byte[] _macKey;
        private int _sendSeq;
        private int _recvSeq;

        private EncryptedSession(Stream stream, byte[] encKey, byte[] macKey)
        {
            _stream = stream;
            _encKey = encKey;
            _macKey = macKey;
        }

        public static EncryptedSession PerformClientHandshake(Stream stream, KeyMaterial keys)
        {
            byte[] clientNonce = CryptoHelper.RandomBytes(ProtocolConstants.NonceLength);
            byte[] tsBytes = BitConverter.GetBytes(DiscoveryBeacon.UnixMsNow());
            byte[] helloBody = CryptoHelper.Concat(
                ProtocolConstants.ClientHelloMagic,
                new byte[] { ProtocolConstants.Version },
                tsBytes,
                clientNonce);
            byte[] mac = keys.ComputeMac(helloBody);
            byte[] hello = CryptoHelper.Concat(helloBody, mac);
            stream.Write(hello, 0, hello.Length);
            stream.Flush();

            byte[] resp = ReadExact(stream, 4 + ProtocolConstants.NonceLength + ProtocolConstants.MacLength);
            bool isClockSkew = true;
            for (int i = 0; i < 4; i++)
            {
                if (resp[i] != ProtocolConstants.ServerClockSkewMagic[i])
                {
                    isClockSkew = false;
                    break;
                }
            }
            if (isClockSkew)
            {
                byte[] skewTsBytes = new byte[8];
                Buffer.BlockCopy(resp, 4, skewTsBytes, 0, 8);
                long peerTs = BitConverter.ToInt64(skewTsBytes, 0);
                byte[] skewMac = new byte[ProtocolConstants.MacLength];
                Buffer.BlockCopy(resp, 4 + ProtocolConstants.NonceLength, skewMac, 0, skewMac.Length);
                byte[] expectedSkewMac = keys.ComputeMac(CryptoHelper.Concat(
                    ProtocolConstants.ServerClockSkewMagic, clientNonce, skewTsBytes));
                if (CryptoHelper.FixedTimeEquals(expectedSkewMac, skewMac))
                {
                    long diffSec = (long)Math.Round(Math.Abs(DiscoveryBeacon.UnixMsNow() - peerTs) / 1000.0);
                    throw new ClockSkewException("两台电脑系统时间偏差约 " + diffSec + " 秒（超过 5 分钟上限），请校准系统时间。", diffSec);
                }
            }

            for (int i = 0; i < 4; i++)
            {
                if (resp[i] != ProtocolConstants.ServerHelloMagic[i])
                    throw new InvalidDataException("对端握手响应无效。");
            }
            byte[] serverNonce = new byte[ProtocolConstants.NonceLength];
            Buffer.BlockCopy(resp, 4, serverNonce, 0, serverNonce.Length);
            byte[] serverMac = new byte[ProtocolConstants.MacLength];
            Buffer.BlockCopy(resp, 4 + serverNonce.Length, serverMac, 0, serverMac.Length);

            byte[] expected = keys.ComputeMac(CryptoHelper.Concat(
                ProtocolConstants.ServerHelloMagic, clientNonce, serverNonce));
            if (!CryptoHelper.FixedTimeEquals(expected, serverMac))
                throw new UnauthorizedAccessException("配对码校验失败，请检查两台电脑配对码是否一致。");

            return new EncryptedSession(
                stream,
                keys.DeriveSessionEncKey(clientNonce, serverNonce),
                keys.DeriveSessionMacKey(clientNonce, serverNonce));
        }

        public static EncryptedSession PerformServerHandshake(Stream stream, KeyMaterial keys)
        {
            byte[] hello = ReadExact(stream, 4 + 1 + 8 + ProtocolConstants.NonceLength + ProtocolConstants.MacLength);
            for (int i = 0; i < 4; i++)
            {
                if (hello[i] != ProtocolConstants.ClientHelloMagic[i])
                    throw new InvalidDataException("无效的连接魔数。");
            }
            byte version = hello[4];
            if (version != ProtocolConstants.Version)
                throw new InvalidDataException("协议版本不兼容。");

            long ts = BitConverter.ToInt64(hello, 5);
            byte[] clientNonce = new byte[ProtocolConstants.NonceLength];
            Buffer.BlockCopy(hello, 13, clientNonce, 0, clientNonce.Length);

            int bodyLen = 4 + 1 + 8 + ProtocolConstants.NonceLength;
            byte[] helloBody = new byte[bodyLen];
            Buffer.BlockCopy(hello, 0, helloBody, 0, bodyLen);
            byte[] clientMac = new byte[ProtocolConstants.MacLength];
            Buffer.BlockCopy(hello, bodyLen, clientMac, 0, clientMac.Length);

            byte[] expectedMac = keys.ComputeMac(helloBody);
            if (!CryptoHelper.FixedTimeEquals(expectedMac, clientMac))
                throw new UnauthorizedAccessException("配对码校验失败。");

            long serverNowMs = DiscoveryBeacon.UnixMsNow();
            if (Math.Abs(serverNowMs - ts) > ProtocolConstants.MaxClockSkewMs)
            {
                byte[] tsBytes = BitConverter.GetBytes(serverNowMs);
                byte[] pad = new byte[ProtocolConstants.NonceLength - 8];
                byte[] skewMac = keys.ComputeMac(CryptoHelper.Concat(
                    ProtocolConstants.ServerClockSkewMagic, clientNonce, tsBytes));
                byte[] skewResp = CryptoHelper.Concat(ProtocolConstants.ServerClockSkewMagic, tsBytes, pad, skewMac);
                stream.Write(skewResp, 0, skewResp.Length);
                stream.Flush();
                long diffSec = (long)Math.Round(Math.Abs(serverNowMs - ts) / 1000.0);
                throw new ClockSkewException("设备时钟偏差约 " + diffSec + " 秒（超过 5 分钟），已拒绝连接。", diffSec);
            }

            byte[] serverNonce = CryptoHelper.RandomBytes(ProtocolConstants.NonceLength);
            byte[] serverMac = keys.ComputeMac(CryptoHelper.Concat(
                ProtocolConstants.ServerHelloMagic, clientNonce, serverNonce));
            byte[] resp = CryptoHelper.Concat(ProtocolConstants.ServerHelloMagic, serverNonce, serverMac);
            stream.Write(resp, 0, resp.Length);
            stream.Flush();

            return new EncryptedSession(
                stream,
                keys.DeriveSessionEncKey(clientNonce, serverNonce),
                keys.DeriveSessionMacKey(clientNonce, serverNonce));
        }

        public void SendJson(ProtocolMessage msg)
        {
            byte[] jsonBytes = Encoding.UTF8.GetBytes(ProtocolMessage.Serialize(msg));
            SendFrame(FrameKind.JsonCommand, jsonBytes, 0, jsonBytes.Length);
        }

        public ProtocolMessage ReceiveJson()
        {
            byte kind;
            byte[] data = ReceiveFrame(out kind);
            if (kind != FrameKind.JsonCommand)
                throw new InvalidDataException("预期 JSON 控制帧，但收到类型: " + kind);
            return ProtocolMessage.Deserialize(Encoding.UTF8.GetString(data));
        }

        public void SendBinaryBytes(byte[] data)
        {
            int offset = 0;
            int total = data == null ? 0 : data.Length;
            while (offset < total)
            {
                int count = Math.Min(ProtocolConstants.ChunkSize, total - offset);
                SendFrame(FrameKind.DataChunk, data, offset, count);
                offset += count;
            }
            SendFrame(FrameKind.DataEnd, new byte[0], 0, 0);
        }

        public byte[] ReceiveBinaryBytes(long expectedSize)
        {
            if (expectedSize < 0 || expectedSize > 200L * 1024 * 1024)
                throw new InvalidDataException("数据大小超出允许范围: " + expectedSize);
            using (MemoryStream ms = new MemoryStream((int)Math.Min(expectedSize, 1024 * 1024)))
            {
                long received = 0;
                while (true)
                {
                    byte kind;
                    byte[] data = ReceiveFrame(out kind);
                    if (kind == FrameKind.DataEnd)
                        break;
                    if (kind != FrameKind.DataChunk)
                        throw new InvalidDataException("预期数据块帧，但收到类型: " + kind);
                    received += data.Length;
                    if (received > expectedSize)
                        throw new InvalidDataException("收到的数据超出声明长度。");
                    ms.Write(data, 0, data.Length);
                }
                if (received != expectedSize)
                    throw new InvalidDataException("数据接收不完整。");
                return ms.ToArray();
            }
        }

        public void SendStream(Stream source, long length, Action<long> onProgress)
        {
            byte[] buf = new byte[ProtocolConstants.ChunkSize];
            long remaining = length;
            long sent = 0;
            while (remaining > 0)
            {
                int toRead = (int)Math.Min(buf.Length, remaining);
                int read = source.Read(buf, 0, toRead);
                if (read <= 0)
                    throw new IOException("读取源文件提前结束。");
                SendFrame(FrameKind.DataChunk, buf, 0, read);
                remaining -= read;
                sent += read;
                if (onProgress != null) onProgress(sent);
            }
            SendFrame(FrameKind.DataEnd, new byte[0], 0, 0);
        }

        public void ReceiveStream(Stream target, long expectedLength, Action<long> onProgress)
        {
            long received = 0;
            while (true)
            {
                byte kind;
                byte[] chunk = ReceiveFrame(out kind);
                if (kind == FrameKind.DataEnd)
                    break;
                if (kind != FrameKind.DataChunk)
                    throw new InvalidDataException("预期数据块帧，但收到类型: " + kind);
                received += chunk.Length;
                if (received > expectedLength)
                    throw new InvalidDataException("接收到的文件数据超出声明长度。");
                if (chunk.Length > 0)
                    target.Write(chunk, 0, chunk.Length);
                if (onProgress != null) onProgress(received);
            }
            if (received != expectedLength)
                throw new InvalidDataException("文件接收不完整，预期 " + expectedLength + " 字节，实收 " + received + " 字节。");
        }

        public void SendFrame(byte kind, byte[] payload, int offset, int count)
        {
            byte[] plain = new byte[1 + count];
            plain[0] = kind;
            if (count > 0)
                Buffer.BlockCopy(payload, offset, plain, 1, count);

            int seq = _sendSeq++;
            byte[] seqBytes = BitConverter.GetBytes(seq);
            byte[] iv = CryptoHelper.RandomBytes(ProtocolConstants.IvLength);
            byte[] cipher = CryptoHelper.EncryptAesCbc(_encKey, iv, plain);
            if (cipher.Length > ProtocolConstants.MaxFrameCipherLength)
                throw new InvalidDataException("单帧密文超出最大限制。");

            byte[] lenBytes = BitConverter.GetBytes(cipher.Length);
            byte[] headerAndCipher = CryptoHelper.Concat(seqBytes, lenBytes, iv, cipher);
            byte[] mac = CryptoHelper.HmacSha256(_macKey, headerAndCipher);

            _stream.Write(headerAndCipher, 0, headerAndCipher.Length);
            _stream.Write(mac, 0, mac.Length);
            _stream.Flush();
        }

        public byte[] ReceiveFrame(out byte kind)
        {
            byte[] meta = ReadExact(_stream, 4 + 4 + ProtocolConstants.IvLength);
            int seq = BitConverter.ToInt32(meta, 0);
            int cipherLen = BitConverter.ToInt32(meta, 4);

            if (seq != _recvSeq)
                throw new InvalidDataException("帧序号异常，可能存在重放或丢包。");
            _recvSeq++;

            if (cipherLen <= 0 || cipherLen > ProtocolConstants.MaxFrameCipherLength)
                throw new InvalidDataException("帧长度非法: " + cipherLen);

            byte[] iv = new byte[ProtocolConstants.IvLength];
            Buffer.BlockCopy(meta, 8, iv, 0, iv.Length);

            byte[] cipher = ReadExact(_stream, cipherLen);
            byte[] mac = ReadExact(_stream, ProtocolConstants.MacLength);

            byte[] expectedMac = CryptoHelper.HmacSha256(_macKey, CryptoHelper.Concat(meta, cipher));
            if (!CryptoHelper.FixedTimeEquals(expectedMac, mac))
                throw new UnauthorizedAccessException("数据完整性校验失败（MAC 不匹配）。");

            byte[] plain = CryptoHelper.DecryptAesCbc(_encKey, iv, cipher);
            if (plain.Length < 1)
                throw new InvalidDataException("解密后的帧为空。");

            kind = plain[0];
            byte[] payload = new byte[plain.Length - 1];
            if (payload.Length > 0)
                Buffer.BlockCopy(plain, 1, payload, 0, payload.Length);
            return payload;
        }

        private static byte[] ReadExact(Stream stream, int count)
        {
            byte[] buf = new byte[count];
            int offset = 0;
            while (offset < count)
            {
                int read = stream.Read(buf, offset, count - offset);
                if (read <= 0)
                    throw new EndOfStreamException("连接已断开。");
                offset += read;
            }
            return buf;
        }
    }

    public sealed class ClockSkewException : UnauthorizedAccessException
    {
        public long SkewSeconds { get; private set; }

        public ClockSkewException(string message, long skewSeconds) : base(message)
        {
            SkewSeconds = skewSeconds;
        }
    }
}
