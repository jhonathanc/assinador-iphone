// SPDX-License-Identifier: AGPL-3.0-only
using Foundation;
using iText.Signatures;
using Security;

namespace Assinador.iOS.Services;

public sealed class AppleKeySignature : IExternalSignature, IDisposable
{
    private readonly SecKey key;
    private readonly string algorithm;
    private readonly SecKeyAlgorithm mechanism;

    public AppleKeySignature(SecKey key, string algorithm)
    {
        this.key = key;
        this.algorithm = algorithm;
        mechanism = algorithm switch
        {
            "RSA" => SecKeyAlgorithm.RsaSignatureMessagePkcs1v15Sha256,
            "ECDSA" => SecKeyAlgorithm.EcdsaSignatureMessageX962Sha256,
            _ => throw new InvalidDataException("Tipo de chave não suportado.")
        };
        if (!key.IsAlgorithmSupported(SecKeyOperationType.Sign, mechanism))
            throw new InvalidDataException("A chave não suporta assinatura com SHA-256.");
    }

    public string GetDigestAlgorithmName() => "SHA-256";
    public string GetSignatureAlgorithmName() => algorithm;
    public ISignatureMechanismParams? GetSignatureMechanismParameters() => null;

    public byte[] Sign(byte[] message)
    {
        // The input is iText's CMS signed-attributes message. SecKey hashes it once.
        using var data = NSData.FromArray(message);
        using var signature = key.CreateSignature(mechanism, data, out var error);
        using (error)
            return signature?.ToArray() ?? throw new InvalidDataException("O iOS não conseguiu assinar com a chave do Keychain.");
    }

    public void Dispose() => key.Dispose();
}
