# Arquitetura

A solução `Assinador.slnx` reúne `Assinador.Core`, `Assinador.iOS` e `Assinador.Tests`. A biblioteca `net10.0` contém PKIX, regras do titular, LCRs, posicionamento geométrico e assinatura iText. O projeto MAUI `net10.0-ios` contém as páginas XAML, o ViewModel, o seletor nativo, o Keychain, o desenho e a visualização. O núcleo e os testes podem ser compilados sem workloads Apple. A solução usa injeção de dependências no ponto de entrada MAUI.

| Componente iOS | Responsabilidade |
| --- | --- |
| `Views/MainPage.xaml`, `MainPage.xaml.cs`, `AppDelegate.cs` | Editor, abertura pelo app Arquivos e navegação |
| `ViewModels/EditorViewModel.cs`, `Services/NativeDocuments.cs` | Estado, operações assíncronas, arquivos temporários e publicação |
| `Services/AppleKeySignature.cs` | Assinatura externa RSA ou EC por referência |
| Inicialização explícita de `BouncyCastleFactory` em `Assinador.Core/Pdf/PadesSigner.cs` | Adaptador iText |
| `Assinador.Core/Certificates/CertificateIdentity.cs` e `CertificateRules.cs` | CPF, CNPJ, CN, titular, validade e uso |
| `Assinador.Core/Trust/IcpBrasilTrust.cs` e `CrlDownloader.cs` | Construção PKIX, política e revogação |
| `Assinador.Core/Trust/TrustMaterial.cs` | Identificação pelo SHA-256 do DER |
| `Assinador.Core/Trust/VerifiedCrlCache.cs` | LCR pública, expiração e revalidação |
| `Assinador.Core/Pdf/SignaturePlacement.cs` | Espaço visual do CropBox e coordenadas PDF |
| `Views/PdfPlacementView.cs` e `Services/PdfPreviewRenderer.cs` | Handler UIKit, desenho Quartz, toque e arraste |
| `Services/SealPainter.cs` | Imagem do campo de assinatura e prévia |
| `Assinador.Core/Pdf/PadesSigner.cs` | PAdES Baseline B, validação do resultado e atualização incremental |
| `Services/AppleCertificateStore.cs`, `Views/CertificatesPage.xaml` e `PasswordPage.xaml` | Importação, persistência, inspeção, seleção e exclusão |

O arquivo selecionado é copiado para uma sessão temporária. PDFKit renderiza o CropBox da página com sua rotação. Em páginas giradas, quando há uma assinatura com widget visível, o iText pode incorporar a aparência existente ao conteúdo de uma cópia de uma página em memória. PDFKit rasteriza essa cópia apenas para exibição. A origem da assinatura continua sendo o PDF selecionado. Core Graphics e UIKit apresentam a imagem e desenham o selo. O iText transforma a posição relativa do selo em um retângulo PDF e incorpora o PNG à aparência do campo real.

O motor usa `PdfSigner.SignDetached` com CAdES, a mesma operação de `PdfPadesSigner.SignWithBaselineBProfile` no iText 9.6.0. O modo incremental preserva as revisões anteriores. Antes de calcular o digest, o motor define a aparência com as dimensões do campo e compensa a rotação na camada do selo. O campo inclui o formulário `FRM` com as camadas `n0` e `n2`, reconhecidas pelo Acrobat. `PdfFileReader` localiza `startxref` por bytes e mantém a análise estrutural do iText.

O adaptador `AppleKeySignature` implementa `IExternalSignature`, recebe os atributos CMS serializados e usa uma variante de assinatura de **mensagem** do Security Framework. O sistema aplica SHA-256 uma vez aos atributos. RSA usa PKCS#1 v1.5 e ECDSA usa a sequência ASN.1 DER X9.62. O iText calcula separadamente o digest dos bytes do PDF. O código reabre a saída e verifica a assinatura, o SubFilter e a cobertura da revisão produzida. O motor usa a cadeia já reunida pelo aplicativo para a assinatura.

O seletor Arquivos recebe primeiro uma pasta, sem criar uma cópia nessa fase. A publicação usa a autorização da URL de segurança e uma gravação coordenada. Depois da verificação do PDF, o aplicativo grava uma cópia de trabalho com nome exclusivo e a renomeia atomicamente para o nome final, com exclusão mútua de nomes no sistema de arquivos. Provedores que recusarem essa operação exigem a escolha de uma pasta compatível.

A biblioteca embute os nove certificados públicos de `resources/trust`. A compilação também inclui a licença deste repositório. As impressões digitais e a origem dos certificados estão em [raízes ICP-Brasil](icp-brasil-roots.md) e [raiz Gov.br](gov-br-root.md).
