using System.IO;
using System.Security.Cryptography;

namespace ShareCameraAudioSender;

internal sealed class DeviceIdentity : IDisposable
{
    private readonly ECDsa key;

    private DeviceIdentity(ECDsa key)
    {
        this.key = key;
        PublicKey = ExportPublicKey(key);
        Fingerprint = Convert.ToHexString(SHA256.HashData(PublicKey)[..8]);
    }

    public byte[] PublicKey { get; }
    public string Fingerprint { get; }

    public static DeviceIdentity LoadOrCreate(string path)
    {
        var directory = Path.GetDirectoryName(path)
            ?? throw new InvalidOperationException("No se pudo determinar la carpeta de identidad.");
        Directory.CreateDirectory(directory);

        if (File.Exists(path))
        {
            var protectedKey = File.ReadAllBytes(path);
            var privateKey = ProtectedData.Unprotect(protectedKey, null, DataProtectionScope.CurrentUser);
            CryptographicOperations.ZeroMemory(protectedKey);
            try
            {
                var existingKey = ECDsa.Create();
                existingKey.ImportPkcs8PrivateKey(privateKey, out _);
                return new DeviceIdentity(existingKey);
            }
            finally
            {
                CryptographicOperations.ZeroMemory(privateKey);
            }
        }

        var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var exportedPrivateKey = key.ExportPkcs8PrivateKey();
        try
        {
            var protectedKey = ProtectedData.Protect(
                exportedPrivateKey,
                null,
                DataProtectionScope.CurrentUser);
            var temporaryPath = $"{path}.tmp";
            File.WriteAllBytes(temporaryPath, protectedKey);
            File.Move(temporaryPath, path, overwrite: true);
            CryptographicOperations.ZeroMemory(protectedKey);
        }
        catch
        {
            key.Dispose();
            throw;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(exportedPrivateKey);
        }

        return new DeviceIdentity(key);
    }

    public byte[] Sign(byte[] data)
    {
        return key.SignData(
            data,
            HashAlgorithmName.SHA256,
            DSASignatureFormat.Rfc3279DerSequence);
    }

    public void Dispose()
    {
        key.Dispose();
        CryptographicOperations.ZeroMemory(PublicKey);
    }

    public static byte[] ExportPublicKey(ECDsa key)
    {
        var point = key.ExportParameters(includePrivateParameters: false).Q;
        var publicKey = new byte[65];
        publicKey[0] = 0x04;
        point.X!.CopyTo(publicKey, 1);
        point.Y!.CopyTo(publicKey, 33);
        return publicKey;
    }

    public static ECDsa ImportPublicKey(byte[] publicKey)
    {
        if (publicKey.Length != 65 || publicKey[0] != 0x04)
        {
            throw new CryptographicException("La identidad recibida no es una clave P-256 válida.");
        }

        var key = ECDsa.Create();
        key.ImportParameters(new ECParameters
        {
            Curve = ECCurve.NamedCurves.nistP256,
            Q = new ECPoint
            {
                X = publicKey[1..33],
                Y = publicKey[33..65]
            }
        });
        return key;
    }
}
