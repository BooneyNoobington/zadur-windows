using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using Xunit;
using Zadur.Core.Crypto;
using Zadur.Core.Model;
using Zadur.Core.Platform;
using Zadur.Core.Zip;

namespace Zadur.Core.Tests;

public sealed class CryptoAndZipTests
{
    [Fact]
    public void Ed25519_MatchesRfc8032TestVector1()
    {
        // RFC 8032 §7.1 TEST 1 (empty message)
        var seed = Convert.FromHexString("9d61b19deffd5a60ba844af492ec2cc44449c5697b326919703bac031cae7f60");
        var expectedPub = Convert.FromHexString("d75a980182b10ab7d54bfed3c964073a0ee172f3daa62325af021a68f707511a");
        var expectedSig = Convert.FromHexString(
            "e5564300c360ac729086e2cc806e828a84877f1eb8e5d974d873e06522490155" +
            "5fb8821590a33bacc61e39701cf9b46bd25bf5f0595bbe24655141438e7a100b");

        var actualPub = Ed25519.PublicKeyFromSeed(seed);
        Assert.Equal(expectedPub, actualPub);

        var actualSig = Ed25519.Sign(seed, ReadOnlySpan<byte>.Empty);
        Assert.Equal(expectedSig, actualSig);

        Assert.True(Ed25519.Verify(actualPub, ReadOnlySpan<byte>.Empty, actualSig));
        Assert.False(Ed25519.Verify(actualPub, "tampered"u8, actualSig));
    }

    [Fact]
    public void SshSignature_SignAndVerify_AndInteroperatesWithWindowsSshKeygen()
    {
        var seed = RandomNumberGenerator.GetBytes(32);
        var payload = Encoding.UTF8.GetBytes("Zadur Nachweis Test\n");
        var armored = SshSignature.SignEd25519(seed, payload, DetachedSignature.Namespace);

        var parsed = SshSignature.Parse(armored);
        Assert.NotNull(parsed);
        Assert.True(parsed!.Verify(payload, DetachedSignature.Namespace));
        Assert.False(parsed.Verify(payload, "wrong-namespace"));
        Assert.False(parsed.Verify("other"u8.ToArray(), DetachedSignature.Namespace));

        // Real Windows ssh-keygen interoperability check
        if (Tools.SshKeygenExecutable is { } keygen)
        {
            var tempDir = Path.Combine(Path.GetTempPath(), $"zadur-sshsig-test-{Guid.NewGuid():N}");
            Directory.CreateDirectory(tempDir);
            try
            {
                var keyFile = Path.Combine(tempDir, "id_ed25519");
                var gen = Tools.Run(keygen, ["-q", "-t", "ed25519", "-N", "", "-f", keyFile]);
                Assert.Equal(0, gen.ExitCode);

                var dataFile = Path.Combine(tempDir, "beleg.txt");
                File.WriteAllBytes(dataFile, payload);
                var sign = Tools.Run(keygen, ["-Y", "sign", "-n", DetachedSignature.Namespace, "-f", keyFile, dataFile]);
                Assert.Equal(0, sign.ExitCode);

                var sigText = File.ReadAllText(dataFile + ".sig", Encoding.UTF8);
                var pubKey = SshPublicKey.Parse(File.ReadAllText(keyFile + ".pub", Encoding.UTF8));
                Assert.NotNull(pubKey);

                var info = SignatureInfo.Verify(sigText, payload, [pubKey!]);
                // Namespace is stet-nachweis (not "git"), so Verify directly with namespace:
                var parsedReal = SshSignature.Parse(sigText);
                Assert.NotNull(parsedReal);
                Assert.True(parsedReal!.Verify(payload, DetachedSignature.Namespace));
                Assert.Equal(pubKey!.Fingerprint, parsedReal.Key.Fingerprint);
            }
            finally
            {
                try { Directory.Delete(tempDir, recursive: true); } catch { }
            }
        }
    }

    [Fact]
    public void DerUtil_ParsesIndefiniteLengthBer_AndRoundTripsSequences()
    {
        var encoded = DerUtil.Sequence(
            DerUtil.Integer(1),
            DerUtil.Oid(CmsSignature.OidSha256),
            DerUtil.OctetString([1, 2, 3, 4]),
            DerUtil.Boolean(true));

        var parsed = DerUtil.Parse(encoded);
        var kids = parsed.Children();
        Assert.Equal(4, kids.Count);
        Assert.Equal(1, DerUtil.IntegerValue(kids[0]));
        Assert.Equal(CmsSignature.OidSha256, DerUtil.OidString(kids[1].Content));
        Assert.Equal([1, 2, 3, 4], kids[2].Content);

        // BER indefinite length SEQUENCE { INTEGER 7 } EOC
        byte[] ber = [0x30, 0x80, 0x02, 0x01, 0x07, 0x00, 0x00];
        var berNode = DerUtil.Parse(ber);
        Assert.Single(berNode.Children());
        Assert.Equal(7, DerUtil.IntegerValue(berNode.Children()[0]));
    }

    [Fact]
    public void ZipCheck_RejectsTraversalAndUnsafePaths()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"zadur-zip-test-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            var badZip = Path.Combine(tempDir, "evil.zip");
            using (var fs = File.Create(badZip))
            using (var za = new ZipArchive(fs, ZipArchiveMode.Create))
            {
                var entry = za.CreateEntry("../escape.txt");
                using var sw = new StreamWriter(entry.Open());
                sw.Write("nope");
            }

            Assert.Throws<ZipCheckException>(() => ZipCheck.Check(badZip));
        }
        finally
        {
            try { Directory.Delete(tempDir, recursive: true); } catch { }
        }
    }

    [Fact]
    public void ServerEndpoint_RejectsWindowsDrivePaths_AndParsesUrlsAndScp()
    {
        Assert.Null(ServerEndpoint.Parse(@"C:\Users\notmy\book.git"));
        Assert.Null(ServerEndpoint.Parse("C:/Users/notmy/book.git"));

        var scp = ServerEndpoint.Parse("git@example.org:author/book.git");
        Assert.NotNull(scp);
        Assert.Equal(ServerProtocol.Ssh, scp!.Protocol);
        Assert.Equal("example.org", scp.Host);
        Assert.Equal("git", scp.User);
        Assert.Equal("author/book.git", scp.Path);

        var https = ServerEndpoint.Parse("https://gitea.example.org:8443/author/book.git");
        Assert.NotNull(https);
        Assert.Equal(ServerProtocol.Https, https!.Protocol);
        Assert.Equal(8443, https.Port);
        Assert.Equal("https://anna@gitea.example.org:8443/author/book.git", https.AddressWithUser("anna"));
    }

    [Fact]
    public void CoverFile_ReadsPngDimensions_AndStripsJpegGpsLosslessly()
    {
        // Minimal valid PNG header with width=1200, height=1800
        byte[] png =
        [
            0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A,
            0x00, 0x00, 0x00, 0x0D, 0x49, 0x48, 0x44, 0x52,
            0x00, 0x00, 0x04, 0xB0, // 1200
            0x00, 0x00, 0x07, 0x08, // 1800
        ];
        var size = CoverFile.GetPixelSize(png);
        Assert.Equal((1200, 1800), size);

        // Minimal synthetic JPEG with Exif APP1 containing GPS tag 0x8825
        var jpegWithGps = BuildSyntheticJpegWithGps();
        var stripped = CoverFile.WithoutLocation(jpegWithGps);
        Assert.NotNull(stripped);
        // Second call returns null because GPS tag is completely gone
        Assert.Null(CoverFile.WithoutLocation(stripped!));
    }

    private static byte[] BuildSyntheticJpegWithGps()
    {
        // Little-endian TIFF: header(8) + IFD0 with 1 entry (tag 0x8825) + nextIFD(4)
        byte[] tiff =
        [
            (byte)'I', (byte)'I', 0x2A, 0x00, 0x08, 0x00, 0x00, 0x00,
            0x01, 0x00, // 1 IFD entry
            0x25, 0x88, 0x04, 0x00, 0x01, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, // GPSInfo tag 0x8825
            0x00, 0x00, 0x00, 0x00 // next IFD
        ];
        var segLen = (ushort)(2 + 6 + tiff.Length);
        var ms = new MemoryStream();
        ms.Write([0xFF, 0xD8, 0xFF, 0xE1, (byte)(segLen >> 8), (byte)(segLen & 0xFF)]);
        ms.Write("Exif\0\0"u8);
        ms.Write(tiff);
        ms.Write([0xFF, 0xD9]);
        return ms.ToArray();
    }
}
