// SPDX-License-Identifier: AGPL-3.0-only
using System.Runtime.InteropServices;
using Assinador.Core.Certificates;
using Foundation;
using LocalAuthentication;
using ObjCRuntime;
using Org.BouncyCastle.Asn1;
using Org.BouncyCastle.X509;
using Security;

namespace Assinador.iOS.Services;

public sealed record StoredIdentity(string Id, X509Certificate Certificate, IReadOnlyList<X509Certificate> Chain,
    bool HasPrivateKey)
{
    public CertificateIdentity Holder => CertificateIdentity.From(Certificate);
    public string Algorithm => CertificateRules.Algorithm(Certificate);
    public string Validity => DateTime.UtcNow > Certificate.NotAfter.ToUniversalTime() ? "Vencido"
        : DateTime.UtcNow < Certificate.NotBefore.ToUniversalTime() ? "Ainda não válido" : "Válido";
    public string Label => $"{Holder.Name} · {Algorithm} · {Id[..8]}";
}

public sealed class AppleCertificateStore
{
    private const string Service = "com.jhonju.assinador.a1.identity.v1";
    public const int MaximumImportBytes = 8 * 1024 * 1024;
    private static readonly object Gate = new();

    public StoredIdentity Import(byte[] pkcs12, string password, CancellationToken token = default)
    {
        if (pkcs12.Length is 0 or > MaximumImportBytes)
            throw new InvalidDataException("O arquivo PKCS#12 está vazio ou excede 8 MB.");
        if (string.IsNullOrEmpty(password))
            throw new InvalidDataException("Informe a senha do arquivo PKCS#12.");
        lock (Gate)
        {
            token.ThrowIfCancellationRequested();
            using var passphrase = new NSString(password);
            using var options = NSDictionary.FromObjectAndKey(passphrase, SecImportExport.Passphrase);
            var status = ImportNative(pkcs12, options, out var items);
            try
            {
                if (status is SecStatusCode.AuthFailed or SecStatusCode.Pkcs12VerifyFailure)
                    throw new InvalidDataException("Senha incorreta ou integridade do PKCS#12 inválida.");
                if (status != SecStatusCode.Success)
                    throw new InvalidDataException("Arquivo PKCS#12 inválido, corrompido ou com proteção incompatível com o iOS.");
                if (items is { Length: > 1 })
                    throw new InvalidDataException("O arquivo contém múltiplas identidades. Importe um titular por arquivo.");
                if (items is not { Length: 1 })
                    throw new InvalidDataException("O arquivo não contém uma identidade com chave privada.");

                var identityRef = CFDictionaryGetValue(items[0].Handle, SecImportExport.Identity.Handle);
                if (identityRef == IntPtr.Zero)
                    throw new InvalidDataException("O certificado não possui chave privada.");
                using var identity = Runtime.GetINativeObject<SecIdentity>(identityRef, owns: false)!;
                using var certificate = identity.Certificate;
                var leaf = Parse(certificate);
                CertificateRules.ValidateHolder(leaf, DateTimeOffset.Now);
                _ = CertificateIdentity.From(leaf);
                var id = CertificateIdentity.Fingerprint(leaf);
                var chain = new[] { leaf }.Concat(ReadChain(items[0])).Distinct().ToArray();
                if (SecIdentityCopyPrivateKey(identity.Handle, out var keyRef) != SecStatusCode.Success || keyRef == IntPtr.Zero)
                    throw new InvalidDataException("O certificado não possui chave privada acessível.");
                using var key = Runtime.GetINativeObject<SecKey>(keyRef, owns: true)!;
                // AppleKeySignature borrows the reference during import. The caller owns its lifetime here.
                var signer = new AppleKeySignature(key, CertificateRules.Algorithm(leaf));
                CertificateRules.VerifyKey(leaf, signer.Sign);
                token.ThrowIfCancellationRequested();
                Add(id, chain, key);
                return new(id, leaf, chain, true);
            }
            finally
            {
                if (items is not null)
                    foreach (var item in items)
                        item.Dispose();
            }
        }
    }

    private static unsafe SecStatusCode ImportNative(byte[] source, NSDictionary options, out NSDictionary[]? items)
    {
        // Keep Security.framework's input view pinned for the call. The owning caller clears it afterwards.
        fixed (byte* pointer = source)
        {
            using var data = NSData.FromBytesNoCopy((IntPtr)pointer, (nuint)source.Length, false);
            return SecImportExport.ImportPkcs12(data, options, out items);
        }
    }

    public IReadOnlyList<StoredIdentity> List()
    {
        lock (Gate)
        {
            using var query = MetadataRecord(null);
            var records = SecKeyChain.QueryAsRecord(query, -1, out var status);
            if (status == SecStatusCode.ItemNotFound)
                return [];
            Check(status);
            var identities = new List<StoredIdentity>();
            foreach (var record in records!)
            {
                using (record)
                {
                    var id = record.Account!;
                    using var value = record.ValueData!;
                    using var key = FindKey(id);
                    var chain = DecodeChain(value);
                    identities.Add(new(id, chain[0], chain, key is not null));
                }
            }
            return identities.OrderBy(x => x.Holder.Name, StringComparer.CurrentCulture).ToArray();
        }
    }

    public async Task<AppleKeySignature> OpenForSigningAsync(StoredIdentity identity, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        using var context = new LAContext { TouchIdAuthenticationAllowableReuseDuration = 0 };
        using var cancellation = token.Register(context.Invalidate);
        var (confirmed, error) = await context.EvaluatePolicyAsync(
            LAPolicy.DeviceOwnerAuthentication, "Confirme sua identidade para assinar este PDF.");

        using (error)
        {
            token.ThrowIfCancellationRequested();
            if (confirmed && error is null)
                return Open(identity);

            var status = (LAStatus)(error?.Code ?? 0);
            throw status switch
            {
                LAStatus.UserCancel or LAStatus.SystemCancel or LAStatus.AppCancel => new OperationCanceledException(),
                LAStatus.PasscodeNotSet => new InvalidDataException("Configure um código de desbloqueio no aparelho para assinar PDFs."),
                _ => new InvalidDataException("Não foi possível confirmar sua identidade. Nenhum PDF foi assinado.")
            };
        }
    }

#if NATIVE_SMOKE_TEST
    internal AppleKeySignature OpenForSmokeTest(StoredIdentity identity) => Open(identity);
#endif

    private AppleKeySignature Open(StoredIdentity identity)
    {
        lock (Gate)
        {
            var key = FindKey(identity.Id) ?? throw new InvalidDataException("A chave do certificado está indisponível no Keychain.");
            try { return new AppleKeySignature(key, identity.Algorithm); }
            catch { key.Dispose(); throw; }
        }
    }

    public void Delete(StoredIdentity identity)
    {
        lock (Gate)
        {
            using var tag = KeyTag(identity.Id);
            using var key = KeyRecord(tag);
            using var metadata = MetadataRecord(identity.Id);
            Remove(key);
            Remove(metadata);
        }
    }

    private static void Add(string id, X509Certificate[] chain, SecKey importedKey)
    {
        using var tag = KeyTag(id);
        using var metadata = MetadataRecord(id);
        using var persisted = FindKey(id);
        if (persisted is not null)
            throw new InvalidDataException("Este certificado já foi importado.");
        // A record with no key may remain if a previous import was interrupted.
        Remove(metadata);
        using var chainData = NSData.FromArray(new DerSequence(chain.Select(x =>
            (Asn1Encodable)new DerOctetString(x.GetEncoded())).ToArray()).GetDerEncoded());
        metadata.ValueData = chainData;
        metadata.Accessible = SecAccessible.WhenUnlockedThisDeviceOnly;
        Check(SecKeyChain.Add(metadata));

        var added = false;
        try
        {
            using var key = new SecRecord(importedKey)
            {
                ApplicationTag = tag,
                Accessible = SecAccessible.WhenUnlockedThisDeviceOnly,
                Synchronizable = false
            };
            Check(SecKeyChain.Add(key));
            added = true;
            using var storedKey = FindKey(id) ?? throw new InvalidDataException("A chave não pôde ser recuperada após a importação.");
            var signer = new AppleKeySignature(storedKey, CertificateRules.Algorithm(chain[0]));
            CertificateRules.VerifyKey(chain[0], signer.Sign);
        }
        catch
        {
            if (added)
            {
                using var key = KeyRecord(tag);
                Remove(key);
            }
            Remove(metadata);
            throw;
        }
    }

    private static X509Certificate[] DecodeChain(NSData value) =>
        Asn1Sequence.GetInstance(Asn1Object.FromByteArray(value.ToArray())).Cast<Asn1Encodable>()
            .Select(x => new X509CertificateParser().ReadCertificate(Asn1OctetString.GetInstance(x).GetOctets()))
            .ToArray();

    private static SecKey? FindKey(string id)
    {
        using var tag = KeyTag(id);
        using var query = KeyRecord(tag);
        var value = SecKeyChain.QueryAsConcreteType(query, out var status);
        if (status == SecStatusCode.ItemNotFound)
            return null;
        Check(status);
        return value as SecKey ?? throw new InvalidDataException("O Keychain retornou uma referência inválida.");
    }

    private static SecRecord MetadataRecord(string? id)
    {
        var result = new SecRecord(SecKind.GenericPassword) { Service = Service, Synchronizable = false };
        if (id is not null)
            result.Account = id;
        return result;
    }

    private static NSData KeyTag(string id) => NSData.FromString($"{Service}.{id}");

    private static SecRecord KeyRecord(NSData tag) => new(SecKind.Key)
    {
        KeyClass = SecKeyClass.Private, ApplicationTag = tag, Synchronizable = false
    };

    private static IEnumerable<X509Certificate> ReadChain(NSDictionary item)
    {
        var array = CFDictionaryGetValue(item.Handle, SecImportExport.CertChain.Handle);
        if (array == IntPtr.Zero)
            yield break;
        var count = CFArrayGetCount(array);
        if (count > 64)
            throw new InvalidDataException("A cadeia do PKCS#12 excede o limite de certificados.");
        for (nint index = 0; index < count; index++)
        {
            using var certificate = Runtime.GetINativeObject<SecCertificate>(CFArrayGetValueAtIndex(array, index), owns: false);
            if (certificate is not null)
                yield return Parse(certificate);
        }
    }

    private static X509Certificate Parse(SecCertificate certificate)
    {
        using var der = certificate.DerData;
        return new X509CertificateParser().ReadCertificate(der.ToArray());
    }

    private static void Remove(SecRecord record)
    {
        var status = SecKeyChain.Remove(record);
        if (status != SecStatusCode.ItemNotFound)
            Check(status);
    }

    private static void Check(SecStatusCode status)
    {
        if (status != SecStatusCode.Success)
            throw new InvalidDataException($"Falha de acesso ao Keychain ({(int)status}). Desbloqueie o dispositivo e tente novamente.");
    }

    [DllImport(Constants.SecurityLibrary)]
    private static extern SecStatusCode SecIdentityCopyPrivateKey(IntPtr identity, out IntPtr key);

    [DllImport(Constants.CoreFoundationLibrary)]
    private static extern IntPtr CFDictionaryGetValue(IntPtr dictionary, IntPtr key);

    [DllImport(Constants.CoreFoundationLibrary)]
    private static extern nint CFArrayGetCount(IntPtr array);

    [DllImport(Constants.CoreFoundationLibrary)]
    private static extern IntPtr CFArrayGetValueAtIndex(IntPtr array, nint index);
}
