# Assinador PDF para iPhone

Porte nativo em C# e .NET MAUI com interface em português. O projeto se destina a iOS 16.4 ou superior e inclui configuração ARM64 para o iPhone 8 com iOS 16.7.16. A execução no iPhone ainda precisa ser verificada.

## Uso

1. Em **Certificados Digitais**, escolha **Importar certificado A1**, selecione um arquivo `.pfx`, `.p12` ou `.pkcs12` e informe a senha. Toque em um certificado para consultar os dados ou excluí-lo mediante confirmação.
2. Em **Abrir PDF**, selecione o documento. Escolha a página, toque ou arraste o selo e ajuste o tamanho. Motivo e local são opcionais.
3. Toque em **Assinar**, escolha uma pasta gravável no app Arquivos e selecione o certificado. Depois, confirme a assinatura com Face ID, Touch ID ou o código de desbloqueio, conforme a opção apresentada pelo iOS. A opção de importação também aparece nessa etapa.
4. O aplicativo valida o certificado, desenha o selo e verifica a assinatura criptográfica antes de publicar a cópia. O resultado recebe o sufixo `_assinado.pdf` ou um número adicional quando já houver uma cópia com esse nome.

O PDF e a chave são processados no dispositivo. Certificados A1 são mantidos no Apple Keychain, com acesso restrito ao aparelho desbloqueado. A rede do assinador é usada para consultar LCRs públicas. O endereço do VALIDAR no selo é uma referência para conferência manual.

## Desenvolvimento

No Windows 11 com .NET 10.0.401 ou 10.0.402, execute na raiz do repositório:

```powershell
dotnet restore Assinador.Tests/Assinador.Tests.csproj --locked-mode
dotnet run --project Assinador.Tests/Assinador.Tests.csproj -c Release --no-restore
```

A configuração de macOS, simulador, assinatura Apple e distribuição está em [Compilação iOS](COMPILACAO_IOS.md). A [migração](MIGRACAO.md) registra as decisões e os critérios de aceitação. Consulte também a [arquitetura](ARQUITETURA.md), a [segurança](SEGURANCA.md) e a [matriz de testes](TESTES.md).

## Licença

GNU AGPL v3. Veja [LICENSE](LICENSE) e [NOTICE](NOTICE). A tela de informações contém um link para o código-fonte. Em uma distribuição, inclua os avisos, a licença e o acesso ao código-fonte correspondente, incluindo os componentes e scripts necessários à compilação. O motor iText controla os créditos de Producer no PDF. A avaliação das condições da App Store e do TestFlight para uma distribuição AGPL exige revisão antes da publicação. [Licenciamento do iText](https://itextpdf.com/how-buy/AGPLv3-license) · [GNU AGPL v3](https://www.gnu.org/licenses/agpl-3.0.html)
