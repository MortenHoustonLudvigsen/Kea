using System.IO;
using System.IO.Compression;

namespace Kea.Services;

/// <summary>
/// Unpacks a local ZIP or CRX the user already has. This does not download
/// packages from the Chrome Web Store.
/// </summary>
internal static class ExtensionPackage
{
    public static string UnpackTo(string packagePath, string destinationDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(packagePath);
        ArgumentException.ThrowIfNullOrWhiteSpace(destinationDirectory);

        var fullPath = Path.GetFullPath(packagePath);
        if (!File.Exists(fullPath))
        {
            throw new InvalidOperationException("The selected ZIP or CRX file was not found.");
        }

        Directory.CreateDirectory(destinationDirectory);

        if (IsZipFile(fullPath))
        {
            ExtractZip(fullPath, destinationDirectory);
        }
        else if (IsCrxFile(fullPath))
        {
            ExtractCrx(fullPath, destinationDirectory);
        }
        else
        {
            throw new InvalidOperationException("Choose a ZIP or CRX extension package.");
        }

        return FindManifestRoot(destinationDirectory);
    }

    public static string FindManifestRoot(string extractDirectory)
    {
        var root = Path.GetFullPath(extractDirectory);
        if (File.Exists(Path.Combine(root, "manifest.json")))
        {
            return root;
        }

        var nested = Directory.GetDirectories(root)
            .Where(directory =>
            {
                var name = Path.GetFileName(directory);
                return !name.Equals("__MACOSX", StringComparison.OrdinalIgnoreCase) &&
                       File.Exists(Path.Combine(directory, "manifest.json"));
            })
            .ToList();

        if (nested.Count == 1)
        {
            return nested[0];
        }

        throw new InvalidOperationException("The selected ZIP or CRX does not contain manifest.json.");
    }

    private static bool IsZipFile(string path)
    {
        using var stream = File.OpenRead(path);
        Span<byte> magic = stackalloc byte[2];
        return stream.Read(magic) == 2 && magic[0] == (byte)'P' && magic[1] == (byte)'K';
    }

    private static bool IsCrxFile(string path)
    {
        using var stream = File.OpenRead(path);
        Span<byte> magic = stackalloc byte[4];
        return stream.Read(magic) == 4 &&
               magic[0] == (byte)'C' &&
               magic[1] == (byte)'r' &&
               magic[2] == (byte)'2' &&
               magic[3] == (byte)'4';
    }

    private static void ExtractZip(string zipPath, string destinationDirectory)
    {
        try
        {
            ZipFile.ExtractToDirectory(zipPath, destinationDirectory, overwriteFiles: true);
        }
        catch (InvalidDataException ex)
        {
            throw new InvalidOperationException("The selected ZIP file could not be unpacked.", ex);
        }
    }

    private static void ExtractCrx(string crxPath, string destinationDirectory)
    {
        var tempZip = Path.Combine(Path.GetTempPath(), "Kea-" + Guid.NewGuid().ToString("N") + ".zip");
        try
        {
            CopyCrxPayload(crxPath, tempZip);
            ExtractZip(tempZip, destinationDirectory);
        }
        finally
        {
            if (File.Exists(tempZip))
            {
                File.Delete(tempZip);
            }
        }
    }

    private static void CopyCrxPayload(string crxPath, string zipPath)
    {
        using var input = File.OpenRead(crxPath);
        using var reader = new BinaryReader(input);
        var magic = reader.ReadBytes(4);
        if (magic.Length != 4 ||
            magic[0] != (byte)'C' ||
            magic[1] != (byte)'r' ||
            magic[2] != (byte)'2' ||
            magic[3] != (byte)'4')
        {
            throw new InvalidOperationException("The selected file is not a CRX package.");
        }

        var version = reader.ReadUInt32();
        long payloadOffset;
        if (version == 3)
        {
            var headerSize = reader.ReadUInt32();
            payloadOffset = 12L + headerSize;
        }
        else if (version is 1 or 2)
        {
            var publicKeyLength = reader.ReadUInt32();
            var signatureLength = reader.ReadUInt32();
            payloadOffset = 16L + publicKeyLength + signatureLength;
        }
        else
        {
            throw new InvalidOperationException("This CRX file uses an unsupported version.");
        }

        if (payloadOffset < 0 || payloadOffset + 2 > input.Length)
        {
            throw new InvalidOperationException("The selected CRX file is incomplete.");
        }

        input.Position = payloadOffset;
        var zipMagic = reader.ReadBytes(2);
        if (zipMagic.Length != 2 || zipMagic[0] != (byte)'P' || zipMagic[1] != (byte)'K')
        {
            throw new InvalidOperationException("This CRX file does not contain a ZIP payload.");
        }

        input.Position = payloadOffset;
        using var output = File.Create(zipPath);
        input.CopyTo(output);
    }
}
