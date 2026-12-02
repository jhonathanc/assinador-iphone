// SPDX-License-Identifier: AGPL-3.0-only
using System.Security.Cryptography;
using System.Text;
using Org.BouncyCastle.X509;

namespace Assinador.Core.Trust;

public sealed class VerifiedCrlCache(string directory)
{
    public byte[]? Read(Uri uri, DateTime utc)
    {
        try
        {
            using var stream = File.OpenRead(FilePath(uri));
            if (stream.Length > CrlDownloader.MaximumBytes)
                return null;
            var bytes = new byte[(int)stream.Length];
            stream.ReadExactly(bytes);
            var crl = new X509CrlParser().ReadCrl(bytes);
            return crl is not null && IsCurrent(crl, utc) ? bytes : null;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException
            or Org.BouncyCastle.Security.GeneralSecurityException or ArgumentException)
        {
            return null;
        }
    }

    public void Store(Uri uri, X509Crl verifiedCrl)
    {
        Directory.CreateDirectory(directory);
        var temporary = Path.Combine(directory, $"crl-{Guid.NewGuid():N}.tmp");
        try
        {
            File.WriteAllBytes(temporary, verifiedCrl.GetEncoded());
            File.Move(temporary, FilePath(uri), overwrite: true);
        }
        finally
        {
            File.Delete(temporary);
        }
    }

    internal static bool IsCurrent(X509Crl crl, DateTime utc) =>
        crl.ThisUpdate.ToUniversalTime() <= utc && crl.NextUpdate?.ToUniversalTime() > utc;

    private string FilePath(Uri uri) =>
        Path.Combine(directory, Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(uri.AbsoluteUri))) + ".crl");
}
