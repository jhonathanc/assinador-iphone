// SPDX-License-Identifier: AGPL-3.0-only
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Org.BouncyCastle.Asn1;
using Org.BouncyCastle.Asn1.X509;
using Org.BouncyCastle.X509;

namespace Assinador.Core.Certificates;

public sealed record CertificateIdentity(string Name, string Document)
{
    public static CertificateIdentity From(X509Certificate certificate)
    {
        var subject = certificate.SubjectDN;
        var cn = subject.GetValueList(X509Name.CN).FirstOrDefault() ?? subject.ToString();
        var otherNames = new Dictionary<string, string>(StringComparer.Ordinal);
        if (certificate.GetExtensionValue(X509Extensions.SubjectAlternativeName) is { } ext)
        {
            foreach (var name in GeneralNames.GetInstance(ext.GetOctets()).GetNames())
            {
                if (name.TagNo != GeneralName.OtherName)
                    continue;
                var other = OtherName.GetInstance(name.Name);
                otherNames.TryAdd(other.TypeID.Id, ReadText(other.Value));
            }
        }

        var cnpj = otherNames.GetValueOrDefault("2.16.76.1.3.3");
        var personalData = otherNames.GetValueOrDefault("2.16.76.1.3.1");
        var cpf = personalData is { Length: >= 19 } ? personalData.Substring(8, 11) : "";
        if (!IsDigits(cpf, 11))
            cpf = subject.GetValueList(X509Name.SerialNumber).FirstOrDefault();
        if (!IsDigits(cpf, 11))
            cpf = Regex.Match(cn, @":([0-9]{11})$").Groups[1].Value;

        var document = "Identificação conforme certificado digital";
        if (IsDigits(cnpj, 14))
            document = $"CNPJ: {cnpj![..2]}.{cnpj[2..5]}.{cnpj[5..8]}/{cnpj[8..12]}-{cnpj[12..]}";
        else if (!otherNames.ContainsKey("2.16.76.1.3.3") && IsDigits(cpf, 11))
            document = $"CPF: {cpf![..3]}.{cpf[3..6]}.{cpf[6..9]}-{cpf[9..]}";
        return new(Regex.Replace(cn, @":[0-9]{11,14}$", ""), document);
    }

    private static bool IsDigits(string? value, int count) =>
        value?.Length == count && value.All(char.IsAsciiDigit);

    private static string ReadText(Asn1Encodable value) => value.ToAsn1Object() switch
    {
        IAsn1String text => text.GetString(),
        Asn1OctetString bytes => Encoding.UTF8.GetString(bytes.GetOctets()),
        Asn1TaggedObject tagged => ReadText(tagged.GetExplicitBaseObject()),
        _ => ""
    };

    public static string Fingerprint(X509Certificate certificate) =>
        Convert.ToHexString(SHA256.HashData(certificate.GetEncoded()));
}
