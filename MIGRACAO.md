# Registro da migração

## Escopo e estado

A solução MAUI está na raiz do repositório `assinador-iphone`, com os certificados públicos e a licença usados na compilação. O nome exibido é **Assinador PDF**. Os testes de desenvolvimento estão registrados abaixo.

| Etapa | Resultado |
| --- | --- |
| Núcleo e prova de conceito portável | iText 9.6.0 e Bouncy Castle 2.6.2 em .NET 10, assinatura externa RSA e ECDSA comprovada no Windows |
| A1 | Importação nativa, chave por referência, cadeia no Keychain, listagem, detalhes, seleção e exclusão implementados |
| ICP-Brasil e Gov.br | Caminho PKIX até as âncoras existentes, política, LCR, cache e fallback com selo genérico |
| PDF e UI | Visualização PDFKit/Core Graphics, handler de posicionamento, páginas XAML, exportação por pasta e selo UIKit |
| Integração Apple | Código C# e XAML verificado contra referências públicas do iOS/MAUI. Teste nativo para simulador Release configurado |
| CI | O workflow `.github/workflows/ios.yml` usa SDK fixo e publica um IPA Release para iPhone ARM64 |
| Documentação | [Arquitetura](ARQUITETURA.md), [segurança](SEGURANCA.md), [testes](TESTES.md), [compilação e instalação](COMPILACAO_IOS.md) e [avisos](NOTICE) |

## Decisões do porte

- Arquivos de saída são escolhidos por pasta antes de pedir a identidade. O nome da cópia é gerado e publicado com proteção contra sobrescrita, dentro das permissões dos provedores de documentos do iOS.
- O editor do iPhone usa orientação retrato para manter acessíveis a prévia e os controles no iPhone 8. O iPad aceita também paisagem. A fonte do selo usa a fonte nativa do sistema.
- PDFs de entrada têm limite de 40 MB e PKCS#12 de 8 MB. O iText usa memória no estágio intermediário devido a retenção observada de arquivo temporário na falha de assinatura.
- HTTP legado é aceito apenas no cliente dedicado de LCR sob as restrições descritas em Segurança. O iText usa somente a cadeia que o aplicativo fornece.
- A CI empacota um IPA para o Sideloadly ou gera um IPA com certificado e perfil Apple ao selecionar a opção de assinatura. Cada execução usa um único job macOS.

## Critérios de aceitação

| Critério | Evidência e estado |
| --- | --- |
| MAUI/C# e iText .NET | Build Release macOS aprovado para simulador e para dispositivo ARM64 com AOT e trimming parcial |
| iOS 16.7.16 e versões recentes | Bundle ARM64 declara iOS mínimo 16.4. O app abriu no simulador iOS 26.5 e no iPhone 8 com iOS 16.7.16 |
| Importação A1, Keychain, recuperação e exclusão | Importação RSA e ECDSA, recuperação das duas identidades após reinício e exclusão seletiva aprovadas no simulador |
| Seleção explícita de identidade | O teste interativo no iPhone 8 abriu a seleção e usou a identidade escolhida para assinar duas vezes |
| PAdES, RSA, ECDSA, coassinatura e integridade | Núcleo aprovado no Windows e Linux. No simulador, `SecKey` produziu as duas assinaturas no mesmo PDF. O OpenSSL verificou ambos os CMS e as revisões anteriores foram preservadas byte a byte |
| Regras PKIX, revogação e cache | Cobertura sintética portável. Pendente consulta com cadeias reais no iPhone |
| Selo e posicionamento | Conteúdo e selo passaram no PDFKit em 0°, 90°, 180° e 270°, com CropBox deslocado. Pendente comparação visual no iPhone |
| Integridade do original e processamento local | Revisões preservadas no núcleo e no simulador. A prévia preservou os bytes do PDF assinado. Pendente fluxo completo com provedores do app Arquivos |
| CI e IPA | A CI atual compila e publica o IPA ARM64. A assinatura pode ser feita pelo Sideloadly ou pelo workflow com as credenciais Apple |
| Instalação | O usuário instalou o Release por USB no iPhone 8 usando o Sideloadly e confirmou a confiança no desenvolvedor em Ajustes |

## Verificações executadas em 24/11/2026

- Windows 11, SDK .NET 10.0.402 e build Release do núcleo. 27 testes xUnit aprovados, sem falhas. O relatório local está em `artifacts/core/xunit.xml`.
- OpenSSL verificou os CMS RSA e ECDSA nas duas revisões do mesmo PDF sintético, usando os intervalos reais assinados. Conferidos SHA-256 e o atributo `signingCertificateV2`.
- C# e XAML, incluindo a compilação do teste nativo, verificados com `Microsoft.iOS.Ref` 26.5.10318 e MAUI 10.0.110 no Windows. O teste de compilador usa as referências do iOS, sem produzir um aplicativo Apple.
- O workflow passou no actionlint e os dois scripts passaram na checagem de sintaxe Bash.

## Verificações no GitHub em 25/11/2026

- O job Linux aprovou 27 testes xUnit em Release. O Poppler confirmou a integridade das assinaturas RSA e ECDSA no mesmo PDF sintético.
- No macOS ARM64 com Xcode 26.6, o simulador compilou em Release com assinatura ad hoc. O build ARM64 para iPhone também compilou em Release, com o mínimo de iOS 16.4 verificado no bundle.
- A primeira tentativa de teste nativo abriu o app sem registrar o resultado do teste. O acionamento foi movido para a ativação do app, com captura da saída do processo na execução seguinte.
- O Poppler reproduziu a posição e a orientação de um selo sintético nas quatro rotações de página, com CropBox deslocado, nos PDFs assinados pelo núcleo no Windows.
- No iOS, a busca por cultura do iText 9.6 retornou para `startxref` um índice quatro caracteres antes da posição efetiva. O leitor faz a busca por bytes e preserva as verificações de estrutura do iText. A CI confirmou a importação e a recuperação das duas identidades e a coassinatura. O OpenSSL confirmou os dois CMS com SHA-256 e `signingCertificateV2`. A comparação binária confirmou que cada revisão é um prefixo da seguinte. [Globalização do .NET nas plataformas Apple](https://github.com/dotnet/runtime/blob/main/docs/design/features/globalization-hybrid-mode.md)
- No PDF assinado a 90°, o Poppler desenhou o selo na posição esperada e o PDFKit omitiu a aparência do campo. A rasterização em duas etapas manteve o resultado no PDFKit. A inspeção encontrou uma caixa de aparência com largura e altura trocadas em relação às do campo. A geração passou a usar as dimensões do campo e aplicar a rotação à imagem dentro da aparência antes da assinatura. O Poppler confirmou a posição e a orientação nas quatro rotações. [ISO 32000-1, seção 12.5.5](https://opensource.adobe.com/dc-acrobat-sdk-docs/standards/pdfstandards/pdf/PDF32000_2008.pdf)
- A nova aparência passou no PDFKit em 90°. Em 180° o framework renderizou o conteúdo da página e omitiu o widget, que o Poppler exibiu. A prévia passou a desenhar a aparência em uma cópia de uma página, mantida em memória. A renderização dessa cópia em 180° pelo Poppler coincidiu pixel a pixel com a renderização do PDF assinado. O teste do simulador também compara os bytes do arquivo antes e depois da prévia.
- No simulador iOS 26.5, o teste Release concluiu as duas fases. Validou importação e persistência das identidades, coassinatura RSA e ECDSA por `SecKey`, conteúdo e selo nas quatro rotações e exclusão seletiva. A verificação independente com OpenSSL aprovou os dois CMS do PDF gerado nessa execução.

## Verificação no iPhone 8 e no Adobe Acrobat

- No iPhone 8 com iOS 16.7.16, o usuário abriu o app, selecionou um PDF no app Arquivos, importou um A1 e gerou duas revisões assinadas.
- O PDF assinado no iPhone continha duas assinaturas `ETSI.CAdES.detached` feitas com o mesmo certificado titular. O OpenSSL verificou a integridade de cada revisão assinada. Essa verificação matemática não avaliou a cadeia de confiança do Acrobat.
- O Acrobat marcou o signatário como desconhecido quando o campo desenhava a imagem diretamente. Duas cópias da mesma revisão original, assinadas com o mesmo certificado sintético, reproduziram a diferença. A versão com `FRM`, `n0` e `n2` foi reconhecida pelo leitor. Com a correção em C#, o Acrobat identificou o signatário sintético e informou que o PDF permaneceu íntegro. O alerta remanescente indicava falha na cadeia do certificado de teste. [Camadas de assinatura no SDK do Acrobat](https://opensource.adobe.com/dc-acrobat-sdk-docs/acrobatsdk/apireference/Digital_Signatures/DigSig.html)
- Os 27 testes do núcleo e os quatro jobs de validação iOS passaram com a correção. O teste nativo confirmou a posição do selo nas quatro rotações. O PDF coassinado do simulador contém as camadas esperadas nas duas assinaturas, ambas verificadas com OpenSSL. O build ARM64 corrigido foi empacotado localmente para assinatura e instalação via Sideloadly. A abertura no Acrobat de um novo PDF assinado pelo iPhone com o A1 real aguarda repetição do teste físico.

Os testes automatizados usam certificados e documentos sintéticos. A versão de distribuição deve preservar a licença, os avisos e o Producer do iText.
