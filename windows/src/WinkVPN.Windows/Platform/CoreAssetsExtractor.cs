using System.IO;
using System.IO.Compression;
using System.Reflection;
using System.Security.Cryptography;

namespace WinkVPN.Windows.Platform;

public static class CoreAssetsExtractor
{
    public static (string SingBoxPath, string? Warning) EnsureCore(string dataDir)
    {
        var binDir = Path.Combine(dataDir, "bin");
        Directory.CreateDirectory(binDir);

        var singBoxTarget = Path.Combine(binDir, "sing-box.exe");
        var wintunTarget = Path.Combine(binDir, "wintun.dll");

        var asm = Assembly.GetExecutingAssembly();
        using var sbStream = asm.GetManifestResourceStream("WinkVPN.Assets.sing-box.exe.gz");
        using var wtStream = asm.GetManifestResourceStream("WinkVPN.Assets.wintun.dll.gz");

        if (sbStream is not null && wtStream is not null)
        {
            ExtractGzipIfNeeded(sbStream, singBoxTarget);
            ExtractGzipIfNeeded(wtStream, wintunTarget);
            return (singBoxTarget, null);
        }

        // Dev fallback: look next to exe or in already extracted binDir
        if (File.Exists(singBoxTarget))
            return (singBoxTarget, null);

        var besideExe = Path.Combine(AppContext.BaseDirectory, "sing-box.exe");
        if (File.Exists(besideExe))
            return (besideExe, null);

        return ("", "未找到内嵌的 sing-box.exe，请使用正式发布构建或将 sing-box.exe 放入程序目录");
    }

    private static void ExtractGzipIfNeeded(Stream gzStream, string targetPath)
    {
        // Stream-hash directly from the embedded resource stream (zero LOH MemoryStream/byte[] copies)
        var expectedHash = Convert.ToHexString(SHA256.HashData(gzStream)).ToLowerInvariant();
        var stampPath = targetPath + ".sha256";

        if (File.Exists(stampPath) && File.ReadAllText(stampPath).Trim() == expectedHash
            && File.Exists(targetPath) && new FileInfo(targetPath).Length > 0)
            return;

        gzStream.Position = 0;
        var tmp = $"{targetPath}.{Environment.ProcessId}.tmp";
        try
        {
            using (var gz = new GZipStream(gzStream, CompressionMode.Decompress, leaveOpen: true))
            using (var dst = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None, bufferSize: 65536))
            {
                gz.CopyTo(dst, bufferSize: 65536);
            }

            File.Move(tmp, targetPath, overwrite: true);
            File.WriteAllText(stampPath, expectedHash);
        }
        finally
        {
            try { if (File.Exists(tmp)) File.Delete(tmp); } catch { }
        }
    }
}
